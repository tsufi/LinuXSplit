using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using LinuxSplit.Timing;

namespace LinuxSplit.Desktop;

public static partial class DesktopSelfTest
{
    /// <summary>Every timer menu entry, by id, in menu order. Each one existed before the menu was reorganised (or is new and works).</summary>
    internal static readonly string[] MenuInventory =
    [
        "timer.split", "timer.reset", "timer.undo", "timer.skip", "timer.pause", "timer.undopauses",
        "timing", "timing.method", "timing.real", "timing.game", "timing.previous", "timing.next", "timing.comparison",
        "timing.comparison.personalbest", "timing.comparison.bestsegments", "timing.comparison.bestsplittimes", "timing.comparison.averagesegments",
        "timing.comparison.mediansegments", "timing.comparison.worstsegments", "timing.comparison.balancedpb", "timing.comparison.latestrun",
        "timing.comparison.none", "timing.quickswitch",
        "splits", "splits.edit", "splits.history", "splits.new", "splits.open", "splits.save", "splits.saveas", "splits.export", "splits.library", "splits.analytics", "splits.notes", "splits.session",
        "splits.switch", "splits.practice", "splits.recent",
        "layout", "layout.editor", "layout.open", "layout.save", "layout.saveas", "layout.recent", "layout.backups",
        "autosplitters", "autosplitters.mode", "autosplitters.settings", "autosplitters.visual", "autosplitters.database",
        "streaming", "streaming.web", "streaming.server", "streaming.api", "streaming.statistics",
        "community", "community.content", "community.import",
        "configuration", "configuration.export", "configuration.import", "settings",
        "help", "help.welcome", "help.docs", "help.troubleshooting", "help.diagnostics", "help.about", "exit",
    ];

    private static void Pump(int rounds = 3)
    {
        for (int i = 0; i < rounds; i++) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(5); }
    }

    private static void Click(MenuItem item)
    {
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Pump();
    }

    /// <summary>All menu items reachable from the context menu (through submenus), in order.</summary>
    /// <summary>
    /// Drives the open menu with key events sent to the focused element (the routed events a keyboard produces).
    /// Returns "" when it behaved, else what went wrong. Used headless and in the real-GUI test.
    /// </summary>
    internal static string MenuKeyboard(TopLevel window, ContextMenu menu, IReadOnlyDictionary<string, MenuItem> items)
    {
        var top = TopLevel.GetTopLevel(items["timer.split"]) ?? window;
        void Key(Key key)
        {
            var target = top.FocusManager?.GetFocusedElement() as Interactive ?? menu;
            target.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, Source = target });
            target.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = key, Source = target });
            Pump();
        }
        string Selected() => menu.Items.OfType<MenuItem>().FirstOrDefault(m => m.IsSelected)?.Name ?? "none";
        var problems = new List<string>();
        Key(Avalonia.Input.Key.Down);
        if (Selected() != "timer.split") problems.Add("first Down selects " + Selected());
        Key(Avalonia.Input.Key.Down);
        if (Selected() != "timing") problems.Add("second Down (stopped timer: skips the disabled controls) selects " + Selected());
        Key(Avalonia.Input.Key.Right);
        if (!items["timing"].IsSubMenuOpen) problems.Add("Right did not open Timing");
        Key(Avalonia.Input.Key.Left);
        if (items["timing"].IsSubMenuOpen || !menu.IsOpen) problems.Add("Left did not close only the submenu");
        Key(Avalonia.Input.Key.Up);
        if (Selected() != "timer.split") problems.Add("Up selects " + Selected());
        Key(Avalonia.Input.Key.Escape);
        if (menu.IsOpen) problems.Add("Escape did not close the menu");
        return string.Join("; ", problems);
    }

    private static List<MenuItem> Reachable(ContextMenu menu)
    {
        var all = new List<MenuItem>();
        void Walk(IEnumerable<object?> items)
        {
            foreach (var item in items.OfType<MenuItem>())
            {
                all.Add(item);
                Walk(item.Items);
            }
        }
        Walk(menu.Items);
        return all;
    }

    /// <summary>
    /// The reorganised timer menu: structure and every command reachable, enabled states by timer phase, checkmarks,
    /// hotkey labels, windows opened by the commands, Help files, keyboard navigation, and the nested-submenu
    /// stability regression (Recent Splits flickered when its parent was rebuilt) with a running timer and
    /// autosplitter events from another thread.
    /// </summary>
    private static void NestedMenus(MainWindow window, AppController app, Action<bool, string> check)
    {
        var tm = window.TimerMenu;
        var menu = window.ContextMenu!;
        var items = tm.Items;
        app.Engine.Execute(TimerCommand.Reset);
        // A run with three segments, so every timer phase can be reached (start, split, pause, finish).
        check(app.NewSplits(new LinuxSplit.Configuration.RunDefinition { Game = "Menu Test", Category = "Any%", Segments = ["One", "Two", "Three"] }) is null,
              "menu: test splits with three segments");

        // ---- Structure: the main menu in the agreed order; every command reachable exactly once.
        string Head(Control c) => c is MenuItem m ? m.Header as string ?? "?" : "—";
        string main = string.Join(" | ", menu.Items.OfType<Control>().Select(Head));
        check(main == "Start / Split | Reset | Undo Split | Skip Split | Pause / Resume | Undo All Pauses | — | Timing | Splits | Layout | Autosplitters | " +
                      "Streaming & Integrations | Community | — | Configuration | Settings… | Help | — | Exit", "menu: main menu order: " + main);
        var reachable = Reachable(menu).Select(m => m.Name).ToList();
        check(reachable.SequenceEqual(MenuInventory), "menu: every command is reachable, once, in order (" +
              string.Join(",", MenuInventory.Except(reachable).Concat(reachable.Except(MenuInventory!).Select(x => "+" + x))) + ")");
        string[] submenuHeaders = ["Timing", "Splits", "Layout", "Autosplitters", "Streaming & Integrations", "Community", "Configuration", "Help"];
        check(submenuHeaders.All(h => menu.Items.OfType<MenuItem>().First(m => (string?)m.Header == h).ItemCount > 0), "menu: each area submenu has entries");
        check(Head(items["splits.recent"]) == "Recent Splits" && Head(items["layout.recent"]) == "Recent Layouts" && Head(items["autosplitters.settings"]) == "Autosplitter Settings…" &&
              Head(items["streaming.web"]) == "Web Displays (OBS)…", "menu: consistent names (Recent Layouts, Autosplitter Settings…, Web Displays (OBS)…)");
        check(menu.Items.OfType<MenuItem>().Count(m => m.Icon is not null) is >= 10 and <= 15 &&
              items["splits"].Items.OfType<MenuItem>().All(m => m.Icon is null), "menu: icons on timer controls and area submenus only (not in every row)");

        // ---- Enabled states follow the timer phase (menu open; refreshed in place, no rebuild).
        app.Settings.RecentSplits.Insert(0, "/nonexistent/linuxsplit-test.lss");
        app.Settings.RecentLayoutFiles.Insert(0, "/nonexistent/linuxsplit-test.lsl");
        menu.Open(window);
        Pump();
        check(menu.IsOpen, "menu: opens");
        bool E(string id) => items[id].IsEnabled;
        string States() => string.Join(",", new[] { "timer.split", "timer.reset", "timer.undo", "timer.skip", "timer.pause", "timer.undopauses", "splits.edit", "splits.open", "splits.new" }
            .Select(id => (E(id) ? "+" : "-") + id.Split('.')[1]));
        check(E("timer.split") && !E("timer.reset") && !E("timer.undo") && !E("timer.skip") && !E("timer.pause") && !E("timer.undopauses") &&
              E("splits.edit") && E("splits.open") && E("splits.new"), "menu: stopped timer: only Start / Split and the splits commands (" + States() + ")");
        Click(items["timer.split"]);
        check(app.Engine.Phase == RunPhase.Running, "menu: Start / Split starts the timer");
        Pump();
        check(E("timer.split") && E("timer.reset") && !E("timer.undo") && E("timer.skip") && E("timer.pause") && !E("timer.undopauses") &&
              !E("splits.edit") && !E("splits.open") && !E("splits.new") && E("splits.save"), "menu: running: reset, skip and pause; no undo; splits cannot be replaced (" + States() + ")");
        Thread.Sleep(20);
        app.Engine.Execute(TimerCommand.Split);
        Pump();
        check(E("timer.undo"), "menu: after a split, Undo Split is available");
        app.Engine.Execute(TimerCommand.TogglePause);
        Pump();
        check(!E("timer.split") && E("timer.pause") && E("timer.undopauses") && E("timer.reset"), "menu: paused: resume and undo pauses; no split (" + States() + ")");
        app.Engine.Execute(TimerCommand.TogglePause);
        while (app.Engine.Phase == RunPhase.Running) { Thread.Sleep(2); app.Engine.Execute(TimerCommand.Split); }
        Pump();
        check(app.Engine.Phase == RunPhase.Ended && !E("timer.split") && !E("timer.skip") && !E("timer.pause") && E("timer.undo") && E("timer.reset"),
              "menu: finished: undo and reset only (" + States() + ")");
        app.Engine.Execute(TimerCommand.ResetWithoutSaving);
        Pump();
        check(!E("timer.reset") && E("splits.open"), "menu: reset: back to the stopped states");

        // ---- Checkmarks: timing method and comparison (radio choices), also when changed by a hotkey while open.
        bool C(string id) => items[id].IsChecked && items[id].Icon is not null;
        app.SetTimingMethod(TimingMethod.RealTime);
        Pump();
        check(C("timing.real") && !C("timing.game") && items["timing.game"].Icon is null, "menu: Real Time is checked");
        app.ToggleTimingMethod();
        Pump();
        check(C("timing.game") && !C("timing.real"), "menu: a timing method change shows at once (Game Time checked)");
        Click(items["timing.real"]);
        check(app.Engine.TimingMethod == TimingMethod.RealTime && C("timing.real"), "menu: choosing Real Time sets it");
        Click(items["timing.comparison.bestsegments"]);
        check(app.Engine.Comparison == TimerEngine.BestSegmentsComparison && C("timing.comparison.bestsegments") && !C("timing.comparison.personalbest"),
              "menu: choosing a comparison selects it and moves the check");
        Click(items["timing.next"]);
        check(app.Engine.Comparison == ComparisonNames.AverageSegments && C("timing.comparison.averagesegments"), "menu: Next Comparison follows the quick-switch cycle (Best Segments → Average Segments) and updates the check");
        menu.Close();
        Pump();

        // ---- Hotkey labels: the configured keys; global keys while global hotkeys are on; refreshed when the menu opens.
        string G(string id) => items[id].InputGesture?.ToString() ?? "";
        menu.Open(window);
        Pump();
        check(G("timer.split") == "Space" && G("timer.reset") == "R" && G("timer.undopauses") == "" && G("timing.next") == "",
              $"menu: in-window hotkeys shown ({G("timer.split")}, {G("timer.reset")}); unbound commands show none");
        menu.Close();
        string oldReset = app.Settings.Hotkeys["Reset"];
        bool oldEnabled = app.Settings.GlobalHotkeys.Enabled;
        app.Settings.Hotkeys["Reset"] = "Ctrl+Shift+R";
        app.Settings.GlobalHotkeys.Enabled = true;
        menu.Open(window);
        Pump();
        check(G("timer.split") == "NumPad1" && G("timing.next") == "NumPad6" && G("timer.pause") == "P" &&
              (ToolTip.GetTip(items["timer.split"]) as string ?? "").Contains("In the timer window: Space"),
              $"menu: global hotkeys on: global keys shown ({G("timer.split")}, {G("timing.next")}), in-window key when no global one ({G("timer.pause")}); tooltip names both");
        app.Settings.GlobalHotkeys.Enabled = false;
        menu.Close();
        menu.Open(window);
        Pump();
        check(G("timer.reset") is "Ctrl+Shift+R" or "Shift+Ctrl+R", "menu: a changed hotkey shows with its modifiers: " + G("timer.reset"));
        menu.Close();
        app.Settings.Hotkeys["Reset"] = oldReset;
        app.Settings.GlobalHotkeys.Enabled = oldEnabled;
        Pump();

        // ---- Nested submenus stay open on the same item: timer running, autosplitter events from another thread,
        // the recent list changing underneath (applied only after the submenu closes).
        menu.Open(window);
        Pump();
        foreach (var (parentId, childId) in new[] { ("splits", "splits.recent"), ("layout", "layout.recent"), ("timing", "timing.method"), ("timing", "timing.comparison") })
        {
            var parent = items[parentId];
            var child = items[childId];
            parent.IsSubMenuOpen = true;
            Pump();
            child.IsSubMenuOpen = true;
            Pump();
            var firstEntry = child.Items.OfType<MenuItem>().FirstOrDefault();
            int rebuilds = tm.RecentRebuilds;
            app.Execute(TimerCommand.SplitOrStart);
            var autosplitter = Task.Run(() =>
            {
                for (int i = 0; i < 40; i++)
                {
                    app.Engine.Execute(i % 2 == 0 ? TimerCommand.PauseGameTime : TimerCommand.ResumeGameTime, CommandSource.Asl);
                    app.AddLog("autosplitter: event " + i);
                    app.Notify();
                    Thread.Sleep(3);
                }
            });
            app.Settings.RecentSplits.Insert(0, "/nonexistent/changed-while-open.lss");
            for (int i = 0; i < 25; i++) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
            autosplitter.Wait();
            Pump();
            check(parent.IsSubMenuOpen && child.IsSubMenuOpen && parent.Items.Contains(child) && child.Items.Count > 0 &&
                  ReferenceEquals(child.Items.OfType<MenuItem>().FirstOrDefault(), firstEntry) && tm.RecentRebuilds == rebuilds,
                  $"menu: {parent.Header} → {child.Header} stays open on the same entries while the timer runs and autosplitter events arrive");
            if (childId == "splits.recent")
                check(child.Items.OfType<MenuItem>().All(m => !m.IsEnabled), "menu: open Recent Splits shows its files disabled during a run (instead of closing)");
            child.IsSubMenuOpen = false;
            parent.IsSubMenuOpen = false;
            Pump();
            app.Settings.RecentSplits.Remove("/nonexistent/changed-while-open.lss");
            app.Engine.Execute(TimerCommand.ResetWithoutSaving);
            Pump();
        }
        items["splits"].IsSubMenuOpen = true;
        Pump();
        int before = tm.RecentRebuilds;
        app.Settings.RecentSplits.Insert(0, "/nonexistent/added.lss");
        items["splits"].IsSubMenuOpen = false;
        Pump();
        items["splits"].IsSubMenuOpen = true;
        Pump();
        check(tm.RecentRebuilds == before + 1 && (string?)items["splits.recent"].Items.OfType<MenuItem>().First().Header == "added.lss" &&
              ToolTip.GetTip(items["splits.recent"].Items.OfType<MenuItem>().First()) as string == "/nonexistent/added.lss",
              "menu: a changed recent list is shown the next time its parent opens (file name; full path as tooltip)");
        items["splits"].IsSubMenuOpen = false;
        app.Settings.RecentSplits.Remove("/nonexistent/added.lss");
        menu.Close();
        Pump();

        // ---- Keyboard: arrows move, Right opens a submenu, Left closes it, Escape closes the menu.
        menu.Open(window);
        Pump();
        string kb = MenuKeyboard(window, menu, items);
        check(kb == "", "menu: keyboard navigation" + (kb == "" ? " (Down from the top, disabled entries and separators skipped, Right/Left submenu, Escape)" : ": " + kb));
        menu.Close();
        Pump();

        // ---- Commands open the existing windows (no duplicates of them).
        var windows = new List<Window>();
        using var watch = Window.WindowOpenedEvent.AddClassHandler<Window>((w, _) => windows.Add(w));
        var opened = new List<string>();
        Help.OpenForTests = path => { opened.Add(path); return true; };
        foreach (var (id, type, section) in new (string, Type, string?)[]
                 {
                     ("splits.edit", typeof(SplitsWindow), null), ("layout.editor", typeof(LayoutEditorWindow), null), ("layout.backups", typeof(LayoutsWindow), null),
                     ("autosplitters.mode", typeof(ModeWindow), null), ("autosplitters.settings", typeof(AutosplitterWindow), null),
                     ("autosplitters.visual", typeof(VisualProfilesWindow), null), ("autosplitters.database", typeof(DatabaseWindow), null),
                     ("streaming.web", typeof(WebDisplayWindow), null), ("streaming.server", typeof(SettingsWindow), "External integrations"),
                     ("streaming.api", typeof(SettingsWindow), "External integrations"), ("streaming.statistics", typeof(SettingsWindow), "Run statistics"),
                     ("community.content", typeof(CommunityWindow), null), ("settings", typeof(SettingsWindow), "General"),
                     ("help.welcome", typeof(WelcomeWindow), null), ("help.about", typeof(AboutWindow), null),
                     ("splits.notes", typeof(NotesGoalsWindow), null), ("splits.session", typeof(SessionSummaryWindow), null),
                     ("splits.switch", typeof(QuickSwitchWindow), null), ("help.diagnostics", typeof(DiagnosticsWindow), null), ("splits.practice", typeof(PracticeWindow), null),
                 })
        {
            windows.Clear();
            Click(items[id]);
            Pump(5);
            var shown = windows.FirstOrDefault(w => w.GetType() == type);
            check(shown is not null && (section is null || ((SettingsWindow)shown).Current == section),
                  $"menu: {items[id].Header} opens {type.Name}{(section is null ? "" : " → " + section)}");
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            switch (shown)
            {
                case DiagnosticsWindow d:
                    check(d.Report.Contains("LinuXSplit", StringComparison.Ordinal) && (home.Length < 2 || !d.Report.Contains(home, StringComparison.Ordinal)),
                          "diagnostics: the report is filled and hides the home folder");
                    break;
                case NotesGoalsWindow n:
                    check(n.ProgressText.Length > 0, "notes & goals: progress is shown (" + n.ProgressText.Split('\n')[0] + ")");
                    break;
                case SessionSummaryWindow ss:
                    check(ss.TodayText.Length > 0, "session summary: today is shown");
                    break;
                case QuickSwitchWindow q:
                    check(q.Shown.All(i => i.File is not null || i.Entry is not null), "switch splits: every item opens a file or a library entry");
                    break;
            }
            shown?.Close();
            Pump();
        }
        Click(items["help.docs"]);
        Click(items["help.troubleshooting"]);
        check(opened.Count == 2 && opened[0].EndsWith(Path.Combine("docs", "README.md")) && opened[1].EndsWith(Path.Combine("docs", "troubleshooting.md")) && opened.All(File.Exists),
              "menu: Help → Documentation and Troubleshooting open the installed guides: " + string.Join(", ", opened.Select(Path.GetFileName)));
        check(Help.Find(Help.Licence) is not null && Help.Find(Help.Notices) is not null && items["help.docs"].IsEnabled, "menu: the licence and notices are installed with the application");
        Help.OpenForTests = null;
        check(new[] { "splits.new", "splits.open", "splits.save", "splits.saveas", "layout.open", "layout.save", "layout.saveas", "community.import",
                  "configuration.export", "configuration.import", "exit" }.All(id => items[id].IsEnabled), "menu: file commands are available while the timer is stopped");

        app.Settings.RecentSplits.Remove("/nonexistent/linuxsplit-test.lss");
        app.Settings.RecentLayoutFiles.Remove("/nonexistent/linuxsplit-test.lsl");
        app.Engine.Execute(TimerCommand.ResetWithoutSaving);
        Pump();
    }
}
