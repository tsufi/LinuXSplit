namespace LinuxSplit.Timing;

/// <summary>Timer states the Layout Editor preview can show (Live = the real timer).</summary>
public enum PreviewScenario { Live, NotRunning, Running, Paused, Ahead, Behind, Gaining, Losing, Gold, Completed, NewPersonalBest }

/// <summary>
/// Builds a private timer for layout previews: a deep copy of the run, a manual (frozen) clock, and real timer
/// commands that drive it into the requested state. Deltas, golds and colours come from the timer engine itself, so
/// the preview matches what the layout shows during a real run. The source run, the real timer, its history and the
/// autosplitter are never touched, and nothing is saved.
/// <para>The run is split at comparison pace scaled per scenario: Ahead (every segment 3 % faster: ahead and gaining),
/// Behind (3 % slower: behind and losing), Gaining (behind, the last segment faster), Losing (ahead, the last segment
/// slower), Gold (ahead, the last segment beats the best segment), Completed (finished 1 % behind) and New Personal Best
/// (finished 2 % ahead). Running and Paused split at exact pace and stop half-way through the current segment.</para>
/// </summary>
public static class PreviewSimulation
{
    /// <summary>Segment times used when the run has no comparison or best segment for a segment.</summary>
    public static readonly TimeSpan DefaultSegment = TimeSpan.FromSeconds(60);

    public static TimerEngine Create(Run source, PreviewScenario scenario, TimingMethod method, string comparison)
    {
        if (scenario == PreviewScenario.Live) throw new ArgumentException("Live uses the real timer.", nameof(scenario));
        var run = source.Clone();
        var clock = new ManualTimerClock();
        var engine = new TimerEngine(run, clock);
        engine.Execute(TimerCommand.SetTimingMethod, method: method);
        if (engine.Comparisons.Contains(comparison)) engine.SelectComparison(comparison);
        if (scenario == PreviewScenario.NotRunning) return engine;

        int n = run.Segments.Count;
        var targets = Targets(engine, method);
        var golds = run.Segments.Select((s, i) => s.BestSegmentTime[method] is { } g && g > TimeSpan.Zero ? g : Scale(targets[i], 0.9)).ToArray();
        bool finish = scenario is PreviewScenario.Completed or PreviewScenario.NewPersonalBest;
        // The current segment (where Running/Paused stop) is the third one, or the last for short runs.
        int splits = finish ? n : Math.Min(2, n - 1);
        if (scenario is PreviewScenario.Gaining or PreviewScenario.Losing or PreviewScenario.Gold && splits == 0) splits = Math.Min(1, n);

        Advance(clock, TimeSpan.FromMilliseconds(10));
        engine.Execute(TimerCommand.Start);
        if (method == TimingMethod.GameTime) engine.Execute(TimerCommand.InitializeGameTime);
        for (int i = 0; i < splits; i++)
        {
            bool last = i == splits - 1;
            double factor = scenario switch
            {
                PreviewScenario.Ahead => 0.97,
                PreviewScenario.Behind => 1.03,
                PreviewScenario.Gaining => last ? 0.98 : 1.06,
                PreviewScenario.Losing => last ? 1.02 : 0.94,
                PreviewScenario.Gold => 0.97,
                PreviewScenario.Completed => 1.01,
                PreviewScenario.NewPersonalBest => 0.98,
                _ => 1.0,
            };
            var segment = Scale(targets[i], factor);
            if (scenario == PreviewScenario.Gold && last) segment = Scale(golds[i], 0.98);
            Advance(clock, segment);
            engine.Execute(TimerCommand.Split);
        }
        if (!finish)
        {
            Advance(clock, Scale(targets[Math.Min(splits, n - 1)], 0.5));
            if (scenario == PreviewScenario.Paused) engine.Execute(TimerCommand.Pause);
        }
        return engine;
    }

    /// <summary>Per-segment comparison durations for the method (fallbacks: Personal Best, then <see cref="DefaultSegment"/>).</summary>
    private static TimeSpan[] Targets(TimerEngine engine, TimingMethod method)
    {
        var segments = engine.Snapshot().Segments;
        var run = engine.Run;
        var result = new TimeSpan[segments.Count];
        TimeSpan? previousComparison = TimeSpan.Zero, previousPb = TimeSpan.Zero;
        for (int i = 0; i < segments.Count; i++)
        {
            TimeSpan? cmp = segments[i].ComparisonMs is { } c ? TimeSpan.FromMilliseconds(c) : null;
            TimeSpan? pb = run.Segments[i].PersonalBestSplitTime[method];
            TimeSpan? duration = cmp - previousComparison is { } d && d > TimeSpan.Zero ? d
                : pb - previousPb is { } p && p > TimeSpan.Zero ? p : null;
            result[i] = duration ?? DefaultSegment;
            previousComparison = cmp;
            previousPb = pb;
        }
        return result;
    }

    private static TimeSpan Scale(TimeSpan t, double factor) => TimeSpan.FromTicks((long)Math.Round(t.Ticks * factor));

    private static void Advance(ManualTimerClock clock, TimeSpan by) => clock.Advance(by);
}
