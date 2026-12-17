using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using LinuxSplit.Asl;
using LinuxSplit.Configuration;
using LinuxSplit.Layout;
using LinuxSplit.Timing;

namespace LinuxSplit.Desktop;

/// <summary>
/// <c>linuxsplit --self-test [--screenshot file.png]</c>: headless UI regression test (no display needed, runs in CI).
/// </summary>
public static partial class DesktopSelfTest
{
    /// <summary>Waits for a task while processing UI jobs (the test runs on the UI thread).</summary>
    private static T Pump<T>(Task<T> task)
    {
        Pump((Task)task);
        return task.Result;
    }

    private static void Pump(Task task)
    {
        var until = DateTime.UtcNow.AddSeconds(60);
        while (!task.IsCompleted && DateTime.UtcNow < until)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(5);
        }
        if (!task.IsCompleted) throw new TimeoutException("UI test step did not finish within 60 s.");
    }

    /// <summary>Regression for the settings tree: every level visible and expandable, dimming, reload keeps expansion.</summary>
    private const string WasmFixture = """
        (module
          (import "env" "timer_get_state" (func $state (result i32)))
          (import "env" "timer_start" (func $start))
          (import "env" "user_settings_add_bool" (func $bool (param i32 i32 i32 i32 i32) (result i32)))
          (import "env" "user_settings_add_title" (func $title (param i32 i32 i32 i32 i32)))
          (import "env" "user_settings_add_choice" (func $choice (param i32 i32 i32 i32 i32 i32)))
          (import "env" "user_settings_add_choice_option" (func $option (param i32 i32 i32 i32 i32 i32) (result i32)))
          (import "env" "user_settings_add_text_input" (func $text (param i32 i32 i32 i32 i32 i32)))
          (import "env" "user_settings_add_file_select" (func $file (param i32 i32 i32 i32)))
          (memory (export "memory") 1)
          (data (i32.const 0) "autoStart automaticallymodeModeabMode AMode BheadGeneralnameNamexsaveSave file")
          (global $init (mut i32) (i32.const 0))
          (global $auto (mut i32) (i32.const 0))
          (func (export "update")
            (if (i32.eqz (global.get $init)) (then
              (call $title (i32.const 45) (i32.const 4) (i32.const 49) (i32.const 7) (i32.const 0))
              (global.set $auto (call $bool (i32.const 0) (i32.const 4) (i32.const 4) (i32.const 19) (i32.const 1)))
              (call $choice (i32.const 23) (i32.const 4) (i32.const 27) (i32.const 4) (i32.const 31) (i32.const 1))
              (drop (call $option (i32.const 23) (i32.const 4) (i32.const 31) (i32.const 1) (i32.const 33) (i32.const 6)))
              (drop (call $option (i32.const 23) (i32.const 4) (i32.const 32) (i32.const 1) (i32.const 39) (i32.const 6)))
              (call $text (i32.const 56) (i32.const 4) (i32.const 60) (i32.const 4) (i32.const 64) (i32.const 1))
              (call $file (i32.const 65) (i32.const 4) (i32.const 69) (i32.const 9))
              (global.set $init (i32.const 1))))
            (if (i32.and (i32.eqz (call $state)) (global.get $auto)) (then (call $start)))))
        """;

    /// <summary>Phase 7 in the app: server via the controller, Web Display Manager controls, live display, cleanup.</summary>
    private static void WebDisplays(string root, Action<bool, string> check, string[] args)
    {
        string dir = Path.Combine(root, "web");
        int port = 0;
        for (int i = 0; i < 20 && port == 0; i++)
        {
            var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            probe.Start();
            int p = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            if (p < 60000) port = p;
        }
        var config = new ConfigStore(Path.Combine(dir, "config"));
        var pre = config.LoadSettings();
        pre.Web.Port = port;
        pre.Run = new RunDefinition { Game = "Web Game", Category = "Any%", Segments = ["A", "B"] };
        config.SaveSettings(pre);
        using (var app = new AppController(config, new AutosplitterStore(Path.Combine(dir, "data"), Path.Combine(dir, "cache"), (_, _) => throw new IOException("offline"))))
        {
            check(!app.WebServer.Running, "the display server is off by default");
            check(app.StartWebServer() is null && app.WebServer.Running && app.Settings.Web.Enabled, "the display server starts from the app");
            var window = new WebDisplayWindow(app);
            window.Show();
            var add = app.AddDisplay("OBS overlay", "builtin:obs-timer");
            window.RefreshList(add.Id);
            window.Transparent.IsChecked = true;
            window.Fps.SelectedIndex = 2; // 15 FPS
            window.DisplayWidth.Value = 400;
            window.SaveDetails();
            var saved = config.LoadSettings().Web.Displays.Single();
            check(saved is { Name: "OBS overlay", Layout: "builtin:obs-timer", Transparent: true, Fps: 15, Width: 400 } && window.Url.Text?.Contains(saved.Token) == true,
                $"the Web Display Manager edits and saves one display ({saved.Fps}, {saved.Width})");
            var second = app.AddDisplay("Splits", "active");
            app.UpdateDisplay(second.Id, d => d.Fps = 60);
            check(app.Settings.Web.Displays.First(d => d.Id == add.Id).Fps == 15, "changing one display does not change another");

            using var http = new HttpClient();
            var page = Pump(http.GetAsync(app.WebServer.DisplayUrl(app.Settings.Web.Displays[1])));
            check(page.StatusCode == System.Net.HttpStatusCode.OK, "the display page is served");
            using var ws = new System.Net.WebSockets.ClientWebSocket();
            ws.Options.SetRequestHeader("Origin", $"http://127.0.0.1:{port}");
            Pump(ws.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/d/{second.Token}/ws"), CancellationToken.None));
            string Receive()
            {
                var buffer = new byte[1 << 20];
                using var cts = new CancellationTokenSource(3000);
                try
                {
                    while (true)
                    {
                        var r = Pump(ws.ReceiveAsync(buffer, cts.Token));
                        string text = System.Text.Encoding.UTF8.GetString(buffer, 0, r.Count);
                        if (text.Contains("\"snapshot\"")) return text;
                    }
                }
                catch (OperationCanceledException) { return ""; }
            }
            check(Receive().Contains("\"NotRunning\""), "a browser display gets the app's state");
            Thread.Sleep(200);
            app.Engine.Execute(TimerCommand.Start);
            check(Receive().Contains("\"Running\""), "timer events reach browser displays");
            Thread.Sleep(200);
            app.Engine.Execute(TimerCommand.Reset);
            string? copied = app.CopyBuiltinLayout("classic");
            check(copied is not null && app.Store.ListLayouts().Contains(copied), "a built-in web layout can be copied for editing");
            if (args is ["--screenshot", var png])
#pragma warning disable CS0618 // test PNG, encoder options not needed
                using (var file = File.Create(Path.ChangeExtension(png, null) + "-web-displays.png")) window.CaptureRenderedFrame()?.Save(file);
#pragma warning restore CS0618
            window.Close();
            app.StopWebServer();
            check(!app.WebServer.Running && !config.LoadSettings().Web.Enabled, "the server stops and stays off");
            app.StartWebServer();
        }
        bool free;
        try { var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, port); l.Start(); l.Stop(); free = true; }
        catch (System.Net.Sockets.SocketException) { free = false; }
        check(free, "closing the app releases the display server port");
    }

    private static bool Exited(int pid)
    {
        for (int i = 0; i < 100; i++)
        {
            if (!Directory.Exists($"/proc/{pid}") || File.ReadAllText($"/proc/{pid}/stat").Contains(") Z ")) return true;
            Pump(Task.Delay(50));
        }
        return false;
    }

    /// <summary>Live (non-zombie) asl-host child processes of this process.</summary>
    private static int AslHostCount()
    {
        int count = 0;
        foreach (var dir in Directory.EnumerateDirectories("/proc"))
        {
            try
            {
                string stat = File.ReadAllText(Path.Combine(dir, "stat"));
                var fields = stat[(stat.LastIndexOf(')') + 2)..].Split(' ');
                if (fields[0] == "Z" || fields[1] != Environment.ProcessId.ToString()) continue;
                if (File.ReadAllText(Path.Combine(dir, "cmdline")).Contains("asl-host")) count++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or IndexOutOfRangeException) { }
        }
        return count;
    }

    private static bool WaitFor(Func<bool> condition)
    {
        for (int i = 0; i < 100 && !condition(); i++) Pump(Task.Delay(50));
        return condition();
    }

    /// <summary>Phase 6 Mode Manager in the app: migration, engines, switching rules, release, manual, visual, dialog, persistence.</summary>
    private static void ModeManager(string root, Action<bool, string> check)
    {
        string dir = Path.Combine(root, "modes");
        Directory.CreateDirectory(dir);
        string asl = Path.Combine(dir, "mode.asl"), wasm = Path.Combine(dir, "mode.wasm");
        File.WriteAllText(asl, "state(\"linuxsplit-no-such-game\") {}\nstartup { refreshRate = 30; }\n");
        File.WriteAllBytes(wasm, Wasmtime.Module.ConvertText(WasmFixture));
        var store = new AutosplitterStore(Path.Combine(dir, "data"), Path.Combine(dir, "cache"), (_, _) => throw new IOException("offline"));
        var config = new ConfigStore(Path.Combine(dir, "config"));
        var pre = config.LoadSettings();
        pre.AutosplitterPath = asl;
        pre.AutosplitterEnabled = false; // turned off by Stop before Phase 6 fixes: migrated back on once
        pre.Run = new RunDefinition { Game = "Mode Game", Category = "Any%", Segments = ["A", "B"] };
        config.SaveSettings(pre);
        using (var app = new AppController(config, store))
        {
            check(AutosplitterModeResolver.RuleFor(app.Settings.Modes, "Mode Game", "") is { Mode: AutosplitterMode.Asl } r && r.AutosplitterPath == asl,
                "the pre-Phase-6 autosplitter becomes the rule for the run's game");
            check(app.Settings.AutosplitterEnabled && app.Settings.Modes.Version == 2, "automatic starting turned off by an old Stop is restored once");
            Pump(app.ApplyModeAsync("test"));
            int? aslHost = app.AutosplitterHostPid;
            check(app.ActiveEngine == AutosplitterEngine.Asl && app.Engine.ActiveAutoSplitter == CommandSource.Asl && aslHost is not null,
                $"startup runs the game's ASL autosplitter ({app.ModeStatus()})");

            Pump(app.UseAutosplitterForGameAsync(wasm));
            check(app.ActiveEngine == AutosplitterEngine.Wasm && app.Engine.ActiveAutoSplitter == CommandSource.Wasm && Exited(aslHost!.Value),
                "switching to WebAssembly ends the ASL host completely; only one engine runs");
            int? wasmHost = app.AutosplitterHostPid;
            check(WaitFor(() => app.Engine.Phase == RunPhase.Running), "the WASM module starts the run");

            Pump(app.SetModeAsync(AutosplitterMode.Manual, ModeScope.Game));
            check(app.ActiveEngine == AutosplitterEngine.Wasm && app.PendingModeDecision is { Engine: AutosplitterEngine.None } && app.ModeStatus().Contains("Pending"),
                "no engine switch during an active run: it waits for the reset");
            Thread.Sleep(200);
            check(app.Engine.Execute(TimerCommand.Split, CommandSource.Manual).WasApplied, "manual controls work during the run");
            Thread.Sleep(200);
            var resetResult = app.Engine.Execute(TimerCommand.Reset, CommandSource.Manual);
            check(WaitFor(() => app.ActiveEngine == AutosplitterEngine.None) && app.Engine.ActiveAutoSplitter is null && Exited(wasmHost!.Value) &&
                  app.PendingModeDecision is null && app.Engine.Run.AttemptHistory.Count > 0,
                $"after the reset the pending switch applies: manual mode, the WASM host is gone, history kept (reset: {resetResult}; {app.ModeStatus()})");

            Pump(app.SetModeAsync(AutosplitterMode.Visual, ModeScope.GameAndCategory));
            check(app.ActiveEngine == AutosplitterEngine.Visual && !app.AutosplitterRunning && app.ModeStatus().Contains("no capture"),
                $"Visual mode reserves the slot without starting anything (no capture) ({app.ActiveEngine}; {app.ModeStatus().Replace('\n', '|')})");
            Pump(app.SetModeAsync(null, ModeScope.GameAndCategory));
            check(app.ActiveEngine == AutosplitterEngine.None && app.CurrentModeDecision?.RequestedBy == "game", "removing the category override falls back to the game rule");

            int offers = 0;
            app.NoCompatibleAutosplitter += _ => Interlocked.Increment(ref offers);
            app.UpdateRun(new RunDefinition { Game = "Unknown Game", Category = "", Segments = ["A"] });
            Pump(app.ApplyModeAsync("again"));
            Pump(app.ApplyModeAsync("again"));
            check(offers == 1 && app.CurrentModeDecision is { NoCompatible: true }, $"no compatible autosplitter: the dialog is offered once ({offers})");
            var mode = new ModeWindow(app);
            mode.Show();
            var none = new NoAutosplitterWindow(app, app.CurrentModeDecision!);
            none.Show();
            Pump(Task.Delay(100));
            check(mode.DefaultModeShown == AutosplitterMode.Automatic && mode.ShownScope == ModeScope.Game && none.Remember.IsChecked == true, "Mode and no-autosplitter windows open");
            none.Close();
            mode.Close();
            GameSwitching(app, asl, check);
            Pump(app.SetModeAsync(AutosplitterMode.Wasm, ModeScope.Default));
        }
        var reloaded = config.LoadSettings().Modes;
        check(reloaded.Default == AutosplitterMode.Wasm && reloaded.Migrated &&
              AutosplitterModeResolver.RuleFor(reloaded, "Mode Game", "") is { Mode: AutosplitterMode.Automatic } &&
              AutosplitterModeResolver.RuleFor(reloaded, "Mode Game", "Any%") is { Mode: AutosplitterMode.Visual, ForCategory: true } &&
              AutosplitterModeResolver.RuleFor(reloaded, "Second Game", "") is { Mode: AutosplitterMode.Manual, ForCategory: true },
            "mode selections persist");
    }

    /// <summary>
    /// Phase 6 manual test regression: Automatic ASL → Visual (one category) → new splits for another game with
    /// "Use manual splitting" remembered for its (empty) category → reopen the first game in another category:
    /// Automatic must run ASL again (no stale Visual slot), with overlapping transitions and the Mode window open.
    /// </summary>
    private static void GameSwitching(AppController app, string asl, Action<bool, string> check)
    {
        RunDefinition Run(string game, string category) => new() { Game = game, Category = category, Segments = ["A", "B"] };
        var window = new ModeWindow(app);
        window.Show();
        check(app.NewSplits(Run("Mode Game", "Any%")) is null, "new splits for the first game");
        Pump(app.UseAutosplitterForGameAsync(asl));
        Pump(app.SetModeAsync(AutosplitterMode.Automatic, ModeScope.Game));
        check(app.ActiveEngine == AutosplitterEngine.Asl && app.CurrentModeDecision is { Requested: AutosplitterMode.Automatic, Engine: AutosplitterEngine.Asl },
            $"Automatic runs the game's ASL autosplitter ({app.ModeStatus()})");
        int aslHost = app.AutosplitterHostPid ?? -1;
        Pump(app.SetModeAsync(AutosplitterMode.Visual, ModeScope.GameAndCategory));
        check(app.ActiveEngine == AutosplitterEngine.Visual && Exited(aslHost), "Visual for Any% stops the ASL host");

        // Another game; its transition overlaps with "Use manual splitting" (remember for this game and category).
        check(app.NewSplits(Run("Second Game", "")) is null, "new splits for another game");
        // The dialog's own button with "Remember for this game and category" checked (the default).
        var dialog = new NoAutosplitterWindow(app, app.CurrentModeDecision ?? Pump(app.ApplyModeAsync("dialog", offerDialog: false)));
        dialog.Show();
        check(dialog.Remember.IsChecked == true && dialog.Remember.Content?.ToString()?.Contains("no category") == true, $"the dialog names the scope ({dialog.Remember.Content})");
        dialog.Manual.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        check(dialog.Manual.Classes.Contains("selected") && dialog.Visual.IsEnabled && !dialog.Visual.Classes.Contains("selected"), "the dialog selects an option card; the visual builder option is available");
        dialog.ContinueButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        WaitFor(() => app.CurrentModeDecision?.Requested == AutosplitterMode.Manual);
        check(AutosplitterModeResolver.RuleFor(app.Settings.Modes, "Second Game", "") is { Mode: AutosplitterMode.Manual, ForCategory: true } &&
              AutosplitterModeResolver.RuleFor(app.Settings.Modes, "Second Game", "Glitchless") is null,
            "\"Remember for this game and category\" creates a category rule (not game-wide)");
        check(app.ActiveEngine == AutosplitterEngine.None && app.Engine.ActiveAutoSplitter is null, "manual mode for the other game: no engine");
        window.Refresh();
        check(window.GameHeader.Text?.Contains("Second Game") == true && window.ShownMode == AutosplitterMode.Manual &&
              window.ShownScope == ModeScope.GameAndCategory && window.CardOf(AutosplitterMode.Manual).Classes.Contains("selected"),
            $"the open Mode window follows the new game: heading, selected mode card, category scope ({window.GameHeader.Text}, {window.ShownMode}, {window.ShownScope})");
        // Same game, rule changed elsewhere (e.g. the dialog): the open window follows too.
        Pump(app.SetModeAsync(AutosplitterMode.Visual, ModeScope.GameAndCategory));
        window.Refresh();
        check(window.ShownMode == AutosplitterMode.Visual && window.CardOf(AutosplitterMode.Visual).Classes.Contains("selected") &&
              !window.CardOf(AutosplitterMode.Manual).Classes.Contains("selected"),
            $"the open Mode window follows rule changes for the same game ({window.ShownMode})");
        // Clicking a mode card sets the mode for the shown scope (this category).
        window.CardOf(AutosplitterMode.Manual).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        check(WaitFor(() => AutosplitterModeResolver.ExactRule(app.Settings.Modes, "Second Game", "", true)?.Mode == AutosplitterMode.Manual) &&
              WaitFor(() => app.CurrentModeDecision?.Requested == AutosplitterMode.Manual),
            "a mode card sets the mode for the selected scope");

        // Back to the first game, another category: overlapping transitions must end with ASL running.
        check(app.NewSplits(Run("Mode Game", "Glitchless")) is null, "reopen the first game");
        var overlap = Task.WhenAll(app.ApplyModeAsync("overlap 1"), app.ApplyModeAsync("overlap 2"));
        Pump(overlap);
        WaitFor(() => app.ActiveEngine == AutosplitterEngine.Asl);
        check(app.ActiveEngine == AutosplitterEngine.Asl && app.Engine.ActiveAutoSplitter == CommandSource.Asl &&
              app.CurrentModeDecision is { Requested: AutosplitterMode.Automatic, Engine: AutosplitterEngine.Asl } && app.ModeStatus().Contains("Engine: ASL"),
            $"Automatic activates the configured ASL engine again, no stale Visual slot ({app.ModeStatus().Replace("\n", " | ")})");
        window.Refresh();
        check(window.GameHeader.Text?.Contains("Glitchless") == true && window.ShownScope == ModeScope.Game && window.ShownMode == AutosplitterMode.Automatic,
            "the Mode window shows the game rule for a category without its own rule");
        Pump(Task.Delay(300));
        check(AslHostCount() == 1, $"overlapping transitions leave exactly one autosplitter host ({AslHostCount()})");
        aslHost = app.AutosplitterHostPid ?? -1;
        // The user pressed Stop in the Autosplitter window earlier (manual test with pgrep).
        var autosplitterWindow = new AutosplitterWindow(app);
        autosplitterWindow.Show();
        autosplitterWindow.StopButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        check(WaitFor(() => !app.AutosplitterRunning && app.Autosplitter is null), "Stop in the Autosplitter window stops the engine");
        Pump(Task.Delay(300)); // the handler's continuation (it used to turn automatic starting off for good)
        autosplitterWindow.Close();
        check(app.NewSplits(Run("Mode Game", "Any%")) is null, "back to Any%");
        WaitFor(() => app.ActiveEngine == AutosplitterEngine.Visual);
        check(app.ActiveEngine == AutosplitterEngine.Visual && !app.AutosplitterRunning && Exited(aslHost), "Any% returns to Visual and releases ASL");
        // The reported sequence: Visual → another game → back to a category in Automatic: ASL must run, not Visual.
        check(app.NewSplits(Run("Mode Game", "Glitchless")) is null, "back to Glitchless (Automatic)");
        WaitFor(() => app.ActiveEngine == AutosplitterEngine.Asl);
        check(app.ActiveEngine == AutosplitterEngine.Asl && app.Engine.ActiveAutoSplitter == CommandSource.Asl && app.ModeStatus().Contains("Engine: ASL") &&
              AslHostCount() == 1,
            $"after Stop and Visual, Automatic activates the configured ASL engine again (no stale Visual; {app.ModeStatus().Replace("\n", " | ")})");
        // Automatic starting off (Autosplitter Mode): from Visual to a category whose ASL is not started, nothing of
        // Visual may remain and the status says why.
        check(app.NewSplits(Run("Mode Game", "Any%")) is null && WaitFor(() => app.ActiveEngine == AutosplitterEngine.Visual), "Visual again");
        app.Settings.AutosplitterEnabled = false;
        check(app.NewSplits(Run("Mode Game", "Glitchless")) is null, "Glitchless with automatic starting off");
        WaitFor(() => app.CurrentModeDecision?.Engine == AutosplitterEngine.Asl && app.ActiveEngine != AutosplitterEngine.Visual);
        check(app.ActiveEngine == AutosplitterEngine.None && app.Engine.ActiveAutoSplitter is null && app.ModeStatus().Contains("is not running") &&
              app.ModeStatus().Contains("Automatic starting is off"),
            $"no stale Visual slot when the selected ASL is not started ({app.ModeStatus().Replace("\n", " | ")})");
        app.Settings.AutosplitterEnabled = true;
        window.Close();
    }

    /// <summary>A WebAssembly autosplitter in the app: engine control, settings widgets, persistence, file access, release.</summary>
    private static void WasmAutosplitter(AppController app, string root, Action<bool, string> check)
    {
        string module = Path.Combine(root, "self.wasm");
        File.WriteAllBytes(module, Wasmtime.Module.ConvertText(WasmFixture));
        Thread.Sleep(200); // manual repeat guard
        app.Engine.Execute(TimerCommand.Reset, CommandSource.Manual);
        var err = Pump(app.StartAutosplitterAsync(module, null));
        check(err is null && app.AutosplitterRunning && app.AutosplitterIsWasm && app.Engine.ActiveAutoSplitter == CommandSource.Wasm,
            $"a .wasm autosplitter starts in the app and becomes the active autosplitter ({err})");
        for (int i = 0; i < 60 && app.Engine.Phase != RunPhase.Running; i++) Pump(Task.Delay(50));
        check(app.Engine.Phase == RunPhase.Running, "the module starts the authoritative timer");

        var w = new AutosplitterWindow(app, module);
        w.Show();
        Pump(w.ReloadSettingsAsync());
        check(w.WasmSettingCount == 4 && w.WasmControl("auto") is CheckBox { IsChecked: true }, $"the window shows the module's settings ({w.WasmSettingCount})");
        check(Pump(app.SetWasmSettingAsync("mode", "b")) is null && (string?)app.Settings.WasmSettings["self.wasm"]["mode"] == "b" &&
              Pump(app.SetWasmSettingAsync("mode", "zzz")) is not null, "choice settings are validated and remembered per module");
        string saves = Path.Combine(root, "saves");
        Directory.CreateDirectory(saves);
        File.WriteAllText(Path.Combine(saves, "game.sav"), "x");
        check(Pump(app.SetWasmSettingAsync("save", Path.Combine(saves, "game.sav"), filePath: true)) is null && app.AutosplitterRunning &&
              (string?)app.Settings.WasmSettings["self.wasm"]["save"] == "/mnt" + Path.Combine(saves, "game.sav"),
            "a chosen file is stored in WASI form and the module restarts");
        var status = Pump(app.AutosplitterStatusAsync());
        check(status?["readableDirs"]?.AsArray().Any(d => (string?)d == saves) == true && (bool?)status?["fileAccess"] == false,
            $"only the chosen file's directory is readable ({status?.ToJsonString()})");
        Pump(app.SetWasmFileAccessAsync(module, true));
        check((bool?)Pump(app.AutosplitterStatusAsync())?["fileAccess"] == true && app.Settings.WasmFileAccess.Contains("self.wasm"), "file access can be allowed per module");
        Pump(app.SetWasmFileAccessAsync(module, false));
        Pump(w.ReloadSettingsAsync());
        check(w.WasmControl("mode") is not null, "settings reload after a restart");
        w.Close();
        app.StopAutosplitter();
        check(!app.AutosplitterRunning && app.Autosplitter is null, "disabling the module stops it");

        // A module that traps: the loop ends, the host and its resources are released, the reason stays visible.
        string trap = Path.Combine(root, "trap.wasm");
        File.WriteAllBytes(trap, Wasmtime.Module.ConvertText("(module (memory (export \"memory\") 1) (func (export \"update\") unreachable))"));
        Pump(app.StartAutosplitterAsync(trap, null));
        WaitFor(() => !app.AutosplitterRunning && app.AutosplitterLog.Any(l => l.Contains("resources released"))); // the log line follows host disposal
        check(!app.AutosplitterRunning && app.Autosplitter?.LastError?.Contains("unreachable") == true && app.AutosplitterLog.Any(l => l.Contains("resources released")),
            $"a trapping module is stopped and released ({app.Autosplitter?.LastError}; running {app.AutosplitterRunning}; log: {string.Join(" | ", app.AutosplitterLog.TakeLast(5))})");
        app.Engine.ActiveAutoSplitter = CommandSource.Asl;
    }

    private static void SettingsTree(AppController app, Action<bool, string> check)
    {
        var w = new AutosplitterWindow(app);
        w.Show();
        Pump(w.ReloadSettingsAsync());
        Dispatcher.UIThread.RunJobs();
        int Count(ItemsControl c) => c.Items.OfType<TreeViewItem>().Sum(i => 1 + Count(i));
        check(w.SettingCount == 124 && w.AllItems().Count() == 124, $"all 124 settings are in the tree ({w.SettingCount})");
        check(w.ItemOf("Main")!.Items.Count == 3 && w.ItemOf("Cat1")!.Items.Count == 40 && Count(w.ItemOf("Main")!) == 123,
            "children are nested under their parents at every level");
        check(w.ItemOf("Main")!.IsExpanded && !w.ItemOf("Cat1")!.IsExpanded, "top level starts expanded, categories collapsed");
        w.ExpandAll(true);
        Pump(Task.Delay(100));
        check(w.AllItems().Where(i => i.Items.Count > 0).All(i => i.IsExpanded) && w.CheckBoxOf("S2_40")!.IsEffectivelyVisible,
            "Expand all reveals the deepest settings");
        check(w.CheckBoxOf("S2_7")!.Opacity < 1 && w.CheckBoxOf("S2_7")!.IsEnabled && w.CheckBoxOf("S1_7")!.Opacity == 1,
            "children of a disabled category are dimmed but visible and editable");
        check(ToolTip.GetTip(w.CheckBoxOf("S1_1")!) is string tip && tip.Contains("first split tip") && tip.Contains("S1_1"), "tooltips show text and id");
        bool expandedBefore = w.ItemOf("Cat2")!.IsExpanded;
        w.CheckBoxOf("Cat2")!.IsChecked = true;
        Pump(Task.Delay(200));
        check(w.CheckBoxOf("S2_7")!.Opacity == 1 && w.ItemOf("Cat2")!.IsExpanded == expandedBefore,
            "enabling a category activates its children; expansion is independent of the checkbox");
        var saved = Pump(app.AutosplitterSettingsAsync()).Settings!["settings"]!.AsArray().First(x => (string?)x!["id"] == "Cat2")!;
        check((bool?)saved["value"] == true, "the change reached the script");
        w.ExpandAll(false);
        w.ItemOf("Cat3")!.IsExpanded = true;
        Pump(w.ReloadSettingsAsync());
        check(w.ItemOf("Cat3")!.IsExpanded && !w.ItemOf("Cat1")!.IsExpanded && w.SettingCount == 124, "reload keeps the expansion state");
        w.Close();
    }

    /// <summary>Save/Save As/Open/New, overwrite confirmation and backups, run.json migration and crash recovery.</summary>
    private static void SplitsFiles(AppController app, string root, Action<bool, string> check)
    {
        check(app.SaveSplits().Outcome == AppController.SaveOutcome.NeedsPath, "Save without a file asks for a path");
        string mine = Path.Combine(root, "mine.lss");
        check(app.SaveSplits(mine).Outcome == AppController.SaveOutcome.Saved && !app.UnsavedChanges && File.Exists(mine), "Save As writes .lss");
        check(app.SaveSplits().Outcome == AppController.SaveOutcome.Saved, "files LinuXSplit wrote are saved again without asking");
        // The menu's Save writes in the background: same contents, backup and confirmation rules as the direct save.
        string background = Path.Combine(root, "background.lss");
        var bg = Pump(app.SaveSplitsAsync(background));
        check(bg.Outcome == AppController.SaveOutcome.Saved && !app.UnsavedChanges && LssFile.Hash(LssFile.Load(background).Run) == LssFile.Hash(LssFile.Load(mine).Run),
            "Save in the background writes the same splits (and leaves no unsaved changes)");
        check(app.SaveSplits(mine).Outcome == AppController.SaveOutcome.Saved, "back to the first file");

        string foreign = Path.Combine(root, "livesplit.lss");
        File.Copy(mine, foreign);
        string original = File.ReadAllText(foreign);
        var (openError, report) = app.OpenSplits(foreign);
        check(openError is null && report is not null && app.Settings.CurrentSplitsPath == foreign && app.Settings.RecentSplits[0] == foreign,
            $"Open Splits reads .lss and remembers it ({openError})");
        var first = app.SaveSplits();
        check(first.Outcome == AppController.SaveOutcome.NeedsConfirmation && File.ReadAllText(foreign) == original,
            "a file LinuXSplit did not create is not overwritten without confirmation");
        check(app.SaveSplits(confirmOverwrite: true).Outcome == AppController.SaveOutcome.Saved &&
            Directory.EnumerateFiles(app.Store.SplitsBackupsDir, "livesplit@*.lss").Any(), "confirmed overwrite backs up the original first");

        check(app.NewSplits(new RunDefinition { Game = "New", Segments = ["X", "Y"] }) is null && app.UnsavedChanges &&
            app.Engine.Run.Segments.Count == 2 && app.Settings.CurrentSplitsPath == "", "New Splits");

        // Legacy run.json is migrated without loss; the original is kept.
        string legacyRoot = Path.Combine(root, "legacy");
        var legacyStore = new ConfigStore(legacyRoot);
        var legacy = LinuxSplit.Timing.Run.Create("Legacy", "Any%", "A", "B");
        legacy.AttemptCount = 5;
        legacy.Segments[1].PersonalBestSplitTime = new TimePair(TimeSpan.FromSeconds(42), null);
        legacyStore.SaveRun(legacy);
        using (var migrated = new AppController(legacyStore))
        {
            check(migrated.Engine.Run is { GameName: "Legacy", AttemptCount: 5 } && migrated.Engine.Run.Segments[1].PersonalBestSplitTime.RealTime == TimeSpan.FromSeconds(42) &&
                File.Exists(legacyStore.RecoveryPath) && !File.Exists(legacyStore.RunPath) &&
                Directory.EnumerateFiles(legacyRoot, "run.json.migrated-*").Any(), "run.json migration keeps data and the original file");
        }
        // A recovery file newer than the splits file wins (crash before saving).
        var crashSettings = legacyStore.LoadSettings();
        string splits = Path.Combine(legacyRoot, "s.lss");
        LssFile.Save(LinuxSplit.Timing.Run.Create("Saved", "", "A"), splits);
        File.SetLastWriteTimeUtc(splits, DateTime.UtcNow.AddMinutes(-5));
        crashSettings.CurrentSplitsPath = splits;
        legacyStore.SaveSettings(crashSettings);
        using (var recovered = new AppController(legacyStore))
            check(recovered.Engine.Run.GameName == "Legacy" && recovered.UnsavedChanges, "a newer recovery file is restored after a crash");
    }

    private const string TinyLsl = """
        <?xml version="1.0" encoding="UTF-8"?>
        <Layout version="1.6.1"><Mode>Vertical</Mode><VerticalWidth>320</VerticalWidth><Settings><TextColor>FFFFFFFF</TextColor></Settings>
          <Components>
            <Component><Path>LiveSplit.Title.dll</Path><Settings /></Component>
            <Component><Path>LiveSplit.WorldRecord.dll</Path><Settings><Version>1.0</Version></Settings></Component>
            <Component><Path>LiveSplit.Timer.dll</Path><Settings><TimerFormat>1.23</TimerFormat></Settings></Component>
          </Components>
        </Layout>
        """;

    /// <summary>Layout import/export and drag-and-drop of splits and layouts.</summary>
    private static void LayoutFilesAndDrops(AppController app, string root, Action<bool, string> check)
    {
        string lsl = Path.Combine(root, "My Layout.lsl");
        File.WriteAllText(lsl, TinyLsl);
        var (error, report, name) = app.ImportLayoutFile(lsl);
        check(error is null && name == "My Layout" && app.Layout.Name == "My Layout" && app.Layout.Width == 320 &&
            report!.Warnings.Any(w => w.Contains("WorldRecord")) && app.Settings.RecentLayoutFiles[0] == lsl, $"import a LiveSplit layout as a profile ({error})");
        var (_, _, second) = app.ImportLayoutFile(lsl);
        check(second == "My Layout (2)", "importing again never overwrites an existing profile");
        string exported = Path.Combine(root, "out.lsl"), json = Path.Combine(root, "out.json");
        check(app.ExportLayout(exported).Error is null && File.ReadAllText(exported).Contains("LiveSplit.WorldRecord.dll") &&
            app.ExportLayout(json).Error is null && app.ImportLayoutFile(json).Error is null, "export to .lsl (placeholders kept) and .json");

        string splits = Path.Combine(root, "dropped.lss");
        check(app.SaveSplits(splits).Outcome == AppController.SaveOutcome.Saved, "saved before dropping");
        var window = new MainWindow(app);
        window.Show();
        var shown = new List<string>();
        Dialogs.AutoAnswer = (title, text) => { shown.Add(title); return true; };
        try { Pump(window.HandleDroppedFilesAsync([splits, lsl, Path.Combine(root, "notes.txt")])); }
        finally { Dialogs.AutoAnswer = null; }
        check(app.Settings.CurrentSplitsPath == splits && app.Layout.Name == "My Layout (3)" &&
            shown.Any(t => t.StartsWith("Imported layout")) && shown.Contains("Unsupported file"),
            $"dropping .lss opens splits, .lsl imports a layout with its report, other files are refused ({string.Join(" | ", shown)})");
        app.NewSplits(new RunDefinition { Game = "Unsaved", Segments = ["A"] });
        var asked = new List<string>();
        Dialogs.AutoAnswer = (title, _) => { asked.Add(title); return false; }; // "Don't save"
        try { check(Pump(window.ConfirmDiscardAsync()) && asked.SequenceEqual(["Unsaved splits"]), "unsaved splits are warned about before discarding"); }
        finally { Dialogs.AutoAnswer = null; }
        app.SaveSplits(Path.Combine(root, "unsaved.lss"));
        window.Close();
    }

    /// <summary>Database window with a fake downloader; unapproved downloads do not run until approved.</summary>
    private static void DatabaseAndTrust(string root, Action<bool, string> check)
    {
        string dbXml = """
            <?xml version="1.0"?><AutoSplitters><AutoSplitter><Games><Game>Test Game</Game></Games>
            <URLs><URL>https://example.org/t/test.asl</URL></URLs><Type>Script</Type><Description>by tester</Description></AutoSplitter></AutoSplitters>
            """;
        var files = new Dictionary<string, byte[]>
        {
            [AutosplitterDatabase.OfficialUrl] = System.Text.Encoding.UTF8.GetBytes(dbXml),
            ["https://example.org/t/test.asl"] = "state(\"linuxsplit\") {}\nstartup { refreshRate = 60; }\n"u8.ToArray(),
        };
        var store = new AutosplitterStore(Path.Combine(root, "db-data"), Path.Combine(root, "db-cache"), (uri, _) => files[uri.ToString()]);
        using var app = new AppController(new ConfigStore(Path.Combine(root, "db-config")), store);
        var w = new DatabaseWindow(app);
        w.Show();
        Pump(w.LoadAsync(refresh: false));
        w.Search("test-game");
        check(w.Shown.Count == 1, "database window searches");
        var installError = Pump(w.InstallEntryAsync(w.Shown[0]));
        var installed = store.List().SingleOrDefault();
        check(installError is null && installed is { Approved: false }, "install from the window (unverified)");
        string script = store.ScriptPath(installed!)!;
        check(app.TrustState(script) is { FromDatabase: true, Approved: false } && app.TrustState(Path.Combine(root, "self.asl")).Approved,
            "database scripts need approval; scripts the user picked do not");
        var refused = Pump(app.StartAutosplitterAsync(script, null));
        check(refused is not null && refused.Contains("not been approved") && !app.AutosplitterRunning, "an unverified download is not run");
        store.Approve(installed!.Id);
        var started = Pump(app.StartAutosplitterAsync(script, null));
        check(started is null && app.AutosplitterRunning, $"after approval it runs ({started})");
        app.StopAutosplitter();
        w.Close();
    }

    /// <summary>Subsplits display and editing, Manual Game Time entry, and row placement (no overlaps, fitting).</summary>
    private static void SubsplitsAndManualGameTime(string root, Action<bool, string> check)
    {
        using var app = new AppController(new ConfigStore(Path.Combine(root, "subsplits")));
        string[] names = ["- East Wing Keycard", "-Moon Quartz", "{Grace Care Centre Arrival} Escape", "Plain"];
        app.UpdateRun(new RunDefinition { Game = "Resident Evil Requiem", Category = "Any%", Segments = [.. names] });

        // Splits editor: unchanged save keeps names verbatim; grouping is written as LiveSplit notation.
        var editor = new SplitsWindow(app);
        check(editor.Editor.Count == 4 && editor.Editor.Group(0) == "Grace Care Centre Arrival" && editor.Editor.Group(3) == "", "editor shows groups instead of notation");
        editor.Editor.SetGroup(3, "Finale");
        editor.Editor.Insert(4, "Credits", "Finale");
        check(editor.Editor.Build().Segments.Select(s => s.Name).SequenceEqual([.. names[..3], "-Plain", "{Finale}Credits"]), "editor groups become LiveSplit notation");

        // Subsplits component and section toggling by click.
        var layout = new Layout.LayoutDocument { Name = "Default", Components = [new TitleComponent(), new SubsplitsComponent(), new ManualGameTimeComponent()] };
        app.SaveLayout(layout);
        var window = new MainWindow(app);
        window.Show();
        window.Frame();
        Dispatcher.UIThread.RunJobs();
        window.CaptureRenderedFrame();
        var res = Application.Current!;
        bool icons = res.TryGetResource("Icon.TimerSplit", null, out var splitIcon) && splitIcon is Avalonia.Media.DrawingImage &&
                     res.TryGetResource("Icon.ModeWasm", null, out var wasmIcon) && wasmIcon is Avalonia.Media.DrawingImage;
        bool theme = res.TryGetResource("Lxs.NeonRedBrush", null, out var redBrush) && redBrush is Avalonia.Media.ISolidColorBrush { Color.R: 0xFF } &&
                     res.TryGetResource("Lxs.TimeFont", null, out var timeFont) && timeFont is Avalonia.Media.FontFamily;
        bool assets = Avalonia.Platform.AssetLoader.Exists(Branding.IconUri) && Avalonia.Platform.AssetLoader.Exists(Branding.SplashUri);
        var fluent = res.Styles.OfType<Avalonia.Themes.Fluent.FluentTheme>().Single();
        bool palette = fluent.Palettes.TryGetValue(Avalonia.Styling.ThemeVariant.Dark, out var dark) &&
                       dark.Accent == Avalonia.Media.Color.Parse("#FF2A3D") && dark.RegionColor == Avalonia.Media.Color.Parse("#050506");
        bool mono = Avalonia.Media.FontManager.Current.TryGetGlyphTypeface(new Avalonia.Media.Typeface(Branding.MonoFont), out var glyphs) &&
                    glyphs.FamilyName == "JetBrains Mono" &&
                    Avalonia.Media.FontManager.Current.TryGetGlyphTypeface(new Avalonia.Media.Typeface(Branding.MonoFont, weight: Avalonia.Media.FontWeight.Bold), out var bold) &&
                    bold.Weight == Avalonia.Media.FontWeight.Bold;
        bool layoutFonts = Branding.LayoutFont("jetbrains mono") == Branding.MonoFont && Branding.LayoutFont("DejaVu Sans").Name == "DejaVu Sans" &&
                           Branding.LayoutFont("") == Avalonia.Media.FontFamily.Default;
        check(palette && mono && layoutFonts, $"Split Ring theme: Fluent palette from brand colours ({palette}), bundled JetBrains Mono regular+bold ({mono}), " +
              $"layout fonts unchanged except JetBrains Mono → bundled ({layoutFonts})");
        check(icons && theme && assets && window.Icon is not null,
            $"branding resources compile and load (icons {icons}, theme {theme}, assets {assets}, window icon {window.Icon is not null})");
        var view = window.LayoutViewForTests;
        check(view.SectionRows.Count > 0, "section rows are clickable");
        app.ToggleSection(view.SectionRows[0].Section);
        check(app.ToggledSections.Count == 1, "clicking toggles a section");
        app.Execute(TimerCommand.Start);
        check(app.ToggledSections.Count == 0, "manual toggles clear when the run moves, so the active section expands automatically");
        app.Execute(TimerCommand.Reset);

        // Manual Game Time: game time only changes by typed entries; Enter sets it and splits.
        Thread.Sleep(200); // beyond the manual double-press guard (Start was used just above)
        app.Execute(TimerCommand.Start);
        check(app.Engine.IsGameTimePaused && app.Engine.CurrentTime.GameTime == TimeSpan.Zero, "game time is frozen at 0 with Manual Game Time");
        Thread.Sleep(20);
        foreach (char c in "12.5") app.ManualGameTimeKey(c);
        check(app.ManualGameTimeInput == "12.5", "typed entry");
        check(app.CommitManualGameTime() is null && app.Engine.CurrentSplitIndex == 1 && app.Engine.Run.Segments[0].SplitTime.GameTime == TimeSpan.FromSeconds(12.5),
            "Enter sets game time and splits");
        Thread.Sleep(200); // beyond the manual double-press guard
        foreach (char c in "1:03") app.ManualGameTimeKey(c);
        app.ManualGameTimeKey('\b');
        app.ManualGameTimeKey('3');
        check(app.CommitManualGameTime() is null && app.Engine.Run.Segments[1].SplitTime.GameTime == TimeSpan.FromSeconds(12.5 + 63),
            "segment-time entries add to the previous split");
        app.ManualGameTimeKey('5');                               // immediately again: the double-press guard refuses the split
        var gameBefore = app.Engine.CurrentTime.GameTime;
        check(app.CommitManualGameTime() is not null && app.Engine.CurrentTime.GameTime == gameBefore && app.Engine.CurrentSplitIndex == 2,
            "a refused split leaves game time unchanged");
        Thread.Sleep(200);
        foreach (char c in "1:x") app.ManualGameTimeKey(c);
        app.ManualGameTimeKey('.');
        check(app.CommitManualGameTime() is not null && app.Engine.CurrentSplitIndex == 2, "invalid entries are refused without splitting");
        app.Execute(TimerCommand.Reset);
        window.Close();

        // Optional local visual check with real files (read-only): LINUXSPLIT_SHOT_LSS, LINUXSPLIT_SHOT_LSL, LINUXSPLIT_SHOT_PNG.
        if (Environment.GetEnvironmentVariable("LINUXSPLIT_SHOT_LSS") is { Length: > 0 } shotLss &&
            Environment.GetEnvironmentVariable("LINUXSPLIT_SHOT_LSL") is { Length: > 0 } shotLsl &&
            Environment.GetEnvironmentVariable("LINUXSPLIT_SHOT_PNG") is { Length: > 0 } shotPng)
        {
            using var shot = new AppController(new ConfigStore(Path.Combine(root, "shot")));
            shot.OpenSplits(shotLss);
            shot.ImportLayoutFile(shotLsl);
            var w = new MainWindow(shot);
            w.Show();
            shot.Execute(TimerCommand.Start);
            for (int i = 0; i < 6; i++) { Thread.Sleep(160); shot.Execute(TimerCommand.Split); }
            w.Frame();
            Dispatcher.UIThread.RunJobs();
#pragma warning disable CS0618
            using (var file = File.Create(shotPng)) w.CaptureRenderedFrame()?.Save(file);
#pragma warning restore CS0618
            w.Close();
        }

        // Responsive window: a taller window shows more split rows (auto-fill layout).
        var fillLayout = Layout.LayoutDocument.CreateDefault();
        fillLayout.Name = "Default";
        app.UpdateRun(new RunDefinition { Game = "G", Segments = [.. Enumerable.Range(1, 40).Select(i => $"Split {i}")] });
        app.SaveLayout(fillLayout);
        var resizable = new MainWindow(app);
        resizable.Show();
        int RowsAt(double height)
        {
            resizable.Height = height;
            Dispatcher.UIThread.RunJobs();
            resizable.CaptureRenderedFrame();
            var v = resizable.LayoutViewForTests;
            v.Refresh();
            Dispatcher.UIThread.RunJobs();
            return v.Evaluated.First(e => e.Component is SplitsComponent).Rows.Count;
        }
        resizable.Frame();
        RowsAt(40);
        double minimum = resizable.MinHeight;
        check(minimum > 120 && resizable.Height >= minimum - 0.5 &&
            (resizable.LayoutViewForTests).Evaluated.First(e => e.Component is SplitsComponent).Rows.Count >= LayoutView.MinimumSplitRows,
            $"the window cannot be made smaller than the fixed components plus {LayoutView.MinimumSplitRows} split rows (min {minimum:0}, height {resizable.Height:0})");
        int shortRows = RowsAt(300), tallRows = RowsAt(700);
        check(resizable.SizeToContent == SizeToContent.Manual && tallRows > shortRows && shortRows > 0,
            $"resizing the window changes how many splits are shown ({shortRows} → {tallRows})");
        resizable.Close();

        // The same with an imported LiveSplit layout (its VisualSplitCount of 8 must not cap the rows), plus height persistence.
        string importedLsl = Path.Combine(root, "imported-subsplits.lsl");
        File.WriteAllText(importedLsl, TinyLsl.Replace("LiveSplit.Title.dll", "LiveSplit.Subsplits.dll").Replace("<Settings /></Component>\n    <Component><Path>LiveSplit.WorldRecord.dll",
            "<Settings><VisualSplitCount>8</VisualSplitCount></Settings></Component>\n    <Component><Path>LiveSplit.WorldRecord.dll"));
        var (importError, _, importedName) = app.ImportLayoutFile(importedLsl);
        resizable = new MainWindow(app);
        resizable.Show();
        int ImportedRowsAt(double height)
        {
            resizable.Height = height;
            Dispatcher.UIThread.RunJobs();
            resizable.CaptureRenderedFrame();
            var v = resizable.LayoutViewForTests;
            v.Refresh();
            return v.Evaluated.First(e => e.Component is SubsplitsComponent).Rows.Count;
        }
        int importedShort = ImportedRowsAt(250), importedTall = ImportedRowsAt(900);
        var importedView = resizable.LayoutViewForTests;
        var importedHeights = LayoutMetrics.Heights(importedView.Evaluated, importedView.Bounds.Height);
        check(importError is null && importedTall > 8 && importedTall > importedShort && Math.Abs(importedHeights.Sum() - importedView.Bounds.Height) < 1,
            $"imported LiveSplit layout fills the window too ({importedName}: {importedShort} → {importedTall} rows; timer anchored)");
        resizable.Close();
        app.Dispose();                                         // application exit saves settings
        using var restarted = new AppController(new ConfigStore(Path.Combine(root, "subsplits")));
        var restored = new MainWindow(restarted);
        check(Math.Abs(restarted.Settings.Window.Height - 900) < 2 && Math.Abs(restored.Height - 900) < 2,
            $"the window height is saved on exit and restored at the next start ({restarted.Settings.Window.Height}, {restored.Height})");

        // Placement: a long title never overlaps the attempt counter; long names get the free space and shrink within limits.
        var style = new Layout.LayoutDocument();
        var title = new LayoutRow([new LayoutCell(new string('W', 80), new LayoutColor(255, 255, 255, 255), Layout.TextAlign.Center, 14, true),
            new LayoutCell("123", new LayoutColor(255, 255, 255, 255), Layout.TextAlign.Right, 12)]);
        var placed = LayoutView.PlaceRow(style, title, new Rect(0, 0, 300, 20), LayoutView.ColumnWidths(style, [title]));
        var titleCell = placed.Single(p => p.Cell.Align == Layout.TextAlign.Center);
        var counter = placed.Single(p => p.Cell.Text == "123");
        check(titleCell.Origin.X + titleCell.Text.Width <= counter.Origin.X, "the title stays left of the attempt counter");
        var split = new LayoutRow([new LayoutCell("A fairly long segment name for the hotel", new LayoutColor(255, 255, 255, 255), Layout.TextAlign.Left, 14),
            new LayoutCell("−1.2", new LayoutColor(255, 0, 200, 0), Layout.TextAlign.Right, 14), new LayoutCell("12:34", new LayoutColor(255, 255, 255, 255), Layout.TextAlign.Right, 14)]);
        var cells = LayoutView.PlaceRow(style, split, new Rect(0, 0, 300, 20), LayoutView.ColumnWidths(style, [split]));
        var name = cells[^1];
        double delta = cells.Single(p => p.Cell.Text == "−1.2").Origin.X;
        check(name.Origin.X + name.Text.Width <= delta && name.FontSize >= 14 * style.Style.MinFontScale - 0.01 && name.Text.Width > 300 * 0.45,
            $"long names use the free space and shrink at most to the minimum scale (width {name.Text.Width:0}, size {name.FontSize:0.#})");
    }

    /// <summary>The longest time between two checks before the self-test gives up (a hang fails the run).</summary>
    // 8 minutes; LXS_SELFTEST_WATCHDOG_SECONDS shortens it for repeated local runs that hunt an intermittent hang.
    private static readonly TimeSpan Watchdog = int.TryParse(Environment.GetEnvironmentVariable("LXS_SELFTEST_WATCHDOG_SECONDS"), out int watchdogSeconds) && watchdogSeconds > 0
        ? TimeSpan.FromSeconds(watchdogSeconds) : TimeSpan.FromMinutes(8);

    public static int Run(string[] args)
    {
        var failures = new List<string>();
        // Watchdog: a test that stops making progress fails the run (naming the last check reached) instead of hanging it.
        string lastCheck = "(none yet)";
        long lastCheckAt = Environment.TickCount64;
        void Check(bool ok, string what)
        {
            if (!ok) failures.Add(what);
            Volatile.Write(ref lastCheck, what);
            Interlocked.Exchange(ref lastCheckAt, Environment.TickCount64);
        }
        new Thread(() =>
        {
            while (true)
            {
                Thread.Sleep(5000);
                if (Environment.TickCount64 - Interlocked.Read(ref lastCheckAt) < Watchdog.TotalMilliseconds) continue;
                Console.Error.WriteLine($"FAIL: desktop: no progress for {Watchdog.TotalMinutes:0.#} minutes; the last check reached was: {Volatile.Read(ref lastCheck)}");
                Console.Error.Flush();
                // Diagnostics on their own thread with a cap: if the hang involves starting processes, the tools may
                // not start either, and the watchdog must still end the run.
                var capture = new Thread(() => HangDiagnostics.Capture(Path.Combine(Path.GetTempPath(), $"linuxsplit-hang-{Environment.ProcessId}"))) { IsBackground = true };
                capture.Start();
                capture.Join(TimeSpan.FromMinutes(7));
                Environment.Exit(4);
            }
        }) { IsBackground = true, Name = "self-test watchdog" }.Start();
        string root = Path.Combine(Path.GetTempPath(), $"linuxsplit-desktop-test-{Environment.ProcessId}");
        // Never touch the user's real data: managed autosplitters and caches go to the test folder.
        Environment.SetEnvironmentVariable("XDG_DATA_HOME", Path.Combine(root, "xdg-data"));
        Environment.SetEnvironmentVariable("XDG_CACHE_HOME", Path.Combine(root, "xdg-cache"));
        Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", Path.Combine(root, "xdg-config")); // launcher/autostart tests
        GlobalHotkeyBackends.BlockedForTests = true; // the user's desktop never sees shortcut requests from tests
        int resetQuestions = 0;
        ResetReviewWindow.AutoAnswer = _ => { resetQuestions++; return ResetChoice.Update; }; // the reset question (Update times) as before
        try
        {
            AppBuilder.Configure<App>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
            using var app = new AppController(new ConfigStore(root));
            App.Controller = app;
            app.UpdateRun(new RunDefinition { Game = "Test Game", Category = "Any%", Segments = ["One", "Two", "Three"] });

            var window = new MainWindow(app);
            window.Show();
            Dispatcher.UIThread.RunJobs();
            if (args is ["--only-practice"]) { PracticeMode(window, root, Check); goto onlyDone; } // for quick runs while working on Practice Mode
            window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Space });
            Check(app.Engine.Phase == RunPhase.Running, "Space hotkey starts the timer");
            Thread.Sleep(200); // beyond the 150 ms manual repeat guard
            window.Run("SplitOrStart");
            Check(app.Engine.CurrentSplitIndex == 1, "menu action splits");
            Check(app.UpdateRun(new RunDefinition { Segments = ["x"] }) is not null, "splits cannot be edited while running");
            window.Run("ToggleTimingMethod");
            Check(app.Engine.TimingMethod == TimingMethod.GameTime && app.Settings.TimingMethod == "GameTime", "timing method toggle is saved");
            window.Run("ToggleTimingMethod");
            window.Frame();
            Dispatcher.UIThread.RunJobs();
            var frame = window.CaptureRenderedFrame();
            Check(frame is not null && frame.PixelSize.Width >= 290 && frame.PixelSize.Height > 100, $"timer window renders ({frame?.PixelSize})");
            #pragma warning disable CS0618 // the encoder-options overload is not needed for a test PNG
            if (args is ["--screenshot", var png] && frame is not null)
            {
                using (var file = File.Create(png)) frame.Save(file);
                // The application's own screens with the Split Ring theme: <name>-settings.png etc.
                foreach (var (suffix, dialog) in new (string, Window)[] { ("settings", new SettingsWindow(app)), ("autosplitter", new AutosplitterWindow(app)), ("layout-editor", new LayoutEditorWindow(app)), ("mode-manager", new ModeWindow(app)), ("no-autosplitter", new NoAutosplitterWindow(app, app.ResolveMode())), ("splits-editor", new SplitsWindow(app)) })
                {
                    dialog.Show();
                    Dispatcher.UIThread.RunJobs();
                    using (var file = File.Create(Path.ChangeExtension(png, null) + "-" + suffix + ".png")) dialog.CaptureRenderedFrame()?.Save(file);
                    dialog.Close();
                }
            }
#pragma warning restore CS0618

            // These checks follow edits on the timer window: the optional live timer preview (the default isolated
            // preview is tested in DesktopSelfTest.LayoutEditor, "preview isolation").
            app.Settings.LayoutEditor.LivePreview = true;
            var editor = new LayoutEditorWindow(app);
            editor.Show();
            Dispatcher.UIThread.RunJobs();
            editor.DirectionButtons[1].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Check(app.Layout.Direction == LayoutDirection.Horizontal && editor.DirectionButtons[1].Classes.Contains("selected") &&
                  editor.ComponentList.ItemCount == app.Layout.Components.Count && editor.PreviewView.Refresh() is var _,
                "layout editor: Horizontal previews immediately; components list and live preview are present");
            var preview = app.Layout.Clone();
            preview.Width = 420;
            app.PreviewLayout(preview);
            CloseDiscarding(editor); // Cancel: the unsaved-changes question is answered "Discard"
            Dispatcher.UIThread.RunJobs();
            Check(app.Layout.Width == 300, "closing the editor without saving restores the saved layout");

            foreach (Window w in new Window[] { new LayoutsWindow(app), new SettingsWindow(app), new SplitsWindow(app), new AutosplitterWindow(app) })
            {
                w.Show();
                Dispatcher.UIThread.RunJobs();
                w.Close();
            }

            window.Run("Reset");
            Dispatcher.UIThread.RunJobs();
            Check(app.Engine.Run.AttemptHistory.Count == 1, "reset records the attempt");
            Check(resetQuestions == 1, $"a menu reset with new best times asks first (Update times answered) ({resetQuestions})");
            app.FlushRecoverySave(); // written in the background after a reset
            var reloaded = LssFile.Load(new ConfigStore(root).RecoveryPath).Run;
            Check(reloaded is { AttemptCount: 1, AttemptHistory.Count: 1 } && reloaded.Segments[0].BestSegmentTime.RealTime > TimeSpan.Zero && app.UnsavedChanges,
                "PB/golds/attempts are written to recovery.lss on reset");
            SplitsFiles(app, root, Check);
            LayoutFilesAndDrops(app, root, Check);
            DatabaseAndTrust(root, Check);
            SubsplitsAndManualGameTime(root, Check);
            app.Settings.LayoutRules = [new LayoutRule { Game = "Other", Layout = "Other" }];
            var other = Layout.LayoutDocument.CreateDefault();
            other.Name = "Other";
            other.Width = 350;
            app.Store.SaveLayout(other);
            app.UpdateRun(new RunDefinition { Game = "Other", Category = "x", Segments = ["A"] });
            Check(app.Layout.Name == "Other", "layout switches automatically by game");
            window.Close();

            // Autosplitter running inside the app while the UI requests settings concurrently (crash regression).
            App.InstallErrorHandler(app);
            string script = Path.Combine(root, "self.asl");
            // 124 nested settings like RE9112: Main → 3 categories (Cat2 off) → 40 splits each.
            File.WriteAllText(script, "state(\"linuxsplit\") {}\nstartup {\n settings.Add(\"Main\", true, \"Main\");\n" +
                " for (int c = 1; c <= 3; c++) { settings.Add(\"Cat\" + c, c != 2, \"Category \" + c, \"Main\");\n" +
                "  for (int i = 1; i <= 40; i++) settings.Add(\"S\" + c + \"_\" + i, false, \"Split \" + i, \"Cat\" + c); }\n" +
                " settings.SetToolTip(\"S1_1\", \"first split tip\");\n refreshRate = 200; }\nupdate { }\n");
            var started = Pump(app.StartAutosplitterAsync(script, root));
            Check(started is null && app.AutosplitterRunning, $"autosplitter starts in the app ({started})");
            Thread.Sleep(200);
            var requests = Enumerable.Range(0, 30).Select(i => i % 2 == 0
                ? Task.Run(async () => (await app.AutosplitterSettingsAsync()).Error ?? ((await app.AutosplitterSettingsAsync()).Settings?["settings"]?.AsArray().Count == 124 ? null : "wrong settings"))
                : Task.Run(() => app.SetAutosplitterSettingAsync("S3_2", i % 4 == 1))).ToArray();
            Pump(Task.WhenAll(requests));
            Check(requests.All(r => r.Result is null), $"concurrent settings requests during the tick loop succeed ({requests.Select(r => r.Result).FirstOrDefault(e => e is not null)}) " +
                $"log: {string.Join(" | ", app.AutosplitterLog.TakeLast(6))}");
            for (int i = 0; i < 3; i++)
            {
                var w = new AutosplitterWindow(app);
                w.Show();
                Pump(Task.Delay(150));
                w.Close();
            }
            Check(app.AutosplitterRunning && !app.AutosplitterLog.Any(l => l.Contains("stopped:")), "autosplitter window reloads do not break the loop");
            SettingsTree(app, Check);
            if (Environment.GetEnvironmentVariable("LINUXSPLIT_TEST_ASL") is { Length: > 0 } realScript)
            {
                // Optional local check with a real script (e.g. RE9112.asl): every host setting is in the tree.
                app.StopAutosplitter();
                var err = Pump(app.StartAutosplitterAsync(realScript, Environment.GetEnvironmentVariable("LINUXSPLIT_TEST_BASEDIR")));
                var w = new AutosplitterWindow(app);
                w.Show();
                Pump(w.ReloadSettingsAsync());
                int hostCount = Pump(app.AutosplitterSettingsAsync()).Settings?["settings"]?.AsArray().Count ?? -1;
                w.ExpandAll(true);
                Pump(Task.Delay(200));
                int visible = w.AllItems().Count(i => i.IsEffectivelyVisible);
                Console.WriteLine($"real script {Path.GetFileName(realScript)}: host {hostCount} settings, tree {w.SettingCount}, visible after Expand all {visible}");
                Check(err is null && hostCount > 0 && w.SettingCount == hostCount && visible == hostCount, "real script: every setting is in the tree and visible");
                w.Close();
            }
            Dispatcher.UIThread.Post(() => throw new InvalidOperationException("handler failure"));
            Dispatcher.UIThread.RunJobs();
            Check(app.AutosplitterLog.Any(l => l.Contains("UI error: InvalidOperationException")), "UI handler exceptions are logged, not fatal");
            app.StopAutosplitter();
            Check(!app.AutosplitterRunning, "autosplitter stops");
            WasmAutosplitter(app, root, Check);
            ModeManager(root, Check);
            WebDisplays(root, Check, args);
            VisualProfiles(app, root, Check, args);
            VisualBuilder(app, root, Check, args);
            VisualPackages(app, root, Check, args);
            if (Environment.GetEnvironmentVariable("LXS_TRACE") == "1") Console.Error.WriteLine("step: CommunityContent");
            CommunityContent(window, app, root, Check, args);
            if (Environment.GetEnvironmentVariable("LXS_TRACE") == "1") Console.Error.WriteLine("step: LayoutCompatibility");
            LayoutCompatibility(root, Check, args);
            RenderCaches(root, Check);
            DisplayConsistency(root, Check);
            AudioOutputs(root, Check);
            if (Environment.GetEnvironmentVariable("LXS_TRACE") == "1") Console.Error.WriteLine("step: Phase13");
            Phase13(window, app, root, Check, args);
            Phase14(root, Check, args);
            if (Environment.GetEnvironmentVariable("LXS_TRACE") == "1") Console.Error.WriteLine("step: EditSplits");
            EditSplits(root, Check, args);
            if (Environment.GetEnvironmentVariable("LXS_TRACE") == "1") Console.Error.WriteLine("step: ComparisonsAndHistory");
            ComparisonsAndHistory(root, Check, args);
            if (Environment.GetEnvironmentVariable("LXS_TRACE") == "1") Console.Error.WriteLine("step: TableFixes");
            TableFixes(root, Check, args);
            if (Environment.GetEnvironmentVariable("LXS_TRACE") == "1") Console.Error.WriteLine("step: LayoutEditorStageC");
            LayoutEditorStageC(root, Check, args);
            AutosplitterLogStress(root, Check);
            if (Environment.GetEnvironmentVariable("LXS_TRACE") == "1") Console.Error.WriteLine("step: NativeStorage");
            NativeStorage(window, root, Check);
            if (Environment.GetEnvironmentVariable("LXS_TRACE") == "1") Console.Error.WriteLine("step: PracticeMode");
            PracticeMode(window, root, Check);
            if (Environment.GetEnvironmentVariable("LXS_TRACE") == "1") Console.Error.WriteLine("step: SaveReliability");
            SaveReliability(window, root, Check);
            DirtyTitle(window, app, Check);
            if (Environment.GetEnvironmentVariable("LXS_TRACE") == "1") Console.Error.WriteLine("step: NestedMenus");
            NestedMenus(window, app, Check);
            if (Environment.GetEnvironmentVariable("LXS_TRACE") == "1") Console.Error.WriteLine("step: DesignSystem");
            DesignSystem(window, app, Check);
            if (Environment.GetEnvironmentVariable("LXS_TRACE") == "1") Console.Error.WriteLine("step: KeyboardNavigation");
            KeyboardNavigation(window, app, Check);

        onlyDone:
            // The desktop binary is its own isolated ASL host (sandbox applied).
            using var host = new AslHostClient(_ => { });
            var sandbox = host.Request(new JsonObject { ["op"] = "sandbox" }, TimeSpan.FromSeconds(30));
            Check(((string?)sandbox["status"] ?? "").Contains("Seccomp: 2"), $"desktop binary serves as the sandboxed asl-host ({sandbox.ToJsonString()})");
        }
        catch (Exception ex)
        {
            failures.Add("unexpected " + ex);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
        foreach (var f in failures) Console.Error.WriteLine("FAIL: desktop: " + f);
        if (failures.Count == 0) Console.WriteLine("PASS: desktop (headless): hotkeys/menu actions, rendering, editor preview revert, all windows, attempts, layout switching, " +
            "autosplitter with concurrent settings requests, UI error handling, desktop asl-host sandbox.");
        return failures.Count == 0 ? 0 : 3;
    }
}
