using LinuxSplit.Configuration;
using LinuxSplit.Library;
using LinuxSplit.Timing;

namespace LinuxSplit.Desktop;

/// <summary>
/// The experimental splits library in the desktop app: .lss stays the default, the opt-in, saving to the library
/// (also in the background and automatically after a reset), one location at a time, startup from the library,
/// import with duplicate detection, export options, migration both ways without touching the sources, an unreadable
/// library left as it is, and the library windows. Temporary configuration and library only.
/// </summary>
public static partial class DesktopSelfTest
{
    private static void NativeStorage(MainWindow window, string root, Action<bool, string> check)
    {
        var auto = Dialogs.AutoAnswer;
        Dialogs.AutoAnswer = (_, _) => true;
        try { NativeStorageSteps(window, root, check); }
        finally { Dialogs.AutoAnswer = auto; }
    }

    private static void NativeStorageSteps(MainWindow window, string root, Action<bool, string> check)
    {
        string dir = Path.Combine(root, "native-storage");
        string config = Path.Combine(dir, "config");
        Directory.CreateDirectory(dir);
        var sources = Path.Combine(dir, "sources");
        Directory.CreateDirectory(sources);
        string source = Path.Combine(sources, "Source Game - Any%.lss");
        var sourceRun = Benchmark.SyntheticRun(8, 60);
        sourceRun.GameName = "Source Game";
        LssFile.Save(sourceRun, source);
        byte[] sourceBytes = File.ReadAllBytes(source);
        string recovered; // compared at .lss precision (attempt dates in whole seconds, as recovery.lss always had them)

        using (var app = new AppController(new ConfigStore(config)))
        {
            check(app.Settings.Storage.Backend == StorageBackend.Xml && !app.UsesLibrary, "storage: .lss files are the default");
            check(app.LibraryPath == Path.Combine(config, "library.db"), $"storage: a test configuration keeps its library next to it ({app.LibraryPath})");
            check(app.NewSplits(new RunDefinition { Game = "Library Game", Category = "Any%", Segments = ["A", "B", "C"] }) is null && app.SaveSplits().Outcome == AppController.SaveOutcome.NeedsPath,
                "storage: with .lss files, new splits still need a file name");
            check(!File.Exists(app.LibraryPath), "storage: nothing creates a library while .lss files are used");

            // Opt in (the confirmation is answered by the test).
            check(Pump(StorageUi.EnableLibraryAsync(window, app)) && app.UsesLibrary && app.Settings.Storage.Chosen, "storage: the library is turned on after the confirmation");
            app.Engine.ManualRepeatGuard = TimeSpan.Zero;
            var saved = app.SaveSplits();
            string uuid = app.Settings.Storage.CurrentEntry;
            check(saved.Outcome == AppController.SaveOutcome.Saved && uuid.Length > 0 && app.Settings.CurrentSplitsPath.Length == 0 && !app.UnsavedChanges,
                $"storage: Save Splits adds new splits to the library ({saved.Message})");

            // An attempt, then a background save: only the new rows are written; the entry loads back identical.
            Attempt(app, 3);
            check(app.UnsavedChanges, "storage: a recorded attempt is an unsaved change");
            var bg = Pump(app.SaveSplitsAsync());
            check(bg.Outcome == AppController.SaveOutcome.Saved && !app.UnsavedChanges && app.Settings.Storage.CurrentEntry == uuid, $"storage: background save to the same entry ({bg.Message})");
            check(app.WithLibrary(db => LssFile.Hash(db.Load(db.FindByUuid(uuid)!.Value))) == LssFile.Hash(app.Engine.CloneRun()), "storage: the library holds exactly the splits in use");

            // Automatic saving: off → a reset does not write the library; on → it does.
            long before = app.WithLibrary(db => db.Find(db.FindByUuid(uuid)!.Value)!.AttemptCount);
            Attempt(app, 2);
            Pump(app.AutoSaveTask);
            check(app.WithLibrary(db => db.Find(db.FindByUuid(uuid)!.Value)!.AttemptCount) == before && app.UnsavedChanges,
                "storage: without automatic saving, a reset leaves the library unchanged");
            app.Settings.Splits.AutoSave = true;
            Attempt(app, 1);
            Pump(app.AutoSaveTask);
            check(app.WithLibrary(db => db.Find(db.FindByUuid(uuid)!.Value)!.AttemptCount) == app.Engine.Run.AttemptCount && !app.UnsavedChanges,
                "storage: with automatic saving, a reset saves the library entry");
            app.Settings.Splits.AutoSave = false;

            // Import with preview and duplicate detection; the source file is not changed.
            var preview = app.PreviewImport(source);
            check(preview.Duplicates.Count == 0 && preview.Run.Segments.Count == 8, "storage: import preview");
            long imported = app.Import(preview);
            var again = app.PreviewImport(source);
            check(again.Duplicates.Any(d => d.Id == imported && d.SourceSha256 == again.Sha256), "storage: importing the same file again is detected");
            check(File.ReadAllBytes(source).AsSpan().SequenceEqual(sourceBytes), "storage: importing leaves the .lss file unchanged");

            // Export: everything (lossless) and without histories; the splits in use keep their place.
            string full = Path.Combine(dir, "export-full.lss"), lean = Path.Combine(dir, "export-lean.lss");
            check(app.ExportLibraryEntry(imported, full, new AppController.ExportOptions()) is null && LssFile.Hash(LssFile.Load(full).Run) == LssFile.Hash(LssFile.Load(source).Run),
                "storage: a full export equals the imported file's splits");
            string? leanError = app.ExportSplits(lean, new AppController.ExportOptions(AttemptHistory: false, SegmentHistory: false));
            check(leanError is null, $"storage: export without histories ({leanError})");
            var leanRun = LssFile.Load(lean).Run;
            check(leanRun.AttemptHistory.Count == 0 && leanRun.Segments.All(s => s.SegmentHistory.Count == 0)
                  && leanRun.Segments.Select(s => s.PersonalBestSplitTime).SequenceEqual(app.Engine.Run.Segments.Select(s => s.PersonalBestSplitTime)),
                "storage: an export without histories keeps the personal best");
            check(app.Settings.Storage.CurrentEntry == uuid && app.Settings.CurrentSplitsPath.Length == 0, "storage: exporting does not change where the splits are kept");

            // Migration both ways: verified, sources kept, existing files never overwritten.
            var toLibrary = app.MigrateFilesToLibrary([source, Path.Combine(dir, "missing.lss")]);
            check(toLibrary.Count == 2 && toLibrary[0].Verified && toLibrary[0].Error is not null && !toLibrary[1].Verified,
                "storage: migrating a file already imported skips it; a missing file is reported");
            check(app.LibraryBackups().Any(b => b.EndsWith("@before-migration.db", StringComparison.Ordinal)), "storage: the library is backed up before a migration");
            string exportDir = Path.Combine(dir, "exported");
            Directory.CreateDirectory(exportDir);
            File.WriteAllText(Path.Combine(exportDir, "Source Game - Any%.lss"), "keep me");
            var toFiles = app.ExportLibraryToFolder(exportDir);
            check(toFiles.Count == 2 && toFiles.All(r => r.Verified) && File.ReadAllText(Path.Combine(exportDir, "Source Game - Any%.lss")) == "keep me",
                "storage: exporting the library writes every entry, verified, without overwriting files" + string.Concat(toFiles.Select(r => $" [{r.Error}]")));
            check(app.WithLibrary(db => db.ListRuns()).Count == 2, "storage: exporting does not change the library");

            // The windows.
            var library = new GameLibraryWindow(app, window);
            library.Show();
            library.Reload();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            check(library.IsVisible, "storage: Game Library opens");
            library.Close();
            var analytics = new AnalyticsWindow(app);
            analytics.Show();
            Pump(analytics.AnalyseAsync());
            check(analytics.Report is { Source: "splits in use" } r0 && r0.Segments.Count == app.Engine.Run.Segments.Count, "analytics: the splits in use give a report");
            analytics.Close();
            var entryAnalytics = new AnalyticsWindow(app, imported);
            entryAnalytics.Show();
            Pump(entryAnalytics.AnalyseAsync());
            var entryReport = entryAnalytics.Report;
            check(entryReport is { Source: "library queries" } && entryReport.Retained > 0, "analytics: a library entry gives a report from library queries");
            Pump(entryAnalytics.SegmentChartForTestAsync());
            check(entryAnalytics.Charts.All(c => c.Describe().StartsWith("Chart:", StringComparison.Ordinal)) &&
                  entryAnalytics.Charts.Count(c => !c.Describe().Contains("needs", StringComparison.Ordinal) && !c.Describe().Contains("No ", StringComparison.Ordinal)) >= 3,
                "analytics: charts are filled (" + string.Join(" | ", entryAnalytics.Charts.Select(c => c.Describe())) + ")");
            foreach (var period in Enum.GetValues<RunAnalytics.Period>()) entryAnalytics.SetPeriod(period);
            Pump(entryAnalytics.SetRangeAsync(new RunAnalytics.Range(new DateTimeOffset(3000, 1, 1, 0, 0, 0, TimeSpan.Zero), null)));
            check(entryAnalytics.Report is { Summary.Records: 0 } empty && empty.Segments.All(s => s.Reached == 0), $"analytics: a range without attempts gives an empty report ({entryAnalytics.Report?.Summary}; reached {string.Join(",", entryAnalytics.Report?.Segments.Select(x => x.Reached) ?? [])}; range {entryAnalytics.Report?.Range})");
            entryAnalytics.Close();
            var settings = new SettingsWindow(app, "Storage");
            settings.Show();
            settings.Close();
            check(true, "storage: Run Analytics and Settings → Storage open");

            // Save As moves the splits to a file (one location at a time).
            string file = Path.Combine(dir, "moved.lss");
            check(app.SaveSplits(file).Outcome == AppController.SaveOutcome.Saved && app.Settings.Storage.CurrentEntry.Length == 0 && app.Settings.CurrentSplitsPath == file,
                "storage: Save Splits As… makes the file the splits' place");
            check(app.OpenLibraryEntry(app.WithLibrary(db => db.FindByUuid(uuid)!.Value)) is null && app.Settings.Storage.CurrentEntry == uuid && app.Settings.CurrentSplitsPath.Length == 0,
                "storage: opening a library entry");
            check(app.Engine.Run.Segments.All(s => s.SegmentHistory.IsStoredView), "storage: an opened entry's histories stay in the library (read on demand)");
            app.SaveSettings();

            // Crash recovery for library splits: a journal of the session's changes, not the whole history.
            Attempt(app, 2);
            app.SaveRun();
            check(File.Exists(app.RecoveryJournalPath) && !File.Exists(app.Store.RecoveryPath) && new FileInfo(app.RecoveryJournalPath).Length < 64 * 1024,
                "storage: unsaved library splits are protected by a small recovery journal instead of recovery.lss");
            recovered = LssFile.TextHash(app.Engine.CloneRun());
        }

        // Startup from the library entry, with the unsaved attempt restored from the journal.
        using (var app = new AppController(new ConfigStore(config)))
        {
            check(app.Settings.Storage.CurrentEntry.Length > 0 && app.Engine.Run.GameName == "Library Game", "storage: LinuXSplit starts with the library entry in use");
            check(app.UnsavedChanges && LssFile.TextHash(app.Engine.CloneRun()) == recovered, $"storage: the recovery journal restores the unsaved attempt on the library entry (unsaved {app.UnsavedChanges}, same {LssFile.TextHash(app.Engine.CloneRun()) == recovered}; {string.Join(" / ", app.AutosplitterLog.TakeLast(6))})");
            check(app.SaveSplits().Outcome == AppController.SaveOutcome.Saved && !app.UnsavedChanges, "storage: the restored splits save to the library");
        }
        using (var app = new AppController(new ConfigStore(config)))
            check(!app.UnsavedChanges && LssFile.TextHash(app.Engine.CloneRun()) == recovered, "storage: after saving, the library holds the splits and the old journal is not applied again");

        // An unreadable library is reported and left exactly as it is (not replaced, repaired or recreated).
        string libraryPath = Path.Combine(config, "library.db");
        foreach (string extra in new[] { "-wal", "-shm" }) if (File.Exists(libraryPath + extra)) File.Delete(libraryPath + extra);
        File.WriteAllBytes(libraryPath, [.. "SQLite format 3\0"u8, .. new byte[4096]]);
        byte[] damaged = File.ReadAllBytes(libraryPath);
        using (var app = new AppController(new ConfigStore(config)))
        {
            check(app.LibraryProblem is not null && app.Engine.Run.Segments.Count > 0, $"storage: a damaged library is reported at startup ({app.LibraryProblem})");
            check(File.ReadAllBytes(libraryPath).AsSpan().SequenceEqual(damaged), "storage: the damaged library file is left unchanged");
        }
        Directory.Delete(dir, true);
    }


    /// <summary>Runs one attempt of <paramref name="splits"/> splits and resets it (recorded).</summary>
    private static void Attempt(AppController app, int splits)
    {
        app.Engine.Execute(TimerCommand.Start);
        for (int i = 0; i < splits; i++) { Thread.Sleep(2); app.Engine.Execute(TimerCommand.Split); }
        Thread.Sleep(2);
        app.Engine.Execute(TimerCommand.Reset);
    }
}
