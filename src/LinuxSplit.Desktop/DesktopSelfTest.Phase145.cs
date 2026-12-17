using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using LinuxSplit.Configuration;

namespace LinuxSplit.Desktop;

/// <summary>
/// Phase 14.5: regression test for the Autosplitter window log crash (container recycling in the log list): rapid
/// log updates beyond the 300-line cap, clearing, filtering, resizing, scrolling and reopening, with layout and
/// rendering after every step.
/// </summary>
public static partial class DesktopSelfTest
{
    private static void AutosplitterLogStress(string root, Action<bool, string> check)
    {
        using var app = new AppController(new ConfigStore(Path.Combine(root, "log-stress")));
        var rnd = new Random(14);
        string[] kinds = ["ERROR: script failed", "WARNING: needs your approval", " timer split", "attached to re9.exe", "plain line", ""];
        Exception? failure = null;
        int realized = 0;
        for (int round = 0; round < 3 && failure is null; round++)
        {
            var window = new AutosplitterWindow(app);
            window.Show();
            try
            {
                for (int i = 0; i < 600; i++)
                {
                    int burst = rnd.Next(1, 40);
                    for (int k = 0; k < burst; k++) app.AddLog($"{i}/{k} {kinds[rnd.Next(kinds.Length)]} {new string('x', rnd.Next(0, 160))}");
                    if (i % 41 == 40) app.ClearAutosplitterLog();
                    if (i % 13 == 0) window.Height = 480 + rnd.Next(700);
                    if (i % 17 == 0) window.Width = 520 + rnd.Next(500);
                    if (i % 29 == 0) window.Panel.FilterBox.Text = i % 58 == 0 ? "" : "time";
                    window.Panel.RefreshStatus();
                    if (window.Panel.LogList.Scroll is { } scroll && i % 7 == 0)
                        scroll.Offset = new Avalonia.Vector(0, rnd.NextDouble() * Math.Max(0, scroll.Extent.Height));
                    Dispatcher.UIThread.RunJobs();
                    if (i % 3 == 0) window.CaptureRenderedFrame();
                }
                realized += window.Panel.LogList.GetRealizedContainers().Count();
            }
            catch (Exception ex) { failure = ex; }
            finally { window.Close(); Dispatcher.UIThread.RunJobs(); }
        }
        check(failure is null, $"Autosplitter log survives rapid updates, clearing, filtering, resizing, scrolling and reopening ({failure?.GetType().Name}: {failure?.Message}\n{failure?.StackTrace?.Split((char)10).Take(14).Aggregate("", (a, b) => a + b.Trim() + " | ")})");
        check(realized > 0, "log lines were realized");
        var (lines, _) = app.AutosplitterLogSnapshot;
        var probe = new AutosplitterWindow(app);
        probe.Show();
        probe.Panel.RefreshStatus();
        Dispatcher.UIThread.RunJobs();
        int before = probe.Panel.LogList.ItemCount;
        for (int k = 0; k < 5; k++) app.AddLog("after the cap " + k); // the log stays at 300 lines
        probe.Panel.RefreshStatus();
        check(lines.Count == 300 && before == 300 && probe.Panel.LogList.ItemCount == 300 && probe.Panel.LogList.Items.Cast<string>().Last() .EndsWith("after the cap 4"),
            $"a full log (300 lines) keeps showing new lines ({lines.Count}, {before})");
        check(AutosplitterPanel.LogBrush(null) == Ui.Secondary && AutosplitterPanel.LogBrush("x ERROR y") == Ui.Accent, "the log line colours are null-safe");
        probe.Close();
    }
}
