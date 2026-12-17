using System.Collections;

namespace LinuxSplit.Timing;

/// <summary>
/// Where a segment's history lives when it is not held in memory: the experimental library database. Reads see what is
/// committed. A store also remembers, for this session, every history entry it wrote and the value it replaced, so a
/// history view taken before a save keeps showing its own state (<see cref="Corrections"/>).
/// </summary>
public interface IHistoryStore
{
    /// <summary>Increases with every committed write of history entries.</summary>
    long Generation { get; }
    /// <summary>Entries of a segment with keys above <paramref name="after"/>, in key order, into <paramref name="buffer"/>; the number read.</summary>
    int Read(long segment, int after, KeyValuePair<int, TimePair>[] buffer);
    /// <summary>The last entry of a segment (its largest key), if any.</summary>
    bool TryGetLast(long segment, out KeyValuePair<int, TimePair> last);
    bool TryGet(long segment, int key, out TimePair value);
    /// <summary>
    /// For entries of the segment written after <paramref name="generation"/>: the value each had at that generation
    /// (null: no entry). Keys already in <paramref name="skip"/> are left out.
    /// </summary>
    void Corrections(long segment, long generation, Func<int, bool> skip, Action<int, TimePair?> add);
    /// <summary>True when the segment's stored history was replaced as a whole (an edited history saved) after <paramref name="generation"/>.</summary>
    bool WasReplaced(long segment, long generation);
    /// <summary>Entries of a segment without a time for <paramref name="method"/> (skipped splits; indexed, few), in key order.</summary>
    IReadOnlyList<KeyValuePair<int, TimePair>> WithoutTime(long segment, TimingMethod method);
    /// <summary>
    /// Registers a new view and returns the generation it starts at (<paramref name="generation"/>, or the current one
    /// when null). A store that logs older values keeps only those a registered view can still need; it holds its views
    /// weakly.
    /// </summary>
    long Track(HistoryMap view, long? generation) => generation ?? Generation;
}

/// <summary>A history view whose stored segment was replaced as a whole by a later save (reopen the window or splits).</summary>
public sealed class StaleHistoryException(string message) : InvalidOperationException(message);

/// <summary>
/// A segment's history: segment times by attempt index, in index order. The timer engine, the comparison generators,
/// run upkeep and the editors use it the same way for both storage kinds:
/// <list type="bullet">
/// <item><b>In memory</b> (.lss files): a sorted dictionary, as before.</item>
/// <item><b>Stored</b> (the experimental library): the entries stay in the database; only entries changed in this
/// session are held in memory (an overlay, the size of the session's changes, not of the history). Enumerating reads
/// the database in batches of <see cref="BatchSize"/> entries; looking up one entry is one indexed query.</item>
/// </list>
/// <para>Costs are explicit: <see cref="Count"/>, <see cref="FirstKey"/>, <see cref="LastKey"/> and single lookups are
/// cheap; enumerating is a full pass over the segment's history (streamed, bounded memory). Nothing here loads a whole
/// stored history into memory.</para>
/// <para>Thread safety: as for the dictionary it replaces, one writer at a time (the timer engine holds its lock); a
/// stored map guards its overlay with its own lock so concurrent readers are safe.</para>
/// </summary>
public sealed class HistoryMap : IEnumerable<KeyValuePair<int, TimePair>>
{
    public const int BatchSize = 4096;

    // In memory: _local. Frozen (a copy for saving): _frozen, sorted, read-only. Stored: _store and _overlay.
    private SortedDictionary<int, TimePair>? _local;
    private readonly KeyValuePair<int, TimePair>[]? _frozen;
    private readonly IHistoryStore? _store;
    private readonly object _gate = new();
    private SortedDictionary<int, TimePair?>? _overlay; // changed entries (null: removed)
    private long _generation;
    private int _count;
    private int? _first, _last; // cached keys (stored maps); null: unknown

    public HistoryMap() => _local = [];

    public HistoryMap(IEnumerable<KeyValuePair<int, TimePair>> entries)
    {
        _local = [];
        foreach (var (k, v) in entries) _local[k] = v;
    }

    private HistoryMap(KeyValuePair<int, TimePair>[] frozen) => _frozen = frozen;

    /// <summary>A stored history (see <see cref="IHistoryStore"/>) with <paramref name="count"/> entries in the database.</summary>
    public HistoryMap(IHistoryStore store, long segment, int count) : this(store, segment, count, null) { }

    private HistoryMap(IHistoryStore store, long segment, int count, long? generation)
    {
        _store = store;
        Segment = segment;
        _overlay = [];
        _count = count;
        _generation = store.Track(this, generation);
    }

    /// <summary>The store generation this view's state corresponds to (older values it may need are logged after it).</summary>
    public long ViewGeneration => Interlocked.Read(ref _generation);

    /// <summary>A read-only copy of entries already in key order (copies for saving).</summary>
    public static HistoryMap Frozen(KeyValuePair<int, TimePair>[] sortedEntries) => new(sortedEntries);

    public bool IsStored => _store is not null;
    public bool IsFrozen => _frozen is not null;
    /// <summary>The store of a stored map (null otherwise).</summary>
    public IHistoryStore? Store => _store;
    /// <summary>The database segment a stored map reads (0 otherwise).</summary>
    public long Segment { get; }

    public int Count
    {
        get
        {
            if (_local is not null) return _local.Count;
            if (_frozen is not null) return _frozen.Length;
            lock (_gate) { Rebase(); return _count; }
        }
    }

    public TimePair this[int key]
    {
        get => TryGetValue(key, out var v) ? v : throw new KeyNotFoundException($"No history entry {key}.");
        set => Set(key, value);
    }

    public bool TryGetValue(int key, out TimePair value)
    {
        if (_local is not null) return _local.TryGetValue(key, out value);
        if (_frozen is not null) return TryFrozen(key, out value);
        lock (_gate)
        {
            Rebase();
            if (_overlay!.TryGetValue(key, out var o))
            {
                value = o.GetValueOrDefault();
                return o is not null;
            }
            return StoredLookup(key, out value);
        }
    }

    // Lookups in increasing key order (comparison generators following attempts through later segments) are served
    // from a window: the next entries read in one query. The window covers a contiguous key range of the store, so a
    // key inside it that is not in it is not stored. Bounded (one window per map) and dropped when the store changes.
    private const int WindowSize = 512;
    private KeyValuePair<int, TimePair>[]? _window;
    private int _windowCount, _windowFrom, _windowTo, _lastLookup = int.MinValue, _streak;
    private long _windowGeneration = -1;

    private bool StoredLookup(int key, out TimePair value)
    {
        var store = _store!;
        if (_window is not null && _windowGeneration == store.Generation && key >= _windowFrom && key <= _windowTo)
            return InWindow(key, out value);
        _streak = key > _lastLookup ? _streak + 1 : 0;
        _lastLookup = key;
        if (_streak < 3 || key == int.MinValue) return store.TryGet(Segment, key, out value);
        _window ??= new KeyValuePair<int, TimePair>[WindowSize];
        _windowGeneration = store.Generation;
        _windowCount = store.Read(Segment, key - 1, _window);
        _windowFrom = key;
        _windowTo = _windowCount == WindowSize ? _window[_windowCount - 1].Key : int.MaxValue;
        return InWindow(key, out value);
    }

    private bool InWindow(int key, out TimePair value)
    {
        int lo = 0, hi = _windowCount - 1;
        while (lo <= hi)
        {
            int mid = (lo + hi) >>> 1;
            int k = _window![mid].Key;
            if (k == key) { value = _window[mid].Value; return true; }
            if (k < key) lo = mid + 1; else hi = mid - 1;
        }
        value = default;
        return false;
    }

    public TimePair GetValueOrDefault(int key) => TryGetValue(key, out var v) ? v : default;

    public bool ContainsKey(int key) => TryGetValue(key, out _);

    private void Set(int key, TimePair value)
    {
        if (_local is not null) { _local[key] = value; return; }
        if (_frozen is not null) throw new InvalidOperationException("A copy for saving is read-only.");
        lock (_gate)
        {
            Rebase();
            bool existed = _overlay!.TryGetValue(key, out var o) ? o is not null : _store!.TryGet(Segment, key, out _);
            _overlay[key] = value;
            if (!existed)
            {
                _count++;
                if (_first is { } f && key < f) _first = key;
                if (_last is { } l && key > l) _last = key;
                if (_count == 1) _first = _last = key;
            }
        }
    }

    public bool Remove(int key) => Remove(key, out _);

    public bool Remove(int key, out TimePair value)
    {
        if (_local is not null) return _local.Remove(key, out value);
        if (_frozen is not null) throw new InvalidOperationException("A copy for saving is read-only.");
        lock (_gate)
        {
            Rebase();
            bool existed = _overlay!.TryGetValue(key, out var o) ? o is not null : _store!.TryGet(Segment, key, out _);
            if (!existed) { value = default; return false; }
            value = o ?? (_store!.TryGet(Segment, key, out var stored) ? stored : default);
            _overlay[key] = null;
            _count--;
            if (_first == key) _first = null;
            if (_last == key) _last = null;
            return true;
        }
    }

    /// <summary>Removes every entry (a stored map then ignores the database's entries: nothing is deleted until saved).</summary>
    public void Clear()
    {
        if (_frozen is not null) throw new InvalidOperationException("A copy for saving is read-only.");
        if (_local is not null) { _local.Clear(); return; }
        // A cleared stored map becomes an in-memory one; saving replaces the segment's stored history.
        lock (_gate) { _local = []; }
    }

    /// <summary>The smallest key, or null when empty (cheap).</summary>
    public int? FirstKey
    {
        get
        {
            if (_local is not null) return _local.Count > 0 ? _local.Keys.First() : null;
            if (_frozen is not null) return _frozen.Length > 0 ? _frozen[0].Key : null;
            lock (_gate)
            {
                Rebase();
                if (_count == 0) return null;
                if (_first is null) foreach (var (k, _) in EnumerateLocked()) { _first = k; break; }
                return _first;
            }
        }
    }

    /// <summary>The largest key, or null when empty (cheap).</summary>
    public int? LastKey
    {
        get
        {
            if (_local is not null) return _local.Count > 0 ? _local.Keys.Last() : null;
            if (_frozen is not null) return _frozen.Length > 0 ? _frozen[^1].Key : null;
            lock (_gate)
            {
                Rebase();
                if (_count == 0) return null;
                if (_last is null)
                {
                    int? last = null;
                    // The overlay's largest live key, or the store's largest key that the overlay did not remove.
                    foreach (var (k, v) in _overlay!.Reverse()) if (v is not null) { last = k; break; }
                    if (_store!.TryGetLast(Segment, out var s) && (last is null || s.Key > last))
                    {
                        if (!_overlay!.TryGetValue(s.Key, out var o) || o is not null) last = s.Key;
                        else foreach (var (k, _) in EnumerateLocked()) last = k; // removed at the end: walk (rare)
                    }
                    _last = last;
                }
                return _last;
            }
        }
    }

    /// <summary>
    /// The entries without a time for <paramref name="method"/> (skipped splits), in key order. Stored maps use an index
    /// of such entries (a skipped split is rare): no pass over the history.
    /// </summary>
    public IEnumerable<KeyValuePair<int, TimePair>> WithoutTime(TimingMethod method)
    {
        if (!IsStoredView)
        {
            foreach (var e in this) if (e.Value[method] is null) yield return e;
            yield break;
        }
        IReadOnlyList<KeyValuePair<int, TimePair>> stored;
        KeyValuePair<int, TimePair?>[] overlay;
        lock (_gate)
        {
            Rebase();
            stored = _store!.WithoutTime(Segment, method);
            overlay = [.. _overlay!];
        }
        // The stored entries that the overlay does not change, and the overlay's entries without a time.
        var merged = new SortedDictionary<int, TimePair>();
        var changed = new HashSet<int>();
        foreach (var (k, v) in overlay)
        {
            changed.Add(k);
            if (v is { } value && value[method] is null) merged[k] = value;
        }
        foreach (var (k, v) in stored) if (!changed.Contains(k)) merged[k] = v;
        foreach (var e in merged) yield return e;
    }

    public IEnumerable<int> Keys { get { foreach (var (k, _) in this) yield return k; } }
    public IEnumerable<TimePair> Values { get { foreach (var (_, v) in this) yield return v; } }

    /// <summary>A copy: in memory, an independent dictionary; stored, a view of the same database with its own overlay (cheap).</summary>
    public HistoryMap Copy()
    {
        if (_local is not null) return new HistoryMap { _local = new SortedDictionary<int, TimePair>(_local) };
        if (_frozen is not null) return new HistoryMap(_frozen);
        lock (_gate)
        {
            Rebase();
            var copy = new HistoryMap(_store!, Segment, _count, _generation) { _first = _first, _last = _last };
            foreach (var (k, v) in _overlay!) copy._overlay![k] = v;
            return copy;
        }
    }

    /// <summary>A read-only copy for writing out: in memory, the entries as an array (cheap for the GC); stored, a <see cref="Copy"/>.</summary>
    public HistoryMap Snapshot() => _local is not null ? new HistoryMap([.. _local]) : _frozen is not null ? this : Copy();

    /// <summary>The overlay of a stored map: entries changed in this session (null value: removed). Empty for other maps.</summary>
    public IReadOnlyList<KeyValuePair<int, TimePair?>> Changes()
    {
        if (_store is null || _local is not null) return [];
        lock (_gate) { Rebase(); return [.. _overlay!]; }
    }

    /// <summary>True when the map is still a view of the database segment (not cleared or replaced).</summary>
    public bool IsStoredView => _store is not null && _local is null;

    public IEnumerator<KeyValuePair<int, TimePair>> GetEnumerator()
    {
        if (_local is not null) return _local.GetEnumerator();
        if (_frozen is not null) return ((IEnumerable<KeyValuePair<int, TimePair>>)_frozen).GetEnumerator();
        return Enumerate().GetEnumerator();
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    /// <summary>Entries from the newest (largest key) to the oldest. Stored maps read the whole history (a full pass).</summary>
    public IEnumerable<KeyValuePair<int, TimePair>> Reverse()
    {
        if (_local is not null) return _local.Reverse();
        if (_frozen is not null) return _frozen.Reverse();
        var all = new List<KeyValuePair<int, TimePair>>(Count);
        all.AddRange(this);
        all.Reverse();
        return all;
    }

    private IEnumerable<KeyValuePair<int, TimePair>> Enumerate()
    {
        // The overlay is copied once (session-sized); the database is read in batches, each under the lock.
        KeyValuePair<int, TimePair?>[]? overlay = null;
        KeyValuePair<int, TimePair>[]? local = null;
        lock (_gate)
        {
            if (_local is not null) local = [.. _local]; // cleared or replaced meanwhile
            else
            {
                Rebase();
                overlay = [.. _overlay!];
            }
        }
        foreach (var e in local ?? Merge(overlay!)) yield return e;
    }

    private IEnumerable<KeyValuePair<int, TimePair>> EnumerateLocked() => Merge([.. _overlay!]);

    private IEnumerable<KeyValuePair<int, TimePair>> Merge(KeyValuePair<int, TimePair?>[] overlay)
    {
        var buffer = new KeyValuePair<int, TimePair>[BatchSize];
        int o = 0, after = int.MinValue;
        bool more = true;
        long generation = _store!.Generation;
        while (more)
        {
            int n = _store.Read(Segment, after, buffer);
            if (_store.Generation != generation)
            {
                // A save of another view of this segment committed during the pass: keep this view's values.
                lock (_gate)
                {
                    Rebase();
                    var rest = new SortedDictionary<int, TimePair?>();
                    foreach (var (k, v) in _overlay!) if (k > after) rest[k] = v;
                    overlay = [.. rest];
                    o = 0;
                    generation = _generation;
                }
                n = _store.Read(Segment, after, buffer);
            }
            more = n == buffer.Length;
            for (int i = 0; i < n; i++)
            {
                var (k, v) = buffer[i];
                for (; o < overlay.Length && overlay[o].Key < k; o++)
                    if (overlay[o].Value is { } added) yield return new(overlay[o].Key, added);
                if (o < overlay.Length && overlay[o].Key == k)
                {
                    if (overlay[o].Value is { } changed) yield return new(k, changed);
                    o++;
                }
                else yield return new(k, v);
            }
            if (n > 0) after = buffer[n - 1].Key;
        }
        for (; o < overlay.Length; o++)
            if (overlay[o].Value is { } added) yield return new(overlay[o].Key, added);
    }

    /// <summary>
    /// Entries the store wrote after this view was taken (a save of another view of the same segment) are pinned to the
    /// values this view had, so a copy keeps its own state (as an independent in-memory copy would).
    /// </summary>
    private void Rebase()
    {
        if (_store is null || _local is not null) return;
        long g = _store.Generation;
        if (g == _generation) return;
        if (_store.WasReplaced(Segment, _generation))
            throw new StaleHistoryException("These splits were edited and saved since this view was opened. Close it and open it again.");
        var overlay = _overlay!;
        _store.Corrections(Segment, _generation, overlay.ContainsKey, (k, v) => overlay[k] = v);
        _generation = g;
    }

    private bool TryFrozen(int key, out TimePair value)
    {
        int lo = 0, hi = _frozen!.Length - 1;
        while (lo <= hi)
        {
            int mid = (lo + hi) >>> 1;
            int k = _frozen[mid].Key;
            if (k == key) { value = _frozen[mid].Value; return true; }
            if (k < key) lo = mid + 1; else hi = mid - 1;
        }
        value = default;
        return false;
    }
}

/// <summary>
/// Sequential lookups into a history with increasing keys (a merge with another history in key order): one pass over
/// the history instead of a lookup per key (a stored history reads it in batches).
/// </summary>
public sealed class HistoryCursor(HistoryMap history) : IDisposable
{
    private readonly IEnumerator<KeyValuePair<int, TimePair>> _e = history.GetEnumerator();
    private bool _started, _done;

    /// <summary>The entry for <paramref name="key"/>; keys must be asked for in increasing order.</summary>
    public bool TryGetValue(int key, out TimePair value)
    {
        if (!_started) { _started = true; _done = !_e.MoveNext(); }
        while (!_done && _e.Current.Key < key) _done = !_e.MoveNext();
        if (!_done && _e.Current.Key == key) { value = _e.Current.Value; return true; }
        value = default;
        return false;
    }

    public void Dispose() => _e.Dispose();
}
