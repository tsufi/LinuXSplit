using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using LinuxSplit.Configuration;
using LinuxSplit.Library;

namespace LinuxSplit.Desktop;

/// <summary>Shared wording and the opt-in for the experimental library (Settings → Storage and Getting Started).</summary>
internal static class StorageUi
{
    public const string XmlLabel = "LiveSplit splits files (.lss) — recommended";
    public const string SqliteLabel = "Splits library (SQLite) — Experimental, early development";

    public const string XmlDescription =
        "Each set of splits is one LiveSplit .lss file that you open and save yourself. Fully compatible with LiveSplit; nothing changes.";

    public const string SqliteDescription =
        "Splits are kept in one local database file with a Game Library to browse them. Faster saving for long histories. " +
        "Your .lss files are not changed or converted; you import them when you want, and you can export any entry back to .lss.";

    public const string Warning =
        "The splits library is experimental and in early development. It has been tested automatically, but not yet by players over " +
        "a long time. Keep your .lss files (importing never changes or deletes them) and export important splits regularly.\n\n" +
        "The database is a local file on this computer. It is not encrypted and nothing is uploaded. You can switch back to .lss files " +
        "at any time; entries stay in the library and can be exported.";

    /// <summary>Asks before turning the library on (explicit opt-in). True when the user agreed and the setting was changed.</summary>
    public static async Task<bool> EnableLibraryAsync(Window owner, AppController app)
    {
        if (!await Dialogs.Ask(owner, "Use the experimental splits library?", Warning, "Use the library", "Keep .lss files", destructive: false)) return false;
        app.Settings.Storage.Backend = StorageBackend.Sqlite;
        app.Settings.Storage.Chosen = true;
        app.SaveSettings();
        app.AddLog("storage: the experimental splits library is turned on");
        return true;
    }

    public static void UseFiles(AppController app)
    {
        app.Settings.Storage.Backend = StorageBackend.Xml;
        app.Settings.Storage.Chosen = true;
        app.SaveSettings();
    }

    public static string Bytes(long b) => b switch
    {
        < 1024 => $"{b} B",
        < 1024 * 1024 => $"{b / 1024.0:0.#} KB",
        < 1024L * 1024 * 1024 => $"{b / (1024.0 * 1024):0.#} MB",
        _ => $"{b / (1024.0 * 1024 * 1024):0.##} GB",
    };
}

public sealed partial class SettingsWindow
{
    private Control StorageSection()
    {
        var st = _app.Settings.Storage;
        var xml = new RadioButton { Content = StorageUi.XmlLabel, GroupName = "storage", IsChecked = st.Backend == StorageBackend.Xml };
        var sqlite = new RadioButton { Content = StorageUi.SqliteLabel, GroupName = "storage", IsChecked = st.Backend == StorageBackend.Sqlite };
        ToolTip.SetTip(xml, StorageUi.XmlDescription);
        ToolTip.SetTip(sqlite, StorageUi.SqliteDescription);
        bool reverting = false;
        xml.IsCheckedChanged += (_, _) =>
        {
            if (reverting || xml.IsChecked != true || st.Backend == StorageBackend.Xml) return;
            StorageUi.UseFiles(_app);
        };
        sqlite.IsCheckedChanged += async (_, _) =>
        {
            if (reverting || sqlite.IsChecked != true || st.Backend == StorageBackend.Sqlite) return;
            if (!await StorageUi.EnableLibraryAsync(this, _app))
            {
                reverting = true;
                xml.IsChecked = true;
                reverting = false;
            }
        };

        var backupsKept = new ComboBox { ItemsSource = new[] { 3, 7, 14, 30 }, SelectedItem = new[] { 3, 7, 14, 30 }.Contains(st.BackupsKept) ? st.BackupsKept : 7, Width = 100 };
        backupsKept.SelectionChanged += (_, _) => { if (backupsKept.SelectedItem is int n) { st.BackupsKept = n; Save(); } };

        var status = new TextBlock { TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        void Refresh() => status.Text = LibraryStatus();
        Refresh();

        var backup = Ui.SecondaryButton("Back up now");
        backup.Click += async (_, _) => await Run("Back up the library", () => $"Saved {_app.BackupLibrary()}.");
        var check = Ui.SecondaryButton("Check integrity");
        check.Click += async (_, _) => await Run("Check the library", () =>
        {
            var problems = _app.WithLibrary(db => db.CheckIntegrity());
            return problems.Count == 0
                ? "No problems found (SQLite integrity check and foreign key check)."
                : $"{problems.Count} problem(s) found. Nothing was changed. Restore a backup from {_app.LibraryBackupsDir}, or export what can still be read.\n\n" + string.Join("\n", problems.Take(20));
        });
        var compact = Ui.SecondaryButton("Compact…");
        compact.Click += async (_, _) =>
        {
            if (!await Dialogs.Ask(this, "Compact the library?", "Rewrites the database file to return unused space to the system. " +
                "This can take a while for a large library; the timer keeps running. A backup is made first.", "Compact", "Cancel")) return;
            await Run("Compact the library", () =>
            {
                _app.BackupLibrary("before-compact");
                long before = new FileInfo(_app.LibraryPath).Length;
                _app.WithLibrary(db => db.Compact());
                return $"Compacted: {StorageUi.Bytes(before)} → {StorageUi.Bytes(new FileInfo(_app.LibraryPath).Length)}.";
            });
        };
        var importFiles = Ui.SecondaryButton("Import .lss files…");
        importFiles.Click += async (_, _) => await ImportFilesAsync();
        var exportAll = Ui.SecondaryButton("Export library to .lss files…");
        exportAll.Click += async (_, _) => await ExportAllAsync();
        var tools = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 8, LineSpacing = 8, Children = { backup, check, compact, importFiles, exportAll } };
        _refresh.Add(() =>
        {
            bool exists = File.Exists(_app.LibraryPath);
            backup.IsEnabled = check.IsEnabled = compact.IsEnabled = exportAll.IsEnabled = exists;
            importFiles.IsEnabled = st.Backend == StorageBackend.Sqlite || exists;
        });

        return Page("Storage",
            "Where your splits are kept. LiveSplit .lss files are the default and stay fully supported.",
            Group("Splits storage",
                xml, Note(StorageUi.XmlDescription),
                sqlite, Note(StorageUi.SqliteDescription),
                Note("Switching changes where new splits are saved. Splits that are open keep their place until you use Save Splits As… " +
                     "Nothing is converted automatically, and no file or library entry is deleted.")),
            Group("Library",
                status,
                Toggle("Back up the library when LinuXSplit starts (once a day)", st.BackupOnStart, v => st.BackupOnStart = v,
                    "Uses SQLite's online backup, so it is consistent even while LinuXSplit uses the database."),
                Row("Automatic backups kept", backupsKept, "Older automatic backups are removed. Manual backups and backups made before migrations or compacting are kept."),
                tools,
                Note("Saving: every save is one transaction (write-ahead log, full sync), so a finished save survives a crash or power loss, " +
                     "and an interrupted one leaves the previous version. Only the attempts and history that changed are written.")));

        async Task Run(string title, Func<string> work)
        {
            string message;
            try { message = await Task.Run(work); }
            catch (Exception ex) when (ex is LibraryException or Microsoft.Data.Sqlite.SqliteException or IOException or UnauthorizedAccessException) { message = ex.Message; }
            Refresh();
            await Dialogs.Message(this, title, message);
        }
    }

    private string LibraryStatus()
    {
        string path = _app.LibraryPath;
        var lines = new List<string> { $"Database: {path}" };
        if (_app.LibraryProblem is { } problem) lines.Add("⚠ Could not be opened at startup: " + problem + " The file was left unchanged.");
        if (!File.Exists(path))
        {
            lines.Add(_app.UsesLibrary ? "Not created yet: it is created when you first save or import splits." : "Not created (the library is not in use).");
            return string.Join("\n", lines);
        }
        try
        {
            var (file, free, wal) = _app.WithLibrary(db => db.Usage());
            var rows = _app.WithLibrary(db => db.TableRows()).ToDictionary(r => r.Table, r => r.Rows);
            lines.Add($"Size: {StorageUi.Bytes(file)} (unused {StorageUi.Bytes(free)}; write-ahead log {StorageUi.Bytes(wal)}).");
            lines.Add($"{rows["runs"]} splits in {rows["games"]} games; {rows["attempts"]:N0} attempts and {rows["segment_history"]:N0} segment times.");
            lines.Add($"Backups: {_app.LibraryBackups().Count} in {_app.LibraryBackupsDir}. SQLite {LibraryDatabase.SqliteVersion}.");
        }
        catch (Exception ex) when (ex is LibraryException or Microsoft.Data.Sqlite.SqliteException or IOException)
        {
            lines.Add("⚠ " + ex.Message);
        }
        return string.Join("\n", lines);
    }

    private async Task ImportFilesAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Import splits into the library", AllowMultiple = true, FileTypeFilter = [new FilePickerFileType("LiveSplit splits") { Patterns = ["*.lss"] }],
        });
        var paths = files.Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
        if (paths.Count == 0) return;
        if (!await Dialogs.Ask(this, "Import into the library?", $"{paths.Count} file(s) will be copied into the library and checked. " +
            "The files themselves are not changed or deleted. Files already imported (same contents) are skipped. The library is backed up first.", "Import", "Cancel")) return;
        IReadOnlyList<AppController.MigrationItem> results;
        try { results = await Task.Run(() => _app.MigrateFilesToLibrary(paths)); }
        catch (Exception ex) when (ex is LibraryException or Microsoft.Data.Sqlite.SqliteException or IOException or UnauthorizedAccessException)
        {
            await Dialogs.Message(this, "Import not started", ex.Message + "\nNothing was imported.");
            return;
        }
        await Dialogs.Message(this, "Import finished", Summary(results));
    }

    private async Task ExportAllAsync()
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Export the library to a folder" });
        if (folders.Count == 0 || folders[0].TryGetLocalPath() is not { } folder) return;
        var results = await Task.Run(() => _app.ExportLibraryToFolder(folder));
        await Dialogs.Message(this, "Export finished", Summary(results) + "\n\nExisting files were not overwritten; the library was not changed.");
    }

    internal static string Summary(IReadOnlyList<AppController.MigrationItem> results)
    {
        int ok = results.Count(r => r.Verified && r.Error is null), skipped = results.Count(r => r.Verified && r.Error is not null), failed = results.Count(r => !r.Verified);
        var lines = new List<string> { $"{ok} done and verified, {skipped} skipped, {failed} failed." };
        lines.AddRange(results.Where(r => r.Error is not null).Take(20).Select(r => $"• {Path.GetFileName(r.Source)}: {r.Error}"));
        return string.Join("\n", lines);
    }
}
