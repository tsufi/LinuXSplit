using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using LinuxSplit.Configuration;
using LinuxSplit.Layout;
using LinuxSplit.Timing;

namespace LinuxSplit.Desktop;

/// <summary>
/// Splits → Notes &amp; Goals…: private notes for the run and its segments, personal goals with progress from the
/// splits' records, and the profile used when these splits open (timing method, comparison). Kept with LinuXSplit's
/// configuration (one file per set of splits), never in the splits file, so .lss files stay LiveSplit-compatible.
/// Notes are plain text. Goals are only displayed: they never change Personal Best, golds or history.
/// </summary>
internal sealed class NotesGoalsWindow : Window
{
    private readonly AppController _app;
    private readonly RunCompanion _companion;
    private readonly Run _run;
    private readonly ComboBox _method = new() { MinWidth = 160 };
    private readonly ComboBox _comparison = new() { MinWidth = 220 };
    private readonly TextBox _runNote = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 90, MaxLength = RunCompanion.MaxNoteLength, PlaceholderText = "Route reminders, strategies, what to work on…" };
    private readonly ListBox _segmentList = new() { MinWidth = 200 };
    private readonly TextBox _segmentNote = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 80, MaxLength = RunCompanion.MaxNoteLength };
    private readonly TextBox _segmentTarget = new() { PlaceholderText = "e.g. 1:23.45", Width = 140 };
    private readonly TextBox _fullTarget = new() { PlaceholderText = "e.g. 1:05:00", Width = 140 };
    private readonly TextBox _sobTarget = new() { PlaceholderText = "e.g. 1:02:30", Width = 140 };
    private readonly ComboBox _goalMethod = new() { ItemsSource = new[] { "Real Time", "Game Time" }, Width = 140 };
    private readonly TextBlock _progress = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _error = Ui.ErrorText();
    private readonly Dictionary<int, string> _notes = [];
    private readonly Dictionary<int, TimeSpan?> _targets = [];
    private readonly List<string> _lostNotes = [];
    private int _selected = -1;

    public NotesGoalsWindow(AppController app)
    {
        _app = app;
        _run = app.Engine.CloneRun();
        _companion = app.LoadCompanion(out string? problem);
        Title = "Notes & Goals";
        Width = 820;
        Height = 720;
        MinWidth = 600;
        MinHeight = 480;
        Icon = Branding.WindowIcon();
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        bool placed = app.SplitsIdentity.Length > 0;

        _method.ItemsSource = new[] { "Keep the current one", "Real Time", "Game Time" };
        _method.SelectedIndex = _companion.Profile.TimingMethod switch { "RealTime" => 1, "GameTime" => 2, _ => 0 };
        var comparisons = new List<string> { "Keep the current one" };
        comparisons.AddRange(app.Engine.Comparisons);
        if (_companion.Profile.Comparison is { } c && !comparisons.Contains(c)) comparisons.Add(c + " (not available)");
        _comparison.ItemsSource = comparisons;
        _comparison.SelectedIndex = _companion.Profile.Comparison is { } chosen ? Math.Max(0, comparisons.FindIndex(x => x == chosen || x == chosen + " (not available)")) : 0;
        _runNote.Text = _companion.Notes.Run;
        _goalMethod.SelectedIndex = _companion.Goals.TimingMethod == "GameTime" ? 1 : 0;
        _fullTarget.Text = _companion.Goals.FullRun is { } f ? TimeText.Format(f, exact: true) : "";
        _sobTarget.Text = _companion.Goals.SumOfBest is { } s ? TimeText.Format(s, exact: true) : "";
        foreach (var n in _companion.Notes.Segments)
        {
            var (i, why) = n.Segment.Resolve(_run);
            if (i is { } index) _notes[index] = n.Text; else _lostNotes.Add($"{n.Segment.Name}: {why}");
        }
        foreach (var t in _companion.Goals.Segments)
        {
            var (i, why) = t.Segment.Resolve(_run);
            if (i is { } index) _targets[index] = t.Time; else _lostNotes.Add($"goal for {t.Segment.Name}: {why}");
        }
        _segmentList.ItemsSource = _run.Segments.Select((seg, i) => $"{i + 1}. {seg.Name}").ToList();
        _segmentList.SelectionChanged += (_, _) => SelectSegment(_segmentList.SelectedIndex);
        foreach (var (box, name) in new[] { (_runNote, "Run note"), (_segmentNote, "Segment note"), (_segmentTarget, "Segment goal"), (_fullTarget, "Personal Best goal"), (_sobTarget, "Sum of Best goal") })
            Avalonia.Automation.AutomationProperties.SetName(box, name);
        _fullTarget.LostFocus += (_, _) => ShowProgress();
        _sobTarget.LostFocus += (_, _) => ShowProgress();
        _segmentTarget.LostFocus += (_, _) => { Keep(); ShowProgress(); };
        _goalMethod.SelectionChanged += (_, _) => ShowProgress();

        var save = Ui.Primary("Save");
        save.IsEnabled = placed;
        save.Click += (_, _) => Save();
        var close = Ui.SecondaryButton("Close");
        close.Click += (_, _) => Close();
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };

        var body = new StackPanel { Spacing = 12, Margin = new Thickness(16, 8, 16, 8) };
        if (!placed) body.Children.Add(Ui.Banner(Ui.Kind.Info, "These splits are not saved yet. Notes and goals belong to a splits file or library entry: save the splits first."));
        if (problem is not null) body.Children.Add(Ui.Banner(Ui.Kind.Warning, problem));
        if (_lostNotes.Count > 0)
            body.Children.Add(Ui.Banner(Ui.Kind.Warning, "Some notes or goals refer to segments that changed and are not shown (they are kept until you save): " + string.Join("; ", _lostNotes)));
        body.Children.Add(Ui.Panel(new StackPanel
        {
            Spacing = 8,
            Children =
            {
                Ui.MutedText("Used when these splits are opened. The timer's own choice stays when \"Keep\" is selected."),
                Row("Timing method", _method), Row("Comparison", _comparison),
            },
        }, "When these splits open"));
        body.Children.Add(Ui.Panel(_runNote, "Run note"));
        body.Children.Add(Ui.Panel(new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("220,*"),
            Children =
            {
                new Border { Child = _segmentList, MaxHeight = 260 }.Classes("table"),
                Column(new StackPanel { Spacing = 8, Margin = new Thickness(12, 0, 0, 0), Children = { Ui.Label("Note for the selected segment"), _segmentNote, Row("Gold goal", _segmentTarget) } }, 1),
            },
        }, "Segments"));
        body.Children.Add(Ui.Panel(new StackPanel
        {
            Spacing = 8,
            Children =
            {
                Ui.MutedText("Targets are compared with the splits' records; they never change them. To race a goal while running, create a Goal comparison in Edit Splits → Generate Goal Comparison."),
                Row("Times in", _goalMethod), Row("Personal Best goal", _fullTarget), Row("Sum of Best goal", _sobTarget), _progress,
            },
        }, "Goals"));
        body.Children.Add(_error);
        Content = new DockPanel
        {
            Children =
            {
                Ui.Docked(Ui.Header("Notes & Goals", $"{_run.GameName} — {_run.CategoryName}"), Dock.Top),
                Ui.Docked(Ui.Footer(null, close, save), Dock.Bottom),
                new ScrollViewer { Content = body },
            },
        };
        if (_run.Segments.Count > 0) _segmentList.SelectedIndex = 0;
        ShowProgress();
    }

    private static Control Row(string label, Control control) => new StackPanel
    {
        Orientation = Orientation.Horizontal, Spacing = 8,
        Children = { new TextBlock { Text = label, Width = 150, VerticalAlignment = VerticalAlignment.Center }, control },
    };

    private static Control Column(Control c, int column) { Grid.SetColumn(c, column); return c; }

    /// <summary>Keeps the edits of the selected segment before another is selected.</summary>
    private bool Keep()
    {
        if (_selected < 0) return true;
        _notes[_selected] = _segmentNote.Text ?? "";
        if (!TimeText.TryParse(_segmentTarget.Text, out var t, out var error) || t <= TimeSpan.Zero)
        {
            Ui.SetInvalid(_segmentTarget, true, error ?? "A goal is a positive time.");
            if (string.IsNullOrWhiteSpace(_segmentTarget.Text)) { Ui.SetInvalid(_segmentTarget, false); _targets.Remove(_selected); return true; }
            return false;
        }
        Ui.SetInvalid(_segmentTarget, false);
        _targets[_selected] = t;
        return true;
    }

    private void SelectSegment(int index)
    {
        Keep();
        _selected = index;
        _segmentNote.Text = index >= 0 ? _notes.GetValueOrDefault(index, "") : "";
        _segmentTarget.Text = index >= 0 && _targets.GetValueOrDefault(index) is { } t ? TimeText.Format(t, exact: true) : "";
        Ui.SetInvalid(_segmentTarget, false);
    }

    private RunGoals? ReadGoals(out string? error)
    {
        error = null;
        var goals = new RunGoals { TimingMethod = _goalMethod.SelectedIndex == 1 ? "GameTime" : "RealTime", Practice = _companion.Goals.Practice };
        TimeSpan? Parse(TextBox box, string what, ref string? err)
        {
            if (string.IsNullOrWhiteSpace(box.Text)) { Ui.SetInvalid(box, false); return null; }
            if (TimeText.TryParse(box.Text, out var t, out var e) && t > TimeSpan.Zero) { Ui.SetInvalid(box, false); return t; }
            Ui.SetInvalid(box, true, e ?? "A goal is a positive time.");
            err ??= $"{what}: {e ?? "a goal is a positive time"}.";
            return null;
        }
        goals.FullRun = Parse(_fullTarget, "Personal Best goal", ref error);
        goals.SumOfBest = Parse(_sobTarget, "Sum of Best goal", ref error);
        foreach (var (i, t) in _targets.OrderBy(x => x.Key))
            if (t is { } time && i < _run.Segments.Count) goals.Segments.Add(new SegmentTarget { Segment = SegmentRef.Of(_run, i), Time = time });
        // Goals for segments that changed are kept as they were (shown in the banner).
        goals.Segments.AddRange(_companion.Goals.Segments.Where(g => g.Segment.Resolve(_run).Index is null));
        return error is null ? goals : null;
    }

    private void ShowProgress()
    {
        var goals = ReadGoals(out _) ?? _companion.Goals;
        var method = goals.TimingMethod == "GameTime" ? TimingMethod.GameTime : TimingMethod.RealTime;
        var lines = GoalProgress.Compute(_run, goals, SumOfSegments.SumOfBest(_run, method, _app.Settings.Comparisons.SimpleSumOfBest, useCurrentRun: false));
        if (lines.Count == 0) { _progress.Text = "No goals yet."; return; }
        _progress.Text = string.Join("\n", lines.Select(l =>
            l.Problem is { } p ? $"{l.What}: {p}" :
            l.Current is null ? $"{l.What}: no time yet (goal {TimeText.Format(l.Target)})" :
            l.Reached ? $"{l.What}: {TimeText.Format(l.Current)} — goal {TimeText.Format(l.Target)} reached" :
            $"{l.What}: {TimeText.Format(l.Current)} — {TimeText.Format(l.Remaining)} to go for {TimeText.Format(l.Target)}"));
        int reached = lines.Count(l => l.Reached);
        _progress.Text += $"\n{reached} of {lines.Count} goals reached.";
    }

    private void Save()
    {
        if (!Keep()) { Ui.SetError(_error, "The selected segment's gold goal is not a valid time."); return; }
        var goals = ReadGoals(out var error);
        if (goals is null) { Ui.SetError(_error, error); return; }
        _companion.Profile.TimingMethod = _method.SelectedIndex switch { 1 => "RealTime", 2 => "GameTime", _ => null };
        _companion.Profile.Comparison = _comparison.SelectedIndex > 0 ? ((string)_comparison.SelectedItem!).Replace(" (not available)", "", StringComparison.Ordinal) : null;
        _companion.Notes.Run = _runNote.Text ?? "";
        var kept = _companion.Notes.Segments.Where(n => n.Segment.Resolve(_run).Index is null).ToList();
        _companion.Notes.Segments = [.. _notes.Where(n => n.Value.Length > 0 && n.Key < _run.Segments.Count).OrderBy(n => n.Key)
            .Select(n => new SegmentText { Segment = SegmentRef.Of(_run, n.Key), Text = n.Value }), .. kept];
        _companion.Goals = goals;
        if (_app.SaveCompanion(_companion) is { } failed) { Ui.SetError(_error, "Not saved: " + failed); return; }
        Ui.SetError(_error, null);
        ShowProgress();
        _app.AddLog("notes and goals saved");
    }

    /// <summary>For tests: the progress text shown.</summary>
    internal string ProgressText => _progress.Text ?? "";
}
