using System.Security.Cryptography;
using LinuxSplit.Configuration;
using LinuxSplit.Layout;
using LinuxSplit.Library;
using LinuxSplit.Timing;

namespace LinuxSplit.Desktop;

/// <summary>
/// The experimental SQLite splits library (Settings → Storage). The splits in use always have exactly one location:
/// a .lss file (<see cref="AppSettings.CurrentSplitsPath"/>) or a library entry (<see cref="StorageSettings.CurrentEntry"/>),
/// never both, so nothing has to be kept in sync. Save writes to that location; Export writes a copy elsewhere without
/// changing it. The timer engine, comparisons and editors work on the same in-memory run whichever backend holds it.
/// </summary>
public sealed partial class AppController
{
    private readonly object _libraryLock = new();
    private LoadedRun? _initialLibraryState;
    private LibraryDatabase? _library;
    private string? _libraryOpenPath;

    /// <summary>True when the SQLite library is the selected storage (experimental opt-in).</summary>
    public bool UsesLibrary => Settings.Storage.Backend == StorageBackend.Sqlite;

    /// <summary>The library database file: the configured one, or the default in the data folder.</summary>
    public string LibraryPath => Settings.Storage.LibraryPath is { Length: > 0 } p ? p : DefaultLibraryPath();

    /// <summary>
    /// $XDG_DATA_HOME/linuxsplit/library.db for the normal configuration; next to the configuration for any other
    /// configuration folder (tests and --config), so those never touch the user's library.
    /// </summary>
    private string DefaultLibraryPath() =>
        Path.GetFullPath(Store.Root) == Path.GetFullPath(ConfigStore.DefaultRoot())
            ? Path.Combine(LinuxSplit.Visual.Storage.DataRoot(), "library.db")
            : Path.Combine(Store.Root, "library.db");

    public string LibraryBackupsDir => Path.Combine(Path.GetDirectoryName(LibraryPath)!, "library-backups");

    /// <summary>Runs <paramref name="work"/> with the open library (created if missing), one caller at a time.</summary>
    public T WithLibrary<T>(Func<LibraryDatabase, T> work)
    {
        lock (_libraryLock)
        {
            if (_library is null || _libraryOpenPath != LibraryPath)
            {
                _library?.Dispose();
                _library = null;
                // A library of an older format is upgraded on open, after a verified copy into the backups folder.
                string? backup = null;
                if (File.Exists(LibraryPath) && LibraryDatabase.FileVersion(LibraryPath) is > 0 and var v && v < Schema.Version)
                {
                    Directory.CreateDirectory(LibraryBackupsDir);
                    backup = Path.Combine(LibraryBackupsDir, $"library@{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}@before-upgrade-v{v}.db");
                }
                _library = LibraryDatabase.Open(LibraryPath, create: true, backupBeforeUpgrade: backup);
                _libraryOpenPath = LibraryPath;
                if (backup is not null) AddLog($"the splits library was upgraded to format {Schema.Version}; the previous file was copied to {backup}");
            }
            return work(_library);
        }
    }

    public void WithLibrary(Action<LibraryDatabase> work) => WithLibrary(db => { work(db); return 0; });

    /// <summary>Closes the library database (Settings changed the backend or path; exit).</summary>
    public void CloseLibrary()
    {
        lock (_libraryLock)
        {
            _library?.Dispose();
            _library = null;
            _libraryOpenPath = null;
        }
    }

    /// <summary>The library entry in use, or null when the splits are a file (or unsaved).</summary>
    public RunSummary? CurrentLibraryEntry
    {
        get
        {
            string uuid = Settings.Storage.CurrentEntry;
            if (uuid.Length == 0 || !File.Exists(LibraryPath)) return null;
            try { return WithLibrary(db => db.FindByUuid(uuid) is { } id ? db.Find(id) : null); }
            catch (Exception ex) when (ex is LibraryException or Microsoft.Data.Sqlite.SqliteException) { return null; }
        }
    }

    /// <summary>Opens a library entry (timer must be stopped). Its autosplitter settings become the script's remembered settings.</summary>
    public string? OpenLibraryEntry(long id)
    {
        if (Engine.Phase != RunPhase.NotRunning) return "Reset the timer before opening other splits.";
        try
        {
            var (opened, uuid) = WithLibrary(db => (db.Open(id), db.Find(id)?.Uuid ?? ""));
            var run = opened.Run;
            ReplaceEngineRun(run, opened);
            lock (_toggled) _toggled.Clear();
            lock (_saveLock)
            {
                RememberAutosplitterSettings(run);
                Settings.CurrentSplitsPath = "";
                Settings.Storage.CurrentEntry = uuid;
                Settings.Run = new RunDefinition
                {
                    Game = run.GameName, Category = run.CategoryName, OffsetSeconds = run.Offset.TotalSeconds,
                    Segments = [.. run.Segments.Select(seg => seg.Name)],
                };
                Store.SaveSettings(Settings);
                UnsavedChanges = false;
            }
            if (Settings.AutoSwitchLayouts) Layout = LoadSelectedLayout();
            AddLog($"opened library entry {run.GameName} — {run.CategoryName}");
            ApplyProfile();
            Notify();
            _ = ApplyModeAsync("splits opened");
            return null;
        }
        catch (Exception ex) when (ex is LibraryException or Microsoft.Data.Sqlite.SqliteException or IOException or InvalidOperationException)
        {
            return ex.Message;
        }
    }

    private void RememberAutosplitterSettings(Run run)
    {
        if (LssFile.AutosplitterSettings(run) is { Settings.Count: > 0 } asl)
        {
            string script = Path.GetFileName(asl.ScriptPath.Replace('\\', '/'));
            if (!Settings.AutosplitterSettings.TryGetValue(script, out var saved)) Settings.AutosplitterSettings[script] = saved = [];
            foreach (var (k, v) in asl.Settings) saved[k] = v;
        }
    }

    /// <summary>
    /// Saves the splits to the library: into the current entry, or as a new entry when the splits have no location yet.
    /// Thread-safe (called from the background save).
    /// </summary>
    private void WriteLibraryEntry(RunCopy copy)
    {
        string uuid = Settings.Storage.CurrentEntry;
        string before = SplitsIdentity;
        string newUuid = WithLibrary(db =>
        {
            if (uuid.Length > 0 && db.FindByUuid(uuid) is { } id)
            {
                db.Save(id, copy);
                return uuid;
            }
            if (uuid.Length > 0) throw new LibraryException("The library entry for these splits no longer exists. Use Save Splits As… or Export to keep them.");
            long added = db.Add(copy);
            return db.Find(added)!.Uuid;
        });
        lock (_saveLock) Settings.Storage.CurrentEntry = newUuid;
        if (uuid != newUuid) CarryCompanion(before);
    }

    private bool SavesToLibrary(string? path) =>
        path is null && (Settings.Storage.CurrentEntry.Length > 0 || (UsesLibrary && Settings.CurrentSplitsPath.Length == 0));

    private void FinishLibrarySave(long versionBeforeCopy)
    {
        lock (_saveLock)
        {
            Settings.CurrentSplitsPath = "";
            Store.SaveSettings(Settings);
            if (Engine.RunDataVersion == versionBeforeCopy) UnsavedChanges = false;
            AddLog("saved splits to the library");
        }
        Notify();
    }

    // ---------------------------------------------------------------- import

    /// <summary>What an import would add (read-only; the file is not changed). <see cref="Run"/> has no segment histories.</summary>
    public sealed record ImportPreview(string Path, Run Run, ImportReport Report, string Sha256, string ContentHash, long HistoryEntries, IReadOnlyList<RunSummary> Duplicates);

    /// <summary>
    /// Reads a file for the import preview as a stream (Stage DB-J.2): the file's checksum, its run without segment
    /// histories, and its content hash for finding duplicates. Memory does not grow with the history.
    /// </summary>
    public ImportPreview PreviewImport(string path, IProgress<LssProgress>? progress = null, CancellationToken cancel = default)
    {
        string full = Path.GetFullPath(path);
        string sha;
        using (var file = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan))
            sha = Convert.ToHexStringLower(SHA256.HashData(file));
        var inspection = LssReader.Inspect(full, progress, cancel);
        string content = LibraryDatabase.FormatHash(inspection.ContentHash);
        var duplicates = WithLibrary(db => db.FindDuplicates(sha, content, cancel));
        return new ImportPreview(full, inspection.Header, inspection.Report, sha, content, inspection.HistoryEntries, duplicates);
    }

    /// <summary>
    /// Imports a previewed file into the library as a stream, in one transaction (cancel or error: nothing is added),
    /// then reads the stored entry back and compares its content hash with the file's. The source file is never changed.
    /// </summary>
    public long Import(ImportPreview preview, string title = "", IProgress<double>? progress = null, CancellationToken cancel = default)
    {
        return WithLibrary(db =>
        {
            var bytes = progress is null ? null : new FractionProgress(progress);
            var imported = db.Import(preview.Path, new LibraryDatabase.Source(preview.Path, preview.Sha256), title, bytes, cancel);
            try
            {
                if (imported.ContentHash != preview.ContentHash || db.ComputeContentHash(imported.Id, cancel) != preview.ContentHash)
                    throw new LibraryException($"{Path.GetFileName(preview.Path)}: the imported copy did not match the file (was it changed after the preview?), so it was not kept.");
            }
            catch (Exception) { db.Remove(imported.Id); throw; } // not verified (or the check was cancelled): not kept
            AddLog($"imported {preview.Path} into the library ({imported.Header.Segments.Count} segments, {imported.Header.AttemptHistory.Count} attempts, {imported.HistoryEntries:N0} segment times)");
            try
            {
                // Notes and goals of the file go with the imported copy (the file's own stay).
                if (db.Find(imported.Id)?.Uuid is { } uuid)
                {
                    string from = RunCompanionStore.Identity(null, preview.Path), to = RunCompanionStore.Identity(uuid, null);
                    if (Companions.CopyTo(from, to)) AddLog("notes and goals copied to the library entry");
                    if (PracticeHistory.CopyTo(from, to)) AddLog("practice history copied to the library entry");
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { AddLog("notes and goals were not copied: " + ex.Message); }
            return imported.Id;
        });
    }

    private sealed class FractionProgress(IProgress<double> target) : IProgress<LssProgress>
    {
        public void Report(LssProgress value) => target.Report(value.TotalBytes > 0 ? (double)value.Bytes / value.TotalBytes : 0);
    }

    // ---------------------------------------------------------------- export

    /// <summary>What an export includes (everything by default: a lossless LiveSplit file).</summary>
    public sealed record ExportOptions(bool AttemptHistory = true, bool SegmentHistory = true, bool Icons = true, bool AutosplitterSettings = true);

    /// <summary>
    /// The run as written by an export with these options. With every option the copy is identical to the run; without
    /// histories, the personal best, best segments and comparisons are kept and the attempt count is unchanged.
    /// </summary>
    public static Run ForExport(Run run, ExportOptions options)
    {
        var copy = run.Clone();
        if (!options.AttemptHistory) copy.AttemptHistory.Clear();
        if (!options.SegmentHistory) foreach (var s in copy.Segments) s.SegmentHistory.Clear();
        if (!options.Icons)
        {
            copy.GameIcon = null;
            foreach (var s in copy.Segments) s.Icon = null;
        }
        if (!options.AutosplitterSettings) copy.AutoSplitterSettingsXml = null;
        return copy;
    }

    /// <summary>
    /// Writes a LiveSplit .lss copy of the current splits (a library entry or a file) without changing which splits are
    /// in use. An existing file is backed up first. The written file is read back and compared.
    /// </summary>
    public string? ExportSplits(string path, ExportOptions options) => ExportRun(Engine.CloneRun(), path, options);

    /// <summary>
    /// Writes a library entry as a LiveSplit .lss. A complete copy is streamed from one consistent snapshot of the
    /// database into a temporary file that replaces the target only when complete (Stage DB-J.2); the written file is
    /// then read back as a stream and its content hash compared with the entry's.
    /// </summary>
    public string? ExportLibraryEntry(long id, string path, ExportOptions options, IProgress<long>? progress = null, CancellationToken cancel = default)
    {
        try
        {
            if (options != new ExportOptions()) return ExportRun(WithLibrary(db => db.Load(id)), path, options);
            string full = Path.GetFullPath(path);
            string? backup = File.Exists(full) ? Store.BackupSplitsFile(full) : null;
            long entries = 0;
            string sha = WithLibrary(db =>
            {
                entries = db.HistoryEntries(id);
                return db.Export(id, full, progress, cancel);
            });
            // The bytes on disk are the ones written (SHA-256), and the file reads back with every history entry. (A content
            // hash cannot be compared: the library keeps attempt dates to the tick, a .lss file to the second.)
            string? problem = VerifyWritten(full, sha);
            if (problem is null && LssReader.Inspect(full, cancel: cancel) is var back && back.HistoryEntries != entries)
                problem = $"{full} was written but reads back with {back.HistoryEntries:N0} of {entries:N0} segment times. Keep the original.";
            if (problem is not null) return problem;
            AddLog($"exported library entry {id} to {full}" + (backup is null ? "" : $" (previous file backed up to {backup})"));
            return null;
        }
        catch (Exception ex) when (ex is LibraryException or Microsoft.Data.Sqlite.SqliteException or IOException or UnauthorizedAccessException or LayoutFormatException) { return ex.Message; }
    }

    /// <summary>Null when the file's bytes have the SHA-256 the writer calculated (the file on disk is what was written).</summary>
    private static string? VerifyWritten(string path, string sha256)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan);
        return Convert.ToHexStringLower(SHA256.HashData(file)) == sha256 ? null : $"{path} was written but its contents differ from what was written. Keep the original.";
    }

    private string? ExportRun(Run run, string path, ExportOptions options)
    {
        try
        {
            string full = Path.GetFullPath(path);
            var export = ForExport(run, options);
            string? backup = File.Exists(full) ? Store.BackupSplitsFile(full) : null;
            LssFile.Save(export, full);
            // Byte-exact check without building the file in memory, then a streamed read (the file parses).
            if (VerifyWritten(full, LssFile.TextHash(export)) is { } problem) return problem;
            _ = LssReader.Inspect(full);
            AddLog($"exported splits to {full}" + (backup is null ? "" : $" (previous file backed up to {backup})"));
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or LayoutFormatException) { return ex.Message; }
    }

    // ---------------------------------------------------------------- migration (both directions, never deleting the source)

    public sealed record MigrationItem(string Source, string? Target, bool Verified, string? Error);

    /// <summary>
    /// XML → SQLite: imports each file (with the same verification as <see cref="Import"/>). Files already in the library
    /// with the same bytes are skipped, not merged. The library is backed up first. Source files are never changed.
    /// </summary>
    public IReadOnlyList<MigrationItem> MigrateFilesToLibrary(IEnumerable<string> files, IProgress<double>? progress = null, CancellationToken cancel = default)
    {
        var list = files.ToList();
        var results = new List<MigrationItem>();
        if (File.Exists(LibraryPath)) BackupLibrary("before-migration");
        for (int i = 0; i < list.Count; i++)
        {
            cancel.ThrowIfCancellationRequested();
            try
            {
                var preview = PreviewImport(list[i]);
                if (preview.Duplicates.Any(d => d.SourceSha256 == preview.Sha256))
                    results.Add(new MigrationItem(preview.Path, null, true, "already in the library (same file); skipped"));
                else
                {
                    long id = Import(preview, cancel: cancel);
                    results.Add(new MigrationItem(preview.Path, $"library entry {id}", true, null));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or LayoutFormatException or LibraryException or Microsoft.Data.Sqlite.SqliteException)
            {
                results.Add(new MigrationItem(list[i], null, false, ex.Message));
            }
            progress?.Report((i + 1.0) / Math.Max(1, list.Count));
        }
        return results;
    }

    /// <summary>
    /// SQLite → XML: writes every library entry as a LiveSplit .lss into <paramref name="folder"/> (new names; existing
    /// files are never overwritten) and verifies each file against the entry. The library is not changed.
    /// </summary>
    public IReadOnlyList<MigrationItem> ExportLibraryToFolder(string folder, IProgress<double>? progress = null, CancellationToken cancel = default)
    {
        Directory.CreateDirectory(folder);
        var entries = WithLibrary(db => db.ListRuns());
        var results = new List<MigrationItem>();
        for (int i = 0; i < entries.Count; i++)
        {
            cancel.ThrowIfCancellationRequested();
            var e = entries[i];
            string name = SafeFileName($"{e.Game} - {e.Category}" + (e.Title.Length > 0 ? $" - {e.Title}" : ""));
            string target = Path.Combine(folder, name + ".lss");
            for (int n = 2; File.Exists(target); n++) target = Path.Combine(folder, $"{name} ({n}).lss");
            try
            {
                string? problem = ExportLibraryEntry(e.Id, target, new ExportOptions(), cancel: cancel);
                results.Add(new MigrationItem($"library entry {e.Id}", target, problem is null, problem));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or LayoutFormatException or LibraryException or Microsoft.Data.Sqlite.SqliteException)
            {
                results.Add(new MigrationItem($"library entry {e.Id}", target, false, ex.Message));
            }
            progress?.Report((i + 1.0) / Math.Max(1, entries.Count));
        }
        return results;
    }

    private static string SafeFileName(string name)
    {
        string safe = string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) || char.IsControl(c) ? '_' : c)).Trim().TrimStart('.');
        return safe.Length == 0 ? "splits" : safe.Length > 120 ? safe[..120] : safe;
    }

    // ---------------------------------------------------------------- backups and maintenance

    /// <summary>
    /// Backs up the library with SQLite's online backup (consistent while in use). Automatic backups ("auto") keep the
    /// newest <see cref="StorageSettings.BackupsKept"/>; manual and pre-migration backups are never removed automatically.
    /// </summary>
    public string BackupLibrary(string reason = "manual")
    {
        Directory.CreateDirectory(LibraryBackupsDir);
        // A backup is a full copy: refuse rather than fill the disk (the database and its log, plus a margin).
        long needed = (File.Exists(LibraryPath) ? new FileInfo(LibraryPath).Length : 0) + (File.Exists(LibraryPath + "-wal") ? new FileInfo(LibraryPath + "-wal").Length : 0);
        long free = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(LibraryBackupsDir))!).AvailableFreeSpace;
        if (free < needed + needed / 10 + (64L << 20))
            throw new LibraryException($"Not enough free disk space for a backup of the library ({needed / 1048576.0:N0} MiB needed, {free / 1048576.0:N0} MiB free in {LibraryBackupsDir}). Nothing was written.");
        string target = Path.Combine(LibraryBackupsDir, $"library@{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}@{reason}.db");
        // Partial files of backups that were cut off (LinuXSplit killed or the computer turned off meanwhile): never
        // valid backups, only the unfinished temporary files of earlier backups. Older than an hour, so a backup another
        // LinuXSplit process is writing right now is left alone.
        foreach (string partial in Directory.EnumerateFiles(LibraryBackupsDir, "library@*.db.partial"))
            if (DateTime.UtcNow - File.GetLastWriteTimeUtc(partial) > TimeSpan.FromHours(1))
                try { File.Delete(partial); } catch (IOException) { }
        WithLibrary(db => db.Backup(target));
        if (reason == "auto")
            foreach (string old in Directory.EnumerateFiles(LibraryBackupsDir, "library@*@auto.db").OrderDescending().Skip(Settings.Storage.BackupsKept))
                File.Delete(old);
        AddLog($"library backed up to {target}");
        return target;
    }

    public IReadOnlyList<string> LibraryBackups() =>
        Directory.Exists(LibraryBackupsDir) ? [.. Directory.EnumerateFiles(LibraryBackupsDir, "library@*.db").OrderDescending()] : [];

    /// <summary>The automatic daily backup when LinuXSplit starts with the library (failures are logged, never fatal).</summary>
    private void AutomaticLibraryBackup()
    {
        if (!UsesLibrary || !Settings.Storage.BackupOnStart || !File.Exists(LibraryPath)) return;
        try
        {
            var newest = LibraryBackups().Where(b => b.EndsWith("@auto.db", StringComparison.Ordinal)).Select(File.GetLastWriteTimeUtc).DefaultIfEmpty(DateTime.MinValue).Max();
            if (DateTime.UtcNow - newest > TimeSpan.FromHours(20)) BackupLibrary("auto");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or LibraryException or Microsoft.Data.Sqlite.SqliteException)
        {
            AddLog("automatic library backup failed: " + ex.Message);
        }
    }

    /// <summary>Loads the run of the library entry in use at startup (null: none, or unreadable — the database is left as it is).</summary>
    private Run? LoadInitialLibraryRun(out DateTime modifiedUtc)
    {
        modifiedUtc = DateTime.MinValue;
        string uuid = Settings.Storage.CurrentEntry;
        if (uuid.Length == 0) return null;
        if (!File.Exists(LibraryPath))
        {
            AddLog($"the splits library {LibraryPath} is missing; the library entry in use could not be opened");
            return null;
        }
        try
        {
            DateTime modified = DateTime.MinValue;
            var opened = WithLibrary(db =>
            {
                if (db.FindByUuid(uuid) is not { } id) return null;
                modified = db.Find(id)!.ModifiedUtc;
                return db.Open(id);
            });
            modifiedUtc = modified;
            if (opened is null)
            {
                AddLog("the library entry in use no longer exists");
                return null;
            }
            if (ApplyRecoveryJournal(uuid, opened, modified) is { } recovered)
            {
                UnsavedChanges = true;
                modifiedUtc = DateTime.UtcNow; // newer than recovery.lss, which belongs to other splits
                return recovered;
            }
            _initialLibraryState = opened;
            return opened.Run;
        }
        catch (Exception ex) when (ex is LibraryException or Microsoft.Data.Sqlite.SqliteException or IOException)
        {
            // Not replaced, repaired or recreated: Settings → Storage shows the problem and the backups.
            LibraryProblem = ex.Message;
            AddLog("could not open the splits library: " + ex.Message);
            return null;
        }
    }

    private static bool IsLibraryError(Exception ex) =>
        ex is LibraryException or LibraryConflictException or Microsoft.Data.Sqlite.SqliteException or IOException or UnauthorizedAccessException;

    /// <summary>Why the library could not be opened at startup (shown in Settings → Storage), or null.</summary>
    public string? LibraryProblem { get; private set; }
}
