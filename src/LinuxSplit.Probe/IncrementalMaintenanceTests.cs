using LinuxSplit.Timing;

/// <summary>
/// Stage G.2: a reset checks only what it changed (<see cref="RunMaintenance.FixSplitsAfter"/>) when the run was already
/// in FixSplits' state. Random timer sessions are played on two engines with copies of the same run, one incremental and
/// one always running LiveSplit's full FixSplits; after every command the runs must be identical. Sessions include
/// skipped and undone splits, pauses, game time that is set back (negative segments, removed best segments), personal
/// bests, the three kinds of reset, splits files with irregular history (imported, duplicate, unattached, out of order)
/// and edits between attempts (which make the next reset check everything).
/// </summary>
internal static class IncrementalMaintenanceTests
{
    public static int Fuzz(int sessions, int seed0, Action<bool, string> check)
    {
        int failures = 0, resets = 0;
        for (int seed = seed0; seed < seed0 + sessions; seed++)
        {
            var rng = new Random(seed);
            var run = RandomRun(rng);
            var clockA = new Clock();
            var clockB = new Clock();
            var a = new TimerEngine(run.Clone(), clockA) { ManualRepeatGuard = TimeSpan.Zero };
            var b = new TimerEngine(run.Clone(), clockB) { ManualRepeatGuard = TimeSpan.Zero, IncrementalRunMaintenance = false };
            int steps = rng.Next(40, 400);
            string? difference = null;
            for (int step = 0; step < steps && difference is null; step++)
            {
                var (command, value) = Pick(rng, a);
                var advance = TimeSpan.FromMilliseconds(rng.Next(0, 4000));
                clockA.Now += advance;
                clockB.Now += advance;
                if (command is null)
                {
                    // An edit between attempts: both get the same edited copy.
                    if (a.Phase != RunPhase.NotRunning) continue;
                    var edited = a.CloneRun();
                    var s = edited.Segments[rng.Next(edited.Segments.Count)];
                    switch (rng.Next(3))
                    {
                        case 0: // an edited best segment
                            s.BestSegmentTime = rng.Next(3) == 0 ? default : new TimePair(TimeSpan.FromMilliseconds(rng.Next(-200, 3000)), TimeSpan.FromMilliseconds(rng.Next(0, 3000)));
                            break;
                        case 1: // deleted history
                            if (edited.AttemptHistory.Count > 0)
                                RunMaintenance.DeleteAttempts(edited, edited.AttemptHistory.Where(_ => rng.Next(4) == 0).Select(x => x.Index).ToList());
                            break;
                        default: // a start offset, possibly negative
                            edited.Offset = TimeSpan.FromMilliseconds(rng.Next(-5000, 2000));
                            break;
                    }
                    a.ReplaceRun(edited.Clone());
                    b.ReplaceRun(edited.Clone());
                    continue;
                }
                bool reset = command is TimerCommand.Reset or TimerCommand.ResetWithoutSaving or TimerCommand.ResetAndSetAsPB;
                a.Execute(command.Value, value: value);
                b.Execute(command.Value, value: value);
                if (reset) resets++;
                difference = Compare(a.CloneRun(), b.CloneRun()) ?? Derived(a, rng);
                if (difference is not null) difference = $"seed {seed}, step {step} ({command}): {difference}";
            }
            if (difference is not null)
            {
                failures++;
                if (failures <= 5) check(false, "incremental FixSplits matches the full check: " + difference);
            }
        }
        check(failures == 0, $"incremental FixSplits matches LiveSplit's full FixSplits ({sessions} random sessions, {resets} resets, {failures} different)");
        return failures;
    }

    private static (TimerCommand?, TimeSpan?) Pick(Random rng, TimerEngine e)
    {
        if (e.Phase == RunPhase.NotRunning)
            return rng.Next(12) == 0 ? (null, null) : (TimerCommand.Start, null);
        int r = rng.Next(100);
        return r switch
        {
            < 45 => (TimerCommand.Split, null),
            < 52 => (TimerCommand.SkipSplit, null),
            < 57 => (TimerCommand.UndoSplit, null),
            < 61 => (TimerCommand.TogglePause, null),
            < 64 => (TimerCommand.InitializeGameTime, null),
            < 68 => (TimerCommand.SetGameTime, TimeSpan.FromMilliseconds(rng.Next(0, 200000))), // may go back: negative segments
            < 70 => (TimerCommand.PauseGameTime, null),
            < 72 => (TimerCommand.ResumeGameTime, null),
            < 80 => (TimerCommand.Reset, null),
            < 86 => (TimerCommand.ResetWithoutSaving, null),
            < 88 => (TimerCommand.ResetAndSetAsPB, null),
            _ => (TimerCommand.Split, null),
        };
    }

    /// <summary>A splits file as found in the wild: irregular history, imported and duplicate entries, missing golds.</summary>
    internal static Run RandomRun(Random rng)
    {
        int n = rng.Next(1, 10), attempts = rng.Next(0, 40);
        var run = Run.Create("G", "C", [.. Enumerable.Range(1, n).Select(i => $"S{i}")]);
        if (rng.Next(4) == 0) run.CustomComparisons.Add("Custom");
        int pool = rng.Next(3) == 0 ? 4 : 1000;
        TimeSpan Seg() => TimeSpan.FromMilliseconds(500 + rng.Next(pool) * 211);
        var ids = Enumerable.Range(1, attempts).ToList();
        if (rng.Next(8) == 0) ids = [.. ids.OrderBy(_ => rng.Next())];
        foreach (int id in ids)
        {
            int reached = rng.Next(0, n + 1);
            for (int s = 0; s < reached; s++)
            {
                if (rng.Next(20) == 0) continue;
                run.Segments[s].SegmentHistory[id] = rng.Next(10) == 0 ? default : new TimePair(rng.Next(25) == 0 ? null : Seg(), rng.Next(5) == 0 ? null : Seg());
            }
            run.AttemptHistory.Add(new Attempt(id, default, null, null, null));
        }
        for (int k = 0; k > -rng.Next(0, 3); k--)
            for (int s = 0; s < n; s++)
                if (rng.Next(2) == 0) run.Segments[s].SegmentHistory[k] = new TimePair(Seg(), rng.Next(3) == 0 ? null : Seg());
        if (rng.Next(10) == 0) run.Segments[rng.Next(n)].SegmentHistory[attempts + 2] = new TimePair(Seg(), Seg());
        TimeSpan pb = TimeSpan.Zero;
        for (int s = 0; s < n; s++)
        {
            var times = run.Segments[s].SegmentHistory.Values.Select(v => v.RealTime).Where(t => t is not null).ToList();
            run.Segments[s].BestSegmentTime = rng.Next(6) == 0 ? default : new TimePair(times.Count > 0 ? times.Min() : Seg(), rng.Next(4) == 0 ? null : Seg());
            pb += Seg();
            run.Segments[s].PersonalBestSplitTime = rng.Next(5) == 0 ? default : new TimePair(pb, rng.Next(3) == 0 ? null : pb);
            if (run.CustomComparisons.Count > 0) run.Segments[s].Comparisons["Custom"] = new TimePair(pb + TimeSpan.FromSeconds(rng.Next(-5, 5)), null);
        }
        run.AttemptCount = attempts;
        return run;
    }

    /// <summary>
    /// The engine's kept values (Sum of Best with its cached branches, generated comparisons) against the same values
    /// calculated from a copy of its run without any cache: a stale cache shows up here.
    /// </summary>
    private static string? Derived(TimerEngine e, Random rng)
    {
        var copy = e.CloneRun();
        // The copy leaves out the attempt in progress; its split times go along for Sum of Best (setter is internal).
        var splitTime = typeof(Segment).GetProperty(nameof(Segment.SplitTime))!;
        for (int i = 0; i < copy.Segments.Count; i++) splitTime.SetValue(copy.Segments[i], e.Run.Segments[i].SplitTime);
        foreach (var m in new[] { TimingMethod.RealTime, TimingMethod.GameTime })
        {
            var expected = SumOfSegments.SumOfBest(copy, m, e.SimpleSumOfBest, useCurrentRun: true);
            if (e.SumOfBest(m) != expected) return $"Sum of Best {m}: {e.SumOfBest(m)} vs {expected}";
        }
        var name = ComparisonNames.Generated[rng.Next(ComparisonNames.Generated.Count)];
        var method = rng.Next(2) == 0 ? TimingMethod.RealTime : TimingMethod.GameTime;
        var kept = e.ComparisonTimes(name, method)!;
        var fresh = ComparisonGenerator.Generate(copy, name, method)!;
        return kept.SequenceEqual(fresh) ? null : $"{name} {method} differs from a fresh calculation";
    }

    private static string? Compare(Run x, Run y)
    {
        if (x.AttemptHistory.Count != y.AttemptHistory.Count) return "attempt count";
        for (int i = 0; i < x.AttemptHistory.Count; i++)
            if (x.AttemptHistory[i].Index != y.AttemptHistory[i].Index || x.AttemptHistory[i].Time != y.AttemptHistory[i].Time) return $"attempt {i}";
        for (int i = 0; i < x.Segments.Count; i++)
        {
            Segment a = x.Segments[i], b = y.Segments[i];
            if (a.BestSegmentTime != b.BestSegmentTime) return $"best segment {i}: {a.BestSegmentTime} vs {b.BestSegmentTime}";
            if (a.PersonalBestSplitTime != b.PersonalBestSplitTime) return $"PB {i}";
            if (!a.SegmentHistory.SequenceEqual(b.SegmentHistory))
            {
                var only = a.SegmentHistory.Except(b.SegmentHistory).Concat(b.SegmentHistory.Except(a.SegmentHistory)).Take(4);
                return $"history of segment {i} ({a.SegmentHistory.Count} vs {b.SegmentHistory.Count} entries; differing: {string.Join(", ", only)}; best {a.BestSegmentTime}; " +
                    $"previous segment entries there: {string.Join(", ", only.Select(o => i > 0 && x.Segments[i - 1].SegmentHistory.TryGetValue(o.Key, out var p) ? p.ToString() : "-"))}; next: {string.Join(", ", only.Select(o => i + 1 < x.Segments.Count && x.Segments[i + 1].SegmentHistory.TryGetValue(o.Key, out var p) ? p.ToString() : "-"))})";
            }
            if (!a.Comparisons.OrderBy(c => c.Key).SequenceEqual(b.Comparisons.OrderBy(c => c.Key))) return $"comparisons of segment {i}";
        }
        return null;
    }

    private sealed class Clock : ITimerClock
    {
        public TimeSpan Now { get; set; }
        public DateTimeOffset WallClock => DateTimeOffset.UnixEpoch + Now;
    }
}
