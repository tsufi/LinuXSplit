using System.Dynamic;
using LinuxSplit.Compat;
using LiveSplit.Model;

namespace LinuxSplit.Asl;

/// <summary>A timer command produced by the script (applied to the authoritative timer by the client).</summary>
public sealed record AslTimerCommand(string Command, double? Value = null);

/// <summary>
/// The script's view of the timer (<c>timer</c> in ASL). Script-caused commands change this mirror immediately with
/// LiveSplit's TimerModel rules and raise its events (so onStart/onSplit/onReset run inside the same tick, as in
/// LiveSplit), and are recorded for the authoritative timer. Before each tick the client may overwrite the mirror
/// with the authoritative state (<see cref="AslRuntime.Sync"/>).
/// </summary>
public sealed class AslTimerMirror : ITimerControl
{
    public List<AslTimerCommand> Commands { get; } = [];

    /// <summary>From the authoritative timer: false = manual override, automatic start/split/reset/skip/undo are refused.</summary>
    public bool AutomaticSplitting { get; set; } = true;

    /// <summary>Set once an authoritative snapshot provides real time; enables LiveSplit's "split needs real time &gt; 0" rule.</summary>
    public bool HasAuthoritativeTime { get; set; }

    /// <summary>
    /// Applies the same acceptance rules as the authoritative engine (TimerModel phase rules, split only with real
    /// time &gt; 0, manual override), so a refused command neither changes the mirror nor raises
    /// onStart/onSplit/onReset, just as a refused TimerModel call in LiveSplit raises no event.
    /// </summary>
    public void Execute(string command, LiveSplitState s)
    {
        if (!AutomaticSplitting && command is "start" or "split" or "reset" or "reset-discard" or "reset-set-pb" or "skip-split" or "undo-split")
            return;
        if (command == "split" && HasAuthoritativeTime && !(s.CurrentTime.RealTime > TimeSpan.Zero))
            return;
        switch (command)
        {
            case "start" when s.CurrentPhase == TimerPhase.NotRunning:
                s.CurrentPhase = TimerPhase.Running;
                s.CurrentSplitIndex = 0;
                s.IsGameTimeInitialized = false;
                Commands.Add(new(command));
                s.RaiseStart();
                break;
            case "split" when s.CurrentPhase == TimerPhase.Running:
                s.CurrentSplitIndex++;
                if (s.CurrentSplitIndex >= s.Run.Count) s.CurrentPhase = TimerPhase.Ended;
                Commands.Add(new(command));
                s.RaiseSplit();
                break;
            case "reset" or "reset-discard" or "reset-set-pb" when s.CurrentPhase != TimerPhase.NotRunning:
                var previous = s.CurrentPhase;
                s.IsGameTimePaused = false;
                s.CurrentPhase = TimerPhase.NotRunning;
                s.CurrentSplitIndex = -1;
                Commands.Add(new(command));
                s.RaiseReset(previous);
                break;
            case "skip-split" when s.CurrentPhase is TimerPhase.Running or TimerPhase.Paused && s.CurrentSplitIndex < s.Run.Count - 1:
                s.CurrentSplitIndex++;
                Commands.Add(new(command));
                break;
            case "undo-split" when s.CurrentPhase != TimerPhase.NotRunning && s.CurrentSplitIndex > 0:
                if (s.CurrentPhase == TimerPhase.Ended) s.CurrentPhase = TimerPhase.Running;
                s.CurrentSplitIndex--;
                Commands.Add(new(command));
                break;
            case "pause" or "undo-all-pauses":
                Commands.Add(new(command));
                break;
        }
    }
}

public sealed record AslTickResult(
    bool Attached,
    IReadOnlyList<string> Events,
    IReadOnlyList<AslTimerCommand> Commands,
    IReadOnlyList<string> Errors,
    IReadOnlyDictionary<string, string?> Changes);

/// <summary>
/// The ASL lifecycle of LiveSplit's ASLScript.Update, driven one tick at a time:
/// <list type="number">
/// <item>Not attached: find a process (newest first) for each state("name") in declaration order, select the state
/// without a version (else the first), and run init.</item>
/// <item>Game exited: detach, run exit (no process).</item>
/// <item>Init not completed (e.g. it threw): run init again.</item>
/// <item>Otherwise: old = copy of current, refresh descriptors, update (an explicit false stops the tick); while
/// Running/Paused: initialise game time if isLoading/gameTime exist, isLoading → game-time pause, gameTime → set,
/// reset (if enabled) else split (if enabled); while NotRunning: start (if enabled).</item>
/// </list>
/// Every state declaration has its own current data, as in LiveSplit. init runs with old and current being the same
/// object. An exception aborts the current tick and is reported; the next tick continues (as LiveSplit logs and
/// carries on). The tick rate is <see cref="AslCompiledScript.RefreshRate"/>.
/// </summary>
public sealed class AslRuntime
{
    private readonly AslCompiledScript _script;
    private readonly IGameConnector _connector;
    private readonly Dictionary<AslStateDeclaration, ExpandoObject> _data = [];
    private readonly AslTimerMirror _mirror = new();
    private readonly TimerModel _timer;
    private readonly List<string> _events = [];
    private readonly Dictionary<string, string?> _lastValues = [];
    private AslStateDeclaration? _state;
    private bool _initCompleted;
    private bool _started;

    public AslRuntime(AslCompiledScript script, IGameConnector connector, int segmentCount = 1)
    {
        _script = script;
        _connector = connector;
        script.Timer.TimerControl = _mirror;
        SetSegmentCount(segmentCount);
        _timer = new TimerModel { CurrentState = script.Timer };
        UsesGameTime = script.Actions.ContainsKey(AslActionKind.IsLoading) || script.Actions.ContainsKey(AslActionKind.GameTime);
    }

    public bool UsesGameTime { get; }
    public int? Pid => _script.Game?.Id;
    public string Version => _script.Version;
    public double RefreshRate => _script.RefreshRate;
    public bool Attached => _script.Game is not null;
    public LiveSplitState Timer => _script.Timer;
    public AslStateDeclaration? State => _state;

    public void SetSegmentCount(int count)
    {
        var run = _script.Timer.Run;
        while (run.Count < Math.Max(1, count)) run.Add(new Segment($"Split {run.Count + 1}"));
        while (run.Count > Math.Max(1, count)) run.RemoveAt(run.Count - 1);
    }

    /// <summary>Runs startup and subscribes onStart/onSplit/onReset to the timer events (ASLScript.RunStartup).</summary>
    public void Startup()
    {
        _script.Run(AslActionKind.Startup);
        if (_script.Actions.ContainsKey(AslActionKind.OnStart)) Timer.OnStart += (_, _) => _script.Run(AslActionKind.OnStart);
        if (_script.Actions.ContainsKey(AslActionKind.OnSplit)) Timer.OnSplit += (_, _) => _script.Run(AslActionKind.OnSplit);
        if (_script.Actions.ContainsKey(AslActionKind.OnReset)) Timer.OnReset += (_, _) => _script.Run(AslActionKind.OnReset);
        _started = true;
    }

    /// <summary>Overwrites the mirror with the authoritative timer state (no events are raised).</summary>
    public void Sync(TimerPhase phase, int splitIndex, int segmentCount, TimingMethod method, bool gameTimePaused,
        bool gameTimeInitialized, TimeSpan? realTime, TimeSpan? gameTime, bool automaticSplitting = true)
    {
        _mirror.AutomaticSplitting = automaticSplitting;
        _mirror.HasAuthoritativeTime = true;
        SetSegmentCount(segmentCount);
        var t = Timer;
        t.CurrentPhase = phase;
        t.CurrentSplitIndex = splitIndex;
        t.CurrentTimingMethod = method;
        t.IsGameTimeInitialized = gameTimeInitialized;
        t.CurrentTime = new Time(realTime, gameTime);
        t.IsGameTimePaused = gameTimePaused;
    }

    /// <summary>A timer event caused by something other than this script (e.g. a manual split): runs its on* action.</summary>
    public void ExternalEvent(string name)
    {
        switch (name)
        {
            case "start": Timer.RaiseStart(); break;
            case "split": Timer.RaiseSplit(); break;
            case "reset": Timer.RaiseReset(TimerPhase.Running); break;
        }
    }

    public AslTickResult Tick()
    {
        if (!_started) throw new InvalidOperationException("Startup has not run.");
        _events.Clear();
        _mirror.Commands.Clear();
        var errors = new List<string>();
        try
        {
            if (_script.Game is null) TryConnect();
            else if (_script.Game.HasExited) DoExit();
            else if (!_initCompleted) DoInit();
            else DoUpdate();
        }
        catch (Exception ex)
        {
            errors.Add(ex is AslRuntimeException { ScriptLine: > 0 } r ? $"{r.Message} (script line {r.ScriptLine})" : ex.Message);
        }
        return new AslTickResult(Attached, [.. _events], [.. _mirror.Commands], errors, Changes());
    }

    /// <summary>Runs exit if attached, then shutdown (ASLComponent disposal).</summary>
    public void Shutdown()
    {
        if (_script.Game is not null) DoExit();
        _script.Run(AslActionKind.Shutdown);
    }

    private void TryConnect()
    {
        foreach (string name in _script.Source.ProcessNames)
        {
            if (_connector.Connect(name) is not { } memory) continue;
            var states = _script.Source.StatesFor(name).ToList();
            _state = states.FirstOrDefault(s => s.Version.Length == 0) ?? states[0];
            _script.Game = new GameProcess(memory);
            _initCompleted = false;
            _events.Add($"attached to {memory.ProcessName} (PID {memory.Id}, state \"{_state.ProcessName}\"" +
                $"{(_state.Version.Length > 0 ? $", version \"{_state.Version}\"" : "")})");
            DoInit();
            return;
        }
    }

    private ExpandoObject DataOf(AslStateDeclaration state) =>
        _data.TryGetValue(state, out var data) ? data : _data[state] = new ExpandoObject();

    private void DoInit()
    {
        RefreshValues();
        _script.Current = DataOf(_state!);
        _script.Old = _script.Current; // LiveSplit: OldState = State during init.
        _script.Version = "";
        _script.Run(AslActionKind.Init);
        string version = _script.Version;
        if (version.Length > 0)
        {
            var match = _script.Source.StatesFor(_state!.ProcessName).FirstOrDefault(s => s.Version == version);
            if (match is not null && match != _state)
            {
                _state = match;
                RefreshValues();
                _script.Current = DataOf(_state);
                _script.Old = _script.Current;
                _events.Add($"switched to the state descriptor for version \"{version}\"");
            }
        }
        _initCompleted = true;
        _events.Add($"init completed (version \"{version}\")");
    }

    private void DoExit()
    {
        _script.Game = null;
        _events.Add("game exited; detached");
        _script.Run(AslActionKind.Exit);
    }

    private void DoUpdate()
    {
        var old = new ExpandoObject();
        foreach (var pair in DataOf(_state!)) ((IDictionary<string, object?>)old).Add(pair);
        _script.Old = old;
        RefreshValues();
        _script.Current = DataOf(_state!);

        if (_script.Run(AslActionKind.Update) is false) return;
        var timer = Timer;
        if (timer.CurrentPhase is TimerPhase.Running or TimerPhase.Paused)
        {
            if (UsesGameTime && !timer.IsGameTimeInitialized)
            {
                _timer.InitializeGameTime();
                _mirror.Commands.Add(new("init-game-time"));
            }
            if (_script.Run(AslActionKind.IsLoading) is { } loading)
            {
                bool paused = (bool)(dynamic)loading;
                if (paused != timer.IsGameTimePaused) _mirror.Commands.Add(new(paused ? "pause-game-time" : "resume-game-time"));
                timer.IsGameTimePaused = paused;
            }
            if (_script.Run(AslActionKind.GameTime) is { } gameTime)
            {
                var value = (TimeSpan)(dynamic)gameTime;
                timer.SetGameTime(value);
                _mirror.Commands.Add(new("set-game-time", value.TotalMilliseconds));
            }
            if (_script.Run(AslActionKind.Reset) is true)
            {
                if (_script.Settings.GetBasicSettingValue("reset")) _timer.Reset();
            }
            else if (_script.Run(AslActionKind.Split) is true)
            {
                if (_script.Settings.GetBasicSettingValue("split")) _timer.Split();
            }
        }
        if (timer.CurrentPhase == TimerPhase.NotRunning && _script.Run(AslActionKind.Start) is true &&
            _script.Settings.GetBasicSettingValue("start"))
            _timer.Start();
    }

    /// <summary>ASLState.RefreshValues: read every descriptor of the current state into its data.</summary>
    private void RefreshValues()
    {
        var data = (IDictionary<string, object?>)DataOf(_state!);
        foreach (var d in _state!.Descriptors) data[d.Identifier] = AslDescriptorReader.Read(_script.Game!, d);
    }

    /// <summary>Current values that changed since the last tick (primitive values only, for diagnostics).</summary>
    private Dictionary<string, string?> Changes()
    {
        var changes = new Dictionary<string, string?>();
        if (_script.Game is null) return changes;
        foreach (var (key, value) in (IDictionary<string, object?>)_script.Current)
        {
            if (value is not (null or string or bool or char or IConvertible or IntPtr)) continue;
            string? text = value is IntPtr p ? $"0x{(long)p:X}" : value?.ToString();
            if (!_lastValues.TryGetValue(key, out var last) || last != text)
            {
                _lastValues[key] = text;
                changes[key] = text;
            }
        }
        return changes;
    }
}

/// <summary>Reads one state descriptor as LiveSplit's ASLState.GetValue does (DeepPointer; failures give default/null).</summary>
internal static class AslDescriptorReader
{
    internal static object? Read(GameProcess game, AslStateDescriptor d)
    {
        var pointer = d.Module.Length == 0
            ? new LiveSplit.ComponentUtil.DeepPointer(d.BaseOffset, d.Offsets.ToArray())
            : new LiveSplit.ComponentUtil.DeepPointer(d.Module, d.BaseOffset, d.Offsets.ToArray());
        return d.Type.Kind switch
        {
            AslValueKind.Int => pointer.Deref<int>(game),
            AslValueKind.UInt => pointer.Deref<uint>(game),
            AslValueKind.Long => pointer.Deref<long>(game),
            AslValueKind.ULong => pointer.Deref<ulong>(game),
            AslValueKind.Float => pointer.Deref<float>(game),
            AslValueKind.Double => pointer.Deref<double>(game),
            AslValueKind.Byte => pointer.Deref<byte>(game),
            AslValueKind.SByte => pointer.Deref<sbyte>(game),
            AslValueKind.Short => pointer.Deref<short>(game),
            AslValueKind.UShort => pointer.Deref<ushort>(game),
            AslValueKind.Bool => pointer.Deref<bool>(game),
            AslValueKind.String => pointer.DerefString(game, d.Type.Length),
            AslValueKind.ByteArray => pointer.DerefBytes(game, d.Type.Length),
            _ => throw new ArgumentException($"The provided type, '{d.TypeName}', is not supported"),
        };
    }
}
