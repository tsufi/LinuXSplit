using System.Security.Cryptography;
using LinuxSplit.Configuration;
using LinuxSplit.Timing;
using Microsoft.Data.Sqlite;

namespace LinuxSplit.Library;

/// <summary>A library entry (one set of splits) without its segments and history.</summary>
public sealed record RunSummary(long Id, string Uuid, string Game, string Category, string Title, int Segments, int AttemptCount,
    int HistoryAttempts, bool Archived, bool Favorite, DateTime CreatedUtc, DateTime ModifiedUtc, string? SourcePath, string? SourceSha256);

/// <summary>
/// A run opened from the library: segment histories stay in the database (<see cref="HistoryMap"/>); whether its
/// history is in LiveSplit's upkeep state (<see cref="Maintained"/>); generated comparisons saved with this revision.
/// </summary>
public sealed record LoadedRun(Run Run, long Revision, bool Maintained, IReadOnlyDictionary<string, long[]> Cache);

/// <summary>The library database is not usable (not a LinuXSplit library, a newer schema, or damaged).</summary>
public sealed class LibraryException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>The run was changed in the database since this instance loaded it (another LinuXSplit wrote it).</summary>
public sealed class LibraryConflictException(string message) : Exception(message);

/// <summary>
/// The experimental SQLite splits library: games, categories and runs (splits with their full attempt and segment
/// history), stored losslessly (see <see cref="Schema"/>).
/// <para>Durability: WAL journal with <c>synchronous=FULL</c> (a committed save survives a crash and a power loss),
/// foreign keys enforced, one write transaction per save. One <see cref="LibraryDatabase"/> is the writer for a
/// database; a save of a run that another instance changed meanwhile is refused (<see cref="LibraryConflictException"/>).</para>
/// <para>On demand (Stage DB-J): an opened run's segment histories are read from the database when needed
/// (<see cref="HistoryStore"/>); only the attempt list, the segments and the session's changes are in memory. A save
/// writes the session's changes (an attempt: its entries), without reading or hashing the history.</para>
/// <para>All SQL is parameterised; nothing from a database file is executed as SQL.</para>
/// </summary>
public sealed class LibraryDatabase : IDisposable
{
    private readonly SqliteConnection _db;
    private readonly HistoryStore _store;
    private readonly Dictionary<long, SavedRun> _saved = [];
    public string Path { get; }

    /// <summary>The store that serves histories of runs opened from this database.</summary>
    public HistoryStore Store => _store;

    static LibraryDatabase() => SQLitePCL.Batteries_V2.Init();

    private LibraryDatabase(string path, SqliteConnection db)
    {
        Path = path;
        _db = db;
        _store = HistoryStore.For(path);
        _store.FileOpened();
    }

    /// <summary>The SQLite library version in use (e.g. 3.50.4).</summary>
    public static string SqliteVersion
    {
        get
        {
            using var c = new SqliteConnection("Data Source=:memory:");
            c.Open();
            return Scalar<string>(c, "SELECT sqlite_version()") ?? "?";
        }
    }

    /// <summary>
    /// Opens a library database, creating it when <paramref name="create"/> is true and the file does not exist. A file
    /// that is not a LinuXSplit library, or has a newer schema, is refused and left unchanged. An older schema is
    /// upgraded in one transaction; <paramref name="backupBeforeUpgrade"/> names a file that gets a verified copy of the
    /// database first (the upgrade does not start if that copy fails).
    /// </summary>
    public static LibraryDatabase Open(string path, bool create = false, bool readOnly = false, string? backupBeforeUpgrade = null)
    {
        bool exists = File.Exists(path);
        if (!exists && !create) throw new LibraryException($"{path} does not exist.");
        if (exists && !LooksLikeSqlite(path)) throw new LibraryException($"{System.IO.Path.GetFileName(path)} is not an SQLite database.");
        if (!exists) Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path))!);
        var cs = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = readOnly ? SqliteOpenMode.ReadOnly : exists ? SqliteOpenMode.ReadWrite : SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
            ForeignKeys = true,
        };
        var db = new SqliteConnection(cs.ToString());
        try
        {
            db.Open();
            Exec(db, "PRAGMA busy_timeout = 5000");
            if (!exists)
            {
                Exec(db, "PRAGMA journal_mode = WAL");
                using var tx = db.BeginTransaction();
                Exec(db, Schema.V1, tx);
                Exec(db, Schema.V2, tx);
                Exec(db, $"PRAGMA application_id = {Schema.ApplicationId}", tx);
                Exec(db, $"PRAGMA user_version = {Schema.Version}", tx);
                Exec(db, "INSERT INTO meta(key, value) VALUES ('created_utc', $v)", tx, ("$v", DateTime.UtcNow.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture)));
                tx.Commit();
            }
            else
            {
                long app = Scalar<long>(db, "PRAGMA application_id");
                long version = Scalar<long>(db, "PRAGMA user_version");
                if (app != Schema.ApplicationId) throw new LibraryException($"{System.IO.Path.GetFileName(path)} is not a LinuXSplit library database.");
                if (version > Schema.Version)
                    throw new LibraryException($"{System.IO.Path.GetFileName(path)} uses library format {version}, which is newer than this LinuXSplit supports ({Schema.Version}). It was not changed.");
                if (version < 1) throw new LibraryException($"{System.IO.Path.GetFileName(path)} has no library schema.");
                if (!readOnly && Scalar<string>(db, "PRAGMA journal_mode") != "wal") Exec(db, "PRAGMA journal_mode = WAL");
                if (version < Schema.Version)
                {
                    if (readOnly) throw new LibraryException($"{System.IO.Path.GetFileName(path)} uses library format {version}; open it once with write access to upgrade it.");
                    var opened = new LibraryDatabase(path, db);
                    if (backupBeforeUpgrade is not null) opened.Backup(backupBeforeUpgrade);
                    Exec(db, "PRAGMA synchronous = FULL");
                    using var tx = db.BeginTransaction(deferred: false);
                    if (version < 2) Exec(db, Schema.V2, tx);
                    Exec(db, $"PRAGMA user_version = {Schema.Version}", tx);
                    tx.Commit();
                    return opened;
                }
            }
            if (!readOnly) Exec(db, "PRAGMA synchronous = FULL");
            return new LibraryDatabase(path, db);
        }
        catch (SqliteException ex)
        {
            db.Dispose();
            throw new LibraryException($"{System.IO.Path.GetFileName(path)} could not be opened: {ex.Message}", ex);
        }
        catch
        {
            db.Dispose();
            throw;
        }
    }

    /// <summary>The schema version of a library file without opening it for writing (0 when unreadable).</summary>
    public static long FileVersion(string path)
    {
        if (!File.Exists(path) || !LooksLikeSqlite(path)) return 0;
        using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        c.Open();
        return Scalar<long>(c, "PRAGMA user_version");
    }

    /// <summary>The 16-byte SQLite header (an imported file is untrusted: check it before SQLite touches it).</summary>
    public static bool LooksLikeSqlite(string path)
    {
        try
        {
            using var f = File.OpenRead(path);
            if (f.Length == 0) return false; // an empty file is not a database
            Span<byte> header = stackalloc byte[16];
            return f.Read(header) == 16 && header.SequenceEqual("SQLite format 3\0"u8);
        }
        catch (IOException) { return false; }
    }

    // ---------------------------------------------------------------- listing

    /// <summary>All entries (bounded per entry: no history is read; attempt counts use the attempts index).</summary>
    public IReadOnlyList<RunSummary> ListRuns() => QueryRuns(null);

    public RunSummary? Find(long id) => QueryRuns(id).FirstOrDefault();

    private List<RunSummary> QueryRuns(long? only)
    {
        using var cmd = Command($"""
            SELECT r.id, r.uuid, g.name, c.name, r.title,
                   (SELECT count(*) FROM segments s WHERE s.run_id = r.id), r.attempt_count,
                   (SELECT count(*) FROM attempts a WHERE a.run_id = r.id),
                   r.archived, r.favorite, r.created_utc, r.modified_utc, r.source_path, r.source_sha256
            FROM runs r JOIN categories c ON c.id = r.category_id JOIN games g ON g.id = c.game_id
            {(only is null ? "" : "WHERE r.id = $only")}
            ORDER BY g.name COLLATE NOCASE, c.name COLLATE NOCASE, r.title COLLATE NOCASE, r.id
            """, ("$only", only));
        var list = new List<RunSummary>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
            list.Add(new RunSummary(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetInt32(5), r.GetInt32(6),
                r.GetInt32(7), r.GetInt64(8) != 0, r.GetInt64(9) != 0, new DateTime(r.GetInt64(10), DateTimeKind.Utc),
                new DateTime(r.GetInt64(11), DateTimeKind.Utc), r.IsDBNull(12) ? null : r.GetString(12), r.IsDBNull(13) ? null : r.GetString(13)));
        return list;
    }

    public long? FindByUuid(string uuid)
    {
        using var cmd = Command("SELECT id FROM runs WHERE uuid = $u", ("$u", uuid));
        return cmd.ExecuteScalar() is long id ? id : null;
    }

    /// <summary>
    /// Library entries imported from a file with these exact bytes, or holding the same splits (duplicate detection).
    /// Entries whose content hash is not known (saved since; it is not recalculated on every save) are hashed now — a
    /// pass over each such entry's history.
    /// </summary>
    public IReadOnlyList<RunSummary> FindDuplicates(string? sourceSha256, string contentHash, CancellationToken cancel = default)
    {
        var stale = new List<long>();
        using (var cmd = Command("SELECT id FROM runs WHERE content_hash = ''"))
        using (var r = cmd.ExecuteReader())
            while (r.Read()) stale.Add(r.GetInt64(0));
        foreach (long id in stale) { cancel.ThrowIfCancellationRequested(); EnsureContentHash(id); }
        var ids = new HashSet<long>();
        using (var cmd = Command("SELECT id FROM runs WHERE source_sha256 = $s OR content_hash = $h", ("$s", sourceSha256), ("$h", contentHash)))
        using (var r = cmd.ExecuteReader())
            while (r.Read()) ids.Add(r.GetInt64(0));
        return ListRuns().Where(s => ids.Contains(s.Id)).ToList();
    }

    /// <summary>The entry's content hash, calculated (one pass over its history) and stored when it is not known.</summary>
    public string EnsureContentHash(long id)
    {
        string? known = Scalar<string>(_db, "SELECT content_hash FROM runs WHERE id = $id", null, ("$id", id));
        if (!string.IsNullOrEmpty(known)) return known;
        string hash = ComputeContentHash(id);
        Exec(_db, "UPDATE runs SET content_hash = $h WHERE id = $id AND content_hash = ''", null, ("$id", id), ("$h", hash));
        return hash;
    }

    /// <summary>The content hash calculated from the entry's stored rows (a pass over its history; nothing cached is used).</summary>
    public string ComputeContentHash(long id, CancellationToken cancel = default)
    {
        var run = Load(id);
        var hashes = new List<LssFile.HistoryHasher>();
        foreach (var s in run.Segments)
        {
            cancel.ThrowIfCancellationRequested();
            var h = new LssFile.HistoryHasher();
            foreach (var (k, v) in s.SegmentHistory) h.Add(k, v);
            hashes.Add(h);
        }
        var (a, b) = LssFile.Hash(run, hashes);
        return $"{a:x16}{b:x16}";
    }

    /// <summary>The number of segment history entries of an entry (from the stored sizes; no pass over the history).</summary>
    public long HistoryEntries(long id) => Scalar<long>(_db, "SELECT coalesce(sum(history_count), 0) FROM segments WHERE run_id = $id", null, ("$id", id));

    /// <summary>A content hash value as the library stores it.</summary>
    public static string FormatHash((ulong, ulong) hash) => $"{hash.Item1:x16}{hash.Item2:x16}";

    // ---------------------------------------------------------------- import / add

    /// <summary>Where an added run came from (provenance; the source file itself is never changed).</summary>
    public sealed record Source(string? Path, string? Sha256);

    /// <summary>
    /// Adds a run as a new library entry in one transaction. Cancelling (or any error) rolls everything back, so the
    /// library never holds half a run.
    /// </summary>
    public long Add(Run run, Source? source = null, string title = "", IProgress<double>? progress = null, CancellationToken cancel = default) =>
        Add(new RunCopy(run, [.. run.Segments.Select(s => s.SegmentHistory)]), source, title, progress, cancel);

    public long Add(RunCopy copy, Source? source = null, string title = "", IProgress<double>? progress = null, CancellationToken cancel = default)
    {
        var run = copy.Run;
        string hash = ContentHash(copy);
        bool maintained = copy.Maintained ?? IsMaintained(run, copy.Histories);
        using var tx = _db.BeginTransaction(deferred: false);
        long now = DateTime.UtcNow.Ticks;
        long id = InsertRun(null, run, source, title, hash, maintained, now, tx);
        WriteRunLists(id, run, tx);
        long total = Math.Max(1, run.AttemptHistory.Count + copy.Histories.Sum(h => (long)h.Count));
        long done = 0;
        WriteAttempts(id, run.AttemptHistory, 0, tx);
        done += run.AttemptHistory.Count;
        var state = new SavedRun { Revision = 0 };
        using var insert = HistoryInsert(tx);
        for (int i = 0; i < run.Segments.Count; i++)
        {
            cancel.ThrowIfCancellationRequested();
            long segmentId = InsertSegment(id, i, run.Segments[i], copy.Histories[i].Count, tx);
            WriteComparisons(segmentId, run.Segments[i], tx);
            int count = insert.All(segmentId, copy.Histories[i], cancel);
            state.Order.Add(segmentId);
            state.Segments[segmentId] = new SavedSegment(SegmentKey(run.Segments[i]), i, count, copy.Histories[i].IsStoredView ? null : HistoryHash(copy.Histories[i]));
            done += count;
            progress?.Report((double)done / total);
        }
        state.AttemptCount = run.AttemptHistory.Count;
        state.AttemptHash = AttemptHash(run.AttemptHistory, run.AttemptHistory.Count);
        state.ListsKey = ListsKey(run);
        cancel.ThrowIfCancellationRequested();
        tx.Commit();
        _saved[id] = state;
        progress?.Report(1);
        return id;
    }

    /// <summary>What an import read from the file, with its report.</summary>
    public sealed record Imported(long Id, Run Header, ImportReport Report, string ContentHash, long HistoryEntries);

    /// <summary>
    /// Imports a LiveSplit splits file straight into a new library entry (Stage DB-J.2): the file is read as a stream and
    /// its history written to the database as it is read, in one transaction, so neither the XML document nor the
    /// history is held in memory (only the attempt list and the segments). Cancelling, an error or a damaged file
    /// rolls everything back: the library never shows a partly imported entry. The file is only read.
    /// <para>Afterwards the history is checked once for LiveSplit's upkeep state (a pass over it), so the first reset
    /// after opening the entry does not have to check the whole history; cancelling that check keeps the entry.</para>
    /// </summary>
    public Imported Import(string file, Source? source = null, string title = "", IProgress<LssProgress>? progress = null, CancellationToken cancel = default)
    {
        using var tx = _db.BeginTransaction(deferred: false);
        Exec(_db, "PRAGMA defer_foreign_keys = ON", tx); // segments are written before their run row (its fields come last)
        long id = Scalar<long>(_db, "SELECT coalesce(max(id), 0) + 1 FROM runs", tx);
        var sink = new ImportSink(this, id, tx, cancel);
        Run header;
        ImportReport report;
        try { (header, report) = LssReader.Read(file, sink, progress, cancel); }
        finally { sink.Dispose(); }
        var hashes = sink.Hashes(header);
        var (a, b) = LssFile.Hash(header, hashes);
        string hash = $"{a:x16}{b:x16}";
        InsertRun(id, header, source, title, hash, maintained: false, DateTime.UtcNow.Ticks, tx);
        WriteRunLists(id, header, tx);
        WriteAttempts(id, header.AttemptHistory, 0, tx);
        cancel.ThrowIfCancellationRequested();
        tx.Commit();
        try { CheckMaintained(id, cancel); }
        catch (OperationCanceledException) { } // the entry is complete; only the shortcut for the first reset is missing
        return new Imported(id, header, report, hash, sink.Entries);
    }

    /// <summary>
    /// Records whether the entry's history is in the state LiveSplit's upkeep (FixSplits) leaves it: then the first
    /// reset after opening only checks what it changed. A pass over the history; nothing in the entry is changed.
    /// </summary>
    public bool CheckMaintained(long id, CancellationToken cancel = default)
    {
        var loaded = Open(id);
        bool maintained = IsMaintained(loaded.Run, null, cancel);
        // The generated comparisons, calculated by the timer itself for this revision, so the first open needs no
        // calculation (one pass over the history per comparison; skipped when cancelled — then the timer calculates them).
        Dictionary<string, long[]>? cache = null;
        try
        {
            var engine = new TimerEngine(loaded.Run);
            engine.AdoptStoredState(loaded.Run, maintained, null);
            foreach (var method in new[] { TimingMethod.RealTime, TimingMethod.GameTime })
            {
                _ = engine.SumOfBest(method);
                foreach (string c in ComparisonNames.Generated) { cancel.ThrowIfCancellationRequested(); _ = engine.ComparisonTimes(c, method); }
            }
            cache = new Dictionary<string, long[]>(engine.ComparisonCache);
        }
        catch (OperationCanceledException) { }
        using (var tx = _db.BeginTransaction(deferred: false))
        {
            if (Scalar<long>(_db, "SELECT revision FROM runs WHERE id = $id", tx, ("$id", id)) == loaded.Revision) // not saved meanwhile
            {
                Exec(_db, "UPDATE runs SET maintained = $m WHERE id = $id", tx, ("$id", id), ("$m", maintained ? 1 : 0));
                if (cache is not null)
                {
                    Exec(_db, "DELETE FROM comparison_cache WHERE run_id = $r", tx, ("$r", id));
                    foreach (var (k, data) in cache)
                        Exec(_db, "INSERT INTO comparison_cache(run_id, key, revision, data) VALUES ($r, $k, $rev, $d)", tx,
                            ("$r", id), ("$k", k), ("$rev", loaded.Revision), ("$d", Encode(data)));
                }
            }
            tx.Commit();
        }
        if (_saved.TryGetValue(id, out var state) && state.Revision == loaded.Revision) state.Maintained = maintained;
        cancel.ThrowIfCancellationRequested();
        return maintained;
    }

    /// <summary>True when FixSplits would change nothing (checked on a copy; stored histories are only read).</summary>
    private static bool IsMaintained(Run run, IReadOnlyList<HistoryMap>? histories, CancellationToken cancel = default)
    {
        var copy = run.Clone(shareHistory: false);
        if (histories is not null)
            for (int i = 0; i < copy.Segments.Count; i++) copy.Segments[i].ReplaceHistory(histories[i].IsStoredView ? histories[i].Copy() : new HistoryMap(histories[i]));
        cancel.ThrowIfCancellationRequested();
        var before = LssFile.EditHash(copy);
        bool stable = RunMaintenance.FixSplits(copy);
        return stable && LssFile.EditHash(copy) == before && copy.Segments.All(s => !s.SegmentHistory.IsStoredView || s.SegmentHistory.Changes().Count == 0);
    }

    /// <summary>Writes a streamed import: segment rows as they start, history entries as they are read.</summary>
    private sealed class ImportSink : ILssSink, IDisposable
    {
        private readonly LibraryDatabase _lib;
        private readonly long _run;
        private readonly SqliteTransaction _tx;
        private readonly CancellationToken _cancel;
        private readonly SqliteCommand _upsert;
        private readonly List<long> _segments = [];
        private readonly List<LssFile.HistoryHasher> _hashers = [];
        private readonly List<bool> _ordered = [];
        private readonly List<int> _last = [];
        public long Entries { get; private set; }

        public ImportSink(LibraryDatabase lib, long run, SqliteTransaction tx, CancellationToken cancel)
        {
            (_lib, _run, _tx, _cancel) = (lib, run, tx, cancel);
            _upsert = Command(lib._db, """
                INSERT INTO segment_history(segment_id, attempt_id, rt, gt) VALUES ($s, $a, $rt, $gt)
                ON CONFLICT(segment_id, attempt_id) DO UPDATE SET rt = excluded.rt, gt = excluded.gt
                """, tx);
            foreach (string n in new[] { "$s", "$a", "$rt", "$gt" }) _upsert.Parameters.Add(n, SqliteType.Integer);
            _upsert.Prepare();
        }

        public void SegmentStarted(int index, Segment segment)
        {
            _segments.Add(_lib.InsertSegment(_run, index, segment, 0, _tx));
            _hashers.Add(new LssFile.HistoryHasher());
            _ordered.Add(true);
            _last.Add(int.MinValue);
        }

        public void History(int segment, int attemptId, TimePair time)
        {
            _upsert.Parameters[0].Value = _segments[segment];
            _upsert.Parameters[1].Value = attemptId;
            _upsert.Parameters[2].Value = (object?)time.RealTime?.Ticks ?? DBNull.Value;
            _upsert.Parameters[3].Value = (object?)time.GameTime?.Ticks ?? DBNull.Value;
            _upsert.ExecuteNonQuery();
            Entries++;
            if (attemptId <= _last[segment]) _ordered[segment] = false; // repeated or out of order: hashed from the table afterwards
            _last[segment] = attemptId;
            var h = _hashers[segment];
            h.Add(attemptId, time);
            _hashers[segment] = h;
            if ((Entries & 0xFFFF) == 0) _cancel.ThrowIfCancellationRequested();
        }

        public void SegmentEnded(int index, Segment segment)
        {
            long id = _segments[index];
            int count = _ordered[index] ? _hashers[index].Count
                : (int)Scalar<long>(_lib._db, "SELECT count(*) FROM segment_history WHERE segment_id = $s", _tx, ("$s", id));
            _lib.UpdateSegment(id, index, segment, count, _tx);
            _lib.WriteComparisons(id, segment, _tx);
        }

        /// <summary>The history hashes in key order (read back from the table for a segment whose ids were not in order).</summary>
        public IReadOnlyList<LssFile.HistoryHasher> Hashes(Run header)
        {
            var result = new List<LssFile.HistoryHasher>();
            for (int i = 0; i < header.Segments.Count; i++)
            {
                if (_ordered[i]) { result.Add(_hashers[i]); continue; }
                var h = new LssFile.HistoryHasher();
                using var cmd = Command(_lib._db, "SELECT attempt_id, rt, gt FROM segment_history WHERE segment_id = $s ORDER BY attempt_id", _tx, ("$s", _segments[i]));
                using var r = cmd.ExecuteReader();
                while (r.Read()) h.Add(r.GetInt32(0), HistoryStore.Pair(r, 1));
                result.Add(h);
            }
            return result;
        }

        public void Dispose() => _upsert.Dispose();
    }

    private long InsertRun(long? id, Run run, Source? source, string title, string hash, bool maintained, long now, SqliteTransaction tx)
    {
        long category = CategoryId(run.GameName, run.CategoryName, tx);
        using var cmd = Command("""
            INSERT INTO runs(id, uuid, category_id, title, offset_ticks, attempt_count, layout_path, game_icon, metadata_xml, autosplitter_xml,
                             created_utc, modified_utc, source_path, source_sha256, content_hash, maintained)
            VALUES ($id, $uuid, $cat, $title, $offset, $count, $layout, $icon, $meta, $asl, $now, $now, $src, $sha, $hash, $m)
            RETURNING id
            """, tx, ("$id", id), ("$uuid", Guid.NewGuid().ToString("D")), ("$cat", category), ("$title", title), ("$offset", run.Offset.Ticks),
            ("$count", run.AttemptCount), ("$layout", run.LayoutPath), ("$icon", Asset(run.GameIcon, tx)), ("$meta", run.MetadataXml),
            ("$asl", run.AutoSplitterSettingsXml), ("$now", now), ("$src", source?.Path), ("$sha", source?.Sha256), ("$hash", hash), ("$m", maintained ? 1 : 0));
        return (long)cmd.ExecuteScalar()!;
    }

    private long CategoryId(string game, string category, SqliteTransaction tx)
    {
        using (var cmd = Command("INSERT INTO games(name, created_utc) VALUES ($n, $t) ON CONFLICT(name) DO NOTHING", tx, ("$n", game), ("$t", DateTime.UtcNow.Ticks)))
            cmd.ExecuteNonQuery();
        long gameId = Scalar<long>(_db, "SELECT id FROM games WHERE name = $n", tx, ("$n", game));
        using (var cmd = Command("INSERT INTO categories(game_id, name) VALUES ($g, $n) ON CONFLICT(game_id, name) DO NOTHING", tx, ("$g", gameId), ("$n", category)))
            cmd.ExecuteNonQuery();
        return Scalar<long>(_db, "SELECT id FROM categories WHERE game_id = $g AND name = $n", tx, ("$g", gameId), ("$n", category));
    }

    private long? Asset(string? data, SqliteTransaction tx)
    {
        if (data is null) return null;
        string sha = Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(data)));
        using (var cmd = Command("INSERT INTO assets(sha256, data) VALUES ($s, $d) ON CONFLICT(sha256) DO NOTHING", tx, ("$s", sha), ("$d", data)))
            cmd.ExecuteNonQuery();
        return Scalar<long>(_db, "SELECT id FROM assets WHERE sha256 = $s", tx, ("$s", sha));
    }

    private void WriteRunLists(long runId, Run run, SqliteTransaction tx)
    {
        Exec(_db, "DELETE FROM comparisons WHERE run_id = $r", tx, ("$r", runId));
        Exec(_db, "DELETE FROM run_unknown_xml WHERE run_id = $r", tx, ("$r", runId));
        for (int i = 0; i < run.CustomComparisons.Count; i++)
            Exec(_db, "INSERT INTO comparisons(run_id, ordinal, name) VALUES ($r, $o, $n)", tx, ("$r", runId), ("$o", i), ("$n", run.CustomComparisons[i]));
        for (int i = 0; i < run.UnknownXml.Count; i++)
            Exec(_db, "INSERT INTO run_unknown_xml(run_id, ordinal, xml) VALUES ($r, $o, $x)", tx, ("$r", runId), ("$o", i), ("$x", run.UnknownXml[i]));
    }

    private long InsertSegment(long runId, int position, Segment s, int historyCount, SqliteTransaction tx)
    {
        using var cmd = Command("""
            INSERT INTO segments(run_id, position, name, icon, pb_rt, pb_gt, best_rt, best_gt, history_count)
            VALUES ($r, $p, $n, $i, $prt, $pgt, $brt, $bgt, $c) RETURNING id
            """, tx, ("$r", runId), ("$p", position), ("$n", s.Name), ("$i", Asset(s.Icon, tx)),
            ("$prt", s.PersonalBestSplitTime.RealTime?.Ticks), ("$pgt", s.PersonalBestSplitTime.GameTime?.Ticks),
            ("$brt", s.BestSegmentTime.RealTime?.Ticks), ("$bgt", s.BestSegmentTime.GameTime?.Ticks), ("$c", historyCount));
        return (long)cmd.ExecuteScalar()!;
    }

    private void UpdateSegment(long segmentId, int position, Segment s, int historyCount, SqliteTransaction tx) =>
        Exec(_db, """
            UPDATE segments SET position = $p, name = $n, icon = $i, pb_rt = $prt, pb_gt = $pgt, best_rt = $brt, best_gt = $bgt, history_count = $c
            WHERE id = $id
            """, tx, ("$id", segmentId), ("$p", position), ("$n", s.Name), ("$i", Asset(s.Icon, tx)),
            ("$prt", s.PersonalBestSplitTime.RealTime?.Ticks), ("$pgt", s.PersonalBestSplitTime.GameTime?.Ticks),
            ("$brt", s.BestSegmentTime.RealTime?.Ticks), ("$bgt", s.BestSegmentTime.GameTime?.Ticks), ("$c", historyCount));

    private void WriteComparisons(long segmentId, Segment s, SqliteTransaction tx)
    {
        Exec(_db, "DELETE FROM segment_comparisons WHERE segment_id = $s", tx, ("$s", segmentId));
        foreach (var (name, t) in s.Comparisons)
            Exec(_db, "INSERT INTO segment_comparisons(segment_id, name, rt, gt) VALUES ($s, $n, $rt, $gt)", tx,
                ("$s", segmentId), ("$n", name), ("$rt", t.RealTime?.Ticks), ("$gt", t.GameTime?.Ticks));
    }

    /// <summary>A prepared history insert for one transaction.</summary>
    private HistoryWriter HistoryInsert(SqliteTransaction tx) => new(_db, tx);

    private sealed class HistoryWriter : IDisposable
    {
        private readonly SqliteCommand _cmd;
        public HistoryWriter(SqliteConnection db, SqliteTransaction tx)
        {
            _cmd = Command(db, "INSERT INTO segment_history(segment_id, attempt_id, rt, gt) VALUES ($s, $a, $rt, $gt)", tx);
            foreach (string n in new[] { "$s", "$a", "$rt", "$gt" }) _cmd.Parameters.Add(n, SqliteType.Integer);
            _cmd.Prepare();
        }

        public void Insert(long segment, int key, TimePair t)
        {
            _cmd.Parameters[0].Value = segment;
            _cmd.Parameters[1].Value = key;
            _cmd.Parameters[2].Value = (object?)t.RealTime?.Ticks ?? DBNull.Value;
            _cmd.Parameters[3].Value = (object?)t.GameTime?.Ticks ?? DBNull.Value;
            _cmd.ExecuteNonQuery();
        }

        /// <summary>Every entry of a history (streamed); the number written.</summary>
        public int All(long segment, IEnumerable<KeyValuePair<int, TimePair>> history, CancellationToken cancel, int skip = 0)
        {
            int n = 0, i = 0;
            foreach (var (k, v) in history)
            {
                if (i++ < skip) continue;
                Insert(segment, k, v);
                if ((++n & 0xFFFF) == 0) cancel.ThrowIfCancellationRequested();
            }
            return n;
        }

        public void Dispose() => _cmd.Dispose();
    }

    private void WriteAttempts(long runId, IReadOnlyList<Attempt> attempts, int from, SqliteTransaction tx)
    {
        if (from >= attempts.Count) return;
        using var cmd = Command("""
            INSERT INTO attempts(run_id, ordinal, attempt_id, rt, gt, started_utc, ended_utc, pause_ticks, started_synced, ended_synced)
            VALUES ($r, $o, $a, $rt, $gt, $st, $en, $p, $ss, $es)
            """, tx);
        var ps = new[] { "$r", "$o", "$a", "$rt", "$gt", "$st", "$en", "$p", "$ss", "$es" }.Select(n => cmd.Parameters.Add(n, SqliteType.Integer)).ToArray();
        cmd.Prepare();
        ps[0].Value = runId;
        for (int i = from; i < attempts.Count; i++)
        {
            var x = attempts[i];
            ps[1].Value = i;
            ps[2].Value = x.Index;
            ps[3].Value = (object?)x.Time.RealTime?.Ticks ?? DBNull.Value;
            ps[4].Value = (object?)x.Time.GameTime?.Ticks ?? DBNull.Value;
            ps[5].Value = (object?)x.Started?.UtcTicks ?? DBNull.Value;
            ps[6].Value = (object?)x.Ended?.UtcTicks ?? DBNull.Value;
            ps[7].Value = (object?)x.PauseTime?.Ticks ?? DBNull.Value;
            ps[8].Value = x.StartedSynced ? 1 : 0;
            ps[9].Value = x.EndedSynced ? 1 : 0;
            cmd.ExecuteNonQuery();
        }
    }

    // ---------------------------------------------------------------- open

    /// <summary>Opens a run: its segment histories stay in the database (read on demand).</summary>
    public Run Load(long runId) => Open(runId).Run;

    /// <summary>A run with every history read into memory (tests, comparisons with the .lss path). A full pass.</summary>
    public Run LoadInMemory(long runId)
    {
        var run = Load(runId);
        foreach (var s in run.Segments) s.ReplaceHistory(new HistoryMap(s.SegmentHistory));
        return run;
    }

    /// <summary>
    /// Opens a run (Stage DB-J.3): the run's fields, its segments and its attempt list, read in one snapshot; segment
    /// histories are views of the database (<see cref="HistoryMap"/>) and nothing of them is read here. Also returns the
    /// comparisons cached for this revision.
    /// </summary>
    public LoadedRun Open(long runId) => Open(runId, register: true);

    /// <param name="register">False: a read-only look (Run Analytics) that leaves this connection's record of what is saved alone.</param>
    private LoadedRun Open(long runId, bool register)
    {
        using var tx = _db.BeginTransaction(deferred: true); // one consistent snapshot
        var run = new Run();
        long revision;
        bool maintained;
        using (var cmd = Command("""
            SELECT g.name, c.name, r.offset_ticks, r.attempt_count, r.layout_path, a.data, r.metadata_xml, r.autosplitter_xml, r.revision, r.maintained
            FROM runs r JOIN categories c ON c.id = r.category_id JOIN games g ON g.id = c.game_id LEFT JOIN assets a ON a.id = r.game_icon
            WHERE r.id = $id
            """, tx, ("$id", runId)))
        using (var r = cmd.ExecuteReader())
        {
            if (!r.Read()) throw new LibraryException($"Library entry {runId} does not exist.");
            run.GameName = r.GetString(0);
            run.CategoryName = r.GetString(1);
            run.Offset = TimeSpan.FromTicks(r.GetInt64(2));
            run.AttemptCount = r.GetInt32(3);
            run.LayoutPath = r.GetString(4);
            run.GameIcon = r.IsDBNull(5) ? null : r.GetString(5);
            run.MetadataXml = r.IsDBNull(6) ? null : r.GetString(6);
            run.AutoSplitterSettingsXml = r.IsDBNull(7) ? null : r.GetString(7);
            revision = r.GetInt64(8);
            maintained = r.GetInt64(9) != 0;
        }
        using (var cmd = Command("SELECT name FROM comparisons WHERE run_id = $id ORDER BY ordinal", tx, ("$id", runId)))
        using (var r = cmd.ExecuteReader())
            while (r.Read()) run.CustomComparisons.Add(r.GetString(0));
        using (var cmd = Command("SELECT xml FROM run_unknown_xml WHERE run_id = $id ORDER BY ordinal", tx, ("$id", runId)))
        using (var r = cmd.ExecuteReader())
            while (r.Read()) run.UnknownXml.Add(r.GetString(0));
        ReadAttempts(runId, run.AttemptHistory, tx);
        var state = new SavedRun { Revision = revision, Maintained = maintained };
        using (var cmd = Command("""
            SELECT s.id, s.name, a.data, s.pb_rt, s.pb_gt, s.best_rt, s.best_gt, s.history_count
            FROM segments s LEFT JOIN assets a ON a.id = s.icon WHERE s.run_id = $id ORDER BY s.position
            """, tx, ("$id", runId)))
        using (var r = cmd.ExecuteReader())
            while (r.Read())
            {
                long id = r.GetInt64(0);
                var segment = new Segment(r.GetString(1)) { Icon = r.IsDBNull(2) ? null : r.GetString(2), PersonalBestSplitTime = HistoryStore.Pair(r, 3), BestSegmentTime = HistoryStore.Pair(r, 5) };
                segment.ReplaceHistory(new HistoryMap(_store, id, r.GetInt32(7)));
                state.Order.Add(id);
                run.Segments.Add(segment);
            }
        var bySegment = state.Order.Select((id, i) => (id, i)).ToDictionary(x => x.id, x => x.i);
        using (var cmd = Command("""
            SELECT sc.segment_id, sc.name, sc.rt, sc.gt FROM segment_comparisons sc JOIN segments s ON s.id = sc.segment_id WHERE s.run_id = $id
            """, tx, ("$id", runId)))
        using (var r = cmd.ExecuteReader())
            while (r.Read()) run.Segments[bySegment[r.GetInt64(0)]].Comparisons[r.GetString(1)] = HistoryStore.Pair(r, 2);
        for (int i = 0; i < run.Segments.Count; i++)
            state.Segments[state.Order[i]] = new SavedSegment(SegmentKey(run.Segments[i]), i, run.Segments[i].SegmentHistory.Count, null);
        var cache = new Dictionary<string, long[]>(StringComparer.Ordinal);
        using (var cmd = Command("SELECT key, data FROM comparison_cache WHERE run_id = $id AND revision = $rev", tx, ("$id", runId), ("$rev", revision)))
        using (var r = cmd.ExecuteReader())
            while (r.Read()) cache[r.GetString(0)] = Decode((byte[])r.GetValue(1));
        state.AttemptCount = run.AttemptHistory.Count;
        state.AttemptHash = AttemptHash(run.AttemptHistory, run.AttemptHistory.Count);
        state.ListsKey = ListsKey(run);
        tx.Commit();
        if (register) _saved[runId] = state;
        return new LoadedRun(run, revision, maintained, cache);
    }

    private void ReadAttempts(long runId, List<Attempt> into, SqliteTransaction? tx)
    {
        using var cmd = Command("""
            SELECT attempt_id, rt, gt, started_utc, ended_utc, pause_ticks, started_synced, ended_synced
            FROM attempts WHERE run_id = $id ORDER BY ordinal
            """, tx, ("$id", runId));
        using var r = cmd.ExecuteReader();
        while (r.Read())
            into.Add(new Attempt(r.GetInt32(0), HistoryStore.Pair(r, 1),
                r.IsDBNull(3) ? null : new DateTimeOffset(r.GetInt64(3), TimeSpan.Zero), r.IsDBNull(4) ? null : new DateTimeOffset(r.GetInt64(4), TimeSpan.Zero),
                r.IsDBNull(5) ? null : TimeSpan.FromTicks(r.GetInt64(5)), r.GetInt64(6) != 0, r.GetInt64(7) != 0));
    }

    // ---------------------------------------------------------------- analytics

    /// <summary>
    /// Run Analytics for an entry without passes over <see cref="HistoryMap"/>s: <see cref="AnalyticsSnapshot.Source"/>
    /// answers the history questions with indexed queries on its own read-only connection (a consistent snapshot, so a
    /// save meanwhile is neither mixed in nor blocked). <see cref="AnalyticsSnapshot.Run"/> is the entry as opened (its
    /// attempt list and segment records) at the same revision: if a save lands between the two reads, both are read
    /// again. Dispose the snapshot when done.
    /// </summary>
    public AnalyticsSnapshot BeginAnalytics(long runId)
    {
        for (int tries = 0; ; tries++)
        {
            var reader = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
            try
            {
                reader.Open();
                var tx = reader.BeginTransaction(deferred: true);
                object? found;
                using (var cmd = Command(reader, "SELECT revision FROM runs WHERE id = $id", tx, ("$id", runId))) found = cmd.ExecuteScalar(); // starts the snapshot
                if (found is not long revision) throw new LibraryException($"Library entry {runId} does not exist.");
                var opened = Open(runId, register: false);
                if (opened.Revision == revision || tries >= 4)
                {
                    if (opened.Revision != revision) throw new LibraryConflictException("The splits kept changing while Run Analytics read them; try again.");
                    var segments = new List<long>();
                    using (var cmd = Command(reader, "SELECT id FROM segments WHERE run_id = $id ORDER BY position", tx, ("$id", runId)))
                    using (var r = cmd.ExecuteReader())
                        while (r.Read()) segments.Add(r.GetInt64(0));
                    return new AnalyticsSnapshot(opened, reader, tx, segments);
                }
                tx.Dispose();
                reader.Dispose();
            }
            catch
            {
                reader.Dispose();
                throw;
            }
        }
    }

    /// <summary>See <see cref="BeginAnalytics"/>. Not thread-safe: one report at a time.</summary>
    public sealed class AnalyticsSnapshot : IDisposable
    {
        private readonly SqliteConnection _db;
        private readonly SqliteTransaction _tx;

        internal AnalyticsSnapshot(LoadedRun opened, SqliteConnection db, SqliteTransaction tx, List<long> segments)
        {
            Opened = opened;
            _db = db;
            _tx = tx;
            Source = new Queries(db, tx, segments);
        }

        public LoadedRun Opened { get; }
        public Run Run => Opened.Run;
        public RunAnalytics.ISource Source { get; }

        public void Dispose()
        {
            _tx.Dispose();
            _db.Dispose();
        }

        /// <summary>
        /// The history questions as queries. Column names are fixed by the timing method (never taken from input); values
        /// are parameters. Reach reads only attempt ids (the primary key), segment by segment in order, like the memory pass.
        /// </summary>
        private sealed class Queries(SqliteConnection db, SqliteTransaction tx, List<long> segments) : RunAnalytics.ISource
        {
            public IReadOnlyDictionary<int, (int Last, int Count)> Reach(CancellationToken cancel)
            {
                var result = new Dictionary<int, (int Last, int Count)>();
                using var cmd = Command(db, "SELECT attempt_id FROM segment_history WHERE segment_id = $s", tx, ("$s", 0L));
                for (int i = 0; i < segments.Count; i++)
                {
                    cancel.ThrowIfCancellationRequested();
                    cmd.Parameters[0].Value = segments[i];
                    using var r = cmd.ExecuteReader();
                    while (r.Read())
                    {
                        int id = r.GetInt32(0);
                        result[id] = (i, result.GetValueOrDefault(id).Count + 1);
                    }
                }
                return result;
            }

            public IEnumerable<(int Id, long Ticks)> SingleTimes(int segment, TimingMethod method, CancellationToken cancel)
            {
                cancel.ThrowIfCancellationRequested();
                string t = method == TimingMethod.GameTime ? "gt" : "rt";
                // Single: a time, not imported (id above 0), and not after a skipped split (combined).
                string sql = segment == 0
                    ? $"SELECT h.attempt_id, h.{t} FROM segment_history h WHERE h.segment_id = $s AND h.attempt_id > 0 AND h.{t} IS NOT NULL"
                    : $"""
                      SELECT h.attempt_id, h.{t} FROM segment_history h
                      LEFT JOIN segment_history p ON p.segment_id = $p AND p.attempt_id = h.attempt_id
                      WHERE h.segment_id = $s AND h.attempt_id > 0 AND h.{t} IS NOT NULL AND (p.attempt_id IS NULL OR p.{t} IS NOT NULL)
                      """;
                using var cmd = Command(db, sql, tx, ("$s", segments[segment]), ("$p", segment == 0 ? 0L : segments[segment - 1]));
                using var r = cmd.ExecuteReader();
                while (r.Read()) yield return (r.GetInt32(0), r.GetInt64(1));
            }

            public IReadOnlyDictionary<int, long> RealTimeSums(IReadOnlyCollection<int> ids, CancellationToken cancel)
            {
                var result = new Dictionary<int, long>();
                string list = "[" + string.Join(",", ids.Distinct()) + "]";
                using var cmd = Command(db, "SELECT attempt_id, rt FROM segment_history WHERE segment_id = $s AND rt IS NOT NULL AND attempt_id IN (SELECT value FROM json_each($ids))",
                    tx, ("$s", 0L), ("$ids", list));
                foreach (long segment in segments)
                {
                    cancel.ThrowIfCancellationRequested();
                    cmd.Parameters[0].Value = segment;
                    using var r = cmd.ExecuteReader();
                    while (r.Read()) result[r.GetInt32(0)] = result.GetValueOrDefault(r.GetInt32(0)) + r.GetInt64(1);
                }
                return result;
            }
        }
    }

    // ---------------------------------------------------------------- export

    /// <summary>
    /// Writes an entry as a LiveSplit splits file (Stage DB-J.2), streamed from one read snapshot of the database: the
    /// history is never held in memory, and a save committed meanwhile is not mixed in. The file is written to a
    /// temporary name and moved into place only when complete; an existing file is replaced only then. Returns the
    /// SHA-256 of the text written (the caller compares it with what it reads back).
    /// </summary>
    public string Export(long runId, string path, IProgress<long>? progress = null, CancellationToken cancel = default)
    {
        using var reader = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        reader.Open();
        Exec(reader, "PRAGMA busy_timeout = 5000");
        using var tx = reader.BeginTransaction(deferred: true);
        using var snapshot = new SnapshotStore(reader, tx);
        var run = ReadForExport(reader, tx, runId, snapshot);
        string sha = "";
        ConfigStore.WriteAtomic(path, text =>
        {
            using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            using var tee = new HashingWriter(text, hash, progress, cancel);
            LssFile.Write(run, tee);
            tee.Flush();
            sha = Convert.ToHexStringLower(hash.GetHashAndReset());
        });
        return sha;
    }

    /// <summary>The run as <see cref="Open"/> reads it, with histories served by a snapshot connection.</summary>
    private static Run ReadForExport(SqliteConnection db, SqliteTransaction tx, long runId, SnapshotStore store)
    {
        var run = new Run();
        using (var cmd = Command(db, """
            SELECT g.name, c.name, r.offset_ticks, r.attempt_count, r.layout_path, a.data, r.metadata_xml, r.autosplitter_xml
            FROM runs r JOIN categories c ON c.id = r.category_id JOIN games g ON g.id = c.game_id LEFT JOIN assets a ON a.id = r.game_icon
            WHERE r.id = $id
            """, tx, ("$id", runId)))
        using (var r = cmd.ExecuteReader())
        {
            if (!r.Read()) throw new LibraryException($"Library entry {runId} does not exist.");
            run.GameName = r.GetString(0);
            run.CategoryName = r.GetString(1);
            run.Offset = TimeSpan.FromTicks(r.GetInt64(2));
            run.AttemptCount = r.GetInt32(3);
            run.LayoutPath = r.GetString(4);
            run.GameIcon = r.IsDBNull(5) ? null : r.GetString(5);
            run.MetadataXml = r.IsDBNull(6) ? null : r.GetString(6);
            run.AutoSplitterSettingsXml = r.IsDBNull(7) ? null : r.GetString(7);
        }
        using (var cmd = Command(db, "SELECT name FROM comparisons WHERE run_id = $id ORDER BY ordinal", tx, ("$id", runId)))
        using (var r = cmd.ExecuteReader())
            while (r.Read()) run.CustomComparisons.Add(r.GetString(0));
        using (var cmd = Command(db, "SELECT xml FROM run_unknown_xml WHERE run_id = $id ORDER BY ordinal", tx, ("$id", runId)))
        using (var r = cmd.ExecuteReader())
            while (r.Read()) run.UnknownXml.Add(r.GetString(0));
        using (var cmd = Command(db, """
            SELECT attempt_id, rt, gt, started_utc, ended_utc, pause_ticks, started_synced, ended_synced
            FROM attempts WHERE run_id = $id ORDER BY ordinal
            """, tx, ("$id", runId)))
        using (var r = cmd.ExecuteReader())
            while (r.Read())
                run.AttemptHistory.Add(new Attempt(r.GetInt32(0), HistoryStore.Pair(r, 1),
                    r.IsDBNull(3) ? null : new DateTimeOffset(r.GetInt64(3), TimeSpan.Zero), r.IsDBNull(4) ? null : new DateTimeOffset(r.GetInt64(4), TimeSpan.Zero),
                    r.IsDBNull(5) ? null : TimeSpan.FromTicks(r.GetInt64(5)), r.GetInt64(6) != 0, r.GetInt64(7) != 0));
        var order = new List<long>();
        using (var cmd = Command(db, """
            SELECT s.id, s.name, a.data, s.pb_rt, s.pb_gt, s.best_rt, s.best_gt, s.history_count
            FROM segments s LEFT JOIN assets a ON a.id = s.icon WHERE s.run_id = $id ORDER BY s.position
            """, tx, ("$id", runId)))
        using (var r = cmd.ExecuteReader())
            while (r.Read())
            {
                var segment = new Segment(r.GetString(1)) { Icon = r.IsDBNull(2) ? null : r.GetString(2), PersonalBestSplitTime = HistoryStore.Pair(r, 3), BestSegmentTime = HistoryStore.Pair(r, 5) };
                segment.ReplaceHistory(new HistoryMap(store, r.GetInt64(0), r.GetInt32(7)));
                order.Add(r.GetInt64(0));
                run.Segments.Add(segment);
            }
        var bySegment = order.Select((id, i) => (id, i)).ToDictionary(x => x.id, x => x.i);
        using (var cmd = Command(db, """
            SELECT sc.segment_id, sc.name, sc.rt, sc.gt FROM segment_comparisons sc JOIN segments s ON s.id = sc.segment_id WHERE s.run_id = $id
            """, tx, ("$id", runId)))
        using (var r = cmd.ExecuteReader())
            while (r.Read()) run.Segments[bySegment[r.GetInt64(0)]].Comparisons[r.GetString(1)] = HistoryStore.Pair(r, 2);
        return run;
    }

    /// <summary>History reads inside one read transaction (an export's consistent snapshot).</summary>
    private sealed class SnapshotStore(SqliteConnection db, SqliteTransaction tx) : IHistoryStore, IDisposable
    {
        private SqliteCommand? _read;
        public long Generation => 0;

        public int Read(long segment, int after, KeyValuePair<int, TimePair>[] buffer)
        {
            if (_read is null)
            {
                _read = Command(db, "SELECT attempt_id, rt, gt FROM segment_history WHERE segment_id = $s AND attempt_id > $a ORDER BY attempt_id LIMIT $n", tx);
                foreach (string n in new[] { "$s", "$a", "$n" }) _read.Parameters.Add(n, SqliteType.Integer);
                _read.Prepare();
            }
            _read.Parameters[0].Value = segment;
            _read.Parameters[1].Value = after;
            _read.Parameters[2].Value = buffer.Length;
            int count = 0;
            using var r = _read.ExecuteReader();
            while (r.Read()) buffer[count++] = new(r.GetInt32(0), HistoryStore.Pair(r, 1));
            return count;
        }

        public bool TryGetLast(long segment, out KeyValuePair<int, TimePair> last)
        {
            using var cmd = Command(db, "SELECT attempt_id, rt, gt FROM segment_history WHERE segment_id = $s ORDER BY attempt_id DESC LIMIT 1", tx, ("$s", segment));
            using var r = cmd.ExecuteReader();
            if (r.Read()) { last = new(r.GetInt32(0), HistoryStore.Pair(r, 1)); return true; }
            last = default;
            return false;
        }

        public bool TryGet(long segment, int key, out TimePair value)
        {
            using var cmd = Command(db, "SELECT rt, gt FROM segment_history WHERE segment_id = $s AND attempt_id = $a", tx, ("$s", segment), ("$a", key));
            using var r = cmd.ExecuteReader();
            if (r.Read()) { value = HistoryStore.Pair(r, 0); return true; }
            value = default;
            return false;
        }

        public void Corrections(long segment, long generation, Func<int, bool> skip, Action<int, TimePair?> add) { }
        public bool WasReplaced(long segment, long generation) => false;

        public IReadOnlyList<KeyValuePair<int, TimePair>> WithoutTime(long segment, TimingMethod method)
        {
            using var cmd = Command(db, $"SELECT attempt_id, rt, gt FROM segment_history WHERE segment_id = $s AND (rt IS NULL OR gt IS NULL) AND {(method == TimingMethod.RealTime ? "rt" : "gt")} IS NULL ORDER BY attempt_id", tx, ("$s", segment));
            var list = new List<KeyValuePair<int, TimePair>>();
            using var r = cmd.ExecuteReader();
            while (r.Read()) list.Add(new(r.GetInt32(0), HistoryStore.Pair(r, 1)));
            return list;
        }
        public void Dispose() => _read?.Dispose();
    }

    /// <summary>Passes text through while hashing its UTF-8 bytes (an export's checksum without reading the file again).</summary>
    private sealed class HashingWriter(TextWriter inner, IncrementalHash hash, IProgress<long>? progress, CancellationToken cancel) : TextWriter
    {
        private readonly System.Text.Encoder _encoder = new System.Text.UTF8Encoding(false).GetEncoder();
        private readonly byte[] _bytes = new byte[1 << 16];
        private long _total, _reported;
        public override System.Text.Encoding Encoding => System.Text.Encoding.UTF8;

        public override void Write(char value) => Write([value]);
        public override void Write(char[] buffer, int index, int count) => Write(buffer.AsSpan(index, count));
        public override void Write(string? value) { if (value is not null) Write(value.AsSpan()); }

        public override void Write(ReadOnlySpan<char> chars)
        {
            inner.Write(chars);
            while (chars.Length > 0)
            {
                int take = Math.Min(chars.Length, 16384);
                int n = _encoder.GetBytes(chars[..take], _bytes, flush: false);
                hash.AppendData(_bytes, 0, n);
                _total += n;
                chars = chars[take..];
            }
            if (_total - _reported >= 1 << 20)
            {
                _reported = _total;
                cancel.ThrowIfCancellationRequested();
                progress?.Report(_total);
                cancel.ThrowIfCancellationRequested();
            }
        }

        public override void Flush()
        {
            int n = _encoder.GetBytes([], _bytes, flush: true);
            hash.AppendData(_bytes, 0, n);
            inner.Flush();
            progress?.Report(_total);
        }
    }

    // ---------------------------------------------------------------- incremental save

    /// <summary>What was in the database after this instance's last open or save of a run.</summary>
    private sealed class SavedRun
    {
        public long Revision;
        public bool Maintained;
        public readonly List<long> Order = []; // segment ids by position
        public readonly Dictionary<long, SavedSegment> Segments = [];
        public int AttemptCount;
        public UInt128 AttemptHash;
        public string ListsKey = "";
    }

    /// <summary>A stored segment: its fields, position, history size and (for histories written from memory) a hash of it.</summary>
    private sealed record SavedSegment(string Key, int Position, int Count, UInt128? Hash);

    /// <summary>Rows written by the last <see cref="Save"/> (tests and the benchmark).</summary>
    public long LastSaveRows { get; private set; }

    /// <summary>The revision a run had when it was opened or last saved in this library object (null: not opened here).</summary>
    public long? OpenedRevision(long runId) => _saved.TryGetValue(runId, out var state) ? state.Revision : null;

    /// <summary>
    /// Saves a run that was opened from (or added to) this library, in one transaction (Stage DB-J.5). Only changes are
    /// written, and nothing unchanged is read or hashed:
    /// <list type="bullet">
    /// <item>A history opened from the library writes the entries changed in this session (a new attempt: its entries);
    /// entries already saved are skipped.</item>
    /// <item>A history held in memory (cleared or merged in the editor, a new segment) is compared with what was last
    /// written from it: grown histories get the new entries, others are rewritten.</item>
    /// <item>Segments are matched by their stored row, so reordering moves rows instead of copying history.</item>
    /// </list>
    /// A save is refused if the entry was changed in the database by someone else since it was opened (nothing is written).
    /// The comparisons the timer calculated for this state (<see cref="RunCopy.Comparisons"/>) are cached with the new revision.
    /// </summary>
    public void Save(long runId, RunCopy copy)
    {
        if (!_saved.TryGetValue(runId, out var state)) throw new InvalidOperationException("Open or add the run in this library before saving it.");
        var run = copy.Run;
        long rows = 0;
        var writes = new List<(long Segment, int Key, TimePair? Before, TimePair? After)>();
        var rewritten = new List<long>();
        using var tx = _db.BeginTransaction(deferred: false);
        long revision = Scalar<long>(_db, "SELECT revision FROM runs WHERE id = $id", tx, ("$id", runId));
        if (revision != state.Revision)
            throw new LibraryConflictException("These splits were changed in the library by another LinuXSplit window or program since they were opened. Nothing was saved; reopen them first.");
        bool inMemory = copy.Histories.All(h => !h.IsStoredView);
        string hash = inMemory ? ContentHash(copy) : ""; // with stored histories: recalculated when needed (FindDuplicates)
        bool maintained = copy.Maintained ?? false;
        long category = CategoryId(run.GameName, run.CategoryName, tx);
        Exec(_db, """
            UPDATE runs SET category_id = $cat, offset_ticks = $offset, attempt_count = $count, layout_path = $layout, game_icon = $icon,
                            metadata_xml = $meta, autosplitter_xml = $asl, modified_utc = $now, revision = revision + 1, content_hash = $hash,
                            maintained = $m
            WHERE id = $id
            """, tx, ("$id", runId), ("$cat", category), ("$offset", run.Offset.Ticks), ("$count", run.AttemptCount), ("$layout", run.LayoutPath),
            ("$icon", Asset(run.GameIcon, tx)), ("$meta", run.MetadataXml), ("$asl", run.AutoSplitterSettingsXml), ("$now", DateTime.UtcNow.Ticks),
            ("$hash", hash), ("$m", maintained ? 1 : 0));
        rows++;
        string lists = ListsKey(run);
        if (lists != state.ListsKey) { WriteRunLists(runId, run, tx); rows += run.CustomComparisons.Count + run.UnknownXml.Count; }

        // Attempts: appended ones are inserted; any other change rewrites the list (the list is in memory).
        int keep = run.AttemptHistory.Count >= state.AttemptCount && AttemptHash(run.AttemptHistory, state.AttemptCount) == state.AttemptHash ? state.AttemptCount : 0;
        if (keep == 0) Exec(_db, "DELETE FROM attempts WHERE run_id = $r", tx, ("$r", runId));
        WriteAttempts(runId, run.AttemptHistory, keep, tx);
        rows += run.AttemptHistory.Count - keep;

        // Which stored row each segment uses: its own (a history opened from the library), else the row that was at
        // its position (a history in memory), else a new row.
        int n = run.Segments.Count;
        var ids = new long[n];
        var stored = new bool[n];
        var claimed = new HashSet<long>();
        for (int i = 0; i < n; i++)
        {
            var h = copy.Histories[i];
            if (h.IsStoredView && ReferenceEquals(h.Store, _store) && state.Segments.ContainsKey(h.Segment) && claimed.Add(h.Segment))
                (ids[i], stored[i]) = (h.Segment, true);
        }
        for (int i = 0; i < n; i++)
            if (ids[i] == 0 && i < state.Order.Count && claimed.Add(state.Order[i])) ids[i] = state.Order[i];
        foreach (long old in state.Order)
            if (!claimed.Contains(old))
            {
                Exec(_db, "DELETE FROM segments WHERE id = $s", tx, ("$s", old)); // cascades to its history
                rewritten.Add(old);
                rows++;
            }
        bool moved = false;
        for (int i = 0; i < n && !moved; i++) moved = ids[i] == 0 ? i < state.Order.Count : state.Segments[ids[i]].Position != i;
        if (moved) Exec(_db, "UPDATE segments SET position = -1 - position WHERE run_id = $r", tx, ("$r", runId)); // positions are unique

        var newState = new Dictionary<long, SavedSegment>();
        var order = new List<long>();
        using var insert = HistoryInsert(tx);
        using var upsert = Command("""
            INSERT INTO segment_history(segment_id, attempt_id, rt, gt) VALUES ($s, $a, $rt, $gt)
            ON CONFLICT(segment_id, attempt_id) DO UPDATE SET rt = excluded.rt, gt = excluded.gt
            """, tx);
        foreach (string p in new[] { "$s", "$a", "$rt", "$gt" }) upsert.Parameters.Add(p, SqliteType.Integer);
        using var delete = Command("DELETE FROM segment_history WHERE segment_id = $s AND attempt_id = $a", tx);
        foreach (string p in new[] { "$s", "$a" }) delete.Parameters.Add(p, SqliteType.Integer);
        using var get = Command("SELECT rt, gt FROM segment_history WHERE segment_id = $s AND attempt_id = $a", tx);
        foreach (string p in new[] { "$s", "$a" }) get.Parameters.Add(p, SqliteType.Integer);

        for (int i = 0; i < n; i++)
        {
            var s = run.Segments[i];
            var h = copy.Histories[i];
            string key = SegmentKey(s);
            int count = h.Count;
            long id = ids[i];
            if (id == 0)
            {
                id = InsertSegment(runId, i, s, count, tx);
                WriteComparisons(id, s, tx);
                insert.All(id, h, CancellationToken.None);
                rows += 1 + s.Comparisons.Count + count;
                newState[id] = new SavedSegment(key, i, count, h.IsStoredView ? null : HistoryHash(h));
                order.Add(id);
                continue;
            }
            var old = state.Segments[id];
            if (key != old.Key || old.Position != i || moved || old.Count != count)
            {
                UpdateSegment(id, i, s, count, tx);
                rows++;
                if (key != old.Key) { WriteComparisons(id, s, tx); rows += s.Comparisons.Count; }
            }
            UInt128? newHash = null;
            if (stored[i])
            {
                foreach (var (k, v) in h.Changes())
                {
                    if (_store.IsWritten(id, k, v)) continue;
                    get.Parameters[0].Value = id;
                    get.Parameters[1].Value = k;
                    TimePair? before = null;
                    using (var r = get.ExecuteReader()) if (r.Read()) before = HistoryStore.Pair(r, 0);
                    if (before == v)
                    {
                        // Already stored like this (e.g. after the library was opened again): nothing to write; the store
                        // only notes it as written.
                        writes.Add((id, k, before, v));
                        continue;
                    }
                    if (v is { } value)
                    {
                        upsert.Parameters[0].Value = id;
                        upsert.Parameters[1].Value = k;
                        upsert.Parameters[2].Value = (object?)value.RealTime?.Ticks ?? DBNull.Value;
                        upsert.Parameters[3].Value = (object?)value.GameTime?.Ticks ?? DBNull.Value;
                        upsert.ExecuteNonQuery();
                    }
                    else if (before is not null)
                    {
                        delete.Parameters[0].Value = id;
                        delete.Parameters[1].Value = k;
                        delete.ExecuteNonQuery();
                    }
                    writes.Add((id, k, before, v));
                    rows++;
                }
            }
            else
            {
                // A history in memory: append when what was written from it is still its beginning, else rewrite.
                var (prefix, full) = HistoryHashes(h, old.Count);
                newHash = full;
                if (old.Hash is { } oldHash && count >= old.Count && prefix == oldHash)
                    rows += insert.All(id, h, CancellationToken.None, skip: old.Count);
                else
                {
                    Exec(_db, "DELETE FROM segment_history WHERE segment_id = $s", tx, ("$s", id));
                    rows += insert.All(id, h, CancellationToken.None);
                    rewritten.Add(id);
                }
            }
            newState[id] = new SavedSegment(key, i, count, newHash);
            order.Add(id);
        }

        // The timer's generated comparisons for exactly this state (same data version), for the next open.
        Exec(_db, "DELETE FROM comparison_cache WHERE run_id = $r", tx, ("$r", runId));
        if (copy.Comparisons is { } comparisons)
            foreach (var (k, data) in comparisons)
                Exec(_db, "INSERT INTO comparison_cache(run_id, key, revision, data) VALUES ($r, $k, $rev, $d)", tx,
                    ("$r", runId), ("$k", k), ("$rev", revision + 1), ("$d", Encode(data)));

        _store.Commit(tx, writes, rewritten);
        state.Revision = revision + 1;
        state.Maintained = maintained;
        state.Order.Clear();
        state.Order.AddRange(order);
        state.Segments.Clear();
        foreach (var (k, v) in newState) state.Segments[k] = v;
        state.AttemptCount = run.AttemptHistory.Count;
        state.AttemptHash = AttemptHash(run.AttemptHistory, run.AttemptHistory.Count);
        state.ListsKey = lists;
        LastSaveRows = rows;
    }

    private static byte[] Encode(long[] data)
    {
        var bytes = new byte[data.Length * 8];
        for (int i = 0; i < data.Length; i++) System.Buffers.Binary.BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(i * 8), data[i]);
        return bytes;
    }

    private static long[] Decode(byte[] bytes)
    {
        var data = new long[bytes.Length / 8];
        for (int i = 0; i < data.Length; i++) data[i] = System.Buffers.Binary.BinaryPrimitives.ReadInt64LittleEndian(bytes.AsSpan(i * 8));
        return data;
    }

    private static string SegmentKey(Segment s)
    {
        var sb = new System.Text.StringBuilder();
        sb.Append(s.Name).Append('\0').Append(s.Icon is null ? "-" : Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(s.Icon))))
            .Append('\0').Append(Ticks(s.PersonalBestSplitTime)).Append('\0').Append(Ticks(s.BestSegmentTime));
        foreach (var (k, v) in s.Comparisons.OrderBy(c => c.Key, StringComparer.Ordinal)) sb.Append('\0').Append(k).Append('=').Append(Ticks(v));
        return sb.ToString();
    }

    private static string ListsKey(Run run) => string.Join("\0", run.CustomComparisons) + "\u0001" + string.Join("\0", run.UnknownXml);

    private static string Ticks(TimePair t) => $"{t.RealTime?.Ticks.ToString() ?? "n"}/{t.GameTime?.Ticks.ToString() ?? "n"}";

    private static UInt128 HistoryHash(HistoryMap h) => HistoryHashes(h, h.Count).Full;

    /// <summary>The hash of the first <paramref name="prefixCount"/> entries and of all entries, in one pass (histories in memory).</summary>
    private static (UInt128 Prefix, UInt128 Full) HistoryHashes(HistoryMap h, int prefixCount)
    {
        var x = new Hasher();
        UInt128 prefix = prefixCount == 0 ? x.Value : default;
        int i = 0;
        foreach (var (k, v) in h)
        {
            x.Add(k); x.Add(v);
            if (++i == prefixCount) prefix = x.Value;
        }
        return (prefixCount <= i ? prefix : default, x.Value);
    }

    private static UInt128 AttemptHash(IReadOnlyList<Attempt> attempts, int count)
    {
        var x = new Hasher();
        for (int i = 0; i < count; i++)
        {
            var a = attempts[i];
            x.Add(a.Index); x.Add(a.Time); x.Add(a.Started?.UtcTicks ?? long.MinValue); x.Add(a.Ended?.UtcTicks ?? long.MinValue);
            x.Add(a.PauseTime?.Ticks ?? long.MinValue); x.Add((a.StartedSynced ? 1 : 0) | (a.EndedSynced ? 2 : 0));
        }
        return x.Value;
    }

    /// <summary>Two independent 64-bit mixes (128 bits), as the .lss change detection uses.</summary>
    private struct Hasher()
    {
        private ulong _a = 14695981039346656037UL, _b = 0x9E3779B97F4A7C15UL;
        public void Add(long v)
        {
            _a = (_a ^ (ulong)v) * 1099511628211UL;
            _b = ulong.RotateLeft(_b ^ ((ulong)v * 0xC2B2AE3D27D4EB4FUL), 31) * 0x9E3779B97F4A7C15UL;
        }
        public void Add(TimePair t) { Add(t.RealTime?.Ticks ?? long.MinValue); Add(t.GameTime?.Ticks ?? long.MinValue); }
        public readonly UInt128 Value => new(_a, _b);
    }

    /// <summary>A hash of the splits' content (duplicate detection across files with different bytes); the same as <see cref="LssFile.Hash(Run)"/>.</summary>
    public static string ContentHash(RunCopy copy)
    {
        var (a, b) = LssFile.Hash(copy);
        return $"{a:x16}{b:x16}";
    }

    // ---------------------------------------------------------------- library management

    public void SetArchived(long runId, bool archived) => Exec(_db, "UPDATE runs SET archived = $v WHERE id = $id", null, ("$id", runId), ("$v", archived ? 1 : 0));
    public void SetFavorite(long runId, bool favorite) => Exec(_db, "UPDATE runs SET favorite = $v WHERE id = $id", null, ("$id", runId), ("$v", favorite ? 1 : 0));
    public void SetTitle(long runId, string title) => Exec(_db, "UPDATE runs SET title = $v WHERE id = $id", null, ("$id", runId), ("$v", title));

    /// <summary>Removes an entry and its history from the library (in one transaction). Files outside the library are never touched.</summary>
    public void Remove(long runId)
    {
        var segments = new List<long>();
        using (var cmd = Command("SELECT id FROM segments WHERE run_id = $id", ("$id", runId)))
        using (var r = cmd.ExecuteReader())
            while (r.Read()) segments.Add(r.GetInt64(0));
        using var tx = _db.BeginTransaction(deferred: false);
        Exec(_db, "DELETE FROM runs WHERE id = $id", tx, ("$id", runId));
        // Games and categories without entries, and icons nothing uses any more.
        Exec(_db, "DELETE FROM categories WHERE id NOT IN (SELECT category_id FROM runs)", tx);
        Exec(_db, "DELETE FROM games WHERE id NOT IN (SELECT game_id FROM categories)", tx);
        Exec(_db, "DELETE FROM assets WHERE id NOT IN (SELECT game_icon FROM runs WHERE game_icon IS NOT NULL UNION SELECT icon FROM segments WHERE icon IS NOT NULL)", tx);
        _store.Commit(tx, [], segments);
        _saved.Remove(runId);
    }

    // ---------------------------------------------------------------- maintenance

    /// <summary>SQLite's integrity and foreign key checks (read-only). Empty: no problems found.</summary>
    public IReadOnlyList<string> CheckIntegrity(bool quick = false)
    {
        var problems = new List<string>();
        using (var cmd = Command(quick ? "PRAGMA quick_check" : "PRAGMA integrity_check"))
        using (var r = cmd.ExecuteReader())
            while (r.Read()) if (r.GetString(0) != "ok") problems.Add(r.GetString(0));
        using (var cmd = Command("PRAGMA foreign_key_check"))
        using (var r = cmd.ExecuteReader())
            while (r.Read()) problems.Add($"foreign key: {r.GetString(0)} row {(r.IsDBNull(1) ? "?" : r.GetInt64(1).ToString())} refers to a missing {r.GetString(2)} row");
        return problems;
    }

    /// <summary>
    /// A consistent copy of the whole database while it stays in use (SQLite's online backup API). The target is
    /// written to a temporary file and renamed into place, so an interrupted backup never leaves a half-written file
    /// under the final name.
    /// </summary>
    public void Backup(string target)
    {
        string temp = target + ".partial";
        File.Delete(temp);
        using (var dest = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = temp, Mode = SqliteOpenMode.ReadWriteCreate, Pooling = false }.ToString()))
        {
            dest.Open();
            _db.BackupDatabase(dest);
            Exec(dest, "PRAGMA journal_mode = DELETE"); // a single self-contained file
        }
        // Verified with a plain connection: a backup taken before an upgrade has the older format, which Open refuses read-only.
        using (var check = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = temp, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString()))
        {
            check.Open();
            string? result = Scalar<string>(check, "PRAGMA quick_check");
            if (result != "ok") throw new LibraryException("The backup did not verify: " + result);
            if (Scalar<long>(check, "PRAGMA application_id") != Schema.ApplicationId) throw new LibraryException("The backup did not verify: not a library database.");
        }
        File.Move(temp, target, overwrite: true);
    }

    /// <summary>Space used by the database file, with the free (reusable) part.</summary>
    public (long FileBytes, long FreeBytes, long WalBytes) Usage()
    {
        long pageSize = Scalar<long>(_db, "PRAGMA page_size");
        long free = Scalar<long>(_db, "PRAGMA freelist_count") * pageSize;
        long wal = File.Exists(Path + "-wal") ? new FileInfo(Path + "-wal").Length : 0;
        return (new FileInfo(Path).Length, free, wal);
    }

    /// <summary>Rows per table (Storage usage view).</summary>
    public IReadOnlyList<(string Table, long Rows)> TableRows() =>
        new[] { "games", "categories", "runs", "segments", "segment_history", "attempts", "segment_comparisons", "comparisons", "assets" }
            .Select(t => (t, Scalar<long>(_db, $"SELECT count(*) FROM {t}"))).ToList(); // fixed table names, no user input

    /// <summary>Copies the WAL into the database file (PRAGMA wal_checkpoint(TRUNCATE)).</summary>
    public void Checkpoint() => Exec(_db, "PRAGMA wal_checkpoint(TRUNCATE)");

    /// <summary>Rebuilds the file to return free space to the system. Only on request: it rewrites the whole database.</summary>
    public void Compact() { Exec(_db, "VACUUM"); Checkpoint(); }

    /// <summary>Lets SQLite refresh its query planner statistics (cheap; run when closing).</summary>
    public void Optimize() => Exec(_db, "PRAGMA optimize");

    public void Dispose()
    {
        try { if (_db.State == System.Data.ConnectionState.Open && _db.ConnectionString.Contains("ReadOnly", StringComparison.Ordinal) == false) Optimize(); }
        catch (SqliteException) { }
        _db.Dispose();
    }

    // ---------------------------------------------------------------- helpers

    private SqliteCommand Command(string sql, params (string Name, object? Value)[] args) => Command(sql, null, args);

    private SqliteCommand Command(string sql, SqliteTransaction? tx, params (string Name, object? Value)[] args) => Command(_db, sql, tx, args);

    private static SqliteCommand Command(SqliteConnection db, string sql, SqliteTransaction? tx, params (string Name, object? Value)[] args)
    {
        var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        cmd.Transaction = tx;
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return cmd;
    }

    private static void Exec(SqliteConnection db, string sql, SqliteTransaction? tx = null, params (string Name, object? Value)[] args)
    {
        using var cmd = Command(db, sql, tx, args);
        cmd.ExecuteNonQuery();
    }

    private static T? Scalar<T>(SqliteConnection db, string sql, SqliteTransaction? tx = null, params (string Name, object? Value)[] args)
    {
        using var cmd = Command(db, sql, tx, args);
        object? v = cmd.ExecuteScalar();
        return v is null or DBNull ? default : (T)Convert.ChangeType(v, typeof(T), System.Globalization.CultureInfo.InvariantCulture);
    }
}
