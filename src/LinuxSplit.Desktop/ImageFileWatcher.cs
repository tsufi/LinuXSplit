namespace LinuxSplit.Desktop;

/// <summary>
/// Notices when an image file in use (a layout background) is replaced or changed at the same path, so the timer window
/// and browser displays show the new picture (Stage G.4). Event-based: the folders of the images in use are watched
/// with <see cref="FileSystemWatcher"/> (the platform's change notifications, inotify on Linux); there is no polling.
/// Saving or switching a layout also reloads its images (<see cref="ReloadAll"/>), which covers file systems without
/// change notifications (some network or FUSE mounts).
/// Bounded: at most <see cref="MaxFolders"/> watched folders and <see cref="MaxFiles"/> tracked files; beyond that,
/// new images are still shown but only reloaded with the layout. Thread-safe. Watchers are created and disposed on a
/// pool thread and never while a lock is held, so drawing (which calls <see cref="Track"/>) never waits for them.
/// </summary>
public sealed class ImageFileWatcher : IDisposable
{
    public const int MaxFolders = 16, MaxFiles = 256;
    /// <summary>Quiet time after the last change before reporting it (editors and copies write a file in steps).</summary>
    public static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(250);

    private readonly object _gate = new();
    private readonly Dictionary<string, FileSystemWatcher?> _folders = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _versions = new(StringComparer.Ordinal); // tracked files → version
    private readonly HashSet<string> _pending = new(StringComparer.Ordinal);
    private readonly Timer _settle;
    private bool _disposed;

    /// <summary>Raised on a pool thread with the changed files (full paths) once they have settled.</summary>
    public event Action<IReadOnlyCollection<string>>? Changed;

    public ImageFileWatcher() => _settle = new Timer(_ => Report());

    /// <summary>Starts watching <paramref name="path"/> (no effect for empty or already tracked paths).</summary>
    public void Track(string path)
    {
        if (string.IsNullOrEmpty(path)) return;
        string full;
        try { full = Path.GetFullPath(path); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return; }
        string? folder;
        lock (_gate)
        {
            if (_disposed || _versions.ContainsKey(full) || _versions.Count >= MaxFiles) return;
            _versions[full] = 0;
            folder = Path.GetDirectoryName(full);
            if (folder is null || _folders.ContainsKey(folder) || _folders.Count >= MaxFolders) return;
            _folders[folder] = null; // reserved; the watcher is made on a pool thread
            Interlocked.Increment(ref _starting);
        }
        ThreadPool.QueueUserWorkItem(_ =>
        {
            var watcher = Watch(folder);
            bool keep;
            lock (_gate)
            {
                keep = watcher is not null && !_disposed && _folders.ContainsKey(folder);
                if (keep) _folders[folder] = watcher;
            }
            if (!keep) watcher?.Dispose();
            Interlocked.Decrement(ref _starting);
        });
    }

    private int _starting;

    /// <summary>
    /// How often <paramref name="path"/> changed since it was first tracked (0 if never or not tracked). Browser
    /// displays put it into the image address, so pages load the new file.
    /// </summary>
    public long Version(string path)
    {
        if (string.IsNullOrEmpty(path)) return 0;
        try { path = Path.GetFullPath(path); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return 0; }
        lock (_gate) return _versions.GetValueOrDefault(path);
    }

    /// <summary>Treats every tracked file as changed (a layout was saved or switched); reports them at once.</summary>
    public void ReloadAll()
    {
        List<string> all;
        lock (_gate)
        {
            if (_disposed) return;
            all = [.. _versions.Keys];
            foreach (var p in all) _versions[p]++;
        }
        if (all.Count > 0) Changed?.Invoke(all);
    }

    private FileSystemWatcher? Watch(string folder)
    {
        try
        {
            if (!Directory.Exists(folder)) return null;
            var w = new FileSystemWatcher(folder)
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.CreationTime,
                IncludeSubdirectories = false,
            };
            w.Changed += (_, e) => Touched(e.FullPath);
            w.Created += (_, e) => Touched(e.FullPath);
            w.Deleted += (_, e) => Touched(e.FullPath);
            w.Renamed += (_, e) => { Touched(e.FullPath); Touched(e.OldFullPath); }; // saved through a temporary file and renamed
            w.Error += (_, _) => { }; // overflow or a removed folder: the next layout save or switch reloads the images
            w.EnableRaisingEvents = true;
            return w;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or PlatformNotSupportedException or InvalidOperationException) { return null; }
    }

    private void Touched(string path)
    {
        lock (_gate)
        {
            if (_disposed || !_versions.ContainsKey(path)) return;
            _versions[path]++;
            _pending.Add(path);
            _settle.Change(Settle, Timeout.InfiniteTimeSpan);
        }
    }

    private void Report()
    {
        List<string> changed;
        lock (_gate)
        {
            if (_disposed || _pending.Count == 0) return;
            changed = [.. _pending];
            _pending.Clear();
        }
        Changed?.Invoke(changed);
    }

    /// <summary>For tests: folders being watched.</summary>
    internal int WatchedFolders { get { lock (_gate) return _folders.Values.Count(w => w is not null); } }

    /// <summary>For tests: watchers still being made.</summary>
    internal bool Starting => Volatile.Read(ref _starting) > 0;

    public void Dispose()
    {
        List<FileSystemWatcher> watchers;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            watchers = [.. _folders.Values.OfType<FileSystemWatcher>()];
            _folders.Clear();
        }
        foreach (var w in watchers) w.Dispose(); // outside the lock: a watcher's event may be waiting for it
        _settle.Dispose();
    }
}
