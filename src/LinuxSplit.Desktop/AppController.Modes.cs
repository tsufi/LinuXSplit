using LinuxSplit.Configuration;
using LinuxSplit.Timing;
using R = LinuxSplit.Configuration.AutosplitterModeResolver;

namespace LinuxSplit.Desktop;

/// <summary>Which overrides a mode change writes.</summary>
public enum ModeScope { Default, Game, GameAndCategory }

/// <summary>
/// Autosplitter Mode Manager (Phase 6): resolves the mode for the current game/category, runs at most one engine,
/// releases the previous engine completely when switching, and never switches during an active run (the switch waits
/// for the reset). Manual timer commands always work.
/// </summary>
public sealed partial class AppController
{
    private readonly object _modeLock = new();
    /// <summary>Mode transitions run one at a time, in order (resolve + stop + start), so an older one cannot finish last.</summary>
    private readonly SemaphoreSlim _modeGate = new(1, 1);
    private ModeDecision? _decision;
    private ModeDecision? _pendingDecision;
    private string? _modeNote;
    private readonly HashSet<string> _offeredNoAutosplitter = [];
    private (DateTime Stamp, IReadOnlyList<AutosplitterEntry> Entries)? _databaseCache;

    /// <summary>Raised (on a worker thread) when Automatic/ASL/WASM finds nothing runnable for a game/category; once per session each.</summary>
    public event Action<ModeDecision>? NoCompatibleAutosplitter;

    public ModeDecision? CurrentModeDecision { get { lock (_modeLock) return _decision; } }
    public ModeDecision? PendingModeDecision { get { lock (_modeLock) return _pendingDecision; } }

    /// <summary>The isolated host process of the running autosplitter (tests check that switching ends it).</summary>
    internal int? AutosplitterHostPid => CurrentSession?.Client.ProcessId;

    /// <summary>The engine running now (None for manual mode or when nothing runs).</summary>
    public AutosplitterEngine ActiveEngine =>
        CurrentSession is { } s ? (s.IsWasm ? AutosplitterEngine.Wasm : AutosplitterEngine.Asl)
        : Engine.ActiveAutoSplitter == CommandSource.Visual ? AutosplitterEngine.Visual : AutosplitterEngine.None;

    /// <summary>Pre-Phase-6 settings had one global autosplitter: it becomes the rule for the run's game (once).</summary>
    private void MigrateModes()
    {
        if (Settings.Modes.Version < 2)
        {
            Settings.AutosplitterEnabled = true; // was turned off by Stop, which now only stops until the next change
            Settings.Modes.Version = 2;
            SaveSettings();
        }
        if (Settings.Modes.Migrated) return;
        string game = Settings.Run.Game.Trim();
        if (Settings.AutosplitterPath.Length > 0 && game.Length > 0 && R.RuleFor(Settings.Modes, game, "") is null &&
            R.EngineOf(Settings.AutosplitterPath) is var engine and not AutosplitterEngine.None)
            R.SetRule(Settings.Modes, game, "", engine == AutosplitterEngine.Wasm ? AutosplitterMode.Wasm : AutosplitterMode.Asl, Settings.AutosplitterPath);
        Settings.Modes.Migrated = true;
        SaveSettings();
    }

    /// <summary>Autosplitters that could serve the game: the file chosen for it, installed ones, database entries (cached only).</summary>
    public List<AutosplitterCandidate> FindCandidates(string game, string category)
    {
        var list = new List<AutosplitterCandidate>();
        if (R.RuleFor(Settings.Modes, game, category) is { AutosplitterPath.Length: > 0 } rule && File.Exists(rule.AutosplitterPath))
            list.Add(new(rule.AutosplitterPath, R.EngineOf(rule.AutosplitterPath), "chosen for this game", true));
        if (game.Trim().Length == 0 && File.Exists(Settings.AutosplitterPath))
            list.Add(new(Settings.AutosplitterPath, R.EngineOf(Settings.AutosplitterPath), "last used; the splits have no game name", true));
        var installed = Autosplitters.List();
        foreach (var a in installed.Where(a => a.Games.Any(g => R.SameGame(g, game))))
            if (Autosplitters.ScriptPath(a) is { } path && File.Exists(path) && list.All(c => c.Path != path))
                list.Add(new(path, R.EngineOf(path), $"installed from {a.Source}{(a.Approved ? "" : ", needs approval")}", true, a.Id));
        foreach (var e in CachedDatabase().Where(e => e.IsInstallable && e.Games.Any(g => R.SameGame(g, game))))
            if (installed.All(a => a.Id != e.Id))
                list.Add(new(e.Urls.FirstOrDefault() ?? "", e.IsWasm ? AutosplitterEngine.Wasm : AutosplitterEngine.Asl, "LiveSplit database", false, e.Id));
        return list;
    }

    /// <summary>The cached LiveSplit database (never downloads here).</summary>
    private IReadOnlyList<AutosplitterEntry> CachedDatabase()
    {
        string path = Autosplitters.DatabaseCachePath;
        if (!File.Exists(path)) return [];
        var stamp = File.GetLastWriteTimeUtc(path);
        if (_databaseCache is { } c && c.Stamp == stamp) return c.Entries;
        try
        {
            var entries = AutosplitterDatabase.Parse(path);
            _databaseCache = (stamp, entries);
            return entries;
        }
        catch (Exception ex) when (ex is IOException or LinuxSplit.Layout.LayoutFormatException or System.Xml.XmlException) { return []; }
    }

    public ModeDecision ResolveMode() =>
        R.Resolve(Settings.Modes, Settings.Run.Game, Settings.Run.Category, FindCandidates(Settings.Run.Game, Settings.Run.Category));

    /// <summary>
    /// Applies the mode for the current game/category. During an active run a different engine is not started:
    /// the decision waits until the run is reset (timer state and history are untouched).
    /// </summary>
    public async Task<ModeDecision> ApplyModeAsync(string trigger, bool offerDialog = true)
    {
        await _modeGate.WaitAsync();
        try { return await ApplyModeLockedAsync(trigger, offerDialog); }
        finally { _modeGate.Release(); }
    }

    private async Task<ModeDecision> ApplyModeLockedAsync(string trigger, bool offerDialog)
    {
        var d = ResolveMode();
        string? currentPath = CurrentSession is not null ? Settings.AutosplitterPath : null;
        bool same = d.Engine == ActiveEngine && (d.Engine is not (AutosplitterEngine.Asl or AutosplitterEngine.Wasm) || d.Candidate?.Path == currentPath)
            // A different visual autosplitter is a switch too (it waits for the reset during a run).
            && (d.Engine != AutosplitterEngine.Visual || LiveVisual is not { } live || live.Profile.Id == SelectVisualProfile()?.Id);
        if (!same && Engine.Phase != RunPhase.NotRunning)
        {
            lock (_modeLock) _pendingDecision = d;
            AddLog($"mode: {R.Describe(d.Requested)} → {d.Engine} waits until the run is reset (engines never switch during a run)");
            Notify();
            return d;
        }
        lock (_modeLock)
        {
            _pendingDecision = null;
            _decision = d;
            _modeNote = null;
        }
        switch (d.Engine)
        {
            case AutosplitterEngine.None or AutosplitterEngine.Visual:
                if (CurrentSession is not null) await Task.Run(StopAutosplitter);
                if (d.Engine == AutosplitterEngine.None) StopVisual("manual mode");
                Engine.ActiveAutoSplitter = d.Engine == AutosplitterEngine.Visual ? CommandSource.Visual : null;
                if (d.Engine == AutosplitterEngine.Visual) await Task.Run(StartVisualForMode); // ASL/WASM are already stopped
                break;
            default:
                string path = d.Candidate!.Path;
                if (same && CurrentSession is not null)
                {
                    Engine.ActiveAutoSplitter = CurrentSession.IsWasm ? CommandSource.Wasm : CommandSource.Asl; // (re)open the slot, e.g. after a reset
                    break;
                }
                if (CurrentSession is not null) await Task.Run(StopAutosplitter);
                StopVisual("another engine selected"); // no capture or recognition while ASL/WASM is active
                // Nothing from a previous mode stays active (e.g. the Visual slot) unless this engine really starts.
                Engine.ActiveAutoSplitter = null;
                if (!Settings.AutosplitterEnabled)
                    lock (_modeLock) _modeNote = "Automatic starting is off: start it in the Autosplitter window or turn it on in Autosplitter Mode.";
                else if (TrustState(path) is { FromDatabase: true, Approved: false })
                    lock (_modeLock) _modeNote = $"{Path.GetFileName(path)} needs your approval: open the Autosplitter window and press Load & Start.";
                else if (await StartAutosplitterAsync(path, path == Settings.AutosplitterPath ? Settings.AutosplitterBaseDir : null, remember: false) is { } error)
                    lock (_modeLock) _modeNote = error;
                break;
        }
        AddLog($"mode ({trigger}): {R.Describe(d.Requested)} ({d.RequestedBy}) → {(d.Engine == AutosplitterEngine.None ? "no autosplitter" : d.Engine.ToString())}; {d.Reason}");
        string key = R.Normalize(Settings.Run.Game) + "\n" + R.Normalize(Settings.Run.Category);
        bool offer;
        lock (_modeLock) offer = d.NoCompatible && offerDialog && _offeredNoAutosplitter.Add(key);
        if (offer) NoCompatibleAutosplitter?.Invoke(d);
        Notify();
        return d;
    }

    /// <summary>Sets (or, with null, removes) the mode for a scope, saves it and applies it.</summary>
    public Task<ModeDecision> SetModeAsync(AutosplitterMode? mode, ModeScope scope)
    {
        lock (_saveLock)
        {
            string game = Settings.Run.Game, category = Settings.Run.Category;
            bool specific = scope == ModeScope.GameAndCategory;
            if (scope == ModeScope.Default) Settings.Modes.Default = mode ?? AutosplitterMode.Automatic;
            else if (mode is null) R.RemoveRule(Settings.Modes, game, category, specific);
            else
            {
                // Keep a file chosen for this scope when only the mode changes.
                var existing = R.ExactRule(Settings.Modes, game, category, specific);
                R.SetRule(Settings.Modes, game, category, mode.Value, existing?.AutosplitterPath ?? "", specific).VisualProfileId = existing?.VisualProfileId ?? "";
            }
            Store.SaveSettings(Settings);
        }
        return ApplyModeAsync("mode changed", offerDialog: false);
    }

    /// <summary>Uses an autosplitter file for the current game (import from the no-autosplitter dialog).</summary>
    public Task<ModeDecision> UseAutosplitterForGameAsync(string path, bool categoryOnly = false)
    {
        var engine = R.EngineOf(path);
        lock (_saveLock)
        {
            R.SetRule(Settings.Modes, Settings.Run.Game, Settings.Run.Category,
                engine == AutosplitterEngine.Wasm ? AutosplitterMode.Wasm : AutosplitterMode.Asl, Path.GetFullPath(path), categoryOnly);
            Settings.AutosplitterEnabled = true;
            Store.SaveSettings(Settings);
        }
        return ApplyModeAsync("autosplitter chosen", offerDialog: false);
    }

    /// <summary>Records an autosplitter the user started explicitly as the choice for the current game.</summary>
    private void RememberStarted(string path)
    {
        if (Settings.Run.Game.Trim().Length == 0) return;
        var engine = R.EngineOf(path);
        lock (_saveLock)
        {
            // Replaces whichever rule applies now (category or game), so the explicit choice takes effect.
            bool specific = R.RuleFor(Settings.Modes, Settings.Run.Game, Settings.Run.Category)?.ForCategory == true;
            R.SetRule(Settings.Modes, Settings.Run.Game, Settings.Run.Category,
                engine == AutosplitterEngine.Wasm ? AutosplitterMode.Wasm : AutosplitterMode.Asl, Path.GetFullPath(path), specific);
            Store.SaveSettings(Settings);
        }
        lock (_modeLock)
        {
            _pendingDecision = null;
            _modeNote = null;
        }
        var d = ResolveMode();
        lock (_modeLock) _decision = d;
    }

    /// <summary>Restarts the running autosplitter (re-attach, reload the file), or applies the mode if none runs.</summary>
    public async Task ReloadAutosplitterAsync()
    {
        if (CurrentSession is not null && Settings.AutosplitterPath.Length > 0)
        {
            await _modeGate.WaitAsync();
            try { await StartAutosplitterAsync(Settings.AutosplitterPath, Settings.AutosplitterBaseDir, remember: false); }
            finally { _modeGate.Release(); }
        }
        else await ApplyModeAsync("reload", offerDialog: false);
    }

    /// <summary>A pending switch is applied once the run has been reset.</summary>
    private void OnResetForModes()
    {
        if (PendingModeDecision is null) return;
        // The old engine must not start the next run before the switch applies (that would postpone it again):
        // automatic commands are refused from the reset until the transition sets the new engine's slot.
        Engine.ActiveAutoSplitter = null;
        _ = Task.Run(() => ApplyModeAsync("run reset"));
    }

    /// <summary>Status for the Mode window: requested mode, engine, autosplitter, connection, pending switch, resources.</summary>
    public string ModeStatus()
    {
        ModeDecision? d, pending;
        string? note;
        lock (_modeLock) { d = _decision; pending = _pendingDecision; note = _modeNote; }
        d ??= ResolveMode();
        var a = Autosplitter;
        var engine = ActiveEngine;
        var lines = new List<string>
        {
            $"Game: {(Settings.Run.Game.Length > 0 ? Settings.Run.Game : "(none)")} — {(Settings.Run.Category.Length > 0 ? Settings.Run.Category : "(no category)")}",
            $"Mode: {R.Describe(d.Requested)} (from the {d.RequestedBy} setting)",
            "Engine: " + engine switch
            {
                AutosplitterEngine.Asl or AutosplitterEngine.Wasm =>
                    $"{(engine == AutosplitterEngine.Wasm ? "WebAssembly" : "ASL")} — {a?.ScriptName}: " +
                    (a is null ? "starting" : a.Attached ? $"attached to {a.Process} (PID {a.Pid})" : "waiting for the game") +
                    (a?.LastError is { } e ? $"; last error: {e}" : ""),
                AutosplitterEngine.Visual => VisualStatus(),
                _ when d.Engine is AutosplitterEngine.Asl or AutosplitterEngine.Wasm =>
                    $"none — the selected {(d.Engine == AutosplitterEngine.Wasm ? "WebAssembly" : "ASL")} autosplitter is not running" + (note is null ? "" : " (see below)"),
                _ => "none — manual timing",
            },
            d.Reason,
        };
        if (note is not null) lines.Add(note);
        if (pending is not null) lines.Add($"Pending: switch to {(pending.Engine == AutosplitterEngine.None ? "manual timing" : pending.Engine.ToString())} after the run is reset.");
        lines.Add("Resources: " + engine switch
        {
            AutosplitterEngine.Asl or AutosplitterEngine.Wasm => "one isolated autosplitter host (memory reading only); no capture, OCR or image recognition.",
            AutosplitterEngine.Visual => LiveVisual is null ? "no capture, OCR or memory polling is running." : "one capture source and the recognition loop (no memory access).",
            _ => "no autosplitter host, memory polling or capture is running.",
        });
        lines.Add("Manual hotkeys and menu commands always work.");
        return string.Join("\n", lines);
    }
}
