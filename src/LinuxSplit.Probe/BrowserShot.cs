using System.Diagnostics;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;

/// <summary>
/// Developer/test tool: drives a headless Chromium-based browser through the DevTools protocol — screenshots with real
/// alpha (transparent default background, like OBS's browser source) and script evaluation in the page or in a
/// (sandboxed, cross-origin) child frame. Uses a throw-away profile and only local URLs; the browser is closed
/// afterwards. No third-party dependency.
/// </summary>
internal sealed class BrowserShot : IAsyncDisposable
{
    public static string? FindBrowser() =>
        new[] { "chromium", "chromium-browser", "google-chrome-stable", "google-chrome", "brave", "brave-browser" }
            .Select(LinuxSplit.Visual.ProcessCaptureSource.FindTool).FirstOrDefault(p => p is not null);

    private readonly Process _proc;
    private readonly string _profile;
    private readonly int _port;
    private readonly Cdp _page;
    private readonly List<Cdp> _frames = [];

    private BrowserShot(Process proc, string profile, int port, Cdp page) { _proc = proc; _profile = profile; _port = port; _page = page; }

    private static void RequireLocal(string url)
    {
        if (!url.StartsWith("http://127.0.0.1:", StringComparison.Ordinal) && !url.StartsWith("http://localhost:", StringComparison.Ordinal))
            throw new ArgumentException("Only local URLs are opened.");
    }

    /// <summary>Starts the browser with one page of the given size (transparent default background).</summary>
    public static async Task<BrowserShot> Open(int width, int height)
    {
        string browser = FindBrowser() ?? throw new InvalidOperationException("No Chromium-based browser found.");
        string profile = Path.Combine(Path.GetTempPath(), $"lxs-browsershot-{Environment.ProcessId}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(profile);
        var psi = new ProcessStartInfo(browser) { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (var a in new[] { "--headless=new", "--no-first-run", "--no-default-browser-check", "--disable-gpu", "--disable-extensions", "--mute-audio",
                     $"--user-data-dir={profile}", "--remote-debugging-port=0", $"--window-size={width},{height}", "about:blank" })
            psi.ArgumentList.Add(a);
        var proc = Process.Start(psi)!;
        _ = proc.StandardError.ReadToEndAsync();
        _ = proc.StandardOutput.ReadToEndAsync();
        try
        {
            string portFile = Path.Combine(profile, "DevToolsActivePort");
            for (int i = 0; i < 600 && !File.Exists(portFile); i++) await Task.Delay(50);  // up to 30 s: a cold first start on CI runners can exceed 10 s
            await Task.Delay(100);
            int port = int.Parse(File.ReadAllLines(portFile)[0]);
            JsonArray targets = [];
            for (int i = 0; i < 50; i++)
            {
                targets = await Targets(port);
                if (targets.Any(t => (string?)t!["type"] == "page")) break;
                await Task.Delay(100);
            }
            var page = await Cdp.Connect((string)targets.First(t => (string?)t!["type"] == "page")!["webSocketDebuggerUrl"]!);
            var shot = new BrowserShot(proc, profile, port, page);
            await page.Send("Emulation.setDeviceMetricsOverride", new JsonObject { ["width"] = width, ["height"] = height, ["deviceScaleFactor"] = 1, ["mobile"] = false });
            await page.Send("Emulation.setDefaultBackgroundColorOverride", new JsonObject { ["color"] = new JsonObject { ["r"] = 0, ["g"] = 0, ["b"] = 0, ["a"] = 0 } });
            await page.Send("Page.enable");
            return shot;
        }
        catch
        {
            Kill(proc, profile);
            throw;
        }
    }

    private static async Task<JsonArray> Targets(int port)
    {
        using var http = new HttpClient();
        return JsonNode.Parse(await http.GetStringAsync($"http://127.0.0.1:{port}/json/list"))!.AsArray();
    }

    /// <summary>Runs <paramref name="source"/> in every new document of the page (before its own scripts).</summary>
    public Task AddInitScript(string source) => _page.Send("Page.addScriptToEvaluateOnNewDocument", new JsonObject { ["source"] = source });

    public async Task Navigate(string url)
    {
        RequireLocal(url);
        await _page.Send("Page.navigate", new JsonObject { ["url"] = url });
    }

    public async Task<byte[]> Screenshot()
    {
        var r = await _page.Send("Page.captureScreenshot", new JsonObject { ["format"] = "png", ["captureBeyondViewport"] = false });
        return Convert.FromBase64String((string)r!["data"]!);
    }

    /// <summary>Evaluates an expression in the page (awaits promises) and returns its JSON value.</summary>
    public Task<JsonNode?> Evaluate(string expression) => Evaluate(_page, expression, null);

    /// <summary>
    /// Evaluates an expression in the child frame whose URL starts with <paramref name="urlPrefix"/> — in an isolated
    /// world (shares the DOM, not the frame's scripts). Works for in-process and out-of-process (sandboxed) frames.
    /// </summary>
    public async Task<JsonNode?> EvaluateInFrame(string urlPrefix, string expression)
    {
        RequireLocal(urlPrefix);
        // Out-of-process frames (site-isolated sandboxed iframes) are separate DevTools targets.
        foreach (var t in await Targets(_port))
            if ((string?)t!["type"] == "iframe" && ((string?)t["url"])?.StartsWith(urlPrefix, StringComparison.Ordinal) == true)
            {
                var frame = await Cdp.Connect((string)t["webSocketDebuggerUrl"]!);
                _frames.Add(frame);
                var tree = await frame.Send("Page.getFrameTree");
                return await Evaluate(frame, expression, (string)tree!["frameTree"]!["frame"]!["id"]!);
            }
        var root = await _page.Send("Page.getFrameTree");
        var child = (root!["frameTree"]!["childFrames"] as JsonArray ?? [])
            .Select(c => c!["frame"]!).FirstOrDefault(f => ((string?)f["url"])?.StartsWith(urlPrefix, StringComparison.Ordinal) == true)
            ?? throw new InvalidOperationException("frame not found: " + urlPrefix);
        return await Evaluate(_page, expression, (string)child["id"]!);
    }

    private static async Task<JsonNode?> Evaluate(Cdp cdp, string expression, string? frameId)
    {
        var p = new JsonObject { ["expression"] = expression, ["returnByValue"] = true, ["awaitPromise"] = true };
        if (frameId is not null)
        {
            var world = await cdp.Send("Page.createIsolatedWorld", new JsonObject { ["frameId"] = frameId, ["worldName"] = "lxs-test" });
            p["contextId"] = (int)world!["executionContextId"]!;
        }
        var r = await cdp.Send("Runtime.evaluate", p);
        if (r!["exceptionDetails"] is { } ex) throw new InvalidOperationException("script error: " + ex.ToJsonString());
        return r["result"]!["value"]?.DeepClone();
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var f in _frames) await f.DisposeAsync();
        await _page.DisposeAsync();
        Kill(_proc, _profile);
    }

    private static void Kill(Process proc, string profile)
    {
        try { proc.Kill(entireProcessTree: true); proc.WaitForExit(5000); } catch (InvalidOperationException) { }
        proc.Dispose();
        try { Directory.Delete(profile, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    /// <summary>Opens <paramref name="url"/> and takes a PNG screenshot after each delay in <paramref name="delaysMs"/> (then calls <paramref name="afterShot"/>).</summary>
    public static async Task<List<byte[]>> Capture(string url, int width, int height, int[] delaysMs, Func<int, Task>? afterShot = null)
    {
        RequireLocal(url);
        await using var b = await Open(width, height);
        await b.Navigate(url);
        var shots = new List<byte[]>();
        foreach (int delay in delaysMs)
        {
            await Task.Delay(delay);
            shots.Add(await b.Screenshot());
            if (afterShot is not null) await afterShot(shots.Count - 1);
        }
        return shots;
    }

    /// <summary>One DevTools protocol connection (request/response; events are skipped).</summary>
    private sealed class Cdp : IAsyncDisposable
    {
        private readonly ClientWebSocket _socket = new();
        private int _id;

        public static async Task<Cdp> Connect(string ws)
        {
            var c = new Cdp();
            await c._socket.ConnectAsync(new Uri(ws), CancellationToken.None);
            return c;
        }

        public async Task<JsonNode?> Send(string method, JsonObject? p = null)
        {
            int my = ++_id;
            var msg = new JsonObject { ["id"] = my, ["method"] = method, ["params"] = p ?? new JsonObject() };
            await _socket.SendAsync(Encoding.UTF8.GetBytes(msg.ToJsonString()), WebSocketMessageType.Text, true, CancellationToken.None);
            var buffer = new byte[1 << 16];
            while (true)
            {
                using var ms = new MemoryStream();
                WebSocketReceiveResult r;
                do { r = await _socket.ReceiveAsync(buffer, CancellationToken.None); ms.Write(buffer, 0, r.Count); } while (!r.EndOfMessage);
                var node = JsonNode.Parse(ms.ToArray());
                if ((int?)node?["id"] == my) return node!["error"] is { } err ? throw new InvalidOperationException(err.ToJsonString()) : node["result"];
            }
        }

        public async ValueTask DisposeAsync()
        {
            try { await _socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "", CancellationToken.None); } catch (WebSocketException) { }
            _socket.Dispose();
        }
    }
}
