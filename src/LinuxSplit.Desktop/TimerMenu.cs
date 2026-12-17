using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using LinuxSplit.Integration;
using LinuxSplit.Timing;

namespace LinuxSplit.Desktop;

/// <summary>
/// The timer window's context menu: timer controls first, then one submenu per area. Every entry opens an existing
/// window or runs an existing command.
/// <para>
/// Built once. Opening the menu, opening a submenu or a timer change only updates properties in place (enabled,
/// checked, hotkey labels). Open menus are never rebuilt. A rebuild would destroy an open nested submenu, which then
/// flickered closed and open again (the Recent Splits regression). The recent-file lists are replaced only while
/// their own submenu is closed.
/// </para>
/// </summary>
public sealed class TimerMenu
{
    private readonly MainWindow _window;
    private readonly AppController _app;
    private readonly Dictionary<string, MenuItem> _items = [];
    private readonly List<(MenuItem Item, TimerCommand Command)> _timerItems = [];
    private readonly List<(MenuItem Item, HotkeyAction Action)> _hotkeyItems = [];
    private readonly List<MenuItem> _needsStoppedTimer = [];
    private readonly List<(MenuItem Item, string Comparison)> _comparisonItems = [];
    private readonly MenuItem _recentSplits, _recentLayouts, _real, _game, _comparisonMenu;
    private List<string> _shownRecentSplits = [], _shownRecentLayouts = [], _shownComparisons = [];
    private int _refreshPending;

    public ContextMenu Menu { get; }

    /// <summary>For tests: every entry by its stable id (for example "timer.split", "splits.recent", "help.about").</summary>
    internal IReadOnlyDictionary<string, MenuItem> Items => _items;
    internal IReadOnlyList<(MenuItem Item, string Comparison)> ComparisonItems => _comparisonItems;

    /// <summary>For tests: how often a recent-files submenu's items were replaced.</summary>
    internal int RecentRebuilds { get; private set; }

    public TimerMenu(MainWindow window, AppController app)
    {
        _window = window;
        _app = app;
        _real = Radio("timing.real", "Real Time", "timing-method", () => _app.SetTimingMethod(TimingMethod.RealTime));
        _game = Radio("timing.game", "Game Time", "timing-method", () => _app.SetTimingMethod(TimingMethod.GameTime));
        _recentSplits = Sub("splits.recent", "Recent Splits", null);
        _recentLayouts = Sub("layout.recent", "Recent Layouts", null);
        _comparisonMenu = Sub("timing.comparison", "Active Comparison", null);
        UpdateComparisons();

        Menu = new ContextMenu(new MenuInteraction())
        {
            ItemsSource = new Control[]
            {
                Timer("timer.split", "Start / Split", TimerCommand.SplitOrStart, HotkeyAction.SplitOrStart, "TimerStart"),
                Timer("timer.reset", "Reset", TimerCommand.Reset, HotkeyAction.Reset, "TimerReset"),
                Timer("timer.undo", "Undo Split", TimerCommand.UndoSplit, HotkeyAction.UndoSplit, "TimerUndoSplit"),
                Timer("timer.skip", "Skip Split", TimerCommand.SkipSplit, HotkeyAction.SkipSplit, "TimerSkipSplit"),
                Timer("timer.pause", "Pause / Resume", TimerCommand.TogglePause, HotkeyAction.TogglePause, "TimerPause"),
                Timer("timer.undopauses", "Undo All Pauses", TimerCommand.UndoAllPauses, null, null),
                new Separator(),
                Sub("timing", "Timing", "TimeReal",
                    Sub("timing.method", "Timing Method", null, _real, _game),
                    new Separator(),
                    Timer("timing.previous", "Previous Comparison", TimerCommand.SwitchComparisonPrevious, HotkeyAction.PreviousComparison, null),
                    Timer("timing.next", "Next Comparison", TimerCommand.SwitchComparisonNext, HotkeyAction.NextComparison, null),
                    _comparisonMenu,
                    Command("timing.quickswitch", "Comparison Settings…", () => new SettingsWindow(_app, "Comparisons & saving").ShowDialog(_window))),
                Sub("splits", "Splits", "TimerSplit",
                    Stopped(Command("splits.edit", "Edit Splits…", () => new SplitsWindow(_app).ShowDialog(_window))),
                    Command("splits.history", "Run History…", () => new HistoryWindow(_app).Show(_window)),
                    new Separator(),
                    Stopped(Command("splits.new", "New Splits…", _window.NewSplitsAsync)),
                    Stopped(Command("splits.open", "Open Splits…", _window.OpenSplitsAsync)),
                    Command("splits.save", "Save Splits", () => _window.SaveSplitsAsync(null)),
                    Command("splits.saveas", "Save Splits As…", _window.SaveSplitsAsAsync),
                    Command("splits.export", "Export LiveSplit Splits…", () => ExportDialog.ShowAsync(_window, _app)),
                    new Separator(),
                    Command("splits.library", "Game Library…", _window.ShowGameLibraryAsync),
                    Command("splits.analytics", "Run Analytics…", () => new AnalyticsWindow(_app).Show(_window)),
                    Command("splits.notes", "Notes & Goals…", () => new NotesGoalsWindow(_app).Show(_window)),
                    Command("splits.session", "Session Summary…", () => new SessionSummaryWindow(_app).Show(_window)),
                    Stopped(Command("splits.switch", "Switch Splits…", () => new QuickSwitchWindow(_app, _window).Show(_window))),
                    Stopped(Command("splits.practice", "Practice…", () => _window.ShowPractice())),
                    new Separator(),
                    _recentSplits),
                Sub("layout", "Layout", "Layout",
                    Command("layout.editor", "Layout Editor…", () => new LayoutEditorWindow(_app).Show(_window)),
                    new Separator(),
                    Command("layout.open", "Open Layout…", () => _window.OpenLayoutAsync("Open layout", ["*.lsl", "*.json"])),
                    Command("layout.save", "Save Layout", _window.SaveLayoutAsync),
                    Command("layout.saveas", "Save Layout As…", _window.SaveLayoutAsAsync),
                    new Separator(),
                    _recentLayouts,
                    new Separator(),
                    Command("layout.backups", "Layouts & Backups…", () => new LayoutsWindow(_app).ShowDialog(_window))),
                Sub("autosplitters", "Autosplitters", "ModeAutomatic",
                    Command("autosplitters.mode", "Autosplitter Mode…", () => new ModeWindow(_app).Show(_window)),
                    Command("autosplitters.settings", "Autosplitter Settings…", () => new AutosplitterWindow(_app).Show(_window)),
                    Command("autosplitters.visual", "Visual Autosplitters…", () => new VisualProfilesWindow(_app).Show(_window)),
                    Command("autosplitters.database", "Autosplitter Database…", () => new DatabaseWindow(_app).Show(_window))),
                Sub("streaming", "Streaming & Integrations", "Overlay",
                    Command("streaming.web", "Web Displays (OBS)…", () => new WebDisplayWindow(_app).Show(_window)),
                    Command("streaming.server", "LiveSplit Server…", () => new SettingsWindow(_app, "External integrations").ShowDialog(_window)),
                    Command("streaming.api", "Integration API…", () => new SettingsWindow(_app, "External integrations").ShowDialog(_window)),
                    Command("streaming.statistics", "Run Statistics…", () => new SettingsWindow(_app, "Run statistics").ShowDialog(_window))),
                Sub("community", "Community", "Community",
                    Command("community.content", "Community Content…", () => new CommunityWindow(_app).Show(_window)),
                    Command("community.import", "Import Community Package…", _window.ImportCommunityPackageAsync)),
                new Separator(),
                Sub("configuration", "Configuration", "Backup",
                    Command("configuration.export", "Export Configuration…", _window.ExportConfigurationAsync),
                    Command("configuration.import", "Import Configuration…", _window.ImportConfigurationAsync)),
                Command("settings", "Settings…", () => new SettingsWindow(_app).ShowDialog(_window), "Settings"),
                Sub("help", "Help", "StatusInfo",
                    Command("help.welcome", "Getting Started…", () => new WelcomeWindow(_app, _window).Show(_window)),
                    new Separator(),
                    Command("help.docs", "Documentation", () => Help.OpenAsync(_window, Help.Documentation)),
                    Command("help.troubleshooting", "Troubleshooting", () => Help.OpenAsync(_window, Help.Troubleshooting)),
                    Command("help.diagnostics", "Diagnostics…", () => new DiagnosticsWindow(_app).Show(_window)),
                    new Separator(),
                    Command("help.about", "About LinuXSplit", () => new AboutWindow().ShowDialog(_window))),
                new Separator(),
                Command("exit", "Exit", () => _window.Close()),
            },
        };
        ToolTip.SetTip(_items["community.import"], "A .lxsva visual autosplitter package: you see what it contains before anything is imported.");
        ToolTip.SetTip(_items["streaming.server"], "Settings → External integrations (LiveSplit Server protocol for LiveSplit tools).");
        ToolTip.SetTip(_items["streaming.api"], "Settings → External integrations (events, statistics and control for bots and tools).");
        _items["help.docs"].IsEnabled = Help.Find(Help.Documentation) is not null;
        _items["help.troubleshooting"].IsEnabled = Help.Find(Help.Troubleshooting) is not null;

        // Refresh in place: when the menu opens, and when a submenu opens (its recent list is still closed then).
        // Opening comes from a right-click or the menu key; Opened also covers programmatic opening.
        Menu.Opening += (_, _) => Refresh(full: true);
        Menu.Opened += (_, _) =>
        {
            Refresh(full: true);
            // Keyboard navigation always starts at the top (not at the entry chosen last time).
            Menu.SelectedIndex = -1;
            foreach (var item in Menu.Items.OfType<MenuItem>()) item.IsSelected = false;
        };
        foreach (var parent in new[] { _items["splits"], _items["layout"], _items["timing"] })
            parent.SubmenuOpened += (_, e) => { if (e.Source == parent) Refresh(full: true); };
        // With nothing selected, the toolkit moves focus spatially from the menu's centre (Down landed on "Layout").
        // Start at the first (Down) or last (Up) available entry instead, like other desktop menus.
        Menu.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Key is not (Key.Down or Key.Up) || Menu.Items.OfType<MenuItem>().Any(m => m.IsSelected)) return;
            var entries = Menu.Items.OfType<MenuItem>().Where(m => m.IsEnabled && m.IsVisible).ToList();
            if ((e.Key == Key.Down ? entries.FirstOrDefault() : entries.LastOrDefault()) is not { } first) return;
            first.IsSelected = true;
            first.Focus(NavigationMethod.Directional);
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        // Timer and autosplitter changes while the menu is open: states only, coalesced, never a rebuild.
        app.Changed += OnAppChanged;
        Action<TimerEvent> onTimer = _ => OnAppChanged();
        app.Engine.EventRaised += onTimer;
        window.Closed += (_, _) => { app.Changed -= OnAppChanged; app.Engine.EventRaised -= onTimer; };
    }

    private void OnAppChanged()
    {
        // Raised on any thread (autosplitters run on their own); one pending refresh at a time.
        if (Interlocked.Exchange(ref _refreshPending, 1) == 1) return;
        Dispatcher.UIThread.Post(() =>
        {
            Interlocked.Exchange(ref _refreshPending, 0);
            if (Menu.IsOpen) Refresh(full: false);
        }, DispatcherPriority.Background);
    }

    /// <summary>
    /// Updates enabled states, checkmarks and hotkey labels in place. A full refresh also replaces recent-file lists
    /// whose content changed, but only while their submenu is closed.
    /// </summary>
    internal void Refresh(bool full)
    {
        var engine = _app.Engine;
        foreach (var (item, command) in _timerItems) Set(item, MenuItem.IsEnabledProperty, engine.CanExecute(command));
        bool stopped = engine.Phase == RunPhase.NotRunning;
        foreach (var item in _needsStoppedTimer) Set(item, MenuItem.IsEnabledProperty, stopped);
        SetChecked(_real, engine.TimingMethod == TimingMethod.RealTime);
        SetChecked(_game, engine.TimingMethod == TimingMethod.GameTime);
        if (full) UpdateComparisons();
        foreach (var (item, comparison) in _comparisonItems) SetChecked(item, engine.Comparison == comparison);
        if (!full) { UpdateRecentStates(stopped); return; }
        foreach (var (item, action) in _hotkeyItems)
        {
            var (gesture, tip) = HotkeyLabel(action);
            if (!Equals(item.InputGesture, gesture)) item.InputGesture = gesture;
            ToolTip.SetTip(item, tip);
        }
        UpdateRecent(_recentSplits, _app.Settings.RecentSplits, ref _shownRecentSplits, path => _window.OpenSplitsFileAsync(path));
        UpdateRecent(_recentLayouts, _app.Settings.RecentLayoutFiles, ref _shownRecentLayouts, path => _window.ImportLayoutFileAsync(path));
        UpdateRecentStates(stopped);
    }

    private static void Set<T>(MenuItem item, Avalonia.StyledProperty<T> property, T value)
    {
        if (!EqualityComparer<T>.Default.Equals(item.GetValue(property), value)) item.SetValue(property, value);
    }

    /// <summary>
    /// The active choice gets a check glyph in the icon column (the toolkit's theme draws none for toggle items);
    /// IsChecked carries the state for tests and accessibility.
    /// </summary>
    private static void SetChecked(MenuItem item, bool on)
    {
        if (item.IsChecked == on && (item.Icon is not null) == on) return;
        item.IsChecked = on;
        item.Icon = on ? CheckGlyph() : null;
    }

    private static Control CheckGlyph() => new Avalonia.Controls.Shapes.Path
    {
        Data = Avalonia.Media.Geometry.Parse("M 2.5,8.5 L 6.5,12.5 L 13.5,3.5"), Stroke = Ui.Accent, StrokeThickness = 2,
        StrokeLineCap = Avalonia.Media.PenLineCap.Round, StrokeJoin = Avalonia.Media.PenLineJoin.Round, Width = 16, Height = 16,
    };

    private void UpdateRecent(MenuItem recent, List<string> files, ref List<string> shown, Func<string, Task> open)
    {
        Set(recent, MenuItem.IsEnabledProperty, files.Count > 0);
        if (files.SequenceEqual(shown) || recent.IsSubMenuOpen) return;
        shown = [.. files];
        RecentRebuilds++;
        recent.ItemsSource = shown.Select(f =>
        {
            var item = new MenuItem { Header = Path.GetFileName(f).Replace("_", "__") };
            ToolTip.SetTip(item, f);
            ToolTip.SetShowOnDisabled(item, true);
            item.Click += async (_, _) => await open(f);
            return item;
        }).ToList();
    }

    /// <summary>
    /// The Active Comparison list: Personal Best, the run's custom comparisons, then the generated ones (LiveSplit's
    /// order). Rebuilt only when the list changed and the submenu is closed; comparisons in the quick-switch cycle
    /// (Next/Previous Comparison) say so in their tooltip.
    /// </summary>
    private void UpdateComparisons()
    {
        var all = _app.Engine.Comparisons.ToList();
        var cycle = _app.Engine.QuickSwitchCycle;
        if (all.SequenceEqual(_shownComparisons) && _comparisonItems.Count > 0)
        {
            foreach (var (item, c) in _comparisonItems) ToolTip.SetTip(item, Tip(c, cycle));
            return;
        }
        if (_comparisonMenu.IsSubMenuOpen) return;
        _shownComparisons = all;
        foreach (var (_, c) in _comparisonItems) _items.Remove(Id(c));
        _comparisonItems.Clear();
        var controls = new List<Control>();
        string? previousGroup = null;
        foreach (string c in all)
        {
            string group = c == TimerEngine.PersonalBestComparison ? "pb" : ComparisonNames.IsGenerated(c) ? "generated" : "custom";
            if (previousGroup is not null && group != previousGroup) controls.Add(new Separator());
            previousGroup = group;
            string comparison = c;
            var item = new MenuItem { Header = c.Replace("_", "__") };
            _items[Id(c)] = item;
            item.Name = Id(c);
            item.Classes.Add("choice-comparison");
            item.Click += (_, e) => { e.Handled = true; _app.SelectComparison(comparison); };
            ToolTip.SetTip(item, Tip(c, cycle));
            _comparisonItems.Add((item, c));
            controls.Add(item);
        }
        _comparisonMenu.ItemsSource = controls;
        static string Tip(string c, IReadOnlyList<string> cycle) =>
            ComparisonNames.Describe(c) + (cycle.Contains(c) ? "\nIncluded in Next/Previous Comparison." : "\nNot included in Next/Previous Comparison (Comparison Settings…).");
    }

    private static string Id(string comparison) => ComparisonId(comparison);

    /// <summary>
    /// The menu id of a comparison. Personal Best and the generated comparisons keep their short ids
    /// (timing.comparison.personalbest, …). Custom comparisons get "timing.comparison.custom." plus their full name with
    /// every character other than an ASCII letter or digit written as _XX (its UTF-8 bytes): different names
    /// (case, punctuation, Unicode) always get different ids, and the same name always gets the same id.
    /// </summary>
    internal static string ComparisonId(string comparison)
    {
        if (comparison == TimerEngine.PersonalBestComparison || ComparisonNames.IsGenerated(comparison))
            return "timing.comparison." + new string([.. comparison.ToLowerInvariant().Where(char.IsLetterOrDigit)]);
        var sb = new System.Text.StringBuilder("timing.comparison.custom.");
        foreach (byte b in System.Text.Encoding.UTF8.GetBytes(comparison))
        {
            if (b is >= (byte)'a' and <= (byte)'z' or >= (byte)'A' and <= (byte)'Z' or >= (byte)'0' and <= (byte)'9') sb.Append((char)b);
            else sb.Append('_').Append(b.ToString("X2", System.Globalization.CultureInfo.InvariantCulture));
        }
        return sb.ToString();
    }

    /// <summary>Recent splits cannot be opened during a run; the list stays open and shows them disabled.</summary>
    private void UpdateRecentStates(bool stopped)
    {
        foreach (var item in _recentSplits.Items.OfType<MenuItem>()) Set(item, MenuItem.IsEnabledProperty, stopped);
    }

    /// <summary>
    /// The key shown beside a command: the global hotkey while global hotkeys are on, otherwise the in-window hotkey.
    /// The tooltip names both.
    /// </summary>
    internal (KeyGesture? Gesture, string? Tip) HotkeyLabel(HotkeyAction action)
    {
        string? inWindow = _app.Settings.Hotkeys.GetValueOrDefault(action.ToString());
        string? global = _app.Settings.GlobalHotkeys.Bindings.GetValueOrDefault(action.ToString());
        bool globalOn = _app.Settings.GlobalHotkeys.Enabled && _app.Settings.GlobalHotkeys.Active;
        string? shown = globalOn && !string.IsNullOrWhiteSpace(global) ? global : inWindow;
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(inWindow)) parts.Add("In the timer window: " + inWindow);
        if (!string.IsNullOrWhiteSpace(global)) parts.Add($"Global: {global}{(globalOn ? "" : " (global hotkeys are off)")}");
        return (ToGesture(shown), parts.Count > 0 ? string.Join("\n", parts) : null);
    }

    internal static KeyGesture? ToGesture(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || !HotkeyBinding.TryParse(text, out var binding) || !Enum.TryParse(binding.Key, out Key key)) return null;
        var mods = (binding.Modifiers.HasFlag(HotkeyModifiers.Ctrl) ? KeyModifiers.Control : 0) | (binding.Modifiers.HasFlag(HotkeyModifiers.Shift) ? KeyModifiers.Shift : 0) |
                   (binding.Modifiers.HasFlag(HotkeyModifiers.Alt) ? KeyModifiers.Alt : 0) | (binding.Modifiers.HasFlag(HotkeyModifiers.Super) ? KeyModifiers.Meta : 0);
        return new KeyGesture(key, mods);
    }

    // ---------------------------------------------------------------- builders

    private MenuItem Add(string id, MenuItem item)
    {
        _items.Add(id, item);
        item.Name = id;
        return item;
    }

    private MenuItem Command(string id, string header, Func<Task> action, string? icon = null)
    {
        var item = Add(id, new MenuItem { Header = header, Icon = icon is null ? null : Ui.Icon(icon, 16) });
        item.Click += async (_, e) =>
        {
            e.Handled = true;
            try { await action(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                _app.AddLog($"menu: {header}: {ex.Message}");
                await Dialogs.Message(_window, header.TrimEnd('…'), ex.Message);
            }
        };
        return item;
    }

    private MenuItem Command(string id, string header, Action action, string? icon = null) =>
        Command(id, header, () => { action(); return Task.CompletedTask; }, icon);

    private MenuItem Timer(string id, string header, TimerCommand command, HotkeyAction? hotkey, string? icon)
    {
        var item = Command(id, header, () => _window.RunCommand(command), icon);
        _timerItems.Add((item, command));
        if (hotkey is { } h) _hotkeyItems.Add((item, h));
        return item;
    }

    private MenuItem Radio(string id, string header, string group, Action action)
    {
        var item = Command(id, header, action);
        item.Classes.Add("choice-" + group);
        return item;
    }

    private MenuItem Stopped(MenuItem item)
    {
        _needsStoppedTimer.Add(item);
        ToolTip.SetShowOnDisabled(item, true);
        ToolTip.SetTip(item, "Reset the timer first.");
        return item;
    }

    private MenuItem Sub(string id, string header, string? icon, params Control[] children) =>
        Add(id, new MenuItem { Header = header, Icon = icon is null ? null : Ui.Icon(icon, 16), ItemsSource = children });
}
