using LinuxSplit.Configuration;
using LinuxSplit.Timing;

/// <summary>
/// Practice Mode without the desktop: the practice session's timing (splits, skips, undo, pauses, sections), its
/// isolation (it never touches a Run), the engine hold (every source rejected while practising), the practice history
/// file (append, damaged lines, copy without overwrite) and the summary. Temporary folders only.
/// </summary>
internal static class PracticeTests
{
    internal static int SelfTest()
    {
        var failures = new List<string>();
        void Check(bool ok, string what) { if (!ok) failures.Add(what); }
        static TimeSpan S(double s) => TimeSpan.FromSeconds(s);
        string root = Path.Combine(Path.GetTempPath(), "linuxsplit-practice-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var run = Run.Create("Game", "Any%", ["A", "B", "C", "D", "E"]);
            for (int i = 0; i < 5; i++)
            {
                run.Segments[i].PersonalBestSplitTime = new TimePair(S(10 * (i + 1)), S(9 * (i + 1)));
                run.Segments[i].BestSegmentTime = new TimePair(S(8), S(7));
            }
            run.AttemptCount = 3;
            string before = LssFile.Serialize(run);

            // ---- Plan: copied values, ranges.
            var plan = PracticePlan.From(run, 1, 3, PracticeTarget.PersonalBest);
            Check(plan.Count == 3 && plan.TargetTimes[1] == S(10) && plan.TargetTotal == S(30) && plan.Golds[2] == S(8), "plan: PB segment targets and golds (Real Time)");
            Check(PracticePlan.From(run, 0, 4, PracticeTarget.BestSegments).TargetTotal == S(40), "plan: best segments target");
            Check(PracticePlan.From(run, 0, 1, PracticeTarget.Goals, new Dictionary<int, TimeSpan> { [1] = S(5) }).TargetTimes[1] == S(5) &&
                  PracticePlan.From(run, 0, 1, PracticeTarget.Goals).TargetTotal is null, "plan: goals target, missing goals stay missing");
            Check(Throws(() => PracticePlan.From(run, 3, 1, PracticeTarget.None)) && Throws(() => PracticePlan.From(run, 0, 5, PracticeTarget.None)), "plan: bad ranges refused");
            run.Segments[1].Name = "renamed in the run";
            Check(plan.Names[1] == "B", "plan: a copy, later changes of the run do not reach it");
            run.Segments[1].Name = "B";

            // ---- Session: splits, gold flag, finish, record.
            var clock = new ManualTimerClock();
            var session = new PracticeSession(clock, plan);
            var ended = new List<PracticeAttempt>();
            session.AttemptEnded += ended.Add;
            Check(session.Split() && session.State == PracticeState.Running && session.Current == 1, "split when ready starts");
            clock.Advance(S(7)); session.Split();                                // B: 7 (gold: < 8)
            clock.Advance(S(12)); session.Split();                               // C: 12
            var rows = session.Rows();
            Check(rows[0] is { Segment: var b, Gold: true, Delta: var d } && b == S(7) && d == S(-3) && rows[1].Delta == S(-1) && rows[2].Current,
                  "rows: segment times, differences, gold flag, current segment");
            clock.Advance(S(9)); session.Split();                                // D: 9 → finished
            Check(session.State == PracticeState.Finished && ended.Count == 1 && ended[0] is { Completed: true, Total: var t } && t == S(28) &&
                  ended[0].SegmentTicks.SequenceEqual([S(7).Ticks, S(12).Ticks, S(9).Ticks]) && ended[0].Names.SequenceEqual(["B", "C", "D"]),
                  "finishing the range records a finished attempt");
            Check(!session.Undo() && session.State == PracticeState.Finished, "a finished attempt cannot be undone (it is recorded)");

            // ---- Skip, undo, pause, reset.
            session.Split();                                                     // start again
            clock.Advance(S(5)); session.Skip();
            clock.Advance(S(6)); session.Split();
            Check(session.Rows() is var r2 && r2[0].Skipped && r2[1].Segment == S(11) && !r2[1].Gold, "a skipped segment's time goes into the next one, never a gold");
            session.Undo();
            Check(session.Rows()[1].Segment is null && session.Current == 2, "undo removes the last split");
            session.TogglePause();
            clock.Advance(S(100));
            session.TogglePause();
            clock.Advance(S(1));
            Check(session.Elapsed == S(12), $"pauses are not counted ({session.Elapsed})");
            session.Reset();
            Check(ended.Count == 2 && ended[1] is { Completed: false, Total: null } u && u.PauseTicks == S(100).Ticks && u.ElapsedTicks == S(12).Ticks &&
                  u.SegmentTime(0) is null && u.SegmentTime(1) is null, "reset records an unfinished attempt; skipped and combined times are not segment times");
            Check(!session.Skip() && session.State == PracticeState.Ready, "nothing to skip when ready");

            // ---- Sections.
            Check(session.MoveSection(+1) && session.Plan is { First: 4, Last: 4 }, "next section: clamped at the end");
            Check(session.MoveSection(-1) && session.Plan is { First: 3, Last: 3 } && Throws(() => session.SetRange(2, 1)), "previous section; a reversed range is refused");
            session.Split();
            Check(!session.SetRange(0, 1) && !session.MoveSection(-1), "the section cannot change during an attempt");
            session.Reset();

            Check(LssFile.Serialize(run) == before && run.AttemptCount == 3 && run.AttemptHistory.Count == 0, "the run is untouched by practice");

            // ---- Engine hold: every source is rejected, display choices still work.
            var engine = new TimerEngine(run.Clone(), new ManualTimerClock()) { ActiveAutoSplitter = CommandSource.Asl };
            long version = engine.RunDataVersion;
            engine.Hold = "Practice Mode is active";
            foreach (var source in Enum.GetValues<CommandSource>())
                foreach (var cmd in new[] { TimerCommand.Start, TimerCommand.SplitOrStart, TimerCommand.Reset, TimerCommand.InitializeGameTime, TimerCommand.SetGameTime })
                {
                    var res = engine.Execute(cmd, source, value: S(1));
                    Check(res.Outcome == CommandOutcome.Rejected && res.Reason == "Practice Mode is active", $"hold rejects {cmd} from {source} ({res.Outcome} {res.Reason})");
                }
            Check(engine.Phase == RunPhase.NotRunning && engine.RunDataVersion == version && engine.Run.AttemptCount == 3, "held engine unchanged");
            Check(engine.Execute(TimerCommand.SwitchComparisonNext).WasApplied, "switching the comparison still works while held");
            engine.Hold = null;
            Check(engine.Execute(TimerCommand.Start).WasApplied, "released engine starts again");
            Check(Throws(() => engine.Hold = "x"), "the engine cannot be held during an attempt");

            // ---- Practice history store.
            var store = new PracticeHistoryStore(root);
            string id = "file:/tmp/practice-test.lss";
            foreach (var a in ended) store.Append(id, a);
            File.AppendAllText(store.PathFor(id), "{\"broken\n");
            var back = store.Load(id, out int skipped);
            Check(ended.Count == 3 && back.Count == 3 && skipped == 1 && back[0].Total == S(28) && back[1].PauseTicks == S(100).Ticks, $"history: read back, damaged line skipped ({back.Count}, {skipped})");
            store.Append(id, ended[0]);
            Check(store.Load(id, out _).Count == 4, "history: appending after a damaged line still works");
            Check(store.CopyTo(id, "library:x") && !store.CopyTo(id, "library:x") && store.Load("library:x", out _).Count == 4, "history: copied once, never overwritten");
            Check(Throws(() => store.Append("", ended[0])), "history: unsaved splits cannot keep practice");

            // ---- Summary.
            var names = run.Segments.Select(s => s.Name).ToList();
            var sum = PracticeSummary.Of(back, 1, 3, names);
            Check(sum is { Attempts: 2, Completed: 1 } && sum.Best == S(28) && sum.BestSegments[0] == S(7) && sum.SegmentCounts[0] == 1, "summary of the section");
            names[2] = "changed";
            Check(PracticeSummary.Of(back, 1, 3, names).Attempts == 0, "attempts from before a rename are left out");
            store.Clear(id);
            Check(!File.Exists(store.PathFor(id)) && File.Exists(store.PathFor("library:x")), "clear removes only these splits' practice");
        }
        catch (Exception ex) { failures.Add("unexpected " + ex); }
        finally { try { Directory.Delete(root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
        foreach (var f in failures) Console.Error.WriteLine("FAIL: practice: " + f);
        if (failures.Count > 0) return 1;
        Console.WriteLine("PASS: practice (session timing, skips, undo, pauses, sections; the run untouched; engine hold rejects every source; history file append, damaged lines, copy; summary).");
        return 0;
    }

    private static bool Throws(Action a)
    {
        try { a(); return false; }
        catch (Exception) { return true; }
    }
}
