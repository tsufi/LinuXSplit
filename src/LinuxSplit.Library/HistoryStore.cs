using LinuxSplit.Timing;
using Microsoft.Data.Sqlite;

namespace LinuxSplit.Library;

/// <summary>
/// Reads segment histories from a library database for <see cref="HistoryMap"/> (runs opened from the library keep
/// their history in the database). One store per database file and process, with its own read connection, so the
/// history of an open run stays readable while the library is closed and reopened (Settings) and the writer's
/// transactions never wait for readers (WAL). Reads see committed data.
/// <para>The store keeps a session log of the history entries saved through this process (value before and after
/// each save, by generation). History views taken before a save use it to keep showing their own state; it is the
/// size of the session's saved changes, not of the history.</para>
/// </summary>
public sealed class HistoryStore : IHistoryStore, IDisposable
{
    private static readonly Dictionary<string, HistoryStore> Stores = new(StringComparer.Ordinal);

    /// <summary>The store for a database file (one per file and process).</summary>
    public static HistoryStore For(string path)
    {
        string full = System.IO.Path.GetFullPath(path);
        lock (Stores)
        {
            if (!Stores.TryGetValue(full, out var store)) Stores[full] = store = new HistoryStore(full);
            return store;
        }
    }

    private readonly object _gate = new();
    private SqliteConnection? _db;
    private SqliteCommand? _read, _get, _last;
    private long _generation;
    // segment → key → writes in this session: (generation of the save, value before it; null: no entry)
    private readonly Dictionary<long, Dictionary<int, List<(long Generation, TimePair? Before)>>> _log = [];
    // segment → key → the value last saved (null: deleted): saves skip entries that are already stored like this.
    private readonly Dictionary<long, Dictionary<int, TimePair?>> _written = [];

    public string Path { get; }

    private HistoryStore(string path) => Path = path;

    public long Generation { get { lock (_gate) return _generation; } }

    /// <summary>Session log size (tests: memory over long sessions): logged writes, entries known as written, replaced segments.</summary>
    public (long Logged, long Written, int Replaced) SessionState
    {
        get
        {
            lock (_gate)
                return (_log.Values.Sum(k => k.Values.Sum(l => (long)l.Count)), _written.Values.Sum(k => (long)k.Count), _replaced.Count);
        }
    }

    /// <summary>Statements run by this store since it was created (tests: bounded access).</summary>
    public long Queries { get { lock (_gate) return _queries; } }
    private long _queries;

    public int Read(long segment, int after, KeyValuePair<int, TimePair>[] buffer)
    {
        lock (_gate)
        {
            var cmd = Prepare(ref _read, "SELECT attempt_id, rt, gt FROM segment_history WHERE segment_id = $s AND attempt_id > $a ORDER BY attempt_id LIMIT $n", "$s", "$a", "$n");
            cmd.Parameters[0].Value = segment;
            cmd.Parameters[1].Value = after;
            cmd.Parameters[2].Value = buffer.Length;
            _queries++;
            int n = 0;
            using var r = cmd.ExecuteReader();
            while (r.Read()) buffer[n++] = new(r.GetInt32(0), Pair(r, 1));
            return n;
        }
    }

    public bool TryGet(long segment, int key, out TimePair value)
    {
        lock (_gate)
        {
            var cmd = Prepare(ref _get, "SELECT rt, gt FROM segment_history WHERE segment_id = $s AND attempt_id = $a", "$s", "$a");
            cmd.Parameters[0].Value = segment;
            cmd.Parameters[1].Value = key;
            _queries++;
            using var r = cmd.ExecuteReader();
            if (r.Read()) { value = Pair(r, 0); return true; }
            value = default;
            return false;
        }
    }

    public bool TryGetLast(long segment, out KeyValuePair<int, TimePair> last)
    {
        lock (_gate)
        {
            var cmd = Prepare(ref _last, "SELECT attempt_id, rt, gt FROM segment_history WHERE segment_id = $s ORDER BY attempt_id DESC LIMIT 1", "$s");
            cmd.Parameters[0].Value = segment;
            _queries++;
            using var r = cmd.ExecuteReader();
            if (r.Read()) { last = new(r.GetInt32(0), Pair(r, 1)); return true; }
            last = default;
            return false;
        }
    }

    public void Corrections(long segment, long generation, Func<int, bool> skip, Action<int, TimePair?> add)
    {
        lock (_gate)
        {
            if (!_log.TryGetValue(segment, out var keys)) return;
            foreach (var (key, writes) in keys)
            {
                if (skip(key)) continue;
                foreach (var (g, before) in writes)
                    if (g > generation) { add(key, before); break; } // the value before the first later write
            }
        }
    }

    /// <summary>
    /// Called whenever the library file is opened (again): the file at this path may have been replaced meanwhile (a
    /// backup copied over it, a library deleted and created again). The read connection is reopened, so it never keeps
    /// reading a replaced file, and what this process saved before no longer counts as stored, so a save never skips an
    /// entry the current file lacks. The session log stays: views opened before keep their own state.
    /// </summary>
    internal void FileOpened()
    {
        lock (_gate)
        {
            _read?.Dispose(); _get?.Dispose(); _last?.Dispose(); _nullRt?.Dispose(); _nullGt?.Dispose();
            _read = _get = _last = _nullRt = _nullGt = null;
            _db?.Dispose();
            _db = null;
            _written.Clear();
        }
    }

    // The stored views of this store, held weakly (a view that is no longer used is collected as usual): the session log
    // keeps only the values a live view can still need.
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<HistoryMap, object> _views = new();
    private static readonly object Registered = new();
    private long _prunedAt;

    public long Track(HistoryMap view, long? generation)
    {
        lock (_gate)
        {
            _views.AddOrUpdate(view, Registered);
            return generation ?? _generation;
        }
    }

    /// <summary>
    /// Drops logged values no live view can need (Stage DB-J, found by the storage soak: the log grew with every save of
    /// a session). A view of generation G uses only writes after G, so writes up to the oldest live view's generation
    /// are dropped; with no live view, all of them. Called under the lock, every 64 generations.
    /// </summary>
    private void PruneLog()
    {
        long oldest = _generation;
        foreach (var (view, _) in _views) oldest = Math.Min(oldest, view.ViewGeneration);
        var emptySegments = new List<long>();
        foreach (var (segment, keys) in _log)
        {
            var emptyKeys = new List<int>();
            foreach (var (key, writes) in keys)
            {
                writes.RemoveAll(w => w.Generation <= oldest);
                if (writes.Count == 0) emptyKeys.Add(key);
            }
            foreach (int key in emptyKeys) keys.Remove(key);
            if (keys.Count == 0) emptySegments.Add(segment);
        }
        foreach (long segment in emptySegments) _log.Remove(segment);
        foreach (long segment in _replaced.Where(r => r.Value <= oldest).Select(r => r.Key).ToList()) _replaced.Remove(segment);
        _prunedAt = _generation;
    }

    /// <summary>True when this value (null: no entry) is what this process last saved for the entry (nothing to write).</summary>
    internal bool IsWritten(long segment, int key, TimePair? value)
    {
        lock (_gate) return _written.TryGetValue(segment, out var keys) && keys.TryGetValue(key, out var v) && v == value;
    }

    /// <summary>
    /// Commits a write transaction that changed history entries, then records them as one new generation, under the
    /// store's lock: a reader never sees the new rows without the log that lets older views keep their values.
    /// </summary>
    internal void Commit(SqliteTransaction tx, IReadOnlyList<(long Segment, int Key, TimePair? Before, TimePair? After)> writes, IReadOnlyCollection<long> rewritten)
    {
        lock (_gate)
        {
            tx.Commit();
            if (writes.Count == 0 && rewritten.Count == 0) return;
            _generation++;
            foreach (var (segment, key, before, after) in writes)
            {
                if (before != after) // an unchanged entry needs no log: every view already sees this value
                {
                    if (!_log.TryGetValue(segment, out var keys)) _log[segment] = keys = [];
                    if (!keys.TryGetValue(key, out var list)) keys[key] = list = [];
                    list.Add((_generation, before));
                }
                if (!_written.TryGetValue(segment, out var w)) _written[segment] = w = [];
                w[key] = after;
            }
            // A segment's history replaced as a whole (or removed): views of it are no longer usable, and nothing
            // written before counts as stored any more.
            foreach (long segment in rewritten) { _written.Remove(segment); _replaced[segment] = _generation; }
            if (_generation - _prunedAt >= 64) PruneLog();
        }
    }

    private readonly Dictionary<long, long> _replaced = []; // segment → generation of the last replacement

    /// <summary>True when a segment's stored history was replaced as a whole after <paramref name="generation"/> (older views are stale).</summary>
    public bool WasReplaced(long segment, long generation)
    {
        lock (_gate) return _replaced.TryGetValue(segment, out long g) && g > generation;
    }

    public IReadOnlyList<KeyValuePair<int, TimePair>> WithoutTime(long segment, TimingMethod method)
    {
        lock (_gate)
        {
            var cmd = method == TimingMethod.RealTime
                ? Prepare(ref _nullRt, "SELECT attempt_id, rt, gt FROM segment_history WHERE segment_id = $s AND (rt IS NULL OR gt IS NULL) AND rt IS NULL ORDER BY attempt_id", "$s")
                : Prepare(ref _nullGt, "SELECT attempt_id, rt, gt FROM segment_history WHERE segment_id = $s AND (rt IS NULL OR gt IS NULL) AND gt IS NULL ORDER BY attempt_id", "$s");
            cmd.Parameters[0].Value = segment;
            _queries++;
            var list = new List<KeyValuePair<int, TimePair>>();
            using var r = cmd.ExecuteReader();
            while (r.Read()) list.Add(new(r.GetInt32(0), Pair(r, 1)));
            return list;
        }
    }

    private SqliteCommand? _nullRt, _nullGt;

    /// <summary>Closes the read connection; the next read opens it again.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            _read?.Dispose(); _get?.Dispose(); _last?.Dispose(); _nullRt?.Dispose(); _nullGt?.Dispose();
            _read = _get = _last = _nullRt = _nullGt = null;
            _db?.Dispose();
            _db = null;
        }
    }

    private SqliteCommand Prepare(ref SqliteCommand? cmd, string sql, params string[] names)
    {
        if (cmd is not null) return cmd;
        if (_db is null)
        {
            _db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
            _db.Open();
            using var busy = _db.CreateCommand();
            busy.CommandText = "PRAGMA busy_timeout = 5000";
            busy.ExecuteNonQuery();
        }
        cmd = _db.CreateCommand();
        cmd.CommandText = sql;
        foreach (string n in names) cmd.Parameters.Add(n, SqliteType.Integer);
        cmd.Prepare();
        return cmd;
    }

    internal static TimePair Pair(SqliteDataReader r, int i) =>
        new(r.IsDBNull(i) ? null : TimeSpan.FromTicks(r.GetInt64(i)), r.IsDBNull(i + 1) ? null : TimeSpan.FromTicks(r.GetInt64(i + 1)));
}
