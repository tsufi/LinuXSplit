using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using LinuxSplit.Configuration;
using LinuxSplit.Timing;

namespace LinuxSplit.Desktop;

/// <summary>
/// The timer window: the active layout, a LiveSplit-style context menu and in-window hotkeys (global hotkeys are
/// Phase 13). It redraws at the configured FPS only while time is moving or something changed.
/// </summary>
public sealed class MainWindow : Window
{
    private readonly AppController _app;
    private readonly LayoutView _view;
    private readonly Border _previewBanner;
    private readonly Border _calculatingBanner;
    private readonly Border _practiceBanner;
    private PracticeWindow? _practiceWindow;
    internal bool PracticeBannerVisible => _practiceBanner.IsVisible;
    internal bool CalculatingBannerVisible => _calculatingBanner.IsVisible;
    internal bool PreviewBannerVisible => _previewBanner.IsVisible;
    internal LayoutView LayoutViewForTests => _view;
    private readonly DispatcherTimer _timer;
    private long _shownVersion = -1;
    private volatile bool _dirty = true;

    public MainWindow(AppController app)
    {
        _app = app;
        _view = new LayoutView(app);
        Title = "LinuXSplit";
        Icon = Branding.WindowIcon();
        // Mode Manager: nothing compatible for this game → offer manual / community / import (not in headless tests).
        Action<ModeDecision> offer = decision => Dispatcher.UIThread.Post(() =>
        {
            if (Dialogs.AutoAnswer is null && IsVisible) new NoAutosplitterWindow(_app, decision).Show(this);
        });
        app.NoCompatibleAutosplitter += offer;
        Closed += (_, _) => app.NoCompatibleAutosplitter -= offer;
        Action<LinuxSplit.Integration.HotkeyAction> windows = action => Dispatcher.UIThread.Post(() => _ = OpenRequestedAsync(action));
        app.WindowRequested += windows;
        Closed += (_, _) => app.WindowRequested -= windows;
        // "Update times?" on reset (Settings → Comparisons & saving); the question belongs to this window.
        app.ResetQuestion = review => Dispatcher.UIThread.InvokeAsync(async () =>
        {
            try { return await ResetReviewWindow.AskAsync(this, review); }
            catch (InvalidOperationException) { return ResetChoice.Update; } // no window to ask in: record, as without the question
        });
        Closed += (_, _) => app.ResetQuestion = null;
        Width = app.Layout.Width;
        // Live timer preview (Layout Editor option): a banner says the timer window shows unsaved changes.
        _previewBanner = new Border
        {
            Background = Ui.Brush("Lxs.Preview", "#E0B45309"),
            Padding = new Avalonia.Thickness(8, 3), VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top, IsVisible = false, IsHitTestVisible = false,
            Child = new TextBlock
            {
                Text = "Layout preview: unsaved changes (Apply or Cancel in the Layout Editor)", FontSize = 11,
                Foreground = Avalonia.Media.Brushes.White, TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            },
        };
        Avalonia.Automation.AutomationProperties.SetName(_previewBanner, "Layout preview active");
        // Library splits: generated comparisons are calculated in the background after a reset; until then they are
        // missing (not old values), and this says why. An overlay: the layout itself is not changed.
        _calculatingBanner = new Border
        {
            Background = Ui.Brush("Lxs.Calculating", "#C0202833"),
            Padding = new Avalonia.Thickness(6, 2), VerticalAlignment = Avalonia.Layout.VerticalAlignment.Bottom,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right, IsVisible = false, IsHitTestVisible = false,
            Child = new TextBlock { Text = "Calculating comparisons…", FontSize = 10, Foreground = Avalonia.Media.Brushes.White },
        };
        Avalonia.Automation.AutomationProperties.SetName(_calculatingBanner, "Calculating comparisons");
        _practiceBanner = new Border
        {
            Background = Ui.Brush("Lxs.Practice", "#C0234E8C"),
            Padding = new Avalonia.Thickness(6, 2), VerticalAlignment = Avalonia.Layout.VerticalAlignment.Bottom,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left, IsVisible = false, IsHitTestVisible = false,
            Child = new TextBlock { Text = "Practice — official timer held", FontSize = 10, Foreground = Avalonia.Media.Brushes.White },
        };
        Avalonia.Automation.AutomationProperties.SetName(_practiceBanner, "Practice Mode is active");
        Content = new Panel { Children = { _view, _previewBanner, _calculatingBanner, _practiceBanner } };
        ApplySizing();
        // Remember the height the user gives the window (restored at the next start).
        // Saved 0.6 s after resizing stops (and on close), so it survives crashes and killed sessions too.
        var saveHeight = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        saveHeight.Tick += (_, _) => { saveHeight.Stop(); _app.SaveSettings(); };
        SizeChanged += (_, e) =>
        {
            if (!_view.FillsWindow || !e.HeightChanged || e.NewSize.Height < 120) return;
            _app.Settings.Window.Height = Math.Round(e.NewSize.Height);
            saveHeight.Stop();
            saveHeight.Start();
        };
        Closed += (_, _) => _app.SaveSettings();
        // Window position: restored only where it is still visible (monitors can change); remembered when moved.
        Opened += (_, _) => RestorePlacement();
        PositionChanged += (_, _) =>
        {
            if (!IsVisible || WindowState != WindowState.Normal) return;
            RememberPlacement();
            saveHeight.Stop();
            saveHeight.Start();
        };
        // Minimise to tray (optional): the timer window hides instead of minimising.
        PropertyChanged += (_, e) =>
        {
            if (e.Property == WindowStateProperty && WindowState == WindowState.Minimized && _app.Settings.Desktop.TrayIcon &&
                _app.Settings.Desktop.MinimizeToTray && Tray is { Shown: true })
                Hide();
        };
        Topmost = app.Settings.Window.AlwaysOnTop;
        TimerMenu = new TimerMenu(this, app);
        ContextMenu = TimerMenu.Menu;
        KeyDown += OnKeyDown;
        KeyUp += (_, e) => _keys.Release("window:" + e.Key);
        TextInput += (_, e) =>
        {
            // Manual Game Time entry (only when the layout has that component).
            if (_app.ManualGameTime is not null && e.Text is { Length: 1 } t && _app.ManualGameTimeKey(t[0])) e.Handled = true;
        };
        app.Changed += () => _dirty = true;
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DropEvent, OnDrop);
        Closing += OnClosing;
        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(1000.0 / app.Settings.Fps), DispatcherPriority.Render, (_, _) => Frame());
        _timer.Start();
        Closed += (_, _) => _timer.Stop();
    }

    /// <summary>One frame: redraw only if the timer runs or state/layout changed (low resource use while idle).</summary>
    public void Frame()
    {
        var engine = _app.Engine;
        bool moving = engine.Phase == RunPhase.Running || _view.Animating; // rainbow golds change colour over time
        if (!moving && !_dirty && engine.StateVersion == _shownVersion) return;
        _dirty = false;
        _shownVersion = engine.StateVersion;
        if (Math.Abs(Width - _app.Layout.Width) > 0.5) Width = _app.Layout.Width;
        ApplySizing();
        UpdateMinimumSize();
        ApplyWindowOptions();
        _previewBanner.IsVisible = _app.LayoutPreviewActive;
        double interval = 1000.0 / Math.Clamp(_app.Settings.Fps, 1, 240);
        if (Math.Abs(_timer.Interval.TotalMilliseconds - interval) > 0.1) _timer.Interval = TimeSpan.FromMilliseconds(interval);
        _view.Refresh();
        _calculatingBanner.IsVisible = engine.ComparisonsCalculating; // after drawing: drawing may start the calculation
        _practiceBanner.IsVisible = _app.Practice is not null;
        // Unsaved changes and a save in progress (taskbar and window switcher; the layout itself is not changed).
        string title = "LinuXSplit" + (_app.UnsavedChanges ? " •" : "") + (_app.Saving ? " (saving…)" : "") + (_app.Practice is not null ? " — Practice" : "");
        if (Title != title) Title = title;
    }

    /// <summary>The tray icon controller (set by the application at start).</summary>
    public TrayController? Tray { get; set; }

    private IReadOnlyList<Integration.ScreenArea> ScreenAreas() =>
        Screens?.All.Select(s => new Integration.ScreenArea(s.DisplayName ?? "", s.WorkingArea.X, s.WorkingArea.Y, s.WorkingArea.Width, s.WorkingArea.Height)).ToList() ?? [];

    /// <summary>Moves the window to its saved position if that is visible on a connected screen (else the default place).</summary>
    internal bool RestorePlacement()
    {
        var w = _app.Settings.Window;
        double scale = RenderScaling > 0 ? RenderScaling : 1;
        var target = Integration.WindowPlacement.Restore(w.X, w.Y, (int)(Bounds.Width * scale), (int)(Bounds.Height * scale), ScreenAreas());
        if (target is not { } p) return false;
        Position = new Avalonia.PixelPoint(p.X, p.Y);
        return true;
    }

    internal void RememberPlacement()
    {
        var w = _app.Settings.Window;
        w.X = Position.X;
        w.Y = Position.Y;
        double scale = RenderScaling > 0 ? RenderScaling : 1;
        if (Integration.WindowPlacement.ScreenOf(Position.X, Position.Y, (int)(Bounds.Width * scale), (int)(Bounds.Height * scale), ScreenAreas()) is { } screen)
        {
            w.Screen = screen.Name;
            w.ScreenArea = [screen.X, screen.Y, screen.Width, screen.Height];
        }
    }

    private bool _passThrough, _passThroughReported;

    /// <summary>The layout's always-on-top choice (or the app setting), and mouse pass-through while the timer runs.</summary>
    internal void ApplyWindowOptions()
    {
        var layout = _app.AppliedLayout; // window behaviour changes only when a layout is applied
        bool top = _app.EffectiveTopmost;
        if (Topmost != top) Topmost = top;
        bool ignore = WindowInput.ShouldIgnoreMouse(layout.MousePassThroughWhileRunning, _app.Engine.Phase == RunPhase.Running, IsActive);
        if (ignore == _passThrough || (ignore && _passThroughReported)) return; // unsupported: tried once
        if (WindowInput.Set(this, ignore)) _passThrough = ignore;
        else if (!_passThroughReported)
        {
            _passThroughReported = true;
            _app.AddLog("layout: mouse pass-through is not available for this window system (X11/XWayland and Windows only); the timer stays clickable.");
        }
    }

    private bool? _filling;

    /// <summary>
    /// Auto-fill layouts: the window is freely resizable (height remembered) and the split list adapts. Fixed layouts:
    /// the window sizes itself to the layout, as before.
    /// </summary>
    private void ApplySizing()
    {
        bool fill = _view.FillsWindow;
        if (_filling == fill) return;
        _filling = fill;
        if (fill)
        {
            SizeToContent = SizeToContent.Manual;
            Height = Math.Clamp(_app.Settings.Window.Height, 120, 4000);
        }
        else SizeToContent = SizeToContent.Height;
    }

    /// <summary>
    /// Auto-fill layouts cannot be made smaller than their fixed components plus a few split rows (the timer never gets
    /// clipped); fixed layouts size themselves anyway.
    /// </summary>
    public void UpdateMinimumSize()
    {
        MinWidth = 120;
        double min = _view.FillsWindow ? Math.Max(120, _view.MinimumHeight()) : 0;
        if (Math.Abs(MinHeight - min) < 0.5) return;
        MinHeight = min;
        if (_view.FillsWindow && Height < min) Height = min;
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (_app.ManualGameTime is not null && (_app.ManualGameTimeInput.Length > 0 || e.Key == Key.Enter))
        {
            switch (e.Key)
            {
                case Key.Enter:
                    if (_app.CommitManualGameTime() is { } error) _app.AddLog("manual game time: " + error);
                    e.Handled = true;
                    Frame();
                    return;
                case Key.Back:
                    _app.ManualGameTimeKey('\b');
                    e.Handled = true;
                    return;
                case Key.Escape:
                    _app.ClearManualGameTime();
                    e.Handled = true;
                    return;
            }
        }
        if (InWindowAction(e.Key, e.KeyModifiers) is { } hit)
        {
            e.Handled = true;
            if (_keys.Press("window:" + e.Key, hit)) _app.RunHotkeyAction(hit); // a held key acts once
            Frame();
        }
    }

    private readonly Integration.HotkeyDispatcher _keys = new();

    /// <summary>
    /// The in-window hotkey for a key (modifiers included, e.g. Ctrl+R or NumPad1). Keys that are registered as active
    /// global hotkeys are left to the global handler, so one press never runs twice.
    /// </summary>
    internal Integration.HotkeyAction? InWindowAction(Key key, KeyModifiers modifiers)
    {
        if (!Integration.HotkeyBinding.TryParse(key.ToString(), out var pressed)) return null;
        var mods = (modifiers.HasFlag(KeyModifiers.Control) ? Integration.HotkeyModifiers.Ctrl : 0) | (modifiers.HasFlag(KeyModifiers.Shift) ? Integration.HotkeyModifiers.Shift : 0) |
                   (modifiers.HasFlag(KeyModifiers.Alt) ? Integration.HotkeyModifiers.Alt : 0) | (modifiers.HasFlag(KeyModifiers.Meta) ? Integration.HotkeyModifiers.Super : 0);
        pressed = pressed with { Modifiers = mods };
        if (_app.GlobalHotkeys.Handles(pressed)) return null;
        var (bindings, _) = Integration.HotkeyBindings.Parse(_app.Settings.Hotkeys);
        foreach (var (action, binding) in bindings)
            if (binding == pressed) return action;
        return null;
    }

    /// <summary>Runs a named action (hotkeys and menu share these names).</summary>
    public void Run(string action)
    {
        if (action == "ToggleTimingMethod") _app.ToggleTimingMethod();
        else if (Enum.TryParse(action, out TimerCommand command)) RunCommand(command);
        Frame();
    }

    /// <summary>The context menu (see <see cref="TimerMenu"/>).</summary>
    internal TimerMenu TimerMenu { get; }

    /// <summary>Runs a timer command from the menu (the same command pipeline as hotkeys).</summary>
    internal void RunCommand(TimerCommand command)
    {
        if (command == TimerCommand.Reset) _ = _app.RequestResetAsync(); // may ask "Update times?" first
        else _app.Execute(command);
        Frame();
    }

    internal async Task SaveLayoutAsync()
    {
        try { _app.SaveLayout(_app.AppliedLayout.Clone()); } // never a live editor preview
        catch (Layout.LayoutFormatException ex) { await Dialogs.Message(this, "Save layout", ex.Message); }
    }

    /// <summary>Imports a .lxsva package with the Visual Autosplitters window's preview (as opening the file does).</summary>
    internal async Task ImportCommunityPackageAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Import community package", FileTypeFilter = [new FilePickerFileType("LinuXSplit visual autosplitter package") { Patterns = ["*.lxsva"] }],
        });
        if (files.Count == 0 || files[0].TryGetLocalPath() is not { } path) return;
        var manager = new VisualProfilesWindow(_app);
        manager.Show(this);
        await manager.ImportPackageAsync(path);
    }

    /// <summary>Save / Discard / Cancel for unsaved run data; false = abort the action.</summary>
    public async Task<bool> ConfirmDiscardAsync()
    {
        if (!_app.UnsavedChanges) return true;
        bool save = await Dialogs.Ask(this, "Unsaved splits",
            "The splits have unsaved changes (attempts, personal bests or edits). Save them first?\n(A recovery copy is kept either way.)", "Save", "Don't save");
        return !save || await SaveSplitsAsync(null);
    }

    private bool _closingConfirmed;

    private async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_closingConfirmed || !_app.UnsavedChanges) return;
        e.Cancel = true;
        if (!await ConfirmDiscardAsync()) return;
        _closingConfirmed = true;
        Close();
    }

    internal async Task NewSplitsAsync()
    {
        if (!await ConfirmDiscardAsync()) return;
        if (_app.NewSplits(new RunDefinition { Game = "", Category = "", Segments = ["Split 1"] }) is { } error)
            await Dialogs.Message(this, "New splits", error);
        else await new SplitsWindow(_app).ShowDialog(this);
    }

    internal async Task OpenSplitsAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open splits", FileTypeFilter = [new FilePickerFileType("LiveSplit splits") { Patterns = ["*.lss"] }],
        });
        if (files.Count > 0 && files[0].TryGetLocalPath() is { } path) await OpenSplitsFileAsync(path);
    }

    public async Task OpenSplitsFileAsync(string path)
    {
        if (!await ConfirmDiscardAsync()) return;
        var (error, report) = _app.OpenSplits(path);
        if (error is not null) await Dialogs.Message(this, "Open splits", error);
        else if (report is { Warnings.Count: > 0 }) await Dialogs.Message(this, "Splits imported", report.Describe());
    }

    /// <summary>Saves to the current file (asks for a path or for overwrite confirmation when needed). True when saved.</summary>
    internal async Task<bool> SaveSplitsAsync(string? path)
    {
        var (outcome, message) = await _app.SaveSplitsAsync(path);
        if (outcome == AppController.SaveOutcome.NeedsPath) return await SaveSplitsAsAsyncResult();
        if (outcome == AppController.SaveOutcome.NeedsConfirmation)
        {
            if (!await Dialogs.Ask(this, "Overwrite splits file?", message!, "Overwrite", "Cancel")) return false;
            (outcome, message) = await _app.SaveSplitsAsync(path, confirmOverwrite: true);
        }
        if (outcome == AppController.SaveOutcome.Failed) await Dialogs.Message(this, "Save failed", message ?? "");
        return outcome == AppController.SaveOutcome.Saved;
    }

    internal Task SaveSplitsAsAsync() => SaveSplitsAsAsyncResult();

    /// <summary>
    /// Splits → Game Library…: the library window when the experimental library is on (or already has entries);
    /// otherwise an explanation with the way to turn it on (Settings → Storage).
    /// </summary>
    /// <summary>A window requested by a hotkey (Switch Splits, Game Library, Run History, Run Analytics).</summary>
    internal async Task OpenRequestedAsync(LinuxSplit.Integration.HotkeyAction action)
    {
        if (!IsVisible) return;
        switch (action)
        {
            case LinuxSplit.Integration.HotkeyAction.SwitchSplits when _app.Engine.Phase == RunPhase.NotRunning: new QuickSwitchWindow(_app, this).Show(this); break;
            case LinuxSplit.Integration.HotkeyAction.OpenGameLibrary: await ShowGameLibraryAsync(); break;
            case LinuxSplit.Integration.HotkeyAction.OpenRunHistory: new HistoryWindow(_app).Show(this); break;
            case LinuxSplit.Integration.HotkeyAction.OpenRunAnalytics: new AnalyticsWindow(_app).Show(this); break;
            case LinuxSplit.Integration.HotkeyAction.PracticeStart: ShowPractice(); break;
        }
    }

    /// <summary>Opens the Practice window, or brings the open one to the front (one at a time).</summary>
    internal PracticeWindow ShowPractice()
    {
        if (_practiceWindow is { } open) { open.Activate(); return open; }
        var w = new PracticeWindow(_app);
        w.Closed += (_, _) => _practiceWindow = null;
        _practiceWindow = w;
        w.Show(this);
        return w;
    }

    internal async Task ShowGameLibraryAsync()
    {
        if (_app.UsesLibrary || File.Exists(_app.LibraryPath))
        {
            new GameLibraryWindow(_app, this).Show(this);
            return;
        }
        if (await Dialogs.Ask(this, "Game Library", "The Game Library keeps your splits in the experimental SQLite library. " +
            "You use LiveSplit .lss files now, which stay the default. Turn the library on?", "Settings → Storage…", "Close"))
            await new SettingsWindow(_app, "Storage").ShowDialog(this);
    }

    private async Task<bool> SaveSplitsAsAsyncResult()
    {
        var run = _app.Engine.Run;
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save splits as", DefaultExtension = "lss",
            SuggestedFileName = $"{run.GameName} - {run.CategoryName}".Trim(' ', '-') is { Length: > 0 } n ? n + ".lss" : "splits.lss",
        });
        return file?.TryGetLocalPath() is { } path && await SaveSplitsAsync(path);
    }

    internal async Task OpenLayoutAsync(string title, string[] patterns)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title, FileTypeFilter = [new FilePickerFileType("Layouts") { Patterns = patterns }],
        });
        if (files.Count > 0 && files[0].TryGetLocalPath() is { } path) await ImportLayoutFileAsync(path);
    }

    public async Task ImportLayoutFileAsync(string path)
    {
        var (error, report, name) = _app.ImportLayoutFile(path);
        if (error is not null) await Dialogs.Message(this, "Layout import failed", error);
        else if (report is not null) await Dialogs.Message(this, $"Imported layout '{name}'", report.Describe());
    }

    internal async Task SaveLayoutAsAsync()
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save layout as (.lsl for LiveSplit, .json for LinuXSplit)", SuggestedFileName = _app.Layout.Name + ".lsl",
            FileTypeChoices = [new FilePickerFileType("LiveSplit layout") { Patterns = ["*.lsl"] }, new FilePickerFileType("LinuXSplit layout") { Patterns = ["*.json"] }],
        });
        if (file?.TryGetLocalPath() is not { } path) return;
        var (error, limits) = _app.ExportLayout(path);
        if (error is not null) await Dialogs.Message(this, "Save layout failed", error);
        else if (limits.Count > 0) await Dialogs.Message(this, "Layout exported", "Saved. Not exported to LiveSplit:\n• " + string.Join("\n• ", limits));
    }

    /// <summary>Drag-and-drop: .lss opens splits, .lsl/.json import a layout, .asl opens the Autosplitter window.</summary>
    private async void OnDrop(object? sender, DragEventArgs e)
    {
        var paths = e.DataTransfer.TryGetFiles()?.Select(f => f.TryGetLocalPath()).OfType<string>().ToList() ?? [];
        await HandleDroppedFilesAsync(paths);
    }

    public async Task HandleDroppedFilesAsync(IReadOnlyList<string> paths)
    {
        foreach (string path in paths)
        {
            string ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext == ".lss") await OpenSplitsFileAsync(path);
            else if (ext is ".lsl" or ".json") await ImportLayoutFileAsync(path);
            else if (ext == ".asl") new AutosplitterWindow(_app, path).Show(this);
            else await Dialogs.Message(this, "Unsupported file", $"{Path.GetFileName(path)}: drop .lss splits, .lsl/.json layouts or .asl scripts.");
        }
    }

    internal async Task ExportConfigurationAsync()
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export LinuXSplit configuration", SuggestedFileName = "linuxsplit.lxsconfig", DefaultExtension = "lxsconfig",
        });
        if (file?.TryGetLocalPath() is not { } path) return;
        bool includePaths = await Dialogs.Ask(this, "Export",
            "Include machine-specific paths (autosplitter location, background images)? Choose No when sharing with others.", "Include", "No");
        ConfigPackage.Export(path, _app.Store, includePaths);
        await Dialogs.Message(this, "Export", $"Exported settings and {_app.Store.ListLayouts().Count} layout(s) to {path}.");
    }

    internal async Task ImportConfigurationAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Import LinuXSplit configuration", AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("LinuXSplit configuration") { Patterns = ["*.lxsconfig"] }],
        });
        if (files.Count == 0 || files[0].TryGetLocalPath() is not { } path) return;
        try
        {
            var preview = ConfigPackage.Preview(path, _app.Store);
            if (!await Dialogs.Ask(this, "Import", "The import will change:\n\n" + preview.Describe() + "\n\nReplaced layouts and settings are backed up first.", "Import")) return;
            ConfigPackage.Apply(preview, _app.Store);
            _app.ReloadSettings();
        }
        catch (Exception ex) when (ex is Layout.LayoutFormatException or InvalidDataException or IOException)
        {
            await Dialogs.Message(this, "Import failed", ex.Message);
        }
    }
}
