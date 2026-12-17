using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using LinuxSplit.Configuration;
using LinuxSplit.Integration;
using LinuxSplit.Timing;
using LinuxSplit.Web;

internal static partial class Phase13Tests
{
    /// <summary>A host around a real engine (manual clock): commands go through the engine's pipeline as Remote.</summary>
    private sealed class Host : ITimerHost
    {
        public readonly ManualTimerClock Clock = new();
        public readonly TimerEngine Engine;
        public readonly RunStatistics Stats;
        public DateTimeOffset Now = new(2026, 12, 3, 20, 0, 0, TimeSpan.FromHours(2));
        public Host(string statsPath, params string[] segments)
        {
            var run = Run.Create("Resident Evil Requiem", "Any%", segments.Length > 0 ? segments : ["Hall", "Lab", "Escape"]);
            for (int i = 0; i < run.Segments.Count; i++)
            {
                run.Segments[i].PersonalBestSplitTime = new TimePair(TimeSpan.FromSeconds(10 * (i + 1)), null);
                run.Segments[i].BestSegmentTime = new TimePair(TimeSpan.FromSeconds(9), null);
            }
            run.AttemptCount = 7;
            Engine = new TimerEngine(run, Clock);
            Stats = new RunStatistics(statsPath, () => new RunStatisticsSettings(), () => Now);
            Engine.EventRaised += e =>
            {
                Stats.Record(e, run.GameName, run.CategoryName, [.. run.Segments.Select(s => s.Name)]);
                TimerEvent?.Invoke(e);
            };
        }
        public TimerDisplayState State() => Engine.Snapshot();
        public double NowMs => Clock.Now.TotalMilliseconds;
        public CommandResult Execute(TimerCommand command, TimeSpan? value = null, TimingMethod? method = null) =>
            Engine.Execute(command, CommandSource.Remote, value: value, method: method);
        public CommandResult SelectComparison(string comparison) => Engine.SelectComparison(comparison, CommandSource.Remote);
        public StatisticsSnapshot? Statistics() => Stats.Snapshot(Engine.Run.GameName, Engine.Run.CategoryName);
        public event Action<TimerEvent>? TimerEvent;
        public void Step(TimerCommand c) { Clock.Advance(TimeSpan.FromSeconds(1)); Engine.Execute(c); }
    }

    /// <summary>Runs both servers around a demo engine; starts, splits and resets on a schedule.</summary>
    internal static int Demo(int lsPort, int apiPort, int seconds, string dir)
    {
        var host = new Host(Path.Combine(dir, "stats.json"));
        using var ls = new LiveSplitServer(host, () => new LiveSplitServerSettings { Enabled = true, Port = lsPort, ControlToken = "demo-token" });
        using var api = new IntegrationServer(host, () => new IntegrationApiSettings { Enabled = true, Port = apiPort, ReadToken = "demo-read", ControlToken = "demo-control" });
        ls.Start();
        api.Start();
        Console.WriteLine($"demo: LiveSplit Server on {ls.Port}, integration API on {api.Port} (tokens demo-token / demo-control)");
        var script = new[] { TimerCommand.Start, TimerCommand.Split, TimerCommand.Split, TimerCommand.Reset };
        for (int t = 0; t < seconds; t++)
        {
            Thread.Sleep(1000);
            host.Clock.Advance(TimeSpan.FromSeconds(1));
            if (t % 2 == 1) host.Engine.Execute(script[t / 2 % script.Length]);
        }
        return 0;
    }

    private static void Statistics(string root)
    {
        Check(RunStatistics.DayOf(new DateTimeOffset(2026, 12, 3, 5, 59, 0, TimeSpan.Zero), "06:00") == "2026-12-02" &&
              RunStatistics.DayOf(new DateTimeOffset(2026, 12, 3, 6, 0, 0, TimeSpan.Zero), "06:00") == "2026-12-03" &&
              RunStatistics.DayOf(new DateTimeOffset(2026, 12, 3, 0, 30, 0, TimeSpan.Zero), "00:00") == "2026-12-03" &&
              RunStatistics.DayOf(new DateTimeOffset(2026, 1, 1, 3, 0, 0, TimeSpan.Zero), "06:00") == "2025-12-31" &&
              RunStatistics.DayOf(new DateTimeOffset(2026, 12, 3, 5, 0, 0, TimeSpan.Zero), "bogus") == "2026-12-02", "statistics days roll over at the configured time (default 06:00)");
        string path = Path.Combine(root, "stats", "run-statistics.json");
        var host = new Host(path);
        host.Now = new DateTimeOffset(2026, 12, 3, 23, 30, 0, TimeSpan.FromHours(2));
        host.Step(TimerCommand.Start); host.Step(TimerCommand.Split); host.Step(TimerCommand.Reset);          // reset on "Lab"
        host.Now = host.Now.AddHours(2); // 01:30 the next calendar day: still the same statistics day
        host.Step(TimerCommand.Start); host.Step(TimerCommand.Split); host.Step(TimerCommand.Split); host.Step(TimerCommand.Split); // finished
        host.Step(TimerCommand.Reset);                                                                          // after finishing: not a reset
        var s = host.Stats.Snapshot("Resident Evil Requiem", "Any%");
        Check(s.Day == "2026-12-03" && s.Run is { Attempts: 2, Resets: 1, Completed: 1, LastResetSplitIndex: 1, LastResetSplitName: "Lab" },
            $"attempts, resets (not after finishing), completed runs and the last reset split ({s.Day} {s.Run.Attempts}/{s.Run.Resets}/{s.Run.Completed} {s.Run.LastResetSplitName})");
        Check(s.Run.PersonalBests == 1 && s.Run.Golds >= 0, "personal bests are counted");
        var reloaded = new RunStatistics(path, () => new RunStatisticsSettings(), () => host.Now);
        var r = reloaded.Snapshot("Resident Evil Requiem", "Any%");
        Check(r.Run.Attempts == 2 && r.Run.Resets == 1 && r.Run.Completed == 1 && r.Run.LastResetSplitName == "Lab", "statistics survive a restart");
        var other = new RunStatistics(path, () => new RunStatisticsSettings(), () => host.Now);
        var otherHost = new Host(Path.Combine(root, "stats", "unused.json"));
        otherHost.Engine.EventRaised += e => other.Record(e, "Other Game", "100%", ["a", "b", "c"]);
        otherHost.Step(TimerCommand.Start);
        var all = other.Snapshot("Other Game", "100%");
        Check(all.Run.Attempts == 1 && all.AllGames.Attempts == 3 && all.AllGames.LastResetSplitName == "Lab", "per run and all games together");
        var nextDay = new RunStatistics(path, () => new RunStatisticsSettings(), () => new DateTimeOffset(2026, 12, 4, 7, 0, 0, TimeSpan.FromHours(2)));
        Check(nextDay.Snapshot("Resident Evil Requiem", "Any%").Run.Attempts == 0 && nextDay.History(5).Count >= 2, "a new day starts at zero; earlier days stay in the history");
        var late = new RunStatistics(path, () => new RunStatisticsSettings { RolloverTime = "08:00" }, () => new DateTimeOffset(2026, 12, 4, 7, 0, 0, TimeSpan.FromHours(2)));
        Check(late.Snapshot("Resident Evil Requiem", "Any%").Run.Attempts == 2, "a later rollover keeps 07:00 in the previous day");
        File.WriteAllText(Path.Combine(root, "stats", "bad.json"), "{ not json");
        Check(new RunStatistics(Path.Combine(root, "stats", "bad.json"), () => new RunStatisticsSettings()).Snapshot("x", "y").Run.Attempts == 0, "a damaged file does not crash");
        var off = new RunStatistics(Path.Combine(root, "stats", "off.json"), () => new RunStatisticsSettings { Enabled = false });
        off.Record(new TimerEvent(1, TimerEventKind.Start, CommandSource.Manual, 0, TimePair.Empty, TimeSpan.Zero), "g", "c", ["a"]);
        Check(off.Snapshot("g", "c").Run.Attempts == 0 && !File.Exists(Path.Combine(root, "stats", "off.json")), "statistics can be turned off");
        reloaded.ResetToday();
        Check(reloaded.Snapshot("Resident Evil Requiem", "Any%").Run.Attempts == 0, "today's statistics can be cleared");
    }

    private static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        int port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    private sealed class LineClient : IDisposable
    {
        public readonly TcpClient Tcp = new();
        private NetworkStream? _s;
        private readonly StringBuilder _pending = new();
        public LineClient(int port) { Tcp.Connect(IPAddress.Loopback, port); _s = Tcp.GetStream(); _s.ReadTimeout = 1500; }
        public void Send(string line) => _s!.Write(Encoding.UTF8.GetBytes(line + "\r\n"));
        public string? Ask(string line) { Send(line); return Read(); }
        public string? Read(int timeoutMs = 1500)
        {
            var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            var buf = new byte[1024];
            while (DateTime.UtcNow < deadline)
            {
                string text = _pending.ToString();
                int nl = text.IndexOf("\r\n", StringComparison.Ordinal);
                if (nl >= 0) { _pending.Remove(0, nl + 2); return text[..nl]; }
                try
                {
                    _s!.ReadTimeout = Math.Max(1, (int)(deadline - DateTime.UtcNow).TotalMilliseconds);
                    int n = _s.Read(buf);
                    if (n == 0) return null;
                    _pending.Append(Encoding.UTF8.GetString(buf, 0, n));
                }
                catch (IOException) { return null; }
            }
            return null;
        }
        public bool Closed()
        {
            try { _s!.ReadTimeout = 1500; return _s.Read(new byte[1]) == 0; } catch (IOException) { return true; }
        }
        public void Dispose() => Tcp.Dispose();
    }

    private static void LiveSplitServerTests(string root)
    {
        var host = new Host(Path.Combine(root, "ls-stats.json"));
        var settings = new LiveSplitServerSettings { Enabled = true, Port = FreePort(), ControlToken = "secret-token-123" };
        using var server = new LiveSplitServer(host, () => settings);
        server.Start();
        Check(server.Running && !server.ListeningOnLan && server.Error is null, $"server starts on localhost ({server.Error})");
        using (var c = new LineClient(server.Port))
        {
            Check(c.Ask("ping") == "pong" && c.Ask("getcurrenttimerphase") == "NotRunning" && c.Ask("getsplitindex") == "-1" && c.Ask("getattemptcount") == "7",
                "queries: ping, phase, split index, attempts");
            c.Send("starttimer");
            c.Ask("ping"); // the action is processed before the next reply
            host.Clock.Advance(TimeSpan.FromSeconds(9.5));
            Check(c.Ask("getcurrenttimerphase") == "Running" && c.Ask("getsplitindex") == "0" && c.Ask("getcurrentsplitname") == "Hall" &&
                  c.Ask("getcurrenttime") == "9.50" && c.Ask("getcomparisonsplittime") == "10.00", "starttimer runs through the engine; times in LiveSplit's format");
            c.Send("split");
            c.Ask("ping");
            host.Clock.Advance(TimeSpan.FromSeconds(1));
            Check(c.Ask("getsplitindex") == "1" && c.Ask("getprevioussplitname") == "Hall" && c.Ask("getlastsplittime") == "9.50" && c.Ask("getdelta") == "−0.50" &&
                  c.Ask("getfinaltime") == "30.00" && c.Ask("getbestpossibletime") == "27.50" && c.Ask("getdelta Best Segments") == "+0.50",
                $"split, delta (also against Best Segments), final, best possible ({c.Ask("getbestpossibletime")})");
            c.Send("dance");
            Check(c.Ask("ping") == "pong", "unknown commands get no reply (the next reply is the ping's)");
            c.Send("setgametime not-a-time");
            Check(c.Ask("ping") == "pong", "unknown commands and malformed arguments are ignored; the connection stays usable");
            c.Send("switchto gametime"); c.Ask("ping");
            Check(c.Ask("getcurrenttime") == "-" && host.Engine.Snapshot().TimingMethod == "GameTime", "switchto changes the timing method");
            c.Send("initgametime"); c.Ask("ping");
            host.Clock.Advance(TimeSpan.FromSeconds(1));
            c.Send("setgametime 1:02.50"); c.Ask("ping");
            Check(c.Ask("getcurrentgametime") == "1:02.50", "game time commands");
            c.Send("switchto realtime"); c.Ask("ping");
            host.Clock.Advance(TimeSpan.FromSeconds(1));
            c.Send("reset");
            Check(c.Ask("getcurrenttimerphase") == "NotRunning" && c.Ask("getattemptcount") == "8" && host.Stats.Snapshot("Resident Evil Requiem", "Any%").Run.Resets == 1,
                "reset; attempts and statistics are counted once by the engine");
            using var second = new LineClient(server.Port);
            Check(second.Ask("ping") == "pong" && server.Clients.Count == 2 && server.Clients.All(x => x.Local && x.Permission == ClientPermission.Control),
                "several clients at once, listed with their permission");
            c.Send(new string('x', LiveSplitServer.MaxLine + 10));
            Check(c.Closed(), "over-long lines close the connection");
            Check(second.Ask("ping") == "pong", "other clients are unaffected");
        }
        settings.LocalPermission = ClientPermission.Read;
        using (var c = new LineClient(server.Port))
        {
            c.Send("starttimer");
            Check(c.Ask("getcurrenttimerphase") == "NotRunning" && server.Clients.Any(x => x.Refused == 1), "read-only clients cannot control the timer (refused, counted)");
            Check(c.Ask("auth wrong") == "error: invalid token" && c.Ask("auth secret-token-123") == "authenticated", "authentication with the control token");
            host.Clock.Advance(TimeSpan.FromSeconds(1));
            c.Send("starttimer");
            Check(c.Ask("getcurrenttimerphase") == "Running", "authenticated clients can control the timer");
        }
        using (var c = new LineClient(server.Port))
        {
            for (int i = 0; i < LiveSplitServer.MaxAuthFailures - 1; i++) c.Ask("auth nope" + i);
            c.Send("auth nope");
            c.Read();
            Check(c.Closed(), "repeated wrong tokens close the connection");
        }
        Check(LiveSplitServer.InitialPermission(new LiveSplitServerSettings { LanPermission = ClientPermission.Control }, local: false) == ClientPermission.Read &&
              LiveSplitServer.InitialPermission(new LiveSplitServerSettings { LanPermission = ClientPermission.None }, local: false) == ClientPermission.None &&
              AppSettings.FromJson("""{"liveSplitServer":{"lanPermission":"control"}}""").LiveSplitServer.LanPermission == ClientPermission.Read,
            "LAN clients never get control without the token (also when the settings file says so)");
        Check(LiveSplitServer.Need("split") == ClientPermission.Control && LiveSplitServer.Need("getdelta") == ClientPermission.Read && LiveSplitServer.Need("setsplitname") is null,
            "every command has a permission; splits-editing commands are not supported");
        if (System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
                .SelectMany(n => n.GetIPProperties().UnicastAddresses).Select(a => a.Address)
                .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a)) is { } lan)
        {
            using var t = new TcpClient();
            bool connected;
            try { connected = t.ConnectAsync(lan, server.Port).Wait(1000) && t.Connected; } catch (AggregateException) { connected = false; }
            Check(!connected, $"without LAN access the server is not reachable on {lan}");
        }
        using var busy = new LiveSplitServer(host, () => settings);
        busy.Start();
        Check(!busy.Running && busy.Error!.Contains("in use"), "a port in use is reported");
        server.Stop();
        Check(!server.Running && server.Clients.Count == 0, "stopping disconnects everyone");
    }

    private static async Task IntegrationApiTests(string root)
    {
        var host = new Host(Path.Combine(root, "api-stats.json"));
        var settings = new IntegrationApiSettings { Enabled = true, Port = FreePort(), ReadToken = "read-token-abc", ControlToken = "control-token-xyz" };
        using var server = new IntegrationServer(host, () => settings);
        server.Start();
        Check(server.Running && server.Error is null, $"integration API starts ({server.Error})");
        string baseUrl = $"http://127.0.0.1:{server.Port}/api/v1";
        using var http = new HttpClient();
        async Task<(HttpStatusCode Code, JsonNode? Body)> Get(string url, string? token = null, string? origin = null, string? hostHeader = null)
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            if (token is not null) req.Headers.Authorization = new("Bearer", token);
            if (origin is not null) req.Headers.Add("Origin", origin);
            if (hostHeader is not null) req.Headers.Host = hostHeader;
            using var res = await http.SendAsync(req);
            string text = await res.Content.ReadAsStringAsync();
            JsonNode? body = null;
            try { body = text.Length > 0 ? JsonNode.Parse(text) : null; } catch (System.Text.Json.JsonException) { } // HttpListener's own HTML errors
            return (res.StatusCode, body);
        }
        async Task<(HttpStatusCode Code, JsonNode? Body)> Post(string command, string? token)
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, baseUrl + "/control") { Content = new StringContent($$"""{"command":"{{command}}"}""", Encoding.UTF8, "application/json") };
            if (token is not null) req.Headers.Authorization = new("Bearer", token);
            using var res = await http.SendAsync(req);
            return (res.StatusCode, JsonNode.Parse(await res.Content.ReadAsStringAsync()));
        }
        var info = await Get(baseUrl);
        Check(info.Code == HttpStatusCode.OK && (int?)info.Body?["v"] == 1 && (string?)info.Body?["permission"] == "Read", "version and permission");
        var state = await Get(baseUrl + "/state?splits=1");
        Check(state.Code == HttpStatusCode.OK && (string?)state.Body?["game"] == "Resident Evil Requiem" && (string?)state.Body?["phase"] == "NotRunning" &&
              (int?)state.Body?["splitCount"] == 3 && (int?)state.Body?["attemptCount"] == 7 && state.Body?["splits"]?.AsArray().Count == 3 &&
              (double?)state.Body?["personalBestMs"] == 30000 && state.Body?["stats"]?["run"] is not null, "state: game, phase, splits, PB, attempts, statistics");
        Check((await Post("start", null)).Code == HttpStatusCode.Unauthorized && (await Post("start", "read-token-abc")).Code == HttpStatusCode.Unauthorized &&
              (await Post("start", "wrong")).Code == HttpStatusCode.Forbidden && host.Engine.Phase == RunPhase.NotRunning,
            "control needs the control token (none, read token and wrong token are refused)");
        Check((await Get(baseUrl + "/state", origin: "https://evil.example")).Code == HttpStatusCode.Unauthorized &&
              (await Get(baseUrl + "/state", "read-token-abc", origin: "https://evil.example")).Code == HttpStatusCode.OK,
            "requests from web pages need a token");
        var foreign = (await Get(baseUrl + "/state", hostHeader: "evil.example")).Code;
        Check(foreign is HttpStatusCode.Forbidden or HttpStatusCode.BadRequest or HttpStatusCode.NotFound, $"foreign Host headers are refused (DNS rebinding; {foreign})");

        // Two WebSocket clients receive the same events with the same ids.
        async Task<ClientWebSocket> Connect(string? query = null)
        {
            var ws = new ClientWebSocket();
            await ws.ConnectAsync(new Uri($"ws://127.0.0.1:{server.Port}/api/v1/ws{query}"), CancellationToken.None);
            return ws;
        }
        async Task<JsonNode?> Next(ClientWebSocket ws, string type)
        {
            var buf = new byte[1 << 16];
            using var cts = new CancellationTokenSource(3000);
            while (true)
            {
                WebSocketReceiveResult r;
                try { r = await ws.ReceiveAsync(buf, cts.Token); }
                catch (Exception ex) when (ex is OperationCanceledException or WebSocketException) { return null; }
                if (r.MessageType == WebSocketMessageType.Close) return null;
                var msg = JsonNode.Parse(Encoding.UTF8.GetString(buf, 0, r.Count));
                if ((string?)msg?["type"] == type) return msg;
            }
        }
        var a = await Connect();
        var b = await Connect();
        Check((string?)(await Next(a, "hello"))?["permission"] == "Read" && (await Next(b, "state"))?["splits"] is not null, "WebSocket: hello and the full state on connect");
        var started = await Post("start", "control-token-xyz");
        Check(started.Code == HttpStatusCode.OK && (string?)started.Body?["outcome"] == "Applied" && host.Engine.Phase == RunPhase.Running, "control with the control token");
        var ea = await Next(a, "event");
        var eb = await Next(b, "event");
        Check((string?)ea?["kind"] == "Start" && (string?)ea?["id"] == (string?)eb?["id"] && ((string?)ea?["id"])!.StartsWith(server.Events.Instance + "-"),
            $"both clients get the event with the same stable id ({ea?["id"]})");
        host.Clock.Advance(TimeSpan.FromSeconds(11));
        await Post("split", "control-token-xyz");
        var split = await Next(a, "event");
        Check((string?)split?["kind"] == "Split" && (int?)split?["splitIndex"] == 0 && (string?)split?["splitName"] == "Hall", "split events name the split");
        var stateMsg = await Next(a, "state");
        Check((int?)stateMsg?["splitIndex"] == 1 && (double?)stateMsg?["progress"] > 0.3 && (double?)stateMsg?["deltaMs"] == 1000, "state after the event: split, progress, delta");
        var events = await Get(baseUrl + $"/events?since={ea?["id"]}");
        Check(events.Body?["events"]?.AsArray().Count == 1 && (string?)events.Body?["events"]?[0]?["kind"] == "Split" &&
              (await Get(baseUrl + "/events?since=old-1")).Body?["events"]?.AsArray().Count == 2, "events since an id (unknown ids give everything kept)");
        var resumed = await Connect($"?since={ea?["id"]}");
        Check((string?)(await Next(resumed, "event"))?["kind"] == "Split", "a reconnecting client receives what it missed");
        async Task<JsonNode?> Send(ClientWebSocket ws, string json, string type)
        {
            await ws.SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, true, CancellationToken.None);
            return await Next(ws, type);
        }
        Check((string?)(await Send(a, """{"type":"ping"}""", "pong"))?["type"] == "pong", "ping");
        Check((string?)(await Send(a, """{"type":"control","command":"reset","id":7}""", "result"))?["error"] is not null && host.Engine.Phase == RunPhase.Running,
            "WebSocket control needs the control token");
        var bad = await Send(a, "{ nope", "error");
        Check(bad is not null && a.State == WebSocketState.Open, "malformed messages get an error reply and do not close the connection");
        var controller = await Connect("?token=control-token-xyz");
        host.Clock.Advance(TimeSpan.FromSeconds(1));
        var result = await Send(controller, """{"type":"control","command":"reset","id":"r1"}""", "result");
        Check((string?)result?["outcome"] == "Applied" && (string?)result?["id"] == "r1" && host.Engine.Phase == RunPhase.NotRunning, "WebSocket control with the token");
        var stats = await Get(baseUrl + "/stats");
        Check((int?)stats.Body?["run"]?["attempts"] == 1 && (int?)stats.Body?["run"]?["resets"] == 1 && (string?)stats.Body?["run"]?["lastResetSplitName"] == "Lab",
            "statistics endpoint");
        await a.SendAsync(new byte[IntegrationServer.MaxBody + 10], WebSocketMessageType.Text, true, CancellationToken.None);
        Check(await Next(a, "never") is null || a.State != WebSocketState.Open, "oversized messages close the connection");
        settings.LocalPermission = ClientPermission.None;
        Check((await Get(baseUrl + "/state")).Code == HttpStatusCode.Unauthorized && (await Get(baseUrl + "/state", "read-token-abc")).Code == HttpStatusCode.OK,
            "local reading can require a token");
        for (int i = 0; i < 10; i++) await Get(baseUrl + "/state", "guess" + i);
        Check((await Get(baseUrl + "/state", "read-token-abc")).Code == (HttpStatusCode)429, "repeated wrong tokens are locked out for a while");
        foreach (var ws in new[] { b, resumed, controller }) ws.Abort();
        server.Stop();
        Check(!server.Running, "the API stops");
        _ = bad;
    }

    private static async Task ThemeStatistics(string root)
    {
        if (BrowserShot.FindBrowser() is null) { Console.WriteLine("SKIP: phase13 theme statistics in a browser (no Chromium-based browser installed)"); return; }
        var host = new Host(Path.Combine(root, "theme-stats.json"));
        host.Step(TimerCommand.Start); host.Step(TimerCommand.Reset);
        string dir = Path.Combine(root, "theme");
        Directory.CreateDirectory(dir);
        string zip = Path.Combine(dir, "t.zip");
        using (var z = ZipFile.Open(zip, ZipArchiveMode.Create))
            foreach (var (name, text) in new[]
                     {
                         ("manifest.json", """{ "lxsTheme": 1, "name": "Stats Theme", "version": "1.0.0", "entry": "index.html" }"""),
                         ("index.html", """<!doctype html><html><body><div id="s">none</div><div id="api"></div><script src="/api/v1/lxs.js"></script><script src="t.js"></script></body></html>"""),
                         ("t.js", """LinuXSplit.onStats(s => { document.getElementById("s").textContent = s ? s.run.attempts + "/" + s.run.resets + "/" + s.day : "off"; document.getElementById("api").textContent = typeof LinuXSplit.onFrame + "/" + typeof LinuXSplit.stats + "/" + LinuXSplit.apiVersion; });"""),
                     })
            { using var w = new StreamWriter(z.CreateEntry(name).Open()); w.Write(text); }
        var themes = new ThemeStore(Path.Combine(dir, "store"));
        string themeId = themes.Import(zip).Id;
        var webSettings = new WebServerSettings { Port = WebTransparencyTests.FreePortPair() };
        var display = new WebDisplay { Name = "Stats", Layout = "theme:" + themeId };
        webSettings.Displays.Add(display);
        var source = new StatsSource(host);
        var server = new DisplayServer(source, () => webSettings, themes);
        server.Start();
        try
        {
            await using var b = await BrowserShot.Open(300, 120);
            await b.Navigate(server.DisplayUrl(display));
            await Task.Delay(1500);
            string origin = $"http://127.0.0.1:{webSettings.Port + 1}/";
            string first = (string)(await b.EvaluateInFrame(origin, "document.getElementById('s').textContent"))!;
            host.Step(TimerCommand.Start);
            server.NotifyChanged();
            await Task.Delay(800);
            string second = (string)(await b.EvaluateInFrame(origin, "document.getElementById('s').textContent"))!;
            string api = (string)(await b.EvaluateInFrame(origin, "document.getElementById('api').textContent"))!;
            Check(first == "1/1/2026-12-03" && second == "2/1/2026-12-03" && api == "function/object/1",
                $"themes read the statistics in the sandbox and get updates; the existing API is unchanged ({first} → {second}, {api})");
        }
        finally { server.Dispose(); }
    }

    private sealed class StatsSource(Host host) : IDisplaySource
    {
        public TimerDisplayState State() => host.Engine.Snapshot();
        public double NowMs => host.Clock.Now.TotalMilliseconds;
        public LinuxSplit.Layout.LayoutDocument? Layout(string spec) => null;
        public LinuxSplit.Layout.AutosplitterInfo? Autosplitter => null;
        public IReadOnlySet<int>? ToggledSections => null;
        public JsonObject? Statistics => IntegrationModel.Stats(host.Statistics()!);
    }
}
