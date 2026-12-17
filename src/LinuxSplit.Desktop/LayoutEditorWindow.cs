using System.ComponentModel;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LinuxSplit.Configuration;
using LinuxSplit.Layout;
using LinuxSplit.Timing;

namespace LinuxSplit.Desktop;

/// <summary>
/// Classic layout editor. Edits a working copy; every change is previewed live in the timer window. Save writes the
/// layout (the previous version is backed up); closing without saving restores the saved layout.
/// Components are reordered by dragging them in the list (or with Up/Down).
/// </summary>
public sealed class LayoutEditorWindow : Window
{
    private readonly AppController _app;
    private LayoutDocument _original;
    private LayoutDocument _work;
    private readonly ListBox _list = new() { Height = 360 };
    private readonly StackPanel _properties = new() { Spacing = 6 };
    private readonly TextBlock _selection = new();
    private readonly TextBlock _propertiesTitle = new();
    private Border? _header;
    internal Button[] DirectionButtons { get; private set; } = [];
    internal LayoutView PreviewView { get; private set; } = null!;
    internal ListBox ComponentList => _list;
    internal Panel PropertiesPanel => _properties;
    private int _dragFrom = -1;

    public LayoutEditorWindow(AppController app)
    {
        _app = app;
        _original = app.AppliedLayout;
        _work = app.AppliedLayout.Clone();
        _previewDoc = _work.Clone();
        _history = new LayoutEditHistory(_work);
        Title = $"Layout Editor — {_work.Name}";

        var up = Button("Up", () => Move(_list.SelectedIndex, _list.SelectedIndex - 1));
        var down = Button("Down", () => Move(_list.SelectedIndex, _list.SelectedIndex + 1));
        var duplicate = Button("Duplicate", DuplicateSelected);
        var remove = Button("Remove", RemoveSelected);
        var resetLayout = Button("Reset layout…", () => _ = ResetLayoutAsync());
        remove.Classes.Add("danger");
        resetLayout.Classes.Add("danger");
        ToolTip.SetTip(up, "Move the selected component up (Alt+Up)");
        ToolTip.SetTip(down, "Move the selected component down (Alt+Down)");
        ToolTip.SetTip(remove, "Remove the selected component (Delete)");
        ToolTip.SetTip(resetLayout, "Replace every component with LiveSplit's default layout (asks first; Undo restores)");
        var layoutSettings = Button("Layout settings", ShowLayoutSettings);
        var saveAs = Button("Save as…", () => _ = SaveAsAsync());
        ToolTip.SetTip(layoutSettings, "Fonts, colours, background and size of the whole layout");

        _list.SelectionChanged += (_, _) => { if (_list.SelectedIndex >= 0 && _list.SelectedIndex < _work.Components.Count) ShowProperties(_work.Components[_list.SelectedIndex]); Preview(); };
        _list.AddHandler(PointerPressedEvent, (_, e) => _dragFrom = IndexAt(e.Source), Avalonia.Interactivity.RoutingStrategies.Tunnel);
        _list.AddHandler(PointerReleasedEvent, (_, e) =>
        {
            int to = IndexAt(e.Source is Avalonia.Visual v ? _list.InputHitTest(e.GetPosition(_list)) as Avalonia.Visual ?? v : null);
            if (_dragFrom >= 0 && to >= 0 && to != _dragFrom) Move(_dragFrom, to);
            _dragFrom = -1;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        _list.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Delete) { RemoveSelected(); e.Handled = true; }
            else if (e.KeyModifiers == KeyModifiers.Alt && e.Key is Key.Up or Key.Down)
            {
                Move(_list.SelectedIndex, _list.SelectedIndex + (e.Key == Key.Up ? -1 : 1));
                e.Handled = true;
            }
        };
        _list.ContextMenu = ComponentMenu();
        Avalonia.Automation.AutomationProperties.SetName(_list, "Layout components");

        // ---- Workspace: Components | Live preview | Properties ----
        var addTop = Ui.Primary("+ Add");
        addTop.Flyout = AddFlyout();
        ToolTip.SetTip(addTop, "Add a component below the selected one (search by name, category or description)");
        foreach (var b in new[] { up, down, duplicate, remove, resetLayout, layoutSettings, saveAs }) b.Classes.Add("secondary");
        _list.Height = double.NaN;
        _list.Background = Brushes.Transparent;
        _list.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<LayoutComponent>((c, _) => c is null ? new TextBlock() : ListRow(c));
        var components = Ui.Panel(new DockPanel
        {
            Children =
            {
                Ui.Docked(new StackPanel
                {
                    Spacing = 8, Margin = new Thickness(0, 10, 0, 0),
                    Children =
                    {
                        new WrapPanel { ItemSpacing = 4, LineSpacing = 4, Children = { up, down, duplicate, remove, resetLayout } },
                        new TextBlock { Text = "Drag to reorder; untick to hide a component. Right-click to copy, paste or reset settings. Layout settings edits fonts, colours and background.", TextWrapping = TextWrapping.Wrap }.Classes("muted"),
                    },
                }, Dock.Bottom),
                _list,
            },
        }, "Components", addTop);

        var (direction, directionButtons) = Ui.Segments("Vertical", "Horizontal");
        DirectionButtons = directionButtons;
        directionButtons[0].Click += (_, _) => SetDirection(LayoutDirection.Vertical);
        directionButtons[1].Click += (_, _) => SetDirection(LayoutDirection.Horizontal);
        // The preview draws the editor's own copy: unsaved changes stay here (isolated preview) unless the live timer
        // preview is on, which also shows them on the timer window. Browser displays and sounds always keep the applied layout.
        PreviewView = new LayoutView(app) { LayoutSource = () => _previewDoc };
        _frame = new Border { BorderBrush = Ui.Line, BorderThickness = new Thickness(1), Child = PreviewView };
        _zoomHost = new LayoutTransformControl { Child = _frame, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        _previewScroll = new ScrollViewer
        {
            Content = _zoomHost, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
        };
        _previewScroll.SizeChanged += (_, _) => ApplyZoom();
        _frame.SizeChanged += (_, _) => ApplyZoom();
        _canvas = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(16), ClipToBounds = true, Child = _previewScroll };
        SetBackdrop(PreviewBackdrop.Dark);

        // Preview toolbar: simulated timer state, zoom and backdrop. Simulations run on a private copy of the run.
        _scenario.ItemsSource = Scenarios.Select(s => s.Label).ToList();
        _scenario.SelectedIndex = 0;
        _scenario.SelectionChanged += (_, _) => SetScenario(Scenarios[Math.Max(0, _scenario.SelectedIndex)].Scenario);
        ToolTip.SetTip(_scenario, "Show the layout in a timer state. Simulated states use a private copy of your splits; the real timer, splits, history and autosplitter are not touched.");
        Avalonia.Automation.AutomationProperties.SetName(_scenario, "Preview state");
        _zoom.ItemsSource = Zooms.Select(z => z == 0 ? "Fit" : $"{z * 100:0}%").ToList();
        _zoom.SelectedIndex = 0;
        _zoom.SelectionChanged += (_, _) => ApplyZoom();
        Avalonia.Automation.AutomationProperties.SetName(_zoom, "Preview zoom");
        var backdrop = new ComboBox { ItemsSource = new[] { "Dark", "Light", "Checkerboard (transparency)" }, SelectedIndex = 0 };
        backdrop.SelectionChanged += (_, _) => SetBackdrop((PreviewBackdrop)Math.Max(0, backdrop.SelectedIndex));
        ToolTip.SetTip(backdrop, "Preview backdrop: a checkerboard shows transparent parts of the layout (for OBS)");
        Avalonia.Automation.AutomationProperties.SetName(backdrop, "Preview backdrop");
        LiveTimerPreview = new CheckBox { Content = "Show on timer window", IsChecked = app.Settings.LayoutEditor.LivePreview, VerticalAlignment = VerticalAlignment.Center };
        ToolTip.SetTip(LiveTimerPreview, "Also show unsaved changes on the timer window while you edit (marked there as a preview). Browser displays, OBS and sounds keep the applied layout until you Apply. Off: changes appear only in this preview.");
        LiveTimerPreview.IsCheckedChanged += (_, _) => SetLivePreview(LiveTimerPreview.IsChecked == true);
        var previewTools = new WrapPanel
        {
            ItemSpacing = 8, LineSpacing = 6, Margin = new Thickness(0, 0, 0, 10),
            Children = { Labeled("State", _scenario), Labeled("Zoom", _zoom), Labeled("Backdrop", backdrop), LiveTimerPreview },
        };
        // Once: explain that unsaved changes now stay in the editor (earlier versions always showed them on the timer).
        PreviewNotice = new Border
        {
            Margin = new Thickness(0, 0, 0, 10), Classes = { "banner" },
            IsVisible = !app.Settings.LayoutEditor.PreviewNoticeSeen,
        };
        var noticeOk = new Button { Content = "Got it", VerticalAlignment = VerticalAlignment.Center };
        noticeOk.Click += (_, _) => DismissPreviewNotice();
        PreviewNotice.Child = new DockPanel
        {
            Children =
            {
                Ui.Docked(noticeOk, Dock.Right),
                new TextBlock
                {
                    TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0),
                    Text = "Unsaved changes are shown only in this preview. The timer window, browser displays and sounds keep the applied layout until you Apply. Tick \"Show on timer window\" to preview on the timer window too.",
                },
            },
        };
        _selection.Classes.Add("muted");
        _selection.TextWrapping = TextWrapping.Wrap;
        var preview = Ui.Panel(new DockPanel { Children = { Ui.Docked(previewTools, Dock.Top), Ui.Docked(PreviewNotice, Dock.Top), Ui.Docked(_selection, Dock.Bottom), _canvas } }, "Live preview", direction, deep: true);
        _selection.Margin = new Thickness(0, 10, 0, 0);
        _propertiesTitle.Classes.Add("section");
        var properties = new Border
        {
            Child = new DockPanel
            {
                Children =
                {
                    Ui.Docked(_propertiesTitle, Dock.Top),
                    new ScrollViewer { Content = _properties, Margin = new Thickness(0, 10, 0, 0) },
                },
            },
        }.Classes("panel");
        var workspace = new Grid { ColumnDefinitions = new ColumnDefinitions("280,6,*,6,340"), Margin = new Thickness(16, 8, 16, 8) };
        workspace.ColumnDefinitions[0].MinWidth = 220;
        workspace.ColumnDefinitions[2].MinWidth = 240;
        workspace.ColumnDefinitions[4].MinWidth = 260;
        Grid.SetColumn(preview, 2);
        Grid.SetColumn(properties, 4);
        var split1 = new GridSplitter { Background = Brushes.Transparent, ResizeDirection = GridResizeDirection.Columns };
        var split2 = new GridSplitter { Background = Brushes.Transparent, ResizeDirection = GridResizeDirection.Columns };
        Grid.SetColumn(split1, 1);
        Grid.SetColumn(split2, 3);
        workspace.Children.AddRange([components, split1, preview, split2, properties]);

        // Header: undo/redo and layout-wide actions. Footer: status, Cancel, Apply, Save & close.
        _undo = Button("Undo", Undo);
        _redo = Button("Redo", Redo);
        ToolTip.SetTip(_undo, "Undo (Ctrl+Z)");
        ToolTip.SetTip(_redo, "Redo (Ctrl+Y or Ctrl+Shift+Z)");
        _undo.Classes.Add("secondary");
        _redo.Classes.Add("secondary");
        var headerButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _undo, _redo, layoutSettings, saveAs } };
        _header = Ui.Header("Layout Editor", _work.Name, headerButtons);
        var cancel = Ui.SecondaryButton("Cancel");
        cancel.Click += (_, _) => Close(); // asks before discarding; restores the last applied layout
        var apply = Ui.SecondaryButton("Apply");
        apply.Click += (_, _) => Apply();
        var saveClose = Ui.Primary("Save & close");
        saveClose.Click += (_, _) => { if (Apply()) { _closeConfirmed = true; Close(); } };
        ToolTip.SetTip(cancel, "Close without saving; the last applied layout is restored (Escape)");
        ToolTip.SetTip(apply, "Save the layout and keep editing (Ctrl+S). The previous version is backed up.");
        ToolTip.SetTip(saveClose, "Save the layout and close the editor");
        _status.Classes.Add("muted");
        _status.VerticalAlignment = VerticalAlignment.Center;
        _status.TextWrapping = TextWrapping.Wrap;
        var footer = Ui.Footer(_status, cancel, apply, saveClose);
        // On small or high-scale screens the three panes keep their minimum sizes and the workspace scrolls instead of
        // cutting a pane off or squeezing the preview to nothing (the header and the Apply/Cancel footer stay in view).
        var workspaceScroll = WorkspaceScroll = new ScrollViewer
        {
            Content = workspace, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
        };
        // Side panes at their default widths, the preview at its minimum, splitters and margins; the height leaves the
        // preview canvas usable below its toolbar (which wraps in a narrow column).
        double workspaceMin = 280 + 240 + 340 + 12 + 32, workspaceMinHeight = 520; // + 32: the preview canvas padding
        workspaceScroll.SizeChanged += (_, _) =>
        {
            // The workspace's own margins (16 left/right, 8 top/bottom) come on top: without subtracting them it was
            // always 32×16 px too large, scrolled, and ran under the footer.
            workspace.Width = Math.Max(workspaceMin, workspaceScroll.Bounds.Width - workspace.Margin.Left - workspace.Margin.Right);
            workspace.Height = Math.Max(workspaceMinHeight, workspaceScroll.Bounds.Height - workspace.Margin.Top - workspace.Margin.Bottom);
        };
        Content = new DockPanel { Children = { Ui.Docked(_header, Dock.Top), Ui.Docked(footer, Dock.Bottom), workspaceScroll } };
        Width = 1280;
        Height = 800;
        MinWidth = 900;
        MinHeight = 560;
        Opened += (_, _) => FitToScreen();
        Icon = Branding.WindowIcon();
        KeyDown += (_, e) =>
        {
            bool ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control), shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
            if (e.Source is TextBox && e.Key is Key.Z or Key.Y) return; // text boxes keep their own undo
            if (ctrl && e.Key == Key.Z && !shift) { Undo(); e.Handled = true; }
            else if (ctrl && (e.Key == Key.Y || (e.Key == Key.Z && shift))) { Redo(); e.Handled = true; }
            else if (ctrl && e.Key == Key.S) { Apply(); e.Handled = true; }
            else if (e.Key == Key.Escape) { Close(); e.Handled = true; }
        };
        // The preview redraws only when something changed (like the timer window): a running timer, rainbow golds,
        // a new timer state or an app change (layout edits, autosplitter). Nothing is drawn while static or minimised.
        Action onChanged = () => _previewDirty = true;
        app.Changed += onChanged;
        var previewTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(100), DispatcherPriority.Background, (_, _) => PreviewFrame());
        previewTimer.Start();
        Closing += OnClosing;
        Closed += (_, _) =>
        {
            previewTimer.Stop();
            app.Changed -= onChanged;
            PreviewView.EngineSource = null;
            // Unapplied edits are discarded: a live timer preview ends, the timer window shows the applied layout.
            app.EndLayoutPreview();
            if (_testedSound) app.Sounds.Stop(); // a Test sound does not outlive the editor
        };
        Changed(select: _work.Components.Count > 0 ? 0 : -1);
        UpdateHistoryButtons();
    }

    // ------------------------------------------------------------------ editing history, apply, cancel

    private readonly LayoutEditHistory _history;
    private bool _testedSound;
    private readonly Button _undo, _redo;
    private readonly TextBlock _status = new();
    private string? _mergeKey;
    private bool _closeConfirmed;
    private static string? _copiedSettings;

    internal LayoutEditHistory History => _history;

    /// <summary>Keeps the window (and its minimum size) within the screen's working area at any display scale.</summary>
    internal void FitToScreen()
    {
        if (Screens.ScreenFromWindow(this) is not { } screen || screen.Scaling <= 0) return;
        // Room for the window frame and title bar drawn by the window manager.
        double width = screen.WorkingArea.Width / screen.Scaling - 16, height = screen.WorkingArea.Height / screen.Scaling - 48;
        MinWidth = Math.Min(900, width);
        MinHeight = Math.Min(560, height);
        if (Width > width) Width = width;
        if (Height > height) Height = height;
    }
    private LayoutDocument _previewDoc;
    internal CheckBox LiveTimerPreview { get; } = null!;
    internal Border PreviewNotice { get; } = null!;

    /// <summary>Turns the live timer preview on (the timer window shows unsaved changes) or off (they stay in the editor). Remembered.</summary>
    internal void SetLivePreview(bool on)
    {
        if (LiveTimerPreview.IsChecked != on) LiveTimerPreview.IsChecked = on; // raises this again
        if (_app.Settings.LayoutEditor.LivePreview != on)
        {
            _app.Settings.LayoutEditor.LivePreview = on;
            _app.SaveSettings();
        }
        if (on && _history.IsDirty) _app.PreviewLayout(_previewDoc.Clone());
        else if (!on) _app.EndLayoutPreview();
    }

    internal void DismissPreviewNotice()
    {
        PreviewNotice.IsVisible = false;
        _app.Settings.LayoutEditor.PreviewNoticeSeen = true;
        _app.SaveSettings();
    }
    internal string StatusText => _status.Text ?? "";
    internal LayoutDocument Working => _work;

    /// <summary>Shows the whole layout's settings (the Layout settings button).</summary>
    internal void ShowLayoutSettings()
    {
        _list.SelectedIndex = -1;
        ShowProperties(_work);
        Preview();
    }

    internal void Undo()
    {
        if (_history.Undo() is { } doc) Restore(doc, "Undone.");
    }

    internal void Redo()
    {
        if (_history.Redo() is { } doc) Restore(doc, "Redone.");
    }

    private void Restore(LayoutDocument doc, string message)
    {
        int keep = _list.SelectedIndex;
        _work = doc;
        Changed(select: Math.Min(keep, _work.Components.Count - 1));
        if (_list.SelectedIndex < 0) ShowProperties(_work);
        _status.Text = message;
    }

    /// <summary>Records the working copy after an edit (edits of the same setting merge into one undo step).</summary>
    private void Record()
    {
        if (_history.Record(_work, _mergeKey)) _status.Text = "";
        _mergeKey = null;
        UpdateHistoryButtons();
    }

    private void UpdateHistoryButtons()
    {
        _undo.IsEnabled = _history.CanUndo;
        _redo.IsEnabled = _history.CanRedo;
        string name = _work.Name + (_history.IsDirty ? " — unsaved changes" : "");
        Ui.SetHeaderSubtitle(_header, name);
    }

    /// <summary>Saves the layout (the previous version is backed up) and keeps the editor open. False when invalid.</summary>
    internal bool Apply()
    {
        try
        {
            _work.Validate();
            _app.SaveLayout(_work.Clone());
            _original = _app.Layout;
            _history.MarkSaved();
            UpdateHistoryButtons();
            _status.Text = "Saved. The previous version was backed up (Layouts & Backups).";
            Title = $"Layout Editor — {_work.Name}";
            return true;
        }
        catch (Exception ex) when (ex is LayoutFormatException or IOException)
        {
            _status.Text = "Not saved: " + ex.Message;
            return false;
        }
    }

    private async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_closeConfirmed || !_history.IsDirty) return;
        e.Cancel = true;
        if (!await Dialogs.Ask(this, "Discard layout changes?", "Close the Layout Editor without saving? The last saved layout is restored.", "Discard", "Keep editing")) return;
        _closeConfirmed = true;
        Dispatcher.UIThread.Post(Close);
    }

    private async Task ResetLayoutAsync()
    {
        if (!await Dialogs.Ask(this, "Reset layout?", "Replace all components and layout settings with LiveSplit's default layout? Undo restores the current layout.", "Reset", "Cancel")) return;
        var fresh = LayoutDocument.CreateDefault();
        fresh.Name = _work.Name;
        _work = fresh;
        Changed(select: 0);
        _status.Text = "Layout reset to the default. Undo restores it.";
    }

    private void DuplicateSelected()
    {
        if (_list.SelectedIndex < 0) return;
        var copy = _work.Components[_list.SelectedIndex].Clone();
        _work.Components.Insert(_list.SelectedIndex + 1, copy);
        Changed(select: _list.SelectedIndex + 1);
    }

    private void RemoveSelected()
    {
        int i = _list.SelectedIndex;
        if (i < 0 || i >= _work.Components.Count) return;
        string name = _work.Components[i].DisplayName;
        _work.Components.RemoveAt(i);
        Changed(select: Math.Min(i, _work.Components.Count - 1));
        _status.Text = $"Removed {name}. Undo restores it.";
    }

    internal void SetEnabled(int index, bool enabled)
    {
        if (index < 0 || index >= _work.Components.Count || _work.Components[index].Enabled == enabled) return;
        _work.Components[index].Enabled = enabled;
        Changed(select: index);
    }

    internal void CopySettings()
    {
        if (_list.SelectedIndex < 0) return;
        _copiedSettings = ComponentSettings.Copy(_work.Components[_list.SelectedIndex]);
        _status.Text = $"Copied the {_work.Components[_list.SelectedIndex].DisplayName} settings.";
    }

    internal void PasteSettings()
    {
        int i = _list.SelectedIndex;
        if (i < 0 || _copiedSettings is null) return;
        if (ComponentSettings.Paste(_work.Components[i], _copiedSettings) is not { } pasted)
        {
            _status.Text = "The copied settings belong to another kind of component.";
            return;
        }
        _work.Components[i] = pasted;
        Changed(select: i);
        ShowProperties(pasted);
        _status.Text = $"Pasted settings into {pasted.DisplayName}.";
    }

    internal void ResetSettings()
    {
        int i = _list.SelectedIndex;
        if (i < 0 || ComponentSettings.Reset(_work.Components[i]) is not { } fresh) return;
        _work.Components[i] = fresh;
        Changed(select: i);
        ShowProperties(fresh);
        _status.Text = $"{fresh.DisplayName} settings reset to the defaults. Undo restores them.";
    }

    /// <summary>Adds a component of a catalogue type below the selection.</summary>
    internal void AddComponent(string type)
    {
        int at = Math.Min(Math.Max(0, _list.SelectedIndex + 1), _work.Components.Count);
        _work.Components.Insert(at, LayoutDocument.CreateComponent(type));
        Changed(select: at);
    }

    private ContextMenu ComponentMenu()
    {
        MenuItem Item(string header, Action action, string? gesture = null)
        {
            var m = new MenuItem { Header = header, InputGesture = gesture is null ? null : KeyGesture.Parse(gesture) };
            m.Click += (_, _) => action();
            return m;
        }
        var paste = Item("Paste settings", PasteSettings);
        var reset = Item("Reset settings", ResetSettings);
        var visible = Item("Hide", () => SetEnabled(_list.SelectedIndex, !(_work.Components.ElementAtOrDefault(_list.SelectedIndex)?.Enabled ?? true)));
        var menu = new ContextMenu
        {
            Items =
            {
                Item("Copy settings", CopySettings), paste, reset, new Separator(), visible,
                Item("Duplicate", DuplicateSelected), Item("Remove", RemoveSelected, "Delete"),
            },
        };
        menu.Opening += (_, _) =>
        {
            var c = _work.Components.ElementAtOrDefault(_list.SelectedIndex);
            paste.IsEnabled = c is not null && _copiedSettings is not null && ComponentSettings.Paste(c, _copiedSettings) is not null;
            reset.IsEnabled = c is not null && ComponentCatalogue.Of(c) is not null;
            visible.Header = c is { Enabled: false } ? "Show" : "Hide";
        };
        return menu;
    }

    private Control ListRow(LayoutComponent c)
    {
        int index = _work.Components.IndexOf(c);
        var show = new CheckBox { IsChecked = c.Enabled, MinWidth = 0, Padding = new Thickness(0), Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        ToolTip.SetTip(show, c.Enabled ? "Shown: untick to hide (settings are kept)" : "Hidden: tick to show");
        Avalonia.Automation.AutomationProperties.SetName(show, "Show " + c.DisplayName);
        show.IsCheckedChanged += (_, _) => SetEnabled(index, show.IsChecked == true);
        var name = new TextBlock { Text = c.DisplayName, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        if (!c.Enabled) name.Foreground = Ui.Muted;
        var row = new DockPanel
        {
            Children =
            {
                Ui.Docked(show, Dock.Left),
                Ui.Docked(new Viewbox { Width = 16, Height = 16, Margin = new Thickness(0, 0, 10, 0), Child = Ui.Icon(IconOf(c), 16), Opacity = c.Enabled ? 1 : 0.45 }, Dock.Left),
                Ui.Docked(new TextBlock { Text = c.Enabled ? Summary(c) : "hidden", Foreground = Ui.Muted, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) }, Dock.Right),
                name,
            },
        };
        if (ComponentCatalogue.Of(c) is { } info) ToolTip.SetTip(row, $"{info.Category}: {info.Description}");
        return row;
    }

    /// <summary>The Add flyout: a search box and the catalogue grouped by category, with descriptions.</summary>
    private Flyout AddFlyout()
    {
        var search = new TextBox { PlaceholderText = "Search components", Width = 300 };
        Avalonia.Automation.AutomationProperties.SetName(search, "Search components");
        var results = new StackPanel { Spacing = 2 };
        var flyout = new Flyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        void Fill()
        {
            results.Children.Clear();
            foreach (var group in ComponentCatalogue.All.Where(i => i.Matches(search.Text)).GroupBy(i => i.Category))
            {
                results.Children.Add(new TextBlock { Text = group.Key.ToString(), Margin = new Thickness(4, 8, 0, 2) }.Classes("label"));
                foreach (var info in group)
                {
                    var b = new Button
                    {
                        HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
                        Content = new StackPanel
                        {
                            Spacing = 2,
                            Children =
                            {
                                new TextBlock { Text = info.Name, FontWeight = FontWeight.SemiBold },
                                new TextBlock { Text = info.Description, TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = Ui.Muted, MaxWidth = 280 },
                            },
                        },
                    }.Classes("tool");
                    Avalonia.Automation.AutomationProperties.SetName(b, "Add " + info.Name);
                    b.Click += (_, _) => { AddComponent(info.Type); flyout.Hide(); };
                    results.Children.Add(b);
                }
            }
            if (results.Children.Count == 0) results.Children.Add(new TextBlock { Text = "No component matches.", Margin = new Thickness(4, 8) }.Classes("muted"));
            // Components LiveSplit has that LinuXSplit does not offer yet are listed in docs/LIVESPLIT_PARITY.md.
        }
        search.TextChanged += (_, _) => Fill();
        search.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            if (ComponentCatalogue.All.FirstOrDefault(i => i.Matches(search.Text)) is { } first) { AddComponent(first.Type); flyout.Hide(); }
            e.Handled = true;
        };
        flyout.Opened += (_, _) => { search.Text = ""; Fill(); search.Focus(); };
        Fill();
        flyout.Content = new DockPanel
        {
            Width = 320,
            Children = { Ui.Docked(search, Dock.Top), new ScrollViewer { MaxHeight = 420, Content = results, Margin = new Thickness(0, 6, 0, 0) } },
        };
        AddSearch = search;
        return flyout;
    }

    internal TextBox? AddSearch { get; private set; }

    // ------------------------------------------------------------------ preview: simulated states, zoom, backdrop

    internal static readonly (string Label, PreviewScenario Scenario)[] Scenarios =
    [
        ("Live timer", PreviewScenario.Live), ("Not running", PreviewScenario.NotRunning), ("Running", PreviewScenario.Running),
        ("Paused", PreviewScenario.Paused), ("Ahead (gaining)", PreviewScenario.Ahead), ("Behind (losing)", PreviewScenario.Behind),
        ("Behind, gaining", PreviewScenario.Gaining), ("Ahead, losing", PreviewScenario.Losing), ("Gold split", PreviewScenario.Gold),
        ("Completed", PreviewScenario.Completed), ("New personal best", PreviewScenario.NewPersonalBest),
    ];

    internal static readonly double[] Zooms = [0, 0.5, 0.75, 1, 1.5, 2];

    private enum PreviewBackdrop { Dark, Light, Checker }

    private readonly ComboBox _scenario = new() { MinWidth = 170 };
    private readonly ComboBox _zoom = new() { MinWidth = 80 };
    private Border _frame = null!, _canvas = null!;
    private LayoutTransformControl _zoomHost = null!;
    private ScrollViewer _previewScroll = null!;
    /// <summary>The scrolling workspace (component list, preview, properties): for tests.</summary>
    internal ScrollViewer WorkspaceScroll { get; private set; } = null!;
    private TimerEngine? _simulation;
    private (Run Run, long Version, TimingMethod Method, string Comparison) _simulatedFrom;
    internal PreviewScenario Scenario { get; private set; } = PreviewScenario.Live;
    internal ComboBox ScenarioBox => _scenario;
    internal ComboBox ZoomBox => _zoom;
    internal double PreviewScale => (_zoomHost.LayoutTransform as ScaleTransform)?.ScaleX ?? 1;

    private static Control Labeled(string label, Control control) => new StackPanel
    {
        Orientation = Orientation.Horizontal, Spacing = 6,
        Children = { new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center }.Classes("muted"), control },
    };

    /// <summary>Shows the layout in a simulated timer state (or the live timer). Never changes the real timer.</summary>
    internal void SetScenario(PreviewScenario scenario)
    {
        Scenario = scenario;
        _simulation = null;
        PreviewView.EngineSource = scenario == PreviewScenario.Live ? null : SimulatedEngine;
        int index = Array.FindIndex(Scenarios, s => s.Scenario == scenario);
        if (_scenario.SelectedIndex != index) _scenario.SelectedIndex = index;
        _previewDirty = true;
        Preview();
        PreviewFrame();
    }

    /// <summary>The simulated timer, rebuilt when the real run, timing method or comparison changes.</summary>
    private TimerEngine SimulatedEngine()
    {
        var engine = _app.Engine;
        var key = (engine.Run, engine.RunDataVersion, engine.TimingMethod, engine.Comparison);
        if (_simulation is null || _simulatedFrom != key)
        {
            _simulation = PreviewSimulation.Create(engine.CloneRun(), Scenario, engine.TimingMethod, engine.Comparison);
            _simulatedFrom = key;
        }
        return _simulation;
    }

    /// <summary>
    /// Auto-fill split lists size to the timer window, so the preview uses the timer window's height (the preview area
    /// itself can scroll and zoom, which gives no height to fill).
    /// </summary>
    private void SyncPreviewHeight()
    {
        double height = PreviewView.FillsWindow ? Math.Max(120, _app.Settings.Window.Height) : double.NaN;
        if (!height.Equals(PreviewView.Height)) PreviewView.Height = height;
    }

    private void ApplyZoom()
    {
        double zoom = Zooms[Math.Max(0, _zoom.SelectedIndex)];
        double scale = zoom;
        if (zoom == 0)
        {
            var size = _frame.DesiredSize;
            var room = _previewScroll.Bounds.Size;
            scale = size.Width > 0 && size.Height > 0 && room.Width > 0 && room.Height > 0
                ? Math.Min(1, Math.Min((room.Width - 2) / size.Width, (room.Height - 2) / size.Height)) : 1;
            scale = Math.Max(0.1, scale);
        }
        if (_zoomHost.LayoutTransform is ScaleTransform current && Math.Abs(current.ScaleX - scale) < 0.001) return;
        _zoomHost.LayoutTransform = new ScaleTransform(scale, scale);
    }

    private void SetBackdrop(PreviewBackdrop backdrop) => _canvas.Background = backdrop switch
    {
        PreviewBackdrop.Light => new SolidColorBrush(Color.Parse("#E8E8EC")),
        PreviewBackdrop.Checker => Checkerboard(),
        _ => new SolidColorBrush(Color.Parse("#070708")),
    };

    /// <summary>A grey checkerboard (shows transparent parts of a layout, as OBS would composite them).</summary>
    private static IBrush Checkerboard()
    {
        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing { Brush = new SolidColorBrush(Color.Parse("#5A5A60")), Geometry = new RectangleGeometry(new Rect(0, 0, 16, 16)) });
        group.Children.Add(new GeometryDrawing { Brush = new SolidColorBrush(Color.Parse("#3A3A40")), Geometry = new RectangleGeometry(new Rect(0, 0, 8, 8)) });
        group.Children.Add(new GeometryDrawing { Brush = new SolidColorBrush(Color.Parse("#3A3A40")), Geometry = new RectangleGeometry(new Rect(8, 8, 8, 8)) });
        return new DrawingBrush(group) { TileMode = TileMode.Tile, DestinationRect = new RelativeRect(0, 0, 16, 16, RelativeUnit.Absolute), Stretch = Stretch.None };
    }

    private volatile bool _previewDirty = true;
    private long _previewVersion = -1;

    /// <summary>For tests and benchmarks: preview refreshes performed by the editor's timer.</summary>
    internal int PreviewRefreshes { get; private set; }

    /// <summary>One preview tick: refreshes only when the timer runs, colours animate, or state or layout changed.</summary>
    internal void PreviewFrame()
    {
        if (WindowState == WindowState.Minimized || !IsVisible) return;
        // A simulated state is frozen (manual clock), so only the live timer moves.
        var engine = _app.Engine;
        bool moving = (Scenario == PreviewScenario.Live && engine.Phase == RunPhase.Running) || PreviewView.Animating;
        if (!moving && !_previewDirty && engine.StateVersion == _previewVersion) return;
        _previewDirty = false;
        _previewVersion = engine.StateVersion;
        PreviewRefreshes++;
        SyncPreviewHeight();
        PreviewView.Refresh();
    }

    private static Button Button(string text, Action action)
    {
        var b = new Button { Content = text };
        b.Click += (_, _) => action();
        return b;
    }

    private int IndexAt(object? source)
    {
        var item = (source as Avalonia.Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true);
        return item is null ? -1 : _list.IndexFromContainer(item);
    }

    private void Move(int from, int to)
    {
        if (from < 0 || to < 0 || from >= _work.Components.Count || to >= _work.Components.Count) return;
        var c = _work.Components[from];
        _work.Components.RemoveAt(from);
        _work.Components.Insert(to, c);
        Changed(select: to);
    }

    /// <summary>Refreshes the list and previews the working copy in the timer window.</summary>
    private void Changed(int? select = null)
    {
        int keep = select ?? _list.SelectedIndex;
        _list.ItemsSource = _work.Components.ToList();
        _list.SelectedIndex = keep;
        if (keep < 0) ShowProperties(_work);
        Preview();
    }

    /// <summary>Vertical/horizontal arrangement (previewed immediately; Save keeps it).</summary>
    internal void SetDirection(LayoutDirection direction)
    {
        _work.Direction = direction;
        Changed();
    }

    /// <summary>"ShowAttemptCount" → "Show attempt count" (property names stay the stored keys).</summary>
    internal static string Humanize(string name) =>
        string.Concat(name.Select((ch, i) => i > 0 && char.IsUpper(ch) && !char.IsUpper(name[i - 1]) ? " " + char.ToLowerInvariant(ch) : ch.ToString()));

    private static string IconOf(LayoutComponent c) => c switch
    {
        TimerComponent or DetailedTimerComponent => "TimerStart", SplitsComponent or SubsplitsComponent => "Layout", PreviousSegmentComponent => "TimerSplit",
        SumOfBestComponent => "GoldSplit", DeltaComponent => "PersonalBest", SeparatorComponent => "Rule",
        AutosplitterStatusComponent => "AutosplitterAttached", ComparisonTimeComponent => "TimeReal", ManualGameTimeComponent => "TimeGame",
        PossibleTimeSaveComponent or RunPredictionComponent => "PersonalBest", TotalPlaytimeComponent => "TimerStart",
        CurrentComparisonComponent => "TimeReal", CurrentTimingMethodComponent => "TimeGame", BlankSpaceComponent => "Rule",
        UnsupportedComponent => "StatusWarning", _ => "Edit",
    };

    /// <summary>Short muted detail beside a component (like the design's "9 rows", "game time").</summary>
    private static string Summary(LayoutComponent c) => c switch
    {
        TitleComponent t => t.ShowCategory ? "game · category" : "game",
        SplitsComponent sp => sp.AutoFill ? "fills window" : $"{sp.VisibleSplits} rows",
        SubsplitsComponent ss => ss.AutoFill ? "fills window" : $"{ss.VisibleSplits} rows",
        TimerComponent tm => tm.Source switch { TimerSource.GameTime => "game time", TimerSource.RealTime => "real time", _ => "current method" },
        UnsupportedComponent => "not supported",
        PossibleTimeSaveComponent pts => pts.Comparison is "" or "Current Comparison" ? "" : pts.Comparison,
        RunPredictionComponent rp => rp.Comparison is "" or "Current Comparison" ? "" : LayoutEvaluator.PredictionName(rp.Comparison),
        BlankSpaceComponent bs => $"{bs.Height:0} px",
        SoundComponent snd => snd.Sounds.Count(x => x.Files.Count > 0) is var n and > 0
            ? $"{n} sound{(n == 1 ? "" : "s")}{(SoundEffects.MissingFiles(snd).Count > 0 ? ", files missing" : "")}" : "no sounds",
        _ => "",
    };

    private void Preview()
    {
        for (int i = 0; i < DirectionButtons.Length; i++) Ui.Select(DirectionButtons[i], (int)_work.Direction == i);
        string selected = _list.SelectedIndex >= 0 && _list.SelectedIndex < _work.Components.Count ? _work.Components[_list.SelectedIndex].DisplayName : "Layout settings";
        _selection.Text = $"Selected: {selected} · " + (Scenario == PreviewScenario.Live
            ? "the preview shows your current splits and timer"
            : $"simulated state: {Scenarios.First(x => x.Scenario == Scenario).Label} (a private copy of your splits; the real timer is not changed)");
        _propertiesTitle.Text = _list.SelectedIndex >= 0 && _list.SelectedIndex < _work.Components.Count ? $"{selected} properties" : "Layout properties";
        Record();
        try
        {
            _work.Validate();
            _previewDoc = _work.Clone();
            _previewDirty = true;
            if (LiveTimerPreview.IsChecked == true) _app.PreviewLayout(_work.Clone());
            SyncPreviewHeight();
            Title = $"Layout Editor — {_work.Name}";
        }
        catch (LayoutFormatException ex)
        {
            Title = $"Layout Editor — {_work.Name} (invalid: {ex.Message})";
        }
    }

    private async Task SaveAsAsync()
    {
        var name = new TextBox { Text = _work.Name + " copy" };
        var dialog = new Window { Title = "Save layout as", Width = 360, SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        bool ok = false;
        var button = Button("Save", () => { ok = true; dialog.Close(); });
        dialog.Content = new StackPanel { Margin = new Thickness(12), Spacing = 8, Children = { name, button } };
        await dialog.ShowDialog(this);
        if (!ok) return;
        string n = name.Text?.Trim() ?? "";
        if (!ConfigStore.IsValidName(n))
        {
            await Dialogs.Message(this, "Invalid name", "Names are 1-64 characters without < > : \" / \\ | ? * @ and without a leading dot.");
            return;
        }
        string previous = _work.Name;
        _work.Name = n;
        if (!Apply())
        {
            _work.Name = previous;
            return;
        }
        _app.UseLayout(n);
    }

    private void ShowProperties(object target)
    {
        _properties.Children.Clear();
        _properties.Children.Add(new TextBlock { Text = target is LayoutComponent c ? c.DisplayName : "Layout", FontWeight = FontWeight.Bold, FontSize = 16 });
        AddEditors(target, _properties, target is LayoutComponent, grouped: true);
    }

    /// <summary>The settings sections, in order. General is always open; the others remember whether they are open.</summary>
    internal static readonly string[] Sections = ["General", "Columns", "Headings", "Typography", "Colors", "Background & images", "Borders", "Spacing & size", "Sounds"];
    private static readonly HashSet<string> _openSections = []; // remembered while LinuXSplit runs

    /// <summary>Which section a setting belongs to (by its type and name; the same rules for every component).</summary>
    internal static string SectionOf(object target, PropertyInfo p)
    {
        string n = p.Name;
        var t = p.PropertyType;
        if (p.GetCustomAttribute<CategoryAttribute>() is { } category) return category.Category;
        if (target is SoundComponent) return "Sounds";
        if (target is SubsplitsComponent && (n.StartsWith("Header", StringComparison.Ordinal) || n.StartsWith("SectionTimer", StringComparison.Ordinal) || n == "ShowHeader"))
            return "Headings";
        if (target is ISplitList && (t == typeof(List<SplitColumn>) || n is nameof(ISplitList.ShowDelta) or nameof(ISplitList.ShowSegmentTime) or nameof(ISplitList.DeltaRightmost)
                or nameof(ISplitList.ShowColumnLabels) or nameof(ISplitList.TwoRows) or nameof(ISplitList.SplitTimeDecimals) or nameof(ISplitList.DeltaDecimals)
                or nameof(ISplitList.DeltaDropDecimals) or nameof(ISplitList.SegmentTimeDecimals)))
            return "Columns";
        if (t == typeof(FontSpec) || n.Contains("Font") || n is "HeaderBold" or "DropShadows" or "ShadowColor" or "OutlineColor" or "TextOutlineColor" or "Overflow"
                or "MinFontScale" or "SmallDecimals" or "DecimalsScale")
            return "Typography";
        if (t == typeof(Background) || n == "Opacity") return "Background & images";
        if (n.StartsWith("Border", StringComparison.Ordinal)) return "Borders";
        if (n is "Padding" or "MinHeight" or "VerticalAlign" or "HorizontalWidth" or "LayoutPadding" or "ComponentSpacing" or "ContentInset" or "CellSpacing"
                or "RowHeight" or "Indent" or "Height" or "Width" or "IconSize")
            return "Spacing & size";
        if (n.EndsWith("Color", StringComparison.Ordinal) || n.EndsWith("Color2", StringComparison.Ordinal) || n is "UseRainbowColor" or "ShowBestSegments") return "Colors";
        return "General";
    }

    /// <summary>
    /// Generic editors for every public settable property of a simple type, plus nested style/background objects.
    /// <paramref name="grouped"/>: in sections (the layout's style settings join the layout's sections).
    /// </summary>
    private void AddEditors(object target, Panel panel, bool isComponent, bool grouped = false)
    {
        var items = new List<(string Section, object Target, PropertyInfo Property, Control Control)>();
        Collect(target, isComponent, grouped, items);
        if (!grouped)
        {
            foreach (var item in items) panel.Children.Add(item.Control);
            return;
        }
        foreach (string section in Sections.Concat(items.Select(i => i.Section).Distinct().Except(Sections)))
        {
            var members = items.Where(i => i.Section == section).ToList();
            if (members.Count == 0) continue;
            if (section == "General")
            {
                foreach (var item in members) panel.Children.Add(item.Control);
                continue;
            }
            var inner = new StackPanel { Spacing = 6 };
            foreach (var item in members) inner.Children.Add(item.Control);
            var reset = new Button { Content = "Reset to defaults", HorizontalAlignment = HorizontalAlignment.Left };
            ToolTip.SetTip(reset, $"Sets every {section.ToLowerInvariant()} setting here back to its default (Undo brings them back)");
            reset.Click += (_, _) =>
            {
                var defaults = new Dictionary<Type, object>();
                foreach (var (_, owner, property, _) in members)
                {
                    var fresh = defaults.TryGetValue(owner.GetType(), out var d) ? d : defaults[owner.GetType()] = Activator.CreateInstance(owner.GetType())!;
                    property.SetValue(owner, property.GetValue(fresh));
                }
                ShowProperties(target);
                Preview();
            };
            inner.Children.Add(reset);
            var expander = new Expander { Header = section, Content = inner, IsExpanded = _openSections.Contains(section), HorizontalAlignment = HorizontalAlignment.Stretch };
            expander.Expanded += (_, _) => _openSections.Add(section);
            expander.Collapsed += (_, _) => _openSections.Remove(section);
            panel.Children.Add(expander);
        }
    }

    private void Collect(object target, bool isComponent, bool grouped, List<(string, object, PropertyInfo, Control)> items)
    {
        foreach (var p in target.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.CanWrite && p.CanRead))
        {
            if (p.Name is "SchemaVersion" or "Components") continue;
            if (target is SoundComponent sound)
            {
                if (p.DeclaringType == typeof(LayoutComponent)) continue; // invisible: no fonts, colours or sizes
                if (p.Name == nameof(SoundComponent.Sounds)) { items.Add(("Sounds", target, p, SoundsEditor(sound))); continue; }
            }
            if (p.GetCustomAttribute<BrowsableAttribute>() is { Browsable: false }) continue; // stored LiveSplit XML and scale
            // Custom columns replace the legacy column switches.
            if (target is ISplitList { Columns: not null } && p.Name is nameof(SplitsComponent.ShowDelta) or nameof(SplitsComponent.ShowSegmentTime) or nameof(SplitsComponent.DeltaRightmost)) continue;
            if (grouped && p.PropertyType == typeof(LayoutStyle))
            {
                Collect(p.GetValue(target)!, false, grouped, items); // the layout's style settings, in the same sections
                continue;
            }
            string label = Humanize(p.Name);
            string? tip = p.GetCustomAttribute<DescriptionAttribute>()?.Description;
            Control? editor = p.PropertyType switch
            {
                var t when t == typeof(bool) => BoolEditor(target, p),
                var t when t == typeof(int) || t == typeof(double) => NumberEditor(target, p),
                var t when t.IsEnum => EnumEditor(target, p),
                var t when t == typeof(string) => StringEditor(target, p),
                var t when t == typeof(LayoutStyle) => Nested(p.GetValue(target)!, "Style"),
                var t when t == typeof(Background) => BackgroundEditor(target, p, isComponent),
                var t when t == typeof(FontSpec) => FontEditor(target, p, label, optional: isComponent || target is not LayoutStyle && p.GetValue(target) is null),
                var t when t == typeof(List<SplitColumn>) && target is LayoutComponent and ISplitList => ColumnsEditor((LayoutComponent)target),
                _ => null,
            };
            if (editor is null) continue;
            if (tip is not null) ToolTip.SetTip(editor, tip);
            items.Add((SectionOf(target, p), target, p, editor is Expander or StackPanel { Tag: "section" } ? editor : Row(label, editor)));
        }
    }

    private static Control Row(string label, Control editor) =>
        new PropertyRow { Children = { new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center }, editor } };

    private static Control Docked(Control c)
    {
        DockPanel.SetDock(c, Dock.Left);
        return c;
    }

    private Control Nested(object value, string header)
    {
        var inner = new StackPanel { Spacing = 6 };
        AddEditors(value, inner, false);
        return new Expander { Header = header, Content = inner, IsExpanded = true, HorizontalAlignment = HorizontalAlignment.Stretch };
    }

    private Control BackgroundEditor(object target, PropertyInfo p, bool optional)
    {
        var inner = new StackPanel { Spacing = 6 };
        void Build()
        {
            inner.Children.Clear();
            if (optional)
            {
                var on = new CheckBox { Content = "Own background", IsChecked = p.GetValue(target) is not null };
                on.IsCheckedChanged += (_, _) => { p.SetValue(target, on.IsChecked == true ? new Background { Color1 = "#00000000" } : null); Build(); Preview(); };
                inner.Children.Add(on);
            }
            if (p.GetValue(target) is { } bg) AddEditors(bg, inner, false);
        }
        Build();
        return new Expander { Header = "Background", Content = inner, IsExpanded = !optional };
    }

    /// <summary>
    /// A font (family, size, bold, italic). Optional for components: "Own font" replaces the layout's text font, "Own
    /// times font" its times font, "Own timer font" its timer font (Timer, Detailed Timer) and "Own right text font" the
    /// Text component's right text font.
    /// </summary>
    private Control FontEditor(object target, PropertyInfo p, string label, bool optional)
    {
        var st = _work.Style;
        var (check, header) = p.Name switch
        {
            nameof(LayoutComponent.TimesFont) => ("Own times font", "Times font"),
            nameof(TimerComponent.TimerFont) => ("Own timer font", "Timer font"),
            nameof(TextComponent.Font2) => ("Own right text font", "Right text font"),
            nameof(LayoutComponent.Font) => ("Own font", "Font"),
            _ => ("Own font", label),
        };
        FontSpec Start() => p.Name switch
        {
            nameof(LayoutComponent.TimesFont) => new FontSpec { Family = st.TimesFont.Family, Size = st.TimesFont.Size > 0 ? st.TimesFont.Size : st.FontSize, Bold = st.TimesFont.Bold, Italic = st.TimesFont.Italic },
            // The timer's size settings give the size; only the family and style are the component's own.
            nameof(TimerComponent.TimerFont) => new FontSpec { Family = st.TimerFont.Family.Length > 0 ? st.TimerFont.Family : st.FontFamily, Bold = st.TimerFont.Bold, Italic = st.TimerFont.Italic },
            // The right text starts from what it shows now: the component's own font, else the layout's text font.
            nameof(TextComponent.Font2) when target is LayoutComponent { Font: { } own } => own.Clone(),
            _ => new FontSpec { Family = st.FontFamily, Size = st.FontSize, Bold = st.FontBold, Italic = st.FontItalic },
        };
        var inner = new StackPanel { Spacing = 6 };
        void Build()
        {
            inner.Children.Clear();
            if (optional)
            {
                var on = new CheckBox { Content = check, IsChecked = p.GetValue(target) is not null };
                on.IsCheckedChanged += (_, _) =>
                {
                    p.SetValue(target, on.IsChecked == true ? Start() : null);
                    Build();
                    Preview();
                };
                inner.Children.Add(on);
            }
            if (p.GetValue(target) is { } font) AddEditors(font, inner, false);
        }
        Build();
        return new Expander { Header = optional ? header : label, Content = inner, IsExpanded = !optional, HorizontalAlignment = HorizontalAlignment.Stretch };
    }

    /// <summary>
    /// A split list's custom columns: on/off (starting from the shown legacy columns), then each column with a LiveSplit
    /// type preset, its own settings (start, update, trigger, comparison, timing method), move and remove buttons.
    /// </summary>
    private Control ColumnsEditor(LayoutComponent component)
    {
        var sp = (ISplitList)component;
        var inner = new StackPanel { Spacing = 6 };
        void Changed() { ShowProperties(component); Preview(); }
        var on = new CheckBox { Content = "Custom columns", IsChecked = sp.Columns is not null };
        ToolTip.SetTip(on, "Own columns like LiveSplit's (any comparison or timing method); off = the Show Delta / Show Segment Time columns");
        on.IsCheckedChanged += (_, _) =>
        {
            if (on.IsChecked == true) sp.Columns ??= SplitColumn.Legacy(sp.ShowDelta, sp.ShowSegmentTime, sp.DeltaRightmost);
            else if (sp.Columns is { } columns)
            {
                // Back to the legacy switches: the closest equivalent of the custom columns.
                var types = columns.Select(c => c.LiveSplitType).ToList();
                int delta = types.FindIndex(t => t.Contains("Delta")), time = types.FindIndex(t => t.Contains("SplitTime"));
                sp.ShowDelta = delta >= 0;
                sp.ShowSegmentTime = types.Any(t => t.Contains("SegmentTime"));
                sp.DeltaRightmost = delta >= 0 && (time < 0 || delta < time);
                sp.Columns = null;
            }
            Changed();
        };
        inner.Children.Add(on);
        if (sp.Columns is { } list)
        {
            inner.Children.Add(new TextBlock { Text = "The first column is the rightmost (LiveSplit's order).", Opacity = 0.7, TextWrapping = TextWrapping.Wrap });
            for (int i = 0; i < list.Count; i++)
            {
                int index = i;
                var column = list[i];
                var box = new StackPanel { Spacing = 6 };
                var header = new DockPanel();
                var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
                Button Small(string text, string tip, bool enabled, Action act)
                {
                    var b = new Button { Content = text, IsEnabled = enabled, Padding = new Thickness(8, 2) };
                    ToolTip.SetTip(b, tip);
                    b.Click += (_, _) => { act(); Changed(); };
                    return b;
                }
                buttons.Children.Add(Small("↑", "Move right (earlier)", index > 0, () => (list[index - 1], list[index]) = (list[index], list[index - 1])));
                buttons.Children.Add(Small("↓", "Move left (later)", index < list.Count - 1, () => (list[index + 1], list[index]) = (list[index], list[index + 1])));
                buttons.Children.Add(Small("✕", "Remove this column", list.Count > 1, () => list.RemoveAt(index)));
                DockPanel.SetDock(buttons, Dock.Right);
                header.Children.Add(buttons);
                header.Children.Add(new TextBlock { Text = $"{index + 1}. {(column.Name.Length > 0 ? column.Name : "(no name)")}", FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center });
                box.Children.Add(header);
                // LiveSplit's six column types set start, update and trigger together; "Custom" keeps other combinations;
                // CustomVariable shows a run or autosplitter variable instead of a time.
                var presets = SplitColumn.LiveSplitTypes.Select(t => t.Type).Append("CustomVariable").Append("Custom").ToList();
                string current = column.Variable.Length > 0 ? "CustomVariable"
                    : SplitColumn.LiveSplitTypes.FirstOrDefault(t => t.Start == column.StartWith && t.Update == column.UpdateWith && t.Trigger == column.UpdateTrigger).Type ?? "Custom";
                var preset = new ComboBox { ItemsSource = presets, SelectedItem = current };
                preset.SelectionChanged += (_, _) =>
                {
                    if (preset.SelectedItem is not string type || type == "Custom" || type == current) return;
                    if (type == "CustomVariable") column.Variable = column.Name.Length > 0 ? column.Name : "Variable";
                    else
                    {
                        column.Variable = "";
                        var t = SplitColumn.LiveSplitTypes.First(x => x.Type == type);
                        (column.StartWith, column.UpdateWith, column.UpdateTrigger) = (t.Start, t.Update, t.Trigger);
                    }
                    Changed();
                };
                ToolTip.SetTip(preset, "LiveSplit column type (sets Start With, Update With and Update Trigger; CustomVariable shows a variable)");
                box.Children.Add(Row("Type", preset));
                if (column.Variable.Length > 0)
                {
                    // LiveSplit names a variable column after its variable.
                    var variable = new TextBox { Text = column.Variable };
                    variable.LostFocus += (_, _) =>
                    {
                        string name = (variable.Text ?? "").Trim();
                        if (name.Length == 0 || name == column.Variable) return;
                        column.Variable = column.Name = name;
                        Changed();
                    };
                    ToolTip.SetTip(variable, "Name of a custom variable from the splits file or set by a WebAssembly autosplitter; finished splits show the value at the split, the current split the live value");
                    box.Children.Add(Row("Variable", variable));
                }
                else AddEditors(column, box, false);
                inner.Children.Add(new Border { BorderBrush = Ui.StrongLine, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Padding = new Thickness(8), Child = box });
            }
            var add = new Button { Content = "Add column" };
            add.Click += (_, _) => { list.Add(SplitColumn.FromLiveSplit("Column", "SplitTime")); Changed(); };
            add.IsEnabled = list.Count < LayoutDocument.MaxSplitColumns;
            inner.Children.Add(add);
        }
        inner.Tag = "section"; // shown in the Columns section as it is
        return inner;
    }

    /// <summary>Typing or spinning one setting is one undo step.</summary>
    private static string MergeKey(object target, PropertyInfo p) => $"{System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(target)}.{p.Name}";

    /// <summary>
    /// Sound Effects: per event the sound files (one is picked at random), the volume, Test and the files that are
    /// missing. Test plays the working copy's sound on purpose; timer events use the applied layout only.
    /// </summary>
    private Control SoundsEditor(SoundComponent sound)
    {
        var panel = new StackPanel { Spacing = 6, Tag = "section" };
        var output = _app.Sounds.Output;
        panel.Children.Add(new TextBlock
        {
            Text = output.Available ? $"Played with {output.Name}. Sounds play on timer events only." : $"No audio player found: {output.Name}.",
            TextWrapping = TextWrapping.Wrap, Opacity = 0.8,
        });
        if (output is ProcessSoundOutput player && player.Available)
        {
            panel.Children.Add(OutputDeviceEditor(player));
            if (!player.SupportsVolume)
                panel.Children.Add(new TextBlock
                {
                    Text = "aplay cannot change the volume: sounds play at full volume (the volume settings are kept for LiveSplit and other players). Install PipeWire (pw-play) or PulseAudio (paplay) to use them.",
                    TextWrapping = TextWrapping.Wrap, Foreground = Ui.Warning, Tag = "volume-unsupported",
                });
        }
        var stop = new Button { Content = "Stop sound", HorizontalAlignment = HorizontalAlignment.Left };
        stop.Click += (_, _) => _app.Sounds.Stop();
        panel.Children.Add(stop);
        foreach (var type in Enum.GetValues<SoundEvent>())
        {
            var setting = sound.Of(type);
            var box = new StackPanel { Spacing = 3, Margin = new Thickness(0, 4, 0, 0) };
            var volume = new NumericUpDown { Value = setting.Volume, Minimum = 0, Maximum = 100, Increment = 5, FormatString = "0", Width = 110 };
            ToolTip.SetTip(volume, "Volume of this sound (0-100), multiplied by the general volume");
            volume.ValueChanged += (_, _) =>
            {
                sound.Edit(type).Volume = (int)(volume.Value ?? 100);
                _mergeKey = $"{System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(sound)}.Sound.{type}";
                Preview();
            };
            var add = new Button { Content = "Add file…" };
            add.Click += async (_, _) =>
            {
                var files = await StorageProvider.OpenFilePickerAsync(new Avalonia.Platform.Storage.FilePickerOpenOptions
                {
                    Title = $"Sound for {SoundEffects.Label(type)}", AllowMultiple = true,
                    FileTypeFilter = [new Avalonia.Platform.Storage.FilePickerFileType("Sounds") { Patterns = ["*.wav", "*.mp3", "*.ogg", "*.oga", "*.opus", "*.flac"] }],
                });
                AddSoundFiles(sound, type, files.Select(f => Avalonia.Platform.Storage.StorageProviderExtensions.TryGetLocalPath(f)).OfType<string>());
            };
            var test = new Button { Content = "Test", IsEnabled = setting.Files.Count > 0 };
            ToolTip.SetTip(test, "Play this sound now");
            test.Click += (_, _) => { _testedSound = true; _app.Sounds.Preview(sound, type); };
            box.Children.Add(new TextBlock { Text = SoundEffects.Label(type), FontWeight = FontWeight.SemiBold });
            var controls = new WrapPanel { ItemSpacing = 6, LineSpacing = 4 };
            controls.Children.Add(new TextBlock { Text = "Volume", VerticalAlignment = VerticalAlignment.Center });
            controls.Children.Add(volume);
            controls.Children.Add(add);
            controls.Children.Add(test);
            box.Children.Add(controls);
            foreach (string file in setting.Files.ToList())
            {
                bool exists = File.Exists(file);
                var remove = new Button { Content = "Remove", Padding = new Thickness(6, 1) };
                remove.Click += (_, _) => { sound.Edit(type).Files.Remove(file); Changed(); };
                var line = new DockPanel();
                DockPanel.SetDock(remove, Dock.Right);
                line.Children.Add(remove);
                var fileName = new TextBlock
                {
                    Text = exists ? Path.GetFileName(file) : $"{Path.GetFileName(file)} (not found)", TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0),
                };
                if (!exists) fileName.Foreground = Ui.Error;
                line.Children.Add(fileName);
                ToolTip.SetTip(line, exists ? file : $"{file}\nThis file does not exist on this computer; the sound is skipped.");
                box.Children.Add(line);
            }
            panel.Children.Add(box);
        }
        return panel;
    }

    /// <summary>The Sound Effects output device list (Stage F.4): this computer's setting, saved at once, not part of the layout.</summary>
    internal ComboBox? SoundDeviceBox { get; private set; }

    private Control OutputDeviceEditor(ProcessSoundOutput player)
    {
        var box = new ComboBox { MinWidth = 200, MaxWidth = 300, HorizontalAlignment = HorizontalAlignment.Left };
        Avalonia.Automation.AutomationProperties.SetName(box, "Sound output device");
        ToolTip.SetTip(box, "Where sounds are played. System default follows your desktop's audio settings. Saved for this computer (not in the layout). When the device is not connected, sounds play on the system default.");
        var refresh = new Button { Content = "Refresh" };
        ToolTip.SetTip(refresh, "List the audio outputs again (after plugging in a device)");
        List<AudioDevice?> entries = [];
        bool filling = false;
        void Fill(bool fresh)
        {
            filling = true;
            var devices = player.Devices(fresh);
            string chosen = _app.Settings.Sound.OutputDevice;
            entries = [null, .. devices];
            var labels = new List<string> { "System default" };
            labels.AddRange(devices.Select(d => d.Label));
            int index = 0;
            if (chosen.Length > 0)
            {
                index = devices.ToList().FindIndex(d => d.Id == chosen) + 1;
                if (index == 0)
                {
                    // Remembered but not connected now: shown as such (sounds go to the system default meanwhile).
                    string label = _app.Settings.Sound.OutputDeviceLabel.Length > 0 ? _app.Settings.Sound.OutputDeviceLabel : chosen;
                    entries.Add(new AudioDevice(chosen, label));
                    labels.Add($"{label} (not connected)");
                    index = labels.Count - 1;
                }
            }
            box.ItemsSource = labels;
            box.SelectedIndex = index;
            filling = false;
        }
        Fill(false);
        box.SelectionChanged += (_, _) =>
        {
            if (filling || box.SelectedIndex < 0 || box.SelectedIndex >= entries.Count) return;
            var device = entries[box.SelectedIndex];
            if ((device?.Id ?? "") == _app.Settings.Sound.OutputDevice) return;
            _app.SetSoundDevice(device);
        };
        refresh.Click += (_, _) => Fill(true);
        SoundDeviceBox = box;
        return new WrapPanel
        {
            ItemSpacing = 6, LineSpacing = 4,
            Children = { new TextBlock { Text = "Output device", VerticalAlignment = VerticalAlignment.Center }, box, refresh },
        };
    }

    /// <summary>Adds sound files to an event (the file picker; tests). At most 32 per event.</summary>
    internal void AddSoundFiles(SoundComponent sound, SoundEvent type, IEnumerable<string> files)
    {
        var list = sound.Edit(type).Files;
        foreach (string f in files) if (list.Count < 32 && !list.Contains(f)) list.Add(f);
        Changed(); // the component list's summary counts the sounds
    }

    private Control BoolEditor(object target, PropertyInfo p)
    {
        var box = new CheckBox { IsChecked = (bool)p.GetValue(target)! };
        box.IsCheckedChanged += (_, _) => { p.SetValue(target, box.IsChecked == true); Preview(); };
        return box;
    }

    private Control NumberEditor(object target, PropertyInfo p)
    {
        bool isInt = p.PropertyType == typeof(int);
        var range = p.GetCustomAttribute<System.ComponentModel.DataAnnotations.RangeAttribute>();
        var box = new NumericUpDown { Value = Convert.ToDecimal(p.GetValue(target)), Increment = 1, FormatString = isInt ? "0" : "0.##", Minimum = 0, MinWidth = 124 }; // room for four digits
        if (range is not null)
        {
            box.Minimum = Convert.ToDecimal(range.Minimum);
            box.Maximum = Convert.ToDecimal(range.Maximum);
            if (!isInt && Convert.ToDouble(range.Maximum) <= 1) box.Increment = 0.05m;
        }
        box.ValueChanged += (_, _) =>
        {
            decimal v = box.Value ?? 0;
            p.SetValue(target, isInt ? (object)(int)v : (double)v);
            _mergeKey = MergeKey(target, p);
            Preview();
            if (p.Name == "Width" && LiveTimerPreview.IsChecked == true) _app.PreviewLayout(_work.Clone());
        };
        return box;
    }

    private Control EnumEditor(object target, PropertyInfo p)
    {
        var box = new ComboBox { ItemsSource = Enum.GetValues(p.PropertyType), SelectedItem = p.GetValue(target) };
        box.SelectionChanged += (_, _) => { if (box.SelectedItem is { } v) { p.SetValue(target, v); Preview(); } };
        return box;
    }

    private Control StringEditor(object target, PropertyInfo p)
    {
        var box = new TextBox { Text = (string?)p.GetValue(target) ?? "" };
        bool isColor = p.Name.Contains("Color");
        var swatch = new Border { Width = 22, Height = 22, Margin = new Thickness(6, 0, 0, 0), BorderBrush = Ui.StrongLine, BorderThickness = new Thickness(1) };
        void Paint() => swatch.Background = LayoutColor.TryParse(box.Text ?? "", out var c) ? LayoutView.Brush(c) : Brushes.Transparent;
        box.TextChanged += (_, _) =>
        {
            p.SetValue(target, box.Text ?? "");
            if (isColor) Paint();
            _mergeKey = MergeKey(target, p);
            Preview();
        };
        if (p.Name is "FontFamily" or "Family")
        {
            // Installed fonts; a layout's font that is not installed stays selectable (its fallbacks are used).
            var names = FontManager.Current.SystemFonts.Select(f => f.Name).Order().ToList();
            if ((box.Text ?? "").Length > 0 && !names.Contains(box.Text!)) names.Insert(0, box.Text!);
            var fonts = new ComboBox { ItemsSource = names.Prepend("").ToList(), SelectedItem = box.Text };
            if ((box.Text ?? "").Length > 0 && LinuxSplit.Layout.FontFallbacks.For(box.Text!).Count > 1)
                ToolTip.SetTip(fonts, "If not installed: " + string.Join(", ", LinuxSplit.Layout.FontFallbacks.For(box.Text!).Skip(1)));
            fonts.SelectionChanged += (_, _) => box.Text = (string?)fonts.SelectedItem ?? "";
            return fonts;
        }
        if (p.Name is "Comparison" or "HeaderComparison")
        {
            // "Current Comparison" follows the timer; then the run's comparisons. A name the run lacks stays selectable
            // (LiveSplit then falls back to the current comparison).
            var names = _app.Engine.Snapshot().Comparisons.Prepend("Current Comparison").Distinct().ToList();
            if ((box.Text ?? "").Length > 0 && !names.Contains(box.Text!)) names.Add(box.Text!);
            var comparisons = new ComboBox { ItemsSource = names, SelectedItem = (box.Text ?? "").Length > 0 ? box.Text : "Current Comparison" };
            comparisons.SelectionChanged += (_, _) => box.Text = (string?)comparisons.SelectedItem ?? "Current Comparison";
            return comparisons;
        }
        if (!isColor) return box;
        Paint();
        DockPanel.SetDock(swatch, Dock.Right);
        return new DockPanel { Children = { swatch, box } };
    }
}

/// <summary>Layout profiles (use, duplicate, rename, delete), automatic switching rules, and backups (create, restore).</summary>
public sealed class LayoutsWindow : Window
{
    private readonly AppController _app;
    private readonly ListBox _layouts = new() { MaxHeight = 220 };
    private readonly ListBox _backups = new() { MaxHeight = 180 };
    private readonly TextBox _rules = new() { AcceptsReturn = true, Height = 110, FontFamily = Branding.MonoFont };
    private readonly TextBlock _message = new TextBlock { TextWrapping = TextWrapping.Wrap }.Classes("secondary");

    public LayoutsWindow(AppController app)
    {
        _app = app;
        Title = "Layouts & Backups";
        Width = 560;
        Height = 720;
        MinWidth = 460;
        MinHeight = 480;
        var s = app.Settings;
        var auto = new CheckBox { Content = "Switch layouts automatically by game/category", IsChecked = s.AutoSwitchLayouts };
        _rules.Text = string.Join("\n", s.LayoutRules.Select(r => $"{r.Game} | {r.Category} | {r.Layout}"));
        _layouts.SelectionChanged += (_, _) => ShowBackups();
        var use = B("Use", () => Do(n => app.UseLayout(n)));
        var duplicate = B("Duplicate", () => Do(n =>
        {
            var copy = app.Store.LoadLayout(n);
            copy.Name = Unique(n + " copy");
            app.Store.SaveLayout(copy, backup: false);
        }));
        var delete = Ui.DangerButton("Delete…");
        delete.Click += async (_, _) =>
        {
            if (_layouts.SelectedItem is not string target) return;
            if (target != "Default" && !await Dialogs.Ask(this, "Delete layout?", $"Delete the layout \"{target}\" and its backups? This cannot be undone.", "Delete", "Cancel")) return;
            Do(n =>
            {
                if (n == "Default") throw new LayoutFormatException("The Default layout cannot be deleted.");
                app.Store.DeleteLayout(n);
                if (s.ActiveLayout == n) app.UseLayout("Default");
            });
        };
        var backup = B("Back up now", () => Do(n => app.Store.Backup(n, "manual")));
        var restore = B("Restore selected backup", () =>
        {
            if (_backups.SelectedIndex < 0 || _layouts.SelectedItem is not string n) return;
            var b = app.Store.ListBackups(n)[_backups.SelectedIndex];
            var doc = app.Store.RestoreBackup(b);
            if (app.Layout.Name == n) app.SaveLayout(doc);
            _message.Text = $"Restored {n} from {b.CreatedUtc.ToLocalTime():g} (the replaced version was backed up).";
            ShowBackups();
        });
        var saveRules = B("Save rules", () =>
        {
            var rules = new List<LayoutRule>();
            foreach (string line in (_rules.Text ?? "").Split('\n').Where(l => l.Trim().Length > 0))
            {
                var parts = line.Split('|').Select(x => x.Trim()).ToArray();
                if (parts.Length != 3 || parts[2].Length == 0) { _message.Text = $"Invalid rule '{line}'. Use: Game | Category (may be empty) | Layout"; return; }
                rules.Add(new LayoutRule { Game = parts[0], Category = parts[1], Layout = parts[2] });
            }
            s.LayoutRules = rules;
            s.AutoSwitchLayouts = auto.IsChecked == true;
            app.SaveSettings();
            app.ReloadSettings();
            _message.Text = "Rules saved.";
        });
        use.Classes.Add("primary");
        ToolTip.SetTip(use, "Show the selected layout on the timer window.");
        ToolTip.SetTip(backup, "Save a copy of the selected layout now (copies are also made automatically before every overwrite).");
        ToolTip.SetTip(restore, "Replace the selected layout with the chosen backup. The current version is backed up first.");
        _layouts.MinHeight = 120;
        _backups.MinHeight = 100;
        Avalonia.Automation.AutomationProperties.SetName(_layouts, "Layouts");
        Avalonia.Automation.AutomationProperties.SetName(_backups, "Backups of the selected layout");
        Avalonia.Automation.AutomationProperties.SetName(_rules, "Layout switching rules");
        var actions = new WrapPanel { ItemSpacing = Ui.Space.Buttons, LineSpacing = Ui.Space.S, Margin = new Thickness(0, Ui.Space.M, 0, 0), Children = { use, duplicate, backup, delete } };
        Content = new ScrollViewer
        {
            Content = new StackPanel
            {
                Spacing = Ui.Space.Section, Margin = new Thickness(0, 0, 4, 0),
                Children =
                {
                    Ui.Panel(new StackPanel { Children = { _layouts, actions } }, "Layouts"),
                    Ui.Panel(new StackPanel
                    {
                        Spacing = Ui.Space.M,
                        Children =
                        {
                            Ui.MutedText("Newest first. A backup is made automatically before every overwrite."),
                            _backups,
                            restore,
                        },
                    }, "Backups of the selected layout"),
                    Ui.Panel(new StackPanel
                    {
                        Spacing = Ui.Space.M,
                        Children = { auto, Ui.MutedText("One rule per line: Game | Category (empty = any) | Layout"), _rules, saveRules },
                    }, "Automatic switching"),
                    _message,
                },
            },
        };
        Refresh();
    }

    private static Button B(string text, Action action)
    {
        var b = new Button { Content = text };
        b.Click += (_, _) => action();
        return b;
    }

    private string Unique(string name)
    {
        var existing = _app.Store.ListLayouts();
        string candidate = name;
        for (int i = 2; existing.Contains(candidate); i++) candidate = $"{name} {i}";
        return candidate;
    }

    private void Do(Action<string> action)
    {
        if (_layouts.SelectedItem is not string name) return;
        try
        {
            action(name);
            _message.Text = "";
        }
        catch (Exception ex) when (ex is LayoutFormatException or IOException or ArgumentException)
        {
            _message.Text = ex.Message;
        }
        Refresh();
    }

    private void Refresh()
    {
        var names = _app.Store.ListLayouts();
        _layouts.ItemsSource = names.Select(n => n).ToList();
        _layouts.SelectedItem = names.Contains(_app.Layout.Name) ? _app.Layout.Name : names.FirstOrDefault();
        ShowBackups();
    }

    private void ShowBackups() =>
        _backups.ItemsSource = _layouts.SelectedItem is string n
            ? _app.Store.ListBackups(n).Select(b => $"{b.CreatedUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss}  ({b.Reason})").ToList()
            : null;
}

/// <summary>
/// A setting row: the label (wrapped when long) left of its editor when both fit, else the editor below the label at
/// full width, so nothing is cut off at large display scales or in narrow panels. Children: label, editor.
/// </summary>
public sealed class PropertyRow : DockPanel
{
    public const double LabelWidth = 170;
    private bool _stacked;

    private double LabelColumn(double available) => Math.Min(LabelWidth, Math.Max(80, available * 0.5));

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Children.Count < 2) return base.MeasureOverride(availableSize);
        var label = Children[0];
        var editor = Children[1];
        double width = double.IsInfinity(availableSize.Width) ? 2 * LabelWidth + 200 : availableSize.Width;
        double column = LabelColumn(width);
        editor.Measure(new Size(double.PositiveInfinity, availableSize.Height));
        double natural = editor.DesiredSize.Width;
        _stacked = column + natural > width + 0.5;
        if (_stacked)
        {
            label.Measure(new Size(width, availableSize.Height));
            editor.Measure(new Size(width, availableSize.Height));
            return new Size(Math.Min(width, Math.Max(label.DesiredSize.Width, editor.DesiredSize.Width)), label.DesiredSize.Height + 4 + editor.DesiredSize.Height);
        }
        label.Measure(new Size(column, availableSize.Height));
        editor.Measure(new Size(width - column, availableSize.Height));
        return new Size(Math.Min(width, column + editor.DesiredSize.Width), Math.Max(label.DesiredSize.Height, editor.DesiredSize.Height));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (Children.Count < 2) return base.ArrangeOverride(finalSize);
        var label = Children[0];
        var editor = Children[1];
        if (_stacked)
        {
            label.Arrange(new Rect(0, 0, finalSize.Width, label.DesiredSize.Height));
            editor.Arrange(new Rect(0, label.DesiredSize.Height + 4, finalSize.Width, editor.DesiredSize.Height));
            return finalSize;
        }
        double column = LabelColumn(finalSize.Width);
        label.Arrange(new Rect(0, 0, column, finalSize.Height));
        editor.Arrange(new Rect(column, 0, Math.Max(0, finalSize.Width - column), finalSize.Height));
        return finalSize;
    }
}

