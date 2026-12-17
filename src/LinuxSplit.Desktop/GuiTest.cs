using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using LinuxSplit.Configuration;

namespace LinuxSplit.Desktop;

/// <summary>
/// <c>linuxsplit --gui-test [screenshot-dir]</c>: runs the real application (the platform's windowing backend, not
/// headless) with a temporary configuration, as a new user. It opens the timer, Getting Started and the Autosplitter
/// window, stresses the autosplitter log (rapid updates beyond its cap, clearing, filtering, resizing, reopening),
/// optionally saves pictures of its own windows, and exits with 0 when nothing failed. Meant for isolated sessions
/// (e.g. a virtual compositor); it never touches the user's configuration.
/// </summary>
public static partial class GuiTest
{
    public static int Run(string[] args)
    {
        string root = Path.Combine(Path.GetTempPath(), $"linuxsplit-gui-test-{Environment.ProcessId}");
        Environment.SetEnvironmentVariable("XDG_DATA_HOME", Path.Combine(root, "xdg-data"));
        Environment.SetEnvironmentVariable("XDG_CACHE_HOME", Path.Combine(root, "xdg-cache"));
        Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", Path.Combine(root, "xdg-config"));
        GlobalHotkeyBackends.BlockedForTests = true;
        string? shots = args.FirstOrDefault();
        if (shots is not null) Directory.CreateDirectory(shots);
        var failures = new List<string>();
        int code;
        using (var app = new AppController(new ConfigStore(Path.Combine(root, "config"))))
        {
            App.Controller = app;
            App.GuiTestScript = lifetime => Dispatcher.UIThread.Post(async () =>
            {
                try { await Script(app, lifetime, shots, failures); }
                catch (Exception ex) { failures.Add("unexpected " + ex); }
                finally { lifetime.Shutdown(failures.Count == 0 ? 0 : 1); }
            });
            code = Program.BuildAvaloniaApp().StartWithClassicDesktopLifetime([]);
        }
        try { Directory.Delete(root, true); } catch (IOException) { }
        foreach (var f in failures) Console.WriteLine("FAIL " + f);
        Console.WriteLine(failures.Count == 0 && code == 0 ? "GUI TEST PASSED" : "GUI TEST FAILED");
        return failures.Count == 0 && code == 0 ? 0 : 1;
    }

    private static async Task Wait(int ms) => await Task.Delay(ms);

    private static void Shot(Window w, string? dir, string name)
    {
        if (dir is null || w.Bounds.Width < 1) return;
        // The whole window (with its background), as the user sees it.
        var size = new PixelSize((int)w.Bounds.Width, (int)w.Bounds.Height);
        using var bitmap = new RenderTargetBitmap(size);
        bitmap.Render(w);
        using var file = File.Create(Path.Combine(dir, name + ".png"));
        bitmap.Save(file, new PngBitmapEncoderOptions());
    }

    private static async Task Script(AppController app, IClassicDesktopStyleApplicationLifetime lifetime, string? shots, List<string> failures)
    {
        var main = (MainWindow)lifetime.MainWindow!;
        await Wait(1500);
        if (!main.IsVisible) failures.Add("the timer window is not visible");
        if (app.IsFirstRun && lifetime.Windows.OfType<WelcomeWindow>().FirstOrDefault() is not { } welcome) failures.Add("Getting Started did not open for the new configuration");
        else if (lifetime.Windows.OfType<WelcomeWindow>().FirstOrDefault() is { } w) { Shot(w, shots, "getting-started"); w.Close(); }
        Shot(main, shots, "timer");
        // LINUXSPLIT_GUI_TEST_ONLY=editor: only the Layout Editor (one run per display scale).
        if (Environment.GetEnvironmentVariable("LINUXSPLIT_GUI_TEST_ONLY") == "editor")
        {
            await LayoutEditorGui(app, main, shots, failures);
            Console.WriteLine($"gui-test: {AppInfo.Describe()}, windowing: {main.PlatformImpl?.GetType().Name ?? "?"}");
            return;
        }
        // LINUXSPLIT_GUI_TEST_ONLY=gallery: one picture of every window and common dialog (design collection).
        if (Environment.GetEnvironmentVariable("LINUXSPLIT_GUI_TEST_ONLY") == "gallery")
        {
            await Gallery(app, main, shots, failures);
            Console.WriteLine($"gui-test: {AppInfo.Describe()}, windowing: {main.PlatformImpl?.GetType().Name ?? "?"}");
            return;
        }
        // LINUXSPLIT_GUI_TEST_ONLY=windowperf: window opening times and memory (repeated opening and closing).
        if (Environment.GetEnvironmentVariable("LINUXSPLIT_GUI_TEST_ONLY") == "windowperf")
        {
            await WindowPerf(app, main, failures);
            return;
        }
        // LINUXSPLIT_GUI_TEST_ONLY=menus: only the timer menu checks (one run per display scale).
        if (Environment.GetEnvironmentVariable("LINUXSPLIT_GUI_TEST_ONLY") == "menus")
        {
            await MenuWalk(app, main, shots, "menu", failures);
            await MenuEdges(app, main, shots, failures);
            Console.WriteLine($"gui-test: {AppInfo.Describe()}, windowing: {main.PlatformImpl?.GetType().Name ?? "?"}");
            return;
        }
        // Menu pictures, then the same with a run in progress (disabled entries), keyboard and screen edges.
        await MenuWalk(app, main, shots, "menu", failures);
        app.Settings.RecentSplits.Insert(0, "/nonexistent/Example Game - Any%.lss");
        await MenuEdges(app, main, shots, failures);
        app.Settings.RecentSplits.Remove("/nonexistent/Example Game - Any%.lss");
        await EditSplitsGui(app, main, shots, failures);
        await HistoryGui(app, main, shots, failures);
        await LayoutEditorGui(app, main, shots, failures);
        var rnd = new Random(145);
        for (int round = 0; round < 3; round++)
        {
            var window = new AutosplitterWindow(app);
            window.Show(main);
            await Wait(300);
            for (int i = 0; i < 150; i++)
            {
                for (int k = rnd.Next(1, 40); k > 0; k--) app.AddLog($"{round}/{i}/{k} {(k % 5 == 0 ? "ERROR: failed" : k % 3 == 0 ? "WARNING: x" : "attached line")} {new string('x', rnd.Next(0, 120))}");
                if (i % 23 == 22) app.ClearAutosplitterLog();
                if (i % 11 == 0) window.Height = 480 + rnd.Next(500);
                if (i % 13 == 0) window.Width = 520 + rnd.Next(400);
                if (i % 17 == 0) window.Panel.FilterBox.Text = i % 34 == 0 ? "" : "time";
                window.Panel.RefreshStatus();
                if (window.Panel.LogList.Scroll is { } scroll && i % 5 == 0) scroll.Offset = new Vector(0, rnd.NextDouble() * scroll.Extent.Height);
                await Wait(15); // real layout and rendering between steps
            }
            if (round == 0) Shot(window, shots, "autosplitter-log");
            window.Close();
            await Wait(200);
        }
        if (!main.IsVisible) failures.Add("the timer window disappeared");
        Console.WriteLine($"gui-test: {AppInfo.Describe()}, windowing: {main.PlatformImpl?.GetType().Name ?? "?"}");
    }
}
