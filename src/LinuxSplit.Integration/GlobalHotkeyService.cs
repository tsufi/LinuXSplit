using LinuxSplit.Configuration;

namespace LinuxSplit.Integration;

public enum GlobalHotkeyState { Off, Starting, Active, Partial, Unavailable, Denied, Failed }

/// <summary>What the user sees: state, an explanation, and the triggers the desktop actually assigned.</summary>
public sealed record GlobalHotkeyStatus(GlobalHotkeyState State, string Message, string Backend = "",
    IReadOnlyDictionary<HotkeyAction, string>? Triggers = null, IReadOnlyList<string>? Problems = null)
{
    public static readonly GlobalHotkeyStatus Off = new(GlobalHotkeyState.Off, "Global hotkeys are off. Hotkeys work while the timer window has focus.");
}

/// <summary>Key press or release from a backend; <paramref name="KeyId"/> identifies the physical shortcut.</summary>
public delegate void HotkeyEvent(HotkeyAction action, string keyId, bool pressed);

/// <summary>
/// A platform's system-wide hotkey mechanism: the XDG GlobalShortcuts portal (Wayland, also KDE X11), X11 key grabs,
/// later Windows RegisterHotKey. Backends never read keyboard devices and need no extra privileges.
/// </summary>
public interface IGlobalHotkeyBackend : IDisposable
{
    string Name { get; }
    /// <summary>Whether the backend reports key releases (else presses are rate-limited instead).</summary>
    bool ReportsReleases { get; }
    Task<GlobalHotkeyStatus> StartAsync(IReadOnlyDictionary<HotkeyAction, HotkeyBinding> bindings, HotkeyEvent onKey, CancellationToken ct);
}

/// <summary>
/// Global hotkeys: picks a backend, registers the configured bindings, and turns key events into actions once per
/// physical press (<see cref="HotkeyDispatcher"/>). When the hotkeys are toggled off, only Toggle Global Hotkeys
/// still works. Actions go to <paramref name="run"/>, which uses the normal timer command pipeline.
/// </summary>
public sealed class GlobalHotkeyService(Func<GlobalHotkeySettings> settings, Func<IGlobalHotkeyBackend?> createBackend, Action<HotkeyAction> run,
    Action<string>? log = null) : IDisposable
{
    private readonly object _lock = new();
    private readonly HotkeyDispatcher _dispatcher = new();
    private IGlobalHotkeyBackend? _backend;
    private CancellationTokenSource? _cts;
    private Dictionary<HotkeyAction, HotkeyBinding> _registered = [];

    public GlobalHotkeyStatus Status { get; private set; } = GlobalHotkeyStatus.Off;
    public event Action? StatusChanged;

    /// <summary>For tests.</summary>
    public HotkeyDispatcher Dispatcher => _dispatcher;

    /// <summary>True when this binding is registered system-wide and active (the window then ignores the same key).</summary>
    public bool Handles(HotkeyBinding binding)
    {
        lock (_lock)
            return Status.State is GlobalHotkeyState.Active or GlobalHotkeyState.Partial && _registered.ContainsValue(binding);
    }

    private void SetStatus(GlobalHotkeyStatus status)
    {
        Status = status;
        log?.Invoke($"global hotkeys: {status.State}: {status.Message}");
        StatusChanged?.Invoke();
    }

    /// <summary>(Re)applies the settings: stops the current backend, then registers the bindings if enabled.</summary>
    public async Task ApplyAsync()
    {
        Stop();
        var s = settings();
        if (!s.Enabled) { SetStatus(GlobalHotkeyStatus.Off); return; }
        var (bindings, problems) = HotkeyBindings.Parse(s.Bindings);
        var problemTexts = problems.Select(p => p.Message).ToList();
        if (bindings.Count == 0)
        {
            SetStatus(new(GlobalHotkeyState.Failed, problemTexts.Count > 0 ? "No usable global hotkeys: " + string.Join(" ", problemTexts) : "No global hotkeys are bound.", Problems: problemTexts));
            return;
        }
        var backend = createBackend();
        if (backend is null)
        {
            SetStatus(new(GlobalHotkeyState.Unavailable,
                "This desktop offers no supported global hotkey mechanism (XDG GlobalShortcuts portal or X11). Hotkeys work while the timer window has focus.",
                Problems: problemTexts));
            return;
        }
        var cts = new CancellationTokenSource();
        lock (_lock) { _backend = backend; _cts = cts; _registered = bindings; }
        _dispatcher.Reset();
        SetStatus(new(GlobalHotkeyState.Starting, $"Registering {bindings.Count} global hotkeys with {backend.Name}…", backend.Name, Problems: problemTexts));
        GlobalHotkeyStatus result;
        try { result = await backend.StartAsync(bindings, OnKey, cts.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) { return; }
        catch (Exception ex) { result = new(GlobalHotkeyState.Failed, $"{backend.Name}: {ex.Message}", backend.Name); }
        if (cts.IsCancellationRequested) return;
        if (problemTexts.Count > 0 && result.State == GlobalHotkeyState.Active)
            result = result with { State = GlobalHotkeyState.Partial, Message = result.Message + " Not registered: " + string.Join(" ", problemTexts) };
        SetStatus(result with { Problems = [.. problemTexts, .. result.Problems ?? []] });
    }

    private void OnKey(HotkeyAction action, string keyId, bool pressed)
    {
        bool releases;
        lock (_lock) releases = _backend?.ReportsReleases ?? true;
        if (!pressed) { _dispatcher.Release(keyId); return; }
        bool fire = releases ? _dispatcher.Press(keyId, action) : _dispatcher.Trigger(keyId, action);
        if (!fire) return;
        if (!settings().Active && action != HotkeyAction.ToggleGlobalHotkeys) return; // toggled off: only the toggle works
        run(action);
    }

    public void Stop()
    {
        IGlobalHotkeyBackend? backend;
        lock (_lock)
        {
            _cts?.Cancel();
            backend = _backend;
            _backend = null;
            _cts = null;
            _registered = [];
        }
        backend?.Dispose();
    }

    public void Dispose() => Stop();
}
