using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.LogicalTree;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using LinuxSplit.Configuration;
using LinuxSplit.Layout;
using LinuxSplit.Timing;

namespace LinuxSplit.Desktop;

/// <summary>
/// Layout Editor (Stage C): simulated preview states that never touch the real timer or splits, hide/show, undo/redo,
/// add from the catalogue, copy/paste/reset settings, reset layout, zoom, Apply (with backup), Cancel with the
/// unsaved-changes question, Save &amp; close. Isolated data only.
/// </summary>
public static partial class DesktopSelfTest
{
    private static void LayoutEditorStageC(string root, Action<bool, string> check, string[] args)
    {
        string dir = Path.Combine(root, "layout-editor");
        string splitsFile = Path.Combine(dir, "files", "Preview.lss");
        Directory.CreateDirectory(Path.GetDirectoryName(splitsFile)!);
        var run = ComparisonsFixture();
        LssFile.Save(run, splitsFile);
        string? shotBase = args is ["--screenshot", var png] ? Path.ChangeExtension(png, null) + "-layout-editor" : null;
        void Shot(Window w, string name)
        {
            if (shotBase is null) return;
            Dispatcher.UIThread.RunJobs();
            using var file = File.Create($"{shotBase}-{name}.png");
            w.CaptureRenderedFrame()?.Save(file, new PngBitmapEncoderOptions());
        }

        using var app = new AppController(new ConfigStore(Path.Combine(dir, "config")));
        check(app.OpenSplits(splitsFile).Error is null, "layout editor fixture opens");
        var owner = new MainWindow(app);
        owner.Show();
        Dispatcher.UIThread.RunJobs();
        var previousAnswer = Dialogs.AutoAnswer;
        try
        {
            var runBefore = LssFile.Hash(app.Engine.Run);
            long versionBefore = app.Engine.StateVersion;
            string recovery = app.Store.RecoveryPath;
            DateTime? recoveryTime = File.Exists(recovery) ? File.GetLastWriteTimeUtc(recovery) : null;
            var editor = new LayoutEditorWindow(app);
            editor.Show();
            Dispatcher.UIThread.RunJobs();
            Shot(editor, "live");

            // ---- Simulated states
            string Timer() => editor.PreviewView.Evaluated.First(e => e.Component is TimerComponent).Rows[0].Cells[^1].Text;
            var seen = new Dictionary<PreviewScenario, string>();
            foreach (var (_, scenario) in LayoutEditorWindow.Scenarios)
            {
                editor.SetScenario(scenario);
                Dispatcher.UIThread.RunJobs();
                seen[scenario] = Timer();
                if (scenario is PreviewScenario.Ahead or PreviewScenario.Gold or PreviewScenario.NewPersonalBest or PreviewScenario.Behind) Shot(editor, scenario.ToString().ToLowerInvariant());
            }
            check(seen[PreviewScenario.Running] != seen[PreviewScenario.NotRunning] && seen[PreviewScenario.Completed] != seen[PreviewScenario.NewPersonalBest],
                  $"simulated states show different timer values ({string.Join(", ", seen.Select(kv => kv.Key + "=" + kv.Value))})");
            editor.SetScenario(PreviewScenario.Gold);
            Dispatcher.UIThread.RunJobs();
            var splitCells = editor.PreviewView.Evaluated.Where(e => e.Component is SplitsComponent).SelectMany(e => e.Rows).SelectMany(r => r.Cells).ToList();
            var goldColor = LayoutColor.Parse(app.Layout.Style.GoldColor, default);
            check(splitCells.Any(c => c.Rainbow || c.Color == goldColor), $"the gold state colours a split with the best-segment colour ({goldColor}; {string.Join(" | ", splitCells.Select(c => c.Text + "=" + c.Color))})");
            check(app.Engine.Phase == RunPhase.NotRunning && app.Engine.StateVersion == versionBefore && LssFile.Hash(app.Engine.Run) == runBefore &&
                  (File.Exists(recovery) ? File.GetLastWriteTimeUtc(recovery) : (DateTime?)null) == recoveryTime,
                  "simulated states do not touch the real timer, splits or recovery file");
            int refreshes = editor.PreviewRefreshes;
            for (int i = 0; i < 4; i++) editor.PreviewFrame();
            check(editor.PreviewRefreshes == refreshes, "a simulated (frozen) state is not redrawn continuously");
            editor.SetScenario(PreviewScenario.Live);
            Dispatcher.UIThread.RunJobs();
            check(Timer() == seen[PreviewScenario.Live] && editor.PreviewView.EngineSource is null, "Live shows the real timer again");

            // ---- Zoom
            editor.ZoomBox.SelectedIndex = Array.IndexOf(LayoutEditorWindow.Zooms, 2.0);
            Dispatcher.UIThread.RunJobs();
            check(Math.Abs(editor.PreviewScale - 2) < 0.001, $"zoom 200% ({editor.PreviewScale})");
            editor.ZoomBox.SelectedIndex = 0;
            Dispatcher.UIThread.RunJobs();
            check(editor.PreviewScale <= 1 && editor.PreviewScale > 0.1, $"fit to the window ({editor.PreviewScale:0.00})");

            // ---- Hide, add, undo/redo
            int count = editor.Working.Components.Count;
            int timerIndex = editor.Working.Components.FindIndex(c => c is TimerComponent);
            editor.SetEnabled(timerIndex, false);
            Dispatcher.UIThread.RunJobs();
            editor.PreviewFrame();
            owner.LayoutViewForTests.Refresh();
            check(!editor.Working.Components[timerIndex].Enabled && editor.PreviewView.Evaluated.All(e => e.Component is not TimerComponent),
                  "hiding a component previews at once in the editor");
            check(app.Layout.Components[timerIndex].Enabled && owner.LayoutViewForTests.Evaluated.Any(e => e.Component is TimerComponent) && !owner.PreviewBannerVisible
                  && !app.LayoutPreviewActive, $"isolated preview (default): the timer window keeps the applied layout and shows no preview banner ({app.Layout.Components[timerIndex].Enabled} {string.Join(",", owner.LayoutViewForTests.Evaluated.Select(e => e.Component.GetType().Name))} {owner.PreviewBannerVisible} {app.LayoutPreviewActive})");
            editor.ComponentList.SelectedIndex = timerIndex;
            editor.AddComponent("delta");
            check(editor.Working.Components.Count == count + 1 && editor.Working.Components[timerIndex + 1] is DeltaComponent, "Add inserts below the selection");
            editor.Undo();
            check(editor.Working.Components.Count == count && !editor.Working.Components[timerIndex].Enabled, "undo removes the added component");
            editor.Undo();
            check(editor.Working.Components[timerIndex].Enabled && !editor.History.CanUndo, "undo shows the hidden component again");
            editor.Redo();
            check(!editor.Working.Components[timerIndex].Enabled && editor.History.CanRedo, "redo");
            editor.SetEnabled(timerIndex, true);

            // ---- Copy / paste / reset settings
            editor.ComponentList.SelectedIndex = timerIndex;
            ((TimerComponent)editor.Working.Components[timerIndex]).Decimals = 3;
            editor.AddComponent("timer");
            int second = timerIndex + 1;
            editor.ComponentList.SelectedIndex = timerIndex;
            editor.CopySettings();
            editor.ComponentList.SelectedIndex = second;
            editor.PasteSettings();
            check(((TimerComponent)editor.Working.Components[second]).Decimals == 3, "paste settings into another timer");
            editor.ResetSettings();
            check(((TimerComponent)editor.Working.Components[second]).Decimals == 2, "reset settings to the defaults");
            int sumOfBest = editor.Working.Components.FindIndex(c => c is SumOfBestComponent);
            editor.ComponentList.SelectedIndex = sumOfBest;
            editor.PasteSettings();
            check(editor.StatusText.Contains("another kind"), "pasting into another kind of component is refused");

            // ---- Apply (backup), cancel with the question, discard restores the applied layout
            int backups = app.Store.ListBackups(app.Layout.Name).Count;
            check(editor.Apply() && !editor.History.IsDirty && app.Store.LoadLayout(app.Layout.Name).Components.Count == count + 1 &&
                  app.Store.ListBackups(app.Layout.Name).Count == backups + 1, "Apply saves with a backup and keeps the editor open");
            editor.SetDirection(LayoutDirection.Horizontal);
            Dialogs.AutoAnswer = (_, _) => false;
            editor.Close();
            Dispatcher.UIThread.RunJobs();
            check(editor.IsVisible && editor.Working.Direction == LayoutDirection.Horizontal && app.Layout.Direction == LayoutDirection.Vertical,
                  "Cancel with unsaved changes asks first (Keep editing); the timer window still has the applied layout");
            Shot(editor, "edited");
            CloseDiscarding(editor);
            check(!editor.IsVisible && app.Layout.Direction == LayoutDirection.Vertical && app.Layout.Components.Count == count + 1,
                  "Discard restores the last applied layout");

            // ---- Reset layout (asks), Save & close
            var e2 = new LayoutEditorWindow(app);
            e2.Show();
            Dispatcher.UIThread.RunJobs();
            Dialogs.AutoAnswer = (_, _) => true;
            e2.Working.Components.Clear();
            e2.SetDirection(LayoutDirection.Vertical); // records the cleared list
            e2.PreviewFrame();
            check(e2.Working.Components.Count == 0 && e2.PreviewView.Evaluated.Count == 0 && app.Layout.Components.Count > 0, "removing every component previews an empty layout in the editor (the timer window keeps its layout)");
            e2.Undo();
            check(app.Layout.Components.Count == count + 1, "undo restores every component");
            Dialogs.AutoAnswer = previousAnswer;
            Dispatcher.UIThread.RunJobs();
            e2.Working.Width = 333;
            e2.SetDirection(LayoutDirection.Vertical);
            check(e2.Apply() && app.Store.LoadLayout(app.Layout.Name).Width == 333, "Save & close saves");
            e2.Close();
            Dispatcher.UIThread.RunJobs();
            check(!e2.IsVisible && app.Layout.Width == 333, "an applied editor closes without asking");
            check(LssFile.Hash(app.Engine.Run) == runBefore && app.Engine.Phase == RunPhase.NotRunning, "the splits were never changed by the editor");

            // ---- Graph component in the preview (Stage D): drawn, geometry reused while the picture is unchanged.
            var e3 = new LayoutEditorWindow(app);
            e3.Show();
            Dispatcher.UIThread.RunJobs();
            e3.ComponentList.SelectedIndex = e3.Working.Components.FindIndex(c => c is TimerComponent);
            e3.AddComponent("graph");
            e3.SetScenario(PreviewScenario.Losing);
            Dispatcher.UIThread.RunJobs();
            var graphRow = e3.PreviewView.Evaluated.FirstOrDefault(c => c.Component is GraphComponent)?.Rows.FirstOrDefault(r => r.Graph is not null);
            check(graphRow?.Graph is { Lines.Count: > 0 } && e3.PreviewView.CaptureRendered(), "the graph is evaluated and drawn in the preview");
            int builds = e3.PreviewView.GraphBuilds;
            for (int i = 0; i < 3; i++) { e3.PreviewView.InvalidateVisual(); Dispatcher.UIThread.RunJobs(); e3.PreviewView.CaptureRendered(); }
            check(e3.PreviewView.GraphBuilds == builds, $"a static graph is not rebuilt on every render ({e3.PreviewView.GraphBuilds - builds} rebuilds)");
            Shot(e3, "graph");
            // The information components added with the graph: each evaluates to one row in the preview.
            string[] infoTypes = ["detailedTimer", "runPrediction", "possibleTimeSave", "totalPossibleTimeSave", "totalPlaytime", "currentComparison", "currentTimingMethod", "blankSpace"];
            foreach (string type in infoTypes) e3.AddComponent(type);
            Dispatcher.UIThread.RunJobs();
            var shown = e3.PreviewView.Evaluated.Select(c => ComponentCatalogue.Of(c.Component)?.Type).ToHashSet();
            check(infoTypes.All(shown.Contains) && e3.PreviewView.CaptureRendered(), $"statistics and information components show in the preview ({string.Join(", ", infoTypes.Where(t => !shown.Contains(t)))})");
            Shot(e3, "statistics");

            // ---- Custom split columns (Stage E): switched on from the legacy columns, a column added with a LiveSplit preset, undone.
            T Find<T>(Func<T, bool> match) where T : Avalonia.LogicalTree.ILogical =>
                e3.PropertiesPanel.GetLogicalDescendants().OfType<T>().First(match);
            void Click(Button b) => b.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            int splitsIndex = e3.Working.Components.FindIndex(c => c is SplitsComponent);
            var splitsWork = (SplitsComponent)e3.Working.Components[splitsIndex];
            e3.ComponentList.SelectedIndex = splitsIndex;
            Dispatcher.UIThread.RunJobs();
            int legacyCells = e3.PreviewView.Evaluated.First(c => c.Component is SplitsComponent).Rows.Max(r => r.Cells.Count);
            Find<CheckBox>(c => c.Content as string == "Custom columns").IsChecked = true;
            Dispatcher.UIThread.RunJobs();
            splitsWork = (SplitsComponent)e3.Working.Components[splitsIndex];
            check(splitsWork.Columns is { Count: > 0 } && e3.PreviewView.Evaluated.First(c => c.Component is SplitsComponent).Rows.Max(r => r.Cells.Count) == legacyCells &&
                  !e3.PropertiesPanel.GetLogicalDescendants().OfType<TextBlock>().Any(t => t.Text == "Show Delta"),
                "custom columns start from the shown columns and replace the legacy switches");
            Click(Find<Button>(b => b.Content as string == "Add column"));
            Dispatcher.UIThread.RunJobs();
            var presets = e3.PropertiesPanel.GetLogicalDescendants().OfType<ComboBox>().Where(c => c.ItemsSource is List<string> l && l.Contains("SegmentDelta")).ToList();
            presets[^1].SelectedItem = "SegmentDelta";
            Dispatcher.UIThread.RunJobs();
            splitsWork = (SplitsComponent)e3.Working.Components[splitsIndex];
            check(splitsWork.Columns![^1] is { UpdateWith: ColumnUpdateWith.SegmentDelta, StartWith: ColumnStartWith.Empty } &&
                  e3.PreviewView.Evaluated.First(c => c.Component is SplitsComponent).Rows.Max(r => r.Cells.Count) == legacyCells + 1,
                "an added column with a LiveSplit preset shows in the preview");
            Shot(e3, "columns");
            e3.Undo();
            Dispatcher.UIThread.RunJobs();
            check(((SplitsComponent)e3.Working.Components[splitsIndex]).Columns![^1].UpdateWith != ColumnUpdateWith.SegmentDelta, "a column preset is one undo step");
            e3.ComponentList.SelectedIndex = -1;
            e3.ComponentList.SelectedIndex = splitsIndex;
            Dispatcher.UIThread.RunJobs();
            Find<CheckBox>(c => c.Content as string == "Custom columns").IsChecked = false;
            Dispatcher.UIThread.RunJobs();
            check(((SplitsComponent)e3.Working.Components[splitsIndex]).Columns is null, "custom columns can be switched off again");

            // ---- Subsplits custom columns (Stage E.2): the same Columns editor, with a custom variable column and two rows.
            e3.ComponentList.SelectedIndex = splitsIndex;
            e3.AddComponent("subsplits");
            Dispatcher.UIThread.RunJobs();
            int subIndex = e3.Working.Components.FindIndex(c => c is SubsplitsComponent);
            e3.ComponentList.SelectedIndex = subIndex;
            Dispatcher.UIThread.RunJobs();
            Find<CheckBox>(c => c.Content as string == "Custom columns").IsChecked = true;
            Dispatcher.UIThread.RunJobs();
            Click(Find<Button>(b => b.Content as string == "Add column"));
            Dispatcher.UIThread.RunJobs();
            presets = e3.PropertiesPanel.GetLogicalDescendants().OfType<ComboBox>().Where(c => c.ItemsSource is List<string> l && l.Contains("CustomVariable")).ToList();
            presets[^1].SelectedItem = "CustomVariable";
            Dispatcher.UIThread.RunJobs();
            var subWork = (SubsplitsComponent)e3.Working.Components[subIndex];
            check(subWork.Columns is { Count: 3 } && subWork.Columns[^1].Variable.Length > 0 &&
                  e3.PropertiesPanel.GetLogicalDescendants().OfType<TextBlock>().Any(t => t.Text == "Variable") &&
                  !e3.PropertiesPanel.GetLogicalDescendants().OfType<TextBlock>().Any(t => t.Text == "Show Delta"),
                "Subsplits: custom columns from the legacy columns, a custom variable column with its name editor");
            Find<CheckBox>(c => c.Content as string == "Two Rows" || (c.Content is null && ToolTip.GetTip(c) as string == "Name on the first row, the columns on a second row")).IsChecked = true;
            Dispatcher.UIThread.RunJobs();
            subWork = (SubsplitsComponent)e3.Working.Components[subIndex];
            check(subWork.TwoRows && e3.PreviewView.CaptureRendered(), "Subsplits two rows in the preview");
            Shot(e3, "subsplits-columns");
            e3.Undo();
            Dispatcher.UIThread.RunJobs();
            check(!((SubsplitsComponent)e3.Working.Components[subIndex]).TwoRows, "Subsplits two rows is one undo step");
            CloseDiscarding(e3);

            // ---- Styling (Stage E.3): outlines, shadows, opacity, borders, gradients, a background image and spacing in the preview.
            string imagePath = Path.Combine(dir, "background.png");
            using (var bitmap = new WriteableBitmap(new PixelSize(64, 32), new Vector(96, 96), Avalonia.Platform.PixelFormat.Bgra8888, Avalonia.Platform.AlphaFormat.Premul))
            {
                using (var pixels = bitmap.Lock())
                    for (int yy = 0; yy < 32; yy++)
                    {
                        var line = new int[64];
                        for (int xx = 0; xx < 64; xx++) line[xx] = unchecked((int)(0xFF000000u | (uint)(xx * 4) << 16 | (uint)(yy * 6) << 8 | 0x60u));
                        System.Runtime.InteropServices.Marshal.Copy(line, 0, pixels.Address + yy * pixels.RowBytes, 64);
                    }
                bitmap.Save(imagePath, new PngBitmapEncoderOptions());
            }
            var e4 = new LayoutEditorWindow(app);
            e4.Show();
            Dispatcher.UIThread.RunJobs();
            var style = e4.Working.Style;
            style.TextOutlineColor = "#FF000000";
            style.DropShadows = true;
            style.ComponentSpacing = 6;
            style.LayoutPadding = 4;
            style.Background = new Background { Kind = BackgroundKind.Image, ImagePath = imagePath, ImageOpacity = 0.5, ImageFit = ImageFit.Fill, Color1 = "#FF101010" };
            var title = e4.Working.Components.OfType<TitleComponent>().FirstOrDefault();
            if (title is not null) { title.BorderColor = "#FFFF2A3D"; title.BorderThickness = 2; title.Background = new Background { Kind = BackgroundKind.HorizontalGradient, Color1 = "#80FF2A3D", Color2 = "#00000000" }; }
            var styledSplits = e4.Working.Components.OfType<SplitsComponent>().First();
            styledSplits.Background = new Background { Kind = BackgroundKind.Alternating, Color1 = "#00000000", Color2 = "#30FFFFFF" };
            styledSplits.OutlineColor = "#FF3A0010";
            e4.SetScenario(PreviewScenario.Losing);
            Dispatcher.UIThread.RunJobs();
            var styled = e4.PreviewView.Evaluated;
            check(styled.Any(c => c.Outline is not null) && styled.Any(c => c.Rows.Any(r => r.Fill is not null)) && styled.Any(c => c.Border is not null) &&
                  e4.PreviewView.CaptureRendered(), "outlines, alternating rows, borders and a background image render in the preview");
            Shot(e4, "styling");
            e4.ShowLayoutSettings();
            Dispatcher.UIThread.RunJobs();
            var layoutSections = e4.PropertiesPanel.GetLogicalDescendants().OfType<Expander>().Where(x => LayoutEditorWindow.Sections.Contains(x.Header as string)).ToList();
            foreach (var x in layoutSections) x.IsExpanded = false;
            Dispatcher.UIThread.RunJobs();
            check(layoutSections.Select(x => x.Header as string).SequenceEqual(["Typography", "Colors", "Background & images", "Borders", "Spacing & size"]),
                $"the layout's settings are in sections ({string.Join(", ", layoutSections.Select(x => x.Header))})");
            Shot(e4, "sections");
            layoutSections.First(x => x.Header as string == "Spacing & size").IsExpanded = true;
            Dispatcher.UIThread.RunJobs();
            Shot(e4, "spacing");
            int textIndex = e4.Working.Components.FindIndex(c => c is SplitsComponent);
            e4.ComponentList.SelectedIndex = textIndex;
            Dispatcher.UIThread.RunJobs();
            var typography = e4.PropertiesPanel.GetLogicalDescendants().OfType<Expander>().First(x => x.Header as string == "Typography");
            typography.IsExpanded = true;
            Dispatcher.UIThread.RunJobs();
            Shot(e4, "typography");
            Click(((StackPanel)typography.Content!).Children.OfType<Button>().First(b => b.Content as string == "Reset to defaults"));
            Dispatcher.UIThread.RunJobs();
            check(((SplitsComponent)e4.Working.Components[textIndex]).OutlineColor == "", "Reset to defaults resets the section's settings");
            e4.Undo();
            Dispatcher.UIThread.RunJobs();
            check(((SplitsComponent)e4.Working.Components[textIndex]).OutlineColor == "#FF3A0010", "a section reset is one undo step");
            CloseDiscarding(e4);
            check(LssFile.Hash(app.Engine.Run) == runBefore, "styling never touches the splits");

            // ---- Two-row information components (Stage E.4): ticked in the editor, label above and value below; one undo step.
            var e5 = new LayoutEditorWindow(app);
            e5.Show();
            Dispatcher.UIThread.RunJobs();
            e5.ComponentList.SelectedIndex = e5.Working.Components.Count - 1;
            foreach (string type in new[] { "sumOfBest", "previousSegment", "currentComparison" }) e5.AddComponent(type);
            Dispatcher.UIThread.RunJobs();
            int sobIndex = e5.Working.Components.FindIndex(c => c is SumOfBestComponent);
            foreach (var c in e5.Working.Components.OfType<LabelValueComponent>().Where(c => c is PreviousSegmentComponent or CurrentComparisonComponent)) c.TwoRows = true;
            e5.Working.Components.OfType<CurrentComparisonComponent>().First().ValueAlign = TextAlign.Center;
            e5.SetScenario(PreviewScenario.Losing);
            Dispatcher.UIThread.RunJobs();
            e5.ComponentList.SelectedIndex = -1;
            e5.ComponentList.SelectedIndex = sobIndex;
            Dispatcher.UIThread.RunJobs();
            foreach (var x in e5.PropertiesPanel.GetLogicalDescendants().OfType<Expander>()) x.IsExpanded = true;
            Dispatcher.UIThread.RunJobs();
            var twoRows = e5.PropertiesPanel.GetLogicalDescendants().OfType<DockPanel>()
                .First(d => d.Children.OfType<TextBlock>().Any(t => t.Text == "Two rows")).Children.OfType<CheckBox>().First();
            twoRows.IsChecked = true;
            Dispatcher.UIThread.RunJobs();
            e5.PreviewFrame();
            e5.PreviewView.CaptureRendered();
            var sobRows = e5.PreviewView.Evaluated.First(c => c.Component is SumOfBestComponent).Rows;
            check(((SumOfBestComponent)e5.Working.Components[sobIndex]).TwoRows && sobRows.Count == 2 && sobRows[0].Cells[0].Align == TextAlign.Left &&
                  sobRows[1].Cells[0].Align == TextAlign.Right && e5.PreviewView.CaptureRendered(),
                  $"Two rows: the label row and the value row in the preview (two rows {((SumOfBestComponent)e5.Working.Components[sobIndex]).TwoRows}, rows {sobRows.Count}: {string.Join(" | ", sobRows.Select(r => string.Join(",", r.Cells.Select(c => c.Text + ":" + c.Align))))})");
            Shot(e5, "two-rows");
            e5.Undo();
            Dispatcher.UIThread.RunJobs();
            check(!((SumOfBestComponent)e5.Working.Components[sobIndex]).TwoRows, "Two rows is one undo step");
            CloseDiscarding(e5);
            check(!app.Layout.Components.OfType<LabelValueComponent>().Any(c => c.TwoRows), "closing without saving leaves the timer layout unchanged");

            // ---- Sound Effects (Stage E.5): a fake player (a script that records its arguments; no audio), editor Test,
            // timer events only from the applied layout, one player at a time, the player stopped on dispose.
            string soundDir = Path.Combine(dir, "sound");
            Directory.CreateDirectory(soundDir);
            string argsFile = Path.Combine(soundDir, "args.txt");
            string player = Path.Combine(soundDir, "pw-play");
            WriteScript(player, $"#!/bin/sh\necho \"$@\" >> '{argsFile}'\nexec sleep 30\n");
            string startWav = Path.Combine(soundDir, "start.wav"), splitWav = Path.Combine(soundDir, "split.wav");
            File.WriteAllBytes(startWav, [0]);
            File.WriteAllBytes(splitWav, [0]);
            var fake = new ProcessSoundOutput(app.AddLog, player);
            app.Sounds.SetOutput(fake);
            string[] Lines() => File.Exists(argsFile) ? File.ReadAllLines(argsFile) : [];
            bool WaitLines(int n) { for (int i = 0; i < 300 && Lines().Length < n; i++) Thread.Sleep(10); return Lines().Length >= n; }
            if (app.Engine.Phase != RunPhase.NotRunning) app.Engine.Execute(TimerCommand.ResetWithoutSaving);
            var layoutBeforeSound = app.Layout.Clone();
            var e6 = new LayoutEditorWindow(app);
            e6.Show();
            Dispatcher.UIThread.RunJobs();
            e6.ComponentList.SelectedIndex = e6.Working.Components.Count - 1;
            e6.AddComponent("sound");
            Dispatcher.UIThread.RunJobs();
            var soundWork = e6.Working.Components.OfType<SoundComponent>().First();
            e6.AddSoundFiles(soundWork, SoundEvent.StartTimer, [startWav]);
            soundWork = e6.Working.Components.OfType<SoundComponent>().First();
            e6.AddSoundFiles(soundWork, SoundEvent.Split, [splitWav]);
            Dispatcher.UIThread.RunJobs();
            foreach (var x in e6.PropertiesPanel.GetLogicalDescendants().OfType<Expander>()) x.IsExpanded = true;
            Dispatcher.UIThread.RunJobs();
            check(e6.PropertiesPanel.GetLogicalDescendants().OfType<Expander>().Select(x => x.Header as string).SequenceEqual(["Sounds"]) &&
                  !e6.PropertiesPanel.GetLogicalDescendants().OfType<TextBlock>().Any(t => t.Text is "Font size" or "Text color"),
                "Sound Effects shows only its Sounds section");
            Shot(e6, "sounds");
            app.Engine.Execute(TimerCommand.Start);
            Thread.Sleep(400);
            check(Lines().Length == 0, "an unapplied Sound Effects component plays nothing on timer events");
            app.Engine.Execute(TimerCommand.ResetWithoutSaving);
            Button TestButton(SoundEvent ev) => e6.PropertiesPanel.GetLogicalDescendants().OfType<StackPanel>()
                .First(d => d.Children.OfType<TextBlock>().Any(t => t.Text == SoundEffects.Label(ev)) && d.Children.Count > 1).Children.OfType<WrapPanel>().First()
                .Children.OfType<Button>().First(b => b.Content as string == "Test");
            TestButton(SoundEvent.StartTimer).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            check(WaitLines(1) && Lines()[0] == $"--media-role=Game --volume=1 -- {startWav}", $"Test plays the sound with the player's options ({string.Join(" / ", Lines())})");
            int? firstPlayer = null;
            for (int i = 0; i < 100 && (firstPlayer = fake.CurrentProcessId) is null; i++) Thread.Sleep(10);
            TestButton(SoundEvent.Split).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            check(WaitLines(2) && Lines()[1].EndsWith(splitWav), "a second sound plays");
            bool firstStopped = false;
            for (int i = 0; i < 200 && !firstStopped; i++) { try { firstStopped = firstPlayer is null || System.Diagnostics.Process.GetProcessById(firstPlayer.Value).HasExited; } catch (ArgumentException) { firstStopped = true; } if (!firstStopped) Thread.Sleep(10); }
            check(firstPlayer is not null && firstStopped && fake.CurrentProcessId is not null && fake.CurrentProcessId != firstPlayer, "one player at a time: the previous sound is stopped");
            check(e6.Apply(), "the layout with Sound Effects is applied");
            app.Engine.Execute(TimerCommand.Start);
            check(WaitLines(3) && Lines()[2].EndsWith(startWav), "after Apply, starting the timer plays the start sound once");
            Thread.Sleep(200); // the manual repeat guard ignores a second reset within 150 ms
            app.Engine.Execute(TimerCommand.ResetWithoutSaving); // no Reset sound configured: stops the start sound
            int? running = fake.CurrentProcessId;
            for (int i = 0; i < 200 && fake.CurrentProcessId is not null; i++) Thread.Sleep(10);
            check(fake.CurrentProcessId is null && Lines().Length == 3, $"an event without a sound stops the playing one ({running}, {string.Join(" / ", Lines())}; played {string.Join(",", app.Sounds.Played)}; " +
                  $"applied sound {app.Layout.Components.OfType<SoundComponent>().Count()}; recent {string.Join(",", app.Engine.RecentEvents.TakeLast(4).Select(x => x.Kind + "@" + x.SegmentIndex))}; " +
                  $"log {string.Join(" | ", app.AutosplitterLog.Where(l => l.Contains("ound")))})");
            TestButton(SoundEvent.Split).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            WaitLines(4);
            for (int i = 0; i < 100 && fake.CurrentProcessId is null; i++) Thread.Sleep(10);
            int? lastPlayer = fake.CurrentProcessId;
            CloseDiscarding(e6);
            app.Sounds.SetOutput(new SilentSoundOutput()); // disposes the fake output: its player must be gone
            bool released = false;
            for (int i = 0; i < 200 && !released; i++) { try { released = lastPlayer is null || System.Diagnostics.Process.GetProcessById(lastPlayer.Value).HasExited; } catch (ArgumentException) { released = true; } if (!released) Thread.Sleep(10); }
            check(lastPlayer is not null && released, "closing the editor and releasing the output stop the player process");
            app.SaveLayout(layoutBeforeSound);

            // ---- F.2 preview isolation: a one-time notice, the live timer preview option, editing during an active run.
            app.Settings.LayoutEditor.LivePreview = false;
            app.Settings.LayoutEditor.PreviewNoticeSeen = false;
            var e7 = new LayoutEditorWindow(app);
            e7.Show();
            Dispatcher.UIThread.RunJobs();
            check(e7.PreviewNotice.IsVisible && e7.LiveTimerPreview.IsChecked == false, "the preview notice is shown once; the timer window preview is off by default");
            e7.DismissPreviewNotice();
            check(!e7.PreviewNotice.IsVisible && app.Store.LoadSettings().LayoutEditor.PreviewNoticeSeen, "dismissing the notice is remembered");
            app.Engine.Execute(TimerCommand.Start);
            Thread.Sleep(200);
            app.Engine.Execute(TimerCommand.Split);
            int eventsBefore = app.Engine.RecentEvents.Count;
            var runHash = LssFile.Hash(app.Engine.Run);
            int timerAt = e7.Working.Components.FindIndex(c => c is TimerComponent);
            e7.SetEnabled(timerAt, false);
            foreach (var scenario in new[] { PreviewScenario.Gold, PreviewScenario.NewPersonalBest, PreviewScenario.Behind, PreviewScenario.Live })
            {
                e7.SetScenario(scenario);
                Dispatcher.UIThread.RunJobs();
                e7.PreviewFrame();
            }
            owner.LayoutViewForTests.Refresh();
            var webActive = app.WebServer.Resolve(new LinuxSplit.Configuration.WebDisplay { Layout = "active" }).Layout;
            check(app.Engine.Phase == RunPhase.Running && app.Engine.CurrentSplitIndex == 1 && app.Engine.RecentEvents.Count == eventsBefore && LssFile.Hash(app.Engine.Run) == runHash,
                  "editing and simulated states during a run do not change the timer, its splits or its events (integration APIs)");
            check(app.Layout.Components[timerAt].Enabled && owner.LayoutViewForTests.Evaluated.Any(e => e.Component is TimerComponent) && webActive is not null
                  && webActive.Components[timerAt].Enabled && !app.LayoutPreviewActive, "during a run, unsaved changes stay in the editor (timer window and browser displays unchanged)");
            e7.SetLivePreview(true);
            Dispatcher.UIThread.RunJobs();
            owner.Frame();
            check(app.LayoutPreviewActive && !app.Layout.Components[timerAt].Enabled && owner.PreviewBannerVisible && app.Store.LoadSettings().LayoutEditor.LivePreview
                  && app.AppliedLayout.Components[timerAt].Enabled, "Show on timer window: the unsaved change appears there with the banner (remembered); the applied layout is unchanged");
            e7.SetLivePreview(false);
            Dispatcher.UIThread.RunJobs();
            owner.Frame();
            check(!app.LayoutPreviewActive && app.Layout.Components[timerAt].Enabled && !owner.PreviewBannerVisible, "turning it off returns the timer window to the applied layout");
            app.Engine.Execute(TimerCommand.ResetWithoutSaving);
            CloseDiscarding(e7);

            // Repeated opening and closing leaves no subscriptions or timers behind.
            int subscribers = app.ChangedSubscribers;
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
            long memoryBefore = GC.GetTotalMemory(true);
            for (int i = 0; i < 20; i++)
            {
                var cycle = new LayoutEditorWindow(app);
                cycle.Show();
                Dispatcher.UIThread.RunJobs();
                cycle.SetEnabled(0, !cycle.Working.Components[0].Enabled);
                CloseDiscarding(cycle);
                Dispatcher.UIThread.RunJobs();
            }
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
            long memoryAfter = GC.GetTotalMemory(true);
            check(app.ChangedSubscribers == subscribers && !app.LayoutPreviewActive, $"20 editor open/close cycles leave no subscriptions ({subscribers} → {app.ChangedSubscribers})");
            check(memoryAfter - memoryBefore < 20_000_000, $"20 editor open/close cycles: managed memory {memoryBefore / 1e6:0.0} → {memoryAfter / 1e6:0.0} MB");
            app.Settings.LayoutEditor.LivePreview = false;

            // ---- Counter: the Counter hotkeys change every counter that responds to them; another layout starts again.
            var original = app.Layout;
            var counted = new LayoutDocument
            {
                Name = "Counter Test", Width = 300,
                Components = [new CounterComponent { Label = "Deaths", InitialValue = 5, Increment = 2 }, new CounterComponent { Label = "Fixed", UseHotkeys = false }],
            };
            app.SaveLayout(counted);
            app.RunHotkeyAction(LinuxSplit.Integration.HotkeyAction.CounterIncrement);
            app.RunHotkeyAction(LinuxSplit.Integration.HotkeyAction.CounterIncrement);
            app.RunHotkeyAction(LinuxSplit.Integration.HotkeyAction.CounterDecrement);
            var web = ((LinuxSplit.Web.IDisplaySource)app).Counters(app.Layout);
            check(app.CounterValues.SequenceEqual([7, 0]) && web is not null && web.SequenceEqual([7, 0]), $"counters: 5 + 2 + 2 − 2, the other ignores hotkeys ({string.Join(",", app.CounterValues)})");
            var shownCounter = LayoutEvaluator.Evaluate(app.Layout, app.Engine.Snapshot(), app.Engine.Clock.Now.TotalMilliseconds, counters: app.CounterValues);
            check(shownCounter[0].Rows[0].Cells[^1].Text == "7" && shownCounter[1].Rows[0].Cells[^1].Text == "0", "counter values are displayed");
            app.SaveLayout(counted); // editing the same layout keeps the counts
            check(app.CounterValues.SequenceEqual([7, 0]), "applying the same layout keeps the counts");
            app.RunHotkeyAction(LinuxSplit.Integration.HotkeyAction.CounterReset);
            check(app.CounterValues.SequenceEqual([5, 0]), "Counter: reset returns to the initial value");
            app.RunHotkeyAction(LinuxSplit.Integration.HotkeyAction.CounterIncrement);
            app.UseLayout(original.Name);
            app.UseLayout("Counter Test");
            check(app.CounterValues.SequenceEqual([5, 0]), "loading another layout starts the counters again");
            app.UseLayout(original.Name);
        }
        finally
        {
            Dialogs.AutoAnswer = previousAnswer;
            owner.Close();
        }
    }
}
