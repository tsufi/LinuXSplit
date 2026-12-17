using LinuxSplit.Configuration;
using LinuxSplit.Timing;

namespace LinuxSplit.Desktop;

/// <summary>
/// Background saving of .lss files under pressure (Stage DB-J.5): rapid resets with automatic saving, a manual save
/// while an automatic one runs, other splits opened while a save waits, exit during a save, and the window's unsaved /
/// saving indication. Temporary configuration and files only.
/// </summary>
public static partial class DesktopSelfTest
{
    private static void SaveReliability(MainWindow window, string root, Action<bool, string> check)
    {
        string dir = Path.Combine(root, "save-reliability");
        string config = Path.Combine(dir, "config");
        Directory.CreateDirectory(dir);
        string fileA = Path.Combine(dir, "A.lss"), fileB = Path.Combine(dir, "B.lss");
        var runA = Benchmark.SyntheticRun(30, 3000, seed: 3);
        runA.GameName = "Game A";
        LssFile.Save(runA, fileA);
        var runB = Benchmark.SyntheticRun(6, 20, seed: 4);
        runB.GameName = "Game B";
        LssFile.Save(runB, fileB);

        using (var app = new AppController(new ConfigStore(config)))
        {
            app.Engine.ManualRepeatGuard = TimeSpan.Zero;
            check(app.OpenSplits(fileA).Error is null && app.SaveSplits(fileA, confirmOverwrite: true).Outcome == AppController.SaveOutcome.Saved,
                "save reliability: splits opened and confirmed as LinuXSplit's file");
            app.Settings.Splits.AutoSave = true;

            // Rapid resets: each starts an automatic save; they run one at a time and the file ends with the newest data.
            for (int i = 0; i < 15; i++) Attempt(app, 1 + i % 4);
            Pump(app.AutoSaveTask);
            Pump(app.SaveSplitsAsync()); // anything queued behind the last one
            check(!app.UnsavedChanges && LssFile.TextHash(LssFile.Load(fileA).Run) == LssFile.TextHash(app.Engine.CloneRun()),
                "save reliability: 15 rapid resets with automatic saving: the file holds every attempt, nothing left unsaved");
            check(!Directory.EnumerateFiles(dir, "A.lss.tmp-*").Any(), "save reliability: no temporary files are left");

            // A manual save while an automatic save is running: both complete, in order.
            Attempt(app, 3);
            var manual = app.SaveSplits();
            Pump(app.AutoSaveTask);
            check(manual.Outcome == AppController.SaveOutcome.Saved && !app.UnsavedChanges
                  && LssFile.TextHash(LssFile.Load(fileA).Run) == LssFile.TextHash(app.Engine.CloneRun()),
                "save reliability: a manual save during an automatic save: both complete, the file is current");

            // Other splits opened while a save waits: the waiting save writes nothing (it never writes B's data into A).
            app.Settings.Splits.AutoSave = false;
            Attempt(app, 2);
            byte[] before = File.ReadAllBytes(fileA);
            app.SplitsWriteGate.Wait(); // a save in progress elsewhere
            var waiting = app.SaveSplitsAsync();
            check(app.OpenSplits(fileB).Error is null, "save reliability: other splits opened while a save waits");
            app.SplitsWriteGate.Release();
            var switched = Pump(waiting);
            check(switched.Outcome == AppController.SaveOutcome.Failed && File.ReadAllBytes(fileA).AsSpan().SequenceEqual(before)
                  && LssFile.Load(fileA).Run.GameName == "Game A",
                $"save reliability: the waiting save did not write the newly opened splits into the old file ({switched.Message})");
        }

        // Exit while a save runs: the save completes before exit, and the file is complete.
        using (var app = new AppController(new ConfigStore(config)))
        {
            app.Engine.ManualRepeatGuard = TimeSpan.Zero;
            check(app.OpenSplits(fileA).Error is null, "save reliability: reopened for the exit test");
            Attempt(app, 4);
            var pending = app.SaveSplitsAsync();
            app.Dispose(); // waits for the running save
            check(pending.IsCompleted && pending.Result.Outcome == AppController.SaveOutcome.Saved, "save reliability: exit waits for a running save");
            check(LssFile.Load(fileA).Run.AttemptHistory.Count == app.Engine.Run.AttemptHistory.Count, "save reliability: the file saved at exit is complete");
        }
        Directory.Delete(dir, true);
    }

    /// <summary>The window title shows unsaved changes (•) as the controller has them.</summary>
    private static void DirtyTitle(MainWindow window, AppController app, Action<bool, string> check)
    {
        app.Notify();
        window.Frame();
        check(window.Title?.Contains('•') == app.UnsavedChanges && window.Title?.StartsWith("LinuXSplit", StringComparison.Ordinal) == true,
            $"the window title shows whether there are unsaved changes ({window.Title}, unsaved: {app.UnsavedChanges})");
    }
}
