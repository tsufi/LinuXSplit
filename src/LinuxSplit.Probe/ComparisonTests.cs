using System.Diagnostics;
using System.Xml.Linq;
using LinuxSplit.Configuration;
using LinuxSplit.Layout;
using LinuxSplit.Timing;

/// <summary>
/// Comparisons and run history: every generator on hand-checked fixtures, goal comparisons, Clean Sum of Best, comparison
/// selection and quick switching (also during a run), reset semantics (history, FixSplits, PB import), the editor's
/// comparison/history operations with undo/redo and copy-on-write isolation, history views, .lss round trips, and
/// large-history performance. Synthetic runs only. Exact parity with LiveSplit's algorithms is checked separately by the
/// differential harness (not part of the repository).
/// </summary>
internal static class ComparisonTests
{
    private static readonly List<string> Failures = [];
    private static readonly List<string> Measurements = [];
    private static void Check(bool ok, string what) { if (!ok) Failures.Add(what); }
    private static TimeSpan S(double seconds) => TimeSpan.FromSeconds(seconds);
    private static TimePair RT(double seconds) => new(S(seconds), null);

    internal static int SelfTest()
    {
        Failures.Clear();
        Measurements.Clear();
        try
        {
            Generators();
            Goal();
            Clean();
            Engine();
            Resets();
            IncrementalMaintenanceTests.Fuzz(400, 1, Check);
            Editor();
            History();
            RoundTrip();
            Performance();
        }
        catch (Exception ex) { Failures.Add("unexpected " + ex); }
        foreach (var m in Measurements) Console.WriteLine("  perf: " + m);
        if (Failures.Count > 0)
        {
            foreach (var f in Failures) Console.Error.WriteLine($"FAIL: comparisons: {f}");
            return 3;
        }
        Console.WriteLine("PASS: comparisons & history (generators, goal comparisons, Clean Sum of Best, selection and quick switching, " +
            "reset semantics, editor operations with undo/redo, history views and deletion, .lss round trips, large-history performance).");
        return 0;
    }

    /// <summary>A run with the given segment times per attempt (null = skipped); attempts are completed when the last segment has a time.</summary>
    private static Run Build(int segments, params double?[][] attempts)
    {
        var run = Run.Create("Comparison Test", "Any%", [.. Enumerable.Range(1, segments).Select(i => $"S{i}")]);
        var start = new DateTimeOffset(2026, 1, 1, 10, 0, 0, TimeSpan.Zero);
        for (int a = 0; a < attempts.Length; a++)
        {
            int id = a + 1;
            double total = 0;
            bool done = true;
            int last = Array.FindLastIndex(attempts[a], t => t is not null);
            double? pending = null;
            for (int s = 0; s < segments; s++)
            {
                if (s >= attempts[a].Length) { done = false; break; }
                if (attempts[a][s] is not { } t) { run.Segments[s].SegmentHistory[id] = default; pending = (pending ?? 0); continue; }
                total += t;
                run.Segments[s].SegmentHistory[id] = RT(t + (pending ?? 0));
                pending = null;
            }
            done &= attempts[a].Length == segments && attempts[a][^1] is not null;
            run.AttemptHistory.Add(new Attempt(id, done ? RT(total) : default, start.AddDays(a), start.AddDays(a).AddSeconds(total + 30), null));
            _ = last;
        }
        run.AttemptCount = attempts.Length;
        // Golds and PB from the history (like a timer would have recorded them).
        for (int s = 0; s < segments; s++)
            foreach (var (id, t) in run.Segments[s].SegmentHistory)
                if (t.RealTime is { } v && (s == 0 || run.Segments[s - 1].SegmentHistory.GetValueOrDefault(id).RealTime is not null)
                    && (run.Segments[s].BestSegmentTime.RealTime is not { } b || v < b))
                    run.Segments[s].BestSegmentTime = RT(v.TotalSeconds);
        var pb = run.AttemptHistory.Where(a => a.Time.RealTime is not null).MinBy(a => a.Time.RealTime);
        if (pb is not null) foreach (var (i, t) in RunHistory.SplitTimes(run, pb.Index, TimingMethod.RealTime).Index())
            run.Segments[i].PersonalBestSplitTime = new TimePair(t, null);
        return run;
    }

    private static string Show(IEnumerable<TimeSpan?> t) => string.Join(",", t.Select(x => x?.TotalSeconds.ToString("0.###") ?? "-"));

    private static void Expect(Run run, string comparison, string expected, TimingMethod method = TimingMethod.RealTime)
    {
        var got = Show(ComparisonGenerator.Generate(run, comparison, method)!);
        Check(got == expected, $"{comparison}: expected {expected}, got {got}");
    }

    private static void Generators()
    {
        // Identical attempts: every statistic equals that attempt.
        var same = Build(3, [10, 20, 30], [10, 20, 30], [10, 20, 30]);
        foreach (var c in new[] { "Personal Best", "Best Segments", "Best Split Times", "Average Segments", "Median Segments", "Worst Segments", "Balanced PB", "Latest Run" })
            Expect(same, c, "10,30,60");
        Expect(same, "None", "-,-,-");
        Expect(same, "Personal Best", "-,-,-", TimingMethod.GameTime); // RT/GT independent: no game time recorded
        Expect(same, "Average Segments", "-,-,-", TimingMethod.GameTime);

        // Varying attempts (hand-checked): best/worst per segment, best split times per split, latest run.
        var run = Build(3, [10, 25, 30], [12, 20, 40], [11, 22, 33]);
        Expect(run, "Best Segments", "10,30,60");
        Expect(run, "Worst Segments", "12,37,77");
        Expect(run, "Best Split Times", "10,32,65");
        Expect(run, "Latest Run", "11,33,66");
        Expect(run, "Personal Best", "10,35,65");
        Expect(run, "Median Segments", "11,33,66"); // the middle attempt per segment is attempt 3 in all three
        var avg = ComparisonGenerator.Generate(run, "Average Segments", TimingMethod.RealTime)!;
        Check(avg[0] > S(10) && avg[0] < S(12) && avg[2] > S(60) && avg[2] < S(77), "Average Segments lies between best and worst: " + Show(avg));
        // Newest first with weights 1, 0.75, 0.5625: (11 + 12·0.75 + 10·0.5625) / 2.3125 = 11.081 s.
        Check(Math.Round(avg[0]!.Value.TotalMilliseconds) == 11081, "Average Segments weighs recent attempts more (0.75 per older attempt): " + Show(avg));
        var balanced = ComparisonGenerator.Generate(run, "Balanced PB", TimingMethod.RealTime)!;
        Check(balanced[^1] == S(65), "Balanced PB ends at the PB: " + Show(balanced));

        // A skipped split: the latest run shows no time there; its combined S2+S3 time (44 s) beats the golds (20+25), so
        // Best Segments uses it (LiveSplit's non-simple Sum of Best), Simple Sum of Best does not. Latest Run is the latest
        // finished attempt (the reset after it is ignored).
        var skipped = Build(3, [10, 20, 25], [11, null, 44], [12, 21]);
        Expect(skipped, "Latest Run", "11,-,55");
        Expect(skipped, "Best Segments", "10,30,54");
        Check(Show(ComparisonGenerator.Generate(skipped, "Best Segments", TimingMethod.RealTime, simpleSumOfBest: true)!) == "10,30,55", "simple Sum of Best ignores combined times");

        // Custom comparisons come from the run; an unknown name gives nothing.
        run.CustomComparisons.Add("Goal");
        run.Segments[2].Comparisons["Goal"] = RT(64);
        Expect(run, "Goal", "-,-,64");
        Check(ComparisonGenerator.Generate(run, "Missing", TimingMethod.RealTime) is null, "unknown comparison gives null");

        // No history: generators give nothing (no invented times); Best Segments still sums the golds.
        var empty = Run.Create("Empty", "Any%", "A", "B");
        empty.Segments[0].BestSegmentTime = RT(5);
        empty.Segments[1].BestSegmentTime = RT(6);
        Expect(empty, "Best Segments", "5,11");
        Expect(empty, "Average Segments", "-,-");
        Expect(empty, "Latest Run", "-,-");
    }

    private static void Goal()
    {
        var run = Build(3, [10, 25, 30], [12, 20, 40], [11, 22, 33]);
        var mid = GoalComparison.Generate(run, TimingMethod.RealTime, S(70));
        Check(mid.Final == S(70) && !mid.Capped(S(70)), $"reachable goal ends at the target ({mid.Final})");
        Check(mid.CoveredSegments == 3 && mid.SplitTimes.Zip(mid.SplitTimes.Skip(1)).All(p => p.First < p.Second), "goal split times increase");
        var fast = GoalComparison.Generate(run, TimingMethod.RealTime, S(30));
        Check(fast.Capped(S(30)) && fast.Final == fast.Fastest, $"impossible target is capped to the fastest ({fast.Final} vs {fast.Fastest})");
        var slow = GoalComparison.Generate(run, TimingMethod.RealTime, S(500));
        Check(slow.Capped(S(500)) && slow.Final == slow.Slowest, "too slow target is capped to the slowest");
        var none = GoalComparison.Generate(Run.Create("E", "A", "A", "B"), TimingMethod.RealTime, S(60));
        Check(none.CoveredSegments == 0 && none.SplitTimes.All(t => t is null), "no history: no goal times");
        var partial = Build(3, [10, 20]); // last segment never reached
        var cut = GoalComparison.Generate(partial, TimingMethod.RealTime, S(40));
        Check(cut.CoveredSegments == 2 && cut.SplitTimes[2] is null, "goal stops at the first segment without history");
        Check(GoalComparison.Generate(run, TimingMethod.GameTime, S(70)).CoveredSegments == 0, "goal is per timing method");
    }

    private static void Clean()
    {
        // Attempt 3 skipped S2 and reset after S3; its combined S2+S3 time (20 s) is faster than the golds (20+30): LiveSplit asks about it.
        var run = Build(4, [10, 25, 30, 10], [12, 20, 40, 10], [11, null, 20]);
        var before = SumOfSegments.SumOfBest(run, TimingMethod.RealTime, useCurrentRun: false);
        var found = SumOfBestCleaner.Find(run);
        Check(found.Count == 1 && found[0].AttemptId == 3 && found[0].StartIndex == 0 && found[0].EndIndex == 2 && found[0].SegmentCount == 2 && found[0].TimeBetween == S(20) && found[0].CombinedBest == S(50), "Clean finds the combined entry: " +
            string.Join(";", found.Select(f => $"{f.AttemptId}:{f.StartIndex}-{f.EndIndex}")));
        Check(before == S(40), $"SoB includes the suspicious combined time ({before})");
        var copy = run.Clone();
        var removed = SumOfBestCleaner.Apply(copy, found);
        Check(removed.Count == 1 && !copy.Segments[2].SegmentHistory.ContainsKey(3), "accepted entry removed");
        Check(SumOfSegments.SumOfBest(copy, TimingMethod.RealTime, useCurrentRun: false) == S(70), "SoB after cleaning");
        Check(copy.Segments.Select(s => s.BestSegmentTime).SequenceEqual(run.Segments.Select(s => s.BestSegmentTime)), "golds are never deleted");
        Check(SumOfBestCleaner.Apply(run.Clone(), []).Count == 0, "rejecting everything changes nothing");
        // Fast legitimate golds are not flagged.
        var legit = Build(3, [10, 25, 30], [5, 20, 40], [11, 22, 3]);
        Check(SumOfBestCleaner.Find(legit).Count == 0, "legitimate golds are not flagged");
    }

    private static void Engine()
    {
        var run = Build(3, [10, 25, 30], [12, 20, 40], [11, 22, 33]);
        run.CustomComparisons.Add("Goal");
        run.Segments[2].Comparisons["Goal"] = RT(64);
        var clock = new ManualTimerClock();
        var engine = new TimerEngine(run, clock) { ManualRepeatGuard = TimeSpan.Zero };
        Check(engine.Comparisons.SequenceEqual(["Personal Best", "Goal", .. ComparisonNames.Generated]), "comparison list order");
        engine.QuickSwitch = ComparisonNames.DefaultQuickSwitch;
        Check(engine.QuickSwitchCycle.SequenceEqual(["Personal Best", "Goal", "Best Segments", "Average Segments"]), "default quick switch cycle: " + string.Join(",", engine.QuickSwitchCycle));
        engine.QuickSwitchExcluded = ["Goal"];
        engine.Execute(TimerCommand.SwitchComparisonNext);
        Check(engine.Comparison == "Best Segments", "next skips excluded custom comparison");
        engine.Execute(TimerCommand.SwitchComparisonNext);
        engine.Execute(TimerCommand.SwitchComparisonNext);
        Check(engine.Comparison == "Personal Best", "cycle wraps around");
        engine.Execute(TimerCommand.SwitchComparisonPrevious);
        Check(engine.Comparison == "Average Segments", "previous wraps around");
        Check(engine.SelectComparison("Worst Segments").Outcome == CommandOutcome.Applied && engine.Comparison == "Worst Segments", "select any comparison");
        engine.Execute(TimerCommand.SwitchComparisonNext);
        Check(engine.Comparison == "Personal Best", $"next from outside the cycle goes to the following cycle member ({engine.Comparison})");
        Check(engine.SelectComparison("Nope").Outcome != CommandOutcome.Applied && engine.Comparison == "Personal Best", "unknown comparison rejected");

        // Switching during a run changes what is shown, not what is recorded.
        engine.SelectComparison("Best Segments");
        engine.Execute(TimerCommand.Start);
        clock.Advance(S(9));
        engine.Execute(TimerCommand.Split);
        var state = engine.Snapshot();
        Check(state.Segments[0].ComparisonMs == 10000, "snapshot uses the selected comparison");
        Check(state.ComparisonLookup?.Ms("Worst Segments", 2) == 77000 && state.ComparisonLookup?.Ms("Goal", 2) == 64000, "lookup serves other comparisons");
        var recorded = engine.Run.Segments[0].SplitTime;
        engine.SelectComparison("Average Segments");
        engine.Execute(TimerCommand.SwitchComparisonNext);
        Check(engine.Run.Segments[0].SplitTime == recorded && engine.Snapshot().Segments[0].SplitRealMs == 9000, "switching keeps recorded times");
        var cached = engine.ComparisonTimes("Average Segments", TimingMethod.RealTime);
        Check(ReferenceEquals(cached, engine.ComparisonTimes("Average Segments", TimingMethod.RealTime)), "generated comparisons are cached");
        engine.Execute(TimerCommand.ResetWithoutSaving);

        // A deleted custom comparison falls back to the PB.
        engine.SelectComparison("Goal");
        var edited = engine.Run.Clone();
        edited.CustomComparisons.Clear();
        edited.Segments[2].Comparisons.Clear();
        engine.ReplaceRun(edited);
        Check(engine.Comparison == "Personal Best", "deleted comparison falls back to Personal Best");
    }

    private static void Resets()
    {
        var run = Build(3, [10, 25, 30], [12, 20, 40]);
        var clock = new ManualTimerClock();
        var engine = new TimerEngine(run, clock) { ManualRepeatGuard = TimeSpan.Zero };
        int attempts = run.AttemptHistory.Count;
        // Reset after one split: history, attempt, no PB change.
        engine.Execute(TimerCommand.Start);
        clock.Advance(S(8));
        engine.Execute(TimerCommand.Split);
        var review = engine.ReviewReset()!;
        Check(review is { Finished: false, PersonalBest: false } && review.Golds.Count == 1 && review.ShouldAsk, "review lists the gold and asks");
        engine.Execute(TimerCommand.Reset);
        Check(engine.Run.AttemptHistory.Count == attempts + 1 && engine.Run.Segments[0].SegmentHistory[3].RealTime == S(8), "reset records history");
        Check(engine.Run.Segments[0].BestSegmentTime.RealTime == S(8) && engine.Run.Segments[^1].PersonalBestSplitTime.RealTime == S(65), "gold updated, PB kept");
        // Reset without saving: nothing recorded.
        engine.Execute(TimerCommand.Start);
        clock.Advance(S(5));
        engine.Execute(TimerCommand.Split);
        engine.Execute(TimerCommand.ResetWithoutSaving);
        Check(engine.Run.AttemptHistory.Count == attempts + 1 && engine.Run.Segments[0].BestSegmentTime.RealTime == S(8), "reset without saving records nothing");
        // A completed PB: history imported (older PB kept as an imported entry), FixSplits keeps PB order.
        engine.Execute(TimerCommand.Start);
        for (int i = 0; i < 3; i++) { clock.Advance(S(15)); engine.Execute(TimerCommand.Split); }
        review = engine.ReviewReset()!;
        Check(review is { Finished: true, PersonalBest: true } && review.FinalTime == S(45), "review shows the PB");
        engine.Execute(TimerCommand.Reset);
        Check(engine.Run.Segments[^1].PersonalBestSplitTime.RealTime == S(45), "new PB stored");
        Check(engine.Run.Segments.All(s => !s.SegmentHistory.Keys.Any(k => k <= 0)), "previous PB not imported twice (it is attempt 1's history)");
        var pb = engine.Run.Segments.Select(s => s.PersonalBestSplitTime.RealTime).ToList();
        Check(pb.Zip(pb.Skip(1)).All(p => p.First <= p.Second), "PB split times increase after FixSplits");
        // A PB without history (typed in): it is kept as imported history (ids ≤ 0) when beaten.
        var typed = Run.Create("Typed", "Any%", "A", "B");
        typed.Segments[0].PersonalBestSplitTime = RT(20);
        typed.Segments[1].PersonalBestSplitTime = RT(50);
        var e2 = new TimerEngine(typed, clock) { ManualRepeatGuard = TimeSpan.Zero };
        e2.Execute(TimerCommand.Start);
        for (int i = 0; i < 2; i++) { clock.Advance(S(15)); e2.Execute(TimerCommand.Split); }
        e2.Execute(TimerCommand.Reset);
        Check(e2.Run.Segments[1].SegmentHistory.Any(h => h.Key <= 0 && h.Value.RealTime == S(30)) && e2.Run.Segments[1].PersonalBestSplitTime.RealTime == S(30),
            "typed-in PB kept as imported history");
        // Nothing running: no review.
        Check(engine.ReviewReset() is null, "no review when not running");
    }

    private static void Editor()
    {
        var run = Build(3, [10, 25, 30], [12, 20, 40], [11, 22, 33]);
        run.Segments[0].SegmentHistory[2] = new TimePair(S(12), S(11));
        var original = LssFile.Hash(run);
        var e = new RunEditor(run);
        Check(e.DuplicateComparison("Personal Best", "PB copy") is null && e.Build().Segments[^1].Comparisons["PB copy"].RealTime == S(65), "duplicate PB");
        Check(e.DuplicateComparison("Personal Best", "PB copy") is not null, "duplicate name rejected");
        e.Build(); // no side effects
        Check(e.DuplicateComparison("Average Segments", "Avg") is null && e.Build().Segments[^1].Comparisons["Avg"].RealTime is not null, "freeze a generated comparison");
        e.SetCell(2, EditorColumn.For("PB copy"), S(70));
        Check(e.CopyComparisonTimes("Best Segments", "PB copy", TimingMethod.RealTime) is null &&
            e.Build().Segments[^1].Comparisons["PB copy"].RealTime == S(60), "copy times (Real Time only)");
        Check(e.Undo() && e.Build().Segments[^1].Comparisons["PB copy"].RealTime == S(70), "undo copy");
        Check(e.Redo() && e.Build().Segments[^1].Comparisons["PB copy"].RealTime == S(60), "redo copy");

        // Import: name matching; the last segment maps to the last; unmatched segments reported.
        var other = Run.Create("Other", "Any%", "S1", "Renamed", "Final");
        other.Segments[0].PersonalBestSplitTime = RT(9);
        other.Segments[1].PersonalBestSplitTime = RT(29);
        other.Segments[2].PersonalBestSplitTime = RT(58);
        var preview = e.PreviewImport(other);
        Check(preview.Matched == 2 && preview.UnmatchedSource.SequenceEqual(["Renamed"]) && preview.UnmatchedTarget.SequenceEqual(["S2"]), "import preview matches names and the last segment");
        Check(e.ImportComparison(other, "Imported") is null && e.Build().Segments[2].Comparisons["Imported"].RealTime == S(58) &&
            e.Build().Segments[1].Comparisons.GetValueOrDefault("Imported").RealTime is null, "import comparison");

        // Goal comparison through the editor.
        Check(e.GenerateGoalComparison("Sub 70", TimingMethod.RealTime, S(70), out var goal) is null && goal?.Final == S(70) &&
            e.Build().Segments[2].Comparisons["Sub 70"].RealTime == S(70), "goal comparison created");

        // History deletion: golds and PB kept, entries gone, undo restores; the source run is never touched (copy-on-write).
        var golds = e.Build().Segments.Select(s => s.BestSegmentTime).ToList();
        Check(e.DeleteAttempts([2]) is null, "delete attempt");
        var built = e.Build();
        Check(built.AttemptHistory.All(a => a.Index != 2) && built.Segments.All(s => !s.SegmentHistory.ContainsKey(2)), "attempt and its history removed");
        Check(built.Segments.Select(s => s.BestSegmentTime).SequenceEqual(golds) && built.Segments[^1].PersonalBestSplitTime.RealTime == S(65), "golds and PB kept");
        Check(e.RemoveHistoryEntries([(0, 3)]) is null && !e.Build().Segments[0].SegmentHistory.ContainsKey(3) && e.Build().Segments[1].SegmentHistory.ContainsKey(3), "remove a single entry");
        Check(e.Undo() && e.Undo() && e.Build().Segments[0].SegmentHistory[2] == new TimePair(S(12), S(11)) && e.Build().AttemptHistory.Any(a => a.Index == 2), "undo restores history (both methods)");
        Check(LssFile.Hash(run) == original, "source run unchanged by editing (copy-on-write history)");

        // Clean Sum of Best through the editor, with undo.
        var dirty = new RunEditor(Build(4, [10, 25, 30, 10], [12, 20, 40, 10], [11, null, 20]));
        var before = dirty.SumOfBest(TimingMethod.RealTime);
        var removed = dirty.CleanSumOfBest(SumOfBestCleaner.Find(dirty.Build()));
        Check(removed.Count == 1 && dirty.SumOfBest(TimingMethod.RealTime) == S(70) && before == S(40), "editor clean");
        Check(dirty.Undo() && dirty.SumOfBest(TimingMethod.RealTime) == S(40), "undo clean");
    }

    private static void History()
    {
        var run = Build(3, [10, 25, 30], [12, null, 40], [11, 22]);
        run.Segments[0].SegmentHistory[0] = RT(9); // imported entry
        var attempts = RunHistory.Attempts(run);
        Check(attempts.Select(a => a.Status).SequenceEqual([AttemptStatus.Completed, AttemptStatus.Completed, AttemptStatus.Reset]), "attempt status");
        Check(attempts[2].LastSegment == 1 && attempts[2].RecordedSegments == 2 && attempts[1].RecordedSegments == 3, "last segment and recorded segments");
        var s2 = RunHistory.Segment(run, 1, TimingMethod.RealTime);
        Check(s2.Select(x => x.AttemptId).SequenceEqual([3, 2, 1]) && s2[1].Kind == HistoryEntryKind.Skipped, "segment history newest first, skipped marked");
        var s3 = RunHistory.Segment(run, 2, TimingMethod.RealTime);
        Check(s3.First(x => x.AttemptId == 2) is { Kind: HistoryEntryKind.Combined, Spans: 2 }, "combined entry after a skip");
        Check(RunHistory.Segment(run, 0, TimingMethod.RealTime).Single(x => x.AttemptId == 0).Imported, "imported entry");
        var stats = RunHistory.SegmentStatistics(run, 0, TimingMethod.RealTime);
        Check(stats.Best == S(10) && stats.Count == 3 && stats.Median == S(11), $"segment statistics leave imported entries out ({stats})");
        var sum = RunHistory.Summary(run, TimingMethod.RealTime);
        Check(sum is { Records: 3, Completed: 2, Reset: 1, AttemptCounter: 3 } && sum.PersonalBest == S(52) && sum.CompletionRate is > 0.66 and < 0.67, $"summary counts ({sum})");
        Check(sum.MedianCompleted == S(58.5) && sum.AverageCompleted == S(58.5), $"median completed ({sum.MedianCompleted})");
        run.AttemptCount = 10;
        Check(RunHistory.Summary(run, TimingMethod.RealTime) is { AttemptCounter: 10, Records: 3 }, "attempt counter distinct from records");
        var impact = RunHistory.DeletionImpact(run, [1], TimingMethod.RealTime);
        Check(!impact.PersonalBest && impact.GoldSegments.SequenceEqual([0, 2]) && impact.Entries == 3, $"deletion impact names golds from that attempt ({string.Join(",", impact.GoldSegments)})");
        Check(RunHistory.DeletionImpact(run, [2], TimingMethod.RealTime).PersonalBest, "deletion impact names the PB attempt");
        // No invented metadata: an attempt without dates has no duration.
        run.AttemptHistory[2] = run.AttemptHistory[2] with { Started = null, Ended = null };
        Check(RunHistory.Attempts(run)[2].Duration is null && RunHistory.Summary(run, TimingMethod.RealTime).AttemptsWithoutDates == 1, "missing dates stay missing");
    }

    private static void RoundTrip()
    {
        var run = Build(3, [10, 25, 30], [12, null, 40], [11, 22]);
        run.CustomComparisons.Add("Goal");
        run.Segments[1].Comparisons["Goal"] = new TimePair(S(31.1234567), S(30));
        run.Segments[0].SegmentHistory[-1] = new TimePair(null, S(7));
        run.UnknownXml.Add("<Extra a=\"1\" />");
        var e = new RunEditor(run);
        e.GenerateGoalComparison("Sub 70", TimingMethod.RealTime, S(70), out _);
        e.DeleteAttempts([3]);
        var built = e.Build();
        var reparsed = LssFile.Parse(XDocument.Parse(LssFile.Serialize(built))).Run;
        string first = LssFile.Serialize(built), second = LssFile.Serialize(reparsed);
        Check(first == second, "round trip after comparison and history edits: " + Diff(first, second));
        Check(reparsed.CustomComparisons.SequenceEqual(["Goal", "Sub 70"]) && reparsed.Segments[1].Comparisons["Goal"].RealTime == S(31.1234567), "comparisons and 100 ns precision kept");
        Check(reparsed.Segments[0].SegmentHistory[-1] == new TimePair(null, S(7)) && reparsed.UnknownXml.Count == 1, "imported GT-only entry and unknown XML kept");
    }

    private static string Diff(string a, string b)
    {
        var x = a.Split('\n'); var y = b.Split('\n');
        for (int i = 0; i < Math.Min(x.Length, y.Length); i++) if (x[i] != y[i]) return $"line {i}: '{x[i].Trim()}' vs '{y[i].Trim()}'";
        return x.Length == y.Length ? "" : $"{x.Length} vs {y.Length} lines";
    }

    /// <summary>A synthetic history: segments × attempts with resets, skips and game time.</summary>
    internal static Run Large(int segments, int attempts, int seed = 7)
    {
        var rng = new Random(seed);
        var run = Run.Create("Large", "Any%", [.. Enumerable.Range(1, segments).Select(i => $"Segment {i}")]);
        var start = new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero);
        for (int id = 1; id <= attempts; id++)
        {
            int reached = rng.NextDouble() < 0.15 ? segments : rng.Next(0, segments);
            TimeSpan real = TimeSpan.Zero, game = TimeSpan.Zero;
            for (int s = 0; s < reached; s++)
            {
                if (rng.NextDouble() < 0.01) { run.Segments[s].SegmentHistory[id] = default; continue; }
                var r = TimeSpan.FromMilliseconds(30000 + rng.Next(0, 20000));
                var g = r - TimeSpan.FromMilliseconds(rng.Next(0, 2000));
                real += r; game += g;
                run.Segments[s].SegmentHistory[id] = new TimePair(r, g);
                var best = run.Segments[s].BestSegmentTime;
                if (best.RealTime is null || r < best.RealTime) run.Segments[s].BestSegmentTime = new TimePair(r, best.GameTime is { } bg && bg < g ? bg : g);
            }
            var time = reached == segments ? new TimePair(real, game) : default;
            run.AttemptHistory.Add(new Attempt(id, time, start.AddHours(id), start.AddHours(id) + real, null));
        }
        run.AttemptCount = attempts;
        var pb = run.AttemptHistory.Where(a => a.Time.RealTime is not null).MinBy(a => a.Time.RealTime)!;
        var rt = RunHistory.SplitTimes(run, pb.Index, TimingMethod.RealTime);
        var gt = RunHistory.SplitTimes(run, pb.Index, TimingMethod.GameTime);
        for (int s = 0; s < segments; s++) run.Segments[s].PersonalBestSplitTime = new TimePair(rt[s], gt[s]);
        return run;
    }

    /// <summary>Median time (ms) of one call of each action, measured in alternating batches of <paramref name="batch"/> calls.</summary>
    private static (double A, double B) InterleavedMedians(Action a, Action b, int pairs, int batch)
    {
        for (int i = 0; i < batch; i++) { a(); b(); } // warm-up
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        var ta = new List<double>(pairs);
        var tb = new List<double>(pairs);
        for (int p = 0; p < pairs; p++)
        {
            ta.Add(Ms(() => { for (int i = 0; i < batch; i++) a(); }) / batch);
            tb.Add(Ms(() => { for (int i = 0; i < batch; i++) b(); }) / batch);
        }
        ta.Sort();
        tb.Sort();
        return (ta[pairs / 2], tb[pairs / 2]);
    }

    private static double Ms(Action action)
    {
        var sw = Stopwatch.StartNew();
        action();
        return sw.Elapsed.TotalMilliseconds;
    }

    private static void Performance()
    {
        TimerEngine? smallEngine = null;
        int smallSegments = 0;
        foreach (var (segments, attempts, budget) in new[] { (80, 1500, 1.0), (200, 20000, 15.0) })
        {
            GC.Collect();
            long before = GC.GetTotalMemory(true);
            Run run = null!;
            double build = Ms(() => run = Large(segments, attempts));
            long memory = GC.GetTotalMemory(true) - before;
            double all = Ms(() =>
            {
                foreach (var c in ComparisonNames.Generated)
                    foreach (var m in new[] { TimingMethod.RealTime, TimingMethod.GameTime }) ComparisonGenerator.Generate(run, c, m);
            });
            var each = string.Join(", ", ComparisonNames.Generated.Select(c => $"{ComparisonNames.Short(c)} {Ms(() => ComparisonGenerator.Generate(run, c, TimingMethod.RealTime)):0}"));
            Measurements.Add($"{segments}×{attempts} per generator (RT, ms): {each}");
            double goal = Ms(() => GoalComparison.Generate(run, TimingMethod.RealTime, run.Segments[^1].PersonalBestSplitTime.RealTime!.Value + S(60)));
            double clean = Ms(() => SumOfBestCleaner.Find(run));
            List<AttemptInfo> infos = null!;
            double views = Ms(() => { infos = RunHistory.Attempts(run); RunHistory.Summary(run, TimingMethod.RealTime); RunHistory.Segment(run, segments / 2, TimingMethod.RealTime); });
            double search = Ms(() => infos.Where(a => a.Id.ToString().Contains('7') && a.Status == AttemptStatus.Reset).ToList());
            var e = new RunEditor(run);
            double delete = Ms(() => e.DeleteAttempts([.. Enumerable.Range(1, attempts / 10)]));
            double undo = Ms(() => e.Undo());
            double edits = Ms(() => { for (int i = 0; i < 20; i++) e.SetCell(i % segments, EditorColumn.BestSegment, S(10 + i)); });
            var engine = new TimerEngine(run);
            double first = Ms(() => engine.Snapshot());
            double cachedSnapshot = Ms(() => { for (int i = 0; i < 100; i++) engine.Snapshot(); }) / 100;
            Measurements.Add($"{segments}×{attempts}: build {build:0} ms, {memory / 1048576.0:0.0} MiB; all generators RT+GT {all:0} ms; goal {goal:0} ms; " +
                $"clean scan {clean:0} ms; history views {views:0} ms; filter {search:0.0} ms; delete {attempts / 10} attempts {delete:0} ms, undo {undo:0} ms; " +
                $"20 edits {edits:0} ms; first snapshot {first:0} ms, cached snapshot {cachedSnapshot:0.00} ms");
            double limit = 1000 * budget;
            Check(all < limit && clean < limit && views < limit && delete < limit && edits < limit, $"{segments}×{attempts} within {limit} ms per operation");
            Check(cachedSnapshot < first || cachedSnapshot < 2, "snapshots reuse cached comparisons");
            // A cached snapshot must not scan the attempt history. The two runs differ in segments (80, 200) and attempts
            // (1,500, 20,000), so the cost per segment is compared, and both are measured alternately in short batches
            // (median of 21 pairs): machine load and collections then hit both alike. 13× more attempts may cost at most
            // 1.5× per segment; scanning the history in each snapshot would cost far more.
            if (segments == 80) { smallEngine = engine; smallSegments = segments; }
            else if (smallEngine is not null)
            {
                var (small, large) = InterleavedMedians(() => smallEngine.Snapshot(), () => engine.Snapshot(), 21, 40);
                double smallPer = small / smallSegments * 1000, largePer = large / segments * 1000; // µs per segment
                Measurements.Add($"cached snapshot per segment (median of 21 alternating batches): {smallPer:0.000} µs at 80×1500, {largePer:0.000} µs at {segments}×{attempts}");
                Check(largePer < 1.5 * smallPer + 0.05, $"cached snapshot does not grow with history ({largePer:0.000} vs {smallPer:0.000} µs per segment)");
            }
        }
    }
}
