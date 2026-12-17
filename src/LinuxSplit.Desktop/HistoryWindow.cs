using LinuxSplit.Configuration;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using LinuxSplit.Layout;
using LinuxSplit.Timing;

namespace LinuxSplit.Desktop;

/// <summary>
/// Run &amp; Segment History: a summary, every recorded attempt (search, sort, filters, details, deletion) and the
/// history of each segment (review and remove entries), plus Clean Sum of Best. All changes go through a
/// <see cref="RunEditor"/>: opened from the timer menu the window has its own Apply (with a backup) and Cancel; opened
/// from Edit Splits it edits that editor's copy, which is applied or discarded there. Nothing is invented: missing
/// dates, times and pauses are shown as "—".
/// </summary>
internal sealed class HistoryWindow : Window
{
    private readonly AppController _app;
    private readonly bool _standalone;
    private readonly Run _baseRun;
    private readonly (ulong, ulong) _baseHash;
    private TimingMethod _method;
    private bool _closeConfirmed;

    private readonly VirtualTable _attempts = new() { EmptyText = "No attempts match." };
    private readonly VirtualTable _attemptDetail = new() { EmptyText = "Select an attempt to see its splits." };
    private readonly VirtualTable _segmentEntries = new() { EmptyText = "No recorded times for this segment." };
    private readonly ListBox _segments = new() { SelectionMode = SelectionMode.Single };
    private readonly TextBox _search = new() { PlaceholderText = "Search: attempt #, date, time, note…", MinWidth = 220 };
    private readonly ComboBox _status = new() { ItemsSource = new[] { "All attempts", "Completed", "Reset" }, SelectedIndex = 0, MinWidth = 130 };
    private readonly CalendarDatePicker _from = new() { PlaceholderText = "From", Width = 140 };
    private readonly CalendarDatePicker _to = new() { PlaceholderText = "To", Width = 140 };
    private readonly WrapPanel _summary = new() { Orientation = Orientation.Horizontal, ItemSpacing = 8, LineSpacing = 8 };
    private readonly TextBlock _segmentStats = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12 };
    private readonly TextBlock _statusLine = new() { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, Foreground = Ui.Muted };
    private readonly TextBlock _shown = new() { VerticalAlignment = VerticalAlignment.Center, Foreground = Ui.Muted, FontSize = 12 };
    private readonly Button _deleteAttempts = new Button { Content = "Delete selected…" }.Classes("tool", "danger");
    private readonly Button _removeEntries = new Button { Content = "Remove selected entries…" }.Classes("tool", "danger");
    private readonly Button _undo = new Button { Content = "Undo" }.Classes("tool");
    private readonly Button _redo = new Button { Content = "Redo" }.Classes("tool");
    private readonly Button _apply = Ui.Primary("Apply");
    private readonly Button _close = Ui.SecondaryButton("Cancel");
    private readonly TextBox _note = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 72, PlaceholderText = "Note for this attempt" };
    private readonly Button _saveNote = new Button { Content = "Save note" }.Classes("tool");
    private RunCompanion _companion = new();
    private readonly Button _realTime, _gameTime;
    private readonly Border _lockBanner;
    private readonly DispatcherTimer _searchDelay;

    private List<AttemptInfo> _attemptInfo = [];
    private string[] _searchText = [];
    private List<SegmentHistoryEntry> _entries = [];

    internal RunEditor Editor { get; }
    internal VirtualTable AttemptsTable => _attempts;
    internal VirtualTable EntriesTable => _segmentEntries;
    internal ListBox SegmentList => _segments;
    internal TextBox SearchBox => _search;
    internal ComboBox StatusFilter => _status;
    internal Button ApplyButton => _apply;
    internal string StatusText => _statusLine.Text ?? "";
    internal IReadOnlyList<AttemptInfo> AttemptInfos => _attemptInfo;
    internal TabControl Tabs { get; }
    internal TextBox NoteBox => _note;
    internal CalendarDatePicker FromDate => _from;
    internal CalendarDatePicker ToDate => _to;

    /// <summary>From the timer menu: a copy of the timer's splits with its own Apply and Cancel.</summary>
    public HistoryWindow(AppController app) : this(app, new RunEditor(app.Engine.Run) { Method = app.Engine.TimingMethod, SimpleSumOfBest = app.Settings.Comparisons.SimpleSumOfBest }, standalone: true) { }

    /// <summary>From Edit Splits: works on that editor (Apply, Save and Cancel are there).</summary>
    public HistoryWindow(AppController app, RunEditor editor) : this(app, editor, standalone: false) { }

    private HistoryWindow(AppController app, RunEditor editor, bool standalone)
    {
        _app = app;
        _standalone = standalone;
        Editor = editor;
        _method = editor.Method;
        _baseRun = app.Engine.Run;
        _companion = app.LoadCompanion(out _);
        _baseHash = LinuxSplit.Configuration.LssFile.Hash(_baseRun);
        Title = "Run History";
        Icon = Branding.WindowIcon();
        Width = 1120;
        Height = 720;
        MinWidth = 820;
        MinHeight = 540; // keeps the attempt table at least 120 px high below the header, summary, tabs and filters

        var (methodControl, methodButtons) = Ui.Segments("Real Time", "Game Time");
        (_realTime, _gameTime) = (methodButtons[0], methodButtons[1]);
        _realTime.Click += (_, _) => SetMethod(TimingMethod.RealTime);
        _gameTime.Click += (_, _) => SetMethod(TimingMethod.GameTime);
        ToolTip.SetTip(methodControl, "Which times are shown. Real Time and Game Time are recorded separately.");
        var clean = new Button { Content = "Clean Sum of Best…" }.Classes("tool");
        ToolTip.SetTip(clean, "Review combined times from skipped splits that make the Sum of Best look faster than it is");
        clean.Click += async (_, _) => await CleanSumOfBestAsync();
        ToolTip.SetTip(_undo, "Undo (Ctrl+Z)");
        ToolTip.SetTip(_redo, "Redo (Ctrl+Y)");
        _undo.Click += (_, _) => Editor.Undo();
        _redo.Click += (_, _) => Editor.Redo();
        var header = new DockPanel
        {
            Children =
            {
                Ui.Docked(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { _undo, _redo, clean, methodControl } }, Dock.Right),
                new TextBlock { Text = $"{editor.Working.GameName} — {editor.Working.CategoryName}", VerticalAlignment = VerticalAlignment.Center, FontSize = 16, FontWeight = FontWeight.SemiBold },
            },
        };

        // Attempts tab.
        _attempts.SetColumns(
        [
            new("#", 64, i => "#" + _attemptInfo[i].Id.ToString(CultureInfo.InvariantCulture), true, Sort: (a, b) => _attemptInfo[a].Id.CompareTo(_attemptInfo[b].Id)),
            new("Started", 150, i => Date(_attemptInfo[i].Started), Sort: (a, b) => Nullable.Compare(_attemptInfo[a].Started, _attemptInfo[b].Started)),
            new("Status", 92, i => _attemptInfo[i].Status == AttemptStatus.Completed ? "Completed" : "Reset",
                Color: i => _attemptInfo[i].Status == AttemptStatus.Completed ? Ui.Ahead : Ui.Secondary, Sort: (a, b) => _attemptInfo[a].Status.CompareTo(_attemptInfo[b].Status)),
            new("Real Time", 104, i => Show(_attemptInfo[i].Time.RealTime), true, Sort: (a, b) => CompareTime(_attemptInfo[a].Time.RealTime, _attemptInfo[b].Time.RealTime)),
            new("Game Time", 104, i => Show(_attemptInfo[i].Time.GameTime), true, Sort: (a, b) => CompareTime(_attemptInfo[a].Time.GameTime, _attemptInfo[b].Time.GameTime)),
            new("Reached", 170, i => Reached(_attemptInfo[i]), Sort: (a, b) => (_attemptInfo[a].LastSegment ?? -1).CompareTo(_attemptInfo[b].LastSegment ?? -1)),
            new("Pauses", 84, i => Show(_attemptInfo[i].PauseTime), true, Sort: (a, b) => CompareTime(_attemptInfo[a].PauseTime, _attemptInfo[b].PauseTime)),
            new("Duration", 96, i => Show(_attemptInfo[i].Duration), true, Sort: (a, b) => CompareTime(_attemptInfo[a].Duration, _attemptInfo[b].Duration)),
            new("Note", 180, i => NoteLine(_attemptInfo[i].Id)),
        ]);
        _note.IsEnabled = _saveNote.IsEnabled = false;
        Avalonia.Automation.AutomationProperties.SetName(_note, "Attempt note");
        ToolTip.SetTip(_saveNote, "Notes are kept with LinuXSplit's notes and goals for these splits, not in the splits file. Saved at once; Cancel does not undo them.");
        _saveNote.Click += (_, _) => SaveNote();
        _attempts.SelectionChanged += OnAttemptSelection;
        _attempts.DeleteRequested += async () => await DeleteAttemptsAsync();
        Avalonia.Automation.AutomationProperties.SetName(_attempts, "Attempts");
        _deleteAttempts.Click += async (_, _) => await DeleteAttemptsAsync();
        ToolTip.SetTip(_deleteAttempts, "Delete the selected attempts and their segment history (Delete)");
        _search.TextChanged += (_, _) => { _searchDelay!.Stop(); _searchDelay.Start(); };
        _searchDelay = new DispatcherTimer(TimeSpan.FromMilliseconds(150), DispatcherPriority.Background, (_, _) => { _searchDelay!.Stop(); FilterAttempts(); });
        _status.SelectionChanged += (_, _) => FilterAttempts();
        _from.SelectedDateChanged += (_, _) => FilterAttempts();
        _to.SelectedDateChanged += (_, _) => FilterAttempts();
        var clearFilters = new Button { Content = "Clear filters" }.Classes("tool");
        clearFilters.Click += (_, _) => { _search.Text = ""; _status.SelectedIndex = 0; _from.SelectedDate = null; _to.SelectedDate = null; FilterAttempts(); };
        var filters = new WrapPanel
        {
            Orientation = Orientation.Horizontal, ItemSpacing = 6, LineSpacing = 6,
            Children = { _search, _status, _from, _to, clearFilters, _deleteAttempts, _shown },
        };
        _attemptDetail.SetColumns(
        [
            new("Segment", 150, i => Editor.Name(i)),
            new("Split", 96, i => Show(_detailSplits[i]), true),
            new("Segment time", 96, i => DetailSegment(i), true, Color: i => DetailColor(i)),
        ]);
        Avalonia.Automation.AutomationProperties.SetName(_attemptDetail, "Attempt splits");
        var attemptsGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,12,360"), RowDefinitions = new RowDefinitions("Auto,8,*") };
        attemptsGrid.Children.Add(Cell(filters, 0, 0, 3));
        attemptsGrid.Children.Add(Cell(new Border { Child = _attempts }.Classes("table"), 2, 0));
        var noteRow = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        noteRow.Children.Add(Ui.Docked(_saveNote, Dock.Bottom));
        _saveNote.HorizontalAlignment = HorizontalAlignment.Right;
        _saveNote.Margin = new Thickness(0, 6, 0, 0);
        noteRow.Children.Add(_note);
        var detailPanel = new DockPanel();
        detailPanel.Children.Add(Ui.Docked(noteRow, Dock.Bottom));
        detailPanel.Children.Add(new Border { Child = _attemptDetail }.Classes("table"));
        attemptsGrid.Children.Add(Cell(detailPanel, 2, 2));

        // Segments tab.
        _segments.SelectionChanged += (_, _) => ShowSegment();
        Avalonia.Automation.AutomationProperties.SetName(_segments, "Segments");
        _segmentEntries.SetColumns(
        [
            new("Attempt", 84, i => _entries[i].Imported ? "imported" : "#" + _entries[i].AttemptId, true, Sort: (a, b) => _entries[a].AttemptId.CompareTo(_entries[b].AttemptId),
                Tip: "Imported entries (index 0 or below) are previous Personal Bests and history from older files"),
            new("Date", 150, i => Date(_entries[i].Attempt?.Started), Sort: (a, b) => Nullable.Compare(_entries[a].Attempt?.Started, _entries[b].Attempt?.Started)),
            new("Real Time", 104, i => Show(_entries[i].Time.RealTime), true, Color: i => GoldColor(i, TimingMethod.RealTime), Sort: (a, b) => CompareTime(_entries[a].Time.RealTime, _entries[b].Time.RealTime)),
            new("Game Time", 104, i => Show(_entries[i].Time.GameTime), true, Color: i => GoldColor(i, TimingMethod.GameTime), Sort: (a, b) => CompareTime(_entries[a].Time.GameTime, _entries[b].Time.GameTime)),
            new("Kind", 200, i => Kind(_entries[i]), Color: i => _entries[i].Kind == HistoryEntryKind.Segment ? Ui.Secondary : Ui.Warning, Sort: (a, b) => _entries[a].Kind.CompareTo(_entries[b].Kind)),
        ]);
        _segmentEntries.DeleteRequested += async () => await RemoveEntriesAsync();
        Avalonia.Automation.AutomationProperties.SetName(_segmentEntries, "Segment history");
        _removeEntries.Click += async (_, _) => await RemoveEntriesAsync();
        ToolTip.SetTip(_removeEntries, "Remove the selected entries from this segment's history (Delete)");
        var segmentsGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("240,12,*"), RowDefinitions = new RowDefinitions("Auto,8,*") };
        segmentsGrid.Children.Add(Cell(new Border { Child = _segments }.Classes("table"), 0, 0, rowSpan: 3));
        segmentsGrid.Children.Add(Cell(new DockPanel { Children = { Ui.Docked(_removeEntries, Dock.Right), _segmentStats } }, 0, 2));
        segmentsGrid.Children.Add(Cell(new Border { Child = _segmentEntries }.Classes("table"), 2, 2));

        Tabs = new TabControl
        {
            ItemsSource = new[]
            {
                new TabItem { Header = "Attempts", Content = attemptsGrid },
                new TabItem { Header = "Segments", Content = segmentsGrid },
            },
        };

        _lockBanner = new Border
        {
            Child = new TextBlock { Text = "The timer is running. You can look at the history; changes can be applied after the run is reset.", TextWrapping = TextWrapping.Wrap },
            IsVisible = false,
        }.Classes("note");

        _apply.Click += async (_, _) => await ApplyAsync();
        _close.Click += (_, _) => Close();
        if (!standalone)
        {
            _apply.IsVisible = false;
            _close.Content = "Done";
            ToolTip.SetTip(_close, "Changes are part of Edit Splits: Apply or Save there, or Cancel there to discard them");
        }
        else
        {
            ToolTip.SetTip(_apply, "Use the changed history in the timer (the previous splits are backed up first; the file is written by Save Splits)");
            ToolTip.SetTip(_close, "Close without applying (Escape)");
        }
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _close, _apply } };
        var footer = new DockPanel { Children = { Ui.Docked(buttons, Dock.Right), _statusLine } };

        Content = new DockPanel
        {
            Margin = new Thickness(12),
            Children =
            {
                Ui.Docked(header, Dock.Top),
                Ui.Docked(new Border { Child = _summary, Margin = new Thickness(0, 10, 0, 6) }, Dock.Top),
                Ui.Docked(_lockBanner, Dock.Top),
                Ui.Docked(new Border { Child = footer, Margin = new Thickness(0, 10, 0, 0) }, Dock.Bottom),
                Tabs,
            },
        };

        Editor.Changed += OnChanged;
        Closed += (_, _) => Editor.Changed -= OnChanged;
        Action<TimerEvent> onTimer = _ => Dispatcher.UIThread.Post(UpdateLock);
        app.Engine.EventRaised += onTimer;
        Closed += (_, _) => app.Engine.EventRaised -= onTimer;
        Closing += OnClosing;
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { e.Handled = true; Close(); }
            else if (e.Key == Key.Z && e.KeyModifiers == KeyModifiers.Control) { e.Handled = true; Editor.Undo(); }
            else if ((e.Key == Key.Y && e.KeyModifiers == KeyModifiers.Control) || (e.Key == Key.Z && e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift))) { e.Handled = true; Editor.Redo(); }
        };
        Opened += (_, _) => _attempts.Focus();
        OnChanged();
        _attempts.SortBy(0, descending: true); // newest first
        if (_segments.ItemCount > 0) _segments.SelectedIndex = 0;
    }

    private TimeSpan?[] _detailSplits = [];
    private List<int> _detailRows = [];

    private static Control Cell(Control c, int row, int column, int columnSpan = 1, int rowSpan = 1)
    {
        Grid.SetRow(c, row);
        Grid.SetColumn(c, column);
        Grid.SetColumnSpan(c, columnSpan);
        Grid.SetRowSpan(c, rowSpan);
        return c;
    }

    private static string Show(TimeSpan? t) => t is null ? "—" : TimeText.Format(t);
    private static string Date(DateTimeOffset? d) => d is { } v ? v.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.CurrentCulture) : "—";
    private static int CompareTime(TimeSpan? a, TimeSpan? b) => a is null ? (b is null ? 0 : 1) : b is null ? -1 : a.Value.CompareTo(b.Value);

    private string Reached(AttemptInfo a)
    {
        if (a.Status == AttemptStatus.Completed) return "Finished";
        if (a.RecordedSegments < 0) return "…"; // not known yet (library splits: the background pass)
        if (a.LastSegment is not { } last) return a.RecordedSegments == 0 ? "No splits recorded" : "—";
        return $"{last + 1}/{Editor.Count} {Editor.Name(last)}";
    }

    private static string Kind(SegmentHistoryEntry e) => e.Kind switch
    {
        HistoryEntryKind.Skipped => "Skipped (no time)",
        HistoryEntryKind.Combined => $"Combined: {e.Spans} segments (after a skip)",
        _ => e.Imported ? "Imported" : "Segment",
    };

    private IBrush? GoldColor(int i, TimingMethod m) =>
        _segments.SelectedIndex is int s and >= 0 && _entries[i].Kind == HistoryEntryKind.Segment && _entries[i].Time[m] is { } t && t == Editor.Working.Segments[s].BestSegmentTime[m]
            ? Ui.Warning : null;

    // ------------------------------------------------------------------ data

    private void OnChanged()
    {
        var run = Editor.Working;
        int scan = ++_attemptScan;
        if (run.Segments.Any(s => s.SegmentHistory.IsStoredView))
        {
            // Splits in the library: the attempt list at once; the segments each attempt reached (a pass over the whole
            // stored history) follow from a background pass over snapshots (cheap views), applied only if still current.
            _attemptInfo = RunHistory.AttemptsWithoutSegments(run);
            var histories = run.Segments.Select(s => s.SegmentHistory.Snapshot()).ToList();
            var header = new Run();
            header.AttemptHistory.AddRange(run.AttemptHistory);
            _ = Task.Run(() => RunHistory.Attempts(header, histories)).ContinueWith(t =>
            {
                if (t.IsCompletedSuccessfully) Dispatcher.UIThread.Post(() =>
                {
                    if (scan != _attemptScan || !IsVisible) return;
                    _attemptInfo = t.Result;
                    UpdateSearchText();
                    FilterAttempts();
                });
            }, TaskScheduler.Default);
        }
        else _attemptInfo = RunHistory.Attempts(run);
        UpdateSearchText();
        FilterAttempts();
        int selected = Math.Max(0, _segments.SelectedIndex);
        _segments.ItemsSource = Enumerable.Range(0, Editor.Count).Select(i => $"{i + 1}. {Editor.Name(i)}").ToList();
        _segments.SelectedIndex = Editor.Count == 0 ? -1 : Math.Min(selected, Editor.Count - 1);
        ShowSegment();
        UpdateSummary();
        _undo.IsEnabled = Editor.CanUndo;
        _redo.IsEnabled = Editor.CanRedo;
        UpdateLock();
    }

    private int _attemptScan;

    /// <summary>The attempt list has the segments reached (false while the background pass of a library run runs).</summary>
    internal bool AttemptsComplete => _attemptInfo.All(a => a.RecordedSegments >= 0);

    private void UpdateSearchText() =>
        _searchText = [.. _attemptInfo.Select(a => string.Join(' ', "#" + a.Id, Date(a.Started), a.Status, Show(a.Time.RealTime), Show(a.Time.GameTime), Reached(a),
            _companion.Notes.Attempts.GetValueOrDefault(a.Id, "")).ToLowerInvariant())];

    private void SetMethod(TimingMethod method)
    {
        _method = method;
        OnChanged();
    }

    private void UpdateSummary()
    {
        var s = RunHistory.Summary(Editor.Working, _method, Editor.SimpleSumOfBest);
        Ui.Select(_realTime, _method == TimingMethod.RealTime);
        Ui.Select(_gameTime, _method == TimingMethod.GameTime);
        _summary.Children.Clear();
        void Card(string label, string value, string tip)
        {
            var b = new Border
            {
                Padding = new Thickness(10, 6), CornerRadius = new CornerRadius(6), Background = Ui.ElevatedSurface,
                Child = new StackPanel
                {
                    Spacing = 2,
                    Children =
                    {
                        new TextBlock { Text = label, FontSize = 11, Foreground = Ui.Muted },
                        new TextBlock { Text = value, FontSize = 14, FontFamily = Branding.MonoFont },
                    },
                },
            };
            ToolTip.SetTip(b, tip);
            _summary.Children.Add(b);
        }
        Card("Attempt counter", s.AttemptCounter.ToString(CultureInfo.InvariantCulture), "Runs started (the splits file's attempt count). Deleting history does not change it.");
        Card("In history", s.Records.ToString(CultureInfo.InvariantCulture), "Attempts recorded in the attempt history.");
        Card("Completed", s.Completed.ToString(CultureInfo.InvariantCulture), "Attempts that reached the last split.");
        Card("Reset", s.Reset.ToString(CultureInfo.InvariantCulture), "Attempts reset before the last split.");
        Card("Completion rate", s.CompletionRate is { } r ? r.ToString("P1", CultureInfo.CurrentCulture) : "—", "Completed attempts of those in history.");
        Card("Personal Best", Show(s.PersonalBest), "The stored Personal Best final time.");
        Card("Sum of Best", Show(s.SumOfBest), "LiveSplit's Sum of Best: best segments and combined segments from skipped splits.");
        Card("Average finished", Show(s.AverageCompleted), "Mean final time of completed attempts.");
        Card("Median finished", Show(s.MedianCompleted), "Median final time of completed attempts.");
        Card("Total playtime", Show(s.TotalPlaytime), "Sum of all recorded attempts (from their start and end times, minus pauses)" +
             (s.AttemptsWithoutDates > 0 ? $"; {s.AttemptsWithoutDates} attempt(s) without dates count their recorded segments." : "."));
    }

    internal void FilterAttempts()
    {
        string q = (_search.Text ?? "").Trim().ToLowerInvariant();
        var from = _from.SelectedDate?.Date;
        var to = _to.SelectedDate?.Date.AddDays(1);
        int status = _status.SelectedIndex;
        var rows = new List<int>(_attemptInfo.Count);
        for (int i = 0; i < _attemptInfo.Count; i++)
        {
            var a = _attemptInfo[i];
            if (status == 1 && a.Status != AttemptStatus.Completed) continue;
            if (status == 2 && a.Status != AttemptStatus.Reset) continue;
            if ((from is not null || to is not null) && a.Started is not { } started) continue; // no date: outside any date range
            var local = a.Started?.ToLocalTime().DateTime;
            if (from is { } f && local < f) continue;
            if (to is { } t && local >= t) continue;
            if (q.Length > 0 && !q.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(_searchText[i].Contains)) continue;
            rows.Add(i);
        }
        _attempts.SetRows(rows);
        _shown.Text = $"{rows.Count} of {_attemptInfo.Count} shown";
    }

    private string NoteLine(int attemptId) =>
        _companion.Notes.Attempts.TryGetValue(attemptId, out var n) ? n.Split('\n', 2)[0].Trim() : "";

    /// <summary>Stores the note of the current attempt (empty removes it); returns an error message, or null.</summary>
    internal string? SaveNote()
    {
        int item = _attempts.CurrentItem;
        if (item < 0 || item >= _attemptInfo.Count) return "No attempt selected.";
        // Read again so notes and goals edited in another window since this one opened are kept.
        var companion = _app.LoadCompanion(out _);
        string text = (_note.Text ?? "").TrimEnd();
        if (text.Length == 0) companion.Notes.Attempts.Remove(_attemptInfo[item].Id);
        else companion.Notes.Attempts[_attemptInfo[item].Id] = text;
        if (_app.SaveCompanion(companion) is { } error)
        {
            SetStatus("The note was not saved: " + error, error: true);
            return error;
        }
        _companion = companion;
        UpdateSearchText();
        _attempts.InvalidateVisual();
        SetStatus($"Note for attempt #{_attemptInfo[item].Id} saved.");
        return null;
    }

    private void OnAttemptSelection()
    {
        int item = _attempts.CurrentItem;
        _deleteAttempts.IsEnabled = _attempts.SelectedItems.Count > 0;
        _deleteAttempts.Content = _attempts.SelectedItems.Count > 1 ? $"Delete {_attempts.SelectedItems.Count} attempts…" : "Delete selected…";
        if (item < 0 || item >= _attemptInfo.Count)
        {
            _detailSplits = [];
            _attemptDetail.SetRows([]);
            _note.Text = "";
            _note.IsEnabled = _saveNote.IsEnabled = false;
            return;
        }
        _note.Text = _companion.Notes.Attempts.GetValueOrDefault(_attemptInfo[item].Id, "");
        _note.IsEnabled = _saveNote.IsEnabled = _app.SplitsIdentity.Length > 0;
        ToolTip.SetTip(_note, _note.IsEnabled ? null : "Save the splits first: notes are kept per saved splits.");
        _detailSplits = RunHistory.SplitTimes(Editor.Working, _attemptInfo[item].Id, _method);
        _detailRows = [.. Enumerable.Range(0, Editor.Count).Where(i => Editor.Working.Segments[i].SegmentHistory.ContainsKey(_attemptInfo[item].Id))];
        _attemptDetail.SetRows(_detailRows);
    }

    private string DetailSegment(int i)
    {
        int item = _attempts.CurrentItem;
        if (item < 0 || !Editor.Working.Segments[i].SegmentHistory.TryGetValue(_attemptInfo[item].Id, out var t)) return "—";
        return t[_method] is { } v ? TimeText.Format(v) : "skipped";
    }

    private IBrush? DetailColor(int i)
    {
        int item = _attempts.CurrentItem;
        if (item < 0 || !Editor.Working.Segments[i].SegmentHistory.TryGetValue(_attemptInfo[item].Id, out var t)) return null;
        return t[_method] is { } v && v == Editor.Working.Segments[i].BestSegmentTime[_method] ? Ui.Warning : null;
    }

    private void ShowSegment()
    {
        int s = _segments.SelectedIndex;
        if (s < 0 || s >= Editor.Count)
        {
            _entries = [];
            _segmentEntries.SetRows([]);
            _segmentStats.Text = "";
            return;
        }
        _entries = RunHistory.Segment(Editor.Working, s, _method);
        _segmentEntries.SetRows(Enumerable.Range(0, _entries.Count));
        var (count, best, mean, median) = RunHistory.SegmentStatistics(Editor.Working, s, _method);
        var gold = Editor.Working.Segments[s].BestSegmentTime[_method];
        int skipped = _entries.Count(e => e.Kind == HistoryEntryKind.Skipped), combined = _entries.Count(e => e.Kind == HistoryEntryKind.Combined);
        _segmentStats.Text = $"Best segment (stored): {Show(gold)}   ·   {count} single times: fastest {Show(best)}, mean {Show(mean)}, median {Show(median)}" +
                             (skipped + combined > 0 ? $"   ·   {skipped} skipped, {combined} combined" : "") +
                             (best is { } b && gold is { } g && b != g ? (b < g ? "   ·   the history has a faster time than the stored best segment" : "   ·   the stored best segment is not in the history (edited or from a deleted attempt)") : "");
        _removeEntries.IsEnabled = _entries.Count > 0;
    }

    private void UpdateLock()
    {
        bool locked = _app.Engine.Phase != RunPhase.NotRunning;
        _lockBanner.IsVisible = _standalone && locked;
        _apply.IsEnabled = !locked && Editor.IsDirty;
        Title = "Run History" + (_standalone && Editor.IsDirty ? " •" : "");
    }

    internal void SetStatus(string? text, bool error = false)
    {
        _statusLine.Text = text ?? "";
        _statusLine.Foreground = error ? Ui.Warning : Ui.Muted;
    }

    // ------------------------------------------------------------------ changes

    internal async Task<bool> DeleteAttemptsAsync(bool confirm = true)
    {
        var ids = _attempts.SelectedItems.Select(i => _attemptInfo[i].Id).OrderBy(i => i).ToList();
        if (ids.Count == 0) return false;
        var run = Editor.Working;
        var impact = RunHistory.DeletionImpact(run, ids, _method);
        string what = ids.Count == 1 ? $"attempt #{ids[0]}" : $"{ids.Count} attempts";
        string text = $"Delete {what} and {impact.Entries} segment history entr{(impact.Entries == 1 ? "y" : "ies")}?\n\n" +
                      "Kept: best segments and the Personal Best are stored separately and stay as they are" +
                      (impact.GoldSegments.Count > 0 ? $" (including the best segments of {string.Join(", ", impact.GoldSegments.Select(i => Editor.Name(i)))}, which match these attempts)" : "") +
                      (impact.PersonalBest ? "; the Personal Best's time matches one of these attempts and is kept" : "") +
                      $". The attempt counter ({run.AttemptCount}) does not change.\n\n" +
                      "Recalculated: Sum of Best (combined segments), Average, Median and Worst Segments, Best Split Times, Balanced PB and Latest Run.\n\n" +
                      (_standalone ? "Apply makes a backup of the current splits first. You can undo this." : "You can undo this; Edit Splits applies or discards it.");
        if (confirm && !await Dialogs.Ask(this, "Delete attempts?", text, "Delete", "Cancel")) return false;
        string? error = Editor.DeleteAttempts(ids);
        SetStatus(error ?? $"Deleted {what}. Undo restores {(ids.Count == 1 ? "it" : "them")}.", error is not null);
        return error is null;
    }

    internal async Task<bool> RemoveEntriesAsync(bool confirm = true)
    {
        int s = _segments.SelectedIndex;
        var entries = _segmentEntries.SelectedItems.Select(i => _entries[i]).ToList();
        if (s < 0 || entries.Count == 0) return false;
        string text = $"Remove {entries.Count} entr{(entries.Count == 1 ? "y" : "ies")} from the history of \"{Editor.Name(s)}\"?\n\n" +
                      "The attempts themselves stay. The stored best segment and the Personal Best are not changed. Average, Median and Worst Segments, " +
                      "Best Split Times, Balanced PB, Latest Run and the Sum of Best (combined segments) are recalculated. You can undo this.";
        if (confirm && !await Dialogs.Ask(this, "Remove history entries?", text, "Remove", "Cancel")) return false;
        string? error = Editor.RemoveHistoryEntries([.. entries.Select(e => (s, e.AttemptId))]);
        SetStatus(error ?? $"Removed {entries.Count} entr{(entries.Count == 1 ? "y" : "ies")}.", error is not null);
        return error is null;
    }

    internal async Task CleanSumOfBestAsync()
    {
        var dialog = new CleanSumOfBestWindow(Editor);
        await dialog.ShowDialog(this);
        if (dialog.Removed is { } removed) SetStatus(removed.Count == 0 ? "Nothing was removed." : $"Removed {removed.Count} history entr{(removed.Count == 1 ? "y" : "ies")}. Undo restores them.");
    }

    internal async Task<bool> ApplyAsync()
    {
        if (!_standalone) return true;
        if (_app.Engine.Phase != RunPhase.NotRunning)
        {
            SetStatus("The timer is running. Reset it, then Apply.", true);
            return false;
        }
        if (!Editor.IsDirty) return true;
        bool changedMeanwhile = !ReferenceEquals(_app.Engine.Run, _baseRun) || LinuxSplit.Configuration.LssFile.Hash(_app.Engine.Run) != _baseHash;
        if (changedMeanwhile && !await Dialogs.Ask(this, "The timer's splits changed",
                "The splits in the timer changed while this window was open (for example a run was recorded or other splits were opened). " +
                "Applying replaces them with this copy; a backup of the current ones is made first. Apply anyway?", "Apply", "Go back"))
            return false;
        var run = Editor.Build();
        if (_app.ApplyEditedRun(run, timingChanged: true) is { } error)
        {
            SetStatus(error, true);
            return false;
        }
        Editor.MarkApplied(run);
        _closeConfirmed = true;
        Close();
        return true;
    }

    private async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_closeConfirmed || !_standalone || !Editor.IsDirty) return;
        e.Cancel = true;
        if (!await Dialogs.Ask(this, "Discard history changes?", "Close without applying your changes?", "Discard", "Keep editing")) return;
        _closeConfirmed = true;
        Dispatcher.UIThread.Post(Close);
    }
}
