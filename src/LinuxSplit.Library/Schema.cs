namespace LinuxSplit.Library;

/// <summary>
/// The library database schema. Versioned with <c>PRAGMA user_version</c>; <c>application_id</c> marks the file as a
/// LinuXSplit library so another program's database is refused instead of being written to.
/// <list type="bullet">
/// <item>Times are exact integer ticks (100 ns, the same unit as TimeSpan and as LiveSplit's files); NULL means
/// "no time", which is not the same as zero. No floating-point seconds are stored.</item>
/// <item>Rows have stable integer ids. Tables keyed by their natural key (histories, attempts, comparison values) are
/// WITHOUT ROWID, so the primary key index is the table and is not stored twice.</item>
/// <item>Raw XML that LinuXSplit does not interpret (Metadata, AutoSplitterSettings, unknown elements) is kept
/// verbatim, so an export writes it back unchanged.</item>
/// <item>Icons (base64 text, as in .lss files) are stored once per distinct image in <c>assets</c>.</item>
/// </list>
/// </summary>
public static class Schema
{
    /// <summary>"LXSP" (PRAGMA application_id).</summary>
    public const int ApplicationId = 0x4C585350;
    public const int Version = 2;

    /// <summary>
    /// Version 2 (Stage DB-J): histories are read on demand, so a segment knows its history size without counting
    /// rows; a run records whether its history is in the state LiveSplit's upkeep leaves it (the first reset after
    /// opening then only checks what it changed); generated comparisons are cached per revision (opening does not
    /// recalculate them); attempts can be found by id. The content hash changed form (it is recalculated on demand).
    /// </summary>
    internal const string V2 = """
        ALTER TABLE runs ADD COLUMN maintained INTEGER NOT NULL DEFAULT 0;
        ALTER TABLE segments ADD COLUMN history_count INTEGER NOT NULL DEFAULT 0;
        UPDATE segments SET history_count = (SELECT count(*) FROM segment_history h WHERE h.segment_id = segments.id);
        UPDATE runs SET content_hash = '';
        CREATE TABLE comparison_cache(
            run_id INTEGER NOT NULL REFERENCES runs(id) ON DELETE CASCADE,
            key TEXT NOT NULL,
            revision INTEGER NOT NULL,
            data BLOB NOT NULL,
            PRIMARY KEY(run_id, key)
        ) WITHOUT ROWID;
        CREATE INDEX attempts_by_id ON attempts(run_id, attempt_id);
        CREATE INDEX segment_history_skipped ON segment_history(segment_id, attempt_id) WHERE rt IS NULL OR gt IS NULL;
        """;

    internal const string V1 = """
        CREATE TABLE meta(
            key TEXT PRIMARY KEY,
            value TEXT NOT NULL
        ) WITHOUT ROWID;

        CREATE TABLE assets(
            id INTEGER PRIMARY KEY,
            sha256 TEXT NOT NULL UNIQUE,
            data TEXT NOT NULL
        );

        CREATE TABLE games(
            id INTEGER PRIMARY KEY,
            name TEXT NOT NULL UNIQUE,
            favorite INTEGER NOT NULL DEFAULT 0,
            created_utc INTEGER NOT NULL
        );

        CREATE TABLE categories(
            id INTEGER PRIMARY KEY,
            game_id INTEGER NOT NULL REFERENCES games(id),
            name TEXT NOT NULL,
            UNIQUE(game_id, name)
        );

        CREATE TABLE runs(
            id INTEGER PRIMARY KEY,
            uuid TEXT NOT NULL UNIQUE,
            category_id INTEGER NOT NULL REFERENCES categories(id),
            title TEXT NOT NULL DEFAULT '',
            offset_ticks INTEGER NOT NULL,
            attempt_count INTEGER NOT NULL,
            layout_path TEXT NOT NULL,
            game_icon INTEGER REFERENCES assets(id),
            metadata_xml TEXT,
            autosplitter_xml TEXT,
            archived INTEGER NOT NULL DEFAULT 0,
            favorite INTEGER NOT NULL DEFAULT 0,
            created_utc INTEGER NOT NULL,
            modified_utc INTEGER NOT NULL,
            revision INTEGER NOT NULL DEFAULT 0,
            source_path TEXT,
            source_sha256 TEXT,
            content_hash TEXT NOT NULL
        );
        CREATE INDEX runs_category ON runs(category_id);
        CREATE INDEX runs_source_sha256 ON runs(source_sha256);
        CREATE INDEX runs_content_hash ON runs(content_hash);

        CREATE TABLE run_unknown_xml(
            run_id INTEGER NOT NULL REFERENCES runs(id) ON DELETE CASCADE,
            ordinal INTEGER NOT NULL,
            xml TEXT NOT NULL,
            PRIMARY KEY(run_id, ordinal)
        ) WITHOUT ROWID;

        CREATE TABLE comparisons(
            run_id INTEGER NOT NULL REFERENCES runs(id) ON DELETE CASCADE,
            ordinal INTEGER NOT NULL,
            name TEXT NOT NULL,
            PRIMARY KEY(run_id, ordinal)
        ) WITHOUT ROWID;

        CREATE TABLE segments(
            id INTEGER PRIMARY KEY,
            run_id INTEGER NOT NULL REFERENCES runs(id) ON DELETE CASCADE,
            position INTEGER NOT NULL,
            name TEXT NOT NULL,
            icon INTEGER REFERENCES assets(id),
            pb_rt INTEGER, pb_gt INTEGER,
            best_rt INTEGER, best_gt INTEGER,
            UNIQUE(run_id, position)
        );

        CREATE TABLE segment_comparisons(
            segment_id INTEGER NOT NULL REFERENCES segments(id) ON DELETE CASCADE,
            name TEXT NOT NULL,
            rt INTEGER, gt INTEGER,
            PRIMARY KEY(segment_id, name)
        ) WITHOUT ROWID;

        CREATE TABLE segment_history(
            segment_id INTEGER NOT NULL REFERENCES segments(id) ON DELETE CASCADE,
            attempt_id INTEGER NOT NULL,
            rt INTEGER, gt INTEGER,
            PRIMARY KEY(segment_id, attempt_id)
        ) WITHOUT ROWID;

        CREATE TABLE attempts(
            run_id INTEGER NOT NULL REFERENCES runs(id) ON DELETE CASCADE,
            ordinal INTEGER NOT NULL,
            attempt_id INTEGER NOT NULL,
            rt INTEGER, gt INTEGER,
            started_utc INTEGER, ended_utc INTEGER,
            pause_ticks INTEGER,
            started_synced INTEGER NOT NULL,
            ended_synced INTEGER NOT NULL,
            PRIMARY KEY(run_id, ordinal)
        ) WITHOUT ROWID;
        """;
}
