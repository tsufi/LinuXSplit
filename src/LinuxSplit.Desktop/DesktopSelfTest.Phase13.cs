using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using LinuxSplit.Configuration;
using LinuxSplit.Integration;

namespace LinuxSplit.Desktop;

/// <summary>Phase 13 in the desktop: settings sections, hotkeys, window options, tray, launcher, session marker, servers.</summary>
public static partial class DesktopSelfTest
{
    private sealed class TestHotkeyBackend : IGlobalHotkeyBackend
    {
        public HotkeyEvent? OnKey;
        public string Name => "test";
        public bool ReportsReleases => true;
        public Task<GlobalHotkeyStatus> StartAsync(IReadOnlyDictionary<HotkeyAction, HotkeyBinding> b, HotkeyEvent k, CancellationToken ct)
        {
            OnKey = k;
            return Task.FromResult(new GlobalHotkeyStatus(GlobalHotkeyState.Active, $"{b.Count} active", Name, b.ToDictionary(x => x.Key, x => x.Value.ToString())));
        }
        public void Dispose() { }
    }

    private static int FreeTcpPort()
    {
        var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        l.Start();
        int port = ((System.Net.IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    private static void Phase13(MainWindow window, AppController app, string root, Action<bool, string> check, string[] args)
    {
        static void Step(string what) { if (Environment.GetEnvironmentVariable("LXS_TRACE") == "1") Console.Error.WriteLine("phase13: " + what); }
        Step("settings");
        // Settings: every section opens, in the Split Ring frame.
        var settings = new SettingsWindow(app);
        settings.Show();
        foreach (string section in SettingsWindow.SectionNames)
        {
            settings.Show(section);
            Dispatcher.UIThread.RunJobs();
        }
        check(settings.Current == SettingsWindow.SectionNames[^1], "Settings: every section opens");
        settings.Show("Web Displays");
        Dispatcher.UIThread.RunJobs();
        check(settings.FirewallCommand.Text is { Length: > 0 } cmd && cmd.Contains($"{app.Settings.Web.Port}") && cmd.Contains($"{app.Settings.Web.ThemePort}") && cmd.StartsWith("sudo"),
            $"Settings → Web Displays: a firewall command for the configured ports ({settings.FirewallCommand.Text})");
        if (args is ["--screenshot", var shot])
        {
            foreach (string section in new[] { "Hotkeys", "Web Displays", "External integrations" })
            {
                settings.Show(section);
                Dispatcher.UIThread.RunJobs();
                using var file = File.Create(Path.ChangeExtension(shot, null) + "-settings-" + section.Split(' ')[0].ToLowerInvariant() + ".png");
                settings.CaptureRenderedFrame()?.Save(file, new PngBitmapEncoderOptions());
            }
        }
        settings.Close();

        Step("Global hotkeys (test backen");
        // Global hotkeys (test backend): enabled, a press runs the action once, the window does not handle the same key.
        TestHotkeyBackend? backend = null;
        app.GlobalHotkeyBackendFactory = () => backend = new TestHotkeyBackend();
        app.Settings.GlobalHotkeys.Enabled = true;
        app.Settings.GlobalHotkeys.Bindings["ToggleGlobalHotkeys"] = "Ctrl+F9";
        app.GlobalHotkeys.ApplyAsync().GetAwaiter().GetResult();
        check(app.GlobalHotkeys.Status.State == GlobalHotkeyState.Active && backend is not null, $"global hotkeys register ({app.GlobalHotkeys.Status.Message})");
        app.Engine.ManualRepeatGuard = TimeSpan.Zero;
        var phase = app.Engine.Phase;
        backend!.OnKey!(HotkeyAction.SplitOrStart, "np1", true);
        backend.OnKey!(HotkeyAction.SplitOrStart, "np1", true); // held
        backend.OnKey!(HotkeyAction.SplitOrStart, "np1", false);
        check(app.Engine.Phase == Timing.RunPhase.Running && phase == Timing.RunPhase.NotRunning && app.Engine.CurrentSplitIndex == 0,
            "a global hotkey starts the timer once (a held key does not split)");
        check(window.InWindowAction(Key.NumPad1, KeyModifiers.None) is null && window.InWindowAction(Key.Space, KeyModifiers.None) == HotkeyAction.SplitOrStart,
            "keys registered globally are not handled twice by the window; in-window keys still work");
        app.Settings.Hotkeys["Reset"] = "Ctrl+R";
        check(window.InWindowAction(Key.R, KeyModifiers.Control) == HotkeyAction.Reset && window.InWindowAction(Key.R, KeyModifiers.None) is null, "in-window hotkeys with modifiers");
        app.Settings.Hotkeys["Reset"] = "R";
        bool active = app.Settings.GlobalHotkeys.Active;
        backend.OnKey!(HotkeyAction.ToggleGlobalHotkeys, "t", true);
        backend.OnKey!(HotkeyAction.ToggleGlobalHotkeys, "t", false);
        check(app.Settings.GlobalHotkeys.Active == !active && new ConfigStore(app.Store.Root).LoadSettings().GlobalHotkeys.Active == !active, "Toggle Global Hotkeys switches and is saved");
        backend.OnKey!(HotkeyAction.Reset, "r3", true);
        check(app.Engine.Phase == Timing.RunPhase.Running, "toggled off: other global hotkeys do nothing");
        app.RunHotkeyAction(HotkeyAction.ToggleGlobalHotkeys);
        bool top = app.EffectiveTopmost;
        app.RunHotkeyAction(HotkeyAction.ToggleAlwaysOnTop);
        window.Frame();
        check(app.EffectiveTopmost == !top && window.Topmost == !top, "Toggle Always On Top changes the window immediately");
        app.RunHotkeyAction(HotkeyAction.Reset);
        app.Settings.GlobalHotkeys.Enabled = false;
        app.GlobalHotkeys.ApplyAsync().GetAwaiter().GetResult();
        check(app.GlobalHotkeys.Status.State == GlobalHotkeyState.Off && window.InWindowAction(Key.NumPad1, KeyModifiers.None) is null, "global hotkeys can be turned off");

        Step("Window placement and the tr");
        // Window placement and the tray.
        window.RememberPlacement();
        app.Settings.Window.X = -50000;
        app.Settings.Window.Y = -50000;
        check(!window.RestorePlacement(), "a position on a disconnected monitor is not restored");
        app.Settings.Desktop.TrayIcon = true;
        window.Tray ??= new TrayController(app, window, null);
        window.Tray.Apply();
        check(window.Tray.Shown || window.Tray.Error is not null, $"the tray icon is created or its absence explained ({window.Tray.Error})");
        app.Settings.Desktop.TrayIcon = false;
        window.Tray.Apply();
        check(!window.Tray.Shown && window.IsVisible, "turning the tray icon off keeps the timer visible");

        Step("Launcher and autostart");
        // Launcher and autostart (XDG folders of the test).
        var files = DesktopIntegration.InstallLauncher([1, 2, 3]);
        string entry = File.ReadAllText(DesktopIntegration.LauncherPath);
        check(files.All(File.Exists) && DesktopIntegration.LauncherPath.StartsWith(root) && entry.Contains("Exec=\"") && entry.Contains($"Icon={DesktopIntegration.AppId}") &&
              !entry.Contains("MimeType") && entry.Contains("StartupWMClass=linuxsplit"), "the launcher is installed for this user only, without file associations");
        DesktopIntegration.SetAutostart(true, minimized: true);
        check(DesktopIntegration.AutostartEnabled && File.ReadAllText(DesktopIntegration.AutostartPath).Contains("--minimized") && DesktopIntegration.AutostartPath.StartsWith(root),
            "start with the session (minimised)");
        DesktopIntegration.SetAutostart(false, false);
        DesktopIntegration.RemoveLauncher();
        check(!DesktopIntegration.AutostartEnabled && !DesktopIntegration.LauncherInstalled, "autostart and launcher can be removed");
        check(DesktopIntegration.Quote("/a b/\"x\"$y`z\\") == "\"/a b/\\\"x\\\"\\$y\\`z\\\\\"", "Exec paths are quoted per the desktop entry spec");

        Step("Session marker");
        // Session marker: unclean shutdown detection.
        string markerRoot = Path.Combine(root, "marker");
        var marker = new SessionMarker(markerRoot);
        check(!marker.Begin(), "a clean start is not reported");
        File.WriteAllText(Path.Combine(markerRoot, "session.lock"), "999999999\nx\n");
        check(new SessionMarker(markerRoot).Begin() && !new SessionMarker(markerRoot).OtherInstanceRunning(), "an unclean previous shutdown is noticed");
        marker.End();
        check(!File.Exists(Path.Combine(markerRoot, "session.lock")), "a normal exit removes the marker");

        Step("Servers from settings");
        // Servers from settings: tokens are created, ports open on localhost, statistics count, then off again.
        app.Settings.LiveSplitServer.Port = FreeTcpPort();
        app.Settings.LiveSplitServer.Enabled = true;
        app.ApplyLiveSplitServer();
        app.Settings.Integration.Port = FreeTcpPort();
        app.Settings.Integration.Enabled = true;
        app.ApplyIntegrationServer();
        string? pong = null;
        try
        {
            using var tcp = new System.Net.Sockets.TcpClient("127.0.0.1", app.Settings.LiveSplitServer.Port);
            var stream = tcp.GetStream();
            stream.Write("ping\r\n"u8);
            var buf = new byte[16];
            stream.ReadTimeout = 2000;
            pong = System.Text.Encoding.UTF8.GetString(buf, 0, stream.Read(buf)).Trim();
        }
        catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException) { }
        using var http = new System.Net.Http.HttpClient();
        string state = http.GetStringAsync($"http://127.0.0.1:{app.Settings.Integration.Port}/api/v1/state").GetAwaiter().GetResult();
        check(pong == "pong" && app.Settings.LiveSplitServer.ControlToken.Length >= 30 && app.Settings.Integration.ReadToken.Length >= 30 && state.Contains("\"stats\""),
            $"LiveSplit Server and the integration API start from settings with new tokens ({pong})");
        var exported = new ConfigStore(app.Store.Root).LoadSettings().WithoutMachineSpecific();
        check(exported.LiveSplitServer.ControlToken == "" && exported.Integration.ReadToken == "" && !exported.LiveSplitServer.Enabled && exported.Window.X is null,
            "tokens, network access and window placement are not exported");
        app.Settings.LiveSplitServer.Enabled = false;
        app.ApplyLiveSplitServer();
        app.Settings.Integration.Enabled = false;
        app.ApplyIntegrationServer();
        check(!app.LiveSplitServer.Running && !app.IntegrationServer.Running, "turning them off stops both");
        app.SaveSettings();
    }
}
