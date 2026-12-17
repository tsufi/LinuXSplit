using LinuxSplit.Timing;

namespace LinuxSplit.Layout;

/// <summary>
/// Plays a sound file (the platform part of Sound Effects). One sound at a time: <see cref="Play"/> stops the previous
/// sound first, as LiveSplit's Sound Effects does. Implementations must not block for long and must release everything
/// on <see cref="IDisposable.Dispose"/>.
/// </summary>
public interface ISoundOutput : IDisposable
{
    /// <summary>A short description for logs and the Layout Editor ("pw-play", "none").</summary>
    string Name { get; }
    bool Available { get; }
    /// <summary>Plays <paramref name="path"/> at <paramref name="volume"/> (0-1), stopping the sound before it.</summary>
    void Play(string path, double volume);
    void Stop();
}

/// <summary>An output that plays nothing (no audio player found, or tests).</summary>
public sealed class SilentSoundOutput : ISoundOutput
{
    public string Name => "none";
    public bool Available => false;
    public void Play(string path, double volume) { }
    public void Stop() { }
    public void Dispose() { }
}

/// <summary>
/// LiveSplit's Sound Effects (State_OnStart, OnSplit, OnSkipSplit, OnUndoSplit, OnPause, OnResume, OnReset) driven only
/// by the timer engine's events: one instance per app, subscribed once, so open displays, previews and replays never
/// play anything. Requests go to one background worker through a single slot (the newest request wins), so a timer
/// command never waits for audio and nothing queues up.
/// </summary>
public sealed class SoundEffects : IDisposable
{
    private const int MaxReportedMissing = 64;
    private ISoundOutput _output;
    private readonly Func<LayoutDocument?> _layout;
    private readonly Func<int> _segmentCount;
    private readonly Action<string>? _log;
    private readonly object _gate = new();
    private readonly HashSet<string> _reportedMissing = [];
    private PlayRequest? _pending;
    private Thread? _worker;
    private readonly AutoResetEvent _signal = new(false);
    private bool _disposed;

    private sealed record PlayRequest(IReadOnlyList<string> Files, double Volume, SoundEvent Event, bool Stop = false);

    /// <param name="layout">The applied layout (not an unsaved editor preview).</param>
    /// <param name="segmentCount">The run's segment count (a reset of a finished run plays no Reset sound).</param>
    public SoundEffects(ISoundOutput output, Func<LayoutDocument?> layout, Func<int> segmentCount, Action<string>? log = null)
    {
        _output = output;
        _layout = layout;
        _segmentCount = segmentCount;
        _log = log;
    }

    public ISoundOutput Output => _output;

    /// <summary>For tests: sounds played so far (event and file), newest last; at most 100 kept.</summary>
    public IReadOnlyList<(SoundEvent Event, string File)> Played { get { lock (_gate) return [.. _played]; } }
    private readonly List<(SoundEvent, string)> _played = [];

    /// <summary>Replaces the output (tests); the old one is disposed.</summary>
    public void SetOutput(ISoundOutput output)
    {
        ISoundOutput old;
        lock (_gate) { old = _output; _output = output; }
        if (!ReferenceEquals(old, output)) old.Dispose();
    }

    /// <summary>
    /// Which sound a timer event plays with <paramref name="sound"/>'s settings (null = none), as LiveSplit: a split plays
    /// its ahead/behind gaining/losing sound, the best segment sound for a gold, Personal Best or Not a Personal Best on the
    /// last split, and the plain Split sound when the chosen one has no files. Reset after a finished run plays nothing.
    /// </summary>
    public static SoundEvent? Choose(TimerEvent e, SoundComponent sound, int segmentCount)
    {
        switch (e.Kind)
        {
            case TimerEventKind.Start: return SoundEvent.StartTimer;
            case TimerEventKind.SkipSplit: return SoundEvent.SkipSplit;
            case TimerEventKind.UndoSplit: return SoundEvent.UndoSplit;
            case TimerEventKind.Pause: return SoundEvent.Pause;
            case TimerEventKind.Resume: return SoundEvent.Resume;
            case TimerEventKind.Reset: return e.SegmentIndex >= segmentCount ? null : SoundEvent.Reset;
            case TimerEventKind.Split when e.Outcome is { } o:
            {
                if (o.Finished) return o.PersonalBest ? SoundEvent.PersonalBest : SoundEvent.NotAPersonalBest;
                var type = o.Result switch
                {
                    SplitResult.AheadGaining => SoundEvent.SplitAheadGaining,
                    SplitResult.AheadLosing => SoundEvent.SplitAheadLosing,
                    SplitResult.BehindGaining => SoundEvent.SplitBehindGaining,
                    SplitResult.BehindLosing => SoundEvent.SplitBehindLosing,
                    _ => SoundEvent.Split,
                };
                if (o.BestSegment) type = SoundEvent.BestSegment;
                return sound.Of(type).Files.Count == 0 ? SoundEvent.Split : type;
            }
            default: return null;
        }
    }

    /// <summary>The timer engine's event handler. Never blocks: the sound is handed to the worker.</summary>
    public void OnTimerEvent(TimerEvent e)
    {
        if (_disposed) return;
        var sound = _layout()?.Components.OfType<SoundComponent>().FirstOrDefault(c => c.Enabled);
        if (sound is null || Choose(e, sound, _segmentCount()) is not { } type) return;
        Request(sound, type);
    }

    /// <summary>Plays the sound of <paramref name="type"/> now (the Layout Editor's Test button).</summary>
    public void Preview(SoundComponent sound, SoundEvent type) => Request(sound, type);

    /// <summary>Stops the sound playing (if any).</summary>
    public void Stop() => Enqueue(new PlayRequest([], 0, default, Stop: true));

    private void Request(SoundComponent sound, SoundEvent type)
    {
        var setting = sound.Of(type);
        // LiveSplit stops the sound playing even when the event has no sound.
        if (setting.Files.Count == 0) { Stop(); return; }
        double volume = Math.Clamp(setting.Volume, 0, 100) / 100.0 * (Math.Clamp(sound.GeneralVolume, 0, 100) / 100.0);
        Enqueue(new PlayRequest([.. setting.Files], volume, type));
    }

    private void Enqueue(PlayRequest request)
    {
        lock (_gate)
        {
            if (_disposed) return;
            _pending = request;
            if (_worker is null)
            {
                _worker = new Thread(Work) { IsBackground = true, Name = "LinuXSplit sound effects" };
                _worker.Start();
            }
        }
        _signal.Set();
    }

    private void Work()
    {
        while (true)
        {
            _signal.WaitOne();
            PlayRequest? request;
            ISoundOutput output;
            lock (_gate)
            {
                if (_disposed) return;
                request = _pending;
                _pending = null;
                output = _output;
            }
            if (request is null) continue;
            try
            {
                if (request.Stop) { output.Stop(); continue; }
                var existing = request.Files.Where(File.Exists).ToList();
                foreach (var missing in request.Files.Except(existing)) ReportMissing(missing);
                if (existing.Count == 0) { output.Stop(); continue; }
                string file = existing[Random.Shared.Next(existing.Count)];
                lock (_gate)
                {
                    _played.Add((request.Event, file));
                    if (_played.Count > 100) _played.RemoveAt(0);
                }
                output.Play(file, request.Volume);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                _log?.Invoke($"Sound effects: {ex.Message}");
            }
        }
    }

    private void ReportMissing(string path)
    {
        lock (_gate)
        {
            if (_reportedMissing.Count >= MaxReportedMissing || !_reportedMissing.Add(path)) return;
        }
        _log?.Invoke($"Sound effects: file not found: {path}");
    }

    /// <summary>LiveSplit's names of the events.</summary>
    public static string Label(SoundEvent e) => e switch
    {
        SoundEvent.SplitAheadGaining => "Split (ahead, gaining time)",
        SoundEvent.SplitAheadLosing => "Split (ahead, losing time)",
        SoundEvent.SplitBehindGaining => "Split (behind, gaining time)",
        SoundEvent.SplitBehindLosing => "Split (behind, losing time)",
        SoundEvent.BestSegment => "Split (best segment)",
        SoundEvent.UndoSplit => "Undo split",
        SoundEvent.SkipSplit => "Skip split",
        SoundEvent.PersonalBest => "Personal best",
        SoundEvent.NotAPersonalBest => "Not a personal best",
        SoundEvent.StartTimer => "Start timer",
        _ => e.ToString(),
    };

    /// <summary>Files of <paramref name="sound"/> that do not exist (for the Layout Editor and import notes).</summary>
    public static IReadOnlyList<string> MissingFiles(SoundComponent sound) =>
        sound.Sounds.SelectMany(s => s.Files).Where(f => !File.Exists(f)).Distinct().ToList();

    public void Dispose()
    {
        ISoundOutput output;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _pending = null;
            output = _output;
        }
        _signal.Set();
        _worker?.Join(TimeSpan.FromSeconds(2));
        output.Dispose(); // the wait handle is left to the finaliser: a worker that did not stop in time may still wait on it
    }
}
