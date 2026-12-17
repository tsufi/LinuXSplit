using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using LinuxSplit.Configuration;
using LinuxSplit.Layout;
using LinuxSplit.Timing;

namespace LinuxSplit.Desktop;

/// <summary>
/// UI-18 (wide tables scroll sideways and columns resize, at minimum window sizes), UI-19 (comparison menu ids are
/// unique and stable for names differing only by punctuation, case or Unicode; rename, delete and recreate) and UI-20
/// (splits metadata editing with unknown data preserved). Isolated data only.
/// </summary>
public static partial class DesktopSelfTest
{
    /// <summary>Closes a window that may ask before discarding edits, answering yes (the test equivalent of "Discard").</summary>
    private static void CloseDiscarding(Window w)
    {
        var previous = Dialogs.AutoAnswer;
        Dialogs.AutoAnswer = (_, _) => true;
        try
        {
            w.Close();
            Dispatcher.UIThread.RunJobs();
        }
        finally { Dialogs.AutoAnswer = previous; }
    }

    private static void TableFixes(string root, Action<bool, string> check, string[] args)
    {
        string dir = Path.Combine(root, "table-fixes");
        string splitsFile = Path.Combine(dir, "files", "Table Test.lss");
        Directory.CreateDirectory(Path.GetDirectoryName(splitsFile)!);
        var fixture = EditSplitsFixture();
        fixture.MetadataXml = "<Metadata keep=\"1\"><Run id=\"\" /><Platform usesEmulator=\"False\">PC</Platform><Region /><Variables><Variable name=\"Camera\" hint=\"h\">FP</Variable></Variables><Future><X /></Future></Metadata>";
        // Names that collided under the old id scheme (letters and digits only, lower case).
        string[] similar = ["Goal!", "goal", "GOAL", "Go al", "Goal 1", "Goal1", "Goal_1", "Goal-1", "Gö al", "Gøal", "ゴール", "Goal 🏁", "_47oal"];
        foreach (var name in similar)
        {
            fixture.CustomComparisons.Add(name);
            foreach (var s in fixture.Segments) s.Comparisons[name] = s.PersonalBestSplitTime;
        }
        LssFile.Save(fixture, splitsFile);
        string? shotBase = args is ["--screenshot", var png] ? Path.ChangeExtension(png, null) + "-tables" : null;
        void Shot(Window w, string name)
        {
            if (shotBase is null) return;
            Dispatcher.UIThread.RunJobs();
            using var file = File.Create($"{shotBase}-{name}.png");
            w.CaptureRenderedFrame()?.Save(file, new PngBitmapEncoderOptions());
        }

        using var app = new AppController(new ConfigStore(Path.Combine(dir, "config")));
        check(app.OpenSplits(splitsFile).Error is null, "table fixture opens");
        var owner = new MainWindow(app);
        owner.Show();
        Dispatcher.UIThread.RunJobs();
        var previousAnswer = Dialogs.AutoAnswer;
        Dialogs.AutoAnswer = (_, _) => true;
        try
        {
            // ---- UI-19: ids
            string[] all = ["Goal", .. similar, TimerEngine.PersonalBestComparison, ComparisonNames.BestSegments, ComparisonNames.AverageSegments, ComparisonNames.None];
            var ids = all.Select(TimerMenu.ComparisonId).ToList();
            check(ids.Distinct().Count() == ids.Count, "UI-19: every comparison name gets its own menu id (" +
                  string.Join(", ", ids.GroupBy(i => i).Where(g => g.Count() > 1).Select(g => g.Key)) + ")");
            check(TimerMenu.ComparisonId("Goal!") == TimerMenu.ComparisonId("Goal!") && TimerMenu.ComparisonId(TimerEngine.PersonalBestComparison) == "timing.comparison.personalbest" &&
                  TimerMenu.ComparisonId(ComparisonNames.BestSegments) == "timing.comparison.bestsegments", "UI-19: ids are stable; built-in ids unchanged");
            check(ids.All(i => i.All(c => c is '.' or '_' || char.IsAsciiLetterOrDigit(c))), "UI-19: ids are plain ASCII");

            var tm = owner.TimerMenu;
            owner.ContextMenu!.Open(owner);
            Dispatcher.UIThread.RunJobs();
            var shown = tm.ComparisonItems.Select(c => c.Comparison).ToList();
            check(similar.All(shown.Contains) && tm.ComparisonItems.Select(c => c.Item.Name).Distinct().Count() == tm.ComparisonItems.Count,
                  $"UI-19: the menu lists every similar name with a unique id ({tm.ComparisonItems.Count} items)");
            var goalBang = tm.Items[TimerMenu.ComparisonId("Goal!")];
            goalBang.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            check(app.Engine.Comparison == "Goal!", $"UI-19: choosing \"Goal!\" selects it, not a similar name ({app.Engine.Comparison})");
            tm.Items[TimerMenu.ComparisonId("goal")].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            check(app.Engine.Comparison == "goal" && tm.Items[TimerMenu.ComparisonId("goal")].IsChecked && !tm.Items[TimerMenu.ComparisonId("Goal!")].IsChecked &&
                  !tm.Items[TimerMenu.ComparisonId("GOAL")].IsChecked, "UI-19: only the chosen case variant is checked");
            owner.ContextMenu.Close();

            // Rename, delete and recreate through Edit Splits; the menu follows.
            var editor = new RunEditor(app.Engine.Run);
            check(editor.RenameComparison("Goal!", "Goal?") is null && editor.RemoveComparison("ゴール") is null && editor.AddComparison("ゴール", copyPersonalBest: true) is null &&
                  editor.RemoveComparison("Gö al") is null, "UI-19: rename, delete and recreate in the editor");
            check(app.ApplyEditedRun(editor.Build(), editor.TimingChanged) is null, "UI-19: edited comparisons applied");
            owner.ContextMenu.Open(owner);
            Dispatcher.UIThread.RunJobs();
            check(tm.Items.ContainsKey(TimerMenu.ComparisonId("Goal?")) && !tm.Items.ContainsKey(TimerMenu.ComparisonId("Goal!")) &&
                  tm.Items.ContainsKey(TimerMenu.ComparisonId("ゴール")) && !tm.Items.ContainsKey(TimerMenu.ComparisonId("Gö al")) &&
                  tm.ComparisonItems.Select(c => c.Item.Name).Distinct().Count() == tm.ComparisonItems.Count &&
                  tm.ComparisonItems.All(c => tm.Items[TimerMenu.ComparisonId(c.Comparison)] == c.Item), "UI-19: menu ids follow rename, delete and recreate");
            owner.ContextMenu.Close();

            // ---- UI-18: Edit Splits at its minimum size with many comparison columns scrolls sideways.
            var w = new SplitsWindow(app) { Width = 760, Height = 480 };
            w.Show(owner);
            Dispatcher.UIThread.RunJobs();
            var t = w.Table;
            check(t.ExtentWidth > t.ViewportWidth + 100, $"UI-18: Edit Splits columns are wider than the minimum window ({t.ExtentWidth:0} > {t.ViewportWidth:0})");
            int last = w.Editor.Columns.Count - 1;
            t.Select(1, last);
            Dispatcher.UIThread.RunJobs();
            check(t.HorizontalOffset > 0 && t.HorizontalOffset + t.ViewportWidth >= SplitsTable.HandleWidth + SplitsTable.IconWidth + t.ColumnWidths.Sum() - 1,
                  $"UI-18: selecting the last column scrolls it into view ({t.HorizontalOffset:0})");
            Shot(w, "edit-splits-scrolled");
            t.Select(1, 0);
            Dispatcher.UIThread.RunJobs();
            check(t.HorizontalOffset < 1, "UI-18: selecting the first column scrolls back");
            double before = t.ColumnWidths[2];
            t.ResizeColumn(2, before + 60);
            check(Math.Abs(t.ColumnWidths[2] - before - 60) < 0.5, "UI-18: Edit Splits columns resize");
            t.ResizeColumn(2, 1);
            check(t.ColumnWidths[2] >= SplitsTable.MinColumnWidth, "UI-18: columns keep a minimum width");

            // ---- UI-20: metadata
            var dialogTask = w.ShowMetadataAsync();
            Dispatcher.UIThread.RunJobs();
            var md = w.MetadataDialog;
            check(md is not null && md.PlatformBox.Text == "PC" && md.Variables.Count == 1 && md.Variables.Values[0] == new MetadataVariable("Camera", "FP"),
                  "UI-20: the metadata dialog shows the current values");
            if (md is not null)
            {
                Shot(md, "metadata");
                md.Variables.Add("Camera", "dup");
                check(!md.Confirm() && md.IsVisible, "UI-20: duplicate variable names are refused (dialog stays open)");
                md.Variables.RemoveAt(1);
                md.PlatformBox.Text = "PlayStation 2";
                md.RegionBox.Text = "PAL / Europe";
                md.Variables.Add("Difficulty", "Hard");
                md.CustomVariables.Add("Route", "Glitchless");
                check(md.Confirm(), "UI-20: valid metadata accepted");
                Dispatcher.UIThread.RunJobs();
                check(dialogTask.IsCompleted, "UI-20: dialog closed");
                var values = w.Editor.Metadata;
                check(values.Platform == "PlayStation 2" && values.Region == "PAL / Europe" && values.Variables.Count == 2 && values.CustomVariables.Count == 1 &&
                      w.Editor.IsDirty && w.Editor.CanUndo, "UI-20: metadata edit reaches the editor");
                var xml = System.Xml.Linq.XElement.Parse(w.Editor.Working.MetadataXml!);
                check((string?)xml.Attribute("keep") == "1" && xml.Element("Future")?.Element("X") is not null &&
                      (string?)xml.Element("Variables")!.Elements().First().Attribute("hint") == "h", "UI-20: unknown metadata preserved");
                check(Pump(w.SaveAsync()) && !w.IsVisible, "UI-20: metadata applied and saved");
                var saved = LssFile.Load(splitsFile).Run;
                check(saved?.MetadataXml?.Contains("PlayStation 2") == true && saved.MetadataXml.Contains("<Future>") &&
                      saved.CustomComparisons.Contains("Goal?") && saved.Segments.Count == fixture.Segments.Count, "UI-20: the splits file keeps the metadata and everything else");
                check(app.Engine.Snapshot().Run.Platform == "PlayStation 2" && app.Engine.Snapshot().Run.Variables!.Contains("Difficulty=Hard"),
                      "UI-20: text components see the new metadata");
            }
            w.Close();

            // ---- UI-18: Run History at its minimum size; the generic table scrolls and resizes.
            var h = new HistoryWindow(app, new RunEditor(app.Engine.Run)) { Width = 640, Height = 420 };
            h.Show(owner);
            h.Width = h.MinWidth;
            h.Height = h.MinHeight;
            Dispatcher.UIThread.RunJobs();
            var table = h.AttemptsTable;
            for (int c = 0; c < table.Columns.Count; c++) table.SetColumnWidth(c, table.ColumnWidth(c) + 40);
            Dispatcher.UIThread.RunJobs();
            check(table.ScrollsHorizontally && table.ContentWidth > table.Bounds.Width, $"UI-18: Run History columns wider than the window scroll ({table.ContentWidth:0} > {table.Bounds.Width:0})");
            table.Focus();
            var right = new KeyEventArgs { Key = Key.Right, RoutedEvent = InputElement.KeyDownEvent };
            table.RaiseEvent(right);
            double x1 = table.HorizontalOffset;
            table.RaiseEvent(new KeyEventArgs { Key = Key.Right, KeyModifiers = KeyModifiers.Control, RoutedEvent = InputElement.KeyDownEvent });
            check(x1 > 0 && table.HorizontalOffset > x1, $"UI-18: Right and Ctrl+Right scroll sideways ({x1:0}, {table.HorizontalOffset:0})");
            table.HorizontalOffset = 1e9;
            check(Math.Abs(table.HorizontalOffset + (table.Bounds.Width - VirtualTable.BarSize) - table.ContentWidth) < 1, "UI-18: scrolling stops at the last column");
            Shot(h, "history-scrolled");
            table.SetColumnWidth(0, 5);
            check(table.ColumnWidth(0) == VirtualTable.MinColumnWidth, "UI-18: table columns keep a minimum width");
            for (int c = 0; c < table.Columns.Count; c++) table.SetColumnWidth(c, 40);
            Dispatcher.UIThread.RunJobs();
            check(!table.ScrollsHorizontally && table.HorizontalOffset == 0, "UI-18: narrow columns hide the horizontal bar");
            h.Close();

            // ---- PERF: the Layout Editor preview is change-driven (no redraws while static; once per edit; every tick while running).
            var le = new LayoutEditorWindow(app);
            le.Show();
            Dispatcher.UIThread.RunJobs();
            check(app.Engine.Phase == RunPhase.NotRunning, "preview test starts with a stopped timer");
            le.PreviewFrame();
            int refreshes = le.PreviewRefreshes;
            for (int i = 0; i < 5; i++) le.PreviewFrame();
            check(le.PreviewRefreshes == refreshes, $"layout editor: a static preview is not redrawn ({le.PreviewRefreshes - refreshes} refreshes)");
            le.SetDirection(LayoutDirection.Horizontal);
            le.PreviewFrame();
            le.PreviewFrame();
            check(le.PreviewRefreshes == refreshes + 1, $"layout editor: an edit redraws the preview once ({le.PreviewRefreshes - refreshes})");
            app.Engine.Execute(TimerCommand.Start);
            for (int i = 0; i < 3; i++) le.PreviewFrame();
            check(le.PreviewRefreshes == refreshes + 4, $"layout editor: a running timer redraws every tick ({le.PreviewRefreshes - refreshes - 1})");
            app.Engine.Execute(TimerCommand.ResetWithoutSaving);
            le.WindowState = WindowState.Minimized;
            app.Engine.Execute(TimerCommand.Start);
            int minimised = le.PreviewRefreshes;
            for (int i = 0; i < 3; i++) le.PreviewFrame();
            check(le.PreviewRefreshes == minimised, "layout editor: a minimised preview is not redrawn");
            app.Engine.Execute(TimerCommand.ResetWithoutSaving);
            CloseDiscarding(le);
            Dispatcher.UIThread.RunJobs();
        }
        finally
        {
            Dialogs.AutoAnswer = previousAnswer;
            owner.Close();
        }
    }
}
