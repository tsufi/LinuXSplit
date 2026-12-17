using System.Diagnostics;

namespace LinuxSplit.Visual;

public enum CaptureState
{
    Idle,
    /// <summary>Waiting for the user to choose/allow a source (desktop portal dialog).</summary>
    WaitingForPermission,
    Running,
    /// <summary>The user or the system refused capture.</summary>
    Denied,
    /// <summary>The source disappeared (window closed, device unplugged, capture process died).</summary>
    Interrupted,
    /// <summary>A recording or image sequence reached its end.</summary>
    Ended,
    Failed,
    Stopped,
}

/// <summary>One captured frame. <see cref="Timestamp"/> is monotonic (Stopwatch time of arrival).</summary>
public sealed record CaptureFrame(RgbaImage Image, long Sequence, TimeSpan Timestamp);

/// <summary>
/// A video source. Shared recognition code only sees this interface; platform specifics (portals, X11, V4L2) live
/// in the implementations. Sources keep only the latest frame (older frames are dropped, never queued).
/// </summary>
public interface ICaptureSource : IDisposable
{
    string Description { get; }
    CaptureState State { get; }
    string? Error { get; }
    /// <summary>Latest frame (null before the first). Reading does not consume it.</summary>
    CaptureFrame? Latest { get; }
    /// <summary>Raised on a worker thread for every new frame (cheap: used to wake the recognition loop).</summary>
    event Action? FrameArrived;
    event Action<CaptureState>? StateChanged;
    void Start();
    void Stop();
}

public abstract class CaptureSourceBase : ICaptureSource
{
    private CaptureFrame? _latest;
    private long _sequence;
    private CaptureState _state = CaptureState.Idle;

    public abstract string Description { get; }
    public CaptureState State => _state;
    public string? Error { get; protected set; }
    public CaptureFrame? Latest => Volatile.Read(ref _latest);
    public event Action? FrameArrived;
    public event Action<CaptureState>? StateChanged;
    /// <summary>External helper process doing the capture (for CPU diagnostics), if any.</summary>
    public virtual int? HelperProcessId => null;
    /// <summary>Frames delivered (for diagnostics and tests).</summary>
    public long FrameCount => Interlocked.Read(ref _sequence);

    protected void Publish(RgbaImage image)
    {
        long seq = Interlocked.Increment(ref _sequence);
        Volatile.Write(ref _latest, new CaptureFrame(image, seq, Stopwatch.GetElapsedTime(0)));
        FrameArrived?.Invoke();
    }

    protected void SetState(CaptureState state, string? error = null)
    {
        if (error is not null) Error = error;
        if (_state == state) return;
        _state = state;
        StateChanged?.Invoke(state);
    }

    public abstract void Start();
    public abstract void Stop();
    public void Dispose() { Stop(); GC.SuppressFinalize(this); }
}

/// <summary>Frames from memory or a directory of PNG files, played at a fixed rate (tests, dry runs, offline checks).</summary>
public sealed class ImageSequenceSource : CaptureSourceBase
{
    private readonly IReadOnlyList<Func<RgbaImage>> _frames;
    private readonly double _fps;
    private CancellationTokenSource? _cts;
    private Thread? _thread;

    public ImageSequenceSource(IReadOnlyList<RgbaImage> frames, double fps = 30, bool loop = false, string name = "image sequence")
        : this(frames.Select(f => (Func<RgbaImage>)(() => f)).ToList(), fps, loop, name) { }

    private ImageSequenceSource(IReadOnlyList<Func<RgbaImage>> frames, double fps, bool loop, string name)
    {
        _frames = frames;
        _fps = Math.Clamp(fps, 0.1, 240);
        Loop = loop;
        Description = name;
    }

    /// <summary>PNG files of a directory in name order (loaded lazily, one at a time).</summary>
    public static ImageSequenceSource FromDirectory(string dir, double fps = 30, bool loop = false)
    {
        var files = Directory.GetFiles(dir, "*.png").Order(StringComparer.Ordinal).ToList();
        if (files.Count == 0) throw new FileNotFoundException("The folder contains no PNG images.", dir);
        return new ImageSequenceSource(files.Select(f => (Func<RgbaImage>)(() => RgbaImage.LoadPng(f))).ToList(), fps, loop, "images in " + Path.GetFileName(dir));
    }

    public bool Loop { get; }
    public override string Description { get; }

    private bool _stopped;

    public override void Start()
    {
        if (_thread is not null || _stopped) return;
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        SetState(CaptureState.Running);
        _thread = new Thread(() =>
        {
            var interval = TimeSpan.FromSeconds(1 / _fps);
            var next = Stopwatch.GetTimestamp();
            try
            {
                do
                {
                    foreach (var f in _frames)
                    {
                        if (token.IsCancellationRequested) return;
                        Publish(f());
                        next += (long)(interval.TotalSeconds * Stopwatch.Frequency);
                        var wait = Stopwatch.GetElapsedTime(Stopwatch.GetTimestamp(), next);
                        if (wait > TimeSpan.Zero && token.WaitHandle.WaitOne(wait)) return;
                    }
                } while (Loop);
                SetState(CaptureState.Ended);
            }
            catch (Exception ex) when (ex is IOException or ImageFormatException) { SetState(CaptureState.Failed, ex.Message); }
        }) { IsBackground = true, Name = "lxs-image-sequence" };
        _thread.Start();
    }

    public override void Stop()
    {
        _stopped = true;
        _cts?.Cancel();
        _thread?.Join(2000);
        _thread = null;
        if (State is CaptureState.Running) SetState(CaptureState.Stopped);
    }
}

/// <summary>
/// Frames from an external capture program (FFmpeg or GStreamer) that writes raw RGBA frames of a fixed size to
/// its standard output. Programs are started directly (never through a shell) with an argument list; nothing
/// is written to disk. Linux backends: recordings and V4L2 devices (FFmpeg), X11 (FFmpeg x11grab), Wayland
/// screen casts (GStreamer pipewiresrc with the desktop portal's PipeWire stream).
/// </summary>
public sealed class ProcessCaptureSource : CaptureSourceBase
{
    private readonly string _program;
    private readonly IReadOnlyList<string> _args;
    private readonly int _inheritFd;
    private Process? _process;
    private Thread? _reader;
    private volatile bool _stopping;
    private readonly List<string> _stderr = [];
    private static readonly object LaunchLock = new();

    public ProcessCaptureSource(string description, string program, IReadOnlyList<string> args, int width, int height, CaptureState endState = CaptureState.Interrupted, int inheritFd = -1)
    {
        Description = description;
        _program = program;
        _args = args;
        Width = width;
        Height = height;
        EndState = endState;
        _inheritFd = inheritFd;
    }

    public override string Description { get; }
    public int Width { get; }
    public int Height { get; }
    /// <summary>State when the program exits on its own (Ended for recordings, Interrupted for live sources).</summary>
    public CaptureState EndState { get; }
    public IReadOnlyList<string> Arguments => _args;
    public string Program => _program;
    public IReadOnlyList<string> Diagnostics { get { lock (_stderr) return [.. _stderr]; } }

    /// <summary>Full path of a tool on PATH, or null.</summary>
    public static string? FindTool(string name)
    {
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            string p = Path.Combine(dir, name);
            if (File.Exists(p)) return p;
        }
        return null;
    }

    private static List<string> FfmpegOutput(int w, int h, int fps, string? extraFilter = null) =>
    [
        "-an", "-sn", "-dn",
        "-vf", $"{(extraFilter is null ? "" : extraFilter + ",")}fps={fps},scale={w}:{h}:flags=area,format=rgba",
        "-f", "rawvideo", "-pix_fmt", "rgba", "pipe:1",
    ];

    private static string Ffmpeg() => FindTool("ffmpeg") ?? throw new InvalidOperationException("FFmpeg is not installed; it is needed for this capture source.");

    /// <summary>Plays a recorded video in real time (or as fast as possible with <paramref name="realtime"/> false).</summary>
    public static ProcessCaptureSource Recording(string file, int w, int h, int fps, bool realtime = true)
    {
        if (!File.Exists(file)) throw new FileNotFoundException("The recording does not exist.", file);
        var args = new List<string> { "-hide_banner", "-loglevel", "error", "-nostdin" };
        if (realtime) args.Add("-re");
        args.AddRange(["-i", file]);
        args.AddRange(FfmpegOutput(w, h, fps));
        return new("recording " + Path.GetFileName(file), Ffmpeg(), args, w, h, CaptureState.Ended);
    }

    /// <summary>A V4L2 video device (USB/HDMI capture card, webcam), Linux.</summary>
    public static ProcessCaptureSource V4l2(string device, int w, int h, int fps, string deviceMode = "")
    {
        if (!device.StartsWith("/dev/video", StringComparison.Ordinal) || device.Contains("..")) throw new ArgumentException("Not a video device path.");
        var args = new List<string> { "-hide_banner", "-loglevel", "error", "-nostdin", "-f", "v4l2" };
        // Input mode chosen from the device's capabilities, e.g. "1920x1080@60:MJPG" (validated: digits and a fourcc only).
        var m = System.Text.RegularExpressions.Regex.Match(deviceMode, @"^(\d{2,5})x(\d{2,5})@(\d{1,3}(?:\.\d{1,2})?):([A-Z0-9]{3,4})$");
        if (m.Success)
        {
            if (CaptureDevices.FfmpegInputFormat(m.Groups[4].Value) is { } format) args.AddRange(["-input_format", format]);
            args.AddRange(["-video_size", $"{m.Groups[1].Value}x{m.Groups[2].Value}", "-framerate", m.Groups[3].Value]);
        }
        args.AddRange(["-i", device, .. FfmpegOutput(w, h, fps)]);
        return new("capture device " + device, Ffmpeg(), args, w, h);
    }

    /// <summary>An X11 screen area (X11 sessions only; Wayland uses the portal).</summary>
    public static ProcessCaptureSource X11(string display, int x, int y, int areaW, int areaH, int w, int h, int fps)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(display, @"^[A-Za-z0-9.\-]*:\d+(\.\d+)?$")) throw new ArgumentException("Invalid X11 display.");
        return new($"X11 area {areaW}×{areaH} at {x},{y}", Ffmpeg(),
            ["-hide_banner", "-loglevel", "error", "-nostdin", "-f", "x11grab", "-draw_mouse", "0", "-framerate", fps.ToString(), "-video_size", $"{areaW}x{areaH}",
             "-i", $"{display}+{x},{y}", .. FfmpegOutput(w, h, fps)], w, h);
    }

    /// <summary>A PipeWire screen-cast stream granted by the desktop portal (Wayland). <paramref name="fd"/> is the portal's PipeWire remote.</summary>
    public static ProcessCaptureSource PipeWire(uint node, int fd, int w, int h, int fps)
    {
        string gst = FindTool("gst-launch-1.0") ?? throw new InvalidOperationException("GStreamer (gst-launch-1.0 with the PipeWire plugin) is not installed; it is needed for Wayland screen capture.");
        var args = new List<string> { "-q", "pipewiresrc", $"fd={fd}", $"path={node}", "do-timestamp=true", "keepalive-time=1000", "!", "videoconvert", "!" };
        args.AddRange(["videorate", "drop-only=true", "!", "videoscale", "!", $"video/x-raw,format=RGBA,width={w},height={h},framerate={fps}/1", "!", "fdsink", "fd=1", "sync=false"]);
        return new("screen cast (portal)", gst, args, w, h, CaptureState.Interrupted, fd);
    }

    public override void Start()
    {
        if (_process is not null) return;
        _stopping = false;
        var psi = new ProcessStartInfo(_program) { RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, UseShellExecute = false };
        foreach (var a in _args) psi.ArgumentList.Add(a);
        try
        {
            lock (LaunchLock)
            {
                // The portal's PipeWire fd must survive exec for pipewiresrc fd=N; it is inheritable only during the launch.
                if (_inheritFd >= 0) Native.SetCloseOnExec(_inheritFd, false);
                try { _process = Process.Start(psi) ?? throw new InvalidOperationException("Could not start " + _program); }
                finally { if (_inheritFd >= 0) Native.SetCloseOnExec(_inheritFd, true); }
            }
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            SetState(CaptureState.Failed, ex.Message);
            return;
        }
        var p = _process;
        p.ErrorDataReceived += (_, e) => { if (e.Data is { Length: > 0 } line) lock (_stderr) { _stderr.Add(line); if (_stderr.Count > 50) _stderr.RemoveAt(0); } };
        p.BeginErrorReadLine();
        SetState(CaptureState.Running);
        _reader = new Thread(() => ReadFrames(p)) { IsBackground = true, Name = "lxs-capture-reader" };
        _reader.Start();
    }

    private void ReadFrames(Process p)
    {
        int size = Width * Height * 4;
        var stream = p.StandardOutput.BaseStream;
        try
        {
            while (!_stopping)
            {
                var buffer = new byte[size];
                int read = 0;
                while (read < size)
                {
                    int n = stream.Read(buffer, read, size - read);
                    if (n == 0) break;
                    read += n;
                }
                if (read < size) break; // end of stream (a partial frame is discarded)
                Publish(new RgbaImage(Width, Height, buffer));
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException) { if (!_stopping) Error = ex.Message; }
        if (_stopping) return;
        try { p.WaitForExit(2000); } catch (InvalidOperationException) { }
        string? err;
        lock (_stderr) err = _stderr.LastOrDefault();
        bool clean = p.HasExited && p.ExitCode == 0;
        SetState(clean ? EndState : CaptureState.Interrupted, clean ? null : err ?? $"{Path.GetFileName(_program)} stopped (exit code {(p.HasExited ? p.ExitCode : -1)})");
    }

    public override void Stop()
    {
        _stopping = true;
        if (_process is { } p)
        {
            try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            try { p.WaitForExit(3000); } catch (InvalidOperationException) { }
            p.Dispose();
        }
        _process = null;
        _reader?.Join(3000);
        _reader = null;
        if (State is CaptureState.Running or CaptureState.WaitingForPermission) SetState(CaptureState.Stopped);
    }

    public override int? HelperProcessId => ProcessId;

    /// <summary>Process ID of the capture program (tests check that stopping ends it).</summary>
    public int? ProcessId { get { try { return _process?.Id; } catch (InvalidOperationException) { return null; } } }

    private static class Native
    {
        [System.Runtime.InteropServices.DllImport("libc", SetLastError = true)]
        private static extern int fcntl(int fd, int cmd, int arg);
        private const int F_GETFD = 1, F_SETFD = 2, FD_CLOEXEC = 1;

        public static void SetCloseOnExec(int fd, bool on)
        {
            if (!OperatingSystem.IsLinux() && !OperatingSystem.IsFreeBSD()) return;
            int flags = fcntl(fd, F_GETFD, 0);
            if (flags < 0) return;
            fcntl(fd, F_SETFD, on ? flags | FD_CLOEXEC : flags & ~FD_CLOEXEC);
        }
    }
}
