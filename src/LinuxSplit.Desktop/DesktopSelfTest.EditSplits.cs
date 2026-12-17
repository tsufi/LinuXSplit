using Avalonia;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using LinuxSplit.Configuration;
using LinuxSplit.Layout;
using LinuxSplit.Timing;

namespace LinuxSplit.Desktop;

/// <summary>
/// Edit Splits: the table (columns, missing vs zero, colours), keyboard navigation and editing, validation, copy/paste,
/// moving (keys and drop), insert/remove, comparisons, resets with confirmation, timing method, icons, the running-run
/// lock, Apply (with backup), Save (with backup of the file), Cancel, and unchanged round trips. Isolated data only.
/// </summary>
public static partial class DesktopSelfTest
{
    private static TimeSpan Sec(double s) => TimeSpan.FromTicks((long)Math.Round(s * TimeSpan.TicksPerSecond));

    /// <summary>A synthetic run: a subsplit section, both timing methods, a missing game time, history, a comparison and metadata.</summary>
    internal static LinuxSplit.Timing.Run EditSplitsFixture()
    {
        var run = LinuxSplit.Timing.Run.Create("Editor Test Game", "Any%", "-Intro A", "{Act 1}Intro B", "Boss", "End");
        run.Offset = Sec(-1.5);
        run.AttemptCount = 5;
        run.MetadataXml = "<Metadata><Run id=\"\" /><Platform usesEmulator=\"False\">PC</Platform><Region /><Variables /></Metadata>";
        run.UnknownXml.Add("<FutureElement keep=\"yes\">kept</FutureElement>");
        run.CustomComparisons.Add("Goal");
        double[] pbReal = [60, 150, 240, 360.0000001];
        double?[] pbGame = [55, 140, null, 340];
        double[] goldReal = [55, 80, 85, 110];
        double?[] goldGame = [50, 80, null, null];
        double[] goal = [60, 120, 210, 330];
        for (int i = 0; i < 4; i++)
        {
            var s = run.Segments[i];
            s.PersonalBestSplitTime = new TimePair(Sec(pbReal[i]), pbGame[i] is { } g ? Sec(g) : null);
            s.BestSegmentTime = new TimePair(Sec(goldReal[i]), goldGame[i] is { } gg ? Sec(gg) : null);
            s.Comparisons["Goal"] = new TimePair(Sec(goal[i]), null);
            s.SegmentHistory[1] = new TimePair(Sec(goldReal[i] + 5), null);
        }
        run.AttemptHistory.Add(new Attempt(1, new TimePair(Sec(380), null), new DateTimeOffset(2026, 3, 1, 10, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 3, 1, 10, 7, 0, TimeSpan.Zero), null));
        return run;
    }

    private static void EditSplits(string root, Action<bool, string> check, string[] args)
    {
        string dir = Path.Combine(root, "edit-splits");
        string splitsFile = Path.Combine(dir, "files", "Editor Test.lss");
        Directory.CreateDirectory(Path.GetDirectoryName(splitsFile)!);
        LssFile.Save(EditSplitsFixture(), splitsFile);
        string originalText = File.ReadAllText(splitsFile);
        using var app = new AppController(new ConfigStore(Path.Combine(dir, "config")));
        check(app.OpenSplits(splitsFile).Error is null, "fixture splits open");
        var owner = new MainWindow(app);
        owner.Show();
        string? shotBase = args is ["--screenshot", var png] ? Path.ChangeExtension(png, null) + "-edit-splits" : null;
        void Shot(Avalonia.Controls.Window w, string name)
        {
            if (shotBase is null) return;
            Dispatcher.UIThread.RunJobs();
            using var file = File.Create($"{shotBase}-{name}.png");
            w.CaptureRenderedFrame()?.Save(file, new PngBitmapEncoderOptions());
        }
        try
        {
            Dialogs.AutoAnswer = (_, _) => true;

            // ---- Table contents
            var w = new SplitsWindow(app) { Width = 1100, Height = 640 };
            w.Show(owner);
            Dispatcher.UIThread.RunJobs();
            var t = w.Table;
            var e = w.Editor;
            check(e.Columns.Count == 6 && t.CellText(0, 0) == "Act 1" && t.CellText(0, 1) == "Intro A" && t.CellText(2, 0) == "" && t.CellText(3, 1) == "End",
                "table shows groups and display names");
            check(t.CellText(1, 2) == "2:30.000" && t.CellText(1, 3) == "1:30.000" && t.CellText(1, 4) == "1:20.000" && t.CellText(3, 5) == "5:30.000",
                "PB split (cumulative), PB segment (duration), gold and comparison cells");
            check(w.GameBox.Text == "Editor Test Game" && w.OffsetBox.Text == "-0:01.500" && w.AttemptsBox.Text == "5" && !w.ApplyButton.IsEnabled && w.SaveButton.IsEnabled,
                "run details; Apply only after a change");
            Shot(w, "table");

            // ---- Timing method: game time is shown and edited separately; missing stays missing.
            w.SetMethod(TimingMethod.GameTime);
            check(t.CellText(2, 2) == "—" && t.CellText(1, 2) == "2:20.000" && t.CellText(3, 4) == "—", "Game Time columns; missing times shown as —");
            t.Select(2, 2);
            t.BeginEdit(null);
            t.EditBox!.Text = "3:50";
            check(t.Commit() && e.Get(2, EditorColumn.SplitTime) == Sec(230) && e.Get(2, EditorColumn.BestSegment) == Sec(90),
                "editing a game-time split fills the missing gold from the PB segment");
            Shot(w, "game-time");
            w.SetMethod(TimingMethod.RealTime);
            check(t.CellText(2, 2) == "4:00.000" && e.Get(2, EditorColumn.BestSegment) == Sec(85), "real time untouched");
            e.Undo();

            // ---- Keyboard navigation and selection
            t.Select(0, 2);
            t.HandleKey(Key.Down, KeyModifiers.None);
            t.HandleKey(Key.Right, KeyModifiers.None);
            check(t.CursorRow == 1 && t.CursorColumn == 3, "arrow keys move the cursor");
            t.HandleKey(Key.Down, KeyModifiers.Shift);
            t.HandleKey(Key.Right, KeyModifiers.Shift);
            check(t.SelectedRows.SequenceEqual([1, 2]) && t.ColumnRange == (3, 4), "Shift+arrows extend the selection");
            t.HandleKey(Key.Tab, KeyModifiers.None);
            check(t.CursorRow == 2 && t.CursorColumn == 5 && t.SelectedRows.Count == 1, "Tab moves to the next cell");
            t.HandleKey(Key.Tab, KeyModifiers.None);
            check(t.CursorRow == 3 && t.CursorColumn == 0, "Tab wraps to the next row");
            t.HandleKey(Key.Home, KeyModifiers.Control);
            check(t.CursorRow == 0 && t.CursorColumn == 0, "Ctrl+Home");
            t.HandleKey(Key.End, KeyModifiers.Control);
            check(t.CursorRow == 3 && t.CursorColumn == 5, "Ctrl+End");
            t.Select(1, 4);
            t.Select(3, 4, toggle: true);
            check(t.SelectedRows.SequenceEqual([1, 3]), "Ctrl+click adds rows");
            t.HandleKey(Key.A, KeyModifiers.Control);
            check(t.SelectedRows.Count == 4 && t.ColumnRange == (0, 5), "Ctrl+A selects everything");

            // ---- In-place editing: typing, Enter, Escape, invalid input
            t.Select(0, 2);
            t.RaiseEvent(new TextInputEventArgs { RoutedEvent = InputElement.TextInputEvent, Text = "5" });
            check(t.IsEditing && t.EditBox!.Text == "5", "typing starts editing with the typed text");
            t.EditBox!.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            check(!t.IsEditing && e.Get(0, EditorColumn.SplitTime) == Sec(60) && !e.IsDirty, "Escape cancels the edit");
            t.HandleKey(Key.F2, KeyModifiers.None);
            Dispatcher.UIThread.RunJobs();
            check(t.IsEditing && t.EditBox!.Text == "1:00.000" && t.EditBox.IsFocused && t.EditBox.SelectedText == "1:00.000", "F2 edits the exact value (focused, selected)");
            t.EditBox!.Text = "0:58";
            t.EditBox!.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            check(!t.IsEditing && e.Get(0, EditorColumn.SplitTime) == Sec(58) && t.CursorRow == 1 && t.CellText(0, 2) == "0:58.000" && e.IsDirty &&
                  w.ApplyButton.IsEnabled && w.Title!.EndsWith('•'), "Enter commits and moves down; the window shows unapplied changes");
            t.Select(0, 4);
            t.BeginEdit(null);
            t.EditBox!.Text = "1:7x";
            check(!t.Commit() && t.IsEditing && w.StatusIsError && w.StatusText.Contains("h:mm"), $"invalid time keeps the editor open with the format hint ({w.StatusText})");
            Shot(w, "invalid");
            t.CancelEdit();
            t.Select(2, 2);
            t.BeginEdit(null);
            t.EditBox!.Text = "0:30";
            check(!t.Commit() && w.StatusText.Contains("previous split") && e.Get(2, EditorColumn.SplitTime) == Sec(240), "an earlier PB split than the previous one is refused");
            t.CancelEdit();
            t.Select(1, 1);
            t.BeginEdit(null);
            t.EditBox!.Text = "Intro B (renamed)";
            check(t.Commit() && e.Name(1) == "Intro B (renamed)", "names are edited in the table");

            // ---- Delete clears; zero is not missing; undo/redo
            t.Select(0, 4);
            var sobBefore = e.SumOfBest(TimingMethod.RealTime);
            t.HandleKey(Key.Delete, KeyModifiers.None);
            // LiveSplit's Sum of Best then takes that segment from the PB and the history (never smaller than before).
            check(t.CellText(0, 4) == "—" && e.Get(0, EditorColumn.BestSegment) is null && e.SumOfBest(TimingMethod.RealTime) > sobBefore, "Delete clears the time");
            t.BeginEdit(null);
            t.EditBox!.Text = "0";
            check(t.Commit() && t.CellText(0, 4) == "0:00.000" && e.Get(0, EditorColumn.BestSegment) == TimeSpan.Zero, "zero is a time, shown as 0:00.000");
            t.HandleKey(Key.Z, KeyModifiers.Control);
            t.HandleKey(Key.Z, KeyModifiers.Control);
            check(e.Get(0, EditorColumn.BestSegment) == Sec(55) && w.Tools["redo"].IsEnabled, "Ctrl+Z undoes");
            t.HandleKey(Key.Y, KeyModifiers.Control);
            check(e.Get(0, EditorColumn.BestSegment) is null, "Ctrl+Y redoes");
            t.HandleKey(Key.Z, KeyModifiers.Control);

            // ---- Copy and paste (tab-separated, one undo step)
            t.Select(0, 2);
            t.Select(3, 2, extend: true);
            Pump(w.RunCommandAsync("copy"));
            t.Select(0, 5);
            Pump(w.RunCommandAsync("paste"));
            check(Enumerable.Range(0, 4).All(r => e.Get(r, EditorColumn.For("Goal")) == e.Get(r, EditorColumn.SplitTime)), "copy PB splits, paste into a comparison");
            e.Undo();
            check(e.Get(0, EditorColumn.For("Goal")) == Sec(60) && e.Get(1, EditorColumn.For("Goal")) == Sec(120), "the paste undoes in one step");
            t.Select(0, 3);
            Pump(w.RunCommandAsync("copy"));
            t.Select(0, 5);
            Pump(w.RunCommandAsync("paste"));
            check(e.Get(0, EditorColumn.For("Goal")) == Sec(58) && e.Get(1, EditorColumn.For("Goal")) == Sec(120), "pasting a single value into one cell");
            e.Undo();

            // ---- Moving (Alt+Down, drop), insert, remove
            string first = e.Name(0);
            t.Select(0, 1);
            t.HandleKey(Key.Down, KeyModifiers.Alt);
            check(e.Name(1) == first && t.SelectedRows.SequenceEqual([1]) && e.Get(1, EditorColumn.SegmentTime) == Sec(58), "Alt+Down moves the segment with its own time");
            t.SelectRows([1]);
            t.DropAt(4);
            check(e.Name(3) == first && t.SelectedRows.SequenceEqual([3]) && e.Get(3, EditorColumn.SplitTime)!.Value.Ticks == Sec(360).Ticks + 1,
                "dropping a dragged row moves it; the final time is unchanged");
            e.Undo();
            e.Undo();
            check(e.Name(0) == first, "moves undo");
            t.Select(1, 1);
            Pump(w.RunCommandAsync("insertbelow"));
            check(e.Count == 5 && e.Name(2) == "" && t.IsEditing && t.CursorRow == 2, "Insert adds a segment and edits its name");
            t.EditBox!.Text = "New Segment";
            t.Commit();
            check(e.Name(2) == "New Segment" && e.Get(2, EditorColumn.SplitTime) is null, "the new segment has no times");
            t.SelectRows([2]);
            Pump(w.RunCommandAsync("remove"));
            check(e.Count == 4 && e.Name(2) == "Boss" && e.Get(2, EditorColumn.BestSegment) == Sec(85), "Remove (an empty segment leaves the next gold alone)");
            t.SelectAll();
            check(!w.Tools["remove"].IsEnabled, "removing every segment is not offered");
            Shot(w, "edited");

            // ---- Comparisons
            Pump(w.AddComparisonAsync(copyPersonalBest: true, name: "Race Pace"));
            check(e.CustomComparisons.SequenceEqual(["Goal", "Race Pace"]) && t.CellText(3, 6) == t.CellText(3, 2), "add a comparison from the PB (new column)");
            Pump(w.AddComparisonAsync(copyPersonalBest: false, name: "best segments"));
            check(w.StatusIsError && w.StatusText.Contains("built-in") && e.CustomComparisons.Count == 2, "reserved names refused");
            Pump(w.RenameComparisonAsync("Race Pace", "Target"));
            check(e.CustomComparisons.SequenceEqual(["Goal", "Target"]) && e.Columns[6].Title == "Target", "rename a comparison");
            Dialogs.AutoAnswer = (_, _) => false;
            Pump(w.DeleteComparisonAsync("Target"));
            check(e.CustomComparisons.Count == 2, "delete asks first (declined)");
            Dialogs.AutoAnswer = (_, _) => true;
            Pump(w.DeleteComparisonAsync("Target"));
            check(e.CustomComparisons.SequenceEqual(["Goal"]) && e.Columns.Count == 6, "delete a comparison");

            // ---- Resets ask first
            var asked = new List<string>();
            Dialogs.AutoAnswer = (title, _) => { asked.Add(title); return false; };
            foreach (string id in SplitsWindow.Resets.Keys) Pump(w.ResetAsync(id));
            check(asked.Count == SplitsWindow.Resets.Count && e.Get(0, EditorColumn.SplitTime) == Sec(58) && e.Working.AttemptHistory.Count == 1,
                "every reset asks for confirmation; declining changes nothing");
            Dialogs.AutoAnswer = (_, _) => true;
            Pump(w.ResetAsync("golds"));
            check(e.Working.Segments.All(x => x.BestSegmentTime == default) && t.CellText(0, 4) == "—", "reset best segments after confirming");
            e.Undo();
            Pump(w.ResetAsync("all"));
            check(e.Working.Segments.All(s => s.PersonalBestSplitTime == TimePair.Empty) && e.Working.AttemptCount == 0 && e.Count == 4 &&
                  e.CustomComparisons.SequenceEqual(["Goal"]), "reset all timing keeps the structure");
            e.Undo();

            // ---- Icons (a generated image; large images are scaled down)
            string image = Path.Combine(dir, "icon.png");
            using (var bmp = new WriteableBitmap(new PixelSize(300, 200), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul))
            {
                using (var fb = bmp.Lock())
                    System.Runtime.InteropServices.Marshal.Copy(Enumerable.Repeat(unchecked((int)0xFFFF2A3D), 300 * 200).ToArray(), 0, fb.Address, 300 * 200);
                bmp.Save(image, new PngBitmapEncoderOptions());
            }
            check(w.SetIconFromFile(image, [1, 2]) is null && e.Icon(1) is { } icon && e.Icon(2) == icon &&
                  LslFile.ExtractImage(icon) is { Extension: ".png" } extracted && new Bitmap(new MemoryStream(extracted.Data)).PixelSize == new PixelSize(128, 85),
                "choose an icon for two segments (scaled to 128 px, LiveSplit icon format)");
            check(w.SetIconFromFile(image, null) is null && e.Working.GameIcon is not null, "game icon");
            File.WriteAllText(Path.Combine(dir, "not-an-image.png"), "hello");
            check(w.SetIconFromFile(Path.Combine(dir, "not-an-image.png"), [0]) is { } iconError && iconError.Contains("not an image") && e.Icon(0) is null,
                "a non-image is refused");
            Shot(w, "icons");

            // ---- Running lock
            app.Execute(TimerCommand.Start);
            Dispatcher.UIThread.RunJobs();
            check(w.LockBanner.IsVisible && !w.ApplyButton.IsEnabled && !w.SaveButton.IsEnabled, "a running timer locks Apply and Save");
            Shot(w, "locked");
            check(!Pump(w.ApplyAsync()) && w.StatusText.Contains("running") && app.Engine.Run.Segments[1].Name == "{Act 1}Intro B", "Apply refused while running");
            check(app.ApplyEditedRun(e.Build(), true) is { } refused && refused.Contains("running"), "the controller refuses too");
            app.Execute(TimerCommand.Reset);
            Dispatcher.UIThread.RunJobs();
            check(!w.LockBanner.IsVisible && w.ApplyButton.IsEnabled, "reset unlocks");

            // ---- Apply: replaces the run; backs up the previous one; asks when the timer's splits changed meanwhile.
            var answers = new List<string>();
            Dialogs.AutoAnswer = (title, _) => { answers.Add(title); return true; };
            string backups = app.Store.SplitsBackupsDir;
            int backupsBefore = Directory.Exists(backups) ? Directory.GetFiles(backups).Length : 0;
            check(Pump(w.ApplyAsync()) && answers.Contains("The timer's splits changed"), "Apply notices the attempt recorded meanwhile and asks");
            var applied = app.Engine.Run;
            check(applied.Segments[0].PersonalBestSplitTime.RealTime == Sec(58) && applied.Segments[1].Name == "{Act 1}Intro B (renamed)" &&
                  applied.Segments[1].Icon is not null && applied.GameIcon is not null && !e.IsDirty && !w.ApplyButton.IsEnabled && app.UnsavedChanges,
                "Apply hands the edited run to the timer");
            var backupFiles = Directory.GetFiles(backups, "*before-edit*.lss");
            check(backupFiles.Length == backupsBefore + 1 && LssFile.Load(backupFiles[0]).Run.Segments[0].PersonalBestSplitTime.RealTime == Sec(60),
                "the previous run was backed up before applying");
            check(File.ReadAllText(splitsFile) == originalText, "Apply does not write the splits file");
            check(app.Engine.Snapshot().SumOfBestMs == e.SumOfBest(TimingMethod.RealTime)?.TotalMilliseconds, "the timer's Sum of Best is recalculated");

            // ---- Save: writes the file (backing up the old one) and closes.
            t.Select(3, 1);
            t.BeginEdit(null);
            t.EditBox!.Text = "Credits";
            t.Commit();
            check(Pump(w.SaveAsync()) && !w.IsVisible, "Save applies, writes and closes");
            var (saved, _) = LssFile.Load(splitsFile);
            check(LssFile.Fingerprint(saved) == LssFile.Fingerprint(app.Engine.Run) && saved.Segments[3].Name == "Credits" &&
                  saved.UnknownXml.SequenceEqual(["<FutureElement keep=\"yes\">kept</FutureElement>"]) && saved.MetadataXml!.Contains("PC") &&
                  saved.Segments[3].PersonalBestSplitTime.RealTime!.Value.Ticks == Sec(360).Ticks + 1, "the saved file has the edits and keeps precision and unknown data");
            check(Directory.GetFiles(backups, "Editor Test@*.lss").Length == 1, "the overwritten splits file was backed up");

            // ---- Cancel: asks when there are changes; declining keeps the window; discarding leaves the timer unchanged.
            string before = LssFile.Fingerprint(app.Engine.Run);
            var c = new SplitsWindow(app);
            c.Show(owner);
            Dispatcher.UIThread.RunJobs();
            c.Editor.SetCell(0, EditorColumn.BestSegment, Sec(1));
            Dialogs.AutoAnswer = (_, _) => false;
            c.Close();
            Dispatcher.UIThread.RunJobs();
            check(c.IsVisible, "Cancel with changes asks (declined: still open)");
            Dialogs.AutoAnswer = (_, _) => true;
            c.Close();
            Dispatcher.UIThread.RunJobs();
            check(!c.IsVisible && LssFile.Fingerprint(app.Engine.Run) == before, "discarding leaves the timer's splits unchanged");

            // ---- Unchanged save is lossless.
            var u = new SplitsWindow(app);
            u.Show(owner);
            Dispatcher.UIThread.RunJobs();
            string fileBefore = LssFile.Fingerprint(LssFile.Load(splitsFile).Run);
            check(Pump(u.SaveAsync()) && LssFile.Fingerprint(LssFile.Load(splitsFile).Run) == fileBefore, "saving without edits keeps the file's data");

            // ---- Old-run safety: nothing outside the test folder was touched; window opens fast for a large run.
            var big = LinuxSplit.Timing.Run.Create("Big", "Any%", [.. Enumerable.Range(1, 120).Select(i => $"Segment {i}")]);
            for (int i = 0; i < big.Segments.Count; i++) big.Segments[i].PersonalBestSplitTime = new TimePair(Sec(30 * (i + 1)), null);
            app.Engine.ReplaceRun(big);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var b = new SplitsWindow(app);
            b.Show(owner);
            Dispatcher.UIThread.RunJobs();
            b.Table.Select(60, 2);
            b.Table.BeginEdit(null);
            b.Table.EditBox!.Text = "30:05";
            b.Table.Commit();
            Dispatcher.UIThread.RunJobs();
            sw.Stop();
            check(b.Editor.Get(60, EditorColumn.SplitTime) == Sec(1805) && sw.Elapsed < TimeSpan.FromSeconds(5), $"120 segments: open and edit in {sw.ElapsedMilliseconds} ms");
            b.Editor.Undo();
            b.Close();
        }
        finally
        {
            Dialogs.AutoAnswer = (_, _) => true;
            owner.Close();
            Dispatcher.UIThread.RunJobs();
            Dialogs.AutoAnswer = null;
        }
    }
}
