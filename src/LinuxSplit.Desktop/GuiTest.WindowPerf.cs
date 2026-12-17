using Avalonia.Controls;
using LinuxSplit.Configuration;

namespace LinuxSplit.Desktop;

public static partial class GuiTest
{
    /// <summary>
    /// <c>LINUXSPLIT_GUI_TEST_ONLY=windowperf</c>: opens and closes each main window repeatedly on the real windowing
    /// backend and prints, per window, the time from creating it to its first drawn frame (median and maximum), the
    /// managed memory allocated per opening and the garbage collections. Afterwards, the managed memory still in use
    /// compared with before (after full collections) shows whether closed windows are kept alive. Uses only window
    /// constructors that also exist in Stage G, so the same file measures both builds.
    /// </summary>
    internal static async Task WindowPerf(AppController app, MainWindow main, List<string> failures)
    {
        string file = Path.Combine(app.Store.Root, "gui-test-splits", "Perf Test.lss");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        LssFile.Save(DesktopSelfTest.ComparisonsFixture(), file);
        if (app.OpenSplits(file).Error is { } error) { failures.Add("windowperf: " + error); return; }
        int rounds = int.TryParse(Environment.GetEnvironmentVariable("LINUXSPLIT_WINDOWPERF_ROUNDS"), out int r) ? r : 12;
        var windows = new (string Name, Func<Window> Create)[]
        {
            ("Settings", () => new SettingsWindow(app)),
            ("Edit Splits", () => new SplitsWindow(app)),
            ("Run History", () => new HistoryWindow(app)),
            ("Layout Editor", () => new LayoutEditorWindow(app)),
            ("Community Content", () => new CommunityWindow(app)),
            ("Autosplitter Settings", () => new AutosplitterWindow(app)),
            ("Autosplitter Mode", () => new ModeWindow(app)),
            ("Web Displays", () => new WebDisplayWindow(app)),
            ("Layouts & Backups", () => new LayoutsWindow(app)),
        };
        static long Managed()
        {
            for (int i = 0; i < 3; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); }
            return GC.GetTotalMemory(true);
        }
        async Task<double> OpenOnce(Func<Window> create)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var w = create();
            var frame = new TaskCompletionSource();
            w.Opened += (_, _) => w.RequestAnimationFrame(_ => frame.TrySetResult());
            w.Show(main);
            await Task.WhenAny(frame.Task, Task.Delay(5000));
            double ms = sw.Elapsed.TotalMilliseconds;
            if (!frame.Task.IsCompleted) failures.Add("windowperf: no frame within 5 s");
            await Wait(60);
            w.Close();
            await Wait(60);
            return ms;
        }
        foreach (var (_, create) in windows) await OpenOnce(create); // warm-up: JIT, styles, fonts
        long baseline = Managed();
        Console.WriteLine($"windowperf: rounds {rounds}, scale {main.RenderScaling}, baseline managed {baseline / 1048576.0:0.0} MiB");
        foreach (var (name, create) in windows)
        {
            var times = new List<double>();
            long alloc0 = GC.GetTotalAllocatedBytes(true);
            int g0 = GC.CollectionCount(0), g1 = GC.CollectionCount(1), g2 = GC.CollectionCount(2);
            for (int i = 0; i < rounds; i++) times.Add(await OpenOnce(create));
            double allocPer = (GC.GetTotalAllocatedBytes(true) - alloc0) / (double)rounds / 1048576.0;
            times.Sort();
            Console.WriteLine($"windowperf: {name,-22} first frame median {times[times.Count / 2],6:0.0} ms, max {times[^1],6:0.0} ms, " +
                              $"alloc {allocPer,5:0.00} MiB/open, GC {GC.CollectionCount(0) - g0}/{GC.CollectionCount(1) - g1}/{GC.CollectionCount(2) - g2}");
        }
        long after = Managed();
        Console.WriteLine($"windowperf: managed after {windows.Length * rounds} openings: {after / 1048576.0:0.0} MiB ({(after - baseline) / 1048576.0:+0.0;-0.0} MiB), " +
                          $"open windows {main.OwnedWindows.Count}");
    }
}
