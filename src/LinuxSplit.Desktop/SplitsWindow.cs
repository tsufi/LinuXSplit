using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using LinuxSplit.Layout;
using LinuxSplit.Timing;

namespace LinuxSplit.Desktop;

/// <summary>
/// Edit Splits: game, category, offset and attempts above a table of segments (icon, group, name, Personal Best split
/// and segment times, best segments and custom comparisons) for Real Time or Game Time. Edits work on a copy
/// (<see cref="RunEditor"/>) with undo/redo; Apply hands the result to the timer (backing up the previous run when times
/// changed), Save also writes the splits file, Cancel discards. Nothing can be applied while a run is in progress.
/// </summary>
public sealed class SplitsWindow : Window
{
    private readonly AppController _app;
    private readonly TextBox _game = new() { PlaceholderText = "Game" };
    private readonly TextBox _category = new() { PlaceholderText = "Category" };
    private readonly TextBox _offset = new() { Width = 110, FontFamily = Branding.MonoFont, TextAlignment = TextAlignment.Right };
    private readonly TextBox _attempts = new() { Width = 80, FontFamily = Branding.MonoFont, TextAlignment = TextAlignment.Right };
    private readonly Button _realTime, _gameTime;
    private readonly Image _gameIconImage = new() { Width = 28, Height = 28, Stretch = Stretch.Uniform };
    private readonly Button _gameIcon;
    private readonly TextBlock _sumOfBest = new() { FontFamily = Branding.MonoFont }, _personalBest = new() { FontFamily = Branding.MonoFont },
        _timeSave = new() { FontFamily = Branding.MonoFont }, _methodNote = new() { Foreground = Ui.Muted, FontSize = 11 };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
    private readonly Border _lockBanner;
    private readonly Button _apply = Ui.SecondaryButton("Apply"), _save = Ui.Primary("Save"), _cancel = Ui.SecondaryButton("Cancel");
    private readonly Dictionary<string, Button> _tools = [];
    private readonly Dictionary<string, Bitmap?> _iconCache = [];
    private bool _closeConfirmed;
    private static string _internalClipboard = "";
    /// <summary>The timer's run when the editor opened or last applied (to notice attempts recorded meanwhile, e.g. by global hotkeys).</summary>
    private (ulong, ulong) _baseFingerprint;
    private Run _baseRun;

    /// <summary>Tests: replaces the image file picker (returns a path or null).</summary>
    internal static Func<string?>? PickImageForTests { get; set; }

    internal RunEditor Editor { get; }
    internal SplitsTable Table { get; }
    internal string StatusText => _status.Text ?? "";
    internal bool StatusIsError { get; private set; }
    internal bool Locked => _app.Engine.Phase != RunPhase.NotRunning;
    internal Button ApplyButton => _apply;
    internal Button SaveButton => _save;
    internal IReadOnlyDictionary<string, Button> Tools => _tools;
    internal TextBox GameBox => _game;
    internal TextBox CategoryBox => _category;
    internal TextBox OffsetBox => _offset;
    internal TextBox AttemptsBox => _attempts;
    internal Border LockBanner => _lockBanner;

    public SplitsWindow(AppController app)
    {
        _app = app;
        Title = "Edit Splits";
        Width = 1000;
        Height = 660;
        MinWidth = 760;
        MinHeight = 480;
        _baseRun = app.Engine.Run;
        _baseFingerprint = LinuxSplit.Configuration.LssFile.Hash(_baseRun);
        Editor = new RunEditor(_baseRun) { Method = app.Engine.TimingMethod, SimpleSumOfBest = app.Settings.Comparisons.SimpleSumOfBest };
        Table = new SplitsTable(Editor, IconImage);
        Table.Status += SetStatus;
        Table.Command += RunCommand;
        Table.IconRequested += (row, anchor) => ShowIconMenu(anchor, rows: Table.SelectedRows.Contains(row) ? Table.SelectedRows.ToList() : [row]);
        Table.SelectionChanged += UpdateTools;
        Table.ContextMenu = BuildTableMenu();

        // Run details.
        _gameIcon = new Button { Content = _gameIconImage, Padding = new Thickness(4), Width = 40, Height = 40, VerticalAlignment = VerticalAlignment.Bottom }.Classes("tool");
        ToolTip.SetTip(_gameIcon, "Game icon: choose or remove");
        _gameIcon.Click += (_, _) => ShowIconMenu(_gameIcon, rows: null);
        foreach (var box in new[] { _game, _category, _offset, _attempts })
        {
            box.LostFocus += (_, _) => CommitFields();
            box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { CommitFields(); e.Handled = true; } };
        }
        ToolTip.SetTip(_offset, "Start offset (negative for a countdown). " + TimeText.Help);
        ToolTip.SetTip(_attempts, "Number of attempts started");
        var (methodControl, methodButtons) = Ui.Segments("Real Time", "Game Time");
        (_realTime, _gameTime) = (methodButtons[0], methodButtons[1]);
        _realTime.Click += (_, _) => SetMethod(TimingMethod.RealTime);
        _gameTime.Click += (_, _) => SetMethod(TimingMethod.GameTime);
        ToolTip.SetTip(methodControl, "Which times the table shows and edits. Real Time and Game Time are stored separately.");

        var details = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,2*,1.4*,Auto,Auto,Auto"), ColumnSpacing = 10 };
        details.Children.Add(_gameIcon);
        details.Children.Add(Col(Ui.Field("Game", _game), 1));
        details.Children.Add(Col(Ui.Field("Category", _category), 2));
        details.Children.Add(Col(Ui.Field("Offset", _offset), 3));
        details.Children.Add(Col(Ui.Field("Attempts", _attempts), 4));
        details.Children.Add(Col(Ui.Field("Timing method", methodControl), 5));

        // Toolbar.
        var toolbar = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 4, LineSpacing = 4 };
        void Group(params Control[] controls)
        {
            if (toolbar.Children.Count > 0) toolbar.Children.Add(Ui.ToolbarSeparator());
            toolbar.Children.AddRange(controls);
        }
        Group(Tool("insertabove", "Insert above", "Insert a segment above (Shift+Insert)"), Tool("insertbelow", "Insert below", "Insert a segment below (Insert)"),
              Tool("remove", "Remove", "Remove the selected segments; their times merge into the next segment (Ctrl+Delete)"));
        Group(Tool("moveup", "Move up", "Move the selected segments up (Alt+Up); drag the ⋮⋮ handle to move further"),
              Tool("movedown", "Move down", "Move the selected segments down (Alt+Down)"));
        Group(Tool("undo", "Undo", "Undo (Ctrl+Z)"), Tool("redo", "Redo", "Redo (Ctrl+Y or Ctrl+Shift+Z)"));
        var comparisons = Tool("comparisons", "Comparisons ▾", "Add, rename or delete custom comparisons", command: false);
        comparisons.Flyout = ComparisonsMenu();
        var times = Tool("times", "Clear & reset ▾", "Clear selected times, reset PB or best segments, clear history, reset attempts, clean Sum of Best", command: false);
        times.Flyout = ResetMenu();
        var history = Tool("history", "History…", "Attempt and segment history: review, search, delete attempts or entries", command: false);
        history.Click += async (_, _) => await ShowHistoryAsync();
        var metadata = Tool("metadata", "Metadata…", "Platform, region, emulator, run id and variables saved with the splits", command: false);
        metadata.Click += async (_, _) => await ShowMetadataAsync();
        Group(comparisons, times, history, metadata);

        _lockBanner = Ui.Banner(Ui.Kind.Warning, "The timer is running. You can look at and edit the splits, but Apply and Save are available only after the run is reset.");
        _lockBanner.IsVisible = false;
        _lockBanner.Margin = new Thickness(0, 0, 0, 8);

        // Footer: derived values, status, buttons.
        var derived = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 18,
            Children = { Derived("Sum of Best", _sumOfBest), Derived("Personal Best", _personalBest), Derived("Possible time save", _timeSave), _methodNote },
        };
        _apply.Click += async (_, _) => await ApplyAsync();
        _save.Click += async (_, _) => await SaveAsync();
        _cancel.Click += (_, _) => Close();
        ToolTip.SetTip(_apply, "Use the edited splits in the timer now (the splits file is written by Save)");
        ToolTip.SetTip(_save, "Apply and save the splits file");
        ToolTip.SetTip(_cancel, "Close without applying (Escape)");
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { _cancel, _apply, _save } };
        var footer = new DockPanel { Children = { Ui.Docked(buttons, Dock.Right), _status } };

        Content = new DockPanel
        {
            Margin = new Thickness(12),
            Children =
            {
                Ui.Docked(details, Dock.Top),
                Ui.Docked(new Border { Child = toolbar, Margin = new Thickness(0, 12, 0, 8) }, Dock.Top),
                Ui.Docked(_lockBanner, Dock.Top),
                Ui.Docked(new Border { Child = footer, Margin = new Thickness(0, 10, 0, 0) }, Dock.Bottom),
                Ui.Docked(new Border { Child = derived, Margin = new Thickness(2, 8, 0, 0) }, Dock.Bottom),
                Table,
            },
        };

        Editor.Changed += OnEditorChanged;
        Action<TimerEvent> onTimer = _ => Dispatcher.UIThread.Post(UpdateLock);
        app.Engine.EventRaised += onTimer;
        Closed += (_, _) => app.Engine.EventRaised -= onTimer;
        Closing += OnClosing;
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && !Table.IsEditing) { e.Handled = true; Close(); }
            else if (e.Key == Key.S && e.KeyModifiers == KeyModifiers.Control) { e.Handled = true; _ = SaveAsync(); }
        };
        Opened += (_, _) => { Table.Focus(); Table.Select(0, 1); };
        LoadFields();
        OnEditorChanged();
    }

    private static Control Col(Control c, int column) { Grid.SetColumn(c, column); return c; }

    private static StackPanel Derived(string label, TextBlock value) => new()
    {
        Orientation = Orientation.Horizontal, Spacing = 6,
        Children = { new TextBlock { Text = label, Foreground = Ui.Muted, FontSize = 12, VerticalAlignment = VerticalAlignment.Center }, value },
    };

    private Button Tool(string id, string text, string tip, bool command = true)
    {
        var b = new Button { Content = text }.Classes("tool");
        ToolTip.SetTip(b, tip);
        Avalonia.Automation.AutomationProperties.SetName(b, text.TrimEnd(' ', '▾'));
        if (command) b.Click += (_, _) => RunCommand(id);
        _tools[id] = b;
        return b;
    }

    // ------------------------------------------------------------------ state

    private void OnEditorChanged()
    {
        Table.Refresh();
        LoadFields();
        var m = Editor.Method;
        _sumOfBest.Text = Show(Editor.SumOfBest(m));
        _personalBest.Text = Show(Editor.PersonalBest(m));
        _timeSave.Text = Show(Editor.PossibleTimeSave(m));
        _sumOfBest.Foreground = Ui.Gold;
        _methodNote.Text = (m == TimingMethod.RealTime ? "Real Time" : "Game Time") +
                           (Editor.OutOfOrder(m).Count is int bad and > 0 ? $" · {bad} PB split(s) earlier than the one before (orange)" : "");
        _gameIconImage.Source = IconImage(Editor.Working.GameIcon);
        Ui.Select(_realTime, m == TimingMethod.RealTime);
        Ui.Select(_gameTime, m == TimingMethod.GameTime);
        UpdateTools();
        UpdateLock();
    }

    private static string Show(TimeSpan? t) => t is null ? "—" : TimeText.Format(t);

    private void LoadFields()
    {
        var run = Editor.Working;
        if (!_game.IsFocused) _game.Text = run.GameName;
        if (!_category.IsFocused) _category.Text = run.CategoryName;
        if (!_offset.IsFocused) _offset.Text = TimeText.Format(run.Offset, exact: true);
        if (!_attempts.IsFocused) _attempts.Text = run.AttemptCount.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    private void UpdateTools()
    {
        var rows = Table.SelectedRows;
        _tools["undo"].IsEnabled = Editor.CanUndo;
        _tools["redo"].IsEnabled = Editor.CanRedo;
        _tools["remove"].IsEnabled = rows.Count < Editor.Count;
        _tools["moveup"].IsEnabled = rows.Count > 0 && rows.Min() > 0;
        _tools["movedown"].IsEnabled = rows.Count > 0 && rows.Max() < Editor.Count - 1;
    }

    private void UpdateLock()
    {
        bool locked = Locked;
        _lockBanner.IsVisible = locked;
        _apply.IsEnabled = !locked && Editor.IsDirty;
        _save.IsEnabled = !locked;
        Title = "Edit Splits" + (Editor.IsDirty ? " •" : "");
    }

    internal void SetStatus(string? text, bool error)
    {
        _status.Text = text ?? "";
        _status.Foreground = error ? Ui.Warning : Ui.Muted;
        StatusIsError = error && text is not null;
    }

    private void Report(string? error, string? success = null)
    {
        if (error is not null) SetStatus(error, true);
        else SetStatus(success, false);
    }

    internal void SetMethod(TimingMethod method)
    {
        Table.Commit(cancelOnError: true);
        Editor.Method = method;
        OnEditorChanged();
    }

    /// <summary>Applies the game, category, offset and attempts fields to the editor. Returns an error, or null.</summary>
    internal string? CommitFields()
    {
        var run = Editor.Working;
        if ((_game.Text ?? "").Trim() != run.GameName) Editor.SetGame(_game.Text ?? "");
        if ((_category.Text ?? "").Trim() != run.CategoryName) Editor.SetCategory(_category.Text ?? "");
        string? error = null;
        if (!TimeText.TryParse(_offset.Text, out var offset, out var offsetError, allowNegative: true)) error = "Offset: " + offsetError;
        else if ((offset ?? TimeSpan.Zero) != run.Offset) Editor.SetOffset(offset ?? TimeSpan.Zero);
        if (!int.TryParse((_attempts.Text ?? "").Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int attempts))
            error ??= "Attempts must be a whole number (0 or more).";
        else if (attempts != run.AttemptCount) error ??= Editor.SetAttemptCount(attempts);
        if (error is not null) SetStatus(error, true);
        return error;
    }

    // ------------------------------------------------------------------ commands

    internal async void RunCommand(string id)
    {
        try { await RunCommandAsync(id); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { SetStatus(ex.Message, true); }
    }

    internal async Task RunCommandAsync(string id)
    {
        if (!Table.Commit()) return;
        var rows = Table.SelectedRows.ToList();
        var (first, last) = Table.ColumnRange;
        switch (id)
        {
            case "undo": Report(Editor.Undo() ? null : "Nothing to undo."); break;
            case "redo": Report(Editor.Redo() ? null : "Nothing to redo."); break;
            case "insertabove":
            case "insertbelow":
            {
                int at = id == "insertabove" ? rows.Min() : rows.Max() + 1;
                int from = id == "insertabove" ? rows.Min() : rows.Max();
                string group = id == "insertabove" ? (at > 0 && Editor.Group(at - 1) == Editor.Group(from) ? Editor.Group(from) : "") : Editor.Group(from);
                if (Editor.Insert(at, "", group) is { } error) { Report(error); break; }
                Table.Select(at, 1);
                Table.BeginEdit(null);
                break;
            }
            case "remove":
                Report(Editor.Remove(rows), $"Removed {rows.Count} segment{(rows.Count == 1 ? "" : "s")}. Their times were merged into the next segment. Undo restores them.");
                Table.SelectRows([Math.Min(rows.Min(), Editor.Count - 1)]);
                break;
            case "moveup" when rows.Min() > 0:
                Report(Editor.Move(rows, rows.Min() - 1));
                Table.SelectRows(rows.Select(r => r - 1));
                break;
            case "movedown" when rows.Max() < Editor.Count - 1:
                Report(Editor.Move(rows, rows.Min() + 1));
                Table.SelectRows(rows.Select(r => r + 1));
                break;
            case "copy":
            case "cut":
            {
                string text = Editor.Copy(rows, first, last);
                await SetClipboardAsync(text);
                if (id == "cut") Table.ClearSelection();
                SetStatus($"Copied {rows.Count} × {last - first + 1} cell(s).", false);
                break;
            }
            case "paste":
            {
                string text = await GetClipboardAsync();
                bool contiguous = rows.Max() - rows.Min() + 1 == rows.Count;
                Report(Editor.Paste(rows.Min(), first, contiguous ? rows.Max() : rows.Min(), last, text));
                break;
            }
            case "clear": Table.ClearSelection(); break;
        }
        UpdateTools();
    }

    private async Task SetClipboardAsync(string text)
    {
        _internalClipboard = text;
        if (Clipboard is { } c) await Avalonia.Input.Platform.ClipboardExtensions.SetTextAsync(c, text);
    }

    private async Task<string> GetClipboardAsync()
    {
        if (Clipboard is { } c && await Avalonia.Input.Platform.ClipboardExtensions.TryGetTextAsync(c) is { } text) return text;
        return _internalClipboard;
    }

    private ContextMenu BuildTableMenu()
    {
        var menu = new ContextMenu();
        MenuItem Item(string header, string command, string? gesture = null)
        {
            var item = new MenuItem { Header = header };
            if (gesture is not null) item.InputGesture = KeyGesture.Parse(gesture);
            item.Click += (_, _) => RunCommand(command);
            return item;
        }
        var iconItem = new MenuItem { Header = "Segment icon…" };
        iconItem.Click += (_, _) => ShowIconMenu(Table, Table.SelectedRows.ToList());
        menu.Items.Add(Item("Insert segment above", "insertabove", "Shift+Insert"));
        menu.Items.Add(Item("Insert segment below", "insertbelow", "Insert"));
        menu.Items.Add(Item("Remove segments", "remove", "Ctrl+Delete"));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Move up", "moveup", "Alt+Up"));
        menu.Items.Add(Item("Move down", "movedown", "Alt+Down"));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Cut", "cut", "Ctrl+X"));
        menu.Items.Add(Item("Copy", "copy", "Ctrl+C"));
        menu.Items.Add(Item("Paste", "paste", "Ctrl+V"));
        menu.Items.Add(Item("Clear selected cells", "clear", "Delete"));
        menu.Items.Add(new Separator());
        menu.Items.Add(iconItem);
        return menu;
    }

    // ------------------------------------------------------------------ comparisons

    private MenuFlyout ComparisonsMenu()
    {
        var flyout = new MenuFlyout();
        flyout.Opening += (_, _) =>
        {
            flyout.Items.Clear();
            var add = new MenuItem { Header = "New empty comparison…" };
            add.Click += async (_, _) => await AddComparisonAsync(copyPersonalBest: false);
            var addPb = new MenuItem { Header = "New comparison from Personal Best…" };
            addPb.Click += async (_, _) => await AddComparisonAsync(copyPersonalBest: true);
            flyout.Items.Add(add);
            flyout.Items.Add(addPb);
            var from = new MenuItem { Header = "New comparison from" };
            foreach (string source in ComparisonSources())
            {
                var item = new MenuItem { Header = source + "…" };
                ToolTip.SetTip(item, Timing.ComparisonNames.Describe(source));
                item.Click += async (_, _) => await DuplicateComparisonAsync(source);
                from.Items.Add(item);
            }
            flyout.Items.Add(from);
            var import = new MenuItem { Header = "Import from splits file…" };
            ToolTip.SetTip(import, "Use another .lss file's Personal Best as a comparison (segments are matched by name)");
            import.Click += async (_, _) => await ImportComparisonAsync();
            flyout.Items.Add(import);
            var goal = new MenuItem { Header = "Generate goal comparison…" };
            ToolTip.SetTip(goal, "Split times for a target final time, balanced by your history");
            goal.Click += async (_, _) => await GenerateGoalAsync();
            flyout.Items.Add(goal);
            if (Editor.CustomComparisons.Count > 0) flyout.Items.Add(new Separator());
            foreach (string name in Editor.CustomComparisons.ToList())
            {
                var rename = new MenuItem { Header = "Rename…" };
                rename.Click += async (_, _) => await RenameComparisonAsync(name);
                var duplicate = new MenuItem { Header = "Duplicate…" };
                duplicate.Click += async (_, _) => await DuplicateComparisonAsync(name);
                var copy = new MenuItem { Header = "Copy times from" };
                foreach (string source in ComparisonSources().Where(c => c != name))
                {
                    var both = new MenuItem { Header = "Both timing methods" };
                    both.Click += (_, _) => CopyTimes(source, name, null);
                    var current = new MenuItem { Header = Editor.Method == TimingMethod.RealTime ? "Real Time only" : "Game Time only" };
                    current.Click += (_, _) => CopyTimes(source, name, Editor.Method);
                    copy.Items.Add(new MenuItem { Header = source, Items = { current, both } });
                }
                var delete = new MenuItem { Header = "Delete…" };
                delete.Click += async (_, _) => await DeleteComparisonAsync(name);
                flyout.Items.Add(new MenuItem { Header = name, Items = { rename, duplicate, copy, new Separator(), delete } });
            }
        };
        return flyout;
    }

    /// <summary>Comparisons times can be taken from: Personal Best, the custom ones, then the generated ones (not None).</summary>
    private IEnumerable<string> ComparisonSources() =>
        new[] { Timing.ComparisonNames.PersonalBest }.Concat(Editor.CustomComparisons).Concat(Timing.ComparisonNames.Generated.Where(c => c != Timing.ComparisonNames.None));

    internal async Task DuplicateComparisonAsync(string source, string? name = null)
    {
        name ??= await Prompt.Text(this, "New comparison from " + source, "Comparison name", UniqueName(source == Timing.ComparisonNames.PersonalBest ? "My Comparison" : source + " (copy)"));
        if (name is null) return;
        Report(Editor.DuplicateComparison(source, name), $"Added comparison \"{name.Trim()}\" with the times of {source} (Real Time and Game Time).");
    }

    internal void CopyTimes(string source, string target, TimingMethod? method) =>
        Report(Editor.CopyComparisonTimes(source, target, method),
            $"Copied {(method is null ? "Real Time and Game Time" : method == TimingMethod.RealTime ? "Real Time" : "Game Time")} times from {source} into {target}.");

    /// <summary>Tests: replaces the splits file picker for Import Comparison.</summary>
    internal static Func<string?>? PickSplitsForTests { get; set; }

    internal async Task ImportComparisonAsync(string? path = null, string? name = null)
    {
        if (path is null)
        {
            if (PickSplitsForTests is { } pick) path = pick();
            else
            {
                var files = await StorageProvider.OpenFilePickerAsync(new Avalonia.Platform.Storage.FilePickerOpenOptions
                {
                    Title = "Import comparison from splits", AllowMultiple = false,
                    FileTypeFilter = [new Avalonia.Platform.Storage.FilePickerFileType("LiveSplit splits") { Patterns = ["*.lss"] }],
                });
                path = files.Count > 0 ? files[0].TryGetLocalPath() : null;
            }
        }
        if (path is null) return;
        Run other;
        try { other = LinuxSplit.Configuration.LssFile.Load(path).Run; } // read only; the file is not changed
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or LayoutFormatException)
        {
            SetStatus("Could not read that splits file: " + ex.Message, true);
            return;
        }
        var preview = Editor.PreviewImport(other);
        if (!preview.HasTimes)
        {
            SetStatus("That splits file has no Personal Best times to import.", true);
            return;
        }
        string check = $"{preview.Matched} of {Editor.Count} segments matched by name." +
                       (preview.UnmatchedTarget.Count > 0 ? $"\nNo times for: {string.Join(", ", preview.UnmatchedTarget.Take(8))}{(preview.UnmatchedTarget.Count > 8 ? ", …" : "")}." : "") +
                       (preview.UnmatchedSource.Count > 0 ? $"\nNot found here: {string.Join(", ", preview.UnmatchedSource.Take(8))}{(preview.UnmatchedSource.Count > 8 ? ", …" : "")}." : "") +
                       "\nThe last segment always takes the file's final time.";
        name ??= await Prompt.Text(this, "Import comparison", check + "\n\nComparison name", UniqueName(Path.GetFileNameWithoutExtension(path)));
        if (name is null) return;
        Report(Editor.ImportComparison(other, name), $"Imported \"{name.Trim()}\" ({preview.Matched} of {Editor.Count} segments matched).");
    }

    internal async Task GenerateGoalAsync()
    {
        var dialog = new GoalWindow(Editor);
        await dialog.ShowDialog(this);
        if (dialog.CreatedName is { } created) SetStatus($"Goal comparison \"{created}\" generated ({(Editor.Method == TimingMethod.RealTime ? "Real Time" : "Game Time")} unless you chose otherwise). Undo removes it.", false);
    }

    internal async Task CleanSumOfBestAsync()
    {
        if (!Table.Commit()) return;
        var dialog = new CleanSumOfBestWindow(Editor);
        await dialog.ShowDialog(this);
        if (dialog.Removed is { Count: > 0 } removed) SetStatus($"Removed {removed.Count} history entr{(removed.Count == 1 ? "y" : "ies")}. A backup is made when you apply. Undo restores them.", false);
    }

    internal async Task ShowHistoryAsync()
    {
        if (!Table.Commit()) return;
        await new HistoryWindow(_app, Editor).ShowDialog(this);
    }

    internal MetadataWindow? MetadataDialog { get; private set; }

    internal async Task ShowMetadataAsync()
    {
        if (!Table.Commit()) return;
        MetadataDialog = new MetadataWindow(Editor.Metadata);
        await MetadataDialog.ShowDialog(this);
        if (MetadataDialog.Result is { } values) Report(Editor.SetMetadata(values), "Metadata updated. Undo restores the previous values.");
        MetadataDialog = null;
    }

    private string UniqueName(string wanted)
    {
        if (Editor.ValidateComparisonName(wanted) is null) return wanted;
        for (int i = 2; ; i++)
            if (Editor.ValidateComparisonName($"{wanted} {i}") is null) return $"{wanted} {i}";
    }

    internal async Task AddComparisonAsync(bool copyPersonalBest, string? name = null)
    {
        name ??= await Prompt.Text(this, copyPersonalBest ? "New comparison from Personal Best" : "New comparison", "Comparison name", NewComparisonName());
        if (name is null) return;
        Report(Editor.AddComparison(name, copyPersonalBest), $"Added comparison \"{name.Trim()}\".");
    }

    private string NewComparisonName()
    {
        for (int i = 1; ; i++)
        {
            string name = i == 1 ? "My Comparison" : $"My Comparison {i}";
            if (Editor.ValidateComparisonName(name) is null) return name;
        }
    }

    internal async Task RenameComparisonAsync(string name, string? newName = null)
    {
        newName ??= await Prompt.Text(this, "Rename comparison", "New name", name);
        if (newName is null) return;
        Report(Editor.RenameComparison(name, newName), $"Renamed \"{name}\" to \"{newName.Trim()}\".");
    }

    internal async Task DeleteComparisonAsync(string name)
    {
        if (!await Dialogs.Ask(this, "Delete comparison?", $"Delete the comparison \"{name}\" and all its times? You can undo this until you close the editor.", "Delete", "Cancel"))
            return;
        Report(Editor.RemoveComparison(name), $"Deleted comparison \"{name}\".");
    }

    // ------------------------------------------------------------------ clear and reset

    private MenuFlyout ResetMenu()
    {
        var flyout = new MenuFlyout();
        // Ordinary editing and review first; the destructive resets (each asks first, undoable until the editor closes)
        // below, in the error colour, with the widest one last.
        void Add(string header, Func<Task> action, bool destructive = false)
        {
            var item = new MenuItem { Header = header };
            if (destructive) item.Classes.Add("danger");
            item.Click += async (_, _) => await action();
            flyout.Items.Add(item);
        }
        Add("Clear selected cells", () => { Table.ClearSelection(); return Task.CompletedTask; });
        Add("Clean Sum of Best…", CleanSumOfBestAsync);
        flyout.Items.Add(new Separator());
        Add("Reset Personal Best…", () => ResetAsync("pb"), true);
        Add("Reset best segments…", () => ResetAsync("golds"), true);
        Add("Clear segment history…", () => ResetAsync("segmenthistory"), true);
        Add("Clear attempt history…", () => ResetAsync("attempthistory"), true);
        Add("Reset attempt count…", () => ResetAsync("attempts"), true);
        flyout.Items.Add(new Separator());
        Add("Reset all timing data…", () => ResetAsync("all"), true);
        return flyout;
    }

    /// <summary>The confirmation text and editor action of each reset.</summary>
    internal static readonly IReadOnlyDictionary<string, (string Title, string Text, Func<RunEditor, string?> Action)> Resets =
        new Dictionary<string, (string, string, Func<RunEditor, string?>)>
        {
            ["pb"] = ("Reset Personal Best?", "Remove the Personal Best split times of every segment (Real Time and Game Time)? Best segments and history are kept.", e => e.ResetPersonalBest()),
            ["golds"] = ("Reset best segments?", "Remove every best segment (gold) time (Real Time and Game Time)? Sum of Best will be empty until new golds are set.", e => e.ResetBestSegments()),
            ["segmenthistory"] = ("Clear segment history?", "Remove the recorded segment times of all past attempts? The attempt list, PB and best segments are kept.", e => e.ClearSegmentHistory()),
            ["attempthistory"] = ("Clear attempt history?", "Remove the list of past attempts and the segment times recorded for them? PB, best segments and the attempt count are kept.", e => e.ClearAttemptHistory()),
            ["attempts"] = ("Reset attempt count?", "Set the attempt count to 0? The attempt history is kept.", e => e.ResetAttemptCount()),
            ["all"] = ("Reset all timing data?", "Remove every time: Personal Best, best segments, custom comparison times, segment and attempt history, and the attempt count. Segments, names, groups, icons, comparison names, offset and autosplitter settings are kept.", e => e.ResetAllTiming()),
        };

    internal async Task ResetAsync(string id)
    {
        if (!Table.Commit()) return;
        var (title, text, action) = Resets[id];
        if (!await Dialogs.Ask(this, title, text + "\n\nYou can undo this until you close the editor. Applying it backs up the current splits first.", "Reset", "Cancel")) return;
        Report(action(Editor), title.TrimEnd('?') + ": done. Undo restores it.");
    }

    // ------------------------------------------------------------------ icons

    private Bitmap? IconImage(string? blob)
    {
        if (string.IsNullOrEmpty(blob)) return null;
        if (_iconCache.TryGetValue(blob, out var cached)) return cached;
        Bitmap? bitmap = null;
        if (LslFile.ExtractImage(blob) is { } image)
        {
            try { bitmap = new Bitmap(new MemoryStream(image.Data)); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { } // undecodable icon: shown empty, kept unchanged
        }
        return _iconCache[blob] = bitmap;
    }

    private void ShowIconMenu(Control anchor, List<int>? rows)
    {
        var flyout = new MenuFlyout();
        var choose = new MenuItem { Header = rows is null ? "Choose game icon…" : rows.Count == 1 ? "Choose icon…" : $"Choose icon for {rows.Count} segments…" };
        choose.Click += async (_, _) => await ChooseIconAsync(rows);
        var remove = new MenuItem
        {
            Header = "Remove icon",
            IsEnabled = rows is null ? Editor.Working.GameIcon is not null : rows.Any(r => Editor.Icon(r) is not null),
        };
        remove.Click += (_, _) => Report(rows is null ? Editor.SetGameIcon(null) : Editor.SetIcons(rows, null));
        flyout.Items.Add(choose);
        flyout.Items.Add(remove);
        flyout.ShowAt(anchor);
    }

    private async Task ChooseIconAsync(List<int>? rows)
    {
        string? path = PickImageForTests is { } pick ? pick() : null;
        if (PickImageForTests is null)
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Choose icon", FileTypeFilter = [new FilePickerFileType("Images") { Patterns = ["*.png", "*.jpg", "*.jpeg", "*.gif", "*.bmp"] }],
            });
            path = files.Count > 0 ? files[0].TryGetLocalPath() : null;
        }
        if (path is not null) Report(SetIconFromFile(path, rows));
    }

    /// <summary>Reads an image and sets it as the icon of <paramref name="rows"/> (or the game icon when null). Large images are scaled to 128 px PNG.</summary>
    internal string? SetIconFromFile(string path, IReadOnlyList<int>? rows)
    {
        byte[] data;
        try
        {
            if (new FileInfo(path).Length > 32 * 1024 * 1024) return "That image file is too large.";
            data = File.ReadAllBytes(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ex.Message; }
        try
        {
            using var bitmap = new Bitmap(new MemoryStream(data));
            var size = bitmap.PixelSize;
            if (size.Width > 256 || size.Height > 256 || data.Length > IconBlob.MaxImageBytes || !IconBlob.IsImage(data))
            {
                double scale = Math.Min(1, 128.0 / Math.Max(size.Width, size.Height));
                using var scaled = bitmap.CreateScaledBitmap(new PixelSize(Math.Max(1, (int)(size.Width * scale)), Math.Max(1, (int)(size.Height * scale))));
                using var ms = new MemoryStream();
                scaled.Save(ms, new PngBitmapEncoderOptions());
                data = ms.ToArray();
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return "That file is not an image LinuXSplit can read.";
        }
        if (IconBlob.Encode(data, out var error) is not { } blob) return error;
        return rows is null ? Editor.SetGameIcon(blob) : Editor.SetIcons(rows, blob);
    }

    // ------------------------------------------------------------------ apply, save, cancel

    /// <summary>Hands the edited run to the timer. Returns false (with the reason in the status line) when it cannot.</summary>
    internal async Task<bool> ApplyAsync()
    {
        if (!Table.Commit() || CommitFields() is not null) return false;
        if (Locked)
        {
            SetStatus("The timer is running. Reset it, then Apply or Save.", true);
            return false;
        }
        if (!Editor.IsDirty) return true;
        var outOfOrder = Editor.OutOfOrder(TimingMethod.RealTime).Concat(Editor.OutOfOrder(TimingMethod.GameTime)).Distinct().Order().ToList();
        if (outOfOrder.Count > 0 && !await Dialogs.Ask(this, "Split times out of order",
                $"Some Personal Best split times are earlier than the split before them (segments {string.Join(", ", outOfOrder.Select(i => i + 1))}). Apply anyway?",
                "Apply", "Go back"))
            return false;
        bool changedMeanwhile = !ReferenceEquals(_app.Engine.Run, _baseRun) || LinuxSplit.Configuration.LssFile.Hash(_app.Engine.Run) != _baseFingerprint;
        if (changedMeanwhile &&
            !await Dialogs.Ask(this, "The timer's splits changed",
                "The splits in the timer changed while the editor was open (for example a run was started and reset, or other splits were opened). " +
                "Applying replaces them with the edited splits; a backup of the current ones is made first. Apply anyway?", "Apply", "Go back"))
            return false;
        var run = Editor.Build();
        if (_app.ApplyEditedRun(run, Editor.TimingChanged || changedMeanwhile) is { } error)
        {
            SetStatus(error, true);
            return false;
        }
        Editor.MarkApplied(run);
        _baseRun = run;
        _baseFingerprint = LinuxSplit.Configuration.LssFile.Hash(run);
        SetStatus("Applied to the timer. Save writes the splits file.", false);
        return true;
    }

    /// <summary>Apply, then save the splits file (asks for a file name for new splits) and close.</summary>
    internal async Task<bool> SaveAsync()
    {
        if (!await ApplyAsync()) return false;
        bool saved;
        if (Owner is MainWindow main) saved = await main.SaveSplitsAsync(null);
        else
        {
            var (outcome, message) = _app.SaveSplits();
            saved = outcome == AppController.SaveOutcome.Saved;
            if (!saved) SetStatus(outcome == AppController.SaveOutcome.NeedsPath ? "Applied. Use Save Splits As… in the timer menu to choose a file." : message ?? "Not saved.", true);
        }
        if (!saved)
        {
            if (!StatusIsError) SetStatus("Applied to the timer, but the splits file was not saved.", true);
            return false;
        }
        _closeConfirmed = true;
        Close();
        return true;
    }

    private async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_closeConfirmed) return;
        Table.Commit(cancelOnError: true);
        CommitFields();
        if (!Editor.IsDirty) return;
        e.Cancel = true;
        if (!await Dialogs.Ask(this, "Discard split edits?", "Close the editor without applying your changes?", "Discard", "Keep editing")) return;
        _closeConfirmed = true;
        Dispatcher.UIThread.Post(Close);
    }
}
