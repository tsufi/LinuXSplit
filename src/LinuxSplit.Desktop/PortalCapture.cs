using System.Runtime.InteropServices;
using LinuxSplit.Visual;
using Tmds.DBus.Protocol;

namespace LinuxSplit.Desktop;

/// <summary>
/// Wayland screen capture through the XDG Desktop Portal (org.freedesktop.portal.ScreenCast). The desktop shows its
/// own dialog where the user picks a window or screen; LinuXSplit never bypasses it. The granted PipeWire stream is
/// read by GStreamer (<see cref="ProcessCaptureSource.PipeWire"/>). With a restore token the portal may reuse the
/// user's earlier choice (the desktop decides). Refusal or closing the dialog gives <see cref="CaptureState.Denied"/>.
/// </summary>
public sealed class PortalCaptureSource : CaptureSourceBase
{
    private const string Bus = "org.freedesktop.portal.Desktop", ObjPath = "/org/freedesktop/portal/desktop", ScreenCast = "org.freedesktop.portal.ScreenCast";
    private readonly bool _window;
    private readonly int _width, _height, _fps;
    private DBusConnection? _conn;
    private string? _session;
    private SafeHandle? _fd;
    private ProcessCaptureSource? _inner;
    private CancellationTokenSource? _cts;
    private int _token;

    public PortalCaptureSource(bool window, string? restoreToken, int width, int height, int fps)
    {
        _window = window;
        RestoreToken = restoreToken;
        _width = width; _height = height; _fps = fps;
    }

    public override string Description => _window ? "window (desktop portal)" : "screen (desktop portal)";
    public override int? HelperProcessId => _inner?.ProcessId;
    /// <summary>The portal's token for reusing this choice next time (saved in the profile's local settings).</summary>
    public string? RestoreToken { get; private set; }
    public event Action<string?>? RestoreTokenChanged;

    public static bool IsAvailable =>
        OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("DBUS_SESSION_BUS_ADDRESS") is { Length: > 0 } &&
        ProcessCaptureSource.FindTool("gst-launch-1.0") is not null;

    public override void Start()
    {
        if (_cts is not null) return;
        _cts = new CancellationTokenSource();
        SetState(CaptureState.WaitingForPermission);
        _ = Task.Run(() => OpenAsync(_cts.Token));
    }

    private async Task OpenAsync(CancellationToken ct)
    {
        try
        {
            _conn = new DBusConnection(DBusAddress.Session ?? throw new InvalidOperationException("No D-Bus session bus."));
            await _conn.ConnectAsync();
            var created = await Request("CreateSession", "a{sv}", null, new() { ["session_handle_token"] = VariantValue.String("lxs" + Environment.ProcessId) });
            if (created is not { Code: 0 } || !created.Results.TryGetValue("session_handle", out var sh)) { Denied(created?.Code); return; }
            _session = sh.GetString();
            ct.ThrowIfCancellationRequested();
            var select = new Dictionary<string, VariantValue>
            {
                ["types"] = VariantValue.UInt32(_window ? 2u : 1u),
                ["multiple"] = VariantValue.Bool(false),
                ["cursor_mode"] = VariantValue.UInt32(1), // hidden: the cursor must not disturb recognition
                ["persist_mode"] = VariantValue.UInt32(2), // the desktop may remember the choice
            };
            if (RestoreToken is { Length: > 0 } token) select["restore_token"] = VariantValue.String(token);
            var selected = await Request("SelectSources", "oa{sv}", _session, select);
            if (selected is not { Code: 0 }) { Denied(selected?.Code); return; }
            var started = await Request("Start", "osa{sv}", _session, [], parentWindow: "");
            if (started is not { Code: 0 } || !started.Results.TryGetValue("streams", out var streams) || streams.Count == 0) { Denied(started?.Code); return; }
            uint node = streams.GetItem(0).GetItem(0).GetUInt32();
            if (started.Results.TryGetValue("restore_token", out var rt)) { RestoreToken = rt.GetString(); RestoreTokenChanged?.Invoke(RestoreToken); }
            ct.ThrowIfCancellationRequested();

            _fd = await _conn.CallMethodAsync(Call(_conn, "OpenPipeWireRemote", "oa{sv}", _session, null, []),
                (m, _) => m.GetBodyReader().ReadHandle<Microsoft.Win32.SafeHandles.SafeFileHandle>()!, null);
            ct.ThrowIfCancellationRequested();
            _inner = ProcessCaptureSource.PipeWire(node, (int)_fd.DangerousGetHandle(), _width, _height, _fps);
            _inner.FrameArrived += () => { if (_inner?.Latest is { } f) Publish(f.Image); };
            _inner.StateChanged += s => SetState(s, _inner?.Error);
            _inner.Start();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is DBusExceptionBase or InvalidOperationException or IOException or System.ComponentModel.Win32Exception)
        {
            SetState(CaptureState.Failed, "Screen capture portal: " + ex.Message);
        }
    }

    private void Denied(uint? code) =>
        SetState(CaptureState.Denied, code == 1 ? "You cancelled the screen capture request." : "The desktop refused screen capture.");

    private sealed record Response(uint Code, Dictionary<string, VariantValue> Results);

    /// <summary>Calls a portal method that answers through a Request object's Response signal.</summary>
    private async Task<Response?> Request(string method, string signature, string? session, Dictionary<string, VariantValue> options, string? parentWindow = null)
    {
        var conn = _conn!;
        string handle = $"lxs{Environment.ProcessId}_{Interlocked.Increment(ref _token)}";
        options["handle_token"] = VariantValue.String(handle);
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
        await conn.CallMethodAsync(Call(conn, method, signature, session, parentWindow, options));
        // The user may take a while in the dialog; give up after 5 minutes.
        var done = await Task.WhenAny(tcs.Task, Task.Delay(TimeSpan.FromMinutes(5), _cts?.Token ?? default));
        return done == tcs.Task ? await tcs.Task : null;
    }

    /// <summary>Builds a ScreenCast method call (the writer is a ref struct, so this stays synchronous).</summary>
    private static MessageBuffer Call(DBusConnection conn, string method, string signature, string? session, string? parentWindow, Dictionary<string, VariantValue> options)
    {
        using var writer = conn.GetMessageWriter();
        writer.WriteMethodCallHeader(Bus, ObjPath, ScreenCast, method, signature, MessageFlags.None);
        if (session is not null) writer.WriteObjectPath(session);
        if (parentWindow is not null) writer.WriteString(parentWindow);
        writer.WriteDictionary(options);
        return writer.CreateMessage();
    }

    public override void Stop()
    {
        _cts?.Cancel();
        _inner?.Dispose();
        _inner = null;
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
        _fd?.Dispose();
        _fd = null;
        _conn?.Dispose();
        _conn = null;
        _cts = null;
        if (State is CaptureState.Running or CaptureState.WaitingForPermission) SetState(CaptureState.Stopped);
    }
}

/// <summary>Creates capture sources from a profile's saved capture selection (platform specifics stay here).</summary>
public static class CaptureFactory
{
    public static bool IsWayland => Environment.GetEnvironmentVariable("XDG_SESSION_TYPE") == "wayland" || Environment.GetEnvironmentVariable("WAYLAND_DISPLAY") is { Length: > 0 };
    public static bool IsX11 => !IsWayland && Environment.GetEnvironmentVariable("DISPLAY") is { Length: > 0 };

    /// <summary>Video capture devices that can capture (metadata nodes are left out), with modes and current users.</summary>
    public static IReadOnlyList<CaptureDevice> VideoDevices() => CaptureDevices.List().Where(d => d.CanCapture).ToList();

    public static ICaptureSource Create(CaptureSelection s, Action<string?>? restoreTokenChanged = null)
    {
        int w = Math.Clamp(s.Width, 64, 3840), h = Math.Clamp(s.Height, 36, 2160), fps = Math.Clamp(s.Fps, 1, 60);
        switch (s.Kind)
        {
            case CaptureKind.Recording: return ProcessCaptureSource.Recording(s.Target, w, h, fps);
            case CaptureKind.ImageSequence: return ImageSequenceSource.FromDirectory(s.Target, fps, loop: true);
            case CaptureKind.Device:
                // Unplugged devices and crashed capture programs are retried; a busy device is explained, never taken over.
                return new RecoveringCaptureSource(() => ProcessCaptureSource.V4l2(s.Target, w, h, fps, s.DeviceMode), "capture device " + s.Target)
                {
                    ExplainError = e => CaptureDevices.Explain(e, s.Target),
                };
            default:
                if (IsX11 && s.Kind != CaptureKind.Window)
                {
                    string display = Environment.GetEnvironmentVariable("DISPLAY")!;
                    var screen = Avalonia.Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime { MainWindow: { } mw }
                        ? mw.Screens.Primary?.Bounds : null;
                    int sw = screen?.Width ?? 1920, sh = screen?.Height ?? 1080;
                    return ProcessCaptureSource.X11(display, 0, 0, sw, sh, w, h, fps);
                }
                var portal = new PortalCaptureSource(s.Kind == CaptureKind.Window, s.RestoreToken, w, h, fps);
                if (restoreTokenChanged is not null) portal.RestoreTokenChanged += restoreTokenChanged;
                return portal;
        }
    }

    public static string Describe(CaptureSelection s) => s.Kind switch
    {
        CaptureKind.Window => "a game window (chosen in the desktop's dialog)",
        CaptureKind.Monitor => "a screen (chosen in the desktop's dialog)",
        CaptureKind.Region => "an area of a screen",
        CaptureKind.Device => "capture device " + s.Target,
        CaptureKind.Recording => "recording " + Path.GetFileName(s.Target),
        _ => "images in " + Path.GetFileName(s.Target),
    } + $" at {s.Width}×{s.Height}, {s.Fps} fps";
}
