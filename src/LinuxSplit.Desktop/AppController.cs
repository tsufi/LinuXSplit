using LinuxSplit.Asl;
using LinuxSplit.Configuration;
using LinuxSplit.Layout;
using LinuxSplit.Timing;
using R = LinuxSplit.Configuration.AutosplitterModeResolver;

namespace LinuxSplit.Desktop;

/// <summary>
/// Application state shared by all windows. It owns the one authoritative <see cref="TimerEngine"/>, the optional
/// ASL autosplitter (<see cref="AslSession"/>, ticking on a background thread), the settings, and the active layout.
/// UI code only calls these methods and redraws from <see cref="TimerEngine.Snapshot"/>; it never computes times.
/// </summary>
public sealed partial class AppController : IDisposable
{
    private readonly object _aslLock = new();
    private readonly object _saveLock = new(); // settings/run changes and saves can come from UI, ASL and pool threads
    // recovery.lss writes (copy, then write) in order; separate from _saveLock, as a large history takes seconds to
    // write and settings saves (a comparison switch) must not wait for that.
    private readonly object _recoveryFileLock = new();
    // One splits-file write at a time (a manual save and an automatic save can overlap; large files take seconds).
    private readonly SemaphoreSlim _splitsWriteGate = new(1, 1);
    private readonly LinkedList<string> _log = new();
    private AslSession? _session;
    private CancellationTokenSource? _aslStop;
    private Task? _aslTask;

    /// <summary>Background image files in use, watched for changes (Stage G.4).</summary>
    public ImageFileWatcher ImageFiles { get; } = new();

    public AppController(ConfigStore store, AutosplitterStore? autosplitters = null, string? visualRoot = null)
    {
        Store = store;
        ImageFiles.Changed += _ =>
        {
            LayoutView.ForgetImages(); // the timer window reads the files again; browser addresses carry the new version
            Notify();
        };
        LayoutView.ImageUsed = ImageFiles.Track;
        VisualRoot = visualRoot ?? LinuxSplit.Visual.VisualProfileStore.DefaultRoot();
        Autosplitters = autosplitters ?? AutosplitterStore.CreateDefault();
        IsFirstRun = !File.Exists(store.SettingsPath);
        AddLog("started: " + AppInfo.Describe() + (IsFirstRun ? " (new configuration)" : ""));
        Settings = store.LoadSettings();
        Engine = new TimerEngine(LoadInitialRun());
        // A library entry opened unchanged: its upkeep state and the comparisons cached for it (no pass over its history).
        if (_initialLibraryState is { } stored) Engine.AdoptStoredState(stored.Run, stored.Maintained, stored.Cache);
        _initialLibraryState = null;
        _startupBackup = Task.Run(AutomaticLibraryBackup); // experimental library only; at most once a day, off the startup path
        // Sound Effects: the only subscriber that plays sounds, with the applied layout (not an unsaved editor preview).
        Sounds = new SoundEffects(new ProcessSoundOutput(AddLog) { Device = Settings.Sound.OutputDevice }, () => _appliedLayout, () => Engine.Run.Segments.Count, AddLog);
        Engine.EventRaised += Sounds.OnTimerEvent;
        Engine.CalculationsReady += Notify; // background comparisons of library splits: displays redraw
        Engine.EventRaised += e =>
        {
            // Manual section toggles last until the run moves; then automatic expansion takes over again.
            if (e.Kind is TimerEventKind.Start or TimerEventKind.Split or TimerEventKind.UndoSplit or TimerEventKind.SkipSplit or TimerEventKind.Reset)
                lock (_toggled) _toggled.Clear();
            if (e.Kind == TimerEventKind.Start && ManualGameTime is not null)
            {
                // LiveSplit's Manual Game Time: game time does not run; it starts at 0 and changes only by entries.
                Engine.Execute(TimerCommand.InitializeGameTime);
                Engine.Execute(TimerCommand.PauseGameTime);
                Engine.Execute(TimerCommand.SetGameTime, value: TimeSpan.Zero);
            }
            OnComparisonEvent(e);
            if (e.Kind == TimerEventKind.Reset)
            {
                lock (_toggled) _toggled.Clear();
                UnsavedChanges = true;
                ScheduleRecoverySave(); // off the timer's thread: large histories take a while to write
                AutoSaveAfterReset();
                OnResetForModes();
            }
        };
        if (Enum.TryParse(Settings.TimingMethod, out TimingMethod method))
            Engine.Execute(TimerCommand.SetTimingMethod, method: method);
        ApplyComparisonSettings();
        Layout = LoadSelectedLayout();
        MigrateModes();
        if (Settings.Web.Enabled) StartWebServer(); // remembered; errors (port in use) are logged and shown in Web Displays
        StartIntegrations();
    }

    public ConfigStore Store { get; }
    /// <summary>True when this configuration is new (no settings file existed): the Getting Started window opens.</summary>
    public bool IsFirstRun { get; }
    /// <summary>Database-installed autosplitters (managed storage, approvals).</summary>
    public AutosplitterStore Autosplitters { get; }

    /// <summary>
    /// Whether a script may run: scripts the user picked themselves are their choice; scripts installed from the
    /// database must be explicitly approved (exact content) first.
    /// </summary>
    public (bool FromDatabase, bool Approved, InstalledAutosplitter? Installed) TrustState(string scriptPath)
    {
        string full = Path.GetFullPath(scriptPath);
        if (!full.StartsWith(Path.GetFullPath(Autosplitters.Root) + Path.DirectorySeparatorChar, StringComparison.Ordinal)) return (false, true, null);
        var installed = Autosplitters.List().FirstOrDefault(a => Autosplitters.ScriptPath(a) is { } p && Path.GetFullPath(p) == full)
                        ?? Autosplitters.List().FirstOrDefault(a => full.Contains(Path.DirectorySeparatorChar + a.Id + Path.DirectorySeparatorChar));
        bool approved = installed is not null && installed.Approved &&
                        Autosplitters.ScriptPath(installed) is { } current && Path.GetFullPath(current) == full;
        return (true, approved, installed);
    }

    public string LayoutAssetsDir => Path.Combine(Store.Root, "layout-assets");

    private object?[] _iconSources = [];
    private LayoutIcons? _icons;

    /// <summary>
    /// Game and segment icons of the current run as image files (extracted once into the icon cache). Rebuilt only when
    /// an icon changes (compared by reference, so this is cheap enough for every frame).
    /// </summary>
    public LayoutIcons? Icons
    {
        get
        {
            try
            {
                var run = Engine.Run;
                var sources = new object?[run.Segments.Count + 1];
                sources[0] = run.GameIcon;
                for (int i = 0; i < run.Segments.Count; i++) sources[i + 1] = run.Segments[i].Icon;
                lock (_iconSources)
                {
                    if (_icons is not null && sources.Length == _iconSources.Length && sources.Zip(_iconSources).All(p => ReferenceEquals(p.First, p.Second))) return _icons;
                    _iconSources = sources;
                    _icons = IconCache.For(run, Path.Combine(Store.Root, "cache", "icons"));
                    if (_icons.Game is null && !_icons.AnySegment) _icons = new LayoutIcons(null, []);
                    return _icons;
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException) { return _icons; } // splits edited meanwhile
        }
    }

    private string UniqueLayoutName(string name)
    {
        if (!ConfigStore.IsValidName(name)) name = "Imported layout";
        var existing = Store.ListLayouts();
        string candidate = name;
        for (int i = 2; existing.Contains(candidate); i++) candidate = $"{name} ({i})";
        return candidate;
    }

    /// <summary>
    /// Imports a layout file as a new profile and switches to it: LiveSplit .lsl (converted, with an import report) or
    /// a LinuXSplit .json layout. Existing profiles are never overwritten (a unique name is chosen).
    /// </summary>
    public (string? Error, ImportReport? Report, string? Name) ImportLayoutFile(string path)
    {
        try
        {
            string full = Path.GetFullPath(path);
            LayoutDocument doc;
            ImportReport? report = null;
            if (full.EndsWith(".lsl", StringComparison.OrdinalIgnoreCase))
                (doc, report) = LslFile.Import(full, LayoutAssetsDir);
            else
            {
                if (new FileInfo(full).Length > 1 << 20) return ("The layout file is too large.", null, null);
                doc = LayoutDocument.FromJson(File.ReadAllText(full));
            }
            doc.Name = UniqueLayoutName(Path.GetFileNameWithoutExtension(full).Replace(".layout", ""));
            Store.SaveLayout(doc, backup: false);
            lock (_saveLock) AppSettings.Remember(Settings.RecentLayoutFiles, full);
            UseLayout(doc.Name);
            AddLog($"imported layout {full} as '{doc.Name}'");
            return (null, report, doc.Name);
        }
        catch (Exception ex) when (ex is LayoutFormatException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            return (ex.Message, null, null);
        }
    }

    /// <summary>Exports the current layout to .lsl (LiveSplit, with listed limitations) or .json (LinuXSplit, lossless).</summary>
    public (string? Error, IReadOnlyList<string> Limitations) ExportLayout(string path)
    {
        try
        {
            if (path.EndsWith(".lsl", StringComparison.OrdinalIgnoreCase))
            {
                var (xml, limits) = LslFile.Export(AppliedLayout); // never a live editor preview
                ConfigStore.WriteAtomic(path, xml);
                return (null, limits);
            }
            ConfigStore.WriteAtomic(path, Layout.ToJson());
            lock (_saveLock) AppSettings.Remember(Settings.RecentLayoutFiles, Path.GetFullPath(path));
            SaveSettings();
            return (null, []);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (ex.Message, []);
        }
    }
    public AppSettings Settings { get; private set; }
    public TimerEngine Engine { get; }
    public LayoutDocument Layout
    {
        get => _layout;
        private set
        {
            if (_layout is not null && _layout.Name != value.Name) ResetCounters(); // another layout: its counters start again
            _layout = value;
            _appliedLayout = value;
        }
    }
    private LayoutDocument _layout = null!;
    private LayoutDocument? _appliedLayout; // the layout last loaded or saved; the editor's previews do not change it

    /// <summary>
    /// The applied (loaded or saved) layout. Browser displays, counters, sounds, window behaviour and saving use it, so
    /// unsaved Layout Editor changes never leave the editor and the timer window, even with the live timer preview.
    /// </summary>
    public LayoutDocument AppliedLayout => _appliedLayout ?? _layout;

    /// <summary>True while the timer window shows unsaved Layout Editor changes (live timer preview).</summary>
    public bool LayoutPreviewActive => _appliedLayout is not null && !ReferenceEquals(_layout, _appliedLayout);

    /// <summary>Sound Effects of the applied layout, played on timer events (one instance for the app).</summary>
    public SoundEffects Sounds { get; }

    /// <summary>Raised (on any thread) when something other than the timer changed: layout, settings, autosplitter status.</summary>
    public event Action? Changed;
    /// <summary>For tests: handlers subscribed to <see cref="Changed"/> (windows unsubscribe when they close).</summary>
    internal int ChangedSubscribers => Changed?.GetInvocationList().Length ?? 0;

    public AutosplitterInfo? Autosplitter { get; private set; }
    public IReadOnlyList<string> AutosplitterLog { get { lock (_log) return [.. _log]; } }
    private long _logVersion;
    /// <summary>The log lines and a version that changes with every added line or clear.</summary>
    public (IReadOnlyList<string> Lines, long Version) AutosplitterLogSnapshot { get { lock (_log) return ([.. _log], _logVersion); } }
    public void ClearAutosplitterLog() { lock (_log) { _log.Clear(); _logVersion++; } }

    internal void Notify() => Changed?.Invoke();

    public void AddLog(string line)
    {
        lock (_log)
        {
            _log.AddLast($"{DateTime.Now:HH:mm:ss} {line}");
            _logVersion++;
            while (_log.Count > 300) _log.RemoveFirst();
            LogFile.Append(Path.Combine(Store.Root, "logs"), line);
        }
    }

    public CommandResult Execute(TimerCommand command) => Engine.Execute(command);

    public void ToggleTimingMethod() =>
        SetTimingMethod(Engine.TimingMethod == TimingMethod.RealTime ? TimingMethod.GameTime : TimingMethod.RealTime);

    public void SetTimingMethod(TimingMethod method)
    {
        Engine.Execute(TimerCommand.SetTimingMethod, method: method);
        Settings.TimingMethod = method.ToString();
        SaveSettings();
    }

    /// <summary>Chooses the Sound Effects output device (null: the system default) and remembers it.</summary>
    public void SetSoundDevice(AudioDevice? device)
    {
        Settings.Sound.OutputDevice = device?.Id ?? "";
        Settings.Sound.OutputDeviceLabel = device?.Label ?? "";
        if (Sounds.Output is ProcessSoundOutput output) output.Device = Settings.Sound.OutputDevice;
        SaveSettings();
        AddLog($"Sound effects: output device {(device is null ? "System default" : $"\"{device.Label}\" ({device.Id})")}.");
    }

    public void SaveSettings()
    {
        lock (_saveLock) Store.SaveSettings(Settings);
    }

    private readonly HashSet<int> _toggled = [];

    /// <summary>The layout's Manual Game Time component, if any.</summary>
    public ManualGameTimeComponent? ManualGameTime => AppliedLayout.Components.OfType<ManualGameTimeComponent>().FirstOrDefault(c => c.Enabled);

    /// <summary>The time being typed for Manual Game Time.</summary>
    public string ManualGameTimeInput { get; private set; } = "";

    /// <summary>Typing for Manual Game Time: digits, ':' and '.' append; '\b' removes the last character.</summary>
    public bool ManualGameTimeKey(char c)
    {
        if (ManualGameTime is null) return false;
        if (c == '\b') ManualGameTimeInput = ManualGameTimeInput.Length > 0 ? ManualGameTimeInput[..^1] : "";
        else if ((char.IsAsciiDigit(c) || c is ':' or '.' or ',') && ManualGameTimeInput.Length < 16) ManualGameTimeInput += c;
        else return false;
        Notify();
        return true;
    }

    public void ClearManualGameTime()
    {
        ManualGameTimeInput = "";
        Notify();
    }

    /// <summary>
    /// Enter for Manual Game Time: sets game time to the entry (or, with segment times, the previous split's game time
    /// plus the entry) and splits, all through the timer engine. Returns an error message or null.
    /// </summary>
    public string? CommitManualGameTime()
    {
        if (ManualGameTime is not { } component) return "The layout has no Manual Game Time component.";
        string input = ManualGameTimeInput;
        ManualGameTimeInput = "";
        Notify();
        if (!TimeFormat.TryParse(input, out var value)) return $"'{input}' is not a time (use e.g. 83.45 or 1:23.45).";
        if (Engine.Phase != RunPhase.Running) return "The timer is not running.";
        int index = Engine.CurrentSplitIndex;
        TimeSpan previous = TimeSpan.Zero;
        for (int i = index - 1; i >= 0; i--)
            if (Engine.Run.Segments[i].SplitTime.GameTime is { } g) { previous = g; break; }
        Engine.Execute(TimerCommand.InitializeGameTime);
        if (!Engine.IsGameTimePaused) Engine.Execute(TimerCommand.PauseGameTime);
        var before = Engine.CurrentTime.GameTime;
        Engine.Execute(TimerCommand.SetGameTime, value: component.UseSegmentTimes ? previous + value : value);
        var split = Engine.Execute(TimerCommand.Split);
        if (split.WasApplied) return null;
        if (before is { } restore) Engine.Execute(TimerCommand.SetGameTime, value: restore); // no split → no game time change
        return $"Split not applied: {split.Reason}";
    }

    /// <summary>Subplit sections the user expanded/collapsed by clicking (display only; cleared on reset and new splits).</summary>
    public IReadOnlySet<int> ToggledSections { get { lock (_toggled) return _toggled.ToHashSet(); } }

    public void ToggleSection(int section)
    {
        lock (_toggled) { if (!_toggled.Remove(section)) _toggled.Add(section); }
        Notify();
    }

    /// <summary>True when the run changed (reset, edit, new) since it was last saved to a splits file.</summary>
    public bool UnsavedChanges { get; private set; }

    /// <summary>
    /// Chooses the run at startup, never losing data:
    /// <list type="number">
    /// <item>The current splits file, unless recovery.lss is newer (crash or unsaved exit), which then wins.</item>
    /// <item>Otherwise recovery.lss.</item>
    /// <item>Otherwise the legacy run.json, migrated: written to recovery.lss, then renamed run.json.migrated-* only after
    /// that succeeded.</item>
    /// <item>Otherwise new splits from settings.</item>
    /// </list>
    /// </summary>
    private Run LoadInitialRun()
    {
        string current = Settings.CurrentSplitsPath;
        bool hasCurrent = current.Length > 0 && File.Exists(current);
        // Splits in the library (experimental storage): the entry in use, compared with recovery.lss like a file.
        DateTime libraryModified = DateTime.MinValue;
        var libraryRun = hasCurrent ? null : LoadInitialLibraryRun(out libraryModified);
        DateTime? currentTime = hasCurrent ? File.GetLastWriteTimeUtc(current) : libraryRun is not null ? libraryModified : null;
        bool hasRecovery = File.Exists(Store.RecoveryPath);
        if (hasRecovery && (currentTime is null || File.GetLastWriteTimeUtc(Store.RecoveryPath) > currentTime.Value.AddSeconds(1)))
        {
            try
            {
                var (recovered, _) = LssFile.Load(Store.RecoveryPath);
                UnsavedChanges = true;
                AddLog($"restored unsaved splits from {Store.RecoveryPath}");
                return recovered;
            }
            catch (LayoutFormatException ex) { AddLog($"recovery file unreadable ({ex.Message}); ignored"); }
        }
        if (libraryRun is not null) return libraryRun;
        if (hasCurrent)
        {
            try { return LssFile.Load(current).Run; }
            catch (Exception ex) when (ex is LayoutFormatException or IOException) { AddLog($"could not open {current}: {ex.Message}"); }
        }
        if (Store.LoadRun() is { } legacy)
        {
            UnsavedChanges = true;
            try
            {
                LssFile.Save(legacy, Store.RecoveryPath);
                File.Move(Store.RunPath, $"{Store.RunPath}.migrated-{DateTime.UtcNow:yyyyMMdd-HHmmss}");
                AddLog("migrated run.json to recovery.lss (use Save Splits As… to choose a file)");
            }
            catch (IOException ex) { AddLog($"run.json migration postponed ({ex.Message}); run.json is kept"); }
            return legacy;
        }
        var def = Settings.Run;
        var run = Run.Create(def.Game, def.Category, [.. def.Segments]);
        run.Offset = TimeSpan.FromSeconds(def.OffsetSeconds);
        return run;
    }

    /// <summary>Writes recovery.lss (after edits and on exit); the user's files are not touched.</summary>
    public void SaveRun()
    {
        FlushRecoverySave();
        try { lock (_recoveryFileLock) WriteRecovery(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AddLog("could not write the recovery file: " + ex.Message); }
    }

    private readonly object _recoveryGate = new();
    private Task _recoveryTask = Task.CompletedTask;
    private bool _recoveryQueued;

    /// <summary>
    /// Writes recovery.lss in the background (after resets). One worker; requests while a write is queued are merged, and a
    /// request during a write queues one more, so the file always ends with the newest data. The run is copied under the
    /// timer's lock, then serialised and written without holding it.
    /// </summary>
    public void ScheduleRecoverySave()
    {
        lock (_recoveryGate)
        {
            if (_recoveryQueued) return;
            _recoveryQueued = true;
            _recoveryTask = _recoveryTask.ContinueWith(_ =>
            {
                lock (_recoveryGate) _recoveryQueued = false;
                try { lock (_recoveryFileLock) WriteRecovery(); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AddLog("could not write the recovery file: " + ex.Message); }
            }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }
    }

    /// <summary>Waits for a background recovery write (before synchronous saves, at exit, in tests).</summary>
    public void FlushRecoverySave()
    {
        Task pending;
        lock (_recoveryGate) pending = _recoveryTask;
        pending.Wait();
    }

    public enum SaveOutcome { Saved, NeedsPath, NeedsConfirmation, Failed }

    /// <summary>
    /// Saves the run as LiveSplit .lss. A file LinuXSplit did not create is only overwritten with
    /// <paramref name="confirmOverwrite"/>, and every overwritten file is first copied to backups/splits.
    /// The script's remembered autosplitter settings are written into the file.
    /// </summary>
    public (SaveOutcome Outcome, string? Message) SaveSplits(string? path = null, bool confirmOverwrite = false)
    {
        if (SavesToLibrary(path))
        {
            try
            {
                Run expected;
                lock (_saveLock) { ApplyAutosplitterSettingsToRun(); expected = Engine.Run; }
                long libraryVersion = Engine.RunDataVersion;
                _splitsWriteGate.Wait();
                try { Notify(); WriteLibraryEntry(CopyOf(expected)); }
                finally { _splitsWriteGate.Release(); Notify(); }
                FinishLibrarySave(libraryVersion);
                return (SaveOutcome.Saved, null);
            }
            catch (Exception ex) when (IsLibraryError(ex)) { return (SaveOutcome.Failed, ex.Message); }
        }
        string target = path ?? Settings.CurrentSplitsPath;
        if (target.Length == 0) return (SaveOutcome.NeedsPath, null);
        target = Path.GetFullPath(target);
        Run expectedRun;
        try
        {
            lock (_saveLock)
            {
                if (File.Exists(target) && !Settings.ConfirmedSplitsFiles.Contains(target) && !confirmOverwrite)
                    return (SaveOutcome.NeedsConfirmation, $"{target} was not created by LinuXSplit. Overwrite it? A backup copy is made first.");
                ApplyAutosplitterSettingsToRun();
                expectedRun = Engine.Run;
            }
            long version = Engine.RunDataVersion;
            string? backup;
            _splitsWriteGate.Wait();
            try { Notify(); backup = WriteSplitsFile(target, expectedRun); }
            finally { _splitsWriteGate.Release(); Notify(); }
            FinishSave(target, backup, version);
            return (SaveOutcome.Saved, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or LayoutFormatException)
        {
            return (SaveOutcome.Failed, ex.Message);
        }
    }

    /// <summary>
    /// <see cref="SaveSplits"/> without blocking the caller: the run is copied and written on a pool thread (the copy
    /// takes the timer's lock only briefly per segment). Same checks, backup, atomic replacement and file contents.
    /// "Unsaved changes" is cleared only when nothing changed while the file was written.
    /// </summary>
    public async Task<(SaveOutcome Outcome, string? Message)> SaveSplitsAsync(string? path = null, bool confirmOverwrite = false)
    {
        if (SavesToLibrary(path))
        {
            Run expected;
            lock (_saveLock) { ApplyAutosplitterSettingsToRun(); expected = Engine.Run; }
            long libraryVersion = Engine.RunDataVersion;
            await _splitsWriteGate.WaitAsync().ConfigureAwait(false); // no UI thread needed: exit can wait for it
            try
            {
                Notify();
                await Task.Run(() => WriteLibraryEntry(CopyOf(expected))).ConfigureAwait(false);
                FinishLibrarySave(libraryVersion);
                return (SaveOutcome.Saved, null);
            }
            catch (Exception ex) when (IsLibraryError(ex)) { return (SaveOutcome.Failed, ex.Message); }
            finally { _splitsWriteGate.Release(); Notify(); }
        }
        string target = path ?? Settings.CurrentSplitsPath;
        if (target.Length == 0) return (SaveOutcome.NeedsPath, null);
        target = Path.GetFullPath(target);
        Run expectedRun;
        lock (_saveLock)
        {
            if (File.Exists(target) && !Settings.ConfirmedSplitsFiles.Contains(target) && !confirmOverwrite)
                return (SaveOutcome.NeedsConfirmation, $"{target} was not created by LinuXSplit. Overwrite it? A backup copy is made first.");
            ApplyAutosplitterSettingsToRun();
            expectedRun = Engine.Run;
        }
        long version = Engine.RunDataVersion;
        await _splitsWriteGate.WaitAsync().ConfigureAwait(false); // no UI thread needed: exit can wait for it
        try
        {
            Notify();
            string? backup = await Task.Run(() => WriteSplitsFile(target, expectedRun)).ConfigureAwait(false);
            FinishSave(target, backup, version);
            return (SaveOutcome.Saved, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or LayoutFormatException)
        {
            return (SaveOutcome.Failed, ex.Message);
        }
        finally { _splitsWriteGate.Release(); Notify(); }
    }

    /// <summary>The script's remembered autosplitter settings go into the splits file (LiveSplit keeps them there).</summary>
    private void ApplyAutosplitterSettingsToRun()
    {
        string script = Path.GetFileName(Settings.AutosplitterPath);
        if (script.Length > 0 && Settings.AutosplitterSettings.TryGetValue(script, out var values) && values.Count > 0)
            LssFile.SetAutosplitterSettings(Engine.Run, Settings.AutosplitterPath, values); // one string property, as before
    }

    /// <summary>Backs up an existing file, then writes a consistent copy of the run atomically. Thread-safe; returns the backup path.</summary>
    private string? WriteSplitsFile(string target, Run expected)
    {
        var copy = CopyOf(expected); // before the backup: if the splits were switched, nothing is touched
        string? backup = File.Exists(target) ? Store.BackupSplitsFile(target) : null;
        LssFile.Save(copy, target);
        return backup;
    }

    /// <summary>A copy for saving of <paramref name="expected"/>; refused if other splits were opened since the save was requested.</summary>
    private RunCopy CopyOf(Run expected)
    {
        var copy = Engine.CopyRunForSaving();
        if (!ReferenceEquals(copy.Source, expected))
            throw new SplitsSwitchedException("Other splits were opened before this save could run, so nothing was written (the splits it was meant for are no longer open).");
        return copy;
    }

    /// <summary>A save that was not written because the splits in use changed before it ran.</summary>
    public sealed class SplitsSwitchedException(string message) : IOException(message);

    internal SemaphoreSlim SplitsWriteGate => _splitsWriteGate; // tests

    /// <summary>True while splits are being written (the window shows it).</summary>
    public bool Saving => _splitsWriteGate.CurrentCount == 0;

    private void FinishSave(string target, string? backup, long versionBeforeCopy)
    {
        string before = SplitsIdentity;
        lock (_saveLock)
        {
            Settings.CurrentSplitsPath = target;
            Settings.Storage.CurrentEntry = ""; // the splits are now this file (one location at a time)
            if (!Settings.ConfirmedSplitsFiles.Contains(target)) Settings.ConfirmedSplitsFiles.Add(target);
            AppSettings.Remember(Settings.RecentSplits, target);
            Store.SaveSettings(Settings);
            if (Engine.RunDataVersion == versionBeforeCopy) UnsavedChanges = false;
            AddLog($"saved splits to {target}" + (backup is null ? "" : $" (previous version backed up to {backup})"));
        }
        CarryCompanion(before);
        Notify();
    }

    /// <summary>Opens a LiveSplit .lss (timer must be stopped). Its autosplitter settings become the script's remembered settings.</summary>
    public (string? Error, ImportReport? Report) OpenSplits(string path)
    {
        if (Engine.Phase != RunPhase.NotRunning) return ("Reset the timer before opening other splits.", null);
        try
        {
            var full = Path.GetFullPath(path);
            var (run, report) = LssFile.Load(full);
            ReplaceEngineRun(run);
            lock (_toggled) _toggled.Clear();
            lock (_saveLock)
            {
                if (LssFile.AutosplitterSettings(run) is { Settings.Count: > 0 } asl)
                {
                    string script = Path.GetFileName(asl.ScriptPath.Replace('\\', '/'));
                    if (!Settings.AutosplitterSettings.TryGetValue(script, out var saved)) Settings.AutosplitterSettings[script] = saved = [];
                    foreach (var (id, value) in asl.Settings) saved[id] = value;
                }
                Settings.CurrentSplitsPath = full;
                Settings.Storage.CurrentEntry = "";
                Settings.Run = new RunDefinition
                {
                    Game = run.GameName, Category = run.CategoryName, OffsetSeconds = run.Offset.TotalSeconds,
                    Segments = [.. run.Segments.Select(seg => seg.Name)],
                };
                AppSettings.Remember(Settings.RecentSplits, full);
                Store.SaveSettings(Settings);
                UnsavedChanges = false;
            }
            if (Settings.AutoSwitchLayouts) Layout = LoadSelectedLayout();
            AddLog($"opened {full}");
            ApplyProfile();
            Notify();
            _ = ApplyModeAsync("splits opened");
            return (null, report);
        }
        catch (Exception ex) when (ex is LayoutFormatException or IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            return (ex.Message, null);
        }
    }

    /// <summary>Starts new, unsaved splits (timer must be stopped).</summary>
    public string? NewSplits(RunDefinition definition)
    {
        if (Engine.Phase != RunPhase.NotRunning) return "Reset the timer before creating new splits.";
        var run = Run.Create(definition.Game, definition.Category, [.. definition.Segments.DefaultIfEmpty("Split 1")]);
        run.Offset = TimeSpan.FromSeconds(definition.OffsetSeconds);
        ReplaceEngineRun(run);
        lock (_toggled) _toggled.Clear();
        lock (_saveLock)
        {
            Settings.Run = definition;
            Settings.CurrentSplitsPath = "";
            Settings.Storage.CurrentEntry = "";
            Store.SaveSettings(Settings);
            UnsavedChanges = true;
        }
        SaveRun();
        Notify();
        _ = ApplyModeAsync("new splits");
        return null;
    }

    // ---- Run (splits) ----

    /// <summary>Applies a new run definition (only while the timer is not running). Matching segment indices keep their data.</summary>
    public string? UpdateRun(RunDefinition run)
    {
        if (Engine.Phase != RunPhase.NotRunning) return "Reset the timer before editing the splits.";
        if (run.Segments.Count == 0) return "At least one segment is needed.";
        Engine.EditSegments(segments =>
        {
            for (int i = 0; i < run.Segments.Count; i++)
            {
                if (i < segments.Count) segments[i].Name = run.Segments[i];
                else segments.Add(new Segment(run.Segments[i]));
            }
            if (segments.Count > run.Segments.Count) segments.RemoveRange(run.Segments.Count, segments.Count - run.Segments.Count);
        });
        bool gameChanged = !R.SameGame(Settings.Run.Game, run.Game) || R.Normalize(Settings.Run.Category) != R.Normalize(run.Category);
        Engine.Run.GameName = run.Game;
        Engine.Run.CategoryName = run.Category;
        Engine.Run.Offset = TimeSpan.FromSeconds(run.OffsetSeconds);
        Settings.Run = run;
        SaveSettings();
        UnsavedChanges = true;
        SaveRun();
        if (Settings.AutoSwitchLayouts) Layout = LoadSelectedLayout();
        Notify();
        if (gameChanged) _ = ApplyModeAsync("game changed");
        return null;
    }

    /// <summary>
    /// Replaces the run with one from the splits editor (only while the timer is not running). When timing data changed,
    /// the previous run is first written to backups/splits. The splits file itself is only written by Save.
    /// Returns an error message, or null.
    /// </summary>
    public string? ApplyEditedRun(Run run, bool timingChanged)
    {
        if (Engine.Phase != RunPhase.NotRunning) return "The timer is running. Reset it before applying split edits.";
        if (run.Segments.Count == 0) return "At least one segment is needed.";
        string? backup = null;
        if (timingChanged)
        {
            string name = Settings.CurrentSplitsPath.Length > 0 ? Path.GetFileNameWithoutExtension(Settings.CurrentSplitsPath) : "unsaved-splits";
            try { lock (_saveLock) backup = Store.BackupRun(Engine.Run, name + "-before-edit"); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return "Could not back up the current splits, so nothing was changed: " + ex.Message;
            }
        }
        try { ReplaceEngineRun(run); }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException) { return ex.Message; }
        lock (_toggled) _toggled.Clear();
        bool gameChanged = !R.SameGame(Settings.Run.Game, run.GameName) || R.Normalize(Settings.Run.Category) != R.Normalize(run.CategoryName);
        lock (_saveLock)
        {
            Settings.Run = new RunDefinition
            {
                Game = run.GameName, Category = run.CategoryName, OffsetSeconds = run.Offset.TotalSeconds,
                Segments = [.. run.Segments.Select(seg => seg.Name)],
            };
            UnsavedChanges = true;
        }
        SaveSettings();
        SaveRun();
        AddLog("applied split edits" + (backup is null ? "" : $" (previous splits backed up to {backup})"));
        if (Settings.AutoSwitchLayouts && gameChanged) Layout = LoadSelectedLayout();
        Notify();
        if (gameChanged) _ = ApplyModeAsync("game changed");
        return null;
    }

    // ---- Layouts ----

    private LayoutDocument LoadSelectedLayout()
    {
        string name = LayoutSelector.Select(Settings, Settings.Run.Game, Settings.Run.Category);
        try { return Store.LoadLayout(name); }
        catch (Exception ex) when (ex is FileNotFoundException or LayoutFormatException or ArgumentException)
        {
            AddLog($"layout '{name}' could not be loaded ({ex.Message}); using Default");
            return Store.LoadLayout("Default");
        }
    }

    /// <summary>Shows a layout on the timer window without saving it (the editor's live timer preview).</summary>
    public void PreviewLayout(LayoutDocument layout)
    {
        var applied = _appliedLayout;
        Layout = layout;
        _appliedLayout = applied; // a preview is shown, not applied: sounds keep the saved settings
        Notify();
    }

    /// <summary>Ends a live timer preview: the timer window shows the applied layout again.</summary>
    public void EndLayoutPreview()
    {
        if (!LayoutPreviewActive) return;
        var applied = AppliedLayout;
        Layout = applied;
        Notify();
    }

    public void SaveLayout(LayoutDocument layout)
    {
        Store.SaveLayout(layout);
        Layout = layout;
        ImageFiles.ReloadAll(); // also where change notifications do not exist
        Notify();
    }

    /// <summary>Switches the active layout manually.</summary>
    public void UseLayout(string name)
    {
        Layout = Store.LoadLayout(name);
        Settings.ActiveLayout = name;
        SaveSettings();
        ImageFiles.ReloadAll();
        Notify();
    }

    public void ReloadSettings()
    {
        Settings = Store.LoadSettings();
        Layout = LoadSelectedLayout();
        Notify();
    }

    // ---- Autosplitter ----

    public bool AutosplitterRunning { get { lock (_aslLock) return _session is not null; } }

    /// <summary>
    /// Loads and starts an autosplitter in the isolated host, then ticks it on a background thread: an ASL script
    /// (compiled) or a WebAssembly module (.wasm, sandboxed, with its saved settings).
    /// </summary>
    /// <param name="remember">An explicit start by the user becomes the autosplitter for the current game (Mode Manager).</param>
    public async Task<string?> StartAutosplitterAsync(string path, string? baseDir, bool remember = true)
    {
        StopAutosplitter();
        string name = Path.GetFileName(path);
        if (TrustState(path) is { FromDatabase: true, Approved: false })
        {
            AddLog($"{name} is an unverified download; approve it before running it");
            return "This autosplitter was downloaded from the database and has not been approved yet.";
        }
        Autosplitter = new AutosplitterInfo(name, false, null, null, null, "starting…");
        Notify();
        var session = new AslSession(Engine, line => AddLog("log: " + line), AslSession.SourceFor(path));
        string? error = await Task.Run(() =>
        {
            try
            {
                if (session.IsWasm) return StartWasm(session, path, name);
                var load = session.Load(path, string.IsNullOrWhiteSpace(baseDir) ? null : baseDir, Settings.KnownLiveSplitDirs);
                AddLog($"LiveSplit directory: {load["baseDir"]} ({load["baseDirReason"]})");
                if (session.BaseDir?.Problem is { } missing) AddLog("WARNING: " + missing);
                if ((bool?)load["ok"] != true)
                {
                    var first = load["diagnostics"]?.AsArray().FirstOrDefault(d => (bool?)d!["error"] == true);
                    return $"Could not load {name}: {load["error"]}" + (first is null ? "" : $" — {first["line"]}:{first["column"]} {first["message"]}");
                }
                var start = session.Start(Settings.StrictLiveSplit);
                if ((bool?)start["ok"] != true)
                    return $"startup failed: {start["error"]}" + (session.BaseDir?.Problem is { } why ? "\n" + why : "");
                if (Settings.AutosplitterSettings.TryGetValue(name, out var saved))
                    foreach (var (id, value) in saved) session.SetSetting(id, value, withParents: false);
                return null;
            }
            catch (AslHostException ex)
            {
                return ex.Message;
            }
        });
        if (error is not null)
        {
            session.Dispose();
            AddLog(error);
            Autosplitter = new AutosplitterInfo(name, false, null, null, null, error);
            Notify();
            return error;
        }
        Settings.AutosplitterPath = path;
        Settings.AutosplitterBaseDir = baseDir ?? "";
        if (session.BaseDir is { Missing.Count: 0, Referenced.Count: > 0 } resolved && !Settings.KnownLiveSplitDirs.Contains(resolved.BaseDir))
        {
            Settings.KnownLiveSplitDirs.Insert(0, resolved.BaseDir); // remembered for scripts kept elsewhere
            if (Settings.KnownLiveSplitDirs.Count > 5) Settings.KnownLiveSplitDirs.RemoveAt(5);
        }
        Settings.AutosplitterEnabled = true;
        SaveSettings();
        Engine.ActiveAutoSplitter = session.Source; // only the running autosplitter may control the timer
        lock (_variables) _variables.Clear();
        var stop = new CancellationTokenSource();
        lock (_aslLock)
        {
            _session = session;
            _aslStop = stop;
            _aslTask = Task.Run(() => session.RunLoop(stop.Token, tick => OnTick(name, tick), ex =>
            {
                AddLog("autosplitter stopped: " + ex.Message);
                Autosplitter = new AutosplitterInfo(name, false, null, null, null, ex.Message);
                Notify();
                _ = Task.Run(() => ReleaseFailed(session)); // the loop has ended; free the host and its resources
            }));
        }
        AddLog($"{name} started (refresh rate {session.RefreshRate:0.#} Hz)");
        if (remember) RememberStarted(path);
        Autosplitter = new AutosplitterInfo(name, false, null, null, null, null);
        Notify();
        return null;
    }

    private string? _lastError;
    private readonly Dictionary<string, string> _variables = [];

    /// <summary>Timer variables set by a WebAssembly autosplitter (shown in the Autosplitter window).</summary>
    public IReadOnlyDictionary<string, string> AutosplitterVariables { get { lock (_variables) return new Dictionary<string, string>(_variables); } }

    public bool AutosplitterIsWasm => CurrentSession?.IsWasm == true;

    private string? StartWasm(AslSession session, string path, string name)
    {
        bool fileAccess = Settings.WasmFileAccess.Contains(name);
        var saved = WasmSettingsFor(name);
        var load = session.LoadWasm(path, saved, fileAccess, ReadableDirectories(saved));
        if ((bool?)load["ok"] != true) return $"Could not load {name}: {load["error"]}";
        AddLog($"WebAssembly autosplitter: sandboxed; file access {(fileAccess ? "read-only, all files" : "off")}" +
               ((bool?)load["usesWasi"] == true ? "; uses WASI" : ""));
        var start = session.Start();
        return (bool?)start["ok"] == true ? null : $"startup failed: {start["error"]}";
    }

    private System.Text.Json.Nodes.JsonObject WasmSettingsFor(string name)
    {
        lock (_saveLock)
            return Settings.WasmSettings.TryGetValue(name, out var saved) ? (System.Text.Json.Nodes.JsonObject)saved.DeepClone() : [];
    }

    /// <summary>Directories of files chosen in file settings: pre-opened read-only for the module.</summary>
    private static List<string> ReadableDirectories(System.Text.Json.Nodes.JsonObject saved) =>
        [.. saved.Select(kv => kv.Value is System.Text.Json.Nodes.JsonValue v && v.TryGetValue(out string? s) ? LinuxSplit.Wasm.WasiPath.ToNative(s) : null)
            .Where(p => p is not null && File.Exists(p)).Select(p => Path.GetDirectoryName(p!)!).Distinct()];

    /// <summary>Releases a session whose loop ended on its own (trap or host failure); the error stays visible.</summary>
    private void ReleaseFailed(AslSession session)
    {
        lock (_aslLock)
        {
            if (!ReferenceEquals(_session, session)) return;
            _session = null;
            _aslTask = null;
            _aslStop = null;
        }
        session.Stop();
        session.Dispose();
        AddLog("autosplitter resources released");
        Notify();
    }

    private void OnTick(string name, AslTick tick)
    {
        foreach (string e in tick.Events) AddLog(e);
        foreach (var (cmd, result) in tick.Applied) AddLog(result.WasApplied ? $"timer {cmd}" : $"timer ignored {cmd}: {result.Reason}");
        string? error = tick.Errors.Count > 0 ? tick.Errors[0] : null;
        if (error is not null && error != _lastError) AddLog("SCRIPT ERROR: " + error);
        if (error is null && _lastError is not null) AddLog("script errors stopped");
        bool changed = error != _lastError || tick.Attached != Autosplitter?.Attached || tick.Events.Any() || tick.Pid != Autosplitter?.Pid;
        _lastError = error;
        // Timer variables (WebAssembly timer_set_variable) go to the timer, which stores them with each split for custom
        // variable columns; only a changed value refreshes displays.
        if (tick.Variables.Any())
            lock (_variables)
                foreach (var (k, v) in tick.Variables)
                {
                    _variables[k] = v ?? "";
                    Engine.SetCustomVariable(k, v ?? "");
                }
        if (!changed) return;
        string? process = tick.Attached ? tick.Process ?? Path.GetFileNameWithoutExtension(Settings.AutosplitterPath) : null;
        Autosplitter = new AutosplitterInfo(name, tick.Attached, tick.Attached ? process : null, tick.Pid,
            tick.Version.Length > 0 ? tick.Version : null, error);
        Notify();
    }

    public void StopAutosplitter()
    {
        AslSession? session;
        Task? task;
        lock (_aslLock)
        {
            session = _session;
            task = _aslTask;
            _aslStop?.Cancel();
            _session = null;
            _aslTask = null;
            _aslStop = null;
        }
        if (session is null) return;
        task?.Wait(TimeSpan.FromSeconds(5));
        if (session.Stop() is { } err) AddLog("shutdown: " + err);
        session.Dispose();
        AddLog("autosplitter stopped");
        Autosplitter = null;
        Notify();
    }

    private AslSession? CurrentSession { get { lock (_aslLock) return _session; } }

    /// <summary>
    /// The script's settings (host <c>settings</c> response), or null when no autosplitter runs. Runs off the UI
    /// thread; host requests are serialised with the tick loop by <see cref="AslHostClient"/>.
    /// </summary>
    public async Task<(System.Text.Json.Nodes.JsonObject? Settings, string? Error)> AutosplitterSettingsAsync()
    {
        if (CurrentSession is not { } session) return (null, null);
        try { return (await Task.Run(session.Settings), null); }
        catch (AslHostException ex) { return (null, ex.Message); }
    }

    /// <summary>Changes a script setting (off the UI thread) and remembers it for this script file.</summary>
    public async Task<string?> SetAutosplitterSettingAsync(string id, bool value)
    {
        if (CurrentSession is not { } session) return "No autosplitter is running.";
        System.Text.Json.Nodes.JsonObject r;
        try { r = await Task.Run(() => session.SetSetting(id, value, withParents: false)); }
        catch (AslHostException ex) { return ex.Message; }
        if ((bool?)r["ok"] != true) return (string?)r["error"];
        lock (_saveLock)
        {
            string script = Path.GetFileName(Settings.AutosplitterPath);
            if (!Settings.AutosplitterSettings.TryGetValue(script, out var saved)) Settings.AutosplitterSettings[script] = saved = [];
            saved[id] = value;
            Store.SaveSettings(Settings);
        }
        return null;
    }

    /// <summary>Runtime diagnostics from the host (WebAssembly: handles, memory, limits, processes), or null.</summary>
    public async Task<System.Text.Json.Nodes.JsonObject?> AutosplitterStatusAsync()
    {
        if (CurrentSession is not { IsWasm: true } session) return null;
        try { return await Task.Run(session.Status); }
        catch (AslHostException) { return null; }
    }

    /// <summary>
    /// Changes a WebAssembly setting (bool, choice key, text, or a native file path) and remembers it for the module.
    /// A new file is in a directory the sandbox has not opened yet, so the module restarts to see it.
    /// </summary>
    public async Task<string?> SetWasmSettingAsync(string key, System.Text.Json.Nodes.JsonNode value, bool filePath = false)
    {
        if (CurrentSession is not { IsWasm: true } session) return "No WebAssembly autosplitter is running.";
        System.Text.Json.Nodes.JsonObject r;
        try { r = await Task.Run(() => session.SetWasmSetting(key, value, filePath)); }
        catch (AslHostException ex) { return ex.Message; }
        if ((bool?)r["ok"] != true) return (string?)r["error"];
        string name = Path.GetFileName(Settings.AutosplitterPath);
        lock (_saveLock)
        {
            if (!Settings.WasmSettings.TryGetValue(name, out var saved)) Settings.WasmSettings[name] = saved = [];
            saved[key] = r["value"]?.DeepClone();
            Store.SaveSettings(Settings);
        }
        return filePath ? await RestartAutosplitterAsync() : null;
    }

    /// <summary>Allows or denies a WebAssembly module read-only access to all files; restarts it if it is running.</summary>
    public async Task<string?> SetWasmFileAccessAsync(string modulePath, bool allowed)
    {
        string name = Path.GetFileName(modulePath);
        lock (_saveLock)
        {
            Settings.WasmFileAccess.Remove(name);
            if (allowed) Settings.WasmFileAccess.Add(name);
            Store.SaveSettings(Settings);
        }
        AddLog($"{name}: read-only file access {(allowed ? "allowed" : "off")}");
        return CurrentSession is { IsWasm: true } && Path.GetFileName(Settings.AutosplitterPath) == name ? await RestartAutosplitterAsync() : null;
    }

    private Task<string?> RestartAutosplitterAsync() =>
        StartAutosplitterAsync(Settings.AutosplitterPath, Settings.AutosplitterBaseDir);

    private Task? _startupBackup;

    public void Dispose()
    {
        if (LayoutView.ImageUsed?.Target == ImageFiles) LayoutView.ImageUsed = null;
        ImageFiles.Dispose();
        StopIntegrations();
        Engine.EventRaised -= Sounds.OnTimerEvent;
        Sounds.Dispose(); // stops a playing sound and its player process
        _web?.Dispose(); // closes displays and releases the ports
        StopVisual("LinuXSplit closed");
        StopAutosplitter();
        // A save still running (automatic saving after the last reset) finishes before exit; bounded, and the file is
        // replaced atomically either way.
        if (_splitsWriteGate.Wait(TimeSpan.FromSeconds(60))) _splitsWriteGate.Release();
        else AddLog("exit: a splits save was still running after 60 s");
        // The automatic backup started with LinuXSplit finishes first (bounded): cut off, it would leave a partial file.
        if (_startupBackup is { IsCompleted: false } backup && !backup.Wait(TimeSpan.FromSeconds(60))) AddLog("exit: the automatic library backup was still running after 60 s");
        FlushRecoverySave();
        if (UnsavedChanges) SaveRun();
        try { SaveSettings(); } // window height and other UI state, on every normal exit
        catch (IOException ex) { Console.Error.WriteLine("could not save settings: " + ex.Message); }
        CloseLibrary();
    }
}
