using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using LinuxSplit.Configuration;
using R = LinuxSplit.Configuration.AutosplitterModeResolver;

namespace LinuxSplit.Desktop;

/// <summary>
/// Autosplitter Mode Manager (Split Ring design). Left: the modes for the chosen scope (default, this game, this
/// category) with SELECTED (configured), ACTIVE (effective) and PENDING (waits for reset) markers. Main: engine
/// status and the autosplitter panel (script, settings, log). All changes go through <see cref="AppController"/>'s
/// Mode Manager; this window has no lifecycle logic of its own.
/// </summary>
public sealed class ModeWindow : Window
{
    private static readonly (AutosplitterMode Mode, string Icon, string Name, string Description)[] ModeCards =
    [
        (AutosplitterMode.Automatic, "ModeAutomatic", "Automatic", "Find a compatible autosplitter"),
        (AutosplitterMode.Asl, "ModeAsl", "Legacy ASL", "LiveSplit .asl scripts, unmodified"),
        (AutosplitterMode.Wasm, "ModeWasm", "WebAssembly", "Sandboxed .wasm autosplitters"),
        (AutosplitterMode.Visual, "ModeVisual", "Visual", "Recognises the game picture; capture starts only after you allow it"),
        (AutosplitterMode.Manual, "ModeManual", "Manual", "Hotkeys only"),
    ];

    private readonly AppController _app;
    private readonly Dictionary<AutosplitterMode, (Button Card, StackPanel Badges)> _cards = [];
    private readonly Button[] _scopeButtons;
    private readonly Button _useDefault = Ui.SecondaryButton("Use the default for this scope");
    private readonly TextBlock _status = new() { FontWeight = Avalonia.Media.FontWeight.Bold, FontSize = 16, VerticalAlignment = VerticalAlignment.Center };
    private readonly Avalonia.Controls.Shapes.Ellipse _dot = Ui.Dot(Ui.Muted);
    private readonly WrapPanel _facts = new() { ItemSpacing = 22, LineSpacing = 6 };
    private readonly TextBlock _details = new TextBlock().Classes("muted");
    private readonly CheckBox _autoStart = new() { Content = "Start autosplitters automatically" };
    private string? _shown;
    internal TextBlock GameHeader { get; } = new() { Foreground = Ui.Muted, VerticalAlignment = VerticalAlignment.Center };
    internal ModeScope ShownScope { get; private set; } = ModeScope.Default;
    internal AutosplitterPanel Panel { get; }

    public ModeWindow(AppController app)
    {
        _app = app;
        Title = "Autosplitter Mode";
        Width = 1180;
        Height = 820;
        MinWidth = 820;
        MinHeight = 560;
        Icon = Branding.WindowIcon();
        Panel = new AutosplitterPanel(app);

        var (scopeControl, scopeButtons) = Ui.Segments("Default", "This game", "This category");
        _scopeButtons = scopeButtons;
        for (int i = 0; i < 3; i++)
        {
            var scope = (ModeScope)i;
            scopeButtons[i].Click += (_, _) => { ShownScope = scope; Highlight(); };
        }
        var modes = new StackPanel { Spacing = 10 };
        foreach (var (mode, icon, name, description) in ModeCards)
        {
            var badges = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
            var card = Ui.Card(icon, name, description, badges);
            card.Click += async (_, _) => await Apply(app.SetModeAsync(mode, ShownScope));
            _cards[mode] = (card, badges);
            modes.Children.Add(card);
        }
        _useDefault.Click += async (_, _) => await Apply(app.SetModeAsync(null, ShownScope));
        _autoStart.IsChecked = app.Settings.AutosplitterEnabled;
        _autoStart.IsCheckedChanged += async (_, _) =>
        {
            if (_autoStart.IsChecked == app.Settings.AutosplitterEnabled) return;
            app.Settings.AutosplitterEnabled = _autoStart.IsChecked == true;
            app.SaveSettings();
            await Apply(app.ApplyModeAsync("automatic starting changed", offerDialog: false));
        };
        var find = Ui.SecondaryButton("Find an autosplitter…");
        find.Click += async (_, _) => new NoAutosplitterWindow(app, await app.ApplyModeAsync("find", offerDialog: false)).Show(this);
        var note = new Border
        {
            Child = new DockPanel
            {
                Children =
                {
                    Ui.Docked(new Viewbox { Width = 16, Height = 16, Margin = new Thickness(0, 1, 10, 0), VerticalAlignment = VerticalAlignment.Top, Child = Ui.Icon("Sandbox", 16) }, Dock.Left),
                    new TextBlock
                    {
                        Text = "Only the selected engine runs; switching releases the previous one completely. ASL and WebAssembly modes " +
                               "never capture the screen. A different engine never starts during a run: it waits until you reset. Manual hotkeys always work.",
                    }.Classes("muted"),
                },
            },
        }.Classes("note");
        var left = new StackPanel
        {
            Spacing = 10, MaxWidth = 360,
            Children =
            {
                Ui.Section("Use for"),
                scopeControl, modes, _useDefault, _autoStart, find, note,
            },
        };

        var reload = Ui.SecondaryButton("Reload");
        ToolTip.SetTip(reload, "Restarts the current autosplitter (re-attaches to the game).");
        reload.Click += async (_, _) => await Apply(app.ReloadAutosplitterAsync());
        var stop = Ui.SecondaryButton("Stop");
        stop.Click += async (_, _) => { await Task.Run(app.StopAutosplitter); Refresh(); };
        var statusCard = Ui.Panel(new StackPanel
        {
            Spacing = 10,
            Children =
            {
                new DockPanel
                {
                    Children =
                    {
                        Ui.Docked(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { reload, stop } }, Dock.Right),
                        new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { _dot, _status } },
                    },
                },
                _facts, _details,
            },
        });
        var main = new StackPanel { Spacing = 16, Children = { statusCard, Panel } };
        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Margin = new Thickness(16) };
        var leftScroll = new ScrollViewer { Content = left, Margin = new Thickness(0, 0, 16, 0) };
        var mainScroll = new ScrollViewer { Content = main };
        Grid.SetColumn(mainScroll, 1);
        body.Children.AddRange([leftScroll, mainScroll]);
        Content = new DockPanel { Children = { Ui.Docked(Ui.Header("Autosplitter Mode", null, GameHeader), Dock.Top), body } };

        void OnChanged() => Dispatcher.UIThread.Post(Refresh);
        app.Changed += OnChanged;
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(500), DispatcherPriority.Background, (_, _) => Refresh());
        timer.Start();
        Closed += (_, _) => { timer.Stop(); app.Changed -= OnChanged; };
        Refresh();
    }


    /// <summary>The mode configured in the shown scope (null = no override: "use the default").</summary>
    internal AutosplitterMode? ShownMode
    {
        get
        {
            var s = _app.Settings;
            return ShownScope == ModeScope.Default ? s.Modes.Default
                : R.ExactRule(s.Modes, s.Run.Game, s.Run.Category, ShownScope == ModeScope.GameAndCategory)?.Mode;
        }
    }

    internal AutosplitterMode DefaultModeShown => _app.Settings.Modes.Default;
    internal Button CardOf(AutosplitterMode mode) => _cards[mode].Card;

    /// <summary>Status every tick; the scope follows the splits (category rule if there is one) when game, category or rules change.</summary>
    internal void Refresh()
    {
        var s = _app.Settings;
        var run = s.Run;
        string shown = $"{run.Game}\n{run.Category}\n{s.Modes.Default}\n" + string.Join(";",
            s.Modes.Rules.Where(r => R.SameGame(r.Game, run.Game)).Select(r => $"{r.Category}/{r.ForCategory}/{r.Mode}"));
        if (_shown != shown)
        {
            bool gameChanged = _shown is null || _shown.Split('\n')[0] != run.Game || _shown.Split('\n')[1] != run.Category;
            _shown = shown;
            bool hasGame = run.Game.Trim().Length > 0;
            GameHeader.Text = hasGame ? $"{run.Game} · {(run.Category.Length > 0 ? run.Category : "(no category)")}" : "The splits have no game name";
            _scopeButtons[1].IsEnabled = _scopeButtons[2].IsEnabled = hasGame;
            if (gameChanged || ShownScope != ModeScope.Default)
                ShownScope = !hasGame ? ModeScope.Default
                    : R.ExactRule(s.Modes, run.Game, run.Category, true) is not null ? ModeScope.GameAndCategory
                    : ModeScope.Game;
        }
        _autoStart.IsChecked = s.AutosplitterEnabled;
        Highlight();
        UpdateStatus();
    }

    private void Highlight()
    {
        for (int i = 0; i < 3; i++) Ui.Select(_scopeButtons[i], (int)ShownScope == i);
        var configured = ShownMode;
        var decision = _app.CurrentModeDecision;
        var pending = _app.PendingModeDecision;
        foreach (var (mode, (card, badges)) in _cards)
        {
            Ui.Select(card, configured == mode);
            badges.Children.Clear();
            if (decision?.Requested == mode) badges.Children.Add(Ui.Pill("ACTIVE"));
            if (pending?.Requested == mode && pending.Requested != decision?.Requested) badges.Children.Add(Ui.Pill("PENDING", "pending"));
            if (configured == mode && decision?.Requested != mode) badges.Children.Add(Ui.Pill("SELECTED", "outline"));
        }
        _useDefault.IsVisible = ShownScope != ModeScope.Default;
        _useDefault.IsEnabled = configured is not null;
    }

    private void UpdateStatus()
    {
        var engine = _app.ActiveEngine;
        var a = _app.Autosplitter;
        var d = _app.CurrentModeDecision;
        (string text, Avalonia.Media.IBrush brush) = engine switch
        {
            AutosplitterEngine.Asl or AutosplitterEngine.Wasm when a?.Attached == true => ("Attached", Ui.Ahead),
            AutosplitterEngine.Asl or AutosplitterEngine.Wasm when a?.LastError is not null => ("Error", Ui.Error),
            AutosplitterEngine.Asl or AutosplitterEngine.Wasm => ("Waiting for the game", Ui.Warning),
            AutosplitterEngine.Visual when _app.LiveVisual is { Source.State: LinuxSplit.Visual.CaptureState.Running } => ("Visual: recognising", Ui.Ahead),
            AutosplitterEngine.Visual when _app.LiveVisual is not null => ("Visual: " + _app.LiveVisual.Source.State.ToString().ToLowerInvariant(), Ui.Warning),
            AutosplitterEngine.Visual => ("Visual: not capturing", Ui.Warning),
            _ when d is { Engine: AutosplitterEngine.Asl or AutosplitterEngine.Wasm } => ("Not running", Ui.Error),
            _ => ("Manual timing", Ui.Muted),
        };
        _status.Text = text;
        _dot.Fill = brush;
        _facts.Children.Clear();
        void Fact(string label, string? value, bool mono = false)
        {
            if (string.IsNullOrEmpty(value)) return;
            var v = new TextBlock { Text = value, Foreground = Ui.Text };
            if (mono) v.Classes.Add("mono");
            _facts.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { new TextBlock { Text = label, Foreground = Ui.Muted }, v } });
        }
        Fact("Engine", engine switch { AutosplitterEngine.Asl => "Legacy ASL", AutosplitterEngine.Wasm => "WebAssembly", AutosplitterEngine.Visual => "Visual", _ => "none" });
        Fact("Mode", d is null ? null : $"{R.Describe(d.Requested)} ({d.RequestedBy})");
        Fact("Process", a?.Attached == true ? a.Process : null, true);
        Fact("PID", a?.Pid?.ToString(), true);
        Fact("Game version", a?.Version, true);
        Fact("File", engine is AutosplitterEngine.Asl or AutosplitterEngine.Wasm ? _app.Settings.AutosplitterPath : d?.Candidate?.Path, true);
        // Everything else the Mode Manager knows: reason, notes, pending switch, resources.
        _details.Text = string.Join("\n", _app.ModeStatus().Split('\n').Skip(3));
    }

    private async Task Apply(Task change)
    {
        await change;
        Refresh();
    }
}

/// <summary>
/// "No autosplitter found" (Split Ring design): choose how to time this game/category. Continue runs the selected
/// option; the remembered choice is a category rule (also for splits without a category), never game-wide.
/// </summary>
public sealed class NoAutosplitterWindow : Window
{
    private readonly AppController _app;
    private readonly ModeDecision _decision;
    private Button _selected;
    internal CheckBox Remember { get; } = new() { IsChecked = true };
    internal Button Manual { get; }
    internal Button Visual { get; }
    internal Button Browse { get; }
    internal Button Import { get; }
    internal Button ContinueButton { get; } = Ui.Primary("Continue");
    internal Button CancelButton { get; } = Ui.SecondaryButton("Cancel");

    public NoAutosplitterWindow(AppController app, ModeDecision decision)
    {
        _app = app;
        _decision = decision;
        Title = "No autosplitter found";
        Width = 560;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        Icon = Branding.WindowIcon();
        string game = app.Settings.Run.Game.Trim();
        string category = app.Settings.Run.Category.Trim();
        string scope = game.Length == 0 ? "these splits" : category.Length > 0 ? $"{game} · {category}" : game;
        Remember.Content = category.Length > 0 ? $"Remember for {game} — {category}" : $"Remember for {(game.Length > 0 ? game : "these splits")} (splits with no category)";

        Manual = Ui.Card("ModeManual", "Split manually with hotkeys", "Start right away. You can add an autosplitter later.", tile: false);
        Visual = Ui.Card("ModeVisual", "Build a visual autosplitter", "Split from the game picture (no memory access). Nothing is captured until you choose a source and allow it.", tile: false);
        Browse = Ui.Card("Community", "Browse community autosplitters",
            decision.Offers.Count > 0 ? $"{decision.Offers.Count} found in the LiveSplit database for this game" : "Search the LiveSplit autosplitter database", tile: false);
        Import = Ui.Card("Import", "Import an autosplitter", ".asl or .wasm file", tile: false);
        foreach (var card in new[] { Manual, Visual, Browse, Import }) card.Classes.Add("dark");
        foreach (var card in new[] { Manual, Visual, Browse, Import }) card.Click += (_, _) => SelectOption(card);
        _selected = Manual;
        SelectOption(Manual);
        ContinueButton.Click += async (_, _) => await ContinueAsync();
        CancelButton.Click += (_, _) => Close();
        ContinueButton.IsDefault = true;
        CancelButton.IsCancel = true;

        var heading = new StackPanel { Spacing = 6, Margin = new Thickness(14, 0, 0, 0) };
        heading.Children.Add(new TextBlock { Text = "No autosplitter found", FontSize = 20, FontWeight = Avalonia.Media.FontWeight.Bold });
        heading.Children.Add(new TextBlock
        {
            Text = game.Length == 0
                ? "The splits have no game name, so no autosplitter can be found. How do you want to time this run?"
                : $"Nothing compatible for {scope} in your installed autosplitters or the cached database. How do you want to time this run?",
        }.Classes("secondary"));
        var top = new DockPanel();
        top.Children.Add(Ui.Docked(Ui.Logo(40), Dock.Left));
        top.Children.Add(heading);
        var options = new StackPanel { Spacing = 8, Children = { Manual, Visual, Browse, Import } };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Right, Children = { CancelButton, ContinueButton } };
        // On a short screen (large scale factor) only the options scroll; the heading, the "Remember" choice and the
        // buttons stay visible.
        var footer = new StackPanel { Spacing = 18, Margin = new Thickness(0, 18, 0, 0), Children = { Remember, buttons } };
        var body = new DockPanel();
        body.Children.Add(Ui.Docked(new Border { Child = top, Margin = new Thickness(0, 0, 0, 18) }, Dock.Top));
        body.Children.Add(Ui.Docked(footer, Dock.Bottom));
        body.Children.Add(new ScrollViewer { Content = options, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled });
        Content = new Border { Padding = new Thickness(28), Background = Ui.PanelSurface, Child = body };
        Opened += (_, _) =>
        {
            if (Screens.ScreenFromWindow(this) is { } screen && screen.Scaling > 0)
                MaxHeight = screen.WorkingArea.Height / screen.Scaling - 48;
        };
    }

    private void SelectOption(Button card)
    {
        _selected = card;
        foreach (var c in new[] { Manual, Visual, Browse, Import }) Ui.Select(c, c == card);
    }

    internal async Task ContinueAsync()
    {
        string game = _app.Settings.Run.Game.Trim();
        if (_selected == Manual)
        {
            if (Remember.IsChecked == true) await _app.SetModeAsync(AutosplitterMode.Manual, ModeScope.GameAndCategory);
            Close();
        }
        else if (_selected == Visual)
        {
            // Visual mode for this game (or only this category) and the Profile Manager with a new or matching profile.
            string? id = _app.SelectVisualProfile()?.Id;
            if (id is null)
            {
                var created = _app.VisualProfiles.Create(game.Length > 0 ? game + " (visual)" : "New visual autosplitter", game, _app.Settings.Run.Category);
                id = created.Id;
            }
            await _app.UseVisualProfileAsync(id, categoryOnly: Remember.IsChecked == true);
            new VisualProfilesWindow(_app, id).Show(Owner as Window ?? this);
            Close();
        }
        else if (_selected == Browse)
        {
            var db = new DatabaseWindow(_app);
            db.Opened += (_, _) => Dispatcher.UIThread.Post(() => db.Search(game), DispatcherPriority.Background);
            db.Show(Owner as Window ?? this);
            Close();
        }
        else if (_selected == Import)
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Choose an autosplitter for " + game,
                FileTypeFilter = [new FilePickerFileType("Autosplitters (ASL, WebAssembly)") { Patterns = ["*.asl", "*.wasm"] }],
            });
            if (files.Count > 0 && files[0].TryGetLocalPath() is { } path)
            {
                await _app.UseAutosplitterForGameAsync(path, categoryOnly: Remember.IsChecked == true);
                Close();
            }
        }
    }
}
