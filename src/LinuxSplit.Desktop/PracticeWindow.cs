using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using LinuxSplit.Configuration;
using LinuxSplit.Integration;
using LinuxSplit.Layout;
using LinuxSplit.Timing;

namespace LinuxSplit.Desktop;

/// <summary>
/// Splits → Practice…: time a range of segments against the Personal Best, the best segments or segment goals. While
/// practice runs, the official timer is held and the timer hotkeys control practice. Results go to the practice
/// history only. Closing the window ends practice.
/// </summary>
internal sealed class PracticeWindow : Window
{
    private readonly AppController _app;
    private readonly Run _snapshot; // names and times when the window opened (a copy; never written)
    private readonly ComboBox _first = new() { MinWidth = 200 };
    private readonly ComboBox _last = new() { MinWidth = 200 };
    private readonly ComboBox _target = new() { ItemsSource = new[] { "Personal Best", "Best segments", "Segment goals", "Nothing" }, SelectedIndex = 0, MinWidth = 150 };
    private readonly ComboBox _profiles = new() { MinWidth = 180, PlaceholderText = "Saved sections" };
    private readonly TextBox _profileName = new() { PlaceholderText = "Section name", MinWidth = 160 };
    private readonly Button _begin = Ui.Primary("Start practice");
    private readonly Button _end = Ui.SecondaryButton("End practice");
    private readonly TextBlock _clock = new() { FontSize = 40, FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Right };
    private readonly TextBlock _state = new() { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _summary = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12 };
    private readonly VirtualTable _table = new() { EmptyText = "Choose segments and start practice." };
    private readonly Button _split = Ui.Primary("Start / Split");
    private readonly Button _undo = new Button { Content = "Undo" }.Classes("tool");
    private readonly Button _skip = new Button { Content = "Skip" }.Classes("tool");
    private readonly Button _pause = new Button { Content = "Pause" }.Classes("tool");
    private readonly Button _reset = new Button { Content = "Reset" }.Classes("tool");
    private readonly Button _restart = new Button { Content = "Restart" }.Classes("tool");
    private readonly Button _previous = new Button { Content = "◀ Previous section" }.Classes("tool");
    private readonly Button _next = new Button { Content = "Next section ▶" }.Classes("tool");
    private readonly DispatcherTimer _tick;
    private IReadOnlyList<PracticeRow> _rows = [];
    private PracticeSummary? _stats;
    private string? _problem;

    public PracticeWindow(AppController app)
    {
        _app = app;
        _snapshot = app.Engine.Run.Clone(shareHistory: true);
        Title = "Practice";
        Icon = Branding.WindowIcon();
        Width = 900;
        Height = 640;
        MinWidth = 640;
        MinHeight = 460;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        _clock.FontFamily = Branding.MonoFont;
        var names = _snapshot.Segments.Select((s, i) => $"{i + 1}. {s.Name}").ToArray();
        _first.ItemsSource = names;
        _last.ItemsSource = names;
        _first.SelectedIndex = 0;
        _last.SelectedIndex = Math.Max(0, names.Length - 1);
        _first.SelectionChanged += (_, _) => { if (_last.SelectedIndex < _first.SelectedIndex) _last.SelectedIndex = _first.SelectedIndex; RangeChanged(); };
        _last.SelectionChanged += (_, _) => { if (_first.SelectedIndex > _last.SelectedIndex) _first.SelectedIndex = _last.SelectedIndex; RangeChanged(); };
        _target.SelectionChanged += (_, _) => RangeChanged();
        Avalonia.Automation.AutomationProperties.SetName(_first, "First segment");
        Avalonia.Automation.AutomationProperties.SetName(_last, "Last segment");
        Avalonia.Automation.AutomationProperties.SetName(_target, "Compare with");
        Avalonia.Automation.AutomationProperties.SetName(_table, "Practice segments");
        Avalonia.Automation.AutomationProperties.SetName(_clock, "Practice time");

        _table.SetColumns(
        [
            new("Segment", 200, i => (_rows[i].Current ? "▶ " : "") + _rows[i].Name),
            new("Target", 96, i => Show(_rows[i].Target), true),
            new("Time", 96, i => _rows[i].Skipped ? "skipped" : Show(_rows[i].Segment), true, Color: i => _rows[i].Gold ? Ui.Gold : null),
            new("Split", 96, i => Show(_rows[i].Split), true),
            new("Difference", 104, i => _rows[i].Delta is { } d ? (d < TimeSpan.Zero ? "" : "+") + TimeText.Format(d) : "", true,
                Color: i => _rows[i].Delta is { } d ? (d <= TimeSpan.Zero ? Ui.Ahead : Ui.Error) : null),
            new("Best practice", 104, i => BestPractice(i), true, Tip: "Best time of this segment in practice for this section (not an official gold)."),
        ]);

        _begin.Click += (_, _) => Begin();
        _end.Click += (_, _) => _app.EndPractice();
        _split.Click += (_, _) => _app.Practice?.Split();
        _undo.Click += (_, _) => _app.Practice?.Undo();
        _skip.Click += (_, _) => _app.Practice?.Skip();
        _pause.Click += (_, _) => _app.Practice?.TogglePause();
        _reset.Click += (_, _) => _app.Practice?.Reset();
        _restart.Click += (_, _) => _app.Practice?.Restart();
        _previous.Click += (_, _) => Move(-1);
        _next.Click += (_, _) => Move(+1);
        ToolTip.SetTip(_split, "Also the Start / Split hotkey while practising");
        ToolTip.SetTip(_previous, "The same number of segments before this section (Practice: previous section hotkey)");
        ToolTip.SetTip(_next, "The same number of segments after this section (Practice: next section hotkey)");

        var save = new Button { Content = "Save section" }.Classes("tool");
        save.Click += (_, _) => SaveProfile();
        var remove = new Button { Content = "Remove" }.Classes("tool");
        remove.Click += (_, _) => RemoveProfile();
        _profiles.SelectionChanged += (_, _) => UseProfile();

        var setup = new WrapPanel
        {
            Orientation = Orientation.Horizontal, ItemSpacing = 10, LineSpacing = 8,
            Children = { Ui.Field("From", _first), Ui.Field("To", _last), Ui.Field("Compare with", _target), Ui.Field("Saved sections", _profiles) },
        };
        var profileRow = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 6, LineSpacing = 6, Children = { _profileName, save, remove } };
        var controls = new WrapPanel
        {
            Orientation = Orientation.Horizontal, ItemSpacing = 6, LineSpacing = 6,
            Children = { _split, _undo, _skip, _pause, _reset, _restart, _previous, _next },
        };
        var banner = new Border
        {
            Background = Ui.Brush("Lxs.Preview", "#E0B45309"), Padding = new Thickness(10, 6), CornerRadius = new CornerRadius(6),
            Child = new TextBlock
            {
                Text = "Practice: the Personal Best, golds, attempt count, history, comparisons and official statistics are never changed. " +
                       "While practising, the official timer is held and the timer hotkeys control practice.",
                TextWrapping = TextWrapping.Wrap, Foreground = Brushes.White,
            },
        };
        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        top.Children.Add(_state);
        Grid.SetColumn(_clock, 1);
        top.Children.Add(_clock);
        var close = Ui.SecondaryButton("Close");
        close.Click += (_, _) => Close();
        Content = new DockPanel
        {
            Children =
            {
                Ui.Docked(Ui.Header("Practice", _snapshot.GameName + " — " + _snapshot.CategoryName), Dock.Top),
                Ui.Docked(Ui.Footer(_summary, _begin, _end, close), Dock.Bottom),
                new DockPanel
                {
                    Margin = new Thickness(16, 8, 16, 8),
                    Children =
                    {
                        Ui.Docked(banner, Dock.Top),
                        Ui.Docked(new StackPanel { Spacing = 8, Margin = new Thickness(0, 10, 0, 8), Children = { setup, profileRow, top, controls } }, Dock.Top),
                        new Border { Child = _table }.Classes("table"),
                    },
                },
            },
        };

        _tick = new DispatcherTimer(TimeSpan.FromMilliseconds(50), DispatcherPriority.Render, (_, _) => UpdateClock());
        Action changed = () => Dispatcher.UIThread.Post(Refresh);
        Action<PracticeAttempt> recorded = _ => Dispatcher.UIThread.Post(LoadStats);
        app.PracticeChanged += changed;
        app.PracticeRecorded += recorded;
        Closed += (_, _) =>
        {
            _tick.Stop();
            app.PracticeChanged -= changed;
            app.PracticeRecorded -= recorded;
            if (_session is not null) _session.Changed -= changed;
            _app.EndPractice();
        };
        _sessionChanged = changed;
        KeyDown += OnKey;
        LoadProfiles();
        RangeChanged();
    }

    private readonly Action _sessionChanged;
    private PracticeSession? _session;

    internal IReadOnlyList<PracticeRow> Rows => _rows;
    internal string StateText => _state.Text ?? "";
    internal string SummaryText => _summary.Text ?? "";
    internal ComboBox FirstBox => _first;
    internal ComboBox LastBox => _last;
    internal ComboBox TargetBox => _target;
    internal string? Problem => _problem;

    private static string Show(TimeSpan? t) => t is { } v ? TimeText.Format(v) : "—";

    private string BestPractice(int row)
    {
        if (_stats is null) return "";
        int first = _app.Practice?.Plan.First ?? _first.SelectedIndex;
        int k = _rows[row].Index - first;
        return k >= 0 && k < _stats.BestSegments.Count ? Show(_stats.BestSegments[k]) : "";
    }

    private PracticeTarget Target => _target.SelectedIndex switch
    {
        1 => PracticeTarget.BestSegments,
        2 => PracticeTarget.Goals,
        3 => PracticeTarget.None,
        _ => PracticeTarget.PersonalBest,
    };

    private PracticePlan? Plan(out string? problem)
    {
        problem = null;
        if (_snapshot.Segments.Count == 0) { problem = "These splits have no segments."; return null; }
        int first = Math.Max(0, _first.SelectedIndex), last = Math.Max(first, _last.SelectedIndex);
        Dictionary<int, TimeSpan>? goals = null;
        if (Target == PracticeTarget.Goals)
        {
            goals = [];
            var companion = _app.LoadCompanion(out _);
            if (companion.Goals.TimingMethod != nameof(TimingMethod.RealTime)) problem = "The segment goals are in Game Time; practice times are Real Time.";
            foreach (var g in companion.Goals.Segments)
                if (g.Segment.Resolve(_snapshot).Index is { } i) goals[i] = g.Time;
        }
        return PracticePlan.From(_snapshot, first, last, Target, goals);
    }

    /// <summary>Starts practice with the chosen range and target; returns an error, or null.</summary>
    internal string? Begin()
    {
        var plan = Plan(out var note);
        if (plan is null) return _problem = note;
        if (_app.BeginPractice(plan) is { } error)
        {
            _problem = error;
            _state.Text = error;
            return error;
        }
        _problem = note;
        _session = _app.Practice;
        if (_session is not null) _session.Changed += _sessionChanged;
        Refresh();
        _table.Focus();
        return null;
    }

    private void Move(int direction)
    {
        if (_app.Practice is { } p) p.MoveSection(direction);
        else
        {
            int length = _last.SelectedIndex - _first.SelectedIndex + 1;
            int first = direction > 0 ? _last.SelectedIndex + 1 : Math.Max(0, _first.SelectedIndex - length);
            if (first >= _snapshot.Segments.Count) return;
            _last.SelectedIndex = Math.Min(first + length - 1, _snapshot.Segments.Count - 1);
            _first.SelectedIndex = first;
        }
    }

    private void RangeChanged()
    {
        if (_app.Practice is not null) return;
        Refresh();
    }

    private void Refresh()
    {
        var p = _app.Practice;
        if (p is null && _session is not null)
        {
            _session.Changed -= _sessionChanged;
            _session = null;
        }
        bool active = p is not null;
        _first.IsEnabled = _last.IsEnabled = _target.IsEnabled = _profiles.IsEnabled = !active;
        _begin.IsEnabled = !active && _app.Engine.Phase == RunPhase.NotRunning && _snapshot.Segments.Count > 0;
        _end.IsEnabled = active;
        foreach (var b in new[] { _split, _undo, _skip, _pause, _reset, _restart }) b.IsEnabled = active;
        if (p is not null)
        {
            if (_first.SelectedIndex != p.Plan.First) _first.SelectedIndex = p.Plan.First;
            if (_last.SelectedIndex != p.Plan.Last) _last.SelectedIndex = p.Plan.Last;
            _rows = p.Rows();
            _pause.Content = p.State == PracticeState.Paused ? "Resume" : "Pause";
            _state.Text = p.State switch
            {
                PracticeState.Ready => "Ready: press Start / Split.",
                PracticeState.Running => $"Running: {p.Plan.Names[p.Current]}",
                PracticeState.Paused => "Paused.",
                _ => "Finished: Start / Split begins the next try.",
            } + (_app.PracticeIdentity.Length == 0 ? " These splits are not saved, so practice results are not kept." : "") +
                (_problem is { } problem ? " " + problem : "");
            if (p.State is PracticeState.Running) _tick.Start(); else _tick.Stop();
        }
        else
        {
            var plan = Plan(out _);
            var preview = plan is null ? null : new PracticeSession(_app.PracticeClock, plan);
            _rows = preview?.Rows() ?? [];
            _tick.Stop();
            _state.Text = _app.Engine.Phase != RunPhase.NotRunning ? "Reset or finish the official attempt to practise." : "Choose a section and start practice.";
        }
        UpdateClock();
        _table.SetRows(Enumerable.Range(0, _rows.Count));
        LoadStats();
    }

    private void UpdateClock()
    {
        var p = _app.Practice;
        _clock.Text = TimeText.Format(p?.Elapsed ?? TimeSpan.Zero);
        if (p is { State: PracticeState.Running }) { _rows = p.Rows(); _table.InvalidateVisual(); }
    }

    private void LoadStats()
    {
        int first = _app.Practice?.Plan.First ?? Math.Max(0, _first.SelectedIndex);
        int last = _app.Practice?.Plan.Last ?? Math.Max(first, _last.SelectedIndex);
        string identity = _app.Practice is not null ? _app.PracticeIdentity : _app.SplitsIdentity;
        if (identity.Length == 0 || _snapshot.Segments.Count == 0) { _stats = null; _summary.Text = ""; return; }
        List<PracticeAttempt> all;
        int skipped;
        try { all = _app.PracticeHistory.Load(identity, out skipped); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _summary.Text = "Practice history unreadable: " + ex.Message; return; }
        _stats = PracticeSummary.Of(all, first, last, [.. _snapshot.Segments.Select(s => s.Name)]);
        _summary.Text = _stats.Attempts == 0 ? "No practice of this section yet." :
            $"This section: {_stats.Attempts:N0} tries, {_stats.Completed:N0} finished; best {Show(_stats.Best)}, average {Show(_stats.Average)}, latest {Show(_stats.Latest)}" +
            (skipped > 0 ? $" ({skipped} unreadable lines skipped)" : "");
        _table.InvalidateVisual();
    }

    private void LoadProfiles()
    {
        var c = _app.LoadCompanion(out _);
        _profiles.ItemsSource = c.PracticeProfiles.Select(p => p.Name).ToArray();
        _profiles.SelectedIndex = -1;
    }

    private void UseProfile()
    {
        if (_profiles.SelectedIndex < 0) return;
        var c = _app.LoadCompanion(out _);
        if (_profiles.SelectedIndex >= c.PracticeProfiles.Count) return;
        var profile = c.PracticeProfiles[_profiles.SelectedIndex];
        var (first, p1) = profile.First.Resolve(_snapshot);
        var (last, p2) = profile.Last.Resolve(_snapshot);
        if (first is null || last is null || first > last)
        {
            _state.Text = $"The section \"{profile.Name}\" no longer matches these splits: {p1 ?? p2 ?? "the order changed"}.";
            return;
        }
        _first.SelectedIndex = first.Value;
        _last.SelectedIndex = last.Value;
        _target.SelectedIndex = profile.Target switch { "BestSegments" => 1, "Goals" => 2, "None" => 3, _ => 0 };
        _profileName.Text = profile.Name;
    }

    /// <summary>Saves the chosen range as a named section (replacing one with the same name); returns an error, or null.</summary>
    internal string? SaveProfile()
    {
        string name = (_profileName.Text ?? "").Trim();
        if (name.Length == 0) return _state.Text = "Give the section a name.";
        if (_app.SplitsIdentity.Length == 0) return _state.Text = "Save the splits first: sections are kept per saved splits.";
        var c = _app.LoadCompanion(out _);
        int first = Math.Max(0, _first.SelectedIndex), last = Math.Max(first, _last.SelectedIndex);
        var profile = c.PracticeProfiles.FirstOrDefault(p => p.Name == name) ?? new PracticeProfile { Name = name };
        if (!c.PracticeProfiles.Contains(profile)) c.PracticeProfiles.Add(profile);
        profile.First = SegmentRef.Of(_snapshot, first);
        profile.Last = SegmentRef.Of(_snapshot, last);
        profile.Target = Target.ToString();
        if (_app.SaveCompanion(c) is { } error) return _state.Text = "The section was not saved: " + error;
        LoadProfiles();
        _state.Text = $"Section \"{name}\" saved.";
        return null;
    }

    private void RemoveProfile()
    {
        string name = (_profileName.Text ?? "").Trim();
        var c = _app.LoadCompanion(out _);
        if (c.PracticeProfiles.RemoveAll(p => p.Name == name) == 0) return;
        if (_app.SaveCompanion(c) is { } error) { _state.Text = "Not removed: " + error; return; }
        LoadProfiles();
        _state.Text = $"Section \"{name}\" removed (its practice results stay in the practice history).";
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        if (e.Source is TextBox) return;
        if (e.Key == Key.Escape) { Close(); e.Handled = true; }
    }
}
