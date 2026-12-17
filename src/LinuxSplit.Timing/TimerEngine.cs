namespace LinuxSplit.Timing;

public enum TimerCommand
{
    Start, Split, SplitOrStart, SkipSplit, UndoSplit, Reset, ResetWithoutSaving, ResetAndSetAsPB,
    Pause, Resume, TogglePause, UndoAllPauses,
    InitializeGameTime, PauseGameTime, ResumeGameTime, SetGameTime,
    SwitchComparisonNext, SwitchComparisonPrevious, SetTimingMethod,
}

/// <summary>Where a command comes from. Automatic sources are only accepted from the active autosplitter.</summary>
public enum CommandSource { Manual, Asl, Wasm, Visual, Remote }

public enum CommandOutcome { Applied, Ignored, Rejected }

public sealed record CommandResult(CommandOutcome Outcome, string? Reason = null)
{
    public static readonly CommandResult Applied = new(CommandOutcome.Applied);
    public bool WasApplied => Outcome == CommandOutcome.Applied;
}

public enum TimerEventKind
{
    Start, Split, Finish, SkipSplit, UndoSplit, Reset, Pause, Resume, UndoAllPauses,
    GameTimeInitialized, GameTimePaused, GameTimeResumed, GameTimeSet,
    Gold, PersonalBest, ComparisonChanged, TimingMethodChanged,
}

public sealed record TimerEvent(long Sequence, TimerEventKind Kind, CommandSource Source, int SegmentIndex,
    TimePair Time, TimeSpan Monotonic)
{
    /// <summary>Split events: how the split went, decided by the engine when it split (see <see cref="SplitOutcome"/>).</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public SplitOutcome? Outcome { get; init; }
}

/// <summary>Against the current comparison: ahead or behind, and gaining or losing time compared with the previous split.</summary>
public enum SplitResult { NoComparison, AheadGaining, AheadLosing, BehindGaining, BehindLosing }

/// <summary>
/// How a split went, as LiveSplit's Sound Effects decide it (State_OnSplit): ahead/behind and gaining/losing against
/// the current comparison and timing method, a best segment, and on the last split whether it is a personal best.
/// </summary>
public sealed record SplitOutcome(SplitResult Result, bool BestSegment, bool Finished, bool PersonalBest);

/// <summary>
/// The single authoritative timer. Timing rules follow LiveSplit's TimerModel/LiveSplitState (MIT):
/// <list type="bullet">
/// <item>Real time runs from the start, minus whole-timer pauses.</item>
/// <item>Game time is real time minus loading times once initialised. While game time is paused (load removal) it
/// stays frozen; the whole timer keeps running.</item>
/// <item>Pausing the whole timer (<see cref="TimerCommand.Pause"/>) stops both.</item>
/// <item>On reset the attempt is recorded: attempt history, best segments ("golds"), PB if the run finished faster
/// on the current timing method, and segment history.</item>
/// </list>
/// Every display and autosplitter goes through <see cref="Execute"/>; state changes and events are serialised by one
/// lock, and events are delivered after the lock is released.
/// </summary>
public sealed partial class TimerEngine
{
    public const string PersonalBestComparison = ComparisonNames.PersonalBest;
    public const string BestSegmentsComparison = ComparisonNames.BestSegments;

    private readonly object _lock = new();
    private readonly ITimerClock _clock;
    private readonly List<TimerEvent> _recent = [];
    private readonly Dictionary<(CommandSource, TimerCommand), TimeSpan> _lastManual = [];
    private readonly Dictionary<CommandSource, long> _lastSequence = [];
    private readonly HashSet<int> _attemptGolds = []; // golds of the current attempt only
    private long _eventSequence;
    private long _stateVersion;
    // Generated comparisons depend only on the stored run data; they are cached until it changes (reset, edits, new run).
    private long _runDataVersion;
    private readonly Dictionary<(string, TimingMethod), TimeSpan?[]> _comparisonCache = [];
    private long _cacheVersion = -1;
    // Sum of Best depends only on the run data, the method and the current attempt's split times (exact key; comparison
    // switches, pauses and timer ticks do not recalculate it).
    private (long RunData, TimingMethod Method, TimeSpan?[] Splits, TimeSpan? Value) _sumOfBestCache = (-1, default, [], null);
    // The history's Sum of Best branches per timing method, kept until the run data changes (each split only adds the
    // current attempt's times instead of reading the whole history again).
    private readonly SumOfSegments.Branches?[] _bestBranches = new SumOfSegments.Branches?[2];
    private (long Version, Run? Run) _bestBranchesFor = (-1, null);

    private SumOfSegments.Branches BestBranchesLocked(TimingMethod method)
    {
        if (_bestBranchesFor.Version != _runDataVersion || !ReferenceEquals(_bestBranchesFor.Run, Run))
        {
            Array.Clear(_bestBranches);
            _bestBranchesFor = (_runDataVersion, Run);
        }
        return _bestBranches[(int)method] ??= SumOfSegments.BestBranches(Run, method);
    }
    private IReadOnlyList<string> _quickSwitch = ComparisonNames.DefaultQuickSwitch;
    private bool _simpleSumOfBest;

    private TimeSpan _adjustedStartTime, _startTimeWithOffset, _timePausedAt, _loadingTimes;
    private TimeSpan? _gameTimePauseTime;
    private bool _gameTimePaused, _gameTimeInitialized;
    private DateTimeOffset? _attemptStarted, _attemptEnded;
    // Custom variables set by an autosplitter (temporary), and the values stored with each split of this attempt.
    private readonly Dictionary<string, string> _variables = new(StringComparer.Ordinal);
    private readonly Dictionary<int, IReadOnlyDictionary<string, string>> _segmentVariables = [];

    public TimerEngine(Run run, ITimerClock? clock = null)
    {
        if (run.Segments.Count == 0) throw new ArgumentException("A run needs at least one segment.", nameof(run));
        Run = run;
        _clock = clock ?? SystemTimerClock.Instance;
    }

    public event Action<TimerEvent>? EventRaised;

    public Run Run { get; private set; }
    public ITimerClock Clock => _clock;
    public RunPhase Phase { get; private set; }
    public int CurrentSplitIndex { get; private set; } = -1;
    public TimingMethod TimingMethod { get; private set; }
    public string Comparison { get; private set; } = PersonalBestComparison;

    /// <summary>Every comparison that can be selected: Personal Best, the run's custom comparisons, then the generated ones (LiveSplit's order).</summary>
    public IReadOnlyList<string> Comparisons { get { lock (_lock) return ComparisonsLocked(); } }

    private List<string> ComparisonsLocked() => [PersonalBestComparison, .. Run.CustomComparisons, .. ComparisonNames.Generated];

    /// <summary>
    /// Comparisons that Next/Previous Comparison cycle through (LiveSplit: the custom comparisons and the enabled
    /// generators). Custom comparisons always take part unless listed in <see cref="QuickSwitchExcluded"/>.
    /// </summary>
    public IReadOnlyList<string> QuickSwitch
    {
        get { lock (_lock) return _quickSwitch; }
        set { lock (_lock) _quickSwitch = [.. value]; }
    }

    /// <summary>Custom comparisons left out of quick switching.</summary>
    public IReadOnlyList<string> QuickSwitchExcluded { get; set; } = [];

    /// <summary>The comparisons Next/Previous cycle through, in menu order (the current one is always reachable).</summary>
    public IReadOnlyList<string> QuickSwitchCycle { get { lock (_lock) return CycleLocked(); } }

    private List<string> CycleLocked()
    {
        var excluded = QuickSwitchExcluded;
        var list = ComparisonsLocked().Where(c => ComparisonNames.IsGenerated(c) || c == PersonalBestComparison
            ? _quickSwitch.Contains(c) : !excluded.Contains(c)).ToList();
        if (list.Count == 0) list.Add(PersonalBestComparison);
        return list;
    }

    /// <summary>LiveSplit's "Simple Sum of Best": only best segments and the PB (no combined segments from skipped splits).</summary>
    public bool SimpleSumOfBest
    {
        get { lock (_lock) return _simpleSumOfBest; }
        set { lock (_lock) { if (_simpleSumOfBest == value) return; _simpleSumOfBest = value; _runDataVersion++; _stateVersion++; } }
    }
    public bool IsGameTimePaused { get { lock (_lock) return _gameTimePaused; } }
    public bool IsGameTimeInitialized { get { lock (_lock) return _gameTimeInitialized; } }
    /// <summary>Increments on every state change (for change detection by displays).</summary>
    public long StateVersion { get { lock (_lock) return _stateVersion; } }

    /// <summary>Changes when the run's stored data changes (PB, golds, history, comparisons), not on every timer tick.</summary>
    public long RunDataVersion { get { lock (_lock) return _runDataVersion; } }

    /// <summary>The only automatic source whose commands are accepted (null: none).</summary>
    public CommandSource? ActiveAutoSplitter { get; set; } = CommandSource.Asl;

    private volatile string? _hold;

    /// <summary>
    /// While set (Practice Mode), every command that could change the attempt or the records is rejected with this
    /// reason, from every source: hotkeys, autosplitters, LiveSplit Server and the integration API. Switching the shown
    /// comparison or timing method stays possible. Set only while the timer is not running.
    /// </summary>
    public string? Hold
    {
        get => _hold;
        set
        {
            lock (_lock)
            {
                if (value is not null && Phase != RunPhase.NotRunning) throw new InvalidOperationException("the timer must be stopped first");
                _hold = value;
            }
        }
    }

    /// <summary>When false, automatic start/split/reset/skip/undo are ignored (manual override); load removal still applies.</summary>
    public bool AutomaticSplittingEnabled { get; set; } = true;

    /// <summary>Manual repeats of the same command within this window are ignored (double key presses).</summary>
    public TimeSpan ManualRepeatGuard { get; set; } = TimeSpan.FromMilliseconds(150);

    public TimePair CurrentTime { get { lock (_lock) return CurrentTimeLocked(); } }

    // The time of the command being applied (see Execute), else the clock's.
    private (TimeSpan Now, DateTimeOffset Wall)? _commandAt;
    private TimeSpan _lastCommandAt = TimeSpan.MinValue;
    private TimeSpan NowLocked => _commandAt?.Now ?? _clock.Now;
    private DateTimeOffset WallClockLocked => _commandAt?.Wall ?? _clock.WallClock;

    private TimePair CurrentTimeLocked()
    {
        TimeSpan? real = Phase switch
        {
            RunPhase.NotRunning => Run.Offset, // like LiveSplit: before the start the timer shows the start offset (e.g. −5.00)
            RunPhase.Running => NowLocked - _adjustedStartTime,
            RunPhase.Paused => _timePausedAt,
            _ => Run.Segments[^1].SplitTime.RealTime,
        };
        TimeSpan? game = Phase == RunPhase.Ended
            ? Run.Segments[^1].SplitTime.GameTime
            : _gameTimePaused ? _gameTimePauseTime : real - (_gameTimeInitialized ? _loadingTimes : null);
        return new TimePair(real, game);
    }

    /// <summary>Whole-timer pause time, as LiveSplitState.PauseTime.</summary>
    private TimeSpan? PauseTimeLocked() =>
        Phase == RunPhase.Paused ? NowLocked - _startTimeWithOffset - _timePausedAt
        : Phase != RunPhase.NotRunning && _startTimeWithOffset != _adjustedStartTime ? _adjustedStartTime - _startTimeWithOffset
        : null;

    public IReadOnlyList<TimerEvent> RecentEvents { get { lock (_lock) return [.. _recent]; } }

    /// <summary>
    /// Whether a manual command would change the timer in its current state (menus disable the others). The same
    /// conditions as <see cref="Execute"/>; the repeat guard and autosplitter rules are not considered.
    /// </summary>
    public bool CanExecute(TimerCommand command)
    {
        lock (_lock)
        {
            return command switch
            {
                TimerCommand.SplitOrStart => Phase is RunPhase.NotRunning or RunPhase.Running,
                TimerCommand.Start => Phase == RunPhase.NotRunning,
                TimerCommand.Split => Phase == RunPhase.Running,
                TimerCommand.SkipSplit => Phase is RunPhase.Running or RunPhase.Paused && CurrentSplitIndex < Run.Segments.Count - 1,
                TimerCommand.UndoSplit => Phase != RunPhase.NotRunning && CurrentSplitIndex > 0,
                TimerCommand.Reset or TimerCommand.ResetWithoutSaving or TimerCommand.ResetAndSetAsPB => Phase != RunPhase.NotRunning,
                TimerCommand.TogglePause => Phase is RunPhase.Running or RunPhase.Paused,
                TimerCommand.Pause => Phase == RunPhase.Running,
                TimerCommand.Resume => Phase == RunPhase.Paused,
                TimerCommand.UndoAllPauses => Phase == RunPhase.Paused || PauseTimeLocked() is { } p && p > TimeSpan.Zero,
                TimerCommand.SwitchComparisonNext or TimerCommand.SwitchComparisonPrevious => CycleLocked().Count > 1 || !CycleLocked().Contains(Comparison),
                _ => true,
            };
        }
    }

    /// <summary>
    /// Selects a comparison by name (one of <see cref="Comparisons"/>), also during a run: only what is shown changes,
    /// never recorded times. Raises ComparisonChanged like the switch commands.
    /// </summary>
    public CommandResult SelectComparison(string comparison, CommandSource source = CommandSource.Manual)
    {
        List<TimerEvent> events = [];
        lock (_lock)
        {
            if (!ComparisonsLocked().Contains(comparison)) return new(CommandOutcome.Rejected, "unknown comparison");
            if (Comparison == comparison) return new(CommandOutcome.Ignored, "unchanged");
            Comparison = comparison;
            AddEvent(TimerEventKind.ComparisonChanged, source, events);
            _stateVersion++;
        }
        foreach (var e in events) EventRaised?.Invoke(e);
        return CommandResult.Applied;
    }

    /// <summary>
    /// Applies one command. <paramref name="sequence"/> (per source, increasing) makes delivery idempotent: a sequence
    /// that is not newer than the last one from that source is ignored. <paramref name="value"/> is the game time for
    /// SetGameTime and the method for SetTimingMethod.
    /// </summary>
    public CommandResult Execute(TimerCommand command, CommandSource source = CommandSource.Manual, long? sequence = null, TimeSpan? value = null,
        TimingMethod? method = null)
    {
        List<TimerEvent> events = [];
        CommandResult result;
        // A command happens when it is given, not when the lock is free: another thread may hold it for a while (a
        // copy of a large run for saving). The time never goes before a command that was applied first.
        var at = _clock.Now;
        var wall = _clock.WallClock;
        lock (_lock)
        {
            if (at < _lastCommandAt)
            {
                wall += _lastCommandAt - at;
                at = _lastCommandAt;
            }
            _lastCommandAt = at;
            var outer = _commandAt;
            _commandAt = (at, wall);
            try
            {
                result = Guard(command, source, sequence) ?? Apply(command, source, value, method, events);
                if (result.WasApplied) _stateVersion++;
            }
            finally { _commandAt = outer; }
        }
        foreach (var e in events) EventRaised?.Invoke(e);
        return result;
    }

    private CommandResult? Guard(TimerCommand command, CommandSource source, long? sequence)
    {
        if (_hold is { } hold && command is not (TimerCommand.SwitchComparisonNext or TimerCommand.SwitchComparisonPrevious or TimerCommand.SetTimingMethod))
            return new(CommandOutcome.Rejected, hold);
        if (sequence is { } seq)
        {
            if (_lastSequence.TryGetValue(source, out long last) && seq <= last) return new(CommandOutcome.Ignored, "duplicate sequence");
            _lastSequence[source] = seq;
        }
        // Manual input and remote tools (LiveSplit Server, integration API, both already authorised by their server)
        // are user commands; only automatic sources must be the active autosplitter.
        if (source is not (CommandSource.Manual or CommandSource.Remote))
        {
            if (ActiveAutoSplitter != source) return new(CommandOutcome.Rejected, $"{source} is not the active autosplitter");
            if (!AutomaticSplittingEnabled && command is TimerCommand.Start or TimerCommand.Split or TimerCommand.SplitOrStart
                    or TimerCommand.SkipSplit or TimerCommand.UndoSplit or TimerCommand.Reset or TimerCommand.ResetWithoutSaving
                    or TimerCommand.ResetAndSetAsPB)
                return new(CommandOutcome.Ignored, "automatic splitting is disabled");
        }
        else if (command is not (TimerCommand.SetGameTime or TimerCommand.SetTimingMethod))
        {
            var now = NowLocked;
            if (_lastManual.TryGetValue((source, command), out var at) && now - at < ManualRepeatGuard) return new(CommandOutcome.Ignored, "repeated too quickly");
            _lastManual[(source, command)] = now;
        }
        return null;
    }

    private CommandResult Apply(TimerCommand command, CommandSource source, TimeSpan? value, TimingMethod? method, List<TimerEvent> events)
    {
        void Raise(TimerEventKind kind) => AddEvent(kind, source, events);
        static CommandResult Ignored(string why) => new(CommandOutcome.Ignored, why);
        var now = NowLocked;
        switch (command)
        {
            case TimerCommand.SplitOrStart:
                return Apply(Phase == RunPhase.NotRunning ? TimerCommand.Start : TimerCommand.Split, source, value, method, events);

            case TimerCommand.Start:
                if (Phase != RunPhase.NotRunning) return Ignored("the timer is already running");
                Phase = RunPhase.Running;
                CurrentSplitIndex = 0;
                _attemptStarted = WallClockLocked;
                _attemptEnded = null;
                _adjustedStartTime = _startTimeWithOffset = now - Run.Offset;
                _timePausedAt = Run.Offset;
                _gameTimeInitialized = false;
                _gameTimePaused = false;
                _loadingTimes = TimeSpan.Zero;
                _attemptGolds.Clear();
                _segmentVariables.Clear();
                Run.AttemptCount++;
                Raise(TimerEventKind.Start);
                return CommandResult.Applied;

            case TimerCommand.Split:
            {
                var time = CurrentTimeLocked();
                if (Phase != RunPhase.Running) return Ignored("the timer is not running");
                if (!(time.RealTime > TimeSpan.Zero)) return Ignored("real time is not positive yet");
                var segment = Run.Segments[CurrentSplitIndex];
                segment.SplitTime = time;
                if (CurrentVariablesLocked() is { } stored) _segmentVariables[CurrentSplitIndex] = stored;
                bool gold = IsGold(CurrentSplitIndex);
                var outcome = SplitOutcomeLocked(CurrentSplitIndex, gold);
                CurrentSplitIndex++;
                AddEvent(TimerEventKind.Split, source, events, outcome: outcome);
                if (gold)
                {
                    _attemptGolds.Add(CurrentSplitIndex - 1);
                    AddEvent(TimerEventKind.Gold, source, events, CurrentSplitIndex - 1);
                }
                if (CurrentSplitIndex == Run.Segments.Count)
                {
                    Phase = RunPhase.Ended;
                    _attemptEnded = WallClockLocked;
                    Raise(TimerEventKind.Finish);
                    var final = segment.SplitTime[TimingMethod];
                    var pb = segment.PersonalBestSplitTime[TimingMethod];
                    if (final is not null && (pb is null || final < pb)) Raise(TimerEventKind.PersonalBest);
                }
                return CommandResult.Applied;
            }

            case TimerCommand.SkipSplit:
                if (Phase is not (RunPhase.Running or RunPhase.Paused) || CurrentSplitIndex >= Run.Segments.Count - 1)
                    return Ignored("nothing to skip");
                Run.Segments[CurrentSplitIndex].SplitTime = TimePair.Empty;
                _segmentVariables.Remove(CurrentSplitIndex);
                CurrentSplitIndex++;
                Raise(TimerEventKind.SkipSplit);
                return CommandResult.Applied;

            case TimerCommand.UndoSplit:
                if (Phase == RunPhase.NotRunning || CurrentSplitIndex <= 0) return Ignored("nothing to undo");
                if (Phase == RunPhase.Ended) Phase = RunPhase.Running;
                CurrentSplitIndex--;
                Run.Segments[CurrentSplitIndex].SplitTime = TimePair.Empty;
                _segmentVariables.Remove(CurrentSplitIndex);
                _attemptGolds.Remove(CurrentSplitIndex);
                Raise(TimerEventKind.UndoSplit);
                return CommandResult.Applied;

            case TimerCommand.Reset or TimerCommand.ResetWithoutSaving or TimerCommand.ResetAndSetAsPB:
            {
                if (Phase == RunPhase.NotRunning) return Ignored("the timer is not running");
                var resetAt = CurrentTimeLocked(); // the event carries the attempt's time at the reset
                int resetIndex = CurrentSplitIndex; // and the split it was on (the segment count when finished)
                if (Phase != RunPhase.Ended) _attemptEnded = WallClockLocked;
                SetGameTimePaused(false);
                SetLoadingTimes(TimeSpan.Zero);
                if (command != TimerCommand.ResetWithoutSaving) UpdateTimes();
                if (command == TimerCommand.ResetAndSetAsPB) SetRunAsPB();
                Phase = RunPhase.NotRunning;
                CurrentSplitIndex = -1;
                foreach (var s in Run.Segments) s.SplitTime = TimePair.Empty;
                _segmentVariables.Clear();
                _attemptGolds.Clear();
                FixSplitsLocked(); // LiveSplit's ResetSplits
                bool fixedNow = ReferenceEquals(_fixedState.Run, Run) && _fixedState.Version == _runDataVersion;
                _runDataVersion++;
                if (fixedNow) _fixedState = (Run, _runDataVersion); // this reset's own change is the one just checked
                AddEvent(TimerEventKind.Reset, source, events, segmentIndex: resetIndex, time: resetAt);
                return CommandResult.Applied;
            }

            case TimerCommand.Pause or TimerCommand.Resume or TimerCommand.TogglePause:
                if (Phase == RunPhase.Running && command != TimerCommand.Resume)
                {
                    _timePausedAt = CurrentTimeLocked().RealTime!.Value;
                    Phase = RunPhase.Paused;
                    Raise(TimerEventKind.Pause);
                    return CommandResult.Applied;
                }
                if (Phase == RunPhase.Paused && command != TimerCommand.Pause)
                {
                    _adjustedStartTime = now - _timePausedAt;
                    Phase = RunPhase.Running;
                    Raise(TimerEventKind.Resume);
                    return CommandResult.Applied;
                }
                return Ignored($"cannot {command} while {Phase}");

            case TimerCommand.UndoAllPauses:
            {
                if (Phase == RunPhase.NotRunning) return Ignored("the timer is not running");
                if (Phase == RunPhase.Paused)
                {
                    _adjustedStartTime = now - _timePausedAt;
                    Phase = RunPhase.Running;
                }
                var pause = PauseTimeLocked() ?? TimeSpan.Zero;
                if (Phase == RunPhase.Ended) Run.Segments[^1].SplitTime += new TimePair(pause, pause);
                _adjustedStartTime = _startTimeWithOffset;
                Raise(TimerEventKind.UndoAllPauses);
                return CommandResult.Applied;
            }

            case TimerCommand.InitializeGameTime:
                if (_gameTimeInitialized) return Ignored("game time is already initialised");
                _gameTimeInitialized = true;
                Raise(TimerEventKind.GameTimeInitialized);
                return CommandResult.Applied;

            case TimerCommand.PauseGameTime or TimerCommand.ResumeGameTime:
            {
                bool pause = command == TimerCommand.PauseGameTime;
                if (_gameTimePaused == pause) return Ignored(pause ? "game time is already paused" : "game time is not paused");
                SetGameTimePaused(pause);
                Raise(pause ? TimerEventKind.GameTimePaused : TimerEventKind.GameTimeResumed);
                return CommandResult.Applied;
            }

            case TimerCommand.SetGameTime:
            {
                if (value is not { } gameTime) return new(CommandOutcome.Rejected, "no game time given");
                var current = CurrentTimeLocked();
                if (current.RealTime is not { } real || Phase is RunPhase.NotRunning or RunPhase.Ended) return Ignored("the timer is not running");
                SetLoadingTimes(real - gameTime);
                if (_gameTimePaused) _gameTimePauseTime = gameTime;
                Raise(TimerEventKind.GameTimeSet);
                return CommandResult.Applied;
            }

            case TimerCommand.SwitchComparisonNext or TimerCommand.SwitchComparisonPrevious:
            {
                // LiveSplit's SwitchComparisonNext/Previous over the quick-switch list. When the current comparison is not
                // in it, the step goes to its neighbour in menu order.
                var cycle = CycleLocked();
                bool next = command == TimerCommand.SwitchComparisonNext;
                int i = cycle.IndexOf(Comparison);
                string target;
                if (i >= 0) target = cycle[(i + (next ? 1 : -1) + cycle.Count) % cycle.Count];
                else
                {
                    var all = ComparisonsLocked();
                    int at = all.IndexOf(Comparison);
                    target = next ? cycle.FirstOrDefault(c => all.IndexOf(c) > at) ?? cycle[0] : cycle.LastOrDefault(c => all.IndexOf(c) < at) ?? cycle[^1];
                }
                if (target == Comparison) return Ignored("no other comparison to switch to");
                Comparison = target;
                Raise(TimerEventKind.ComparisonChanged);
                return CommandResult.Applied;
            }

            case TimerCommand.SetTimingMethod:
                if (method is not { } m) return new(CommandOutcome.Rejected, "no timing method given");
                if (m == TimingMethod) return Ignored("unchanged");
                TimingMethod = m;
                Raise(TimerEventKind.TimingMethodChanged);
                return CommandResult.Applied;
        }
        return new(CommandOutcome.Rejected, "unknown command");
    }

    // LiveSplitState.IsGameTimePaused setter.
    private void SetGameTimePaused(bool value)
    {
        var time = CurrentTimeLocked();
        if (!value && _gameTimePaused) _loadingTimes = time.RealTime!.Value - (time.GameTime ?? time.RealTime!.Value);
        else if (value && !_gameTimePaused) _gameTimePauseTime = time.GameTime ?? time.RealTime;
        _gameTimePaused = value;
    }

    // LiveSplitState.LoadingTimes setter.
    private void SetLoadingTimes(TimeSpan value)
    {
        _loadingTimes = value;
        if (_gameTimePaused) _gameTimePauseTime = CurrentTimeLocked().RealTime!.Value - value;
    }

    private void AddEvent(TimerEventKind kind, CommandSource source, List<TimerEvent> events, int? segmentIndex = null, TimePair? time = null, SplitOutcome? outcome = null)
    {
        var e = new TimerEvent(++_eventSequence, kind, source, segmentIndex ?? CurrentSplitIndex, time ?? CurrentTimeLocked(), NowLocked) { Outcome = outcome };
        events.Add(e);
        _recent.Add(e);
        if (_recent.Count > 64) _recent.RemoveAt(0);
    }

    /// <summary>Segment time of a split segment (split time minus the previous non-empty split time).</summary>
    private TimePair SegmentTime(int index)
    {
        TimeSpan? real = Run.Segments[index].SplitTime.RealTime, game = Run.Segments[index].SplitTime.GameTime;
        TimeSpan? prevReal = TimeSpan.Zero, prevGame = TimeSpan.Zero;
        for (int i = index - 1; i >= 0; i--)
        {
            if (Run.Segments[i].SplitTime.RealTime is { } r) { prevReal = r; break; }
        }
        for (int i = index - 1; i >= 0; i--)
        {
            if (Run.Segments[i].SplitTime.GameTime is { } g) { prevGame = g; break; }
        }
        return new TimePair(real - prevReal, game - prevGame);
    }

    /// <summary>A segment is gold when it beats (or there is no) best segment on the current timing method.
    /// A segment after a skipped split is not compared.</summary>
    /// <summary>
    /// LiveSplit's Sound Effects split classification for split <paramref name="i"/> (its split time already set):
    /// ahead when the split time is below the comparison's; "losing" when ahead but the segment lost time against the
    /// comparison (LiveSplit's GetPreviousSegmentDelta), "gaining" when behind but the segment gained time.
    /// </summary>
    private SplitOutcome SplitOutcomeLocked(int i, bool gold)
    {
        var m = TimingMethod;
        var split = Run.Segments[i].SplitTime[m];
        bool finished = i == Run.Segments.Count - 1;
        var pb = Run.Segments[i].PersonalBestSplitTime[m];
        bool personalBest = finished && split is not null && (pb is null || split < pb);
        var result = SplitResult.NoComparison;
        if (split is { } time && ComparisonTimeLocked(i, Comparison, m) is { } comparison)
        {
            var delta = time - comparison;
            var segmentDelta = delta;
            for (int x = i - 1; x >= 0; x--)
            {
                if (Run.Segments[x].SplitTime[m] is not { } previous) continue;
                if (ComparisonTimeLocked(x, Comparison, m) is not { } previousComparison) continue;
                segmentDelta = delta - (previous - previousComparison);
                break;
            }
            result = delta < TimeSpan.Zero
                ? segmentDelta > TimeSpan.Zero ? SplitResult.AheadLosing : SplitResult.AheadGaining
                : segmentDelta < TimeSpan.Zero ? SplitResult.BehindGaining : SplitResult.BehindLosing;
        }
        return new SplitOutcome(result, gold, finished, personalBest);
    }

    private bool IsGold(int index)
    {
        if (index > 0 && Run.Segments[index - 1].SplitTime[TimingMethod] is null) return false;
        var time = SegmentTime(index)[TimingMethod];
        var best = Run.Segments[index].BestSegmentTime[TimingMethod];
        return time is not null && (best is null || time < best);
    }

    private RunDisplay RunDisplayLocked()
    {
        var (platform, region, variables) = RunMetadata.Parse(Run.MetadataXml); // cached per XML string
        int finished = FinishedAttemptsLocked();
        double playtime = HistoryPlaytimeLocked().TotalMilliseconds;
        if (Phase == RunPhase.Ended && _attemptStarted is { } started && _attemptEnded is { } ended)
            playtime += (ended - started - (PauseTimeLocked() ?? TimeSpan.Zero)).TotalMilliseconds;
        return new RunDisplay(Run.GameName, Run.CategoryName, Run.AttemptCount, Ms(Run.Offset), finished, platform, region, variables, playtime);
    }

    private (long Version, Run? Run, int Count, TimeSpan Total) _playtimeCache = (-1, null, -1, TimeSpan.Zero);
    private (long Version, Run? Run, int Count, int Finished) _finishedCache = (-1, null, -1, 0);

    /// <summary>
    /// Recorded attempts with a final (real) time, recomputed only when the run data changes, so a snapshot (taken every
    /// frame) does not walk the whole history (Stage F.6: 0.5–0.7 ms per snapshot with 20,000 attempts before).
    /// </summary>
    private int FinishedAttemptsLocked()
    {
        var c = _finishedCache;
        if (c.Version == _runDataVersion && ReferenceEquals(c.Run, Run) && c.Count == Run.AttemptHistory.Count) return c.Finished;
        int finished = Run.AttemptHistory.Count(a => a.Time.RealTime is not null);
        _finishedCache = (_runDataVersion, Run, Run.AttemptHistory.Count, finished);
        return finished;
    }

    /// <summary>Total playtime of the attempt history, recomputed only when the run data changes.</summary>
    private TimeSpan HistoryPlaytimeLocked()
    {
        var c = _playtimeCache;
        if (c.Version == _runDataVersion && ReferenceEquals(c.Run, Run) && c.Count == Run.AttemptHistory.Count) return c.Total;
        var total = RunHistory.TotalPlaytime(Run).Total;
        _playtimeCache = (_runDataVersion, Run, Run.AttemptHistory.Count, total);
        return total;
    }

    // TimerModel.UpdateTimes: attempt history, best segments, PB, segment history.
    private void UpdateTimes()
    {
        int index = Math.Max(0, Run.AttemptHistory.Select(a => a.Index).DefaultIfEmpty(0).Max() + 1);
        Run.AttemptHistory.Add(new Attempt(index, Phase == RunPhase.Ended ? CurrentTimeLocked() : TimePair.Empty,
            _attemptStarted, _attemptEnded, PauseTimeLocked()));

        TimeSpan? prevReal = TimeSpan.Zero, prevGame = TimeSpan.Zero;
        foreach (var s in Run.Segments)
        {
            TimeSpan? bestReal = s.BestSegmentTime.RealTime, bestGame = s.BestSegmentTime.GameTime;
            if (s.SplitTime.RealTime is { } r)
            {
                var segment = r - prevReal;
                prevReal = r;
                if (bestReal is null || segment < bestReal) bestReal = segment;
            }
            if (s.SplitTime.GameTime is { } g)
            {
                var segment = g - prevGame;
                prevGame = g;
                if (bestGame is null || segment < bestGame) bestGame = segment;
            }
            s.BestSegmentTime = new TimePair(bestReal, bestGame);
        }

        var last = Run.Segments[^1];
        var final = last.SplitTime[TimingMethod];
        var pb = last.PersonalBestSplitTime[TimingMethod];
        if (final is not null && (pb is null || final < pb)) SetRunAsPB();

        TimeSpan? splitReal = TimeSpan.Zero, splitGame = TimeSpan.Zero;
        _unfixedIndices.Add(index);
        foreach (var s in Run.Segments.Take(CurrentSplitIndex))
        {
            s.SegmentHistory[index] = new TimePair(s.SplitTime.RealTime - splitReal, s.SplitTime.GameTime - splitGame);
            if (s.SplitTime.RealTime.HasValue) splitReal = s.SplitTime.RealTime;
            if (s.SplitTime.GameTime.HasValue) splitGame = s.SplitTime.GameTime;
        }
    }

    // TimerModel.SetRunAsPB: the old PB's segments are kept as history before the PB is replaced.
    private void SetRunAsPB()
    {
        var (real, game) = RunMaintenance.ImportSegmentHistory(Run);
        _unfixedIndices.Add(real);
        _unfixedIndices.Add(game);
        FixSplitsLocked();
        foreach (var s in Run.Segments) s.PersonalBestSplitTime = s.SplitTime;
    }

    /// <summary>
    /// When true (the default), a reset checks only what it changed when the run was already in the state LiveSplit's
    /// FixSplits leaves it in (<see cref="RunMaintenance.FixSplitsAfter"/>); otherwise, and always after the splits were
    /// opened or edited, the whole history is checked. The result is the same; false is for tests.
    /// </summary>
    public bool IncrementalRunMaintenance { get; set; } = true;

    // The run (and its data version) that FixSplits last left unchanged, and history indices written since then.
    private (Run? Run, long Version) _fixedState = (null, -1);
    private readonly HashSet<int> _unfixedIndices = [];

    /// <summary>LiveSplit's FixSplits on the timer's run, incremental when possible (see <see cref="IncrementalRunMaintenance"/>).</summary>
    private void FixSplitsLocked()
    {
        bool known = IncrementalRunMaintenance && ReferenceEquals(_fixedState.Run, Run) && _fixedState.Version == _runDataVersion;
        bool stable = (known && RunMaintenance.FixSplitsAfter(Run, _unfixedIndices)) || RunMaintenance.FixSplits(Run);
        _unfixedIndices.Clear();
        _fixedState = stable ? (Run, _runDataVersion) : (null, -1);
    }

    /// <summary>Cumulative comparison split time for a segment, or null.</summary>
    public TimeSpan? ComparisonTime(int index, string comparison, TimingMethod method)
    {
        lock (_lock) return ComparisonTimeLocked(index, comparison, method);
    }

    private TimeSpan? ComparisonTimeLocked(int index, string comparison, TimingMethod method) =>
        index < 0 || index >= Run.Segments.Count ? null
        : comparison == PersonalBestComparison ? Run.Segments[index].PersonalBestSplitTime[method]
        : ComparisonTimesLocked(comparison, method) is { } times ? times[index] : null;

    /// <summary>All cumulative times of a comparison (null for unknown names). Cached until the run data changes.</summary>
    public IReadOnlyList<TimeSpan?>? ComparisonTimes(string comparison, TimingMethod method)
    {
        lock (_lock) return ComparisonTimesLocked(comparison, method);
    }

    private TimeSpan?[]? ComparisonTimesLocked(string comparison, TimingMethod method)
    {
        if (comparison == PersonalBestComparison) return [.. Run.Segments.Select(s => s.PersonalBestSplitTime[method])];
        if (_cacheVersion != _runDataVersion)
        {
            _comparisonCache.Clear();
            _cacheVersion = _runDataVersion;
        }
        if (_comparisonCache.TryGetValue((comparison, method), out var cached)) return cached;
        var times = ComparisonGenerator.Generate(Run, comparison, method, _simpleSumOfBest,
            comparison == ComparisonNames.BestSegments && !_simpleSumOfBest ? BestBranchesLocked(method) : null);
        if (times is not null) _comparisonCache[(comparison, method)] = times;
        return times;
    }

    /// <summary>LiveSplit's Sum of Best (with the current attempt and, unless simple, combined segments). Cached until the run data or the attempt's splits change.</summary>
    public TimeSpan? SumOfBest(TimingMethod method)
    {
        lock (_lock) return SumOfBestLocked(method);
    }

    private TimeSpan? SumOfBestLocked(TimingMethod method)
    {
        var segments = Run.Segments;
        var cache = _sumOfBestCache;
        if (cache.RunData == _runDataVersion && cache.Method == method && cache.Splits.Length == segments.Count)
        {
            bool same = true;
            for (int i = 0; i < segments.Count && same; i++) same = cache.Splits[i] == segments[i].SplitTime[method];
            if (same) return cache.Value;
        }
        var splits = new TimeSpan?[segments.Count];
        for (int i = 0; i < splits.Length; i++) splits[i] = segments[i].SplitTime[method];
        var value = SumOfSegments.SumOfBest(Run, method, _simpleSumOfBest, useCurrentRun: true, _simpleSumOfBest ? null : BestBranchesLocked(method));
        _sumOfBestCache = (_runDataVersion, method, splits, value);
        return value;
    }

    /// <summary>
    /// What resetting now would record (LiveSplit's "Update Times?" check): new best segments, a new Personal Best, and
    /// whether LiveSplit would ask (some best time beaten). Null when the timer is not running.
    /// </summary>
    public ResetReview? ReviewReset()
    {
        lock (_lock)
        {
            if (Phase == RunPhase.NotRunning) return null;
            var method = TimingMethod;
            var golds = new List<GoldChange>();
            TimeSpan? prevReal = TimeSpan.Zero, prevGame = TimeSpan.Zero;
            for (int i = 0; i < Run.Segments.Count; i++)
            {
                var s = Run.Segments[i];
                TimeSpan? newReal = null, newGame = null;
                if (s.SplitTime.RealTime is { } r) { var seg = r - prevReal; prevReal = r; if (s.BestSegmentTime.RealTime is null || seg < s.BestSegmentTime.RealTime) newReal = seg; }
                if (s.SplitTime.GameTime is { } g) { var seg = g - prevGame; prevGame = g; if (s.BestSegmentTime.GameTime is null || seg < s.BestSegmentTime.GameTime) newGame = seg; }
                if (newReal is not null || newGame is not null) golds.Add(new GoldChange(i, s.Name, s.BestSegmentTime, new TimePair(newReal, newGame)));
            }
            var final = Run.Segments[^1].SplitTime[method];
            var pb = Run.Segments[^1].PersonalBestSplitTime[method];
            bool isPb = final is not null && (pb is null || final < pb);
            // LiveSplit's WarnAboutResetting: a beaten best segment (also against the Best Segments comparison) or a new PB.
            bool beaten = false;
            for (int i = 0; i < Run.Segments.Count && !beaten; i++) beaten = CheckBestSegmentLocked(i, method);
            int history = Math.Max(0, CurrentSplitIndex);
            return new ResetReview(Phase == RunPhase.Ended, isPb, pb, final, golds, history, beaten || isPb, method);
        }
    }

    // LiveSplitStateHelper.CheckBestSegment (GetPreviousSegmentTime and GetPreviousSegmentDelta against Best Segments).
    private bool CheckBestSegmentLocked(int split, TimingMethod method)
    {
        if (Run.Segments[split].SplitTime[method] is not { } current) return false;
        TimeSpan segment = current;
        for (int x = split - 1; x >= 0; x--)
            if (Run.Segments[x].SplitTime[method] is { } previous) { segment = current - previous; break; }
        var comparison = ComparisonTimesLocked(BestSegmentsComparison, method)!;
        TimeSpan? delta = current - comparison[split];
        for (int x = split - 1; x >= 0; x--)
            if (Run.Segments[x].SplitTime[method] is { } previous && comparison[x] is { } previousComparison)
            {
                delta = current - comparison[split] - (previous - previousComparison);
                break;
            }
        var best = Run.Segments[split].BestSegmentTime[method];
        return best is null || segment < best || delta < TimeSpan.Zero;
    }

    /// <summary>
    /// Sets a custom variable (livesplit-core's set_custom_variable, called by autosplitters). Displays refresh only when
    /// the value changes. The values are stored with each split (custom variable columns).
    /// </summary>
    public bool SetCustomVariable(string name, string value)
    {
        lock (_lock)
        {
            if (name.Length == 0 || (_variables.TryGetValue(name, out var old) && old == value)) return false;
            if (_variables.Count >= 256 && !_variables.ContainsKey(name)) return false; // bounded: a misbehaving script cannot grow it forever
            _variables[name] = value.Length > 4096 ? value[..4096] : value;
            _stateVersion++;
            return true;
        }
    }

    /// <summary>The run's permanent custom variables overlaid by the autosplitter's values (null = none).</summary>
    private IReadOnlyDictionary<string, string>? CurrentVariablesLocked()
    {
        var permanent = RunMetadata.CustomVariables(Run.MetadataXml);
        if (_variables.Count == 0) return permanent.Count == 0 ? null : permanent;
        var all = new Dictionary<string, string>(permanent, StringComparer.Ordinal);
        foreach (var (k, v) in _variables) all[k] = v;
        return all;
    }

    /// <summary>A consistent, serialisable snapshot for displays (see <see cref="TimerDisplayState"/>).</summary>
    public TimerDisplayState Snapshot()
    {
        lock (_lock)
        {
            var time = CurrentTimeLocked();
            var now = _clock.Now;
            var method = TimingMethod;
            var segments = new List<SegmentDisplay>(Run.Segments.Count);
            bool calculating = false;
            var sumOfBest = DisplaySumOfBestLocked(method, ref calculating);
            var comparisonTimes = Comparison == PersonalBestComparison ? null : DisplayComparisonLocked(Comparison, method, ref calculating);
            for (int i = 0; i < Run.Segments.Count; i++)
            {
                var s = Run.Segments[i];
                var comparison = Comparison == PersonalBestComparison ? s.PersonalBestSplitTime[method] : comparisonTimes?[i];
                TimeSpan? delta = null;
                if (i < CurrentSplitIndex || Phase == RunPhase.Ended) delta = s.SplitTime[method] - comparison;
                else if (i == CurrentSplitIndex && Phase is RunPhase.Running or RunPhase.Paused) delta = time[method] - comparison;
                bool done = i < CurrentSplitIndex || Phase == RunPhase.Ended;
                segments.Add(new SegmentDisplay(i, s.Name,
                    Ms(s.SplitTime.RealTime), Ms(s.SplitTime.GameTime),
                    Ms(s.PersonalBestSplitTime[method]), Ms(s.BestSegmentTime[method]), Ms(comparison), Ms(delta),
                    done && s.SplitTime[method] is not null ? Ms(SegmentTime(i)[method]) : null,
                    done && IsGoldRecorded(i)) { Variables = done ? _segmentVariables.GetValueOrDefault(i) : null });
            }
            bool realRunning = Phase == RunPhase.Running;
            bool gameRunning = realRunning && _gameTimeInitialized && !_gameTimePaused;
            return new TimerDisplayState(
                TimerDisplayState.CurrentSchemaVersion, _stateVersion, Phase.ToString(), method.ToString(), Comparison,
                RunDisplayLocked(),
                CurrentSplitIndex, segments,
                new TimingBasis(Ms(now)!.Value, _clock.WallClock.ToUnixTimeMilliseconds(), Ms(time.RealTime), realRunning,
                    Ms(time.GameTime), gameRunning, _gameTimePaused, _gameTimeInitialized),
                Ms(sumOfBest),
                _recent.Select(e => new EventDisplay(e.Sequence, e.Kind.ToString(), e.Source.ToString(), e.SegmentIndex,
                    Ms(e.Time.RealTime), Ms(e.Time.GameTime), Ms(e.Monotonic)!.Value)).ToList())
            {
                Comparisons = ComparisonsLocked(),
                ComparisonsCalculating = calculating || _backgroundRunning,
                CustomVariables = CurrentVariablesLocked(),
                ComparisonLookup = new ComparisonLookup(this, method),
                PbChanceSource = new(() => { lock (_lock) return PbChanceLocked(time, method); }),
            };
        }
    }

    private bool IsGoldRecorded(int index) => _attemptGolds.Contains(index);

    private static double? Ms(TimeSpan? t) => t?.TotalMilliseconds;

    /// <summary>Replaces the run (open/new splits); only while the timer is not running.</summary>
    public void ReplaceRun(Run run)
    {
        List<TimerEvent> events = [];
        lock (_lock)
        {
            if (Phase != RunPhase.NotRunning) throw new InvalidOperationException("Splits can only be replaced while the timer is not running.");
            if (run.Segments.Count == 0) throw new ArgumentException("A run needs at least one segment.", nameof(run));
            Run = run;
            _attemptGolds.Clear();
            _segmentVariables.Clear();
            RunDataChangedLocked(events);
            _stateVersion++;
        }
        foreach (var e in events) EventRaised?.Invoke(e);
    }

    /// <summary>A deep copy of the run, taken under the timer's lock (for writing files from other threads).</summary>
    public Run CloneRun()
    {
        lock (_lock) return Run.Clone();
    }

    /// <summary>
    /// A copy of the run for writing it out in the background, made one segment at a time so the timer is never held
    /// for long (a large history takes about a second to copy, and the screen and commands would wait for it). If the
    /// run data changes in between, the copy starts over; after three changes in a row it is made in one step.
    /// </summary>
    public RunCopy CopyRunForSaving()
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            Run source;
            long version;
            int count;
            lock (_lock) (source, version, count) = (Run, _runDataVersion, Run.Segments.Count);
            var histories = new HistoryMap[count];
            for (int i = 0; i <= count; i++)
            {
                lock (_lock)
                {
                    if (!ReferenceEquals(Run, source) || _runDataVersion != version || Run.Segments.Count != count) break;
                    if (i < count)
                    {
                        histories[i] = Run.Segments[i].SegmentHistory.Snapshot();
                        continue;
                    }
                    // Last step: everything else, still at the same version as the histories.
                    var copy = Run.CloneWithoutSegments();
                    foreach (var s in Run.Segments) copy.Segments.Add(s.CloneWithoutHistory());
                    return new RunCopy(copy, histories) { Maintained = RunMaintainedLocked, Comparisons = CacheLocked(), Source = source };
                }
            }
        }
        lock (_lock)
        {
            var copy = Run.CloneWithoutSegments();
            foreach (var s in Run.Segments) copy.Segments.Add(s.CloneWithoutHistory());
            return new RunCopy(copy, [.. Run.Segments.Select(s => s.SegmentHistory.Snapshot())]) { Maintained = RunMaintainedLocked, Comparisons = CacheLocked(), Source = Run };
        }
    }

    /// <summary>Run editing; only while the timer is not running.</summary>
    public void EditSegments(Action<List<Segment>> edit)
    {
        List<TimerEvent> events = [];
        lock (_lock)
        {
            if (Phase != RunPhase.NotRunning) throw new InvalidOperationException("Segments can only be edited while the timer is not running.");
            edit(Run.Segments);
            if (Run.Segments.Count == 0) throw new InvalidOperationException("A run needs at least one segment.");
            RunDataChangedLocked(events);
            _stateVersion++;
        }
        foreach (var e in events) EventRaised?.Invoke(e);
    }

    /// <summary>
    /// The stored run data changed (generated comparisons are recalculated). When the selected comparison no longer
    /// exists (a deleted or renamed custom comparison) the timer falls back to the Personal Best.
    /// </summary>
    private void RunDataChangedLocked(List<TimerEvent> events)
    {
        _runDataVersion++;
        if (!ComparisonsLocked().Contains(Comparison))
        {
            Comparison = PersonalBestComparison;
            AddEvent(TimerEventKind.ComparisonChanged, CommandSource.Manual, events);
        }
    }

    internal TimeSpan? LookupComparison(string comparison, TimingMethod method, int index)
    {
        lock (_lock)
        {
            if (index < 0 || index >= Run.Segments.Count) return null;
            if (comparison == PersonalBestComparison) return Run.Segments[index].PersonalBestSplitTime[method];
            bool pending = false;
            return DisplayComparisonLocked(comparison, method, ref pending) is { } times ? times[index] : null;
        }
    }

    internal TimeSpan? LookupBestSegment(int index, TimingMethod method)
    {
        lock (_lock) return index >= 0 && index < Run.Segments.Count ? Run.Segments[index].BestSegmentTime[method] : null;
    }
}
