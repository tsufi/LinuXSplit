using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using LinuxSplit.Configuration;

namespace LinuxSplit.Desktop;

/// <summary>Phase 14: a completely new configuration (first run), Getting Started, version and log file.</summary>
public static partial class DesktopSelfTest
{
    private static void Phase14(string root, Action<bool, string> check, string[] args)
    {
        string fresh = Path.Combine(root, "fresh-user", "config");
        using (var app = new AppController(new ConfigStore(fresh)))
        {
            check(app.IsFirstRun && app.Settings.ShowWelcome, "a new configuration is recognised as the first run");
            var main = new MainWindow(app);
            main.Show();
            var welcome = new WelcomeWindow(app, main);
            welcome.Show(main);
            Dispatcher.UIThread.RunJobs();
            check(welcome.Cards.Count == 8 && welcome.Cards.Any(c => c.Contains("LiveSplit splits")) && welcome.Cards.Any(c => c.Contains("OBS")),
                $"Getting Started offers splits/layout import, modes, autosplitters, hotkeys, OBS, community and backups ({welcome.Cards.Count})");
            if (args is ["--screenshot", var shot])
            {
                using var file = File.Create(Path.ChangeExtension(shot, null) + "-welcome.png");
                welcome.CaptureRenderedFrame()?.Save(file, new PngBitmapEncoderOptions());
            }
            welcome.Close();
            Dispatcher.UIThread.RunJobs();
            check(!app.Settings.ShowWelcome && !new ConfigStore(fresh).LoadSettings().ShowWelcome, "closing Getting Started dismisses it (saved)");
            check(app.Layout.Components.Count > 0 && app.Engine.Run.Segments.Count > 0, "a new user gets a default layout and run");
            main.Close();
        }
        using (var again = new AppController(new ConfigStore(fresh)))
            check(!again.IsFirstRun, "the second start is not a first run");
        string log = Path.Combine(fresh, "logs", "linuxsplit.log");
        check(File.Exists(log) && File.ReadAllText(log).Contains($"LinuXSplit {AppInfo.Version}"), "the log file exists with the version header");
        check(AppInfo.Version.StartsWith(AppInfo.NumericVersion) && System.Text.RegularExpressions.Regex.IsMatch(AppInfo.NumericVersion, @"^\d+\.\d+\.\d+$"),
            $"version format ({AppInfo.Version})");
    }
}
