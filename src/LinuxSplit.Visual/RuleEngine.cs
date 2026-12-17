using LinuxSplit.Timing;

namespace LinuxSplit.Visual;

/// <summary>What the rule engine may know about the timer (read-only).</summary>
public interface ITimerView
{
    RunPhase Phase { get; }
    /// <summary>Current split index (-1 before the start).</summary>
    int SplitIndex { get; }
    int SegmentCount { get; }
    /// <summary>Changes whenever a new run starts (attempt counter), so per-run state resets even if the reset and the next start happen between two analysed frames.</summary>
    int Attempt { get; }
}

/// <summary>Where confirmed actions go: the authoritative timer (live) or a simulation (dry run).</summary>
public interface IActionSink : ITimerView
{
    /// <summary>Executes an action; returns whether it was applied and why not.</summary>
    (bool Applied, string Outcome) Execute(VisualAction action);
}

/// <summary>Dry run: simulates phases and split index only, so rules can be tested without touching the real timer.</summary>
public sealed class SimulatedTimer(int segmentCount) : IActionSink
{
    public RunPhase Phase { get; private set; } = RunPhase.NotRunning;
    public int SplitIndex { get; private set; } = -1;
    public int SegmentCount { get; } = Math.Max(1, segmentCount);
    public bool GameTimePaused { get; private set; }
    public int Attempt { get; private set; }

    public (bool, string) Execute(VisualAction action)
    {
        switch (action)
        {
            case VisualAction.Start when Phase == RunPhase.NotRunning: Phase = RunPhase.Running; SplitIndex = 0; Attempt++; return (true, "would start the timer");
            case VisualAction.Split or VisualAction.Finish when Phase == RunPhase.Running:
                if (action == VisualAction.Finish && SplitIndex != SegmentCount - 1) return (false, "not on the last split");
                SplitIndex++;
                if (SplitIndex >= SegmentCount) { Phase = RunPhase.Ended; return (true, "would finish the run"); }
                return (true, $"would split (now split {SplitIndex + 1})");
            case VisualAction.Skip when Phase == RunPhase.Running && SplitIndex < SegmentCount - 1: SplitIndex++; return (true, "would skip a split");
            case VisualAction.Undo when Phase is RunPhase.Running or RunPhase.Ended && SplitIndex > 0: SplitIndex--; Phase = RunPhase.Running; return (true, "would undo a split");
            case VisualAction.Reset when Phase != RunPhase.NotRunning: Phase = RunPhase.NotRunning; SplitIndex = -1; GameTimePaused = false; return (true, "would reset");
            case VisualAction.Pause when Phase == RunPhase.Running: Phase = RunPhase.Paused; return (true, "would pause the whole timer");
            case VisualAction.Resume when Phase == RunPhase.Paused: Phase = RunPhase.Running; return (true, "would resume the whole timer");
            case VisualAction.PauseGameTime when Phase == RunPhase.Running && !GameTimePaused: GameTimePaused = true; return (true, "would pause game time (loading)");
            case VisualAction.ResumeGameTime when Phase == RunPhase.Running && GameTimePaused: GameTimePaused = false; return (true, "would resume game time");
            case VisualAction.None: return (true, "match only (no action)");
            default: return (false, $"{action} does nothing while {Phase}");
        }
    }
}

public sealed record RuleResult(string RuleId, string Name, bool Raw, double Confidence, int Count, string State, string Detail, double Ms = 0);

/// <summary>A rule that acted (or would have acted, in a dry run).</summary>
/// <param name="LatencyMs">From the start of the frame's analysis to the executed action.</param>
public sealed record TriggerRecord(TimeSpan At, DateTime Wall, string RuleId, string RuleName, VisualAction Action, double Confidence, bool Applied, string Outcome, bool DryRun, double LatencyMs = 0)
{
    public override string ToString() =>
        $"{Wall.ToLocalTime():HH:mm:ss.fff} {(DryRun ? "[dry run] " : "")}{RuleName}: {Action} — {Outcome} ({Confidence:P0})";
}

public sealed record FrameReport(long Sequence, TimeSpan At, double ProcessingMs, IReadOnlyList<RuleResult> Rules, TriggerRecord? Trigger, IReadOnlyList<string> Blocked);

/// <summary>
/// Turns per-frame matches into timer actions with the reliability rules of ROADMAP Phase 9:
/// consecutive-frame confirmation, appearance/disappearance edges (a continuously visible image fires once and
/// re-arms only after it was gone), cooldowns, delays, once-per-run triggers, phase and split restrictions, required
/// previous rules, ordered evaluation with at most one action per frame, and a global duplicate guard. Actions go
/// to an <see cref="IActionSink"/>; it never keeps its own time.
/// </summary>
public sealed class VisualRuleEngine
{
    /// <summary>The same action from any rule within this window is a duplicate.</summary>
    public static readonly TimeSpan DuplicateWindow = TimeSpan.FromMilliseconds(300);

    private sealed class RuleState
    {
        public int Count, AbsentCount;
        public bool Armed = true, Seen, FiredThisRun;
        /// <summary>When this rule last acted (null: never; a MinValue sentinel would overflow in subtraction).</summary>
        public TimeSpan? LastAction;
        public (TimeSpan Due, double Confidence)? Pending;
    }

    private readonly Dictionary<string, RuleState> _state = [];
    private readonly HashSet<string> _firedInSegment = [];
    private int _lastSplit = int.MinValue;
    private RunPhase _lastPhase = RunPhase.NotRunning;
    private int _lastAttempt = int.MinValue;
    private (VisualAction Action, TimeSpan At)? _lastAction;
    private long _frames;

    public VisualRuleEngine(VisualProfile profile, FrameAnalyzer analyzer, bool dryRun)
    {
        Profile = profile;
        Analyzer = analyzer;
        DryRun = dryRun;
    }

    public VisualProfile Profile { get; private set; }
    public FrameAnalyzer Analyzer { get; }
    public bool DryRun { get; }

    /// <summary>Applies edited rules (states of rules that still exist are kept).</summary>
    public void UpdateProfile(VisualProfile profile)
    {
        Profile = profile;
        foreach (var id in _state.Keys.Except(profile.Rules.Rules.Select(r => r.Id)).ToList()) _state.Remove(id);
        Analyzer.Reset();
    }

    private RuleState S(string id) => _state.TryGetValue(id, out var s) ? s : _state[id] = new RuleState();

    /// <summary>
    /// The source stopped, was denied, went stale or changed: forget partial confirmations and cancel delayed
    /// actions, so frames from before the interruption can never complete a trigger.
    /// </summary>
    public void Invalidate()
    {
        foreach (var s in _state.Values) { s.Count = 0; s.AbsentCount = 0; s.Seen = false; s.Pending = null; }
        Analyzer.Reset();
    }

    public FrameReport Process(RgbaImage frame, TimeSpan now, IActionSink timer)
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        TrackTimer(timer);
        Analyzer.BeginFrame(frame, now);
        var results = new List<RuleResult>();
        var blocked = new List<string>();
        TriggerRecord? trigger = null;

        foreach (var rule in Profile.Rules.Rules)
        {
            var st = S(rule.Id);
            if (!Profile.RuleEnabled(rule)) { results.Add(new(rule.Id, rule.Name, false, 0, 0, "disabled", "")); continue; }
            Match m;
            long ruleStart = System.Diagnostics.Stopwatch.GetTimestamp();
            try { m = Analyzer.Evaluate(rule.Condition); }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or ImageFormatException or IOException)
            {
                m = new(false, 0, "error: " + ex.Message);
            }
            bool confirmed = false;
            switch (rule.Edge)
            {
                case TriggerEdge.Becomes:
                    if (m.IsMatch) { st.Count++; if (st.Count >= rule.ConsecutiveFrames && st.Armed) { confirmed = true; st.Armed = false; } }
                    else { st.Count = 0; st.Armed = true; }
                    break;
                case TriggerEdge.Ends:
                    if (m.IsMatch) { st.Count++; st.AbsentCount = 0; if (st.Count >= rule.ConsecutiveFrames) st.Seen = true; }
                    else { st.Count = 0; if (st.Seen && ++st.AbsentCount >= rule.ConsecutiveFrames) { confirmed = true; st.Seen = false; st.AbsentCount = 0; } }
                    break;
                case TriggerEdge.While:
                    if (m.IsMatch) { st.Count++; confirmed = st.Count >= rule.ConsecutiveFrames; } else st.Count = 0;
                    break;
            }
            string state = rule.Edge == TriggerEdge.Ends
                ? (st.Seen ? $"seen, waiting for it to disappear ({st.AbsentCount}/{rule.ConsecutiveFrames})" : m.IsMatch ? $"confirming {st.Count}/{rule.ConsecutiveFrames}" : "waiting")
                : m.IsMatch ? (st.Armed || rule.Edge == TriggerEdge.While ? $"confirming {Math.Min(st.Count, rule.ConsecutiveFrames)}/{rule.ConsecutiveFrames}" : "matched (fired; re-arms when gone)") : "waiting";

            if (confirmed)
            {
                if (trigger is not null) blocked.Add($"{rule.Name}: another rule already acted in this frame");
                else if (Reason(rule, st, now, timer) is { } why) blocked.Add($"{rule.Name}: {why}");
                else if (rule.DelayMs > 0 && st.Pending is null) { st.Pending = (now + TimeSpan.FromMilliseconds(rule.DelayMs), m.Confidence); state = $"delayed {rule.DelayMs} ms"; }
                else if (rule.DelayMs == 0) st.Pending = (now, m.Confidence);
            }
            if (st.Pending is { } p && now >= p.Due)
            {
                st.Pending = null;
                if (trigger is not null) blocked.Add($"{rule.Name}: another rule already acted in this frame");
                else if (Reason(rule, st, now, timer) is { } why) blocked.Add($"{rule.Name}: {why}");
                else
                {
                    var (applied, outcome) = timer.Execute(rule.Action);
                    st.LastAction = now;
                    if (applied)
                    {
                        st.FiredThisRun = true;
                        _firedInSegment.Add(rule.Id);
                        _lastAction = (rule.Action, now);
                        TrackTimer(timer);
                    }
                    trigger = new(now, DateTime.UtcNow, rule.Id, rule.Name, rule.Action, p.Confidence, applied, outcome, DryRun,
                        System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                    state = applied ? "acted" : "action refused";
                }
            }
            results.Add(new(rule.Id, rule.Name, m.IsMatch, m.Confidence, st.Count, state, m.Detail, System.Diagnostics.Stopwatch.GetElapsedTime(ruleStart).TotalMilliseconds));
        }
        _frames++;
        double ms = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        return new(_frames, now, ms, results, trigger, blocked);
    }

    /// <summary>Why a confirmed rule may not act now (null: it may).</summary>
    private string? Reason(VisualRule rule, RuleState st, TimeSpan now, ITimerView timer)
    {
        if (!rule.Repeatable && st.FiredThisRun) return "already fired in this run (one-time trigger)";
        if (rule.CooldownMs > 0 && st.LastAction is { } last && now - last < TimeSpan.FromMilliseconds(rule.CooldownMs)) return "cooldown";
        var phases = rule.Phases.Count > 0 ? rule.Phases : ProfileValidator.DefaultPhases(rule.Action);
        if (!phases.Contains(timer.Phase)) return $"not allowed while the timer is {timer.Phase}";
        if (rule.Segments.Count > 0 && rule.Action != VisualAction.Start && !rule.Segments.Contains(timer.SplitIndex))
            return $"only for split(s) {string.Join(", ", rule.Segments.Select(s => s + 1))}";
        if (rule.After.FirstOrDefault(a => !_firedInSegment.Contains(a)) is { } missing)
            return $"waits for rule '{Profile.Rules.Rules.FirstOrDefault(r => r.Id == missing)?.Name ?? missing}' in this split";
        if (_lastAction is { } prev && prev.Action == rule.Action && rule.Action != VisualAction.None && now - prev.At < DuplicateWindow)
            return "duplicate of an action just executed";
        return null;
    }

    /// <summary>Split or phase changes (by any source, including manual hotkeys) reset per-split and per-run state.</summary>
    private void TrackTimer(ITimerView timer)
    {
        if (timer.SplitIndex != _lastSplit) { _firedInSegment.Clear(); _lastSplit = timer.SplitIndex; }
        bool newRun = timer.Attempt != _lastAttempt && _lastAttempt != int.MinValue;
        if (newRun || (timer.Phase == RunPhase.NotRunning && _lastPhase != RunPhase.NotRunning))
            foreach (var s in _state.Values) s.FiredThisRun = false;
        if (newRun) _firedInSegment.Clear();
        _lastAttempt = timer.Attempt;
        _lastPhase = timer.Phase;
    }
}

/// <summary>
/// Live mode: sends actions to the authoritative timer engine as <see cref="CommandSource.Visual"/> commands with
/// increasing sequence numbers (idempotent delivery). The engine applies its own validation and only accepts them
/// while Visual is the active autosplitter. Finish only splits on the last split; game-time pause is load removal
/// and leaves real time running.
/// </summary>
public sealed class TimerEngineSink(TimerEngine engine) : IActionSink
{
    private long _sequence;
    public RunPhase Phase => engine.Phase;
    public int SplitIndex => engine.CurrentSplitIndex;
    public int SegmentCount => engine.Run.Segments.Count;
    public int Attempt => engine.Run.AttemptCount;

    public (bool Applied, string Outcome) Execute(VisualAction action)
    {
        if (action == VisualAction.None) return (true, "match only (no action)");
        if (action == VisualAction.Finish && engine.CurrentSplitIndex != engine.Run.Segments.Count - 1) return (false, "not on the last split");
        TimerCommand command = action switch
        {
            VisualAction.Start => TimerCommand.Start,
            VisualAction.Split or VisualAction.Finish => TimerCommand.Split,
            VisualAction.Reset => TimerCommand.Reset,
            VisualAction.Skip => TimerCommand.SkipSplit,
            VisualAction.Undo => TimerCommand.UndoSplit,
            VisualAction.Pause => TimerCommand.Pause,
            VisualAction.Resume => TimerCommand.Resume,
            VisualAction.PauseGameTime => TimerCommand.PauseGameTime,
            _ => TimerCommand.ResumeGameTime,
        };
        if (command is TimerCommand.PauseGameTime && !engine.IsGameTimeInitialized)
            engine.Execute(TimerCommand.InitializeGameTime, CommandSource.Visual, Interlocked.Increment(ref _sequence));
        var r = engine.Execute(command, CommandSource.Visual, Interlocked.Increment(ref _sequence));
        return (r.WasApplied, r.WasApplied ? $"{command} applied" : $"{command} {r.Outcome.ToString().ToLowerInvariant()}{(r.Reason is { } why ? ": " + why : "")}");
    }
}
