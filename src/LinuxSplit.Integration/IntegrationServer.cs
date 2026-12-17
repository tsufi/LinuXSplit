using System.Collections.Concurrent;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using LinuxSplit.Configuration;
using LinuxSplit.Timing;

namespace LinuxSplit.Integration;

/// <summary>
/// The integration API for bots and tools (version 1): JSON over HTTP plus a WebSocket that pushes events and state.
/// <list type="bullet">
/// <item><c>GET /api/v1</c> – version, endpoints and your permission.</item>
/// <item><c>GET /api/v1/state[?splits=1]</c>, <c>GET /api/v1/stats</c>, <c>GET /api/v1/events?since=&lt;id&gt;</c> – read.</item>
/// <item><c>GET /api/v1/ws[?since=&lt;id&gt;]</c> – WebSocket: hello, state, then every event (with a stable id) and state.</item>
/// <item><c>POST /api/v1/control</c> <c>{"command":"split"}</c> – control, always with the control token.</item>
/// </list>
/// Tokens: <c>Authorization: Bearer &lt;token&gt;</c> or <c>?token=</c>. Local clients may read without a token (setting);
/// LAN clients need the read or control token; requests from web pages (with an Origin header) always need a token.
/// Off by default; localhost only unless LAN access was approved. Separate from the read-only Web Displays.
/// </summary>
public sealed class IntegrationServer : IDisposable
{
    public const int MaxClients = 32, MaxBody = 4096;
    private static readonly string[] LocalHosts = ["127.0.0.1", "localhost", "[::1]", "::1"];
    private readonly ITimerHost _host;
    private readonly Func<IntegrationApiSettings> _settings;
    private readonly Action<string>? _log;
    private readonly ConcurrentDictionary<int, Socket> _sockets = new();
    private readonly ConcurrentDictionary<IPAddress, (int Failures, DateTimeOffset Until)> _lockouts = new();
    private HttpListener? _listener;
    private CancellationTokenSource? _cts;
    private Timer? _heartbeat;
    private bool _lan;
    private int _nextId;

    public EventLog Events { get; } = new();
    public bool Running => _listener is not null;
    public string? Error { get; private set; }
    public int Port { get; private set; }
    public bool ListeningOnLan => _lan;
    public event Action? ClientsChanged;

    private sealed record Socket(WebSocket Ws, string Endpoint, bool Local, ClientPermission Permission, DateTimeOffset Since)
    {
        public readonly SemaphoreSlim Send = new(1, 1);
        public int Sent;
    }

    public IReadOnlyList<ClientInfo> Clients => [.. _sockets.Values.Select(s => new ClientInfo(s.Endpoint, s.Local, s.Permission, s.Since, s.Sent, 0, "websocket"))];

    public IntegrationServer(ITimerHost host, Func<IntegrationApiSettings> settings, Action<string>? log = null)
    {
        _host = host;
        _settings = settings;
        _log = log;
        _host.TimerEvent += OnTimerEvent;
    }

    public void Start()
    {
        Stop();
        var s = _settings();
        var listener = new HttpListener { IgnoreWriteExceptions = true };
        _lan = s.AllowLan;
        if (_lan) listener.Prefixes.Add($"http://+:{s.Port}/");
        else { listener.Prefixes.Add($"http://127.0.0.1:{s.Port}/"); listener.Prefixes.Add($"http://localhost:{s.Port}/"); }
        try { listener.Start(); }
        catch (Exception ex) when (ex is HttpListenerException or System.Net.Sockets.SocketException)
        {
            Error = $"Cannot listen on port {s.Port}: {ex.Message}";
            _log?.Invoke("integration API: " + Error);
            return;
        }
        _listener = listener;
        Port = s.Port;
        Error = null;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _ = Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                HttpListenerContext ctx;
                try { ctx = await listener.GetContextAsync().WaitAsync(ct); }
                catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or OperationCanceledException or InvalidOperationException) { return; }
                _ = Handle(ctx, ct);
            }
        }, ct);
        // State every 5 s keeps clients' clocks honest; events push state immediately.
        _heartbeat = new Timer(_ => _ = Broadcast(StateMessage(false)), null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));
        _log?.Invoke($"integration API listening on {(_lan ? "all interfaces" : "localhost")}:{Port}");
    }

    private JsonObject StateMessage(bool splits)
    {
        var o = IntegrationModel.State(_host.State(), _host.NowMs, _host.Statistics(), splits);
        o["type"] = "state";
        return o;
    }

    private void OnTimerEvent(TimerEvent e)
    {
        var json = Events.Add(e, _host.State(), DateTimeOffset.Now);
        if (json is null || _listener is null) return;
        _ = Task.Run(async () => { await Broadcast(json); await Broadcast(StateMessage(false)); });
    }

    private async Task Broadcast(JsonObject message)
    {
        if (_sockets.IsEmpty) return;
        byte[] bytes = Encoding.UTF8.GetBytes(message.ToJsonString());
        foreach (var s in _sockets.Values) await SendTo(s, bytes);
    }

    private static async Task SendTo(Socket s, byte[] bytes)
    {
        if (s.Ws.State != WebSocketState.Open) return;
        await s.Send.WaitAsync();
        try
        {
            await s.Ws.SendAsync(bytes, WebSocketMessageType.Text, true, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));
            Interlocked.Increment(ref s.Sent);
        }
        catch (Exception ex) when (ex is WebSocketException or ObjectDisposedException or TimeoutException or OperationCanceledException) { s.Ws.Abort(); }
        finally { s.Send.Release(); }
    }

    /// <summary>The permission of a request from its address, token and origin.</summary>
    public static ClientPermission PermissionOf(IntegrationApiSettings s, bool local, string? token, bool fromWebPage)
    {
        if (Access.TokenMatches(token, s.ControlToken)) return ClientPermission.Control;
        if (Access.TokenMatches(token, s.ReadToken)) return ClientPermission.Read;
        if (fromWebPage) return ClientPermission.None; // a page on any website could otherwise read through the visitor's browser
        return local ? (s.LocalPermission >= ClientPermission.Read ? ClientPermission.Read : ClientPermission.None) : ClientPermission.None;
    }

    private static string? TokenOf(HttpListenerRequest req)
    {
        string? auth = req.Headers["Authorization"];
        if (auth is not null && auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return auth[7..].Trim();
        return req.QueryString["token"];
    }

    private async Task Handle(HttpListenerContext ctx, CancellationToken ct)
    {
        var req = ctx.Request;
        var res = ctx.Response;
        try
        {
            res.Headers["X-Content-Type-Options"] = "nosniff";
            res.Headers["Cache-Control"] = "no-store";
            // DNS rebinding: in localhost mode only loopback host names are accepted.
            if (!_lan && !LocalHosts.Contains(req.Url!.Host, StringComparer.OrdinalIgnoreCase)) { Json(res, 403, Fail("forbidden host")); return; }
            var address = req.RemoteEndPoint?.Address is { IsIPv4MappedToIPv6: true } m ? m.MapToIPv4() : req.RemoteEndPoint?.Address;
            bool local = Access.IsLocal(address);
            if (!local && !_lan) { Json(res, 403, Fail("LAN access is off")); return; }
            if (address is not null && _lockouts.TryGetValue(address, out var lo) && lo.Until > DateTimeOffset.Now) { Json(res, 429, Fail("too many wrong tokens; try again later")); return; }
            var s = _settings();
            string? token = TokenOf(req);
            if (token is { Length: > 0 } && !Access.TokenMatches(token, s.ControlToken) && !Access.TokenMatches(token, s.ReadToken))
            {
                if (address is not null)
                {
                    var (failures, _) = _lockouts.GetValueOrDefault(address);
                    _lockouts[address] = (failures + 1, failures + 1 >= 10 ? DateTimeOffset.Now.AddMinutes(1) : DateTimeOffset.MinValue);
                }
                _log?.Invoke($"integration API: wrong token from {req.RemoteEndPoint}");
                Json(res, 403, Fail("invalid token"));
                return;
            }
            var permission = PermissionOf(s, local, token, req.Headers["Origin"] is not null);
            string path = req.Url!.AbsolutePath.TrimEnd('/');
            bool Need(ClientPermission p)
            {
                if (Access.Allows(permission, p)) return true;
                res.Headers["WWW-Authenticate"] = "Bearer";
                Json(res, 401, Fail(p == ClientPermission.Control ? "control needs the control token" : "reading needs a token from this address"));
                return false;
            }
            switch (path, req.HttpMethod)
            {
                case ("/api/v1", "GET"):
                    Json(res, 200, new JsonObject
                    {
                        ["v"] = IntegrationModel.Version, ["name"] = "LinuXSplit integration API", ["instance"] = Events.Instance, ["permission"] = permission.ToString(),
                        ["endpoints"] = new JsonArray("GET /api/v1/state", "GET /api/v1/stats", "GET /api/v1/events?since=<id>", "GET /api/v1/ws", "POST /api/v1/control"),
                    });
                    return;
                case ("/api/v1/state", "GET"):
                    if (Need(ClientPermission.Read)) Json(res, 200, StateMessage(req.QueryString["splits"] is "1" or "true"));
                    return;
                case ("/api/v1/stats", "GET"):
                    if (Need(ClientPermission.Read))
                        Json(res, 200, _host.Statistics() is { } st ? IntegrationModel.Stats(st) : new JsonObject { ["enabled"] = false });
                    return;
                case ("/api/v1/events", "GET"):
                    if (Need(ClientPermission.Read))
                        Json(res, 200, new JsonObject { ["instance"] = Events.Instance, ["events"] = new JsonArray([.. Events.Since(req.QueryString["since"])]) });
                    return;
                case ("/api/v1/control", "POST"):
                    if (!Need(ClientPermission.Control)) return;
                    if (req.ContentLength64 > MaxBody) { Json(res, 413, Fail("body too large")); return; }
                    JsonNode? body;
                    try
                    {
                        using var reader = new StreamReader(req.InputStream, Encoding.UTF8);
                        var buffer = new char[MaxBody + 1];
                        int n = await reader.ReadBlockAsync(buffer, ct);
                        if (n > MaxBody) { Json(res, 413, Fail("body too large")); return; }
                        body = JsonNode.Parse(new string(buffer, 0, n));
                    }
                    catch (System.Text.Json.JsonException) { Json(res, 400, Fail("invalid JSON")); return; }
                    var result = Control((string?)body?["command"], (string?)body?["value"]);
                    Json(res, result is null ? 400 : 200, result ?? Fail("unknown command"));
                    return;
                case ("/api/v1/ws", "GET"):
                    if (!Need(ClientPermission.Read)) return;
                    await AcceptSocket(ctx, address, local, permission, ct);
                    return;
                default:
                    Json(res, path.StartsWith("/api/v1") && req.HttpMethod is not ("GET" or "POST") ? 405 : 404, Fail("not found"));
                    return;
            }
        }
        catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or IOException or InvalidOperationException)
        {
            try { res.Abort(); } catch (ObjectDisposedException) { }
        }
    }

    private static JsonObject Fail(string message) => new() { ["error"] = message };

    private static void Json(HttpListenerResponse res, int code, JsonObject body)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(body.ToJsonString());
        res.StatusCode = code;
        res.ContentType = "application/json; charset=utf-8";
        res.ContentLength64 = bytes.Length;
        res.OutputStream.Write(bytes);
        res.Close();
    }

    /// <summary>Control commands (lower case), all through the engine pipeline. Null = unknown command.</summary>
    public static readonly IReadOnlyDictionary<string, TimerCommand> Commands = new Dictionary<string, TimerCommand>
    {
        ["start"] = TimerCommand.Start, ["split"] = TimerCommand.Split, ["startorsplit"] = TimerCommand.SplitOrStart, ["undo"] = TimerCommand.UndoSplit,
        ["skip"] = TimerCommand.SkipSplit, ["reset"] = TimerCommand.Reset, ["pause"] = TimerCommand.Pause, ["resume"] = TimerCommand.Resume,
        ["togglepause"] = TimerCommand.TogglePause, ["nextcomparison"] = TimerCommand.SwitchComparisonNext, ["previouscomparison"] = TimerCommand.SwitchComparisonPrevious,
    };

    private JsonObject? Control(string? command, string? value)
    {
        string c = (command ?? "").Trim().ToLowerInvariant();
        CommandResult result;
        if (c == "timingmethod")
        {
            var method = value?.ToLowerInvariant() switch { "realtime" => TimingMethod.RealTime, "gametime" => TimingMethod.GameTime, _ => (TimingMethod?)null };
            if (method is null) return null;
            result = _host.Execute(TimerCommand.SetTimingMethod, method: method);
        }
        else if (Commands.TryGetValue(c, out var cmd)) result = _host.Execute(cmd);
        else return null;
        return new JsonObject { ["command"] = c, ["outcome"] = result.Outcome.ToString(), ["reason"] = result.Reason };
    }

    private async Task AcceptSocket(HttpListenerContext ctx, IPAddress? address, bool local, ClientPermission permission, CancellationToken ct)
    {
        if (!ctx.Request.IsWebSocketRequest) { Json(ctx.Response, 400, Fail("WebSocket expected")); return; }
        if (_sockets.Count >= MaxClients) { Json(ctx.Response, 503, Fail("too many connections")); return; }
        string? since = ctx.Request.QueryString["since"];
        var ws = (await ctx.AcceptWebSocketAsync(null, TimeSpan.FromSeconds(15))).WebSocket;
        int id = Interlocked.Increment(ref _nextId);
        var socket = new Socket(ws, ctx.Request.RemoteEndPoint?.ToString() ?? "?", local, permission, DateTimeOffset.Now);
        _sockets[id] = socket;
        ClientsChanged?.Invoke();
        try
        {
            await SendTo(socket, Encoding.UTF8.GetBytes(new JsonObject
            {
                ["type"] = "hello", ["v"] = IntegrationModel.Version, ["instance"] = Events.Instance, ["permission"] = permission.ToString(),
            }.ToJsonString()));
            await SendTo(socket, Encoding.UTF8.GetBytes(StateMessage(true).ToJsonString()));
            if (since is not null)
                foreach (var e in Events.Since(since)) await SendTo(socket, Encoding.UTF8.GetBytes(e.ToJsonString()));
            var buffer = new byte[MaxBody];
            int messages = 0;
            var window = System.Diagnostics.Stopwatch.StartNew();
            while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                WebSocketReceiveResult r;
                try { r = await ws.ReceiveAsync(buffer, ct); }
                catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or ObjectDisposedException) { return; }
                if (r.MessageType == WebSocketMessageType.Close) return;
                if (!r.EndOfMessage) { await CloseAsync(ws, WebSocketCloseStatus.MessageTooBig, "message too large"); return; }
                if (window.Elapsed > TimeSpan.FromSeconds(10)) { window.Restart(); messages = 0; }
                if (++messages > 100) { await CloseAsync(ws, WebSocketCloseStatus.PolicyViolation, "too many messages"); return; }
                JsonNode? msg = null;
                try { msg = JsonNode.Parse(Encoding.UTF8.GetString(buffer, 0, r.Count)); } catch (System.Text.Json.JsonException) { }
                JsonObject reply = (string?)msg?["type"] switch
                {
                    "ping" => new JsonObject { ["type"] = "pong" },
                    "state" => StateMessage(true),
                    "control" when permission == ClientPermission.Control =>
                        Control((string?)msg!["command"], (string?)msg["value"]) is { } ok ? Tag(ok, "result", msg) : Tag(Fail("unknown command"), "result", msg),
                    "control" => Tag(Fail("control needs the control token"), "result", msg),
                    _ => Tag(Fail("unknown message"), "error", msg),
                };
                await SendTo(socket, Encoding.UTF8.GetBytes(reply.ToJsonString()));
            }
        }
        finally
        {
            _sockets.TryRemove(id, out _);
            ws.Abort();
            ClientsChanged?.Invoke();
        }
    }

    private static JsonObject Tag(JsonObject o, string type, JsonNode? request)
    {
        o["type"] = type;
        if (request?["id"] is { } id) o["id"] = id.DeepClone();
        return o;
    }

    private static async Task CloseAsync(WebSocket ws, WebSocketCloseStatus status, string reason)
    {
        try { await ws.CloseAsync(status, reason, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(2)); }
        catch (Exception ex) when (ex is WebSocketException or TimeoutException or ObjectDisposedException) { ws.Abort(); }
    }

    public void Stop()
    {
        _heartbeat?.Dispose();
        _heartbeat = null;
        _cts?.Cancel();
        foreach (var s in _sockets.Values) s.Ws.Abort();
        _sockets.Clear();
        try { _listener?.Stop(); _listener?.Close(); } catch (ObjectDisposedException) { }
        _listener = null;
        ClientsChanged?.Invoke();
    }

    public void Dispose()
    {
        Stop();
        _host.TimerEvent -= OnTimerEvent;
    }
}
