using LinuxSplit.Configuration;
using LinuxSplit.Integration;
using LinuxSplit.Layout;
using LinuxSplit.Timing;

namespace LinuxSplit.Desktop;

/// <summary>
/// Practice Mode in the app, with `.lss` splits and with library splits. Practice attempts are made through the
/// window and the timer hotkeys, with times faster than every gold and the PB. Every other way of driving the timer
/// is tried while practising: menu, hotkeys, autosplitter sources, LiveSplit Server/API host. Afterwards the PB,
/// golds, attempt counter, attempt and segment history, stored data version, the splits file or library entry,
/// unsaved state and the official statistics must be exactly as before. Practice results must be in the practice
/// history and counters. Temporary configuration only.
/// </summary>
public static partial class DesktopSelfTest
{
    private static void PracticeMode(MainWindow window, string root, Action<bool, string> check)
    {
        var auto = Dialogs.AutoAnswer;
        Dialogs.AutoAnswer = (_, _) => true;
        try
        {
            PracticeIsolation(window, root, library: false, check);
            PracticeIsolation(window, root, library: true, check);
        }
        finally { Dialogs.AutoAnswer = auto; }
    }

    private static void PracticeIsolation(MainWindow window, string root, bool library, Action<bool, string> check)
    {
        string tag = library ? "practice (library)" : "practice (.lss)";
        string dir = Path.Combine(root, library ? "practice-library" : "practice-lss");
        Directory.CreateDirectory(dir);
        using var app = new AppController(new ConfigStore(Path.Combine(dir, "config")));
        app.Engine.ManualRepeatGuard = TimeSpan.Zero;
        app.Settings.Statistics.Enabled = true;
        var run = Benchmark.SyntheticRun(6, 40);
        run.GameName = "Practice Game";
        string file = Path.Combine(dir, "practice.lss");
        LssFile.Save(run, file);
        check(app.OpenSplits(file).Error is null, $"{tag}: splits opened");
        if (library)
        {
            check(Pump(StorageUi.EnableLibraryAsync(window, app)) && app.UsesLibrary, $"{tag}: library turned on");
            long id = app.Import(app.PreviewImport(file));
            check(app.OpenLibraryEntry(id) is null && app.Settings.Storage.CurrentEntry.Length > 0, $"{tag}: splits imported and opened from the library");
        }
        Attempt(app, 2); // an official attempt today, so the official statistics have something to compare
        var savedAttempt = library ? app.SaveSplits() : app.SaveSplits(file, confirmOverwrite: true);
        check(savedAttempt.Outcome == AppController.SaveOutcome.Saved && !app.UnsavedChanges, $"{tag}: official attempt saved ({savedAttempt.Message})");
        string uuid = app.Settings.Storage.CurrentEntry;

        // ---- Baseline of everything practice must not change.
        string runText = LssFile.Serialize(app.Engine.CloneRun());
        long dataVersion = app.Engine.RunDataVersion;
        int attemptCount = app.Engine.Run.AttemptCount;
        byte[] fileBytes = File.ReadAllBytes(file);
        var entryHash = library && uuid.Length > 0 ? app.WithLibrary(db => LssFile.Hash(db.Load(db.FindByUuid(uuid)!.Value))) : default;
        var official = app.Statistics.Snapshot(run.GameName, run.CategoryName).Run.Clone();
        var comparisons = string.Join(",", app.Engine.Comparisons);
        bool unsaved = app.UnsavedChanges;
        string identity = app.SplitsIdentity;

        // ---- Practice through the window and the hotkeys.
        var clock = new ManualTimerClock();
        app.PracticeClock = clock;
        var w = new PracticeWindow(app);
        w.Show(window);
        Pump();
        w.FirstBox.SelectedIndex = 1;
        w.LastBox.SelectedIndex = 3;
        check(w.Begin() is null && app.Practice is { Plan: { First: 1, Last: 3 } } && app.Engine.Hold == AppController.PracticeHoldReason,
              $"{tag}: practice starts and holds the official timer ({w.Problem})");
        check(w.Begin() is not null, $"{tag}: a second practice is refused");
        for (int i = 0; i < 4; i++) { app.RunHotkeyAction(HotkeyAction.SplitOrStart); clock.Advance(TimeSpan.FromMilliseconds(1)); }
        Pump();
        check(app.Practice!.State == PracticeState.Finished && w.Rows.Count(r => r.Gold) == 3, $"{tag}: a finished practice attempt faster than every gold ({app.Practice.State})");
        app.RunHotkeyAction(HotkeyAction.SplitOrStart);
        clock.Advance(TimeSpan.FromSeconds(1));
        app.RunHotkeyAction(HotkeyAction.UndoSplit);
        app.RunHotkeyAction(HotkeyAction.TogglePause);
        app.RunHotkeyAction(HotkeyAction.TogglePause);
        app.RunHotkeyAction(HotkeyAction.PracticeRestart);   // the running try is recorded as not finished
        clock.Advance(TimeSpan.FromMilliseconds(500));
        app.RunHotkeyAction(HotkeyAction.Reset);              // and this one too
        check(app.RunPracticeHotkeyForTest(HotkeyAction.PracticeNextSection) && app.Practice.Plan is { First: 4, Last: 5 }, $"{tag}: next section hotkey");

        // ---- Every other way of driving the official timer is refused while practising.
        var refused = new List<string>();
        foreach (var source in Enum.GetValues<CommandSource>())
            foreach (var cmd in new[] { TimerCommand.Start, TimerCommand.SplitOrStart, TimerCommand.Split, TimerCommand.Reset, TimerCommand.ResetAndSetAsPB, TimerCommand.SetGameTime })
                if (app.Engine.Execute(cmd, source, value: TimeSpan.FromSeconds(1)).Outcome != CommandOutcome.Rejected) refused.Add($"{source}/{cmd}");
        if (((ITimerHost)app).Execute(TimerCommand.Start, null, null).Outcome != CommandOutcome.Rejected) refused.Add("server/start");
        if (app.Execute(TimerCommand.SplitOrStart).Outcome != CommandOutcome.Rejected) refused.Add("menu/split");
        check(refused.Count == 0 && app.Engine.Phase == RunPhase.NotRunning, $"{tag}: menu, autosplitters, servers and API cannot start the official timer ({string.Join(" ", refused)})");

        // ---- End practice by closing the window.
        w.Close();
        Pump();
        check(app.Practice is null && app.Engine.Hold is null, $"{tag}: closing the window ends practice and releases the timer");

        // ---- Nothing official changed.
        check(LssFile.Serialize(app.Engine.CloneRun()) == runText, $"{tag}: PB, golds, attempt and segment history unchanged");
        check(app.Engine.RunDataVersion == dataVersion && app.Engine.Run.AttemptCount == attemptCount && string.Join(",", app.Engine.Comparisons) == comparisons,
              $"{tag}: stored data version, attempt counter and comparisons unchanged");
        check(app.UnsavedChanges == unsaved, $"{tag}: practice does not mark the splits changed");
        check(File.ReadAllBytes(file).AsSpan().SequenceEqual(fileBytes), $"{tag}: the splits file is unchanged");
        if (library && uuid.Length > 0) check(app.WithLibrary(db => LssFile.Hash(db.Load(db.FindByUuid(uuid)!.Value))) == entryHash, $"{tag}: the library entry is unchanged");
        var after = app.Statistics.Snapshot(run.GameName, run.CategoryName).Run;
        check(after.Attempts == official.Attempts && after.Resets == official.Resets && after.Completed == official.Completed &&
              after.PersonalBests == official.PersonalBests && after.Golds == official.Golds && after.PlaytimeTicks == official.PlaytimeTicks,
              $"{tag}: official statistics unchanged ({official.Attempts}/{after.Attempts} attempts)");
        check(after.PracticeAttempts == official.PracticeAttempts + 3 && after.PracticeCompleted == official.PracticeCompleted + 1,
              $"{tag}: practice counted apart ({after.PracticeAttempts} practice attempts)");
        var history = app.PracticeHistory.Load(identity, out int skipped);
        check(history.Count == 3 && skipped == 0 && history.Count(a => a.Completed) == 1 && history[0].Names.SequenceEqual(run.Segments.Skip(1).Take(3).Select(s => s.Name)),
              $"{tag}: practice history holds the three tries ({history.Count})");

        // ---- The official timer works normally afterwards.
        Attempt(app, 1);
        check(app.Engine.Run.AttemptCount == attemptCount + 1, $"{tag}: an official attempt after practice is counted as usual");
    }
}
