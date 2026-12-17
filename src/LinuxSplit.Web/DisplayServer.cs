using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.WebSockets;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using LinuxSplit.Configuration;
using LinuxSplit.Layout;

namespace LinuxSplit.Web;

public sealed class DisplayServerException(string message) : Exception(message);

/// <summary>
/// Embedded HTTP + WebSocket display server (Phase 7). Read-only: displays receive timer state and events, and no
/// request can control the timer. Localhost only unless <see cref="WebServerSettings.AllowLan"/>. Untrusted themes
/// are served from a second port (a separate origin) with a sandboxing Content-Security-Policy.
/// <para>Routes (main port): <c>/</c>, <c>/assets/*</c>, <c>/d/{token}/</c> (display page), <c>/d/{token}/ws</c>
/// (WebSocket), <c>/d/{token}/img/{n}</c> (layout background images). Theme port: <c>/api/v1/lxs.js</c>,
/// <c>/t/{token}/{theme}/{file}</c>.</para>
/// </summary>
public sealed class DisplayServer : IDisposable
{
    public const int MaxClients = 64, MaxIncomingBytes = 4096;

    private sealed class Client(WebSocket socket, string token)
    {
        public readonly WebSocket Socket = socket;
        public readonly string Token = token;
        public readonly SemaphoreSlim Send = new(1, 1);
        public string? LastKey;
    }

    private readonly IDisplaySource _source;
    private readonly Func<WebServerSettings> _settings;
    private readonly Action<string> _log;
    private readonly ConcurrentDictionary<Client, byte> _clients = new();
    private readonly ConcurrentDictionary<string, string[]> _images = new(); // token → image paths of its layout
    private HttpListener? _listener;
    private CancellationTokenSource? _stop;
    private Thread? _broadcaster;
    private Task? _accept;
    private volatile bool _dirty = true;
    private long _seq;
    private int _port, _themePort;
    private bool _lan;

    public DisplayServer(IDisplaySource source, Func<WebServerSettings> settings, ThemeStore themes, Action<string>? log = null)
    {
        _source = source;
        _settings = settings;
        Themes = themes;
        _log = log ?? (_ => { });
    }

    public ThemeStore Themes { get; }
    public bool Running => _listener?.IsListening == true;

    /// <summary>A request from another computer: its address, the port it reached and when.</summary>
    public sealed record RemoteClient(string Address, int Port, DateTimeOffset At);

    /// <summary>The last request from another computer (proves the firewall lets it through), or null.</summary>
    public RemoteClient? LastRemoteClient { get; private set; }

    /// <summary>Listening on all interfaces (LAN access on).</summary>
    public bool ListeningOnLan => _lan;
    public string? LastError { get; private set; }
    public int ClientCount => _clients.Count;
    public int ClientsOf(string displayId) =>
        _settings().Displays.FirstOrDefault(d => d.Id == displayId) is { } d ? _clients.Keys.Count(c => c.Token == d.Token) : 0;
    public int Port => _port;
    public bool Lan => _lan;
    /// <summary>Messages sent since start (tests check traffic).</summary>
    public long MessagesSent => Interlocked.Read(ref _sent);
    private long _sent;

    /// <summary>Base URL for a display on this machine.</summary>
    public string DisplayUrl(WebDisplay d, string host = "127.0.0.1") => $"http://{host}:{_settings().Port}/d/{d.Token}/";

    /// <summary>Starts listening (throws <see cref="DisplayServerException"/> with a readable reason).</summary>
    public void Start()
    {
        if (Running) return;
        var s = _settings();
        if (s.Port is < 1024 or > 65534) throw new DisplayServerException("Choose a port between 1024 and 65534.");
        _port = s.Port;
        _themePort = s.ThemePort;
        _lan = s.AllowLan;
        var listener = new HttpListener { IgnoreWriteExceptions = true };
        foreach (int port in new[] { _port, _themePort })
        {
            if (_lan) listener.Prefixes.Add($"http://+:{port}/");
            else
            {
                listener.Prefixes.Add($"http://127.0.0.1:{port}/");
                listener.Prefixes.Add($"http://localhost:{port}/");
            }
        }
        try { listener.Start(); }
        catch (Exception ex) when (ex is HttpListenerException or System.Net.Sockets.SocketException or InvalidOperationException)
        {
            listener.Close();
            LastError = $"Port {_port} or {_themePort} (themes) is not available: {ex.Message}. Choose another port.";
            throw new DisplayServerException(LastError);
        }
        LastError = null;
        _listener = listener;
        _stop = new CancellationTokenSource();
        var token = _stop.Token;
        _accept = Task.Run(() => AcceptLoop(listener, token));
        _broadcaster = new Thread(() => Broadcast(token)) { IsBackground = true, Name = "lxs-display-broadcast" };
        _broadcaster.Start();
        _log($"display server listening on {(_lan ? "all interfaces (LAN)" : "localhost")} port {_port} (themes {_themePort})");
    }

    /// <summary>Stops listening, closes every display connection and releases the ports.</summary>
    public void Stop()
    {
        var listener = _listener;
        if (listener is null) return;
        _listener = null;
        _stop?.Cancel();
        foreach (var c in _clients.Keys) Abort(c);
        _clients.Clear();
        try { listener.Stop(); listener.Close(); } catch (ObjectDisposedException) { }
        _broadcaster?.Join(TimeSpan.FromSeconds(2));
        try { _accept?.Wait(TimeSpan.FromSeconds(2)); } catch (AggregateException) { }
        _log("display server stopped");
    }

    public void Dispose() => Stop();

    /// <summary>The timer, layout or displays changed: send fresh snapshots now.</summary>
    public void NotifyChanged() => _dirty = true;

    // ---- HTTP ----

    private async Task AcceptLoop(HttpListener listener, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested && listener.IsListening)
        {
            HttpListenerContext ctx;
            try { ctx = await listener.GetContextAsync(); }
            catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or InvalidOperationException) { break; }
            _ = Task.Run(() => Handle(ctx, stop));
        }
    }

    private static readonly string[] LocalHosts = ["127.0.0.1", "localhost", "[::1]", "::1"];

    private async Task Handle(HttpListenerContext ctx, CancellationToken stop)
    {
        var req = ctx.Request;
        var res = ctx.Response;
        try
        {
            res.Headers["X-Content-Type-Options"] = "nosniff";
            res.Headers["Referrer-Policy"] = "no-referrer";
            // DNS rebinding: in localhost mode only loopback host names are accepted.
            if (!_lan && !LocalHosts.Contains(req.Url!.Host, StringComparer.OrdinalIgnoreCase)) { Status(res, 403); return; }
            if (req.HttpMethod is not ("GET" or "HEAD")) { Status(res, 405); return; }
            // Verified LAN connectivity: a request that really arrived from another computer (not just "listening").
            if (req.RemoteEndPoint?.Address is { } from && !System.Net.IPAddress.IsLoopback(from.IsIPv4MappedToIPv6 ? from.MapToIPv4() : from))
                LastRemoteClient = new RemoteClient((from.IsIPv4MappedToIPv6 ? from.MapToIPv4() : from).ToString(), req.LocalEndPoint.Port, DateTimeOffset.Now);
            string path = req.Url!.AbsolutePath;
            if (req.LocalEndPoint.Port == _themePort) { await ServeTheme(res, path, req); return; }

            if (path == "/") { Text(res, 200, "text/plain; charset=utf-8", "LinuXSplit display server. Open a display URL from LinuXSplit (Web Displays)."); return; }
            if (path.StartsWith("/assets/", StringComparison.Ordinal)) { ServeAsset(res, path["/assets/".Length..]); return; }
            var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2 || parts[0] != "d" || Display(parts[1]) is not { } display) { Status(res, 404); return; }
            if (parts.Length == 2 && !path.EndsWith('/')) { res.Redirect(path + "/"); res.Close(); return; }
            if (parts.Length == 2) { ServePage(res, display, req); return; }
            if (parts.Length == 3 && parts[2] == "ws") { await AcceptSocket(ctx, display, stop); return; }
            if (parts.Length == 4 && parts[2] == "img" && int.TryParse(parts[3], out int n)) { ServeImage(res, display, n); return; }
            Status(res, 404);
        }
        catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or IOException or InvalidOperationException)
        {
            try { res.Abort(); } catch (ObjectDisposedException) { }
        }
    }

    private WebDisplay? Display(string token) =>
        token.Length == 32 ? _settings().Displays.FirstOrDefault(d => d.Enabled && string.Equals(d.Token, token, StringComparison.Ordinal)) : null;

    private static void Status(HttpListenerResponse res, int code) => Text(res, code, "text/plain; charset=utf-8", code switch
    {
        403 => "Forbidden", 404 => "Not found", 405 => "Method not allowed", 503 => "Too many connections", _ => code.ToString(),
    });

    private static void Text(HttpListenerResponse res, int code, string type, string body) => Bytes(res, code, type, Encoding.UTF8.GetBytes(body));

    private static void Bytes(HttpListenerResponse res, int code, string type, byte[] body)
    {
        res.StatusCode = code;
        res.ContentType = type;
        res.ContentLength64 = body.Length;
        res.OutputStream.Write(body);
        res.Close();
    }

    private static readonly Assembly Self = typeof(DisplayServer).Assembly;

    public static byte[]? Asset(string name)
    {
        using var stream = Self.GetManifestResourceStream("wwwroot/" + name);
        if (stream is null) return null;
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return ms.ToArray();
    }

    private static void ServeAsset(HttpListenerResponse res, string name)
    {
        if (!ThemeStore.IsSafePath(name) || Asset(name) is not { } data || !ThemeStore.ContentTypes.TryGetValue(Path.GetExtension(name), out var type))
        {
            Status(res, 404);
            return;
        }
        res.Headers["Cache-Control"] = "public, max-age=3600";
        Bytes(res, 200, type, data);
    }

    /// <summary>The display page: renderer shell with the first snapshot inlined (works before the socket connects).</summary>
    private void ServePage(HttpListenerResponse res, WebDisplay display, HttpListenerRequest req)
    {
        // Real-world OBS diagnosis: which embedded browser (CEF/Chromium version) loads displays.
        if (req.UserAgent is { } ua && ua.Contains("OBS", StringComparison.OrdinalIgnoreCase)) _log($"OBS browser source loaded '{display.Name}': {ua}");
        string host = req.Url!.Host;
        string themeOrigin = $"http://{(host.Contains(':') && !host.StartsWith('[') ? "[" + host + "]" : host)}:{_themePort}";
        var snapshot = BuildSnapshot(display) ?? new JsonObject { ["type"] = "snapshot" };
        var boot = new JsonObject { ["ws"] = $"/d/{display.Token}/ws", ["themeOrigin"] = themeOrigin, ["token"] = display.Token, ["snapshot"] = snapshot };
        // JSON inside <script type="application/json"> is data, not code; "<" is escaped so it cannot close the tag.
        string json = boot.ToJsonString().Replace("<", "\\u003c");
        string html = $"""
            <!doctype html>
            <html lang="en" class="{(display.Transparent ? "lxs-transparent" : "")}"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
            <title>{WebUtility.HtmlEncode(display.Name)} — LinuXSplit</title>
            <link rel="stylesheet" href="/assets/display.css"></head>
            <body class="{(display.Transparent ? "lxs-transparent" : "")}"><div id="lxs-root"></div>
            <div id="lxs-status" hidden>Disconnected — waiting for LinuXSplit…</div>
            <script id="lxs-boot" type="application/json">{json}</script>
            <script src="/assets/display.js"></script></body></html>
            """;
        res.Headers["Content-Security-Policy"] =
            $"default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; font-src 'self'; " +
            $"connect-src 'self'; frame-src {themeOrigin}; object-src 'none'; base-uri 'none'; form-action 'none'";
        res.Headers["Cache-Control"] = "no-store";
        Text(res, 200, "text/html; charset=utf-8", html);
    }

    private void ServeImage(HttpListenerResponse res, WebDisplay display, int n)
    {
        if (!_images.TryGetValue(display.Token, out var images) || n < 0 || n >= images.Length) { Status(res, 404); return; }
        string path = images[n];
        var info = new FileInfo(path);
        if (!info.Exists || info.Length > 20 << 20 || !ThemeStore.ContentTypes.TryGetValue(info.Extension, out var type) || !type.StartsWith("image/", StringComparison.Ordinal))
        {
            Status(res, 404);
            return;
        }
        Bytes(res, 200, type, File.ReadAllBytes(path));
    }

    private async Task ServeTheme(HttpListenerResponse res, string path, HttpListenerRequest req)
    {
        await Task.CompletedTask;
        if (path == "/api/v1/lxs.js" && Asset("lxs-theme-api.js") is { } api)
        {
            Bytes(res, 200, "text/javascript; charset=utf-8", api);
            return;
        }
        var parts = path.Split('/', 4, StringSplitOptions.RemoveEmptyEntries);
        // Only the theme a valid display uses, and only through that display's token.
        if (parts.Length != 4 || parts[0] != "t" || Display(parts[1]) is not { } display || display.Layout != "theme:" + parts[2] ||
            Themes.ThemeFile(parts[2], Uri.UnescapeDataString(parts[3])) is not { } file)
        {
            Status(res, 404);
            return;
        }
        string host = req.Url!.Host;
        res.Headers["Content-Security-Policy"] =
            "sandbox allow-scripts; default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; " +
            "font-src 'self' data:; media-src 'self'; connect-src 'none'; object-src 'none'; base-uri 'none'; form-action 'none'; " +
            $"frame-ancestors http://{(host.Contains(':') && !host.StartsWith('[') ? "[" + host + "]" : host)}:{_port}";
        res.Headers["Cache-Control"] = "no-store";
        Bytes(res, 200, file.ContentType, File.ReadAllBytes(file.Path));
    }

    // ---- WebSocket ----

    private async Task AcceptSocket(HttpListenerContext ctx, WebDisplay display, CancellationToken stop)
    {
        var req = ctx.Request;
        if (!req.IsWebSocketRequest) { Status(ctx.Response, 400); return; }
        // Same-origin only: a page on another site must not read display data through the visitor's browser.
        string? origin = req.Headers["Origin"];
        if (origin is not null && !string.Equals(origin, $"http://{req.Headers["Host"]}", StringComparison.OrdinalIgnoreCase)) { Status(ctx.Response, 403); return; }
        if (_clients.Count >= MaxClients) { Status(ctx.Response, 503); return; }
        var ws = (await ctx.AcceptWebSocketAsync(null, TimeSpan.FromSeconds(15))).WebSocket;
        var client = new Client(ws, display.Token);
        _clients[client] = 0;
        try
        {
            await SendSnapshot(client, display, force: true); // full state on every (re)connection
            await Receive(client, stop);
        }
        finally
        {
            _clients.TryRemove(client, out _);
            Abort(client);
        }
    }

    /// <summary>Displays are read-only: only "hello"/"ping" are understood; commands are refused; abuse closes the socket.</summary>
    private async Task Receive(Client client, CancellationToken stop)
    {
        var buffer = new byte[MaxIncomingBytes];
        var window = Stopwatch.StartNew();
        int count = 0, refused = 0;
        while (client.Socket.State == WebSocketState.Open && !stop.IsCancellationRequested)
        {
            WebSocketReceiveResult r;
            try { r = await client.Socket.ReceiveAsync(buffer, stop); }
            catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or ObjectDisposedException) { return; }
            if (r.MessageType == WebSocketMessageType.Close) return;
            if (!r.EndOfMessage || r.Count >= MaxIncomingBytes) { await Close(client, WebSocketCloseStatus.MessageTooBig, "message too large"); return; }
            if (window.Elapsed > TimeSpan.FromSeconds(10)) { window.Restart(); count = 0; }
            if (++count > 50) { await Close(client, WebSocketCloseStatus.PolicyViolation, "too many messages"); return; }
            string type = "";
            try { type = (string?)JsonNode.Parse(Encoding.UTF8.GetString(buffer, 0, r.Count))?["type"] ?? ""; }
            catch (System.Text.Json.JsonException) { }
            if (type is "hello" or "ping")
            {
                await SendRaw(client, new JsonObject { ["type"] = "pong", ["now"] = _source.NowMs }.ToJsonString());
                continue;
            }
            await SendRaw(client, new JsonObject { ["type"] = "error", ["error"] = "This display is read-only; commands are not accepted." }.ToJsonString());
            if (++refused >= 3) { await Close(client, WebSocketCloseStatus.PolicyViolation, "read-only display"); return; }
        }
    }

    private static async Task Close(Client c, WebSocketCloseStatus status, string reason)
    {
        try { await c.Socket.CloseAsync(status, reason, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(2)); }
        catch (Exception ex) when (ex is WebSocketException or TimeoutException or ObjectDisposedException or InvalidOperationException) { }
    }

    private static void Abort(Client c)
    {
        try { c.Socket.Abort(); c.Socket.Dispose(); } catch (ObjectDisposedException) { }
    }

    private async Task<bool> SendRaw(Client c, string json)
    {
        if (c.Socket.State != WebSocketState.Open) return false;
        if (!await c.Send.WaitAsync(TimeSpan.FromSeconds(2))) return false; // a slow client is skipped, not waited for
        try
        {
            await c.Socket.SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, true, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));
            Interlocked.Increment(ref _sent);
            return true;
        }
        catch (Exception ex) when (ex is WebSocketException or TimeoutException or ObjectDisposedException or InvalidOperationException)
        {
            Abort(c);
            return false;
        }
        finally { c.Send.Release(); }
    }

    /// <summary>The layout for a display: "builtin:…", "theme:…" (null layout), or from the application.</summary>
    public (LayoutDocument? Layout, string? Theme) Resolve(WebDisplay display)
    {
        if (display.Layout.StartsWith("builtin:", StringComparison.Ordinal))
            return (BuiltinWebLayouts.Create(display.Layout["builtin:".Length..]) ?? BuiltinWebLayouts.Create("classic"), null);
        if (display.Layout.StartsWith("theme:", StringComparison.Ordinal))
        {
            string id = display.Layout["theme:".Length..];
            return Themes.Get(id) is null ? (BuiltinWebLayouts.Create("classic"), null) : (null, id);
        }
        return (_source.Layout(display.Layout) ?? _source.Layout("active"), null);
    }

    public JsonObject? BuildSnapshot(WebDisplay display)
    {
        try
        {
            var (layout, theme) = Resolve(display);
            var images = new List<string>();
            string? Image(string path)
            {
                if (path.Length == 0 || !File.Exists(path)) return null;
                int i = images.IndexOf(path);
                if (i < 0) { images.Add(path); i = images.Count - 1; }
                long version = _source.ImageVersion(path);
                return version > 0 ? $"/d/{display.Token}/img/{i}?v={version}" : $"/d/{display.Token}/img/{i}";
            }
            var snapshot = DisplaySnapshot.Build(display, _source, layout, theme, Image);
            if (theme is not null && Themes.Get(theme) is { } info)
                snapshot["layout"]!["entry"] = $"/t/{display.Token}/{info.Id}/{info.Entry}";
            _images[display.Token] = [.. images];
            return snapshot;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or NullReferenceException)
        {
            return null; // the layout changed while it was read; the next round sends it
        }
    }

    private async Task SendSnapshot(Client c, WebDisplay display, bool force, JsonObject? built = null, string? key = null)
    {
        var snapshot = built ?? BuildSnapshot(display);
        if (snapshot is null) return;
        key ??= DisplaySnapshot.ContentKey(snapshot);
        if (!force && key == c.LastKey) return;
        c.LastKey = key;
        var copy = (JsonObject)snapshot.DeepClone();
        copy["seq"] = Interlocked.Increment(ref _seq);
        await SendRaw(c, copy.ToJsonString());
    }

    /// <summary>
    /// Sends snapshots when something changed: immediately after timer events (<see cref="NotifyChanged"/>), and while
    /// running at most every 250 ms if visible content changed (live deltas). Timer digits are drawn by clients.
    /// A heartbeat every second lets clients detect a lost connection. Idle displays cost one tiny message a second.
    /// </summary>
    private void Broadcast(CancellationToken stop)
    {
        var refresh = Stopwatch.StartNew();
        var heartbeat = Stopwatch.StartNew();
        while (!stop.WaitHandle.WaitOne(50))
        {
            try
            {
                var displays = _settings().Displays;
                // Revoked, removed or disabled displays lose their connections.
                foreach (var c in _clients.Keys.Where(c => !displays.Any(d => d.Enabled && d.Token == c.Token)).ToList())
                {
                    _clients.TryRemove(c, out _);
                    _ = Close(c, WebSocketCloseStatus.PolicyViolation, "display removed");
                }
                bool running = _source.State().Phase is "Running";
                bool due = _dirty || (running && refresh.Elapsed >= TimeSpan.FromMilliseconds(250));
                if (due && !_clients.IsEmpty)
                {
                    bool force = _dirty;
                    _dirty = false;
                    refresh.Restart();
                    foreach (var group in _clients.Keys.GroupBy(c => c.Token))
                    {
                        if (displays.FirstOrDefault(d => d.Token == group.Key) is not { } display || BuildSnapshot(display) is not { } snapshot) continue;
                        string key = DisplaySnapshot.ContentKey(snapshot);
                        foreach (var c in group) _ = SendSnapshot(c, display, force, snapshot, key); // events always go out (basis changes)
                    }
                }
                else if (due) _dirty = false;
                if (heartbeat.Elapsed >= TimeSpan.FromSeconds(1))
                {
                    heartbeat.Restart();
                    string hb = new JsonObject { ["type"] = "hb", ["now"] = _source.NowMs }.ToJsonString();
                    foreach (var c in _clients.Keys) _ = SendRaw(c, hb);
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
            {
                _log("display server: " + ex.Message);
            }
        }
    }
}
