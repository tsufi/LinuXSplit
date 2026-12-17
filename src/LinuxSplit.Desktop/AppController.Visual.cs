using LinuxSplit.Configuration;
using LinuxSplit.Visual;
using R = LinuxSplit.Configuration.AutosplitterModeResolver;

namespace LinuxSplit.Desktop;

/// <summary>
/// Visual autosplitters (Phase 8+): managed profile storage under the user data directory. The store is created on
/// first use only, so nothing is written there until the user opens the visual tools.
/// </summary>
public sealed partial class AppController
{
    private VisualProfileStore? _visualStore;

    /// <summary>Directory of the visual autosplitter store ($XDG_DATA_HOME/linuxsplit/visual-autosplitters by default).</summary>
    public string VisualRoot { get; }

    public VisualProfileStore VisualProfiles => _visualStore ??= new VisualProfileStore(VisualRoot);

    /// <summary>The visual autosplitter pinned for the current game/category in the mode rules (empty: automatic).</summary>
    public string PinnedVisualProfile() => R.RuleFor(Settings.Modes, Settings.Run.Game, Settings.Run.Category)?.VisualProfileId ?? "";

    /// <summary>The visual autosplitter for the current game/category: the pinned one, else automatic selection.</summary>
    public ProfileSummary? SelectVisualProfile() =>
        VisualProfileSelector.Select(VisualProfiles.List(), Settings.Run.Game, Settings.Run.Category, PinnedVisualProfile());

    /// <summary>Uses a visual autosplitter for the current game (or only this category) and switches to Visual mode.</summary>
    public Task<ModeDecision> UseVisualProfileAsync(string profileId, bool categoryOnly = false)
    {
        lock (_saveLock)
        {
            R.SetRule(Settings.Modes, Settings.Run.Game, Settings.Run.Category, AutosplitterMode.Visual, "", categoryOnly).VisualProfileId = profileId;
            Store.SaveSettings(Settings);
        }
        return ApplyModeAsync("visual autosplitter chosen", offerDialog: false);
    }
}

/// <summary>Phase 9: the live visual engine (Visual mode) and the builder's exclusive use of capture.</summary>
public sealed partial class AppController
{
    private VisualSession? _liveVisual;
    private string? _visualNote;
    private bool _visualHeldByBuilder;
    private readonly object _visualLock = new();

    /// <summary>The running live visual autosplitter (Visual mode), if any.</summary>
    public VisualSession? LiveVisual { get { lock (_visualLock) return _liveVisual; } }

    /// <summary>Why Visual mode is not running (no profile, no consent, no capture source…), or null.</summary>
    public string? VisualNote { get { lock (_visualLock) return _visualNote; } }

    /// <summary>Test hook: replaces capture source creation (headless tests use recordings/image sequences only).</summary>
    internal Func<CaptureSelection, ICaptureSource>? CaptureOverride { get; set; }

    internal ICaptureSource CreateCapture(VisualProfile p) =>
        CaptureOverride?.Invoke(p.Local.Capture!) ?? CaptureFactory.Create(p.Local.Capture!, token =>
        {
            // Remember the portal's restore token so the desktop can offer the same window next time.
            try { var fresh = VisualProfiles.Load(p.Id); fresh.Local.Capture!.RestoreToken = token; VisualProfiles.SaveLocal(fresh); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException) { }
        });

    /// <summary>
    /// Starts the live visual engine for the current game (called by the Mode Manager when Visual mode applies).
    /// Capture starts only if the user has chosen a capture source and allowed capture for this autosplitter.
    /// </summary>
    private void StartVisualForMode()
    {
        // Already running this autosplitter: keep it (re-applying the mode must not restart capture mid-run).
        if (LiveVisual is { } current && !_visualHeldByBuilder && SelectVisualProfile()?.Id == current.Profile.Id) return;
        StopVisual("switching visual autosplitter");
        string? note = null;
        lock (_visualLock) _visualNote = null;
        if (_visualHeldByBuilder) note = "The visual builder is using the capture; Visual mode resumes when it closes.";
        else if (SelectVisualProfile() is not { } summary)
            note = "No visual autosplitter for this game yet: create one in Visual Autosplitters….";
        else
        {
            VisualProfile? p = null;
            try { p = VisualProfiles.Load(summary.Id); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException) { note = $"'{summary.Name}' cannot be read: {ex.Message}"; }
            if (p is not null)
            {
                var errors = ProfileValidator.Validate(p, Engine.Run.Segments.Count).Where(i => i.IsError).ToList();
                if (p.Local.Capture is null) note = $"'{p.Manifest.Name}': choose a capture source in the builder first (nothing is captured until you do).";
                else if (p.Local.CaptureConsent is null) note = $"'{p.Manifest.Name}': allow capture in the builder first (nothing is captured until you do).";
                else if (errors.Count > 0) note = $"'{p.Manifest.Name}' has rule errors: {errors[0].Message}";
                else
                {
                    try
                    {
                        var session = new VisualSession(p, id => SafeAsset(p, id), CreateCapture(p), new TimerEngineSink(Engine), dryRun: false, new TesseractOcr())
                        {
                            CaptureArea = p.Local.Capture.Kind == CaptureKind.Region ? p.Local.Capture.Area : NormRect.Full,
                        };
                        session.Logged += line => AddLog("visual: " + line);
                        session.Source.StateChanged += _ => Notify();
                        lock (_visualLock) _liveVisual = session;
                        session.Start();
                        AddLog($"visual: capture started for '{p.Manifest.Name}' ({CaptureFactory.Describe(p.Local.Capture)})");
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException)
                    {
                        note = "Visual capture could not start: " + ex.Message;
                    }
                }
            }
        }
        if (note is not null) { lock (_visualLock) _visualNote = note; AddLog("visual: " + note); }
        Notify();
    }

    private RgbaImage? SafeAsset(VisualProfile p, string id)
    {
        try { return VisualProfiles.LoadAsset(p, id); }
        catch (Exception ex) when (ex is IOException or ImageFormatException or KeyNotFoundException or InvalidDataException) { return null; }
    }

    /// <summary>Stops the live visual engine and releases capture and recognition resources.</summary>
    public void StopVisual(string reason = "stopped")
    {
        VisualSession? s;
        lock (_visualLock) { s = _liveVisual; _liveVisual = null; }
        if (s is null) return;
        s.Dispose();
        AddLog($"visual: {reason}; capture and recognition released");
        Notify();
    }

    /// <summary>The builder takes the capture: the live engine stops until <see cref="ReleaseVisualForBuilder"/>.</summary>
    public void HoldVisualForBuilder()
    {
        _visualHeldByBuilder = true;
        if (LiveVisual is not null) StopVisual("paused while the visual builder is open");
    }

    public Task ReleaseVisualForBuilder()
    {
        _visualHeldByBuilder = false;
        return ActiveEngine == LinuxSplit.Configuration.AutosplitterEngine.Visual ? ApplyModeAsync("visual builder closed", offerDialog: false) : Task.CompletedTask;
    }

    /// <summary>Status line for the Mode window.</summary>
    internal string VisualStatus()
    {
        if (LiveVisual is { } s) return $"Visual — {s.Profile.Manifest.Name}: {s.Status()}";
        return "Visual — not running" + (VisualNote is { } n ? ": " + n : "");
    }
}
