using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using LinuxSplit.Configuration;
using LinuxSplit.Layout;
using LinuxSplit.Timing;

namespace LinuxSplit.Desktop;

/// <summary>
/// Comparisons & Run History: the Active Comparison submenu with custom comparisons, remembered comparison across
/// restarts (and the fallback when it is gone), quick-switch settings, the reset question (update / discard / keep
/// running), autosave after a recorded attempt, the Run History window (summary, search, filters, sorting, deletion with
/// undo, segment history, Apply with backup, running lock), Clean Sum of Best and goal dialogs, and the Edit Splits
/// comparison tools (duplicate, copy times, import from another file). Isolated data only.
/// </summary>
public static partial class DesktopSelfTest
{
    /// <summary>A synthetic run: 4 segments, 12 attempts (completed, resets, one skipped split), dates, a custom comparison.</summary>
    internal static LinuxSplit.Timing.Run ComparisonsFixture()
    {
        var run = LinuxSplit.Timing.Run.Create("History Test Game", "Any%", "Intro", "Middle", "Boss", "End");
        run.CustomComparisons.Add("Goal");
        var start = new DateTimeOffset(2026, 3, 1, 10, 0, 0, TimeSpan.Zero);
        double[][] times =
        [
            [60, 90, 80, 120], [58, 95], [61, 88, 85, 118], [59], [62, 92, 79, 121], [57, 91, 83],
            [60, 89, 81, 117], [63], [58, 87, 84, 119], [61, -1, 160, 120], [59, 90], [56, 86, 78, 116],
        ];
        for (int a = 0; a < times.Length; a++)
        {
            int id = a + 1;
            double total = 0;
            for (int s = 0; s < times[a].Length; s++)
            {
                if (times[a][s] < 0) { run.Segments[s].SegmentHistory[id] = default; continue; }
                total += times[a][s];
                run.Segments[s].SegmentHistory[id] = new TimePair(Sec(times[a][s]), Sec(times[a][s] - 2));
            }
            bool done = times[a].Length == 4;
            run.AttemptHistory.Add(new Attempt(id, done ? new TimePair(Sec(total), Sec(total - 8)) : default, start.AddDays(a), start.AddDays(a).AddSeconds(total + 20), done ? Sec(5) : null));
        }
        run.AttemptCount = 14; // two attempts reset before the first split (no history)
        double[] golds = [56, 86, 78, 116];
        double[] pb = [56, 142, 220, 336];
        double[] goal = [60, 150, 230, 350];
        for (int s = 0; s < 4; s++)
        {
            run.Segments[s].BestSegmentTime = new TimePair(Sec(golds[s]), Sec(golds[s] - 2));
            run.Segments[s].PersonalBestSplitTime = new TimePair(Sec(pb[s]), Sec(pb[s] - 2 * (s + 1)));
            run.Segments[s].Comparisons["Goal"] = new TimePair(Sec(goal[s]), null);
        }
        return run;
    }

    private static void ComparisonsAndHistory(string root, Action<bool, string> check, string[] args)
    {
        string dir = Path.Combine(root, "comparisons");
        string splitsFile = Path.Combine(dir, "files", "History Test.lss");
        string otherFile = Path.Combine(dir, "files", "Other.lss");
        Directory.CreateDirectory(Path.GetDirectoryName(splitsFile)!);
        LssFile.Save(ComparisonsFixture(), splitsFile);
        var other = LinuxSplit.Timing.Run.Create("Other", "Any%", "Intro", "Renamed", "Boss", "End");
        for (int s = 0; s < 4; s++) other.Segments[s].PersonalBestSplitTime = new TimePair(Sec(55 * (s + 1)), Sec(50 * (s + 1)));
        LssFile.Save(other, otherFile);
        string config = Path.Combine(dir, "config");
        string? shotBase = args is ["--screenshot", var png] ? Path.ChangeExtension(png, null) + "-comparisons" : null;
        void Shot(Window w, string name)
        {
            if (shotBase is null) return;
            Dispatcher.UIThread.RunJobs();
            using var file = File.Create($"{shotBase}-{name}.png");
            w.CaptureRenderedFrame()?.Save(file, new PngBitmapEncoderOptions());
        }
        static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        var app = new AppController(new ConfigStore(config));
        MainWindow? owner = null;
        try
        {
            Dialogs.AutoAnswer = (_, _) => true;
            check(app.OpenSplits(splitsFile).Error is null, "comparison fixture opens");
            owner = new MainWindow(app);
            owner.Show();
            Dispatcher.UIThread.RunJobs();

            // ---- Selection, quick switching and persistence
            check(app.Engine.Comparisons.Contains("Goal") && app.Engine.QuickSwitchCycle.SequenceEqual(["Personal Best", "Goal", "Best Segments", "Average Segments"]),
                $"custom comparison offered and in the default cycle ({string.Join(", ", app.Engine.QuickSwitchCycle)})");
            check(app.SelectComparison("Median Segments").Outcome == CommandOutcome.Applied && app.Settings.Comparisons.Active == "Median Segments",
                "selecting a comparison remembers it");
            app.UpdateComparisonSettings(c => { c.QuickSwitch = ["Personal Best", "Median Segments"]; c.QuickSwitchExcluded = ["Goal"]; });
            check(app.Engine.QuickSwitchCycle.SequenceEqual(["Personal Best", "Median Segments"]), "quick-switch settings apply to the timer");
            app.Execute(TimerCommand.SwitchComparisonNext);
            check(app.Engine.Comparison == "Personal Best" && app.Settings.Comparisons.Active == "Personal Best", "Next Comparison follows the configured cycle and is remembered");
            app.SelectComparison("Goal");
            app.Dispose();
            app = new AppController(new ConfigStore(config));
            check(app.Engine.Comparison == "Goal" && app.Engine.QuickSwitchCycle.SequenceEqual(["Personal Best", "Median Segments"]),
                $"comparison and quick-switch settings restored after restart ({app.Engine.Comparison})");
            owner.Close();
            owner = new MainWindow(app);
            owner.Show();

            // The remembered comparison is gone in other splits: Personal Best is used, the choice is kept for splits that have it.
            check(app.OpenSplits(otherFile).Error is null && app.Engine.Comparison == "Personal Best" && app.Settings.Comparisons.Active == "Goal",
                "missing remembered comparison falls back to Personal Best without forgetting it");
            check(app.OpenSplits(splitsFile).Error is null && app.Engine.Comparison == "Goal", "remembered comparison selected again when present");

            // ---- Web/API state follows the selection; other comparisons are available without extra fields.
            // (Best Segments: attempt 10's combined Middle+Boss time, 160 s, beats the golds 86+78 s: 56+160+116 = 332 s.)
            var state = app.Engine.Snapshot();
            check(state.Comparison == "Goal" && state.Segments[3].ComparisonMs == 350000 && state.ComparisonLookup?.Ms("Best Segments", 3) == 332000 &&
                  state.Comparisons.Contains("Balanced PB"), "snapshot: selected comparison, lookup for named comparisons, comparison list");

            // ---- Reset question: keep running, discard, update; automatic resets never ask.
            app.Engine.ManualRepeatGuard = TimeSpan.Zero; // commands follow each other at once here
            app.Settings.Splits.AskBeforeUpdatingTimes = true;
            int asked = 0;
            ResetChoice answer = ResetChoice.Cancel;
            app.ResetQuestion = _ => { asked++; return Task.FromResult(answer); };
            int history = app.Engine.Run.AttemptHistory.Count;
            app.Execute(TimerCommand.Start);
            app.Execute(TimerCommand.Split); // a near-zero first segment: a new best segment
            var choice = app.RequestResetAsync().GetAwaiter().GetResult();
            check(choice == ResetChoice.Cancel && asked == 1 && app.Engine.Phase == RunPhase.Running, "reset question: keep running");
            answer = ResetChoice.Discard;
            app.RequestResetAsync().GetAwaiter().GetResult();
            check(asked == 2 && app.Engine.Phase == RunPhase.NotRunning && app.Engine.Run.AttemptHistory.Count == history &&
                  app.Engine.Run.Segments[0].BestSegmentTime.RealTime == Sec(56), "reset question: discard records nothing");
            app.Execute(TimerCommand.Start);
            app.Execute(TimerCommand.Split);
            answer = ResetChoice.Update;
            app.RequestResetAsync().GetAwaiter().GetResult();
            check(asked == 3 && app.Engine.Run.AttemptHistory.Count == history + 1 && app.Engine.Run.Segments[0].BestSegmentTime.RealTime < Sec(1),
                "reset question: update records the attempt and the gold");
            app.Execute(TimerCommand.Start);
            app.Engine.Execute(TimerCommand.Split, CommandSource.Remote);
            var remoteReset = app.Engine.Execute(TimerCommand.Reset, CommandSource.Remote);
            check(asked == 3 && app.Engine.Run.AttemptHistory.Count == history + 2, $"automatic and remote resets update times without a question ({remoteReset})");
            app.Settings.Splits.AskBeforeUpdatingTimes = false;
            app.Execute(TimerCommand.Start);
            app.Execute(TimerCommand.Split);
            app.RequestResetAsync().GetAwaiter().GetResult();
            check(asked == 3 && app.Engine.Run.AttemptHistory.Count == history + 3, "with asking off, resets update times directly");
            app.ResetQuestion = null;

            // ---- Autosave: only after a recorded attempt, only for files LinuXSplit saved before.
            app.Settings.Splits.AutoSave = true;
            long before = File.GetLastWriteTimeUtc(splitsFile).Ticks;
            app.Execute(TimerCommand.Start);
            app.Execute(TimerCommand.Split);
            app.Execute(TimerCommand.Reset);
            check(File.GetLastWriteTimeUtc(splitsFile).Ticks == before && app.AutosplitterLog.Any(l => l.Contains("automatic saving skipped")), "autosave skips files not saved by LinuXSplit");
            check(app.SaveSplits(splitsFile, confirmOverwrite: true).Outcome == AppController.SaveOutcome.Saved, "save once confirms the file");
            int saved = LssFile.Load(splitsFile).Run.AttemptHistory.Count;
            app.Execute(TimerCommand.Start);
            app.Execute(TimerCommand.Split);
            app.Execute(TimerCommand.Reset);
            Pump(app.AutoSaveTask); // the automatic save runs in the background
            check(LssFile.Load(splitsFile).Run.AttemptHistory.Count == saved + 1, "autosave writes the recorded attempt");
            app.Execute(TimerCommand.Start);
            app.Execute(TimerCommand.ResetWithoutSaving);
            Pump(app.AutoSaveTask);
            check(LssFile.Load(splitsFile).Run.AttemptHistory.Count == saved + 1, "no autosave without a recorded attempt");
            app.Settings.Splits.AutoSave = false;

            // Start the history tests from the fixture again.
            LssFile.Save(ComparisonsFixture(), splitsFile);
            check(app.OpenSplits(splitsFile).Error is null, "fixture reopened");

            // ---- Run History window
            var h = new HistoryWindow(app) { Width = 1100, Height = 720 };
            h.Show(owner);
            Dispatcher.UIThread.RunJobs();
            check(h.AttemptInfos.Count == 12 && h.AttemptsTable.Rows.Count == 12, "history lists every recorded attempt");
            check(h.AttemptInfos.Count(a => a.Status == AttemptStatus.Completed) == 7 && h.AttemptInfos[1] is { Status: AttemptStatus.Reset, LastSegment: 1 },
                "status and last completed segment from the recorded data");
            check(h.AttemptsTable.DrawnRows <= 30, $"attempt table draws visible rows only ({h.AttemptsTable.DrawnRows})");
            Shot(h, "history");
            h.StatusFilter.SelectedIndex = 2;
            check(h.AttemptsTable.Rows.Count == 5, $"status filter: resets ({h.AttemptsTable.Rows.Count})");
            h.StatusFilter.SelectedIndex = 0;
            h.SearchBox.Text = "#12";
            h.FilterAttempts();
            check(h.AttemptsTable.Rows.Count == 1 && h.AttemptInfos[h.AttemptsTable.Rows[0]].Id == 12, "search by attempt number");
            h.SearchBox.Text = "";
            h.FromDate.SelectedDate = new DateTime(2026, 3, 5);
            h.ToDate.SelectedDate = new DateTime(2026, 3, 7);
            h.FilterAttempts();
            check(h.AttemptsTable.Rows.Count == 3, $"date range filter ({h.AttemptsTable.Rows.Count})");
            h.FromDate.SelectedDate = null;
            h.ToDate.SelectedDate = null;
            h.FilterAttempts();

            // Attempt notes: kept with the notes and goals, never in the splits file; searchable.
            string splitsBytes = File.ReadAllText(splitsFile);
            h.AttemptsTable.SelectItems([h.AttemptInfos.ToList().FindIndex(a => a.Id == 3)]);
            h.NoteBox.Text = "missed the cycle\nsecond line";
            check(h.SaveNote() is null && app.LoadCompanion(out _).Notes.Attempts.GetValueOrDefault(3) == "missed the cycle\nsecond line", "attempt note saved with notes and goals");
            check(File.ReadAllText(splitsFile) == splitsBytes && !h.Title!.Contains('•'), "an attempt note does not change the splits");
            h.SearchBox.Text = "cycle";
            h.FilterAttempts();
            check(h.AttemptsTable.Rows.Count == 1 && h.AttemptInfos[h.AttemptsTable.Rows[0]].Id == 3, "search finds attempt notes");
            h.SearchBox.Text = "";
            h.FilterAttempts();
            h.AttemptsTable.SelectItems([h.AttemptInfos.ToList().FindIndex(a => a.Id == 3)]);
            h.NoteBox.Text = "";
            check(h.SaveNote() is null && !app.LoadCompanion(out _).Notes.Attempts.ContainsKey(3), "an emptied note is removed");
            int timeColumn = h.AttemptsTable.Columns.ToList().FindIndex(c => c.Title.Contains("Real", StringComparison.OrdinalIgnoreCase) || c.Title == "RT");
            if (timeColumn >= 0)
            {
                h.AttemptsTable.SortBy(timeColumn, descending: false);
                check(h.AttemptInfos[h.AttemptsTable.Rows[0]].Id == 12, "sorting by time puts the PB first");
            }
            else check(false, "attempt table has a real time column: " + string.Join(", ", h.AttemptsTable.Columns.Select(c => c.Title)));

            // Delete attempts: golds and PB kept, history gone, counter unchanged, undo restores.
            var pbBefore = h.Editor.Working.Segments[^1].PersonalBestSplitTime;
            h.AttemptsTable.SelectItems([h.AttemptInfos.ToList().FindIndex(a => a.Id == 12), h.AttemptInfos.ToList().FindIndex(a => a.Id == 2)]);
            check(h.DeleteAttemptsAsync(confirm: false).GetAwaiter().GetResult() && h.AttemptInfos.Count == 10, "delete two attempts");
            var w = h.Editor.Working;
            check(w.Segments.All(s => !s.SegmentHistory.ContainsKey(12)) && w.Segments[^1].PersonalBestSplitTime == pbBefore &&
                  w.Segments[0].BestSegmentTime.RealTime == Sec(56) && w.AttemptCount == 14, "deletion keeps golds, PB and the attempt counter");
            check(h.ApplyButton.IsEnabled && h.Title!.Contains('•'), "unapplied changes shown");
            h.Editor.Undo();
            Dispatcher.UIThread.RunJobs();
            check(h.Editor.Working.Segments[0].SegmentHistory.ContainsKey(12), "undo restores deleted attempts");
            h.Editor.Redo();

            // Segment history: entries newest first, skipped and combined marked, single entries removable.
            h.Tabs.SelectedIndex = 1;
            h.SegmentList.SelectedIndex = 2;
            Dispatcher.UIThread.RunJobs();
            check(h.EntriesTable.Rows.Count == 7, $"segment history entries for Boss ({h.EntriesTable.Rows.Count})");
            Shot(h, "segments");
            h.EntriesTable.SelectItems([0]);
            check(h.RemoveEntriesAsync(confirm: false).GetAwaiter().GetResult() && h.EntriesTable.Rows.Count == 6, "remove a history entry");

            // The timer's run is untouched until Apply; Apply makes a backup; locked while running.
            check(app.Engine.Run.Segments[0].SegmentHistory.ContainsKey(12), "history edits stay in the window until Apply");
            app.Execute(TimerCommand.Start);
            Dispatcher.UIThread.RunJobs();
            check(!h.ApplyAsync().GetAwaiter().GetResult() && h.StatusText.Contains("running"), "Apply refused while the timer runs");
            app.Execute(TimerCommand.ResetWithoutSaving);
            string backups = app.Store.SplitsBackupsDir;
            int backupsBefore = Directory.Exists(backups) ? Directory.GetFiles(backups).Length : 0;
            check(h.ApplyAsync().GetAwaiter().GetResult(), "Apply");
            check(!app.Engine.Run.Segments[0].SegmentHistory.ContainsKey(12) && app.Engine.Run.AttemptHistory.Count == 10 &&
                  Directory.GetFiles(backups).Length == backupsBefore + 1, "applied to the timer with a backup");

            // ---- Clean Sum of Best: attempt 10 skipped Middle; its combined Middle+Boss time (150 s) beats the golds (86+78 s).
            var dirty = ComparisonsFixture();
            dirty.Segments[2].SegmentHistory[10] = new TimePair(Sec(150), Sec(148));
            var editor = new RunEditor(dirty);
            var clean = new CleanSumOfBestWindow(editor);
            clean.Show(owner);
            Dispatcher.UIThread.RunJobs();
            check(clean.Found.Count == 2 && clean.Found.All(f => f.AttemptId == 10) && clean.Removed is null, $"Clean Sum of Best finds the combined entry for both timing methods ({clean.Found.Count})");
            check(clean.Table.Columns.First(c => c.Title == "Stretch").Text(0) == "Middle → Boss (2 segments)", "the stretch names the segments the combined time covers");
            Shot(clean, "clean");
            check(clean.OkButton.Content as string == "Close", "entries are kept unless marked");
            clean.Set([0], remove: true);
            check(clean.OkButton.Content as string == "Remove 1 entry", "marking one entry");
            Click(clean.OkButton);
            check(clean.Removed?.Count == 1 && !editor.Working.Segments[2].SegmentHistory.ContainsKey(10), "accepted entry removed");
            check(editor.Working.Segments.Select(s => s.BestSegmentTime).SequenceEqual(dirty.Segments.Select(s => s.BestSegmentTime)), "golds untouched by cleaning");
            check(editor.Undo() && editor.Working.Segments[2].SegmentHistory[10].RealTime == Sec(150), "undo cleaning");

            // ---- Goal comparison dialog
            var goalEditor = new RunEditor(ComparisonsFixture());
            var goal = new GoalWindow(goalEditor);
            goal.Show(owner);
            Dispatcher.UIThread.RunJobs();
            goal.TargetBox.Text = "5:40";
            Dispatcher.UIThread.RunJobs();
            check(goal.Preview?.Final == Sec(340) && goal.OkButton.IsEnabled && goal.NameBox.Text?.Length > 0, $"goal preview reaches the target ({goal.Preview?.Final})");
            Shot(goal, "goal");
            goal.TargetBox.Text = "1:00";
            Dispatcher.UIThread.RunJobs();
            check(goal.Preview?.Final == goal.Preview?.Fastest && goal.Message.Length > 0, $"impossible target explained ({goal.Message})");
            goal.TargetBox.Text = "5:40";
            goal.NameBox.Text = "Goal";
            Dispatcher.UIThread.RunJobs();
            check(goal.OkButton.IsEnabled && goal.OkButton.Content as string == "Replace times" && goal.Message.Contains("will be replaced"),
                "an existing name replaces that comparison's times (after saying so)");
            goal.NameBox.Text = "Sub 5:40";
            Dispatcher.UIThread.RunJobs();
            goal.Create();
            check(goal.CreatedName == "Sub 5:40" && goalEditor.Working.Segments[^1].Comparisons["Sub 5:40"].RealTime == Sec(340), "goal comparison created");

            // ---- Edit Splits comparison tools: duplicate, copy times, import with name matching; the history button.
            var sw = new SplitsWindow(app) { Width = 1100, Height = 640 };
            sw.Show(owner);
            Dispatcher.UIThread.RunJobs();
            sw.DuplicateComparisonAsync("Goal", "Goal copy").GetAwaiter().GetResult();
            check(sw.Editor.Working.CustomComparisons.Contains("Goal copy") && sw.Editor.Working.Segments[3].Comparisons["Goal copy"].RealTime == Sec(350), "duplicate comparison");
            sw.Editor.CopyComparisonTimes("Personal Best", "Goal copy", TimingMethod.RealTime);
            check(sw.Editor.Working.Segments[3].Comparisons["Goal copy"].RealTime == Sec(336), "copy times into a comparison");
            sw.ImportComparisonAsync(otherFile, "Other PB").GetAwaiter().GetResult();
            check(sw.Editor.Working.Segments[3].Comparisons["Other PB"].RealTime == Sec(220) && sw.Editor.Working.Segments[1].Comparisons.GetValueOrDefault("Other PB").RealTime is null &&
                  sw.Editor.Working.Segments[3].Comparisons["Other PB"].GameTime == Sec(200), "import comparison: matched by name (both timing methods), unmatched left empty");
            Shot(sw, "edit-splits");
            sw.Close();
            h.Close();
            clean.Close();
            goal.Close();

            // ---- Large history: the window opens quickly and draws only visible rows (80 segments × 1,500 attempts).
            var large = LinuxSplit.Timing.Run.Create("Large", "Any%", [.. Enumerable.Range(1, 80).Select(i => $"Segment {i}")]);
            var rng = new Random(7);
            for (int id = 1; id <= 1500; id++)
            {
                int reached = rng.NextDouble() < 0.15 ? 80 : rng.Next(0, 80);
                TimeSpan total = TimeSpan.Zero;
                for (int s = 0; s < reached; s++)
                {
                    var r = TimeSpan.FromMilliseconds(30000 + rng.Next(0, 20000));
                    total += r;
                    large.Segments[s].SegmentHistory[id] = new TimePair(r, r - TimeSpan.FromSeconds(1));
                    if (large.Segments[s].BestSegmentTime.RealTime is not { } b || r < b) large.Segments[s].BestSegmentTime = new TimePair(r, r - TimeSpan.FromSeconds(1));
                }
                large.AttemptHistory.Add(new Attempt(id, reached == 80 ? new TimePair(total, total) : default, DateTimeOffset.UnixEpoch.AddHours(id), DateTimeOffset.UnixEpoch.AddHours(id) + total, null));
            }
            large.AttemptCount = 1500;
            GC.Collect();
            long memoryBefore = GC.GetTotalMemory(true);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var big = new HistoryWindow(app, new RunEditor(large)) { Width = 1100, Height = 720 };
            big.Show(owner);
            Dispatcher.UIThread.RunJobs();
            double openMs = watch.Elapsed.TotalMilliseconds;
            watch.Restart();
            big.SearchBox.Text = "reset";
            big.FilterAttempts();
            double searchMs = watch.Elapsed.TotalMilliseconds;
            watch.Restart();
            big.AttemptsTable.SelectItems(Enumerable.Range(0, 100));
            big.DeleteAttemptsAsync(confirm: false).GetAwaiter().GetResult();
            Dispatcher.UIThread.RunJobs();
            double deleteMs = watch.Elapsed.TotalMilliseconds;
            long memory = GC.GetTotalMemory(false) - memoryBefore;
            Console.WriteLine($"  perf: Run History 80×1500: open {openMs:0} ms, search {searchMs:0} ms, delete 100 attempts {deleteMs:0} ms, {memory / 1048576.0:0.0} MiB; drawn rows {big.AttemptsTable.DrawnRows}");
            check(openMs < 3000 && searchMs < 500 && deleteMs < 3000 && big.AttemptsTable.DrawnRows < 60, $"large history stays responsive (open {openMs:0} ms, search {searchMs:0} ms, delete {deleteMs:0} ms)");
            big.Close();

            // ---- Settings section
            var settings = new SettingsWindow(app, "Comparisons & saving") { Width = 900, Height = 640 };
            settings.Show(owner);
            Dispatcher.UIThread.RunJobs();
            Shot(settings, "settings");
            settings.Close();
            check(File.ReadAllText(splitsFile).Contains("History Test Game"), "user-facing files stay in the test folder");
        }
        finally
        {
            Dialogs.AutoAnswer = null;
            owner?.Close();
            app.Dispose();
        }
    }
}
