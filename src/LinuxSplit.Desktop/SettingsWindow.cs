using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using LinuxSplit.Configuration;
using LinuxSplit.Integration;
using LinuxSplit.Timing;

namespace LinuxSplit.Desktop;

/// <summary>
/// Settings, organised by area (Split Ring design): General, Hotkeys, Desktop, Web Displays, External integrations,
/// Run statistics, Security &amp; permissions. Changes apply and are saved immediately; live status is refreshed while
/// the window is open. Settings that have their own window (layouts, web displays, autosplitters) are linked, not
/// duplicated.
/// </summary>
public sealed partial class SettingsWindow : Window
{
    public static readonly string[] SectionNames = ["General", "Hotkeys", "Comparisons & saving", "Storage", "Desktop", "Web Displays", "External integrations", "Run statistics", "Security & permissions"];
    private readonly AppController _app;
    private readonly ContentControl _content = new();
    private readonly List<Button> _nav = [];
    private readonly List<Action> _refresh = [];
    private readonly DispatcherTimer _timer;
    private List<(string Section, string Text, string Haystack)>? _index;

    /// <summary>For tests: the settings search field and its results ("Setting — Section").</summary>
    internal TextBox SearchBox { get; } = Ui.SearchBox("Search settings");
    internal ListBox SearchResults { get; } = new() { IsVisible = false, MaxHeight = 260 };

    /// <summary>For tests: the section shown.</summary>
    internal string Current { get; private set; } = "";

    /// <summary>For tests: the LAN assistant's command for the selected tool.</summary>
    internal TextBox FirewallCommand { get; } = new() { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, FontFamily = Branding.MonoFont, MinHeight = 70 };

    public SettingsWindow(AppController app, string section = "General")
    {
        _app = app;
        Title = "Settings";
        Width = 940;
        Height = 680;
        MinWidth = 720;
        MinHeight = 480;
        Icon = Branding.WindowIcon();
        var nav = new StackPanel { Spacing = 2 };
        foreach (string name in SectionNames)
        {
            var icon = Ui.Icon(SectionIcon(name), 16);
            icon.Margin = new Thickness(0, 0, 10, 0);
            var b = new Button { Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { icon, new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center } } } }.Classes("nav");
            Avalonia.Automation.AutomationProperties.SetName(b, name);
            b.Click += (_, _) => Show(name);
            _nav.Add(b);
            nav.Children.Add(b);
        }
        SearchBox.TextChanged += (_, _) => Search(SearchBox.Text ?? "");
        SearchBox.KeyDown += (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Down && SearchResults.ItemCount > 0) { SearchResults.SelectedIndex = 0; (SearchResults.ContainerFromIndex(0) as Control)?.Focus(); e.Handled = true; }
            if (e.Key == Avalonia.Input.Key.Enter && SearchResults.ItemCount > 0) { OpenResult(0); e.Handled = true; }
        };
        SearchResults.KeyDown += (_, e) => { if (e.Key == Avalonia.Input.Key.Enter && SearchResults.SelectedIndex >= 0) { OpenResult(SearchResults.SelectedIndex); e.Handled = true; } };
        SearchResults.Tapped += (_, _) => { if (SearchResults.SelectedIndex >= 0) OpenResult(SearchResults.SelectedIndex); };
        var sidebar = new DockPanel
        {
            Width = 230, Margin = new Thickness(0, 0, Ui.Space.Xl, 0),
            Children =
            {
                Ui.Docked(new StackPanel { Spacing = Ui.Space.M, Margin = new Thickness(0, 0, 0, Ui.Space.L), Children = { SearchBox, SearchResults } }, Dock.Top),
                new ScrollViewer { Content = nav },
            },
        };
        var close = Ui.SecondaryButton("Close");
        close.IsCancel = true;
        close.Click += (_, _) => Close();
        var applies = new TextBlock { Text = "Changes apply and are saved immediately.", VerticalAlignment = VerticalAlignment.Center }.Classes("muted");
        Content = new DockPanel
        {
            Children =
            {
                Ui.Docked(new Border { Child = Ui.Footer(applies, close), Margin = new Thickness(-16, Ui.Space.L, -16, -16) }, Dock.Bottom),
                Ui.Docked(sidebar, Dock.Left),
                new ScrollViewer { Content = _content },
            },
        };
        _timer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => { foreach (var r in _refresh) r(); });
        _timer.Start();
        Closed += (_, _) => _timer.Stop();
        app.GlobalHotkeys.StatusChanged += OnHotkeyStatus;
        Closed += (_, _) => app.GlobalHotkeys.StatusChanged -= OnHotkeyStatus;
        Show(SectionNames.Contains(section) ? section : "General");
    }

    private static string SectionIcon(string name) => name switch
    {
        "General" => "Settings", "Hotkeys" => "Hotkeys", "Comparisons & saving" => "PersonalBest", "Desktop" => "AlwaysOnTop",
        "Web Displays" => "Overlay", "External integrations" => "Network", "Run statistics" => "TimeReal", "Storage" => "Backup", _ => "Sandbox",
    };

    /// <summary>
    /// Settings search: every section's labels, options and notes (built once per window, then reused). Sections without
    /// a match are dimmed; the results list opens the section and scrolls to the setting.
    /// </summary>
    internal void Search(string query)
    {
        query = query.Trim();
        if (query.Length == 0)
        {
            SearchResults.IsVisible = false;
            SearchResults.ItemsSource = null;
            foreach (var b in _nav) b.Classes.Remove("dimmed");
            return;
        }
        _index ??= BuildIndex();
        var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var hits = _index.Where(e => words.All(w => e.Haystack.Contains(w, StringComparison.OrdinalIgnoreCase))).ToList();
        for (int i = 0; i < _nav.Count; i++)
        {
            bool any = hits.Any(h => h.Section == SectionNames[i]) || SectionNames[i].Contains(query, StringComparison.OrdinalIgnoreCase);
            if (any) _nav[i].Classes.Remove("dimmed"); else if (!_nav[i].Classes.Contains("dimmed")) _nav[i].Classes.Add("dimmed");
        }
        _hits = hits.Take(30).ToList();
        SearchResults.ItemsSource = _hits.Count == 0 ? ["No matching settings"] : _hits.Select(h => $"{Shorten(h.Text)} — {h.Section}").ToList();
        SearchResults.IsEnabled = _hits.Count > 0;
        SearchResults.IsVisible = true;
    }

    private List<(string Section, string Text, string Haystack)> _hits = [];

    private static string Shorten(string text) => text.Length <= 60 ? text : text[..57] + "…";

    private void OpenResult(int index)
    {
        if (index < 0 || index >= _hits.Count) return;
        var (section, text, _) = _hits[index];
        Show(section);
        Dispatcher.UIThread.Post(() =>
        {
            if (_content.Content is not Control page) return;
            var target = page.GetLogicalDescendants().OfType<Control>().FirstOrDefault(c => TextOf(c) == text);
            target?.BringIntoView();
            (target is CheckBox or TextBox ? target : target?.Parent as Control)?.Focus(Avalonia.Input.NavigationMethod.Tab);
        }, DispatcherPriority.Loaded);
    }

    private static string? TextOf(Control c) => c switch
    {
        TextBlock t when t.Parent is not Button and not CheckBox => t.Text,
        CheckBox { Content: string s } => s,
        _ => null,
    };

    private List<(string, string, string)> BuildIndex()
    {
        var saved = _refresh.ToList();
        string current = Current;
        var index = new List<(string, string, string)>();
        foreach (string name in SectionNames)
        {
            var page = Build(name);
            foreach (var c in page.GetLogicalDescendants().OfType<Control>())
            {
                if (TextOf(c) is not { Length: > 1 } text) continue;
                string tip = ToolTip.GetTip(c) as string ?? "";
                index.Add((name, text, text + " " + tip));
            }
        }
        // The pages built for the index are thrown away; the shown page is rebuilt (it may share controls).
        _refresh.Clear();
        _refresh.AddRange(saved);
        Show(current);
        return index;
    }

    private void OnHotkeyStatus() => Dispatcher.UIThread.Post(() => { foreach (var r in _refresh) r(); });

    /// <summary>Shows a section (also for tests).</summary>
    internal void Show(string name)
    {
        Current = name;
        _refresh.Clear();
        for (int i = 0; i < _nav.Count; i++) Ui.Select(_nav[i], SectionNames[i] == name);
        _content.Content = Build(name);
        foreach (var r in _refresh) r();
    }

    private Control Build(string name)
    {
        return name switch
        {
            "Hotkeys" => Hotkeys(),
            "Desktop" => DesktopSection(),
            "Comparisons & saving" => ComparisonsSection(),
            "Storage" => StorageSection(),
            "Web Displays" => WebDisplays(),
            "External integrations" => Integrations(),
            "Run statistics" => Statistics(),
            "Security & permissions" => Security(),
            _ => General(),
        };
    }

    // ---------------------------------------------------------------- helpers

    private void Save() => _app.SaveSettings();

    private StackPanel Page(string title, string intro, params Control[] parts)
    {
        var page = new StackPanel { Spacing = Ui.Space.Section, Margin = new Thickness(0, 0, 12, 12) };
        var head = new DockPanel();
        if (SectionReset(title) is { } reset)
        {
            var button = new Button { Content = "Reset to defaults…", VerticalAlignment = VerticalAlignment.Center }.Classes("tool", "danger");
            ToolTip.SetTip(button, reset.What);
            button.Click += async (_, _) =>
            {
                if (!await Dialogs.Ask(this, $"Reset {title} settings?", reset.What + " Other settings are not changed.", "Reset", "Cancel")) return;
                reset.Apply();
                Save();
                Show(title);
            };
            head.Children.Add(Ui.Docked(button, Dock.Right));
        }
        head.Children.Add(Ui.Title(title));
        page.Children.Add(head);
        if (intro.Length > 0) page.Children.Add(new TextBlock { Text = intro, TextWrapping = TextWrapping.Wrap }.Classes("muted"));
        page.Children.AddRange(parts);
        return page;
    }

    /// <summary>Section resets (with confirmation): only plain preferences, never files, tokens or desktop integration.</summary>
    private (string What, Action Apply)? SectionReset(string section)
    {
        var defaults = new AppSettings();
        return section switch
        {
            "General" => ("Sets the redraw rate back to 30 FPS.", () => _app.Settings.Fps = defaults.Fps),
            "Hotkeys" => ("Restores the default in-window hotkeys (Space, R, U, K, P, …). Global hotkeys are kept.", () => _app.Settings.Hotkeys = new Dictionary<string, string>(defaults.Hotkeys)),
            "Comparisons & saving" => ("Restores LiveSplit's Next/Previous Comparison choices, Simple Sum of Best off, asking before updating times and no automatic saving. The active comparison is kept.",
                () =>
                {
                    _app.UpdateComparisonSettings(c =>
                    {
                        c.QuickSwitch = [.. defaults.Comparisons.QuickSwitch];
                        c.QuickSwitchExcluded = [];
                        c.SimpleSumOfBest = defaults.Comparisons.SimpleSumOfBest;
                    });
                    _app.Settings.Splits = new SplitsSaveSettings();
                }),
            _ => null,
        };
    }

    private static Border Group(string title, params Control[] rows)
    {
        var panel = new StackPanel { Spacing = 10 };
        panel.Children.AddRange(rows);
        return Ui.Panel(panel, title);
    }

    private static Control Note(string text) => new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 12 }.Classes("muted");

    private CheckBox Toggle(string text, bool value, Action<bool> set, string? description = null)
    {
        var box = new CheckBox { Content = text, IsChecked = value };
        if (description is not null) ToolTip.SetTip(box, description);
        box.IsCheckedChanged += (_, _) => { set(box.IsChecked == true); Save(); };
        return box;
    }

    /// <summary>An input with a small "Reset" button that restores its default value.</summary>
    private static Control WithReset(Control input, Action reset)
    {
        var button = new Button { Content = "Reset", Margin = new Thickness(Ui.Space.M, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center }.Classes("link");
        ToolTip.SetTip(button, "Restore the default value");
        button.Click += (_, _) => reset();
        return new StackPanel { Orientation = Orientation.Horizontal, Children = { input, button } };
    }

    private static Control Row(string label, Control input, string? note = null)
    {
        var dock = new DockPanel();
        dock.Children.Add(Ui.Docked(new TextBlock { Text = label, Width = 210, VerticalAlignment = VerticalAlignment.Center }, Dock.Left));
        dock.Children.Add(input);
        if (note is null) return dock;
        return new StackPanel { Spacing = 2, Children = { dock, new TextBlock { Text = note, Margin = new Thickness(210, 0, 0, 0), TextWrapping = TextWrapping.Wrap, FontSize = 12 }.Classes("muted") } };
    }

    /// <summary>A status line (pill + text) refreshed every second.</summary>
    private Control Status(Func<(string Pill, string Kind, string Text)> get)
    {
        var pillText = new TextBlock();
        var pill = new Border { Child = pillText }.Classes("pill");
        var text = new TextBlock { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
        _refresh.Add(() =>
        {
            var (p, kind, t) = get();
            pillText.Text = p;
            foreach (string k in new[] { "ok", "warn", "bad" }) pill.Classes.Remove(k);
            pill.Classes.Add(kind);
            text.Text = t;
        });
        return new DockPanel { Children = { Ui.Docked(pill, Dock.Left), text } };
    }

    private TextBlock Live(Func<string> get)
    {
        var t = new TextBlock { TextWrapping = TextWrapping.Wrap };
        _refresh.Add(() => t.Text = get());
        return t;
    }

    private async Task Copy(string text)
    {
        if (Clipboard is { } c) await Avalonia.Input.Platform.ClipboardExtensions.SetTextAsync(c, text);
    }

    /// <summary>A secret shown masked, with Show, Copy and Regenerate.</summary>
    private Control Token(string label, Func<string> get, Action<string> set)
    {
        var box = new TextBox { IsReadOnly = true, FontFamily = Branding.MonoFont, PasswordChar = '•' };
        _refresh.Add(() => { if (box.Text != get()) box.Text = get(); });
        var show = Ui.SecondaryButton("Show");
        show.Click += (_, _) => { box.PasswordChar = box.PasswordChar == '\0' ? '•' : '\0'; show.Content = box.PasswordChar == '\0' ? "Hide" : "Show"; };
        var copy = Ui.SecondaryButton("Copy");
        copy.Click += async (_, _) => await Copy(get());
        var regen = Ui.SecondaryButton("New token");
        regen.Click += async (_, _) =>
        {
            if (!await Dialogs.Ask(this, "New token", "Clients using the current token must be given the new one. Continue?")) return;
            set(Access.NewToken());
            Save();
            box.Text = get();
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(8, 0, 0, 0), Children = { show, copy, regen } };
        return Row(label, new DockPanel { Children = { Ui.Docked(buttons, Dock.Right), box } });
    }

    private static NumericUpDown Port(int value) => new() { Value = value, Minimum = 1024, Maximum = 65535, Increment = 1, FormatString = "0", Width = 140, HorizontalAlignment = HorizontalAlignment.Left };

    private MainWindow? Main => (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow as MainWindow;

    // ---------------------------------------------------------------- sections

    private Control General()
    {
        var s = _app.Settings;
        var fps = new NumericUpDown { Value = s.Fps, Minimum = 1, Maximum = 240, Increment = 5, FormatString = "0", Width = 140, HorizontalAlignment = HorizontalAlignment.Left };
        fps.ValueChanged += (_, _) => { s.Fps = (int)(fps.Value ?? 30); Save(); };
        var (method, buttons) = Ui.Segments("Real time", "Game time");
        void Mark() { Ui.Select(buttons[0], _app.Engine.TimingMethod == TimingMethod.RealTime); Ui.Select(buttons[1], _app.Engine.TimingMethod == TimingMethod.GameTime); }
        buttons[0].Click += (_, _) => { _app.SetTimingMethod(TimingMethod.RealTime); Mark(); };
        buttons[1].Click += (_, _) => { _app.SetTimingMethod(TimingMethod.GameTime); Mark(); };
        Mark();
        return Page("General", "Basic timer behaviour. Layouts, splits and autosplitters have their own windows in the timer's menu.",
            Group("Timer",
                Row("Redraw rate (FPS)", WithReset(fps, () => fps.Value = 30), "Default 30. Lower values save CPU and GPU. Timing accuracy is not affected."),
                Row("Timing method", method)),
            Group("Configuration",
                Note($"Configuration folder: {_app.Store.Root}"),
                Note("Layouts & Backups and configuration export/import are in the timer menu → Layouts.")));
    }

    private Control Hotkeys()
    {
        var s = _app.Settings;
        var g = s.GlobalHotkeys;
        var local = new StackPanel { Spacing = 6 };
        var localError = new TextBlock { Foreground = Ui.Error, TextWrapping = TextWrapping.Wrap };
        foreach (var action in Enum.GetValues<HotkeyAction>())
        {
            var box = new TextBox { Text = s.Hotkeys.GetValueOrDefault(action.ToString(), ""), PlaceholderText = "not bound", Width = 220, HorizontalAlignment = HorizontalAlignment.Left };
            box.LostFocus += (_, _) =>
            {
                string text = box.Text?.Trim() ?? "";
                if (text.Length > 0 && !HotkeyBinding.TryParse(text, out _)) { localError.Text = $"'{text}' is not a valid key (examples: Space, R, Ctrl+R, NumPad1, F5)."; return; }
                s.Hotkeys[action.ToString()] = text;
                var problems = HotkeyBindings.Parse(s.Hotkeys).Problems;
                localError.Text = string.Join(" ", problems.Select(p => p.Message));
                Save();
            };
            local.Children.Add(Row(HotkeyBindings.Describe(action), box));
        }

        var global = new StackPanel { Spacing = 6 };
        var globalError = new TextBlock { Foreground = Ui.Error, TextWrapping = TextWrapping.Wrap };
        var triggers = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12 }.Classes("muted");
        foreach (var action in Enum.GetValues<HotkeyAction>())
        {
            var box = new TextBox { Text = g.Bindings.GetValueOrDefault(action.ToString(), ""), PlaceholderText = "not bound", Width = 220, HorizontalAlignment = HorizontalAlignment.Left };
            box.LostFocus += (_, _) =>
            {
                string text = box.Text?.Trim() ?? "";
                if (text.Length > 0 && !HotkeyBinding.TryParse(text, out _)) { globalError.Text = $"'{text}' is not a valid key (examples: NumPad1, F5, Ctrl+Shift+S)."; return; }
                g.Bindings[action.ToString()] = text;
                globalError.Text = string.Join(" ", HotkeyBindings.Parse(g.Bindings).Problems.Select(p => p.Message));
                Save();
            };
            global.Children.Add(Row(HotkeyBindings.Describe(action), box));
        }
        var apply = Ui.Primary("Apply global hotkeys");
        apply.Click += async (_, _) => { Save(); await _app.GlobalHotkeys.ApplyAsync(); };
        var enable = Toggle("Use global hotkeys (work while other windows, e.g. the game, have focus)", g.Enabled, v => { g.Enabled = v; _ = _app.GlobalHotkeys.ApplyAsync(); });
        var active = Toggle("Active (Toggle Global Hotkeys switches this; when off, only that hotkey works)", g.Active, v => g.Active = v);
        _refresh.Add(() =>
        {
            if (active.IsChecked != g.Active) active.IsChecked = g.Active;
            var st = _app.GlobalHotkeys.Status;
            triggers.Text = st.Triggers is { Count: > 0 } t ? "Keys assigned by the desktop: " + string.Join(", ", t.Select(kv => $"{HotkeyBindings.Describe(kv.Key)} = {(kv.Value.Length > 0 ? kv.Value : "none")}")) : "";
        });
        return Page("Hotkeys", "In-window hotkeys work while the timer window has focus. Global hotkeys work everywhere; the desktop decides which keys it allows.",
            Group("Global hotkeys",
                enable, active,
                Status(() =>
                {
                    var st = _app.GlobalHotkeys.Status;
                    string kind = st.State switch { GlobalHotkeyState.Active => "ok", GlobalHotkeyState.Off or GlobalHotkeyState.Starting or GlobalHotkeyState.Partial => "warn", _ => "bad" };
                    return (st.State.ToString(), kind, st.Message + (st.Backend.Length > 0 ? $" ({st.Backend})" : ""));
                }),
                triggers,
                Note("KDE Plasma (Wayland): LinuXSplit asks through the desktop's global shortcuts portal; Plasma shows a dialog where you confirm or change " +
                     "the keys, and you can change them later in System Settings → Shortcuts. X11: keys are grabbed directly; a key used by another application " +
                     "is reported. No root rights or keyboard device access are used. A held key acts once."),
                global, globalError, apply),
            Group("In-window hotkeys", local, localError));
    }

    private Control DesktopSection()
    {
        var s = _app.Settings;
        var d = s.Desktop;
        var top = Toggle("Always on top", s.Window.AlwaysOnTop, v => { s.Window.AlwaysOnTop = v; Main?.ApplyWindowOptions(); });
        var tray = Toggle("Show a tray icon", d.TrayIcon, v => { d.TrayIcon = v; Main?.Tray?.Apply(); });
        var minTray = Toggle("Minimise to the tray (needs the tray icon)", d.MinimizeToTray, v => d.MinimizeToTray = v);
        var launchMin = Toggle("Start minimised", d.LaunchMinimized, v =>
        {
            d.LaunchMinimized = v;
            if (d.StartWithSession) TrySet(() => DesktopIntegration.SetAutostart(true, v));
        });
        var autostart = Toggle("Start LinuXSplit when I log in", d.StartWithSession && DesktopIntegration.AutostartEnabled, v =>
        {
            d.StartWithSession = v;
            TrySet(() => DesktopIntegration.SetAutostart(v, d.LaunchMinimized));
        }, $"Writes or removes {DesktopIntegration.AutostartPath}");
        var launcher = Ui.SecondaryButton(DesktopIntegration.LauncherInstalled ? "Update launcher" : "Install launcher");
        launcher.Click += (_, _) => TrySet(() =>
        {
            using var stream = Avalonia.Platform.AssetLoader.Open(Branding.IconUri);
            using var ms = new MemoryStream();
            stream.CopyTo(ms);
            DesktopIntegration.InstallLauncher(ms.ToArray());
            launcher.Content = "Update launcher";
        });
        var removeLauncher = Ui.SecondaryButton("Remove launcher");
        removeLauncher.Click += (_, _) => TrySet(() => { DesktopIntegration.RemoveLauncher(); launcher.Content = "Install launcher"; });
        return Page("Desktop", "How the timer window behaves on your desktop. Everything here is off by default.",
            Group("Timer window",
                top,
                Live(() => _app.TopmostOverride is { } o ? $"Toggled {(o ? "on" : "off")} by the hotkey for this session."
                    : _app.Layout.AlwaysOnTop switch { Layout.WindowTopmost.Always => "The current layout always keeps the timer on top.", Layout.WindowTopmost.Never => "The current layout never keeps the timer on top.", _ => "" }),
                Note("Position and size are remembered. If a monitor is disconnected, the timer opens on a connected screen instead. " +
                     "KDE Plasma Wayland: LinuXSplit runs through XWayland, where KWin honours always-on-top and saved positions."),
                Note("Mouse pass-through while running is a layout setting (Layout Editor → Layout settings), like in LiveSplit. It works on X11 and XWayland " +
                     "(KDE Plasma Wayland) and on Windows; elsewhere the timer stays clickable.")),
            Group("Tray and session", tray, minTray, launchMin, autostart,
                Live(() => Main?.Tray?.Error ?? "")),
            Group("Application launcher",
                Note($"Adds LinuXSplit to your application menu with its icon ({DesktopIntegration.LauncherPath}). This also gives the global shortcuts " +
                     "portal a known application. Nothing system-wide is changed and no file types are associated."),
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { launcher, removeLauncher } }));
    }

    private void TrySet(Action action)
    {
        try { action(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _ = Dialogs.Message(this, "Could not change desktop files", ex.Message); }
    }

    private Control WebDisplays()
    {
        var web = _app.Settings.Web;
        if (FirewallCommand.Parent is Panel previous) previous.Children.Remove(FirewallCommand); // reused when the section is shown again
        var open = Ui.SecondaryButton("Open Web Displays…");
        open.Click += (_, _) => new WebDisplayWindow(_app).Show(this);
        var addresses = LanAssistant.Addresses();
        var source = new TextBox { Text = addresses.FirstOrDefault()?.Network ?? "192.168.1.0/24", Width = 260, HorizontalAlignment = HorizontalAlignment.Left, PlaceholderText = "192.168.1.50 or 192.168.1.0/24" };
        var tools = LanAssistant.DetectFirewalls();
        string[] names = ["ufw", "firewalld", "nftables", "windows"];
        var tool = new ComboBox { ItemsSource = names, SelectedItem = tools.FirstOrDefault(t => t.Active == true)?.Name ?? tools.FirstOrDefault(t => t.Installed)?.Name ?? "ufw", Width = 160 };
        var includeIntegrations = new CheckBox { Content = "Also the LiveSplit Server and integration API ports (only if you enabled their LAN access)" };
        var error = new TextBlock { Foreground = Ui.Error };
        void Update()
        {
            var ports = new List<int> { web.Port, web.ThemePort };
            if (includeIntegrations.IsChecked == true) ports.AddRange([_app.Settings.LiveSplitServer.Port, _app.Settings.Integration.Port]);
            try
            {
                FirewallCommand.Text = LanAssistant.Commands(ports, source.Text ?? "", "LinuXSplit web displays")[(string)tool.SelectedItem!];
                error.Text = "";
            }
            catch (ArgumentException ex) { FirewallCommand.Text = ""; error.Text = ex.Message; }
        }
        source.TextChanged += (_, _) => Update();
        tool.SelectionChanged += (_, _) => Update();
        includeIntegrations.IsCheckedChanged += (_, _) => Update();
        var copy = Ui.SecondaryButton("Copy command");
        copy.Click += async (_, _) => await Copy(FirewallCommand.Text ?? "");
        Update();
        return Page("Web Displays", "Browser and OBS overlays. Displays, themes and the server itself are managed in the Web Displays window.",
            Group("Server", open,
                Status(() =>
                {
                    var server = _app.WebServer;
                    if (!server.Running) return ("Off", "warn", web.Enabled ? $"Not running: {server.LastError}" : "The display server is off (Web Displays → Start).");
                    return ("On", "ok", $"Displays on port {web.Port}, themes on port {web.ThemePort}, {(server.ListeningOnLan ? "reachable from the local network" : "this computer only")}.");
                })),
            Group("Dual-PC streaming (LAN setup)",
                Note("To show displays in OBS on another computer: turn on LAN access in Web Displays, allow the two ports below in this computer's firewall " +
                     "for the streaming PC, then add the LAN address of a display as a Browser Source there. LinuXSplit never changes firewall or router " +
                     "settings itself and never asks for administrator rights; you run the command yourself if you choose to."),
                Row("Ports (TCP)", Live(() => $"{web.Port} (displays) and {web.ThemePort} (themes)")),
                Row("This computer's addresses", new TextBlock { Text = addresses.Count == 0 ? "no network address found" : string.Join(", ", addresses.Select(a => $"{a.Address} ({a.Interface})")), TextWrapping = TextWrapping.Wrap }),
                Row("Firewalls found", new TextBlock { Text = tools.Count == 0 ? "none detected" : string.Join(", ", tools.Where(t => t.Installed).Select(t => t.Name + (t.Active switch { true => " (active)", false => " (inactive)", _ => "" }))) is { Length: > 0 } f ? f : "none of ufw, firewalld, nftables", TextWrapping = TextWrapping.Wrap }),
                Row("Allow from", source, "The streaming PC's address, or your whole local network."),
                Row("Firewall", tool),
                includeIntegrations, FirewallCommand, error, copy,
                Status(() =>
                {
                    var server = _app.WebServer;
                    if (server.LastRemoteClient is { } r)
                        return ("Verified", "ok", $"A display was loaded from {r.Address} on port {r.Port} at {r.At.LocalDateTime:t}: the firewall lets it through.");
                    if (server.Running && server.ListeningOnLan)
                        return ("Listening", "warn", "Listening on the local network. No other computer has connected yet; open a display URL on the streaming PC to verify.");
                    return ("Local only", "warn", "LAN access is off: only this computer can open displays.");
                }),
                Note("Troubleshooting: docs/lan-setup.md (ports, firewall checks, OBS Browser Source settings).")));
    }

    private Control Integrations()
    {
        var ls = _app.Settings.LiveSplitServer;
        var api = _app.Settings.Integration;
        var lsPort = Port(ls.Port);
        lsPort.ValueChanged += (_, _) => { ls.Port = (int)(lsPort.Value ?? 16834); Save(); if (ls.Enabled) _app.ApplyLiveSplitServer(); };
        var lsLocal = new ComboBox { ItemsSource = new[] { ClientPermission.Control, ClientPermission.Read, ClientPermission.None }, SelectedItem = ls.LocalPermission, Width = 160 };
        lsLocal.SelectionChanged += (_, _) => { if (lsLocal.SelectedItem is ClientPermission p) { ls.LocalPermission = p; Save(); } };
        var lsLan = new ComboBox { ItemsSource = new[] { ClientPermission.Read, ClientPermission.None }, SelectedItem = ls.LanPermission, Width = 160 };
        lsLan.SelectionChanged += (_, _) => { if (lsLan.SelectedItem is ClientPermission p) { ls.LanPermission = p; Save(); } };
        var lsLanAccess = LanToggle("Allow connections from the local network", () => ls.AllowLan, v => ls.AllowLan = v, () => { if (ls.Enabled) _app.ApplyLiveSplitServer(); },
            "LAN clients can read the timer (if allowed below). Controlling it from another computer always needs the token (\"auth <token>\"). Continue?");

        var apiPort = Port(api.Port);
        apiPort.ValueChanged += (_, _) => { api.Port = (int)(apiPort.Value ?? 27458); Save(); if (api.Enabled) _app.ApplyIntegrationServer(); };
        var apiLocal = new ComboBox { ItemsSource = new[] { ClientPermission.Read, ClientPermission.None }, SelectedItem = api.LocalPermission == ClientPermission.Control ? ClientPermission.Read : api.LocalPermission, Width = 160 };
        apiLocal.SelectionChanged += (_, _) => { if (apiLocal.SelectedItem is ClientPermission p) { api.LocalPermission = p; Save(); } };
        var apiLanAccess = LanToggle("Allow connections from the local network", () => api.AllowLan, v => api.AllowLan = v, () => { if (api.Enabled) _app.ApplyIntegrationServer(); },
            "LAN clients need the read token to read and the control token to control. Continue?");

        return Page("External integrations", "For speedrunning tools, stream bots and other applications. Both are off by default and listen on this computer only.",
            Group("LiveSplit Server (compatible)",
                Toggle("Enable the LiveSplit Server", ls.Enabled, v => { ls.Enabled = v; _app.ApplyLiveSplitServer(); }),
                Status(() => _app.LiveSplitServer.Running
                    ? ("On", "ok", $"Port {_app.LiveSplitServer.Port}, {(_app.LiveSplitServer.ListeningOnLan ? "local network" : "this computer only")}. {_app.LiveSplitServer.Clients.Count} client(s).")
                    : ls.Enabled ? ("Error", "bad", _app.LiveSplitServer.Error ?? "Not running.") : ("Off", "warn", "Off.")),
                Live(() => string.Join("\n", _app.LiveSplitServer.Clients.Select(c => $"{c.Endpoint} · {c.Permission} · {c.Commands} commands, {c.Refused} refused · last: {c.LastCommand}"))),
                Row("Port", lsPort, "16834 is LiveSplit's default; tools expect it."),
                Row("Clients on this computer may", lsLocal, "Control: LiveSplit tools on this computer work without setup (they cannot authenticate)."),
                lsLanAccess,
                Row("LAN clients may (without token)", lsLan, "Timer control from the LAN always needs the token."),
                Token("Control token", () => ls.ControlToken, t => ls.ControlToken = t),
                Note("Commands: LiveSplit's starttimer, split, unsplit, skipsplit, pause, resume, reset, game time, comparison and timing method commands and " +
                     "its get… queries. Legacy LAN clients cannot authenticate, so they get read-only access at most. See docs/integrations.md.")),
            Group("Integration API (JSON / WebSocket, version 1)",
                Toggle("Enable the integration API", api.Enabled, v => { api.Enabled = v; _app.ApplyIntegrationServer(); }),
                Status(() => _app.IntegrationServer.Running
                    ? ("On", "ok", $"http://{(_app.IntegrationServer.ListeningOnLan ? "<this computer>" : "127.0.0.1")}:{_app.IntegrationServer.Port}/api/v1 · {_app.IntegrationServer.Clients.Count} WebSocket client(s).")
                    : api.Enabled ? ("Error", "bad", _app.IntegrationServer.Error ?? "Not running.") : ("Off", "warn", "Off.")),
                Row("Port", apiPort),
                Row("Clients on this computer may", apiLocal, "Read without a token; control always needs the control token."),
                apiLanAccess,
                Token("Read token", () => api.ReadToken, t => api.ReadToken = t),
                Token("Control token", () => api.ControlToken, t => api.ControlToken = t),
                Note("State, events with stable ids, statistics, and control. Example clients and the protocol: docs/integrations.md.")));
    }

    /// <summary>LAN access needs explicit approval each time it is switched on.</summary>
    private Control LanToggle(string text, Func<bool> get, Action<bool> set, Action apply, string warning)
    {
        var box = new CheckBox { Content = text, IsChecked = get() };
        box.IsCheckedChanged += async (_, _) =>
        {
            bool want = box.IsChecked == true;
            if (want == get()) return;
            if (want && !await Dialogs.Ask(this, "Allow LAN access", warning + "\n\nYour firewall may also need to allow the port (Settings → Web Displays shows how).", "Allow", "Cancel"))
            {
                box.IsChecked = false;
                return;
            }
            set(want);
            Save();
            apply();
        };
        return box;
    }

    private Control ComparisonsSection()
    {
        var c = _app.Settings.Comparisons;
        var quick = new StackPanel { Spacing = 6 };
        foreach (string name in new[] { Timing.ComparisonNames.PersonalBest }.Concat(Timing.ComparisonNames.Generated))
        {
            string n = name;
            var box = new CheckBox { Content = n, IsChecked = c.QuickSwitch.Contains(n) };
            ToolTip.SetTip(box, Timing.ComparisonNames.Describe(n));
            box.IsCheckedChanged += (_, _) => _app.UpdateComparisonSettings(cs =>
            {
                cs.QuickSwitch.Remove(n);
                if (box.IsChecked == true) cs.QuickSwitch.Add(n);
            });
            quick.Children.Add(box);
        }
        var customs = _app.Engine.Run.CustomComparisons.ToList();
        foreach (string name in customs)
        {
            string n = name;
            var box = new CheckBox { Content = n + " (custom)", IsChecked = !c.QuickSwitchExcluded.Contains(n) };
            box.IsCheckedChanged += (_, _) => _app.UpdateComparisonSettings(cs =>
            {
                cs.QuickSwitchExcluded.Remove(n);
                if (box.IsChecked != true) cs.QuickSwitchExcluded.Add(n);
            });
            quick.Children.Add(box);
        }
        var sp = _app.Settings.Splits;
        return Page("Comparisons & saving",
            "Which comparisons Next and Previous Comparison switch between, how the Sum of Best is calculated, and what happens to your timing records when a run is reset.",
            Group("Next / Previous Comparison",
                Note("Every comparison can always be chosen in Timing → Active Comparison. These take part in Next/Previous Comparison (hotkeys and menu). " +
                     "LiveSplit's defaults are Personal Best, Best Segments and Average Segments plus all custom comparisons."),
                quick,
                Live(() => $"Currently: {_app.Engine.Comparison}. Cycle: {string.Join(" → ", _app.Engine.QuickSwitchCycle)}.")),
            Group("Sum of Best",
                Toggle("Simple Sum of Best", c.SimpleSumOfBest, v => _app.UpdateComparisonSettings(cs => cs.SimpleSumOfBest = v),
                    "Off (LiveSplit's default): combined segment times from skipped splits can lower the Sum of Best. On: only best segments and the Personal Best count."),
                Note("Affects the Sum of Best, the Best Segments comparison and possible time save.")),
            Group("When a run is reset",
                Toggle("Ask before updating times", sp.AskBeforeUpdatingTimes, v => sp.AskBeforeUpdatingTimes = v,
                    "LiveSplit's \"Warn on reset if better times\": when the attempt beat a best segment or the Personal Best, a reset from the menu or a hotkey asks first."),
                Note("Update times records the attempt (attempt history, segment history, best segments, Personal Best). Discard resets without recording it. " +
                     "Resets from an autosplitter or a remote tool record the attempt without asking, as in LiveSplit."),
                Toggle("Save the splits file automatically after each recorded attempt", sp.AutoSave, v => sp.AutoSave = v,
                    "Only for a splits file LinuXSplit has saved before (the previous version is backed up first). Otherwise use Save Splits; LinuXSplit always keeps a recovery copy."),
                Note("Without automatic saving, recorded attempts stay in LinuXSplit's recovery copy until you save; you are asked before unsaved splits are closed.")));
    }

    private Control Statistics()
    {
        var st = _app.Settings.Statistics;
        var rollover = new TextBox { Text = st.RolloverTime, Width = 100, HorizontalAlignment = HorizontalAlignment.Left };
        var error = new TextBlock { Foreground = Ui.Error };
        rollover.LostFocus += (_, _) =>
        {
            if (!TimeOnly.TryParseExact(rollover.Text?.Trim(), "HH:mm", out _)) { error.Text = "Use HH:mm, e.g. 06:00."; return; }
            error.Text = "";
            st.RolloverTime = rollover.Text!.Trim();
            Save();
        };
        var reset = Ui.SecondaryButton("Clear today's statistics");
        reset.Click += async (_, _) => { if (await Dialogs.Ask(this, "Clear statistics", "Clear today's statistics for all runs?")) _app.Statistics.ResetToday(); };
        return Page("Run statistics", "Counted once by LinuXSplit from the timer's events and saved immediately, so OBS refreshes, several displays and restarts show the same numbers.",
            Group("Statistics",
                Toggle("Count run statistics", st.Enabled, v => st.Enabled = v),
                Row("New day starts at", rollover, "Local time. 06:00 keeps a session that runs past midnight in one day."),
                error,
                Live(() =>
                {
                    var s = _app.Statistics.Snapshot(_app.Engine.Run.GameName, _app.Engine.Run.CategoryName);
                    string last = s.Run.LastResetSplitName.Length > 0 ? $"; last reset at {Layout.Subsplits.DisplayName(s.Run.LastResetSplitName)}" : "";
                    return $"Today ({s.Day}), {_app.Engine.Run.GameName} {_app.Engine.Run.CategoryName}: {s.Run.Attempts} attempts, {s.Run.Resets} resets, " +
                           $"{s.Run.Completed} completed, {s.Run.PersonalBests} PBs{last}.\nAll games today: {s.AllGames.Attempts} attempts, {s.AllGames.Resets} resets, {s.AllGames.Completed} completed.";
                }),
                Note("Available to web themes (LinuXSplit.stats) and the integration API (/api/v1/stats)."),
                reset));
    }

    private Control Security()
    {
        var s = _app.Settings;
        return Page("Security & permissions", "What other programs and computers can reach. Everything is off or local by default.",
            Group("Overview",
                Live(() =>
                {
                    var lines = new List<string>
                    {
                        $"Web Displays: {(s.Web.Enabled ? (s.Web.AllowLan ? "on, local network (read-only displays, sandboxed themes)" : "on, this computer only") : "off")}.",
                        $"LiveSplit Server: {(s.LiveSplitServer.Enabled ? (s.LiveSplitServer.AllowLan ? $"on, local network — LAN clients: {s.LiveSplitServer.LanPermission} without token, control only with the token" : "on, this computer only") : "off")}; " +
                        $"clients on this computer: {s.LiveSplitServer.LocalPermission}.",
                        $"Integration API: {(s.Integration.Enabled ? (s.Integration.AllowLan ? "on, local network — tokens required" : "on, this computer only") : "off")}; control always needs the control token.",
                        $"Global hotkeys: {(s.GlobalHotkeys.Enabled ? "on" : "off")} — through the desktop portal or X11, never keyboard devices or root.",
                    };
                    return string.Join("\n", lines);
                }),
                Note("Timer control from another computer always needs a token; there is no unauthenticated remote control. Web pages cannot read the integration " +
                     "API without a token. Displays and themes never control the timer. Tokens are not included in configuration exports.")),
            Group("Tokens",
                Token("LiveSplit Server control", () => s.LiveSplitServer.ControlToken, t => s.LiveSplitServer.ControlToken = t),
                Token("Integration read", () => s.Integration.ReadToken, t => s.Integration.ReadToken = t),
                Token("Integration control", () => s.Integration.ControlToken, t => s.Integration.ControlToken = t)));
    }
}
