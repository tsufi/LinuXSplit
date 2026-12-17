using System.Diagnostics;
using LinuxSplit.Layout;

namespace LinuxSplit.Desktop;

/// <summary>
/// Sound Effects output on Linux: the system's command-line player as a separate process, so LinuXSplit needs no audio
/// library. PipeWire's pw-play is preferred, then PulseAudio's paplay, then ALSA's aplay (no volume). At most one
/// player runs; a new sound stops the previous one, as LiveSplit does. Formats are those the player reads (WAV,
/// FLAC and Ogg; MP3 with recent libsndfile).
/// An output device can be chosen (<see cref="Device"/>; empty: the system default). When the chosen device is not
/// connected the sound plays on the system default instead, and this is logged once. aplay cannot change the volume
/// (<see cref="SupportsVolume"/> is false): its sounds play at full volume, which the Layout Editor says.
/// </summary>
public sealed class ProcessSoundOutput : ISoundOutput
{
    private readonly string? _player;
    private readonly Action<string>? _log;
    // Lock order: .NET raises a player's Exited event while holding that Process object's lock, and the handler takes
    // _gate. So nothing may call into a Process object (HasExited, Kill, Start, Id) while holding _gate: that was a
    // lock-order inversion that froze the timer thread (reproduced by --sound-stress). _playGate orders Play, Stop and
    // Dispose among themselves (so a player is never disposed while it is being started); no Exited handler takes it.
    private readonly object _gate = new();
    private readonly object _playGate = new();
    private Process? _current;
    // Players that exited (their Exited handler ran); disposed by Play, Stop or Dispose outside _gate.
    private readonly List<Process> _finished = [];
    private bool _disposed;
    private readonly AudioDevices.Runner? _run;
    private IReadOnlyList<AudioDevice>? _devices;
    private long _devicesAt;
    private string? _reportedMissing;
    private string _device = "";

    /// <param name="player">A player program to use instead of searching PATH (tests); its file name selects the options.</param>
    /// <param name="run">Runs the device listing programs (tests); null: the real pactl/aplay.</param>
    public ProcessSoundOutput(Action<string>? log = null, string? player = null, AudioDevices.Runner? run = null)
    {
        _log = log;
        _run = run;
        _player = player ?? new[] { "pw-play", "paplay", "aplay" }.Select(FindOnPath).FirstOrDefault(p => p is not null);
    }

    public string Name => _player is null ? "none (install PipeWire's pw-play, PulseAudio's paplay or ALSA's aplay)" : Path.GetFileName(_player);

    /// <summary>
    /// For tests: runs on the thread that raises a player's Exited event, before this class's own handler. .NET raises
    /// Exited while holding the Process object's lock, so a delay here widens the window in which another thread can
    /// call into the same Process object (see <see cref="SoundStress"/>).
    /// </summary>
    internal static Action? BeforeExitedHandlerForTests { get; set; }

    /// <summary>For tests: the player process running now (null when none).</summary>
    internal int? CurrentProcessId
    {
        get
        {
            lock (_playGate)
            {
                Process? p;
                lock (_gate) p = _current;
                try { return p is not null && !p.HasExited ? p.Id : null; }
                catch (InvalidOperationException) { return null; }
            }
        }
    }
    public bool Available => _player is not null;

    /// <summary>False for aplay: it plays at full volume whatever the volume settings say.</summary>
    public bool SupportsVolume => _player is not null && Path.GetFileName(_player) != "aplay";

    /// <summary>The output device id (see <see cref="AudioDevices"/>); empty: the system default.</summary>
    public string Device
    {
        get { lock (_gate) return _device; }
        set { lock (_gate) { _device = value ?? ""; _reportedMissing = null; } }
    }

    /// <summary>The outputs this player can use (read-only listing; cached for 5 s unless <paramref name="refresh"/>).</summary>
    public IReadOnlyList<AudioDevice> Devices(bool refresh = false)
    {
        lock (_gate)
            if (!refresh && _devices is not null && Environment.TickCount64 - _devicesAt < 5000) return _devices;
        var list = AudioDevices.List(_player, _run);
        lock (_gate)
        {
            _devices = list;
            _devicesAt = Environment.TickCount64;
        }
        return list;
    }

    /// <summary>The device a sound goes to now: the chosen one when it is connected, otherwise the system default ("").</summary>
    internal string TargetDevice()
    {
        string device = Device;
        if (device.Length == 0) return "";
        var devices = Devices();
        if (devices.Count == 0 || devices.Any(d => d.Id == device)) return device; // nothing listed: let the player decide
        lock (_gate)
        {
            if (_reportedMissing == device) return "";
            _reportedMissing = device;
        }
        _log?.Invoke($"Sound effects: the output device \"{device}\" is not connected; playing on the system default output.");
        return "";
    }

    private const string Shell = "/bin/sh";

    private static string? FindOnPath(string name) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':', StringSplitOptions.RemoveEmptyEntries)
            .Select(d => Path.Combine(d, name)).FirstOrDefault(File.Exists);

    public void Play(string path, double volume)
    {
        if (_player is null) return;
        if (!File.Exists(_player))
        {
            _log?.Invoke($"Sound effects: could not start {Path.GetFileName(_player)}: the program no longer exists.");
            return;
        }
        // No pipes: the player's input and output are /dev/null, set up by the shell that then becomes the player (exec,
        // same process id). .NET's redirected pipes with their background readers are not used: disposing a player while
        // they were active could close a file descriptor twice, so that a later start failed with "Bad file descriptor"
        // (reproduced with plain .NET by the sound stress test).
        var start = new ProcessStartInfo(File.Exists(Shell) ? Shell : _player) { UseShellExecute = false, CreateNoWindow = true };
        if (File.Exists(Shell))
        {
            start.ArgumentList.Add("-c");
            start.ArgumentList.Add("exec \"$0\" \"$@\" </dev/null >/dev/null 2>&1");
            start.ArgumentList.Add(_player);
        }
        volume = Math.Clamp(volume, 0, 1);
        string device = TargetDevice();
        switch (Path.GetFileName(_player))
        {
            case "pw-play":
                start.ArgumentList.Add("--media-role=Game");
                if (device.Length > 0) start.ArgumentList.Add("--target=" + device);
                start.ArgumentList.Add("--volume=" + volume.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture));
                break;
            case "paplay":
                start.ArgumentList.Add("--volume=" + ((int)Math.Round(volume * 65536)).ToString(System.Globalization.CultureInfo.InvariantCulture));
                if (device.Length > 0) start.ArgumentList.Add("--device=" + device);
                break;
            default:
                start.ArgumentList.Add("-q");
                if (device.Length > 0) { start.ArgumentList.Add("-D"); start.ArgumentList.Add(device); }
                break;
        }
        start.ArgumentList.Add("--"); // a file name starting with "-" is not an option
        start.ArgumentList.Add(path);
        lock (_playGate)
        {
            if (TakeCurrent(out bool disposed, out var finished) is { } previous) { Kill(previous); finished.Add(previous); }
            DisposeAll(finished);
            if (disposed) return;
            var process = new Process { StartInfo = start, EnableRaisingEvents = true };
            if (BeforeExitedHandlerForTests is { } hook) process.Exited += (_, _) => hook();
            process.Exited += (_, _) =>
            {
                // Runs under the Process object's lock: only our own state is touched here, never the Process object.
                lock (_gate)
                {
                    if (ReferenceEquals(_current, process)) _current = null;
                    _finished.Add(process);
                }
            };
            try
            {
                process.Start();
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                // The player was removed after LinuXSplit started (or cannot run): no sound, no crash.
                _log?.Invoke($"Sound effects: could not start {Path.GetFileName(_player)}: {ex.Message}");
                Kill(process);
                lock (_gate) _finished.Remove(process);
                process.Dispose();
                return;
            }
            bool stopNow;
            lock (_gate)
            {
                stopNow = _disposed;
                // A player that already exited (its handler ran) is not made current again.
                if (!stopNow && !_finished.Contains(process)) _current = process;
            }
            if (stopNow) { Kill(process); process.Dispose(); } // disposed while starting: nothing may keep playing
        }
    }

    public void Stop()
    {
        lock (_playGate)
        {
            if (TakeCurrent(out _, out var finished) is { } process) { Kill(process); finished.Add(process); }
            DisposeAll(finished);
        }
    }

    /// <summary>Takes the running player and the exited ones out under the lock; the caller stops and disposes them outside it.</summary>
    private Process? TakeCurrent(out bool disposed, out List<Process> finished)
    {
        lock (_gate)
        {
            var process = _current;
            _current = null;
            disposed = _disposed;
            finished = [.. _finished];
            _finished.Clear();
            return process;
        }
    }

    /// <summary>Stops a player. Called without holding _gate (see the lock order note).</summary>
    private void Kill(Process process)
    {
        try { if (!process.HasExited) process.Kill(); }
        catch (InvalidOperationException) { } // already gone
        catch (System.ComponentModel.Win32Exception ex) { _log?.Invoke($"Sound effects: could not stop the player: {ex.Message}"); }
    }

    private static void DisposeAll(List<Process> processes)
    {
        foreach (var p in processes.Distinct()) p.Dispose();
    }

    public void Dispose()
    {
        lock (_playGate)
        {
            lock (_gate) _disposed = true;
            if (TakeCurrent(out _, out var finished) is { } process) { Kill(process); finished.Add(process); }
            DisposeAll(finished);
        }
    }
}
