using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LinuxSplit.Configuration;
using LinuxSplit.Layout;
using LinuxSplit.Timing;

namespace LinuxSplit.Desktop;

/// <summary>
/// LiveSplit layout compatibility in the real desktop: an imported 1.6.1 layout (docs/layout-fixtures) renders with
/// icons, rainbow golds, shadows and gradients; the layout's AlwaysOnTop and pass-through rules apply; the Layout Editor
/// shows the new settings, previews them live, cancels and saves them; export afterwards keeps the LiveSplit file.
/// Uses its own configuration folder only.
/// </summary>
public static partial class DesktopSelfTest
{
    private static readonly byte[] TestPng = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    private static string? LayoutFixture(string name)
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "docs", "layout-fixtures", name))) return Path.Combine(d.FullName, "docs", "layout-fixtures", name);
        string cwd = Path.Combine(Environment.CurrentDirectory, "docs", "layout-fixtures", name);
        return File.Exists(cwd) ? cwd : null;
    }

    private static void LayoutCompatibility(string root, Action<bool, string> check, string[] args)
    {
        if (LayoutFixture("subsplits-1.6.1.lsl") is not { } fixture) { check(false, "layout fixtures (docs/layout-fixtures) are present"); return; }
        string configRoot = Path.Combine(root, "layout-compat");
        using (var app = new AppController(new ConfigStore(configRoot)))
        {
            app.UpdateRun(new RunDefinition { Game = "Resident Evil Requiem", Category = "No intro", Segments = ["-East Wing", "{Care Centre}Escape", "-Lab", "{Finale}Ending"] });
            var run = app.Engine.Run;
            string blob = Convert.ToBase64String([.. "BinaryFormatter Bitmap"u8.ToArray(), .. TestPng, 0x0B]);
            run.GameIcon = blob;
            run.Segments[1].Icon = blob;
            foreach (var (s, i) in run.Segments.Select((s, i) => (s, i)))
            {
                s.PersonalBestSplitTime = new TimePair(TimeSpan.FromSeconds(100 * (i + 1)), null);
                s.BestSegmentTime = new TimePair(TimeSpan.FromSeconds(100), null);
            }

            var (error, report, name) = app.ImportLayoutFile(fixture);
            check(error is null && name is not null && app.Layout.LiveSplitXml.Length > 0 && app.Layout.Components.OfType<SubsplitsComponent>().Single().SectionTimer &&
                  report is not null && !report.Warnings.Any(w => w.Contains("section timer", StringComparison.OrdinalIgnoreCase)),
                $"importing the LiveSplit 1.6.1 subsplits fixture ({error})");

            var window = new MainWindow(app);
            window.Show();
            window.Frame();
            Dispatcher.UIThread.RunJobs();
            check(window.Topmost, "the layout's AlwaysOnTop keeps the timer window on top (app setting off)");
            var view = window.LayoutViewForTests;
            check(view.Evaluated.SelectMany(e => e.Rows).Any(r => r.Icon is not null) && view.Evaluated[0].Rows[0].Icon is not null,
                "segment and game icons from the splits file are shown");
            check(view.MinimumHeight() >= 3 * app.Layout.Components.OfType<SubsplitsComponent>().Single().RowHeight,
                $"minimum window height allows three LiveSplit-sized rows ({view.MinimumHeight():0})");

            app.Engine.ManualRepeatGuard = TimeSpan.Zero; // instant test splits
            window.Run("Start");
            window.Run("Split");
            window.Run("Split"); // the first section's segments are far below their best: golds, shown in rainbow colours
            window.Frame();
            Dispatcher.UIThread.RunJobs();
            check(view.Animating && view.Evaluated.SelectMany(e => e.Rows).SelectMany(r => r.Cells).Any(c => c.Rainbow), "rainbow golds animate the timer window");
            check(view.Evaluated.SelectMany(e => e.Rows).SelectMany(r => r.Cells).Any(c => c.Live is { OffsetMs: > 0 }), "the section timer runs for the active section");
            check(window.CaptureRenderedFrame() is not null, "imported layout renders (shadows, gradients, icons, small decimals)");
            if (args is ["--screenshot", var shot])
            {
                using var file = File.Create(Path.ChangeExtension(shot, null) + "-layout-compat.png");
                window.CaptureRenderedFrame()?.Save(file, new PngBitmapEncoderOptions());
            }
            check(WindowInput.ShouldIgnoreMouse(true, true, false) && !WindowInput.ShouldIgnoreMouse(true, true, true) &&
                  !WindowInput.ShouldIgnoreMouse(true, false, false) && !WindowInput.ShouldIgnoreMouse(false, true, false),
                "mouse pass-through only while running and another window is active (LiveSplit's rule)");
            window.ApplyWindowOptions();
            window.ApplyWindowOptions(); // headless: unsupported, reported once, never retried per frame

            // Layout Editor: the new settings are listed (stored LiveSplit XML is not), preview live, cancel restores.
            // These checks follow the timer window: the optional live timer preview (Layout Editor → Show on timer window).
            app.Settings.LayoutEditor.LivePreview = true;
            var editor = new LayoutEditorWindow(app);
            editor.Show();
            int subIndex = app.Layout.Components.FindIndex(c => c is SubsplitsComponent);
            editor.ComponentList.SelectedIndex = subIndex;
            Dispatcher.UIThread.RunJobs();
            // Settings are grouped in sections; open them all (they stay open for the rest of this editor's life).
            foreach (var section in editor.GetVisualDescendants().OfType<Expander>().Where(x => LayoutEditorWindow.Sections.Contains(x.Header as string)).ToList())
                section.IsExpanded = true;
            Dispatcher.UIThread.RunJobs();
            check(editor.GetVisualDescendants().OfType<Expander>().Select(x => x.Header as string).Where(h => h is not null).ToHashSet() is var headers &&
                  new[] { "Columns", "Typography", "Colors", "Background & images", "Borders", "Spacing & size" }.All(headers.Contains),
                "the editor groups the settings in sections (General, Columns, Typography, Colors, Background & images, Borders, Spacing & size)");
            var labels = editor.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToHashSet();
            check(labels.Contains("Section timer") && labels.Contains("Show icons") && labels.Contains("Row height") && !labels.Contains("Live split xml"),
                "the editor lists the new subsplit settings and hides the stored LiveSplit XML");
            if (editor.GetVisualDescendants().OfType<Expander>().FirstOrDefault(x => x.Header as string == "Font") is { } fontExpander) fontExpander.IsExpanded = true;
            Dispatcher.UIThread.RunJobs();
            check(editor.GetVisualDescendants().OfType<CheckBox>().Any(c => c.Content as string == "Own font"), "components can get their own font in the editor");
            CheckBox Setting(string label) => editor.GetVisualDescendants().OfType<DockPanel>()
                .First(d => d.Children.Count > 1 && d.Children[0] is TextBlock t && t.Text == label).Children.OfType<CheckBox>().First();
            Setting("Section timer").IsChecked = false;
            Dispatcher.UIThread.RunJobs();
            window.Frame();
            check(app.Layout.Components.OfType<SubsplitsComponent>().Single().SectionTimer == false && app.LayoutPreviewActive && window.PreviewBannerVisible,
                "live timer preview: editor changes show on the timer window, marked by the preview banner");
            check(app.AppliedLayout.Components.OfType<SubsplitsComponent>().Single().SectionTimer && app.WebServer.Resolve(new LinuxSplit.Configuration.WebDisplay { Layout = "active" }).Layout is { } webLayout
                && webLayout.Components.OfType<SubsplitsComponent>().Single().SectionTimer, "live timer preview: browser displays keep the applied layout");
            CloseDiscarding(editor); // Cancel: the unsaved-changes question is answered "Discard"
            Dispatcher.UIThread.RunJobs();
            window.Frame();
            check(app.Layout.Components.OfType<SubsplitsComponent>().Single().SectionTimer && !app.LayoutPreviewActive && !window.PreviewBannerVisible,
                "Cancel restores the previous settings and removes the preview banner");

            // Timer precision and format: listed, previewed live, cancelled.
            editor = new LayoutEditorWindow(app);
            editor.Show();
            editor.ComponentList.SelectedIndex = app.Layout.Components.FindIndex(c => c is TimerComponent);
            Dispatcher.UIThread.RunJobs();
            labels = editor.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToHashSet();
            check(labels.Contains("Decimals") && labels.Contains("Format") && labels.Contains("Small decimals") && labels.Contains("Decimals scale") &&
                  labels.Contains("Override decimals color") && labels.Contains("Decimals color"), "the editor lists the timer's precision and format settings");
            var format = editor.GetVisualDescendants().OfType<DockPanel>().First(d => d.Children.Count > 1 && d.Children[0] is TextBlock { Text: "Format" }).Children.OfType<ComboBox>().First();
            format.SelectedItem = TimeDigits.Hours;
            Dispatcher.UIThread.RunJobs();
            window.Frame();
            check(app.Layout.Components.OfType<TimerComponent>().Single().Format == TimeDigits.Hours &&
                  view.Evaluated.SelectMany(e => e.Rows).SelectMany(r => r.Cells).Any(c => c.Role == CellRole.Timer && c.Text.Count(ch => ch == ':') == 2),
                "changing the timer format previews immediately (0:00:…)");
            CloseDiscarding(editor); // Cancel: the unsaved-changes question is answered "Discard"
            Dispatcher.UIThread.RunJobs();
            check(app.Layout.Components.OfType<TimerComponent>().Single().Format == TimeDigits.Automatic, "Cancel restores the timer format");

            editor = new LayoutEditorWindow(app);
            editor.Show();
            editor.ComponentList.SelectedIndex = -1; // layout settings
            editor.ComponentList.SelectedIndex = subIndex;
            Dispatcher.UIThread.RunJobs();
            Setting("Section timer").IsChecked = false;
            editor.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == "Save & close").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            check(!editor.IsVisible, "Save & close closes the editor without asking");
            Dispatcher.UIThread.RunJobs();
            check(app.Store.LoadLayout(name!).Components.OfType<SubsplitsComponent>().Single().SectionTimer == false, "Save stores the change");
            window.Close();
        }

        using (var reopened = new AppController(new ConfigStore(configRoot)))
        {
            var layout = reopened.Layout;
            check(layout.Components.OfType<SubsplitsComponent>().Single() is { SectionTimer: false, ShowSectionIcon: true } && layout.LiveSplitXml.Length > 0 &&
                  layout.AlwaysOnTop == WindowTopmost.Always && layout.Style.TimerFont.Family == "Tahoma", "the saved layout reloads with its LiveSplit settings");
            string xml = LslFile.Export(layout).Xml;
            check(xml.Contains("<SectionTimer>False</SectionTimer>") && xml.Contains("<SectionTimerColor>00049BD0</SectionTimerColor>") &&
                  xml.Contains("<OverrideSubsplitColor>True</OverrideSubsplitColor>"), "LiveSplit export writes the change and keeps the other settings");
        }
    }
}
