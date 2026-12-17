using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using LinuxSplit.Layout;
using LinuxSplit.Timing;

namespace LinuxSplit.Desktop;

internal static class DialogParts
{
    public static string Show(TimeSpan? t) => t is null ? "—" : TimeText.Format(t);

    public static StackPanel Buttons(params Button[] buttons)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        panel.Children.AddRange(buttons);
        return panel;
    }

    public static Border Stat(string label, TextBlock value) => new()
    {
        Padding = new Thickness(10, 6), CornerRadius = new CornerRadius(6), Background = Ui.ElevatedSurface,
        Child = new StackPanel { Spacing = 2, Children = { new TextBlock { Text = label, FontSize = 11, Foreground = Ui.Muted }, value } },
    };

    public static TextBlock Value() => new() { FontSize = 14, FontFamily = Branding.MonoFont };
}

/// <summary>
/// Clean Sum of Best (LiveSplit's): lists combined segment times from skipped splits that are faster than the best
/// segments they span, with the reason, the attempt and the Sum of Best before and after. Every entry is kept unless the
/// user marks it for removal; single-segment golds are never listed.
/// </summary>
internal sealed class CleanSumOfBestWindow : Window
{
    private readonly RunEditor _editor;
    private readonly List<SumOfBestCleanup> _found;
    private readonly bool[] _remove;
    private readonly VirtualTable _table = new() { EmptyText = "No times to clean: no segment history entry makes the Sum of Best misleading." };
    private readonly TextBlock _before = DialogParts.Value(), _after = DialogParts.Value(), _beforeGame = DialogParts.Value(), _afterGame = DialogParts.Value();
    private readonly Button _ok = Ui.Primary("Remove 0 entries");

    /// <summary>Entries removed when the dialog was confirmed (null: cancelled).</summary>
    public List<SumOfBestCleanup>? Removed { get; private set; }
    internal IReadOnlyList<SumOfBestCleanup> Found => _found;
    internal VirtualTable Table => _table;
    internal Button OkButton => _ok;

    public CleanSumOfBestWindow(RunEditor editor)
    {
        _editor = editor;
        _found = SumOfBestCleaner.Find(editor.Working.Clone(shareHistory: true));
        _remove = new bool[_found.Count];
        Title = "Clean Sum of Best";
        Icon = Branding.WindowIcon();
        Width = 1000;
        Height = 560;
        MinWidth = 720;
        MinHeight = 400;
        _table.SetColumns(
        [
            new("Decision", 90, i => _remove[i] ? "Remove" : "Keep", Color: i => _remove[i] ? Ui.Accent : Ui.Ahead),
            new("Method", 84, i => _found[i].Method == TimingMethod.RealTime ? "Real Time" : "Game Time"),
            new("Stretch", 250, i => Stretch(_found[i])),
            new("Recorded", 96, i => DialogParts.Show(_found[i].TimeBetween), true),
            new("Best combined", 110, i => DialogParts.Show(_found[i].CombinedBest), true),
            new("Attempt", 160, i => Attempt(_found[i])),
        ]);
        _table.SetRows(Enumerable.Range(0, _found.Count));
        _table.Activated += i => Toggle([i]);
        _table.KeyDown += (_, e) => { if (e.Key == Key.Space && e.KeyModifiers == KeyModifiers.None) { Toggle(_table.SelectedItems.ToList()); e.Handled = true; } };
        Avalonia.Automation.AutomationProperties.SetName(_table, "Potentially invalid history entries");
        var removeSelected = new Button { Content = "Mark selected: remove" }.Classes("tool");
        removeSelected.Click += (_, _) => Set(_table.SelectedItems, true);
        var keepSelected = new Button { Content = "Mark selected: keep" }.Classes("tool");
        keepSelected.Click += (_, _) => Set(_table.SelectedItems, false);
        var cancel = Ui.SecondaryButton("Cancel");
        cancel.Click += (_, _) => Close();
        _ok.Click += (_, _) =>
        {
            Removed = _editor.CleanSumOfBest([.. _found.Where((_, i) => _remove[i])]);
            Close();
        };
        var intro = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap, Foreground = Ui.Secondary,
            Text = "When splits are skipped, the next segment records the combined time of the whole stretch. If that combined time is faster than " +
                   "the best segments of the same stretch added together, it is probably wrong (for example a split that was skipped late) and it " +
                   "lowers the Sum of Best. Each entry is kept unless you mark it for removal (Space or double-click toggles). Removing deletes " +
                   "only that history entry; best segments are not changed.",
        };
        Content = new DockPanel
        {
            Margin = new Thickness(12),
            Children =
            {
                Ui.Docked(intro, Dock.Top),
                Ui.Docked(new WrapPanel
                {
                    Margin = new Thickness(0, 10), ItemSpacing = 8, LineSpacing = 8,
                    Children =
                    {
                        DialogParts.Stat("Sum of Best now (Real Time)", _before), DialogParts.Stat("After (Real Time)", _after),
                        DialogParts.Stat("Sum of Best now (Game Time)", _beforeGame), DialogParts.Stat("After (Game Time)", _afterGame),
                    },
                }, Dock.Top),
                Ui.Docked(new DockPanel { Margin = new Thickness(0, 10, 0, 0), Children = { Ui.Docked(DialogParts.Buttons(cancel, _ok), Dock.Right), new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { removeSelected, keepSelected } } } }, Dock.Bottom),
                new Border { Child = _table }.Classes("table"),
            },
        };
        KeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Close(); } };
        Opened += (_, _) => _table.Focus();
        Update();
    }

    private string Stretch(SumOfBestCleanup c) =>
        $"{_editor.Name(c.StartIndex + 1)} → {_editor.Name(c.EndIndex)} ({c.SegmentCount} segments)"; // StartIndex: the split before the stretch

    private static string Attempt(SumOfBestCleanup c) =>
        c.AttemptId <= 0 ? "imported history" : $"#{c.AttemptId}" + (c.Attempt?.Ended is { } d ? " · " + d.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.CurrentCulture) : "");

    internal void Set(IEnumerable<int> rows, bool remove)
    {
        foreach (int i in rows) _remove[i] = remove;
        Update();
    }

    private void Toggle(IReadOnlyCollection<int> rows)
    {
        bool remove = rows.Any(i => !_remove[i]);
        Set(rows, remove);
    }

    private void Update()
    {
        var run = _editor.Working;
        var preview = run.Clone();
        SumOfBestCleaner.Apply(preview, _found.Where((_, i) => _remove[i]));
        bool simple = _editor.SimpleSumOfBest;
        _before.Text = DialogParts.Show(SumOfSegments.SumOfBest(run, TimingMethod.RealTime, simple, false));
        _after.Text = DialogParts.Show(SumOfSegments.SumOfBest(preview, TimingMethod.RealTime, simple, false));
        _beforeGame.Text = DialogParts.Show(SumOfSegments.SumOfBest(run, TimingMethod.GameTime, simple, false));
        _afterGame.Text = DialogParts.Show(SumOfSegments.SumOfBest(preview, TimingMethod.GameTime, simple, false));
        int n = _remove.Count(r => r);
        _ok.Content = n == 0 ? "Close" : $"Remove {n} entr{(n == 1 ? "y" : "ies")}";
        _table.InvalidateVisual();
    }
}

/// <summary>
/// Generate Goal Comparison: target time, timing method and name, with the current PB, Sum of Best and the reachable
/// range, and a preview of every generated split before anything is changed (livesplit-core's goal comparison).
/// </summary>
internal sealed class GoalWindow : Window
{
    private readonly RunEditor _editor;
    private readonly TextBox _target = new() { PlaceholderText = "e.g. 1:23:45.000", Width = 160 };
    private readonly TextBox _name = new() { Text = "Goal", Width = 200 };
    private readonly TextBlock _pb = DialogParts.Value(), _sob = DialogParts.Value(), _range = DialogParts.Value();
    private readonly TextBlock _message = new() { TextWrapping = TextWrapping.Wrap };
    private readonly VirtualTable _table = new() { EmptyText = "Enter a target time to preview the goal splits." };
    private readonly Button _ok = Ui.Primary("Create comparison");
    private readonly Button _real, _game;
    private TimingMethod _method;
    private GoalResult? _result;

    public string? CreatedName { get; private set; }
    internal TextBox TargetBox => _target;
    internal TextBox NameBox => _name;
    internal GoalResult? Preview => _result;
    internal Button OkButton => _ok;
    internal string Message => _message.Text ?? "";

    public GoalWindow(RunEditor editor)
    {
        _editor = editor;
        _method = editor.Method;
        Title = "Generate Goal Comparison";
        Icon = Branding.WindowIcon();
        Width = 820;
        Height = 620;
        MinWidth = 640;
        MinHeight = 460;
        var (methods, buttons) = Ui.Segments("Real Time", "Game Time");
        (_real, _game) = (buttons[0], buttons[1]);
        _real.Click += (_, _) => { _method = TimingMethod.RealTime; Update(); };
        _game.Click += (_, _) => { _method = TimingMethod.GameTime; Update(); };
        ToolTip.SetTip(_target, TimeText.Help);
        _target.TextChanged += (_, _) => Update();
        _name.TextChanged += (_, _) => Update();
        _table.SetColumns(
        [
            new("Segment", 200, i => _editor.Name(i)),
            new("Goal split", 110, i => DialogParts.Show(_result?.SplitTimes[i]), true, Color: _ => Ui.Ahead),
            new("Goal segment", 110, i => DialogParts.Show(_result?.SegmentTimes[i]), true),
            new("PB split", 110, i => DialogParts.Show(_editor.Working.Segments[i].PersonalBestSplitTime[_method]), true),
            new("Best segment", 110, i => DialogParts.Show(_editor.Working.Segments[i].BestSegmentTime[_method]), true, Color: _ => Ui.Warning),
        ]);
        Avalonia.Automation.AutomationProperties.SetName(_table, "Goal preview");
        var cancel = Ui.SecondaryButton("Cancel");
        cancel.Click += (_, _) => Close();
        _ok.Click += (_, _) => Create();
        var form = new WrapPanel
        {
            ItemSpacing = 12, LineSpacing = 8,
            Children = { Ui.Field("Target final time", _target), Ui.Field("Timing method", methods), Ui.Field("Comparison name", _name) },
        };
        Content = new DockPanel
        {
            Margin = new Thickness(12),
            Children =
            {
                Ui.Docked(new TextBlock
                {
                    TextWrapping = TextWrapping.Wrap, Foreground = Ui.Secondary,
                    Text = "Builds a custom comparison whose final time is your target. Your recorded segment times (recent attempts count more) decide " +
                           "how the target is spread over the segments. Only the selected timing method is filled; the other one is kept.",
                }, Dock.Top),
                Ui.Docked(new Border { Child = form, Margin = new Thickness(0, 10) }, Dock.Top),
                Ui.Docked(new WrapPanel
                {
                    ItemSpacing = 8, LineSpacing = 8,
                    Children = { DialogParts.Stat("Personal Best", _pb), DialogParts.Stat("Sum of Best", _sob), DialogParts.Stat("Reachable from your history", _range) },
                }, Dock.Top),
                Ui.Docked(new Border { Child = _message, Margin = new Thickness(0, 8) }, Dock.Top),
                Ui.Docked(new Border { Child = DialogParts.Buttons(cancel, _ok), Margin = new Thickness(0, 10, 0, 0) }, Dock.Bottom),
                new Border { Child = _table }.Classes("table"),
            },
        };
        KeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Close(); } };
        Opened += (_, _) => _target.Focus();
        Update();
    }

    private void Update()
    {
        Ui.Select(_real, _method == TimingMethod.RealTime);
        Ui.Select(_game, _method == TimingMethod.GameTime);
        var run = _editor.Working;
        _pb.Text = DialogParts.Show(run.Segments[^1].PersonalBestSplitTime[_method]);
        _sob.Text = DialogParts.Show(SumOfSegments.SumOfBest(run, _method, _editor.SimpleSumOfBest, false));
        _result = null;
        _ok.IsEnabled = false;
        if (!TimeText.TryParse(_target.Text, out var target, out var error) || target is not { } goal)
        {
            _message.Text = string.IsNullOrWhiteSpace(_target.Text) ? "" : error;
            _message.Foreground = Ui.Warning;
            _range.Text = "—";
            _table.SetRows([]);
            return;
        }
        _result = GoalComparison.Generate(run, _method, goal);
        _range.Text = _result.CoveredSegments == 0 ? "—" : $"{DialogParts.Show(_result.Fastest)} – {DialogParts.Show(_result.Slowest)}";
        _table.SetRows(Enumerable.Range(0, _editor.Count));
        var notes = new List<string>();
        bool usable = true;
        if (_result.CoveredSegments == 0)
        {
            notes.Add($"There is no recorded {(_method == TimingMethod.RealTime ? "Real Time" : "Game Time")} segment history, so no goal can be built. Finish or reset some attempts first.");
            usable = false;
        }
        else
        {
            if (_result.CoveredSegments < _editor.Count)
                notes.Add($"\"{_editor.Name(_result.CoveredSegments)}\" has no recorded times, so it and the segments after it get no goal time; the target applies to the first {_result.CoveredSegments} segments.");
            if (goal < _result.Fastest)
                notes.Add($"The target is faster than your fastest recorded segments added together ({DialogParts.Show(_result.Fastest)}); the comparison uses that instead.");
            else if (goal > _result.Slowest)
                notes.Add($"The target is slower than your slowest recorded segments added together ({DialogParts.Show(_result.Slowest)}); the comparison uses that instead.");
        }
        string name = (_name.Text ?? "").Trim();
        bool exists = _editor.CustomComparisons.Contains(name);
        if (!exists && _editor.ValidateComparisonName(name) is { } invalid) { notes.Add(invalid); usable = false; }
        else if (exists) notes.Add($"\"{name}\" exists: its {(_method == TimingMethod.RealTime ? "Real Time" : "Game Time")} times will be replaced (undo restores them).");
        if (usable) notes.Insert(0, $"Generated final time: {DialogParts.Show(_result.Final)}.");
        _message.Text = string.Join("\n", notes);
        _message.Foreground = usable && !(goal < _result.Fastest || goal > _result.Slowest || _result.CoveredSegments < _editor.Count) ? Ui.Secondary : Ui.Warning;
        _ok.IsEnabled = usable;
        _ok.Content = exists ? "Replace times" : "Create comparison";
    }

    internal void Create()
    {
        if (!TimeText.TryParse(_target.Text, out var target, out _) || target is not { } goal) return;
        string name = (_name.Text ?? "").Trim();
        if (_editor.GenerateGoalComparison(name, _method, goal, out _) is { } error)
        {
            _message.Text = error;
            _message.Foreground = Ui.Warning;
            return;
        }
        CreatedName = name;
        Close();
    }
}

/// <summary>
/// LiveSplit's "Update Times?" question, with what would change: the attempt beat some best times. Update records it
/// (attempt and segment history, new best segments, a new PB); Discard resets without recording this attempt;
/// Cancel keeps the run going.
/// </summary>
internal sealed class ResetReviewWindow : Window
{
    /// <summary>Headless tests: answers without showing the window.</summary>
    internal static Func<ResetReview, ResetChoice>? AutoAnswer { get; set; }

    public ResetChoice Choice { get; private set; } = ResetChoice.Cancel;

    public ResetReviewWindow(ResetReview review)
    {
        Title = "Update times?";
        Icon = Branding.WindowIcon();
        Width = 560;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var lines = new StackPanel { Spacing = 4 };
        string method = review.Method == TimingMethod.RealTime ? "Real Time" : "Game Time";
        if (review.PersonalBest)
            lines.Children.Add(Line("New Personal Best", $"{DialogParts.Show(review.FinalTime)} (was {DialogParts.Show(review.OldPersonalBest)}, {method})", Ui.Ahead));
        else if (review.Finished)
            lines.Children.Add(Line("Final time", $"{DialogParts.Show(review.FinalTime)} — not a Personal Best ({DialogParts.Show(review.OldPersonalBest)})", Ui.Secondary));
        foreach (var g in review.Golds.Take(12))
        {
            string text = string.Join(", ", new[] { TimingMethod.RealTime, TimingMethod.GameTime }
                .Where(m => g.New[m] is not null)
                .Select(m => $"{(m == TimingMethod.RealTime ? "RT" : "GT")} {DialogParts.Show(g.New[m])} (was {DialogParts.Show(g.Old[m])})"));
            lines.Children.Add(Line("Best segment: " + g.Name, text, Ui.Warning));
        }
        if (review.Golds.Count > 12) lines.Children.Add(new TextBlock { Text = $"…and {review.Golds.Count - 12} more best segments.", Foreground = Ui.Muted });
        var update = Ui.Primary("Update times");
        var discard = Ui.SecondaryButton("Discard attempt");
        var cancel = Ui.SecondaryButton("Keep running");
        update.IsDefault = true;
        cancel.IsCancel = true;
        ToolTip.SetTip(update, "Reset and record the attempt: attempt history, segment history, best segments and the Personal Best (as LiveSplit's Yes)");
        ToolTip.SetTip(discard, "Reset without recording this attempt: no history, best segments or PB change (as LiveSplit's No)");
        ToolTip.SetTip(cancel, "Do not reset (as LiveSplit's Cancel)");
        update.Click += (_, _) => { Choice = ResetChoice.Update; Close(); };
        discard.Click += (_, _) => { Choice = ResetChoice.Discard; Close(); };
        cancel.Click += (_, _) => { Choice = ResetChoice.Cancel; Close(); };
        Content = new StackPanel
        {
            Margin = new Thickness(16), Spacing = 12,
            Children =
            {
                new TextBlock { Text = "You have beaten some of your best times. Do you want to update them?", TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold },
                lines,
                new TextBlock
                {
                    Text = $"Updating adds this attempt to the attempt history and {review.SegmentHistoryEntries} segment time(s) to the segment history." +
                           " The splits file is written when you save (or automatically, if that is turned on in Settings → Comparisons & saving).",
                    TextWrapping = TextWrapping.Wrap, Foreground = Ui.Muted, FontSize = 12,
                },
                DialogParts.Buttons(cancel, discard, update),
            },
        };
    }

    private static Control Line(string label, string value, IBrush color) => new DockPanel
    {
        Children =
        {
            Ui.Docked(new TextBlock { Text = label, Width = 220, Foreground = Ui.Secondary, TextTrimming = TextTrimming.CharacterEllipsis }, Dock.Left),
            new TextBlock { Text = value, Foreground = color, FontFamily = Branding.MonoFont, TextWrapping = TextWrapping.Wrap },
        },
    };

    public static async Task<ResetChoice> AskAsync(Window owner, ResetReview review)
    {
        if (AutoAnswer is { } auto) return auto(review);
        var w = new ResetReviewWindow(review);
        await w.ShowDialog(owner);
        return w.Choice;
    }
}
