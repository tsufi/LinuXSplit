using System.Diagnostics;

namespace LinuxSplit.Visual;

/// <summary>
/// One running visual autosplitter: a capture source, the recognition loop and the rule engine. Only the latest
/// frame is analysed (older ones are dropped), at most at the profile's detection rate. Frames are only analysed
/// while the source is Running and fresh; any other state (denied, interrupted, stale, ended) invalidates partial
/// confirmations, so it can never trigger a timer action. Disposing stops the capture program and the loop.
/// </summary>
public sealed class VisualSession : IDisposable
{
    private readonly object _lock = new();
    private readonly AutoResetEvent _wake = new(false);
    private readonly CancellationTokenSource _cts = new();
    private readonly List<string> _log = [];
    private readonly List<TriggerRecord> _triggers = [];
    private readonly IActionSink _sink;
    private Thread? _thread;
    private long _lastSequence;
    // Frames up to this sequence were captured before the last capture state change (an interruption, a denial):
    // they are never analysed afterwards, so they cannot confirm a match together with frames from after it.
    private long _capturedBeforeChange;
    private bool _stale;
    private long _processed, _dropped;
    private double _avgMs, _peakMs, _latency, _latencyPeak, _lastTriggerLatency;
    private int _interruptions;
    private readonly Dictionary<string, double> _ruleMs = [];
    private (TimeSpan At, long Captured, long Analysed, TimeSpan Cpu)? _sample;
    private PerformanceStats _stats = PerformanceStats.Empty;

    public VisualSession(VisualProfile profile, Func<string, RgbaImage?> assets, ICaptureSource source, IActionSink sink, bool dryRun, IOcrEngine? ocr = null)
    {
        Profile = profile;
        Source = source;
        _sink = sink;
        DryRun = dryRun;
        Engine = new VisualRuleEngine(profile, new FrameAnalyzer(assets, ocr, profile.Local.Calibration), dryRun);
    }

    public VisualProfile Profile { get; private set; }
    public ICaptureSource Source { get; }
    public VisualRuleEngine Engine { get; }
    public bool DryRun { get; }
    /// <summary>A frame older than this is stale and is not analysed.</summary>
    public TimeSpan StaleAfter { get; set; } = TimeSpan.FromSeconds(2);
    /// <summary>Stops analysing (preview pause); the source keeps delivering frames.</summary>
    public bool RecognitionPaused { get; set; }
    /// <summary>Part of the captured picture that is analysed (Region capture), normalized.</summary>
    public NormRect CaptureArea { get; set; } = NormRect.Full;
    public bool Running => _thread is not null && !_cts.IsCancellationRequested;

    public event Action<FrameReport>? Reported;
    public event Action<TriggerRecord>? Triggered;
    public event Action<string>? Logged;

    public FrameReport? LastReport { get; private set; }
    public CaptureFrame? LastFrame => Source.Latest;
    public long ProcessedFrames => Interlocked.Read(ref _processed);
    public long DroppedFrames => Interlocked.Read(ref _dropped);
    public double AverageMs { get { lock (_lock) return _avgMs; } }
    public IReadOnlyList<string> LogLines { get { lock (_log) return [.. _log]; } }
    public IReadOnlyList<TriggerRecord> Triggers { get { lock (_triggers) return [.. _triggers]; } }

    private bool _disposed;

    /// <summary>Starts capture and recognition. Does nothing after <see cref="Dispose"/> (a stop that wins a race with the start leaves nothing running).</summary>
    public void Start()
    {
        lock (_startLock)
        {
            if (_thread is not null || _disposed) return;
            StartLocked();
        }
    }

    private readonly object _startLock = new();

    private void StartLocked()
    {
        Source.StateChanged += OnSourceState;
        Source.FrameArrived += OnFrame;
        Log($"{(DryRun ? "dry run" : "live")}: {Profile.Manifest.Name} on {Source.Description}, {Profile.Settings.DetectionFps} fps");
        _thread = new Thread(Loop) { IsBackground = true, Name = "lxs-visual-recognition" };
        _thread.Start();
        Source.Start();
    }

    private void OnFrame() => _wake.Set();

    private void OnSourceState(CaptureState state)
    {
        if (state is CaptureState.Interrupted or CaptureState.Denied or CaptureState.Failed) Interlocked.Increment(ref _interruptions);
        lock (_lock)
        {
            Engine.Invalidate();
            _capturedBeforeChange = Source.Latest?.Sequence ?? 0;
        }
        Log($"capture {state.ToString().ToLowerInvariant()}{(Source.Error is { } e && state != CaptureState.Running ? ": " + e : "")}");
        _wake.Set();
    }

    /// <summary>Applies edited rules, settings or calibration while running.</summary>
    public void UpdateProfile(VisualProfile profile)
    {
        lock (_lock)
        {
            Profile = profile;
            Engine.Analyzer.Calibration = profile.Local.Calibration;
            Engine.UpdateProfile(profile);
        }
    }

    private void Loop()
    {
        var token = _cts.Token;
        long lastProcessed = 0;
        while (!token.IsCancellationRequested)
        {
            int fps = Math.Clamp(Profile.Local.Effective(Profile.Settings).Fps, 1, 120);
            _wake.WaitOne(TimeSpan.FromMilliseconds(Math.Max(50, 1000 / fps)));
            if (token.IsCancellationRequested) break;
            if (Source.State != CaptureState.Running || RecognitionPaused) continue;
            var frame = Source.Latest;
            if (frame is null || frame.Sequence == _lastSequence) { CheckStale(frame); continue; }
            if (CheckStale(frame)) continue;
            // Rate limit: analyse at most `fps` frames per second; frames in between are dropped (never queued).
            long now = Stopwatch.GetTimestamp();
            if (lastProcessed != 0 && Stopwatch.GetElapsedTime(lastProcessed, now) < TimeSpan.FromSeconds(1.0 / fps) * 0.9) continue;
            if (_lastSequence > 0 && frame.Sequence > _lastSequence + 1) Interlocked.Add(ref _dropped, frame.Sequence - _lastSequence - 1);
            _lastSequence = frame.Sequence;
            lastProcessed = now;
            Analyse(frame);
        }
    }

    private bool CheckStale(CaptureFrame? frame)
    {
        bool stale = frame is not null && Stopwatch.GetElapsedTime(0) - frame.Timestamp > StaleAfter;
        if (stale && !_stale) { lock (_lock) Engine.Invalidate(); Log("capture is stale (no new frames): recognition paused"); }
        if (!stale && _stale && frame is not null) Log("capture resumed");
        _stale = stale;
        return stale;
    }

    private void Analyse(CaptureFrame frame)
    {
        FrameReport report;
        lock (_lock)
        {
            if (frame.Sequence <= _capturedBeforeChange) return; // fetched just before a state change
            var img = CaptureArea != NormRect.Full && CaptureArea.IsValid ? frame.Image.Crop(CaptureArea) : frame.Image;
            int aw = Profile.Local.Effective(Profile.Settings).Width;
            if (aw > 0 && img.Width > aw) img = img.Resize(aw, Math.Max(1, (int)Math.Round((double)img.Height * aw / img.Width)));
            try { report = Engine.Process(img, frame.Timestamp, _sink); }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or ImageFormatException)
            {
                Log("recognition error: " + ex.Message);
                return;
            }
            _avgMs = _processed == 0 ? report.ProcessingMs : _avgMs * 0.9 + report.ProcessingMs * 0.1;
            _peakMs = Math.Max(_peakMs * 0.995, report.ProcessingMs); // slowly decaying peak
            double age = (Stopwatch.GetElapsedTime(0) - frame.Timestamp).TotalMilliseconds;
            _latency = _processed == 0 ? age : _latency * 0.9 + age * 0.1;
            _latencyPeak = Math.Max(_latencyPeak * 0.995, age);
            foreach (var r in report.Rules) _ruleMs[r.Name] = _ruleMs.TryGetValue(r.Name, out var v) ? v * 0.9 + r.Ms * 0.1 : r.Ms;
            if (report.Trigger is { } tr) _lastTriggerLatency = age + tr.LatencyMs; // capture → action
        }
        Interlocked.Increment(ref _processed);
        LastReport = report;
        if (report.Trigger is { } t)
        {
            lock (_triggers) { _triggers.Add(t); if (_triggers.Count > 200) _triggers.RemoveAt(0); }
            Log($"{(t.DryRun ? "[dry run] " : "")}{t.RuleName}: {t.Action} — {t.Outcome} ({t.Confidence:P0})");
            Triggered?.Invoke(t);
        }
        Reported?.Invoke(report);
    }

    /// <summary>
    /// Capture and recognition performance, averaged over at least one second (call it periodically, e.g. from a
    /// UI timer). CPU is the share of one core used by LinuXSplit plus the capture helper process.
    /// </summary>
    public PerformanceStats Stats()
    {
        var now = Stopwatch.GetElapsedTime(0);
        long captured = Source.Latest?.Sequence ?? 0, analysed = ProcessedFrames;
        var cpu = Environment.ProcessorCount > 0 ? Process.GetCurrentProcess().TotalProcessorTime + HelperCpu() : TimeSpan.Zero;
        lock (_lock)
        {
            if (_sample is { } s && now - s.At >= TimeSpan.FromSeconds(1))
            {
                double secs = (now - s.At).TotalSeconds;
                _stats = new PerformanceStats(
                    (captured - s.Captured) / secs, (analysed - s.Analysed) / secs, _latency, _latencyPeak, _avgMs, _peakMs, _lastTriggerLatency,
                    analysed, DroppedFrames, _interruptions, (cpu - s.Cpu).TotalSeconds / secs * 100,
                    _ruleMs.OrderByDescending(r => r.Value).Take(5).Select(r => (r.Key, r.Value)).ToList());
                _sample = (now, captured, analysed, cpu);
            }
            else if (_sample is null) _sample = (now, captured, analysed, cpu);
            if (ReferenceEquals(_stats, PerformanceStats.Empty) || _stats.CaptureFps is double.NaN)
                // Rates need one full second; times are available at once.
                _stats = PerformanceStats.Empty with { CaptureFps = double.NaN, AnalysisFps = double.NaN, CaptureToAnalysisMs = _latency, CaptureToAnalysisPeakMs = _latencyPeak,
                    ProcessingAvgMs = _avgMs, ProcessingPeakMs = _peakMs, LastTriggerLatencyMs = _lastTriggerLatency, CpuPercent = double.NaN };
            return _stats with { Analysed = analysed, Dropped = DroppedFrames, Interruptions = _interruptions };
        }
    }

    private TimeSpan HelperCpu()
    {
        if ((Source as CaptureSourceBase)?.HelperProcessId is not { } pid || !OperatingSystem.IsLinux()) return TimeSpan.Zero;
        try
        {
            var stat = File.ReadAllText($"/proc/{pid}/stat");
            var f = stat[(stat.LastIndexOf(')') + 2)..].Split(' ');
            return TimeSpan.FromSeconds((double.Parse(f[11]) + double.Parse(f[12])) / 100.0); // utime + stime in clock ticks (100 Hz)
        }
        catch (Exception ex) when (ex is IOException or FormatException or IndexOutOfRangeException or UnauthorizedAccessException) { return TimeSpan.Zero; }
    }

    public void Log(string line)
    {
        string stamped = $"{DateTime.Now:HH:mm:ss.fff} {line}";
        lock (_log) { _log.Add(stamped); if (_log.Count > 500) _log.RemoveAt(0); }
        Logged?.Invoke(stamped);
    }

    public string Status()
    {
        var s = Source.State;
        string state = s switch
        {
            CaptureState.Running when _stale => "capture stale (no new frames)",
            CaptureState.Running => RecognitionPaused ? "paused" : $"running, {ProcessedFrames} frames analysed ({AverageMs:0.0} ms each), {DroppedFrames} dropped",
            CaptureState.WaitingForPermission => "waiting for capture permission",
            CaptureState.Denied => "capture was refused",
            CaptureState.Interrupted => "capture interrupted: " + (Source.Error ?? "source lost"),
            CaptureState.Ended => "recording ended",
            CaptureState.Failed => "capture failed: " + Source.Error,
            _ => s.ToString().ToLowerInvariant(),
        };
        return $"{(DryRun ? "Dry run" : "Live")} — {Source.Description}: {state}";
    }

    public void Dispose()
    {
        lock (_startLock)
        {
            if (_disposed) return;
            _disposed = true;
        }
        _cts.Cancel();
        _wake.Set();
        Source.StateChanged -= OnSourceState;
        Source.FrameArrived -= OnFrame;
        Source.Stop();
        _thread?.Join(3000);
        _thread = null;
        Source.Dispose();
        lock (_lock) Engine.Invalidate();
        Log("stopped; capture and recognition resources released");
    }
}

/// <param name="CaptureToAnalysisMs">Age of a frame when its analysis starts (average and slowly decaying peak).</param>
/// <param name="LastTriggerLatencyMs">From frame arrival to the executed action, for the last trigger.</param>
public sealed record PerformanceStats(double CaptureFps, double AnalysisFps, double CaptureToAnalysisMs, double CaptureToAnalysisPeakMs,
    double ProcessingAvgMs, double ProcessingPeakMs, double LastTriggerLatencyMs, long Analysed, long Dropped, int Interruptions, double CpuPercent,
    IReadOnlyList<(string Rule, double Ms)> SlowestRules)
{
    public static readonly PerformanceStats Empty = new(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, []);

    public override string ToString() =>
        (double.IsNaN(CaptureFps) ? "capture and analysis rates: measuring…\n" : $"capture {CaptureFps:0.0} fps, analysis {AnalysisFps:0.0} fps, CPU {CpuPercent:0}% of one core\n") +
        $"frame age at analysis {CaptureToAnalysisMs:0} ms (peak {CaptureToAnalysisPeakMs:0}), processing {ProcessingAvgMs:0.0} ms (peak {ProcessingPeakMs:0.0})\n" +
        $"last trigger {LastTriggerLatencyMs:0} ms after the frame arrived; analysed {Analysed}, dropped {Dropped}, interruptions {Interruptions}" +
        (SlowestRules.Count > 0 ? "\nslowest rules: " + string.Join(", ", SlowestRules.Select(r => $"{r.Rule} {r.Ms:0.0} ms")) : "");
}
