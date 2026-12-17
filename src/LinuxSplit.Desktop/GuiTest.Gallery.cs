using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LinuxSplit.Configuration;

namespace LinuxSplit.Desktop;

public static partial class GuiTest
{
    private static int _checkedControls, _checkedSizes;

    /// <summary>
    /// Every visible button, text field and combo box that is not inside a scrolling area lies fully inside the window
    /// (content that scrolls may extend beyond it). Reports each control that is cut off.
    /// </summary>
    private static void Inside(Window w, string name, string state, List<string> failures)
    {
        var client = new Rect(w.ClientSize).Inflate(0.5);
        foreach (var c in w.GetVisualDescendants().OfType<Control>().Where(c => c is Button or TextBox or ComboBox && c.IsEffectivelyVisible && c.Bounds.Width > 0))
        {
            if (c.GetVisualAncestors().Any(a => a is ScrollViewer or Avalonia.Controls.Presenters.ScrollContentPresenter or Avalonia.Controls.Primitives.Popup)) continue;
            if (c.TemplatedParent is not null and not Window) continue; // parts of a control (spinner buttons, clear button)
            if (c.TranslatePoint(new Point(0, 0), w) is not { } p) continue;
            _checkedControls++;
            var r = new Rect(p, c.Bounds.Size);
            if (!client.Contains(r))
                failures.Add($"gallery: {name} ({state}): {c.GetType().Name} \"{(c as ContentControl)?.Content ?? (c as TextBox)?.PlaceholderText}\" {r} is outside the window {w.ClientSize}");
        }
    }

    /// <summary>
    /// <c>LINUXSPLIT_GUI_TEST_ONLY=gallery</c>: opens every application window and common dialog with synthetic data
    /// (temporary configuration) and saves one picture of each, for the before/after design collection
    /// (docs/screenshots/modern-ui). Each window must open, lay out with a non-empty size and close again; anything
    /// else is reported as a failure.
    /// </summary>
    internal static async Task Gallery(AppController app, MainWindow main, string? shots, List<string> failures)
    {
        string file = Path.Combine(app.Store.Root, "gui-test-splits", "Example Game - Any%.lss");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        LssFile.Save(DesktopSelfTest.ComparisonsFixture(), file);
        if (app.OpenSplits(file).Error is { } error) { failures.Add("gallery: " + error); return; }
        await Wait(500);
        Shot(main, shots, "timer");

        // Timer context menu and one submenu (the full walk is MenuWalk).
        var menu = main.ContextMenu!;
        var (placement, rect) = (menu.Placement, menu.PlacementRect);
        menu.Placement = PlacementMode.AnchorAndGravity;
        menu.PlacementAnchor = Avalonia.Controls.Primitives.PopupPositioning.PopupAnchor.TopLeft;
        menu.PlacementGravity = Avalonia.Controls.Primitives.PopupPositioning.PopupGravity.BottomRight;
        menu.PlacementRect = new Rect(24, 24, 1, 1);
        try
        {
            menu.Open(main);
            await Wait(400);
            Composite(main, [menu], shots, "context-menu");
            if (main.TimerMenu.Items.TryGetValue("timing", out var timing) && main.TimerMenu.Items.TryGetValue("timing.comparison", out var comparison))
            {
                timing.IsSubMenuOpen = true;
                await Wait(300);
                comparison.IsSubMenuOpen = true;
                await Wait(300);
                Composite(main, [menu, timing, comparison], shots, "context-menu-comparison");
                comparison.IsSubMenuOpen = false;
                timing.IsSubMenuOpen = false;
            }
        }
        finally
        {
            menu.Close();
            menu.Placement = placement;
            menu.PlacementRect = rect;
            await Wait(200);
        }

        async Task Capture(string name, Func<Window> create, Func<Window, Task>? prepare = null)
        {
            Window w;
            try { w = create(); }
            catch (Exception ex) { failures.Add($"gallery: {name} could not be created: {ex.Message}"); return; }
            w.Show(main);
            await Wait(700);
            try
            {
                if (prepare is not null) await prepare(w);
                if (w.Bounds.Width < 50 || w.Bounds.Height < 50) failures.Add($"gallery: {name} has no usable size ({w.Bounds.Size})");
                Shot(w, shots, name);
                Inside(w, name, "default size", failures);
                // Smallest allowed size (or the screen's working area, if that is smaller): still nothing cut off.
                if (w.CanResize && w.MinWidth > 0 && w.MinHeight > 0)
                {
                    var area = w.Screens.ScreenFromWindow(w)?.WorkingArea;
                    double scale = w.RenderScaling;
                    w.Width = Math.Min(w.MinWidth, area is { } a ? a.Width / scale : w.MinWidth);
                    w.Height = Math.Min(w.MinHeight, area is { } b ? b.Height / scale - 40 : w.MinHeight);
                    await Wait(500);
                    Inside(w, name, $"minimum size {w.ClientSize.Width:0}×{w.ClientSize.Height:0}", failures);
                    _checkedSizes++;
                }
            }
            finally
            {
                w.Close();
                await Wait(200);
            }
        }

        foreach (string section in SettingsWindow.SectionNames)
            await Capture("settings-" + Slug(section), () => new SettingsWindow(app, section));
        await Capture("edit-splits", () => new SplitsWindow(app));
        await Capture("metadata", () => new MetadataWindow(new SplitsWindow(app).Editor.Metadata));
        await Capture("run-history", () => new HistoryWindow(app));
        await Capture("run-history-segments", () => new HistoryWindow(app), async w => { ((HistoryWindow)w).Tabs.SelectedIndex = 1; ((HistoryWindow)w).SegmentList.SelectedIndex = 2; await Wait(300); });
        await Capture("clean-sum-of-best", () => new CleanSumOfBestWindow(new HistoryWindow(app).Editor));
        await Capture("goal-comparison", () => new GoalWindow(new HistoryWindow(app).Editor));
        await Capture("layout-editor", () => new LayoutEditorWindow(app));
        await Capture("layouts-backups", () => new LayoutsWindow(app));
        await Capture("autosplitter-settings", () => new AutosplitterWindow(app));
        await Capture("autosplitter-mode", () => new ModeWindow(app));
        await Capture("no-autosplitter", () => new NoAutosplitterWindow(app, app.ResolveMode()));
        await Capture("autosplitter-database", () => new DatabaseWindow(app));
        var profile = app.VisualProfiles.Create("Example visual autosplitter", app.Settings.Run.Game, app.Settings.Run.Category);
        await Capture("visual-autosplitters", () => new VisualProfilesWindow(app, profile.Id));
        await Capture("visual-builder", () => new VisualBuilderWindow(app, profile));
        await Capture("community-content", () => new CommunityWindow(app));
        await Capture("web-displays", () => new WebDisplayWindow(app));
        // With one display (temporary configuration; the server is not started, so no port is opened). The access
        // token must be masked in the shown address.
        var display = app.AddDisplay("OBS overlay", "builtin:classic");
        await Capture("web-displays-display", () => new WebDisplayWindow(app), w =>
        {
            var web = (WebDisplayWindow)w;
            if (web.UrlShown.Text?.Contains(display.Token) != false) failures.Add("gallery: the web display address shows its access token");
            return Task.CompletedTask;
        });
        app.RemoveDisplay(display.Id);
        // The experimental library, with the example splits imported (temporary configuration: the library is created
        // next to it, never in the user's data folder).
        try { app.Import(app.PreviewImport(file), "Example"); }
        catch (Exception ex) when (ex is IOException or LinuxSplit.Library.LibraryException) { failures.Add("gallery: library import: " + ex.Message); }
        await Capture("game-library", () => new GameLibraryWindow(app, main), w =>
        {
            ((GameLibraryWindow)w).Reload();
            return Wait(300);
        });
        await Capture("run-analytics", () => new AnalyticsWindow(app), async w => { await ((AnalyticsWindow)w).AnalyseAsync(); await Wait(300); });
        await Capture("notes-goals", () => new NotesGoalsWindow(app));
        await Capture("session-summary", () => new SessionSummaryWindow(app));
        await Capture("switch-splits", () => new QuickSwitchWindow(app, main));
        await Capture("diagnostics", () => new DiagnosticsWindow(app));
        await Capture("practice", () => new PracticeWindow(app));
        await Capture("practice-running", () => new PracticeWindow(app), async w =>
        {
            ((PracticeWindow)w).Begin();
            app.Practice?.Split();
            await Wait(300);
        });
        await Capture("getting-started", () => new WelcomeWindow(app, main));
        await Capture("about", () => new AboutWindow());

        // Common dialogs: a question and a message (closed without answering).
        foreach (var (name, show) in new (string, Func<Task>)[]
        {
            ("dialog-confirm", () => Dialogs.Ask(main, "Reset personal best?", "The personal best and its split times are removed from the splits. Attempt history is kept.", "Reset", "Cancel")),
            ("dialog-message", () => Dialogs.Message(main, "Splits saved", "Example Game - Any%.lss was saved.")),
        })
        {
            var task = show();
            await Wait(600);
            if (main.OwnedWindows.LastOrDefault() is not { } dialog) { failures.Add($"gallery: {name} did not open"); continue; }
            Shot(dialog, shots, name);
            dialog.Close();
            await task;
            await Wait(200);
        }
        Console.WriteLine($"gui-test: gallery done ({Directory.GetFiles(shots ?? ".", "*.png").Length} pictures, {_checkedControls} controls checked inside their windows, {_checkedSizes} minimum sizes)");
    }
}
