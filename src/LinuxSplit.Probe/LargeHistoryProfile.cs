using System.Diagnostics;
using LinuxSplit.Configuration;
using LinuxSplit.Timing;

/// <summary>
/// <c>LinuxSplit.Probe large-history-profile [segments] [attempts]</c>: times each part of what a reset and a comparison
/// switch do with a large synthetic history (default 200 × 20,000), one part at a time, so the dominant costs can be
/// told apart. Prints milliseconds; changes nothing outside a temporary folder.
/// </summary>
internal static class LargeHistoryProfile
{
    public static int Run(int segments, int attempts)
    {
        double Ms(Action a) { var sw = Stopwatch.StartNew(); a(); return sw.Elapsed.TotalMilliseconds; }
        void Line(string what, double ms) => Console.WriteLine($"{what,-58} {ms,10:0.0} ms");

        Run run = null!;
        Line($"build synthetic run {segments}×{attempts}", Ms(() => run = ComparisonTests.Large(segments, attempts)));
        Line("clone run", Ms(() => run.Clone()));
        Line("copy histories to arrays (no clone)", Ms(() => { foreach (var s in run.Segments) _ = s.SegmentHistory.ToArray(); }));
        var copy = run.Clone();
        Line("FixSplits (LiveSplit's ResetSplits)", Ms(() => RunMaintenance.FixSplits(copy)));
        Line("FixSplits again (already fixed)", Ms(() => RunMaintenance.FixSplits(copy)));
        foreach (var method in new[] { TimingMethod.RealTime, TimingMethod.GameTime })
            foreach (var c in ComparisonNames.Generated)
                Line($"generate {c} ({(method == TimingMethod.RealTime ? "RT" : "GT")})", Ms(() => ComparisonGenerator.Generate(run, c, method)));
        Line("Sum of Best (combined segments, RT)", Ms(() => SumOfSegments.SumOfBest(run, TimingMethod.RealTime, false, useCurrentRun: true)));
        Line("Sum of Best (simple, RT)", Ms(() => SumOfSegments.SumOfBest(run, TimingMethod.RealTime, true, useCurrentRun: true)));
        Line("history views (attempt list, summary, one segment)", Ms(() => { RunHistory.Attempts(run); RunHistory.Summary(run, TimingMethod.RealTime); RunHistory.Segment(run, segments / 2, TimingMethod.RealTime); }));

        string dir = Path.Combine(Path.GetTempPath(), $"lxs-profile-{Environment.ProcessId}");
        Directory.CreateDirectory(dir);
        try
        {
            string file = Path.Combine(dir, "large.lss");
            Line("save .lss (serialize + write)", Ms(() => LssFile.Save(run, file)));
            Console.WriteLine($"{"  file size",-58} {new FileInfo(file).Length / 1048576.0,10:0.0} MiB");
            string xml = "";
            Line("serialize .lss to a string only", Ms(() => xml = LssFile.Serialize(run)));
            if (new FileInfo(file).Length < 64 << 20) Line("load .lss", Ms(() => LssFile.Load(file)));
            else Console.WriteLine("  (not loaded: larger than a splits file may be)");
        }
        finally { Directory.Delete(dir, true); }

        // The engine: a reset with saving after two splits, then the first snapshot, as the timer window does.
        var clock = new ManualClock();
        var engine = new TimerEngine(run, clock) { ManualRepeatGuard = TimeSpan.Zero };
        engine.SelectComparison(ComparisonNames.AverageSegments);
        Line("first snapshot (Average Segments)", Ms(() => engine.Snapshot()));
        Line("cached snapshot", Ms(() => engine.Snapshot()));
        Line("PB chance", Ms(() => _ = engine.Snapshot().PbChance));
        engine.Execute(TimerCommand.Start);
        clock.Advance(TimeSpan.FromSeconds(40)); engine.Execute(TimerCommand.Split);
        clock.Advance(TimeSpan.FromSeconds(40)); engine.Execute(TimerCommand.Split);
        Line("snapshot while running (cached)", Ms(() => engine.Snapshot()));
        Line("reset with saving (Execute; first reset: full FixSplits)", Ms(() => engine.Execute(TimerCommand.Reset)));
        engine.Snapshot();
        engine.Execute(TimerCommand.Start);
        clock.Advance(TimeSpan.FromSeconds(40)); engine.Execute(TimerCommand.Split);
        Line("split (Execute)", Ms(() => { clock.Advance(TimeSpan.FromSeconds(40)); engine.Execute(TimerCommand.Split); }));
        Line("snapshot after the split", Ms(() => engine.Snapshot()));
        Line("reset with saving (Execute; incremental FixSplits)", Ms(() => engine.Execute(TimerCommand.Reset)));
        Line("first snapshot after reset", Ms(() => engine.Snapshot()));
        Line("PB chance after reset", Ms(() => _ = engine.Snapshot().PbChance));
        foreach (var c in ComparisonNames.Generated)
            Line($"switch to {c} + snapshot", Ms(() => { engine.SelectComparison(c); engine.Snapshot(); }));
        engine.Execute(TimerCommand.Start);
        Line("reset without saving (Execute)", Ms(() => engine.Execute(TimerCommand.ResetWithoutSaving)));
        Line("first snapshot after reset without saving", Ms(() => engine.Snapshot()));

        // What a frame costs while running: the snapshot and each component of the default layout, evaluated alone.
        engine.SelectComparison(ComparisonNames.AverageSegments);
        engine.Execute(TimerCommand.Start);
        clock.Advance(TimeSpan.FromSeconds(40)); engine.Execute(TimerCommand.Split);
        clock.Advance(TimeSpan.FromSeconds(10));
        engine.Snapshot();
        var layout = LinuxSplit.Layout.LayoutDocument.CreateDefault();
        void Frame(string what, Action a)
        {
            a();
            long bytes = GC.GetAllocatedBytesForCurrentThread();
            double ms = Ms(() => { for (int i = 0; i < 10; i++) { clock.Advance(TimeSpan.FromMilliseconds(16)); a(); } }) / 10;
            Console.WriteLine($"{what,-58} {ms,10:0.00} ms {(GC.GetAllocatedBytesForCurrentThread() - bytes) / 10 / 1024.0,10:0.0} KiB");
        }
        Frame("frame: snapshot", () => engine.Snapshot());
        Frame("frame: snapshot + whole default layout", () => LinuxSplit.Layout.LayoutEvaluator.Evaluate(layout, engine.Snapshot(), clock.Now.TotalMilliseconds));
        foreach (var component in layout.Components)
        {
            var one = new LinuxSplit.Layout.LayoutDocument { Components = [component] };
            var state = engine.Snapshot();
            Frame($"frame: {component.GetType().Name} only", () => LinuxSplit.Layout.LayoutEvaluator.Evaluate(one, state, clock.Now.TotalMilliseconds));
        }
        var pbChance = new LinuxSplit.Layout.LayoutDocument { Components = [new LinuxSplit.Layout.PbChanceComponent()] };
        Frame("frame: PbChanceComponent only (not in the default layout)", () => LinuxSplit.Layout.LayoutEvaluator.Evaluate(pbChance, engine.Snapshot(), clock.Now.TotalMilliseconds));
        engine.Execute(TimerCommand.ResetWithoutSaving);
        return 0;
    }

    private sealed class ManualClock : ITimerClock
    {
        private TimeSpan _now;
        public TimeSpan Now => _now;
        public DateTimeOffset WallClock => DateTimeOffset.UnixEpoch + _now;
        public void Advance(TimeSpan t) => _now += t;
    }
}
