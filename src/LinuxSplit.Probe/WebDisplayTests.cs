using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using LinuxSplit.Configuration;
using LinuxSplit.Layout;
using LinuxSplit.Timing;
using LinuxSplit.Web;

/// <summary>Phase 7: display server, protocol, synchronisation, displays, themes and security (isolated temp data).</summary>
internal static class WebDisplayTests
{
    private static int _failures;

    private static void Check(bool ok, string what)
    {
        if (ok) return;
        _failures++;
        Console.Error.WriteLine("FAIL: web: " + what);
    }

    private sealed class Source(TimerEngine engine, LayoutDocument active) : IDisplaySource
    {
        public TimerDisplayState State() => engine.Snapshot();
        public double NowMs => engine.Clock.Now.TotalMilliseconds;
        public LayoutDocument? Layout(string spec) => spec == "active" ? active : null;
        public AutosplitterInfo? Autosplitter => null;
        public IReadOnlySet<int>? ToggledSections => null;
        public long ImageVersionForTest;
        public long ImageVersion(string path) => ImageVersionForTest;
    }

    private static int FreePortPair()
    {
        for (int i = 0; i < 50; i++)
        {
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            int port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            if (port > 60000) continue;
            try
            {
                var next = new TcpListener(IPAddress.Loopback, port + 1);
                next.Start();
                next.Stop();
                return port;
            }
            catch (SocketException) { }
        }
        throw new InvalidOperationException("no free port pair");
    }

    private static async Task<ClientWebSocket> Connect(int port, string token, string? origin = null)
    {
        var ws = new ClientWebSocket();
        ws.Options.SetRequestHeader("Origin", origin ?? $"http://127.0.0.1:{port}");
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await ws.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/d/{token}/ws"), cts.Token);
        return ws;
    }

    /// <summary>Next message (optionally of a type), or null on timeout/close.</summary>
    private static async Task<JsonObject?> Next(ClientWebSocket ws, string? type = null, int timeoutMs = 3000, List<JsonObject>? all = null)
    {
        var buffer = new byte[1 << 20];
        using var cts = new CancellationTokenSource(timeoutMs);
        try
        {
            while (true)
            {
                int count = 0;
                WebSocketReceiveResult r;
                do
                {
                    r = await ws.ReceiveAsync(new ArraySegment<byte>(buffer, count, buffer.Length - count), cts.Token);
                    count += r.Count;
                } while (!r.EndOfMessage);
                if (r.MessageType == WebSocketMessageType.Close) return null;
                var m = JsonNode.Parse(Encoding.UTF8.GetString(buffer, 0, count))!.AsObject();
                all?.Add(m);
                if (type is null || (string?)m["type"] == type) return m;
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or WebSocketException) { return null; }
    }

    private static Task Send(ClientWebSocket ws, string json) =>
        ws.SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, true, CancellationToken.None);

    internal static int SelfTest()
    {
        _failures = 0;
        string dir = Path.Combine(Path.GetTempPath(), $"lxs-web-test-{Environment.ProcessId}");
        Directory.CreateDirectory(dir);
        try { Run(dir).GetAwaiter().GetResult(); }
        catch (Exception ex) { _failures++; Console.Error.WriteLine("FAIL: web: unexpected " + ex); }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
        if (_failures > 0) return 3;
        Console.WriteLine("PASS: web displays (server lifecycle, host/origin checks, port conflicts, WebSocket snapshots, timing basis without drift, " +
                          "game-time pause, split/undo/skip/reset/finish, multiple independent displays, persistence, subsplits, transparency, " +
                          "read-only command rejection, URL revocation, reconnection, idle traffic, theme validation and sandbox origin, " +
                          "changed background images re-addressed, shutdown).");
        return 0;
    }

    private static async Task Run(string dir)
    {
        var clock = new ManualTimerClock();
        var run = LinuxSplit.Timing.Run.Create("Web Game", "Any%", "-Key", "{Wing}Boss", "Final");
        var engine = new TimerEngine(run, clock);
        var settings = new WebServerSettings { Port = FreePortPair() };
        var main = new WebDisplay { Name = "Main", Layout = "active" };
        var obs = new WebDisplay { Name = "OBS", Layout = "builtin:obs-timer", Transparent = true, Fps = 15, Width = 320, Height = 160 };
        var full = new WebDisplay { Name = "Splits", Layout = "builtin:full-splits", Height = 600 };
        settings.Displays.AddRange([main, obs, full]);
        var active = LayoutDocument.CreateDefault();
        active.Components.Add(new UnsupportedComponent { OriginalPath = "LiveSplit.WorldRecord.dll" });
        var themes = new ThemeStore(Path.Combine(dir, "themes"));
        var source = new Source(engine, active);
        var server = new DisplayServer(source, () => settings, themes);
        server.Start();
        int port = settings.Port;
        using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };

        // ---- HTTP ----
        var page = await http.GetAsync($"/d/{main.Token}/");
        string html = await page.Content.ReadAsStringAsync();
        string csp = page.Headers.TryGetValues("Content-Security-Policy", out var v) ? string.Join("", v) : "";
        Check(page.StatusCode == HttpStatusCode.OK && html.Contains("lxs-boot") && html.Contains("\"snapshot\"") && csp.Contains("connect-src 'self'") &&
              csp.Contains("script-src 'self'") && !csp.Contains("unsafe-eval"), $"display page with inlined snapshot and CSP ({page.StatusCode})");
        Check((await http.GetAsync("/d/00000000000000000000000000000000/")).StatusCode == HttpStatusCode.NotFound, "unknown display URLs are 404");
        Check((await http.GetAsync("/")).Content.ReadAsStringAsync().Result.Contains("display server") && !(await http.GetStringAsync("/")).Contains(main.Token),
            "the index does not list display URLs");
        Check((await http.PostAsync($"/d/{main.Token}/", new StringContent("x"))).StatusCode == HttpStatusCode.MethodNotAllowed, "only GET");
        Check((await http.GetAsync("/assets/display.js")).StatusCode == HttpStatusCode.OK && (await http.GetAsync("/assets/fonts/JetBrainsMono-Regular.ttf")).StatusCode == HttpStatusCode.OK,
            "assets are served locally (no CDN)");
        var rebind = new HttpRequestMessage(HttpMethod.Get, $"/d/{main.Token}/");
        rebind.Headers.Host = "evil.example";
        Check((await http.SendAsync(rebind)).StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.BadRequest or HttpStatusCode.NotFound,
            "foreign Host names are refused in localhost mode (DNS rebinding)");

        // ---- port conflict ----
        var second = new DisplayServer(new Source(engine, active), () => settings, themes);
        string? conflict = null;
        try { second.Start(); } catch (DisplayServerException ex) { conflict = ex.Message; }
        Check(conflict?.Contains("not available") == true && !second.Running, $"a used port gives a clear error ({conflict})");

        // ---- WebSocket ----
        bool refused = false;
        try { (await Connect(port, main.Token, "http://evil.example")).Dispose(); } catch (WebSocketException) { refused = true; }
        Check(refused, "WebSockets from other origins are refused");

        using var ws = await Connect(port, main.Token);
        var first = await Next(ws, "snapshot");
        Check(first?["timer"]?["phase"]?.ToString() == "NotRunning" && (string?)first?["layout"]?["kind"] == "layout" &&
              first?["layout"]?["report"]?.AsArray().Any(r => r!.ToString().Contains("LiveSplit.WorldRecord.dll")) == true,
            "a new connection gets the full snapshot, including the compatibility report");

        clock.Advance(TimeSpan.FromSeconds(1));
        engine.Execute(TimerCommand.Start);
        server.NotifyChanged();
        // A snapshot forced by an earlier change can still be on its way: the first Running one is the start.
        var started = await Next(ws, "snapshot");
        for (int stale = 0; stale < 3 && started?["timer"]?["phase"]?.ToString() == "NotRunning"; stale++) started = await Next(ws, "snapshot");
        var basis = started?["timer"]?["basis"];
        Check(started?["timer"]?["phase"]?.ToString() == "Running" && (bool?)basis?["realRunning"] == true && (double?)basis?["realMs"] == 0,
            $"start is pushed immediately with the timing basis ({started?["timer"]?["phase"]}, {basis?.ToJsonString()})");
        clock.Advance(TimeSpan.FromMilliseconds(5000));
        var hb = await Next(ws, "hb", 2500);
        double elapsed = (double)hb!["now"]! - (double)basis!["monotonicMs"]!;
        Check(Math.Abs((double)basis["realMs"]! + elapsed - engine.CurrentTime.RealTime!.Value.TotalMilliseconds) < 0.001,
            "basis + (server now − basis time) equals the engine's time exactly (no drift)");

        engine.Execute(TimerCommand.InitializeGameTime, CommandSource.Asl);
        engine.Execute(TimerCommand.PauseGameTime, CommandSource.Asl);
        server.NotifyChanged();
        var paused = await Next(ws, "snapshot");
        Check((bool?)paused?["timer"]?["basis"]?["gameRunning"] == false && (bool?)paused?["timer"]?["basis"]?["gameTimePaused"] == true &&
              (bool?)paused?["timer"]?["basis"]?["realRunning"] == true, "load removal: game time stops, real time runs");
        engine.Execute(TimerCommand.ResumeGameTime, CommandSource.Asl);

        async Task<JsonObject?> After(TimerCommand command)
        {
            clock.Advance(TimeSpan.FromMilliseconds(300));
            engine.Execute(command);
            server.NotifyChanged();
            return await Next(ws, "snapshot");
        }
        var split = await After(TimerCommand.Split);
        var undo = await After(TimerCommand.UndoSplit);
        var skip = await After(TimerCommand.SkipSplit);
        Check((int?)split?["state"]?["currentSplitIndex"] == 1 && (int?)undo?["state"]?["currentSplitIndex"] == 0 && (int?)skip?["state"]?["currentSplitIndex"] == 1,
            "split, undo and skip are synchronised");
        await After(TimerCommand.Split);
        var finish = await After(TimerCommand.Split);
        Check(finish?["timer"]?["phase"]?.ToString() == "Ended" && finish?["state"]?["recentEvents"]?.AsArray().Any(e => (string?)e!["kind"] == "Finish") == true,
            "finish is synchronised with its event");
        var reset = await After(TimerCommand.Reset);
        Check(reset?["timer"]?["phase"]?.ToString() == "NotRunning", "reset is synchronised");

        // ---- multiple independent displays ----
        using var wsObs = await Connect(port, obs.Token);
        using var wsFull = await Connect(port, full.Token);
        var o = await Next(wsObs, "snapshot");
        var f = await Next(wsFull, "snapshot");
        Check(o?["layout"]?["components"]?.AsArray().Count == 2 && f?["layout"]?["components"]?.AsArray().Count == 5 &&
              (bool?)o?["display"]?["transparent"] == true && o?["layout"]?["background"] is null && (int?)o?["display"]?["fps"] == 15 &&
              (bool?)f?["display"]?["transparent"] == false && f?["layout"]?["background"] is not null,
            "displays have independent layouts, transparency and frame rates");
        Check(f?["layout"]?["components"]?[1]?["rows"]?.AsArray().Any(r => r!["section"] is not null) == true &&
              f?["layout"]?["components"]?[1]?["rows"]?.AsArray().Any(r => r!["cells"]!.AsArray().Any(c => (string?)c!["t"] == "Key")) == true,
            "subsplit sections render with clean names");
        Check(o?["layout"]?["components"]?[0]?["rows"]?[0]?["cells"]?.AsArray().Any(c => (string?)c!["r"] == "timer" && c["d"] is not null) == true,
            "timer cells carry their source and decimals for local animation");

        var json = new AppSettings { Web = settings }.ToJson();
        var back = AppSettings.FromJson(json).Web;
        Check(back.Displays.Count == 3 && back.Displays[1].Token == obs.Token && back.Displays[1].Transparent && back.Displays[1].Fps == 15 && back.Port == port &&
              new AppSettings { Web = settings }.WithoutMachineSpecific().Web.Displays.Count == 0, "display settings persist; exports do not include URLs");

        // ---- read-only: commands are refused ----
        var before = engine.Phase;
        var replies = new List<JsonObject>();
        for (int i = 0; i < 3; i++) await Send(ws, """{"type":"command","command":"Split"}""");
        await Next(ws, "never", 1500, replies);
        Check(replies.Count(r => (string?)r["type"] == "error") >= 1 && ws.State != WebSocketState.Open && engine.Phase == before,
            $"timer commands over the display socket are refused and the socket is closed ({ws.State})");
        using var ws2 = await Connect(port, main.Token);
        Check(await Next(ws2, "snapshot") is not null, "reconnecting gets a full snapshot immediately");

        // ---- traffic ----
        var idle = new List<JsonObject>();
        await Next(wsObs, "never", 2200, idle);
        Check(idle.Count is >= 1 and <= 4 && idle.All(m => (string?)m["type"] == "hb"), $"idle displays only get heartbeats ({idle.Count} messages in 2.2 s)");

        // ---- revocation ----
        string oldToken = obs.Token;
        obs.Token = WebDisplay.NewToken();
        var closed = await Next(wsObs, "never", 2000);
        Check(closed is null && (await http.GetAsync($"/d/{oldToken}/")).StatusCode == HttpStatusCode.NotFound, "regenerating a URL revokes the old one and disconnects it");

        // ---- themes ----
        string Zip(string name, params (string Path, string Content)[] files)
        {
            string path = Path.Combine(dir, name);
            using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
            foreach (var (p, c) in files)
            {
                using var w = new StreamWriter(zip.CreateEntry(p).Open());
                w.Write(c);
            }
            return path;
        }
        const string Manifest = """{"lxsTheme":1,"name":"Neon Test","entry":"index.html","options":[{"key":"accent","label":"Accent","default":"#ff2a3d"}]}""";
        var theme = themes.Import(Zip("ok.zip", ("manifest.json", Manifest), ("index.html", "<script src=\"/api/v1/lxs.js\"></script>"), ("css/style.css", "body{}")));
        string Rejected(string zip) { try { themes.Import(zip); return ""; } catch (ThemePackageException ex) { return ex.Message; } }
        Check(theme.Options.Count == 1 && themes.List().Count == 1, "a valid theme package installs");
        Check(Rejected(Zip("trav.zip", ("manifest.json", Manifest), ("index.html", "x"), ("../evil.html", "x"))).Contains("Unsafe") &&
              Rejected(Zip("exe.zip", ("manifest.json", Manifest), ("index.html", "x"), ("run.sh", "rm -rf /"))).Contains("not allowed") &&
              Rejected(Zip("noman.zip", ("index.html", "x"))).Contains("manifest") &&
              Rejected(Zip("hidden.zip", ("manifest.json", Manifest), ("index.html", "x"), (".htaccess", "x"))).Contains("Unsafe"),
            "theme packages with traversal, executables, hidden files or no manifest are rejected");
        var themed = new WebDisplay { Name = "Theme", Layout = "theme:" + theme.Id };
        settings.Displays.Add(themed);
        using var themeHttp = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{settings.ThemePort}") };
        var file = await themeHttp.GetAsync($"/t/{themed.Token}/{theme.Id}/index.html");
        string themeCsp = file.Headers.TryGetValues("Content-Security-Policy", out var tv) ? string.Join("", tv) : "";
        Check(file.StatusCode == HttpStatusCode.OK && themeCsp.Contains("sandbox allow-scripts") && themeCsp.Contains("connect-src 'none'") &&
              themeCsp.Contains($"frame-ancestors http://127.0.0.1:{port}"), $"themes are served sandboxed from a separate origin ({themeCsp})");
        Check((await http.GetAsync($"/t/{themed.Token}/{theme.Id}/index.html")).StatusCode == HttpStatusCode.NotFound &&
              (await themeHttp.GetAsync($"/t/{main.Token}/{theme.Id}/index.html")).StatusCode == HttpStatusCode.NotFound &&
              (await themeHttp.GetAsync($"/t/{themed.Token}/{theme.Id}/manifest.json/../../x")).StatusCode == HttpStatusCode.NotFound &&
              (await themeHttp.GetAsync("/api/v1/lxs.js")).StatusCode == HttpStatusCode.OK,
            "theme files only on the theme origin, only for displays using them, no traversal");
        using var wsTheme = await Connect(port, themed.Token);
        var ts = await Next(wsTheme, "snapshot");
        Check((string?)ts?["layout"]?["kind"] == "theme" && ts?["layout"]?["entry"]?.ToString().EndsWith("/index.html") == true && ts?["state"]?["segments"] is not null,
            "theme displays get the full read-only state");

        // ---- background image replaced at the same path (Stage G.4) ----
        string picture = Path.Combine(dir, "background.png");
        File.WriteAllBytes(picture, [0x89, 0x50, 0x4E, 0x47, 1, 2, 3]);
        active.Style.Background = new Background { Kind = BackgroundKind.Image, ImagePath = picture };
        string? Url() => server.BuildSnapshot(main)?["layout"]?["img"]?["u"]?.ToString();
        string? unversioned = Url();
        source.ImageVersionForTest = 2;
        string? after = Url();
        var firstBytes = after is null ? [] : await http.GetByteArrayAsync(after);
        File.WriteAllBytes(picture, [0x89, 0x50, 0x4E, 0x47, 9, 9, 9, 9]);
        source.ImageVersionForTest = 3;
        string? third = Url();
        var newBytes = third is null ? [] : await http.GetByteArrayAsync(third);
        Check(unversioned is not null && !unversioned.Contains('?') && after == unversioned + "?v=2" && third == unversioned + "?v=3" &&
              firstBytes.Length == 7 && newBytes.Length == 8,
            $"a changed background image gets a new address and is served anew ({unversioned} → {after} → {third})");
        active.Style.Background = new Background();

        // ---- shutdown ----
        server.Stop();
        bool portFree;
        try { var l = new TcpListener(IPAddress.Loopback, port); l.Start(); l.Stop(); portFree = true; } catch (SocketException) { portFree = false; }
        Check(!server.Running && server.ClientCount == 0 && portFree && await Next(ws2, "never", 1500) is null, "stopping closes displays and frees the port");
        server.Dispose();
    }
}
