using LinuxSplit.Integration;
using LinuxSplit.Layout;
using LinuxSplit.Timing;

namespace LinuxSplit.Desktop;

public sealed partial class AppController : ITimerHost
{
    private GlobalHotkeyService? _globalHotkeys;
    private RunStatistics? _statistics;
    private LiveSplitServer? _liveSplitServer;
    private IntegrationServer? _integrationServer;

    /// <summary>Persistent daily statistics, counted from the engine's events.</summary>
    public RunStatistics Statistics => _statistics ??= new RunStatistics(Path.Combine(Store.Root, "run-statistics.json"), () => Settings.Statistics);

    public LiveSplitServer LiveSplitServer => _liveSplitServer ??= new LiveSplitServer(this, () => Settings.LiveSplitServer, AddLog);
    public IntegrationServer IntegrationServer => _integrationServer ??= new IntegrationServer(this, () => Settings.Integration, AddLog);

    // ---- ITimerHost: the one engine, commands as Remote through its normal pipeline ----
    TimerDisplayState ITimerHost.State() => Engine.Snapshot();
    double ITimerHost.NowMs => Engine.Clock.Now.TotalMilliseconds;
    CommandResult ITimerHost.Execute(TimerCommand command, TimeSpan? value, TimingMethod? method) =>
        Engine.Execute(command, CommandSource.Remote, value: value, method: method);
    StatisticsSnapshot? ITimerHost.Statistics() => Settings.Statistics.Enabled ? Statistics.Snapshot(Engine.Run.GameName, Engine.Run.CategoryName) : null;
    public event Action<TimerEvent>? TimerEvent;

    /// <summary>Starts or stops the LiveSplit Server per settings (a control token is created on first use).</summary>
    public void ApplyLiveSplitServer()
    {
        var s = Settings.LiveSplitServer;
        if (s.Enabled && s.ControlToken.Length == 0) { s.ControlToken = Access.NewToken(); SaveSettings(); }
        if (s.Enabled) LiveSplitServer.Start(); else _liveSplitServer?.Stop();
    }

    /// <summary>Starts or stops the integration API per settings (tokens are created on first use).</summary>
    public void ApplyIntegrationServer()
    {
        var s = Settings.Integration;
        if (s.Enabled && (s.ControlToken.Length == 0 || s.ReadToken.Length == 0))
        {
            if (s.ControlToken.Length == 0) s.ControlToken = Access.NewToken();
            if (s.ReadToken.Length == 0) s.ReadToken = Access.NewToken();
            SaveSettings();
        }
        if (s.Enabled) IntegrationServer.Start(); else _integrationServer?.Stop();
    }

    /// <summary>System-wide hotkeys (Phase 13); off unless enabled in Settings → Hotkeys.</summary>
    public GlobalHotkeyService GlobalHotkeys => _globalHotkeys ??= new GlobalHotkeyService(() => Settings.GlobalHotkeys, () => GlobalHotkeyBackendFactory(),
        action => RunHotkeyAction(action), AddLog); // the factory is read at each apply (tests replace it)

    /// <summary>Creates the platform backend (tests replace it).</summary>
    public Func<IGlobalHotkeyBackend?> GlobalHotkeyBackendFactory { get; set; } = GlobalHotkeyBackends.Create;

    /// <summary>Set by Toggle Always On Top for this session (null = the layout's or Settings' choice).</summary>
    public bool? TopmostOverride { get; private set; }

    /// <summary>Whether the timer window stays on top: the toggle, else the layout's choice, else Settings.</summary>
    public bool EffectiveTopmost => TopmostOverride ?? AppliedLayout.AlwaysOnTop switch
    {
        LinuxSplit.Layout.WindowTopmost.Always => true,
        LinuxSplit.Layout.WindowTopmost.Never => false,
        _ => Settings.Window.AlwaysOnTop,
    };

    private void StartIntegrations()
    {
        Engine.EventRaised += e =>
        {
            var run = Engine.Run;
            Statistics.Record(e, run.GameName, run.CategoryName, [.. run.Segments.Select(x => x.Name)]);
            TimerEvent?.Invoke(e);
        };
        if (Settings.GlobalHotkeys.Enabled) _ = GlobalHotkeys.ApplyAsync();
        if (Settings.LiveSplitServer.Enabled) ApplyLiveSplitServer();
        if (Settings.Integration.Enabled) ApplyIntegrationServer();
    }

    private void StopIntegrations()
    {
        _globalHotkeys?.Dispose();
        _liveSplitServer?.Dispose();
        _integrationServer?.Dispose();
    }

    /// <summary>
    /// Runs a hotkey action (in-window or global). Timer actions go through the engine's command pipeline as manual
    /// commands; the rest change display or hotkey state.
    /// </summary>
    public void RunHotkeyAction(HotkeyAction action)
    {
        if (RunPracticeHotkey(action)) return; // Practice Mode: the timer hotkeys drive practice, never the official timer
        switch (action)
        {
            case HotkeyAction.SplitOrStart: Execute(TimerCommand.SplitOrStart); break;
            case HotkeyAction.Reset: _ = RequestResetAsync(); break;
            case HotkeyAction.UndoSplit: Execute(TimerCommand.UndoSplit); break;
            case HotkeyAction.SkipSplit: Execute(TimerCommand.SkipSplit); break;
            case HotkeyAction.TogglePause: Execute(TimerCommand.TogglePause); break;
            case HotkeyAction.PreviousComparison: Execute(TimerCommand.SwitchComparisonPrevious); break;
            case HotkeyAction.NextComparison: Execute(TimerCommand.SwitchComparisonNext); break;
            case HotkeyAction.ToggleTimingMethod: ToggleTimingMethod(); break;
            case HotkeyAction.ToggleAlwaysOnTop:
                TopmostOverride = !EffectiveTopmost;
                AddLog($"always on top {(TopmostOverride.Value ? "on" : "off")} (until restart)");
                Notify();
                break;
            case HotkeyAction.CounterIncrement or HotkeyAction.CounterDecrement or HotkeyAction.CounterReset:
                ChangeCounters(action);
                break;
            case HotkeyAction.SwitchSplits or HotkeyAction.OpenGameLibrary or HotkeyAction.OpenRunHistory or HotkeyAction.OpenRunAnalytics or HotkeyAction.PracticeStart:
                WindowRequested?.Invoke(action); // the timer window opens it (on its thread)
                break;
            case HotkeyAction.ToggleGlobalHotkeys:
                Settings.GlobalHotkeys.Active = !Settings.GlobalHotkeys.Active;
                SaveSettings();
                AddLog($"global hotkeys {(Settings.GlobalHotkeys.Active ? "active" : "paused (only Toggle Global Hotkeys works)")}");
                Notify();
                break;
        }
    }

    /// <summary>Raised (on any thread) for hotkeys that open a window; the timer window handles it.</summary>
    public event Action<HotkeyAction>? WindowRequested;

    /// <summary>Global hotkeys are enabled and not paused by Toggle Global Hotkeys (shown by the Hotkey Indicator).</summary>
    public bool GlobalHotkeysActive => Settings.GlobalHotkeys is { Enabled: true, Active: true };

    private readonly List<int> _counterValues = [];

    private void ResetCounters()
    {
        lock (_counterValues) _counterValues.Clear();
    }

    /// <summary>
    /// Values of the active layout's Counter components, in layout order. They start at the initial values and start
    /// again when another layout is loaded; editing the layout keeps them (new counters start at their initial value).
    /// </summary>
    public IReadOnlyList<int> CounterValues
    {
        get
        {
            lock (_counterValues)
            {
                var counters = AppliedLayout.Components.OfType<CounterComponent>().ToList();
                if (_counterValues.Count > counters.Count) _counterValues.RemoveRange(counters.Count, _counterValues.Count - counters.Count);
                for (int k = _counterValues.Count; k < counters.Count; k++) _counterValues.Add(counters[k].InitialValue);
                return [.. _counterValues];
            }
        }
    }

    /// <summary>The Counter hotkeys: every enabled counter that responds to them changes by its increment (clamped like LiveSplit's).</summary>
    public void ChangeCounters(HotkeyAction action)
    {
        _ = CounterValues; // in step with the layout
        var counters = AppliedLayout.Components.OfType<CounterComponent>().ToList();
        lock (_counterValues)
        {
            for (int k = 0; k < counters.Count && k < _counterValues.Count; k++)
            {
                var c = counters[k];
                if (!c.Enabled || !c.UseHotkeys) continue;
                long value = action switch
                {
                    HotkeyAction.CounterIncrement => (long)_counterValues[k] + c.Increment,
                    HotkeyAction.CounterDecrement => (long)_counterValues[k] - c.Increment,
                    _ => c.InitialValue,
                };
                _counterValues[k] = (int)Math.Clamp(value, int.MinValue, int.MaxValue);
            }
        }
        Notify();
    }
}
