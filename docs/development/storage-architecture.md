# Native storage architecture (experimental SQLite library)

User guide: [../native-storage.md](../native-storage.md). This page covers the design, the schema and the decisions
behind them.

## Persistence audit (before this milestone)

| Data | Format | Code |
|---|---|---|
| Splits (segments, PB, golds, comparisons, attempt and segment history, metadata, icons, autosplitter settings, unknown elements) | LiveSplit `.lss` XML | `LinuxSplit.Layout/Lss.cs` (`LssFile`): XDocument read, streaming write via `ConfigStore.WriteAtomic` (temp file + rename) |
| Recovery copy of the splits in use | `.lss` | `AppController.SaveRun`/`ScheduleRecoverySave` |
| Splits backups | `.lss` copies in `backups/splits` (newest 20 per name) | `ConfigStore.BackupSplitsFile`/`BackupRun` |
| Settings, layouts, modes, statistics | JSON | `ConfigStore`, `AppSettings` |

The timer engine, the comparison generators, the splits editor and Run History all work on one in-memory `Run`
(`LinuxSplit.Timing/RunModel.cs`) that holds the full history. Saving copies it with `TimerEngine.CopyRunForSaving`
(segment by segment under brief locks), so a save never blocks the timer for long.

## Design

- **One model, two backends.** The library maps the same `Run` to tables and back (`LinuxSplit.Library`,
  `LibraryDatabase`). There is no second timer engine, no second set of comparison algorithms and no
  backend-specific speedrunning rule: whatever backend loaded the run, the same engine code computes comparisons, sums
  of best and history views. Tests check this (`storage` probe group: every comparison and the sum of best are equal
  from `.lss` and from the library).
- **One location at a time.** The splits in use are either a file (`AppSettings.CurrentSplitsPath`) or a library entry
  (`StorageSettings.CurrentEntry`), never both. Save writes to that location. Save As to a file moves them to the file.
  Export writes a copy without changing the location. There is no two-way synchronisation, so nothing can diverge.
- **Opt-in.** `StorageSettings.Backend` defaults to `Xml`. Nothing creates a library file until the user turns the
  library on and saves or imports. Configuration exports never carry storage settings, and imports keep this computer's.
- **Paths.** The default library is `<XDG data>/linuxsplit/library.db`, via `LinuxSplit.Visual.Storage.DataRoot()`,
  which also handles non-XDG platforms. A non-default configuration folder (tests, `--config`) keeps its library next
  to the configuration, so tests never touch the user's library.

## Library choice

| Option | Licence | Native dependencies | Platforms | Decision |
|---|---|---|---|---|
| Microsoft.Data.Sqlite.Core 10.0.16 + SQLitePCLRaw.bundle_e_sqlite3 2.1.14 | MIT + Apache-2.0 (SQLite public domain) | Bundled `libe_sqlite3` (1.45 MB for linux-x64); no system libsqlite3 | linux x64/arm64/musl, win x64/arm64, osx x64/arm64 in the bundle | **Chosen** |
| Microsoft.Data.Sqlite 11.x | MIT | SQLitePCLRaw 3.x | same | Not chosen: newer major of the native binding with no need for it yet |
| System `libsqlite3` (`SQLitePCLRaw.provider.sqlite3`) | — | Depends on the distribution's build options and version | varies | Not chosen: results would differ between systems |

Security: the vulnerability data checked for this milestone lists GHSA-2m69-gcr7-jv3q for `SQLitePCLRaw.lib.e_sqlite3`
≤ 2.1.11 only, so 2.1.14 is not affected. NuGet's audit runs in CI as before; it was not disabled.

## Schema (version 2)

`PRAGMA application_id = 0x4C585350` ("LXSP") marks the file as a LinuXSplit library. `PRAGMA user_version = 2` is
the schema version. A file without the id, or with a newer version, is refused and left unchanged.

Version 2 (DB-J) adds the following. No stored value changes.

| Change | Purpose |
|---|---|
| `runs.maintained` | The entry is known to be in the state LiveSplit's upkeep (`FixSplits`) leaves it. The first reset after opening then checks only what it changed, not the whole history. |
| `segments.history_count` | The size of each segment's history, so opening a run does not count rows. |
| `comparison_cache(run_id, key, revision, data)` WITHOUT ROWID | Generated comparisons and Sum of Best branches as the timer calculated them. Valid only for the stored `revision`. |
| index `attempts_by_id(run_id, attempt_id)` | Attempt lookups by id. |
| partial index `segment_history_skipped(segment_id, attempt_id) WHERE rt IS NULL OR gt IS NULL` | The few entries without a time (skipped splits). The Sum of Best's combined segments start only there. |

**Upgrade.** A version 1 library is upgraded when it is opened with write access:
1. A verified copy is made: `library-backups/library@…@before-upgrade-v1.db`, an online backup plus `quick_check`.
2. The whole upgrade runs in one transaction. If it fails, the library stays at version 1.

The upgrade fills `history_count` and clears `content_hash`, because the hash now includes per-segment sub-hashes
(see Writing). It is recalculated when needed. A read-only open of an older library is refused with a message; it is
not upgraded.

| Table | Key | Content |
|---|---|---|
| `meta` | key (WITHOUT ROWID) | creation time, future settings |
| `assets` | id; `sha256` unique | icons (base64 text as in `.lss`), stored once per distinct image |
| `games` | id; `name` unique | favourite flag |
| `categories` | id; (game, name) unique | |
| `runs` | id; `uuid` unique | one set of splits: category, title, offset ticks, attempt counter, layout path, game icon, raw Metadata and AutoSplitterSettings XML, archived and favourite flags, created/modified (UTC ticks), `revision`, source path and SHA-256 (provenance), content hash (duplicate detection) |
| `run_unknown_xml` | (run, ordinal) WITHOUT ROWID | unrecognised top-level elements, verbatim |
| `comparisons` | (run, ordinal) WITHOUT ROWID | custom comparison names in file order |
| `segments` | id; (run, position) unique | name, icon, PB split and gold (real/game ticks) |
| `segment_comparisons` | (segment, name) WITHOUT ROWID | custom comparison split times |
| `segment_history` | (segment, attempt id) WITHOUT ROWID | one segment time per attempt (real/game ticks) |
| `attempts` | (run, ordinal) WITHOUT ROWID | attempt id, real/game ticks, started/ended (UTC ticks), pause ticks, sync flags |

Rules:

- **Times are exact integer ticks** (100 ns, the `TimeSpan` unit; `.lss` files use the same precision). No
  floating-point seconds are stored.
- **NULL means "no time"** and is distinct from zero; tests cover both.
- **Attempts are keyed by their position**, because old LiveSplit files can repeat an attempt id (legacy `RunHistory`).
  Negative history ids (imported from LiveSplit) are kept.
- **WITHOUT ROWID** is used for the tables that are always read and written by their natural key (histories,
  attempts, comparison values, lists). Their primary key index is the table, so nothing is stored twice. The history
  history table has one partial index (entries without a time only). The other secondary indexes are on `runs` and
  `attempts`.
- **Foreign keys are enforced** (`ON DELETE CASCADE` from runs to their rows).

## Writing

- **Connection:** `journal_mode = WAL`, `synchronous = FULL`, `foreign_keys = ON`, `busy_timeout = 5000`. FULL (rather
  than NORMAL) makes a committed save durable against power loss, not only against an application crash. The benchmark
  uses the same settings, and DB-J did not change them.
- **One transaction per save.** A failed or cancelled save rolls back completely, so the library never holds half a run.
- **Only changes are written (DB-J.5).**
  - A run opened from the library keeps its histories in the database (see Reading). Each history records the
    entries changed in this session (an overlay).
  - A save writes those entries (a new attempt: one row per segment reached), the attempt row, the changed segment
    rows and the run row. Nothing unchanged is read, copied or hashed.
  - A history replaced in memory (cleared, merged, or a new segment in Edit Splits) is compared with what was last
    written from it. A grown history gets the new entries; any other change rewrites it.
  - Segments are matched by their stored row, so reordering moves rows instead of copying history.
  - Measured: one attempt writes about 2 × (segments reached) + 3 rows, whatever the size of the library.
- **Content hash.** The duplicate-detection hash is now built from a sub-hash per segment history, so a streamed
  import can calculate it entry by entry. A save with on-demand histories stores an empty hash. `FindDuplicates`
  recalculates stale hashes (one pass each) only when duplicates are looked for.
- **Writer model.**
  - Inside LinuXSplit there is one connection, guarded by a lock (`AppController.WithLibrary`). Saves run off the UI
    thread and are serialised with the `.lss` saves (`_splitsWriteGate`).
  - A save checks that the splits it copies are still the splits it was asked to save (`RunCopy.Source`). If other
    splits were opened meanwhile, it writes nothing and says so.
  - Across processes, `runs.revision` increases with each save. A save whose remembered revision no longer matches is
    refused with `LibraryConflictException`, and nothing is written.
  - No write transaction is held while waiting for the user.
- **Autosave** follows the existing setting. When it is off, a reset does not write the library; when it is on, the
  attempt is saved in the background. Exit waits up to 60 s for a save that is still running.
- **Crash recovery.**
  - `.lss` splits are written whole to `recovery.lss` after a reset, as before.
  - Library splits write a *recovery journal* (`recovery-library.json`) instead: the entry, its revision, the run
    without histories, and only this session's history changes (a few KiB).
  - At the next start the journal is applied only if the entry still has that revision. Otherwise the library already
    holds newer data, and the journal is ignored.
- **SQL:** every value is a parameter. The only formatted SQL uses fixed table names and integer pragmas.

## Reading: history on demand (DB-J.3)

Opening a library entry reads the run row, the segment rows (with `history_count`) and the attempt list in one read
transaction. **No segment history is read.** Each segment's history is a `HistoryMap` in *stored* mode
(`LinuxSplit.Timing/HistoryMap.cs`), backed by an `IHistoryStore` (`LinuxSplit.Library/HistoryStore.cs`): one
read-only connection per library file, with prepared statements.

- **One engine.** `HistoryMap` replaces the in-memory dictionary everywhere; `.lss` runs use its in-memory mode. The
  timer, the comparison generators, the splits editor and Run History run the same code for both backends.
- **Bounded batches.** Enumerating a stored history reads keyset batches of 4,096 rows (`attempt_id > last LIMIT
  4096`). The storage layer never loads a whole history at once; callers that need every entry stream it.
- **Point lookups** are single indexed queries. When lookups come in increasing key order (comparison generators
  following an attempt through later segments), they switch to a *window*: the next 512 rows in one query.
  - The window covers a contiguous key range, so a key inside it that is missing is not stored.
  - There is one window per segment, dropped when the store changes.
- **Changes** go to the session overlay (entries set or removed), never directly to the database.
- **Copies** (`HistoryMap.Copy`) of a stored history share the store and copy only the overlay. Saving, undo in the
  splits editor and background calculations use copies.
- **Consistency across copies.**
  - The store counts committed saves (a generation) and logs the values each save replaced.
  - A copy taken before a save pins those old values into its own overlay the next time it reads. It keeps the state
    it was taken from, like an independent in-memory copy.
  - A copy of a history that a save *replaced as a whole* (an edited history) cannot be reconstructed that way.
    Reading it then throws `StaleHistoryException` ("close it and open it again") instead of mixing states.
  - The log keeps only what a live view can need. The store holds its views weakly (a `ConditionalWeakTable`, so it
    keeps no view alive) and, every 64 generations, drops logged values at or below the oldest live view's
    generation. Without this the log grew by every save of a session (found by the 60-minute storage soak).
  - A save writes an entry only when the stored value differs, so a save after the library was opened again (which
    forgets what was written before) does not rewrite or log the session's entries.
- **Session cost.** A view's overlay keeps the entries changed since its run was opened (the session's new attempts;
  about 13 per reset in the soak), and the store remembers what it wrote. Both are released when the splits are
  opened again. The history itself is never held.
- **A replaced file.** Opening a library file again reconnects the store and forgets what it wrote before, so a file
  replaced at the same path (a backup copied over it) is read as it is, and no entry is skipped on the next save.
- **Save copies.** `CopyRunForSaving` takes a frozen array of each in-memory history and a cheap copy of each stored one.

### Operations that read a whole history

These follow from LiveSplit's definitions and cannot be avoided. They read in batches, and run off the UI thread or
once per change:

| Operation | When | Notes |
|---|---|---|
| Generated comparisons (Average, Median, Worst, Best Split Times, Balanced PB, Latest Run, Best Segments) and Sum of Best branches | after the run data changes | Library splits: in the background (below). Results are cached per revision in the library. |
| Upkeep check (`IsMaintained`) | import, upgrade | Then stored as `runs.maintained`. |
| Reset with upkeep (`FixSplitsAfter`) | each reset | When the entry is maintained, only the attempt's segments and their best entries (174 queries on a 50×4000 run). |
| Run History: the segments each attempt reached | opening Run History | Background pass; the attempt list is shown at once. |
| Run History: one segment's entries | selecting a segment | One segment, merged with the previous one. |
| Run Analytics | opening it | Worker thread. |
| Clean Sum of Best | on request | |
| Export; content hash for the duplicate search | on request | Streamed. |

**Memory during these passes.** Reading is batched, but some of LiveSplit's calculations need values from the whole
history at once. Measured on a 5-million-row run (100 segments × 50,000 attempts):

- Average and Median Segments hold one segment's times at a time (DB-J: before, every segment's times were collected
  first). Peak 91 MiB for the process (before: 143 MiB).
- Balanced PB is a percentile search over every segment's weighted times, so it keeps one key and one time (16 bytes)
  for each entry it uses. It now collects them segment by segment, without the intermediate copies. Peak 173 MiB
  (before: 541 MiB).
- The PB chance curves (livesplit-core's skill curve) are needed for every remaining segment at once. They are kept
  while the run data is unchanged, so that a split needs no history read: two variants per segment, 16 bytes per entry
  each, about 160 MB for this run. Their lists are now sized exactly.
- The whole background calculation (all comparisons, Sum of Best, PB chance curves) peaks at 356 MiB for this run
  (before: 495 MiB).

These are the only caches whose size follows the history. The history views themselves keep at most a 4,096-row batch
and a 512-row window per segment, plus the session's changes.

The streamed generators were checked against the previous implementation on 11,750 pairs of run and timing method (3,000
random runs, the same with repeated attempt ids, 20 scaled runs, the RE9 copies) × 8 generated comparisons, 0
different.

## Generated comparisons for library splits (DB-J.4)

- **Exact LiveSplit semantics.** The comparisons are calculated by the same generators as for `.lss` splits, over
  the same data. No SQL aggregate (`AVG`, `MIN`, `MAX`) is used. LiveSplit's averages skip combined segments and
  attempts with skipped splits in specific ways, its medians are weighted, and its Balanced PB is a percentile search.
  SQL aggregates reproduce none of these.
- **Cached per revision.** After a save, the comparisons the timer calculated for exactly that data are stored in
  `comparison_cache` with the new revision. An import calculates them once, together with the upkeep check. Opening an
  entry whose cache matches its revision needs no calculation and reads no history.
- **Background calculation, no stale values.**
  - After a reset (or any change to the run data), the display does not calculate comparisons for library splits.
    It starts one calculation on a copy of the run; stored histories are copied as views.
  - Until the calculation is done, the generated comparisons and the Sum of Best are shown as missing.
    `TimerDisplayState.ComparisonsCalculating` is set, and the timer window shows "Calculating comparisons…" as an
    overlay (the layout is not changed).
  - The result is used only if the run data version, the run object and the Simple Sum of Best setting are unchanged.
    A newer change starts a new calculation. Values of older data are never shown as current.
  - The PB chance curves are prepared in the same pass.
- **Timing is not affected.** Commands take their timestamp before the timer's lock, so a split during a calculation
  is timed exactly. `.lss` splits are calculated as before (synchronously, in memory).
- **Verification.** The `storage-ondemand` probe group runs 300 random sessions against an in-memory twin: starts,
  splits, skips, undos, pauses, game time, every kind of reset, edits and reopenings. After each reset it compares
  every generated comparison in both timing methods. `storage-fuzz 5000` does the same for 5,000 sessions.

## Untrusted files

- Before SQLite touches a file, the 16-byte header must say `SQLite format 3`; an empty file is refused.
- Then the application id and schema version are checked. Another program's database, or a newer library, is refused
  without writing.
- No SQL from a file is ever executed. A damaged database is reported: `Open` fails, or `CheckIntegrity` lists the
  problems. It is never replaced, emptied or repaired automatically (no `VACUUM INTO` "repair", no recreation).

## Backups and maintenance

- **Backups:** `Backup` uses SQLite's online backup API into `<name>.partial`, switches the copy to a self-contained
  rollback journal, verifies it with `quick_check`, then renames it. An interrupted backup never leaves a file under
  the final name. Automatic backups (`@auto`) keep the newest N (default 7); manual, pre-migration, pre-compact and
  pre-remove backups are never removed automatically.
- **Compression** was measured and not added. On dataset B (80 segments × 20,000 attempts, 16.5 MB library) gzip
  reduced a backup to 57 % and Brotli to 47 %, each in about 0.4 s. The saving is real but modest, because the library
  is already 5–7× smaller than the equivalent `.lss`. A compressed backup would also have to be decompressed before it
  can be opened, verified with `quick_check` or restored, which removes the "a backup is a normal library" guarantee.
  Users who want smaller archives can compress the backup folder themselves.
- **WAL and checkpoints:**
  - The live library uses `journal_mode=WAL` with `synchronous=FULL`. A committed save is on disk before `Commit`
    returns; durability was not weakened for the benchmarks.
  - SQLite checkpoints the WAL automatically (default threshold of 1,000 pages). The `-wal` and `-shm` files next to
    the library are normal while it is open and must be copied together with it; LinuXSplit's own backup never needs
    them because it uses the online backup API.
  - `Checkpoint` (`wal_checkpoint(TRUNCATE)`) runs after `Compact` and before fault-injection copies; nothing else
    forces a checkpoint.
  - Backups are switched to `journal_mode=DELETE`, so a backup is always one self-contained file.
- **Maintenance:**
  - `CheckIntegrity` runs `integrity_check` (or `quick_check`) and `foreign_key_check`, read-only.
  - `Compact` runs `VACUUM`, only on request and never after deletes or resets.
  - `Optimize` (`PRAGMA optimize`) runs when the connection closes.
  - `Usage` reports the file, free-page and WAL sizes; `TableRows` reports row counts.

## Performance

Measured with `LinuxSplit.Probe storage-benchmark` (DB-B..DB-I) and `LinuxSplit.Probe dbj-bench` (DB-J; synthetic
runs, product durability settings, on an SSD). Results, before/after tables and machine details:
[performance.md](performance.md#native-storage-db-j).

## Limitations

- Opening a library run no longer loads its history; it is read in bounded batches. Operations that still visit every
  stored row are listed in [Reading on demand](#reading-on-demand). They run in the background or behind a progress
  window, but their time grows with the history size.
- Run Analytics for a library entry reads a consistent snapshot (`LibraryDatabase.BeginAnalytics`: a separate
  read-only connection in one read transaction, retried if a save changes the revision while it opens) and fetches
  only what each statistic needs with indexed queries (`RunAnalytics.ISource`). The arithmetic (medians, quartiles,
  skipped and combined segments, date ranges) stays in shared C# code used for `.lss` splits too, not in SQL
  aggregates, so both backends give identical results; the probe's `analytics` self-test and `analytics-fuzz` check
  this. Charts are drawn by the desktop's own `ChartView` (no external charting library).
- Generated comparisons: when the stored history of a library run holds at most 1.5 million rows
  (`TimerEngine.MaterializeLimit`), the background calculation copies it into memory once and runs every generator
  over that copy, instead of streaming it from the database for each generator; larger histories keep streaming.
- No Game Library icons, per-game settings or multi-computer sync. The library is local only.
- Schema migrations: versions 1 and 2. An older library is upgraded in one transaction after a verified backup;
  `Open` refuses newer versions.
- Large sizes were tested, not proven unlimited: see [performance.md](performance.md#native-storage-db-j) for the
  largest measured datasets.
