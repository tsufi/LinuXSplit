using System.Runtime.InteropServices;
using System.Text;

namespace LinuxSplit.Visual;

/// <summary>One capture mode of a device (pixel format, size, frame rate).</summary>
public sealed record DeviceMode(string FourCc, string FormatName, int Width, int Height, double Fps)
{
    public override string ToString() => $"{Width}×{Height} @ {Fps:0.##} fps ({FormatName})";
    /// <summary>Stored in <see cref="CaptureSelection.DeviceMode"/>: "1920x1080@60:MJPG".</summary>
    public string Key => $"{Width}x{Height}@{Fps:0.##}:{FourCc}";
}

/// <param name="UsedBy">Other processes that have the device open (name and PID), e.g. OBS.</param>
public sealed record CaptureDevice(string Path, string Name, string Driver, string Bus, bool CanCapture, bool IsLoopback,
    IReadOnlyList<DeviceMode> Modes, IReadOnlyList<(int Pid, string Name)> UsedBy, string? Error = null)
{
    /// <summary>OBS Studio's Virtual Camera (v4l2loopback): a shareable copy of OBS's output.</summary>
    public bool IsObsVirtualCamera => IsLoopback && Name.Contains("OBS", StringComparison.OrdinalIgnoreCase);
    public bool InUse => UsedBy.Count > 0;

    public string Describe() =>
        $"{Name} ({System.IO.Path.GetFileName(Path)})" +
        (IsObsVirtualCamera ? " — OBS Virtual Camera" : IsLoopback ? " — virtual camera" : "") +
        (InUse ? $" — in use by {string.Join(", ", UsedBy.Select(u => u.Name))}" : "");
}

/// <summary>
/// Video capture devices on Linux (V4L2): discovery through sysfs, capabilities and modes through read-only
/// ioctls (no streaming, so querying never disturbs another application), and which processes hold a device.
/// Other platforms report no devices until a backend exists (see ROADMAP Phase 15).
/// </summary>
public static class CaptureDevices
{
    public static IReadOnlyList<CaptureDevice> List(string sysRoot = "/sys/class/video4linux", string devRoot = "/dev", bool queryModes = true)
    {
        if (!OperatingSystem.IsLinux() || !Directory.Exists(sysRoot)) return [];
        var list = new List<CaptureDevice>();
        foreach (var dir in Directory.GetDirectories(sysRoot, "video*").Order(StringComparer.Ordinal))
        {
            string node = System.IO.Path.GetFileName(dir), path = System.IO.Path.Combine(devRoot, node);
            string name = ReadSys(System.IO.Path.Combine(dir, "name")) ?? node;
            var dev = queryModes && File.Exists(path) ? Query(path, name) : new CaptureDevice(path, name, "", "", true, name.Contains("Dummy", StringComparison.OrdinalIgnoreCase), [], []);
            list.Add(dev with { UsedBy = Holders(path) });
        }
        return list;
    }

    private static string? ReadSys(string file)
    {
        try { return File.Exists(file) ? File.ReadAllText(file).Trim() : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Processes of this user that have <paramref name="device"/> open (via /proc/*/fd), except LinuXSplit itself.</summary>
    public static IReadOnlyList<(int Pid, string Name)> Holders(string device)
    {
        var holders = new List<(int, string)>();
        if (!Directory.Exists("/proc")) return holders;
        foreach (var proc in Directory.EnumerateDirectories("/proc"))
        {
            if (!int.TryParse(System.IO.Path.GetFileName(proc), out int pid) || pid == Environment.ProcessId) continue;
            try
            {
                foreach (var fd in Directory.EnumerateFileSystemEntries(System.IO.Path.Combine(proc, "fd")))
                    if (new FileInfo(fd).LinkTarget == device)
                    {
                        holders.Add((pid, (ReadSys(System.IO.Path.Combine(proc, "comm")) ?? "?")));
                        break;
                    }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // other users' processes are not visible
        }
        return holders;
    }

    // ---- V4L2 ioctls (read-only queries) ----
    private const uint QueryCap = 0x80685600, EnumFmt = 0xC0405602, EnumFrameSizes = 0xC02C564A, EnumFrameIntervals = 0xC034564B;
    private const uint CapVideoCapture = 0x1, CapDeviceCaps = 0x80000000;

    [DllImport("libc", SetLastError = true)] private static extern int open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);
    [DllImport("libc", SetLastError = true)] private static extern int close(int fd);
    [DllImport("libc", SetLastError = true)] private static extern unsafe int ioctl(int fd, nuint request, byte* arg);

    private static unsafe bool Ioctl(int fd, uint request, byte[] buffer)
    {
        fixed (byte* p = buffer)
            for (int tries = 0; tries < 3; tries++)
            {
                if (ioctl(fd, request, p) == 0) return true;
                if (Marshal.GetLastPInvokeError() != 4) return false; // EINTR: retry
            }
        return false;
    }

    private static string Str(byte[] b, int offset, int length)
    {
        int end = Array.IndexOf(b, (byte)0, offset, length);
        return Encoding.UTF8.GetString(b, offset, (end < 0 ? offset + length : end) - offset).Trim();
    }

    private static uint U32(byte[] b, int o) => BitConverter.ToUInt32(b, o);
    private static void Put(byte[] b, int o, uint v) => BitConverter.TryWriteBytes(b.AsSpan(o), v);

    /// <summary>Capabilities and modes of one device (opened read-only and non-blocking; nothing is streamed).</summary>
    public static CaptureDevice Query(string path, string name)
    {
        int fd = open(path, 0x800 | 0x80000); // O_RDONLY | O_NONBLOCK | O_CLOEXEC
        if (fd < 0) return new(path, name, "", "", false, false, [], [], $"cannot open (error {Marshal.GetLastPInvokeError()})");
        try
        {
            var cap = new byte[104];
            if (!Ioctl(fd, QueryCap, cap)) return new(path, name, "", "", false, false, [], [], "not a V4L2 device");
            string driver = Str(cap, 0, 16), card = Str(cap, 16, 32), bus = Str(cap, 48, 32);
            uint caps = U32(cap, 84), deviceCaps = U32(cap, 88);
            uint effective = (caps & CapDeviceCaps) != 0 ? deviceCaps : caps;
            bool capture = (effective & CapVideoCapture) != 0;
            bool loopback = driver.Contains("loopback", StringComparison.OrdinalIgnoreCase);
            var modes = capture ? Modes(fd) : [];
            return new(path, card.Length > 0 ? card : name, driver, bus, capture, loopback, modes, []);
        }
        finally { close(fd); }
    }

    private static List<DeviceMode> Modes(int fd)
    {
        var modes = new List<DeviceMode>();
        for (uint f = 0; f < 32; f++)
        {
            var fmt = new byte[64];
            Put(fmt, 0, f); Put(fmt, 4, 1); // index, V4L2_BUF_TYPE_VIDEO_CAPTURE
            if (!Ioctl(fd, EnumFmt, fmt)) break;
            uint pix = U32(fmt, 44);
            string fourcc = Encoding.ASCII.GetString(BitConverter.GetBytes(pix)).TrimEnd('\0', ' ');
            string desc = Str(fmt, 12, 32);
            for (uint sIdx = 0; sIdx < 64; sIdx++)
            {
                var size = new byte[44];
                Put(size, 0, sIdx); Put(size, 4, pix);
                if (!Ioctl(fd, EnumFrameSizes, size)) break;
                uint type = U32(size, 8);
                // Stepwise/continuous ranges: offer the maximum size (FFmpeg scales down anyway).
                int w = (int)(type == 1 ? U32(size, 12) : U32(size, 16)), h = (int)(type == 1 ? U32(size, 16) : U32(size, 24));
                var fpsList = new List<double>();
                for (uint iIdx = 0; iIdx < 32; iIdx++)
                {
                    var ival = new byte[52];
                    Put(ival, 0, iIdx); Put(ival, 4, pix); Put(ival, 8, (uint)w); Put(ival, 12, (uint)h);
                    if (!Ioctl(fd, EnumFrameIntervals, ival)) break;
                    uint num = U32(ival, 20), den = U32(ival, 24);
                    if (num > 0) fpsList.Add(Math.Round((double)den / num, 2));
                    if (U32(ival, 16) != 1) break; // continuous/stepwise: the first entry is the fastest
                }
                if (fpsList.Count == 0) fpsList.Add(30);
                foreach (var fps in fpsList.Distinct()) modes.Add(new DeviceMode(fourcc, desc, w, h, fps));
                if (type != 1) break;
            }
        }
        return modes.OrderByDescending(m => m.Width * m.Height).ThenByDescending(m => m.Fps).ToList();
    }

    /// <summary>FFmpeg's input format name for a V4L2 fourcc (null: let FFmpeg choose).</summary>
    public static string? FfmpegInputFormat(string fourcc) => fourcc switch
    {
        "MJPG" => "mjpeg", "YUYV" => "yuyv422", "UYVY" => "uyvy422", "NV12" => "nv12", "YU12" => "yuv420p", "H264" => "h264", "RGB3" => "rgb24", "BGR3" => "bgr24",
        _ => null,
    };

    /// <summary>Turns a capture program's error into an explanation with the alternatives (never takes a device over).</summary>
    public static string Explain(string? error, string device)
    {
        if (error is null) return "the capture stopped";
        if (error.Contains("Device or resource busy", StringComparison.OrdinalIgnoreCase) || error.Contains("EBUSY", StringComparison.Ordinal))
        {
            var holders = Holders(device);
            string who = holders.Count > 0 ? string.Join(", ", holders.Select(h => $"{h.Name} (PID {h.Pid})")) : "another application";
            return $"{device} is in use by {who}. LinuXSplit does not take a device over. Alternatives: in OBS, start the Virtual Camera " +
                   "and choose \"OBS Virtual Camera\" here; or capture the OBS preview/projector window through the desktop portal; or close the other application.";
        }
        if (error.Contains("No such file or directory", StringComparison.OrdinalIgnoreCase) || error.Contains("No such device", StringComparison.OrdinalIgnoreCase))
            return $"{device} is not connected (unplugged?). LinuXSplit retries automatically while Visual mode runs.";
        if (error.Contains("Permission denied", StringComparison.OrdinalIgnoreCase))
            return $"No permission to open {device}. Your user usually needs to be in the 'video' group.";
        return error;
    }
}

/// <summary>
/// Wraps a live source and starts it again after it was interrupted (device unplugged and plugged in again, capture
/// program crashed), with a growing delay. While reconnecting the state is Interrupted, so nothing is triggered.
/// </summary>
public sealed class RecoveringCaptureSource : CaptureSourceBase
{
    private readonly Func<ICaptureSource> _factory;
    private readonly TimeSpan _firstDelay, _maxDelay;
    private ICaptureSource? _inner;
    private CancellationTokenSource? _cts;
    private readonly object _lock = new();

    public RecoveringCaptureSource(Func<ICaptureSource> factory, string description, TimeSpan? firstDelay = null, TimeSpan? maxDelay = null)
    {
        _factory = factory;
        Description = description;
        _firstDelay = firstDelay ?? TimeSpan.FromSeconds(2);
        _maxDelay = maxDelay ?? TimeSpan.FromSeconds(15);
    }

    public override string Description { get; }
    public int Reconnects { get; private set; }
    public override int? HelperProcessId => (_inner as CaptureSourceBase)?.HelperProcessId;
    /// <summary>Maps the inner source's error to a user-facing explanation (e.g. <see cref="CaptureDevices.Explain"/>).</summary>
    public Func<string?, string>? ExplainError { get; set; }

    public override void Start()
    {
        lock (_lock)
        {
            if (_cts is not null) return;
            _cts = new CancellationTokenSource();
        }
        StartInner();
    }

    private void StartInner()
    {
        ICaptureSource inner;
        lock (_lock)
        {
            if (_cts is null || _cts.IsCancellationRequested) return;
            _inner?.Dispose();
            _inner = inner = _factory();
        }
        inner.FrameArrived += () => { if (inner.Latest is { } f && ReferenceEquals(inner, _inner)) Publish(f.Image); };
        inner.StateChanged += s => OnInner(inner, s);
        inner.Start();
    }

    private void OnInner(ICaptureSource inner, CaptureState s)
    {
        if (!ReferenceEquals(inner, _inner)) return;
        if (s == CaptureState.Running) { SetState(CaptureState.Running); return; }
        if (s is CaptureState.Stopped or CaptureState.Ended or CaptureState.Denied) { SetState(s, inner.Error); return; } // final: no retry
        var token = _cts?.Token ?? new CancellationToken(true);
        if (token.IsCancellationRequested) return;
        var delay = TimeSpan.FromTicks(Math.Min(_maxDelay.Ticks, _firstDelay.Ticks * (1L << Math.Min(Reconnects, 4))));
        string why = ExplainError?.Invoke(inner.Error) ?? inner.Error ?? "source lost";
        SetState(CaptureState.Interrupted, $"{why} — retrying in {delay.TotalSeconds:0} s");
        Reconnects++;
        _ = Task.Delay(delay, token).ContinueWith(t => { if (!t.IsCanceled) StartInner(); }, TaskScheduler.Default);
    }

    public override void Stop()
    {
        ICaptureSource? inner;
        lock (_lock) { _cts?.Cancel(); inner = _inner; _inner = null; }
        inner?.Dispose();
        if (State is CaptureState.Running or CaptureState.Interrupted or CaptureState.WaitingForPermission) SetState(CaptureState.Stopped);
    }
}
