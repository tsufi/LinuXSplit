using System.Runtime.InteropServices;
using LinuxSplit.Integration;
using Tmds.DBus.Protocol;

namespace LinuxSplit.Desktop;

/// <summary>Chooses the global hotkey mechanism for this session.</summary>
public static class GlobalHotkeyBackends
{
    /// <summary>The application ID used with desktop portals; matches the launcher (io.linuxsplit.LinuXSplit.desktop).</summary>
    public const string AppId = "io.linuxsplit.LinuXSplit";

    /// <summary>
    /// Wayland sessions (incl. KDE Plasma Wayland, where LinuXSplit runs through XWayland): the XDG GlobalShortcuts
    /// portal; X11 grabs would only work while an X11 window has focus there. X11 sessions: key grabs on the X server.
    /// Windows (future): RegisterHotKey. Nothing reads keyboard devices or needs root.
    /// </summary>
    /// <summary>Set by self-tests: never register real global shortcuts with the user's desktop.</summary>
    public static bool BlockedForTests { get; set; }

    public static IGlobalHotkeyBackend? Create()
    {
        if (BlockedForTests) return null;
        if (!OperatingSystem.IsLinux()) return null; // Windows: RegisterHotKey backend planned with Windows support
        if (CaptureFactory.IsWayland) return DBusAddress.Session is null ? null : new PortalHotkeyBackend();
        if (Environment.GetEnvironmentVariable("DISPLAY") is { Length: > 0 }) return new X11HotkeyBackend();
        return null;
    }
}

/// <summary>
/// org.freedesktop.portal.GlobalShortcuts (xdg-desktop-portal 1.16+; KDE Plasma 6). The desktop shows the user which
/// shortcuts LinuXSplit asks for and lets them confirm or change them; the configured keys are only preferences.
/// Activated/Deactivated signals give presses and releases.
/// </summary>
public sealed class PortalHotkeyBackend : IGlobalHotkeyBackend
{
    private const string Bus = "org.freedesktop.portal.Desktop", ObjPath = "/org/freedesktop/portal/desktop", Iface = "org.freedesktop.portal.GlobalShortcuts";
    private DBusConnection? _conn;
    private string? _session;
    private readonly List<IDisposable> _watches = [];
    private int _token;

    public string Name => "the desktop's global shortcuts portal";
    public bool ReportsReleases => true;

    public async Task<GlobalHotkeyStatus> StartAsync(IReadOnlyDictionary<HotkeyAction, HotkeyBinding> bindings, HotkeyEvent onKey, CancellationToken ct)
    {
        _conn = new DBusConnection(DBusAddress.Session ?? throw new InvalidOperationException("No D-Bus session bus."));
        await _conn.ConnectAsync();
        // Unsandboxed apps identify themselves to the portal (xdg-desktop-portal 1.19+); KDE keys shortcuts by app ID.
        try
        {
            await _conn.CallMethodAsync(Message(_conn, "org.freedesktop.host.portal.Registry", "Register", "sa{sv}", (ref MessageWriter w) =>
            {
                w.WriteString(GlobalHotkeyBackends.AppId);
                w.WriteDictionary(new Dictionary<string, VariantValue>());
            }));
        }
        catch (DBusExceptionBase) { } // older portals: the app is identified by other means
        uint version;
        try
        {
            version = await _conn.CallMethodAsync(Message(_conn, "org.freedesktop.DBus.Properties", "Get", "ss", (ref MessageWriter w) => { w.WriteString(Iface); w.WriteString("version"); }),
                (m, _) => m.GetBodyReader().ReadVariantValue().GetUInt32(), null);
        }
        catch (DBusExceptionBase)
        {
            return new(GlobalHotkeyState.Unavailable, "This desktop has no global shortcuts portal (xdg-desktop-portal with GlobalShortcuts, e.g. KDE Plasma 6). " +
                "Hotkeys work while the timer window has focus.", Name);
        }
        ct.ThrowIfCancellationRequested();

        var created = await Request("CreateSession", "a{sv}", (ref MessageWriter w) => w.WriteDictionary(Options(new() { ["session_handle_token"] = VariantValue.String("lxs" + Environment.ProcessId) })), ct);
        if (created is not { Code: 0 } || !created.Results.TryGetValue("session_handle", out var sh))
            return new(GlobalHotkeyState.Failed, "The global shortcuts portal did not create a session.", Name);
        _session = sh.GetObjectPathAsString();

        var byId = bindings.ToDictionary(b => b.Key.ToString(), b => b.Key);
        foreach (string signal in new[] { "Activated", "Deactivated" })
        {
            bool pressed = signal == "Activated";
            _watches.Add(await _conn.WatchSignalAsync(Bus, ObjPath, Iface, signal,
                (m, _) => { var r = m.GetBodyReader(); string session = r.ReadObjectPathAsString(); string id = r.ReadString(); return (session, id); },
                n =>
                {
                    if (n.HasValue && n.Value.session == _session && byId.TryGetValue(n.Value.id, out var action)) onKey(action, "portal:" + n.Value.id, pressed);
                }, ObserverFlags.None, true, null));
        }

        var bound = await Request("BindShortcuts", "oa(sa{sv})sa{sv}", (ref MessageWriter w) =>
        {
            w.WriteObjectPath(_session);
            var array = w.WriteArrayStart(DBusType.Struct);
            foreach (var (action, binding) in bindings)
            {
                w.WriteStructureStart();
                w.WriteString(action.ToString());
                w.WriteDictionary(new Dictionary<string, VariantValue>
                {
                    ["description"] = VariantValue.String("LinuXSplit: " + HotkeyBindings.Describe(action)),
                    ["preferred_trigger"] = VariantValue.String(binding.PortalTrigger),
                });
            }
            w.WriteArrayEnd(array);
            w.WriteString("");
            w.WriteDictionary(Options([]));
        }, ct);
        if (bound is null) return new(GlobalHotkeyState.Failed, "The desktop did not answer the shortcut request (timed out).", Name);
        if (bound.Code == 1)
            return new(GlobalHotkeyState.Denied, "You declined the global shortcuts in the desktop's dialog. Enable them again here to be asked again, " +
                "or assign them in System Settings → Shortcuts.", Name);
        if (bound.Code != 0) return new(GlobalHotkeyState.Failed, "The desktop refused the global shortcuts.", Name);

        var triggers = new Dictionary<HotkeyAction, string>();
        if (bound.Results.TryGetValue("shortcuts", out var list))
            for (int i = 0; i < list.Count; i++)
            {
                var item = list.GetItem(i);
                if (!byId.TryGetValue(item.GetItem(0).GetString(), out var action)) continue;
                var props = item.GetItem(1).GetDictionary<string, VariantValue>();
                triggers[action] = props.TryGetValue("trigger_description", out var t) ? t.GetString() : "";
            }
        int unassigned = bindings.Keys.Count(a => !triggers.TryGetValue(a, out var t) || t.Length == 0);
        return new(unassigned == 0 ? GlobalHotkeyState.Active : GlobalHotkeyState.Partial,
            unassigned == 0 ? $"{triggers.Count} global hotkeys are active (portal version {version}). Change them in the desktop's shortcut settings."
                : $"{bindings.Count - unassigned} of {bindings.Count} global hotkeys have a key; assign the others in the desktop's shortcut settings.",
            Name, triggers);
    }

    private Dictionary<string, VariantValue> Options(Dictionary<string, VariantValue> o)
    {
        o["handle_token"] = VariantValue.String($"lxs{Environment.ProcessId}_{Interlocked.Increment(ref _token)}");
        return o;
    }

    private sealed record Response(uint Code, Dictionary<string, VariantValue> Results);

    private delegate void Body(ref MessageWriter writer);

    /// <summary>Builds a portal method call (the writer is a ref struct, so this stays synchronous).</summary>
    private static MessageBuffer Message(DBusConnection conn, string iface, string method, string signature, Body body)
    {
        var w = conn.GetMessageWriter();
        try
        {
        w.WriteMethodCallHeader(Bus, ObjPath, iface, method, signature, MessageFlags.None);
        body(ref w);
        return w.CreateMessage();
        }
        finally { w.Dispose(); }
    }

    /// <summary>A portal call answered through a Request object's Response signal (the handle token is the last option).</summary>
    private async Task<Response?> Request(string method, string signature, Body body, CancellationToken ct)
    {
        var conn = _conn!;
        string handle = $"lxs{Environment.ProcessId}_{_token + 1}";
        string sender = conn.UniqueName!.TrimStart(':').Replace('.', '_');
        string requestPath = $"/org/freedesktop/portal/desktop/request/{sender}/{handle}";
        var tcs = new TaskCompletionSource<Response?>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var watch = await conn.WatchSignalAsync(null!, requestPath, "org.freedesktop.portal.Request", "Response",
            (m, _) => { var r = m.GetBodyReader(); uint code = r.ReadUInt32(); return new Response(code, r.ReadDictionaryOfStringToVariantValue()); },
            n =>
            {
                if (n.Exception is not null) tcs.TrySetException(n.Exception);
                else if (n.HasValue) tcs.TrySetResult(n.Value);
                else if (n.IsCompletion) tcs.TrySetResult(null);
            }, ObserverFlags.None, false, null);
        await conn.CallMethodAsync(Message(conn, Iface, method, signature, body));
        // The user may take a while in the desktop's dialog.
        var done = await Task.WhenAny(tcs.Task, Task.Delay(TimeSpan.FromMinutes(5), ct));
        return done == tcs.Task ? await tcs.Task : null;
    }

    public void Dispose()
    {
        foreach (var w in _watches) w.Dispose();
        _watches.Clear();
        if (_session is not null && _conn is not null)
        {
            try
            {
                using var writer = _conn.GetMessageWriter();
                writer.WriteMethodCallHeader(Bus, _session, "org.freedesktop.portal.Session", "Close", null, MessageFlags.NoReplyExpected);
                _conn.TrySendMessage(writer.CreateMessage());
            }
            catch (Exception ex) when (ex is DBusExceptionBase or ObjectDisposedException or InvalidOperationException) { }
        }
        _session = null;
        _conn?.Dispose();
        _conn = null;
    }
}

/// <summary>
/// X11 global hotkeys: XGrabKey on the root window over LinuXSplit's own X connection, with NumLock/CapsLock variants,
/// and detectable auto-repeat so a held key sends one press. Grabs that another application holds are reported as
/// conflicts. Only for X11 sessions (under Wayland, X grabs only work while an X11 window has focus).
/// </summary>
public sealed class X11HotkeyBackend : IGlobalHotkeyBackend
{
    private const int KeyPress = 2, KeyRelease = 3, GrabModeAsync = 1;
    private const uint ShiftMask = 1, LockMask = 2, ControlMask = 4, Mod1Mask = 8, Mod2Mask = 16, Mod4Mask = 64;
    private Thread? _thread;
    private volatile bool _stop;

    public string Name => "X11 key grabs";
    public bool ReportsReleases => true;

    /// <summary>X modifier mask for a binding (Alt = Mod1, Super = Mod4).</summary>
    public static uint Mask(HotkeyModifiers m) =>
        (m.HasFlag(HotkeyModifiers.Shift) ? ShiftMask : 0) | (m.HasFlag(HotkeyModifiers.Ctrl) ? ControlMask : 0) |
        (m.HasFlag(HotkeyModifiers.Alt) ? Mod1Mask : 0) | (m.HasFlag(HotkeyModifiers.Super) ? Mod4Mask : 0);

    /// <summary>The masks grabbed per binding, so NumLock and CapsLock do not stop the hotkey.</summary>
    public static uint[] GrabMasks(uint mask) => [mask, mask | Mod2Mask, mask | LockMask, mask | Mod2Mask | LockMask];

    public Task<GlobalHotkeyStatus> StartAsync(IReadOnlyDictionary<HotkeyAction, HotkeyBinding> bindings, HotkeyEvent onKey, CancellationToken ct)
    {
        var started = new TaskCompletionSource<GlobalHotkeyStatus>(TaskCreationOptions.RunContinuationsAsynchronously);
        _thread = new Thread(() => Run(bindings, onKey, started)) { IsBackground = true, Name = "X11 global hotkeys" };
        _thread.Start();
        return started.Task;
    }

    private static int _grabErrors;
    private static IntPtr _ownDisplay, _previousHandler;
    private static readonly XErrorHandler Handler = OnError;
    private delegate int XErrorHandler(IntPtr display, IntPtr error);

    private static int OnError(IntPtr display, IntPtr error)
    {
        if (display == _ownDisplay) { Interlocked.Increment(ref _grabErrors); return 0; }
        return _previousHandler != IntPtr.Zero ? Marshal.GetDelegateForFunctionPointer<XErrorHandler>(_previousHandler)(display, error) : 0;
    }

    private void Run(IReadOnlyDictionary<HotkeyAction, HotkeyBinding> bindings, HotkeyEvent onKey, TaskCompletionSource<GlobalHotkeyStatus> started)
    {
        IntPtr dpy;
        try { dpy = XOpenDisplay(IntPtr.Zero); }
        catch (DllNotFoundException) { started.TrySetResult(new(GlobalHotkeyState.Unavailable, "X11 libraries are not available.", Name)); return; }
        if (dpy == IntPtr.Zero) { started.TrySetResult(new(GlobalHotkeyState.Unavailable, "Cannot connect to the X server.", Name)); return; }
        var grabbed = new Dictionary<(uint Keycode, uint Mask), HotkeyAction>();
        var problems = new List<string>();
        try
        {
            XkbSetDetectableAutoRepeat(dpy, true, out _);
            IntPtr root = XDefaultRootWindow(dpy);
            foreach (var (action, binding) in bindings)
            {
                ulong sym = XStringToKeysym(binding.Keysym);
                uint code = sym == 0 ? 0u : XKeysymToKeycode(dpy, sym);
                if (code == 0) { problems.Add($"{binding} has no key on this keyboard layout."); continue; }
                uint mask = Mask(binding.Modifiers);
                _ownDisplay = dpy;
                _grabErrors = 0;
                _previousHandler = XSetErrorHandler(Marshal.GetFunctionPointerForDelegate(Handler));
                foreach (uint m in GrabMasks(mask)) XGrabKey(dpy, (int)code, m, root, false, GrabModeAsync, GrabModeAsync);
                XSync(dpy, false);
                XSetErrorHandler(_previousHandler);
                if (_grabErrors > 0)
                {
                    foreach (uint m in GrabMasks(mask)) XUngrabKey(dpy, (int)code, m, root);
                    problems.Add($"{binding} ({HotkeyBindings.Describe(action)}) is already used by another application.");
                    continue;
                }
                grabbed[(code, mask)] = action;
            }
            XSync(dpy, false);
            started.TrySetResult(grabbed.Count == 0
                ? new(GlobalHotkeyState.Failed, "No global hotkey could be registered: " + string.Join(" ", problems), Name, Problems: problems)
                : new(problems.Count == 0 ? GlobalHotkeyState.Active : GlobalHotkeyState.Partial,
                    $"{grabbed.Count} global hotkeys are active.", Name, bindings.Where(b => grabbed.ContainsValue(b.Key)).ToDictionary(b => b.Key, b => b.Value.ToString()), problems));
            if (grabbed.Count == 0) return;

            var ev = new byte[192];
            var fd = new PollFd { Fd = XConnectionNumber(dpy), Events = 1 };
            while (!_stop)
            {
                while (XPending(dpy) > 0)
                {
                    XNextEvent(dpy, ev);
                    int type = BitConverter.ToInt32(ev, 0);
                    if (type is not (KeyPress or KeyRelease)) continue;
                    uint state = BitConverter.ToUInt32(ev, 80), keycode = BitConverter.ToUInt32(ev, 84);
                    uint mods = state & (ShiftMask | ControlMask | Mod1Mask | Mod4Mask);
                    if (grabbed.TryGetValue((keycode, mods), out var action)) onKey(action, $"x11:{keycode}", type == KeyPress);
                    else if (type == KeyRelease) foreach (var kv in grabbed.Where(g => g.Key.Keycode == keycode)) onKey(kv.Value, $"x11:{keycode}", false);
                }
                poll(ref fd, 1, 100);
            }
            foreach (var (key, _) in grabbed)
                foreach (uint m in GrabMasks(key.Mask)) XUngrabKey(dpy, (int)key.Keycode, m, XDefaultRootWindow(dpy));
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException)
        {
            started.TrySetResult(new(GlobalHotkeyState.Unavailable, "X11 key grabs are not available: " + ex.Message, Name));
        }
        finally { XCloseDisplay(dpy); }
    }

    [StructLayout(LayoutKind.Sequential)] private struct PollFd { public int Fd; public short Events, Revents; }
    [DllImport("libc", SetLastError = true)] private static extern int poll(ref PollFd fds, ulong n, int timeout);
    [DllImport("libX11.so.6")] private static extern IntPtr XOpenDisplay(IntPtr name);
    [DllImport("libX11.so.6")] private static extern int XCloseDisplay(IntPtr d);
    [DllImport("libX11.so.6")] private static extern IntPtr XDefaultRootWindow(IntPtr d);
    [DllImport("libX11.so.6")] private static extern ulong XStringToKeysym(string s);
    [DllImport("libX11.so.6")] private static extern byte XKeysymToKeycode(IntPtr d, ulong sym);
    [DllImport("libX11.so.6")] private static extern int XGrabKey(IntPtr d, int keycode, uint mods, IntPtr window, bool ownerEvents, int pointerMode, int keyboardMode);
    [DllImport("libX11.so.6")] private static extern int XUngrabKey(IntPtr d, int keycode, uint mods, IntPtr window);
    [DllImport("libX11.so.6")] private static extern int XSync(IntPtr d, bool discard);
    [DllImport("libX11.so.6")] private static extern int XPending(IntPtr d);
    [DllImport("libX11.so.6")] private static extern int XNextEvent(IntPtr d, byte[] ev);
    [DllImport("libX11.so.6")] private static extern int XConnectionNumber(IntPtr d);
    [DllImport("libX11.so.6")] private static extern IntPtr XSetErrorHandler(IntPtr handler);
    [DllImport("libX11.so.6")] private static extern bool XkbSetDetectableAutoRepeat(IntPtr d, bool detectable, out bool supported);

    public void Dispose()
    {
        _stop = true;
        _thread?.Join(TimeSpan.FromSeconds(1));
    }
}
