using System.Text.Json.Nodes;
using LinuxSplit.Asl;
using LinuxSplit.Timing;

/// <summary>Phase 2 self-tests: the authoritative timer engine (manual clock), display state, guards and the ASL bridge.</summary>
internal static class TimerEngineTests
{
    private static readonly List<string> Failures = [];

    private static void Check(bool condition, string message)
    {
        if (!condition) Failures.Add(message);
    }

    internal static int SelfTest()
    {
        Failures.Clear();
        try
        {
            SplitsAndFinish();
            PausesAndLoadRemoval();
            AttemptsGoldsAndPB();
            SkipUndoAndResets();
            ComparisonsAndDisplayState();
            Guards();
            Concurrency();
            AslIntegration();
        }
        catch (Exception ex)
        {
            Failures.Add($"unexpected {ex}");
        }
        if (Failures.Count > 0)
        {
            foreach (var failure in Failures) Console.Error.WriteLine($"FAIL: timer engine: {failure}");
            return 3;
        }
        Console.WriteLine("PASS: timer engine (start/split/finish, whole-timer pause vs load removal, set game time, attempts, golds, " +
            "PB, skip/undo, resets, comparisons/deltas, display state JSON, duplicate/conflict guards, concurrency, command time while the timer is busy, ASL bridge).");
        return 0;
    }

    private static readonly TimeSpan S = TimeSpan.FromSeconds(1);

    private static (TimerEngine Engine, ManualTimerClock Clock, List<TimerEvent> Events) New(int segments = 3)
    {
        var clock = new ManualTimerClock();
        var engine = new TimerEngine(Run.Create("Game", "Any%", Enumerable.Range(1, segments).Select(i => $"S{i}").ToArray()), clock)
        {
            ManualRepeatGuard = TimeSpan.Zero,
        };
        var events = new List<TimerEvent>();
        engine.EventRaised += e => { lock (events) events.Add(e); }; // handlers may run on several threads
        return (engine, clock, events);
    }

    private static string Kinds(IEnumerable<TimerEvent> events) => string.Join(",", events.Select(e => e.Kind));

    private static void SplitsAndFinish()
    {
        var (e, clock, events) = New();
        Check(e.Execute(TimerCommand.Split).Outcome == CommandOutcome.Ignored, "split before start is ignored");
        e.Execute(TimerCommand.Start);
        Check(e.Execute(TimerCommand.Split).Outcome == CommandOutcome.Ignored, "split at real time 0 is ignored (LiveSplit rule)");
        clock.Advance(10 * S); e.Execute(TimerCommand.Split);
        clock.Advance(20 * S); e.Execute(TimerCommand.Split);
        clock.Advance(30 * S); e.Execute(TimerCommand.Split);
        Check(e.Phase == RunPhase.Ended && e.CurrentTime.RealTime == 60 * S && e.CurrentTime.GameTime is null,
            $"finish at 60 s, game time uninitialised ({e.Phase}, {e.CurrentTime})");
        clock.Advance(5 * S);
        Check(e.CurrentTime.RealTime == 60 * S, "time is frozen after finishing");
        Check(Kinds(events) == "Start,Split,Gold,Split,Gold,Split,Gold,Finish,PersonalBest", $"events ({Kinds(events)})");
        Check(e.Run.AttemptCount == 1, "attempt count");
    }

    private static void PausesAndLoadRemoval()
    {
        var (e, clock, _) = New();
        e.Execute(TimerCommand.Start);
        e.Execute(TimerCommand.InitializeGameTime);
        clock.Advance(5 * S);
        e.Execute(TimerCommand.Pause);
        clock.Advance(10 * S);
        Check(e.CurrentTime == new TimePair(5 * S, 5 * S) && e.Phase == RunPhase.Paused, "whole-timer pause stops real and game time");
        e.Execute(TimerCommand.Resume);
        clock.Advance(5 * S);
        Check(e.CurrentTime == new TimePair(10 * S, 10 * S), $"resume continues both ({e.CurrentTime})");

        e.Execute(TimerCommand.PauseGameTime);
        clock.Advance(4 * S);
        Check(e.CurrentTime == new TimePair(14 * S, 10 * S) && e.Phase == RunPhase.Running, "load removal freezes only game time");
        Check(e.Execute(TimerCommand.PauseGameTime).Outcome == CommandOutcome.Ignored, "pausing game time twice is ignored");
        e.Execute(TimerCommand.ResumeGameTime);
        clock.Advance(6 * S);
        Check(e.CurrentTime == new TimePair(20 * S, 16 * S), $"game time resumes after loads ({e.CurrentTime})");

        e.Execute(TimerCommand.SetGameTime, CommandSource.Manual, value: 3 * S);
        clock.Advance(2 * S);
        Check(e.CurrentTime.GameTime == 5 * S, $"SetGameTime then runs on ({e.CurrentTime.GameTime})");
        e.Execute(TimerCommand.UndoAllPauses);
        Check(e.CurrentTime.RealTime == 32 * S, $"undo all pauses adds the paused time back ({e.CurrentTime.RealTime})");
    }

    private static void AttemptsGoldsAndPB()
    {
        var (e, clock, events) = New(2);
        void Attempt(int a, int b)
        {
            e.Execute(TimerCommand.Start);
            clock.Advance(a * S); e.Execute(TimerCommand.Split);
            clock.Advance(b * S); e.Execute(TimerCommand.Split);
            e.Execute(TimerCommand.Reset);
        }
        Attempt(10, 10);
        Check(e.Run.Segments[1].PersonalBestSplitTime.RealTime == 20 * S && e.Run.Segments[0].BestSegmentTime.RealTime == 10 * S,
            "first finished attempt becomes PB and sets golds");
        events.Clear();
        Attempt(8, 15);
        Check(Kinds(events) == "Start,Split,Gold,Split,Finish,Reset", $"gold only for the faster segment, no PB ({Kinds(events)})");
        Check(e.Run.Segments[1].PersonalBestSplitTime.RealTime == 20 * S && e.Run.Segments[0].BestSegmentTime.RealTime == 8 * S &&
            e.Run.Segments[1].BestSegmentTime.RealTime == 10 * S, "PB kept, best segments updated");
        Check(e.Run.AttemptHistory.Count == 2 && e.Run.AttemptHistory[1] is { Index: 2 } h && h.Time.RealTime == 23 * S,
            "attempt history records finished time");
        Check(e.Run.Segments[0].SegmentHistory[2].RealTime == 8 * S && e.Run.Segments[1].SegmentHistory[2].RealTime == 15 * S, "segment history");
        events.Clear();
        Attempt(9, 9);
        Check(events.Any(x => x.Kind == TimerEventKind.PersonalBest) && e.Run.Segments[1].PersonalBestSplitTime.RealTime == 18 * S, "faster finish is a PB");
        events.Clear();
        Attempt(8, 30);
        Check(!events.Any(x => x.Kind == TimerEventKind.Gold), "tying a best segment is not a gold");
        Attempt(9, 9);
        var reset = events.Last(x => x.Kind == TimerEventKind.Reset);
        Check(reset.Time.RealTime == 18 * S, $"reset event carries the attempt's time ({reset.Time.RealTime})");
    }

    private static void SkipUndoAndResets()
    {
        var (e, clock, events) = New(3);
        e.Execute(TimerCommand.Start);
        clock.Advance(5 * S);
        e.Execute(TimerCommand.SkipSplit);
        clock.Advance(5 * S);
        e.Execute(TimerCommand.Split);
        Check(e.Run.Segments[0].SplitTime == TimePair.Empty && e.Run.Segments[1].SplitTime.RealTime == 10 * S, "skip leaves an empty split");
        Check(!events.Any(x => x.Kind == TimerEventKind.Gold), "no gold after a skipped split");
        clock.Advance(5 * S); e.Execute(TimerCommand.Split);
        Check(e.Phase == RunPhase.Ended, "finished");
        e.Execute(TimerCommand.UndoSplit);
        Check(e.Phase == RunPhase.Running && e.CurrentSplitIndex == 2 && e.Run.Segments[2].SplitTime == TimePair.Empty, "undo from Ended resumes");
        Check(e.Execute(TimerCommand.SkipSplit).Outcome == CommandOutcome.Ignored, "the last split cannot be skipped");
        e.Execute(TimerCommand.ResetWithoutSaving);
        Check(e.Run.AttemptHistory.Count == 0 && e.Phase == RunPhase.NotRunning && e.CurrentSplitIndex == -1, "reset without saving records nothing");
        e.Execute(TimerCommand.Start);
        clock.Advance(1 * S);
        e.Execute(TimerCommand.ResetAndSetAsPB);
        Check(e.Run.AttemptHistory.Count == 1 && e.Run.Segments.All(s => s.PersonalBestSplitTime == TimePair.Empty), "reset and set as PB copies (empty) splits");
        bool editFailed = false;
        e.Execute(TimerCommand.Start);
        try { e.EditSegments(l => l.Add(new Segment("x"))); } catch (InvalidOperationException) { editFailed = true; }
        Check(editFailed, "segments cannot be edited while running");
    }

    private static void ComparisonsAndDisplayState()
    {
        var (e, clock, _) = New(2);
        e.Execute(TimerCommand.Start);
        clock.Advance(10 * S); e.Execute(TimerCommand.Split);
        clock.Advance(10 * S); e.Execute(TimerCommand.Split);
        e.Execute(TimerCommand.Reset);
        e.Execute(TimerCommand.Start);
        clock.Advance(12 * S); e.Execute(TimerCommand.Split);
        clock.Advance(3 * S);
        var state = e.Snapshot();
        Check(state.Segments[0].DeltaMs == 2000 && state.Segments[1].DeltaMs == -5000 && state.Segments[0].SegmentMs == 12000,
            $"PB deltas (done and live) ({state.Segments[0].DeltaMs}, {state.Segments[1].DeltaMs})");
        Check(state.SumOfBestMs == 20000 && state.Basis is { RealMs: 15000, RealRunning: true, GameRunning: false } && state.Phase == "Running",
            "sum of best and timing basis");
        e.Execute(TimerCommand.SwitchComparisonNext);
        Check(e.Comparison == TimerEngine.BestSegmentsComparison && e.ComparisonTime(1, e.Comparison, TimingMethod.RealTime) == 20 * S,
            "Best Segments comparison");
        string json = e.Snapshot().ToJson();
        var parsed = TimerDisplayState.FromJson(json);
        Check(json.Contains("\"schemaVersion\":1") && parsed is { SchemaVersion: 1, CurrentSplitIndex: 1 } && parsed.Segments.Count == 2 &&
            parsed.RecentEvents.Count > 0, "display state JSON round trip");
        long version = e.StateVersion;
        e.Execute(TimerCommand.Resume);
        Check(e.StateVersion == version, "ignored commands do not change the state version");
    }

    private static void Guards()
    {
        var (e, clock, _) = New();
        e.ManualRepeatGuard = TimeSpan.FromMilliseconds(150);
        e.Execute(TimerCommand.Start);
        clock.Advance(TimeSpan.FromSeconds(1));
        e.Execute(TimerCommand.Split);
        clock.Advance(TimeSpan.FromMilliseconds(50));
        Check(e.Execute(TimerCommand.Split) is { Outcome: CommandOutcome.Ignored, Reason: "repeated too quickly" }, "manual double split is ignored");
        Check(e.Execute(TimerCommand.Split, CommandSource.Asl, sequence: 1).WasApplied, "autosplitter split is not throttled");
        clock.Advance(TimeSpan.FromSeconds(1));
        Check(e.Execute(TimerCommand.Split, CommandSource.Asl, sequence: 1).Reason == "duplicate sequence", "re-delivered command is ignored");
        Check(e.Execute(TimerCommand.Split, CommandSource.Wasm).Outcome == CommandOutcome.Rejected, "inactive autosplitter is rejected");
        e.AutomaticSplittingEnabled = false;
        Check(e.Execute(TimerCommand.Reset, CommandSource.Asl, sequence: 2).Reason == "automatic splitting is disabled", "manual override blocks automatic reset");
        Check(e.Execute(TimerCommand.PauseGameTime, CommandSource.Asl, sequence: 3).WasApplied, "load removal still works under manual override");
        Check(e.Execute(TimerCommand.Reset).WasApplied, "manual commands always work");
    }

    private static void Concurrency()
    {
        var (e, clock, events) = New(50);
        e.Execute(TimerCommand.Start);
        clock.Advance(S);
        Parallel.For(0, 200, i => e.Execute(i % 2 == 0 ? TimerCommand.Split : TimerCommand.UndoSplit, CommandSource.Asl));
        int splits = events.Count(x => x.Kind == TimerEventKind.Split), undos = events.Count(x => x.Kind == TimerEventKind.UndoSplit);
        Check(e.CurrentSplitIndex == splits - undos && events.Select(x => x.Sequence).Distinct().Count() == events.Count,
            "concurrent commands keep a consistent state and unique event sequence");
        CommandTimeWhileLocked();
        CopiesInSteps();
    }

    /// <summary>The stepwise copy for background saving: the same as a full copy, and never a mix of two versions.</summary>
    private static void CopiesInSteps()
    {
        var (e, clock, _) = New(30);
        for (int i = 0; i < 5; i++) { e.Execute(TimerCommand.Start); clock.Advance(S); e.Execute(TimerCommand.Split); e.Execute(TimerCommand.Reset); }
        string dir = Path.Combine(Path.GetTempPath(), $"lxs-copy-{Environment.ProcessId}");
        Directory.CreateDirectory(dir);
        try
        {
            string path = Path.Combine(dir, "copy.lss");
            LinuxSplit.Configuration.LssFile.Save(e.CopyRunForSaving(), path);
            Check(File.ReadAllText(path) == LinuxSplit.Configuration.LssFile.Serialize(e.CloneRun()), "the stepwise copy saves the same file as a full copy");
        }
        finally { Directory.Delete(dir, true); }
        // Every attempt splits the first segment once, so in a consistent copy both grow together.
        using var stop = new CancellationTokenSource();
        var resets = Task.Run(() =>
        {
            while (!stop.IsCancellationRequested)
            {
                e.Execute(TimerCommand.Start);
                clock.Advance(S);
                e.Execute(TimerCommand.Split);
                e.Execute(TimerCommand.Reset);
            }
        });
        int mixed = 0, copies = 0;
        var until = DateTime.UtcNow.AddSeconds(1);
        while (DateTime.UtcNow < until || copies < 50)
        {
            var copy = e.CopyRunForSaving();
            copies++;
            if (copy.Histories[0].Count != copy.Run.AttemptHistory.Count) mixed++;
        }
        stop.Cancel();
        resets.Wait();
        Check(mixed == 0, $"stepwise copies during resets are never a mix of two versions ({mixed} of {copies})");
    }

    /// <summary>
    /// A split given while another thread holds the timer (here a snapshot that takes 5 s) gets the time it was given,
    /// not the time the timer became free; a command that waited never lands before one applied first.
    /// </summary>
    private static void CommandTimeWhileLocked()
    {
        var clock = new HoldingClock();
        var e = new TimerEngine(Run.Create("g", "c", "1", "2", "3"), clock) { ManualRepeatGuard = TimeSpan.Zero };
        e.Execute(TimerCommand.Start);
        clock.Time += 10 * S;
        clock.Holder = Environment.CurrentManagedThreadId;
        var split = Task.Run(() =>
        {
            clock.HolderInside.Wait(TimeSpan.FromSeconds(10));
            e.Execute(TimerCommand.Split);
        });
        e.Snapshot(); // holds the lock; its first clock read waits for the split to be given, then 5 s pass
        split.Wait(TimeSpan.FromSeconds(10));
        Check(e.CurrentSplitIndex == 1 && e.Run.Segments[0].SplitTime.RealTime == 10 * S,
            $"a split given while the timer is busy keeps its own time ({e.Run.Segments[0].SplitTime.RealTime} for 00:00:10)");

        // Order: a command that read the clock earlier but got the lock later is applied at the later time.
        var (f, fClock, _) = New(3);
        f.Execute(TimerCommand.Start);
        fClock.Advance(10 * S);
        f.Execute(TimerCommand.Split);
        fClock.Advance(-3 * S); // what an earlier reading looks like once the other command is applied
        f.Execute(TimerCommand.Split);
        Check(f.Run.Segments[1].SplitTime.RealTime == f.Run.Segments[0].SplitTime.RealTime, "a later-applied command never goes back in time");
    }

    private sealed class HoldingClock : ITimerClock
    {
        public TimeSpan Time;
        public int Holder = -1;
        public readonly ManualResetEventSlim HolderInside = new(), OtherRead = new();
        public TimeSpan Now
        {
            get
            {
                if (Environment.CurrentManagedThreadId == Holder)
                {
                    Holder = -1;
                    HolderInside.Set();
                    OtherRead.Wait(TimeSpan.FromSeconds(3)); // with the old behaviour nobody reads before the lock is free
                    Time += TimeSpan.FromSeconds(5);
                }
                else if (HolderInside.IsSet) OtherRead.Set();
                return Time;
            }
        }
        public DateTimeOffset WallClock => DateTimeOffset.UnixEpoch + Time;
    }

    private static void AslIntegration()
    {
        var (e, clock, _) = New(3);
        var bridge = new AslTimerBridge(e);
        var tick = new JsonObject
        {
            ["commands"] = new JsonArray(
                new JsonObject { ["cmd"] = "start" },
                new JsonObject { ["cmd"] = "init-game-time" },
                new JsonObject { ["cmd"] = "pause-game-time" }),
        };
        var applied = bridge.Apply(tick);
        clock.Advance(2 * S);
        Check(applied.All(a => a.Result.WasApplied) && e.Phase == RunPhase.Running && e.IsGameTimePaused &&
            e.CurrentTime.GameTime == TimeSpan.Zero, "ASL commands drive the engine");
        Check(bridge.TakeExternalEvents().Count == 0, "ASL-caused events are not echoed back to the script");
        e.Execute(TimerCommand.Split);
        Check(bridge.TakeExternalEvents().SequenceEqual(["split"]), "manual split is forwarded to the script");
        var snapshot = bridge.Snapshot();
        Check((string?)snapshot["phase"] == "Running" && (int?)snapshot["splitIndex"] == 1 && (bool?)snapshot["gameTimePaused"] == true &&
            (double?)snapshot["realMs"] == 2000, $"snapshot for the script's timer ({snapshot.ToJsonString()})");
    }
}
