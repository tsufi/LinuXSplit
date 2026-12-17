using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using LinuxSplit.Layout;
using LinuxSplit.Library;
using LinuxSplit.Timing;

namespace LinuxSplit.Desktop;

/// <summary>
/// Run Analytics (Splits → Run Analytics…, or a library entry): summary, segments and their consistency, one segment's
/// times over the attempts, finished attempts that set a new best, where attempts end, and activity per day, week,
/// month or year — as tables and charts, for Real Time or Game Time and an optional date range. Everything is computed
/// from the recorded history by one report (<see cref="RunAnalytics.Build"/>): for a library entry the history questions
/// are answered by indexed queries on a read-only snapshot (<see cref="LibraryDatabase.BeginAnalytics"/>); for the splits
/// in use, by passes over a copy of their history. Read-only; the work runs off the UI thread; charts are downsampled
/// to a few hundred points and drawn only when their data changes.
/// </summary>
internal sealed class AnalyticsWindow : Window
{
    private const int ChartPoints = 600;
    private readonly AppController _app;
    private readonly long? _entry;
    private Run? _memoryRun;
    private TimingMethod _method;
    private RunAnalytics.Range _range = RunAnalytics.Range.All;
    private RunAnalytics.Period _period = RunAnalytics.Period.Day;
    private RunAnalytics.Report? _report;
    private int _generation;
    private readonly TextBlock _summary = new() { TextWrapping = TextWrapping.Wrap };
    private readonly VirtualTable _segments = new() { EmptyText = "No segments." };
    private readonly VirtualTable _improvements = new() { EmptyText = "No finished attempts with a time in this range." };
    private readonly VirtualTable _days = new() { EmptyText = "No attempts with a start date in this range." };
    private readonly ChartView _segmentChart = new();
    private readonly ChartView _consistencyChart = new();
    private readonly ChartView _pbChart = new();
    private readonly ChartView _resetChart = new();
    private readonly ChartView _activityChart = new();
    private readonly ChartView _rateChart = new();
    private readonly ComboBox _segmentPick = new() { MinWidth = 220 };
    private readonly ComboBox _rangePick = new() { MinWidth = 160 };
    private readonly TextBox _from = new() { PlaceholderText = "From (yyyy-mm-dd)", Width = 150, IsVisible = false };
    private readonly TextBox _to = new() { PlaceholderText = "To (yyyy-mm-dd)", Width = 150, IsVisible = false };
    private readonly TextBlock _rangeError = Ui.ErrorText();
    private readonly TextBlock _segmentNote = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12 }.Classes("muted");
    private List<RunAnalytics.SegmentReach> _segmentRows = [];
    private List<RunAnalytics.SegmentSpread> _spreadRows = [];
    private List<RunAnalytics.Improvement> _improvementRows = [];
    private List<RunAnalytics.Day> _dayRows = [];

    /// <param name="entry">A library entry; null: the splits in use (a copy taken now).</param>
    public AnalyticsWindow(AppController app, long? entry = null)
    {
        _app = app;
        _entry = entry;
        _method = app.Engine.TimingMethod;
        Title = "Run Analytics";
        Width = 980;
        Height = 700;
        MinWidth = 640;
        MinHeight = 480;
        Icon = Branding.WindowIcon();
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        _segments.SetColumns(
        [
            new("Segment", 170, i => _segmentRows[i].Name),
            new("Reached", 72, i => _segmentRows[i].Reached.ToString("N0", CultureInfo.CurrentCulture), true, Sort: (a, b) => _segmentRows[a].Reached.CompareTo(_segmentRows[b].Reached)),
            new("Reset here", 80, i => _segmentRows[i].EndedHere.ToString("N0", CultureInfo.CurrentCulture), true, Sort: (a, b) => _segmentRows[a].EndedHere.CompareTo(_segmentRows[b].EndedHere),
                Tip: "Attempts reset during this segment (after the previous split)."),
            new("Reset rate", 76, i => _segmentRows[i].ResetRate is { } r ? r.ToString("P0", CultureInfo.CurrentCulture) : "—", true,
                Sort: (a, b) => Nullable.Compare(_segmentRows[a].ResetRate, _segmentRows[b].ResetRate)),
            new("Gold", 92, i => Show(_segmentRows[i].Gold), true, Color: _ => Ui.Gold),
            new("Median", 92, i => Show(_segmentRows[i].Median), true),
            new("Mean", 92, i => Show(_segmentRows[i].Mean), true),
            new("PB segment", 92, i => Show(_segmentRows[i].PersonalBestSegment), true),
            new("Possible save", 92, i => Show(_segmentRows[i].PossibleTimeSave), true, Sort: (a, b) => Nullable.Compare(_segmentRows[a].PossibleTimeSave, _segmentRows[b].PossibleTimeSave)),
            new("Middle half", 92, i => Show(_spreadRows[i].InterquartileRange), true, Sort: (a, b) => Nullable.Compare(_spreadRows[a].InterquartileRange, _spreadRows[b].InterquartileRange),
                Tip: "Consistency: the spread of the middle half of the single times (75th minus 25th percentile). Smaller is more consistent."),
            new("Std. dev.", 92, i => Show(_spreadRows[i].StdDev), true, Sort: (a, b) => Nullable.Compare(_spreadRows[a].StdDev, _spreadRows[b].StdDev)),
            new("Times", 64, i => _spreadRows[i].Count.ToString("N0", CultureInfo.CurrentCulture), true, Sort: (a, b) => _spreadRows[a].Count.CompareTo(_spreadRows[b].Count),
                Tip: "Single recorded times used for the statistics (not combined after a skipped split, not imported)."),
        ]);
        _improvements.SetColumns(
        [
            new("Attempt", 80, i => "#" + _improvementRows[i].AttemptId.ToString(CultureInfo.InvariantCulture), true),
            new("Finished", 150, i => _improvementRows[i].Ended is { } e ? e.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.CurrentCulture) : "—"),
            new("Time", 110, i => Show(_improvementRows[i].Time), true, Color: _ => Ui.Ahead),
            new("Improvement", 110, i => _improvementRows[i].Gain is { } g ? "−" + Show(g) : "first", true),
        ]);
        _days.SetColumns(
        [
            new("Period", 120, i => _dayRows[i].Date.ToString(_period == RunAnalytics.Period.Year ? "yyyy" : _period == RunAnalytics.Period.Month ? "yyyy-MM" : "yyyy-MM-dd", CultureInfo.CurrentCulture),
                Sort: (a, b) => _dayRows[a].Date.CompareTo(_dayRows[b].Date)),
            new("Attempts", 84, i => _dayRows[i].Attempts.ToString("N0", CultureInfo.CurrentCulture), true, Sort: (a, b) => _dayRows[a].Attempts.CompareTo(_dayRows[b].Attempts)),
            new("Finished", 84, i => _dayRows[i].Completed.ToString("N0", CultureInfo.CurrentCulture), true, Sort: (a, b) => _dayRows[a].Completed.CompareTo(_dayRows[b].Completed)),
            new("Finished %", 90, i => _dayRows[i].Attempts == 0 ? "—" : ((double)_dayRows[i].Completed / _dayRows[i].Attempts).ToString("P0", CultureInfo.CurrentCulture), true),
            new("Playtime", 110, i => Show(_dayRows[i].Playtime), true, Sort: (a, b) => _dayRows[a].Playtime.CompareTo(_dayRows[b].Playtime)),
        ]);

        var real = new RadioButton { Content = "Real Time", GroupName = "analytics-method", IsChecked = _method == TimingMethod.RealTime };
        var game = new RadioButton { Content = "Game Time", GroupName = "analytics-method", IsChecked = _method == TimingMethod.GameTime };
        real.IsCheckedChanged += (_, _) => { if (real.IsChecked == true) { _method = TimingMethod.RealTime; _ = AnalyseAsync(); } };
        game.IsCheckedChanged += (_, _) => { if (game.IsChecked == true) { _method = TimingMethod.GameTime; _ = AnalyseAsync(); } };

        _rangePick.ItemsSource = new[] { "All time", "Last 7 days", "Last 30 days", "Last 12 months", "Custom…" };
        _rangePick.SelectedIndex = 0;
        AutomationName(_rangePick, "Date range");
        _rangePick.SelectionChanged += (_, _) =>
        {
            bool custom = _rangePick.SelectedIndex == 4;
            _from.IsVisible = _to.IsVisible = custom;
            if (!custom) ApplyRange();
        };
        _from.LostFocus += (_, _) => ApplyRange();
        _to.LostFocus += (_, _) => ApplyRange();
        _from.KeyDown += (_, e) => { if (e.Key == Key.Enter) ApplyRange(); };
        _to.KeyDown += (_, e) => { if (e.Key == Key.Enter) ApplyRange(); };
        AutomationName(_from, "Range start date");
        AutomationName(_to, "Range end date (included)");

        _segmentPick.SelectionChanged += (_, _) => _ = SegmentChartAsync();
        AutomationName(_segmentPick, "Segment");
        var (periods, periodButtons) = Ui.Segments("Day", "Week", "Month", "Year");
        for (int p = 0; p < periodButtons.Length; p++)
        {
            int index = p;
            periodButtons[p].Click += (_, _) =>
            {
                _period = (RunAnalytics.Period)index;
                for (int k = 0; k < periodButtons.Length; k++) Ui.Select(periodButtons[k], k == index);
                ShowActivity();
            };
        }
        Ui.Select(periodButtons[0], true);

        var tabs = new TabControl
        {
            ItemsSource = new[]
            {
                new TabItem { Header = "Segments", Content = WithChart(Table(_segments, "Where attempts end and how each segment goes. Reached counts attempts that got to the segment; " +
                    "statistics use single recorded times (a time after a skipped split covers several segments and is left out)."), _consistencyChart) },
                new TabItem { Header = "Segment times", Content = new DockPanel
                {
                    Margin = new Thickness(0, 8, 0, 0),
                    Children =
                    {
                        Ui.Docked(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { Ui.Label("Segment"), _segmentPick } }, Dock.Top),
                        Ui.Docked(_segmentNote, Dock.Bottom),
                        _segmentChart,
                    },
                } },
                new TabItem { Header = "Best times", Content = WithChart(Table(_improvements, "Finished attempts that were faster than every earlier finished attempt in this range, from the recorded history. " +
                    "This is reconstructed: splits files do not record when a Personal Best was accepted."), _pbChart) },
                new TabItem { Header = "Resets", Content = new DockPanel
                {
                    Margin = new Thickness(0, 8, 0, 0),
                    Children =
                    {
                        Ui.Docked(new TextBlock { Text = "Attempts reset in each segment (after the previous split). Attempts reset before the first split count for the first segment.",
                            TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 0, 0, 6) }.Classes("muted"), Dock.Top),
                        _resetChart,
                    },
                } },
                new TabItem { Header = "Activity", Content = new DockPanel
                {
                    Margin = new Thickness(0, 8, 0, 0),
                    Children =
                    {
                        Ui.Docked(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { periods,
                            new TextBlock { Text = "By the local date the attempt started; attempts without a start date are not included.", VerticalAlignment = VerticalAlignment.Center, FontSize = 12 }.Classes("muted") } }, Dock.Top),
                        new Grid
                        {
                            RowDefinitions = new RowDefinitions("*,*,*"),
                            Children =
                            {
                                Row(_activityChart, 0), Row(_rateChart, 1),
                                Row(new Border { Child = _days, Margin = new Thickness(0, 6, 0, 0) }.Classes("table"), 2),
                            },
                        },
                    },
                } },
            },
        };
        var close = Ui.SecondaryButton("Close");
        close.Click += (_, _) => Close();
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        Content = new DockPanel
        {
            Children =
            {
                Ui.Docked(Ui.Header("Run Analytics", entry is null ? "Splits in use" : "Library entry"), Dock.Top),
                Ui.Docked(Ui.Footer(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { real, game } }, close), Dock.Bottom),
                new DockPanel
                {
                    Margin = new Thickness(16, 8, 16, 8),
                    Children =
                    {
                        Ui.Docked(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 0, 0, 8),
                            Children = { Ui.Label("Range"), _rangePick, _from, _to, _rangeError } }, Dock.Top),
                        Ui.Docked(Ui.Panel(_summary, "Summary"), Dock.Top),
                        tabs,
                    },
                },
            },
        };
        Opened += async (_, _) => await AnalyseAsync();
    }

    /// <summary>For tests: the last report shown, the charts, and a way to set the range or period.</summary>
    internal RunAnalytics.Report? Report => _report;
    internal IReadOnlyList<ChartView> Charts => [_consistencyChart, _segmentChart, _pbChart, _resetChart, _activityChart, _rateChart];
    internal Task SetRangeAsync(RunAnalytics.Range range) { _range = range; return AnalyseAsync(); }
    internal void SetPeriod(RunAnalytics.Period period) { _period = period; ShowActivity(); }
    internal Task SegmentChartForTestAsync() => SegmentChartAsync();

    private static void AutomationName(Control c, string name) => Avalonia.Automation.AutomationProperties.SetName(c, name);

    private static Control Row(Control c, int row) { Grid.SetRow(c, row); c.Margin = new Thickness(0, 4, 0, 4); return c; }

    private static Control Table(VirtualTable table, string note) => new DockPanel
    {
        Margin = new Thickness(0, 8, 0, 0),
        Children =
        {
            Ui.Docked(new TextBlock { Text = note, TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 0, 0, 6) }.Classes("muted"), Dock.Top),
            new Border { Child = table }.Classes("table"),
        },
    };

    private static Control WithChart(Control table, ChartView chart)
    {
        var grid = new Grid { RowDefinitions = new RowDefinitions("*,220") };
        grid.Children.Add(table);
        chart.Margin = new Thickness(0, 8, 0, 0);
        Grid.SetRow(chart, 1);
        grid.Children.Add(chart);
        return grid;
    }

    private static string Show(TimeSpan? t) => t is null ? "—" : TimeText.Format(t);
    private static string Ticks(double y) => TimeText.Format(TimeSpan.FromTicks((long)Math.Round(y)));
    private static string DayLabel(double x) => DateOnly.FromDayNumber((int)x).ToString("yyyy-MM-dd", CultureInfo.CurrentCulture);

    /// <summary>The range from the picker (or the custom dates); invalid custom dates are reported and not applied.</summary>
    private void ApplyRange()
    {
        var now = DateTimeOffset.Now;
        RunAnalytics.Range? range = _rangePick.SelectedIndex switch
        {
            1 => new RunAnalytics.Range(now.AddDays(-7), null),
            2 => new RunAnalytics.Range(now.AddDays(-30), null),
            3 => new RunAnalytics.Range(now.AddMonths(-12), null),
            4 => Custom(),
            _ => RunAnalytics.Range.All,
        };
        if (range is null) return;
        if (range == _range) return;
        _range = range;
        _ = AnalyseAsync();
    }

    private RunAnalytics.Range? Custom()
    {
        static bool Parse(string? text, out DateOnly? date)
        {
            date = null;
            if (string.IsNullOrWhiteSpace(text)) return true;
            if (DateOnly.TryParseExact(text.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) { date = d; return true; }
            return false;
        }
        bool okFrom = Parse(_from.Text, out var from), okTo = Parse(_to.Text, out var to);
        Ui.SetInvalid(_from, !okFrom, "Use yyyy-mm-dd.");
        Ui.SetInvalid(_to, !okTo, "Use yyyy-mm-dd.");
        string? error = !okFrom || !okTo ? "Dates are written yyyy-mm-dd." : from > to ? "The start date is after the end date." : null;
        Ui.SetError(_rangeError, error);
        if (error is not null) return null;
        // Local midnight, so a day means the local day; the end date is included (the range ends at the next midnight).
        static DateTimeOffset Local(DateOnly d) => new(d.ToDateTime(TimeOnly.MinValue), TimeZoneInfo.Local.GetUtcOffset(d.ToDateTime(TimeOnly.MinValue)));
        return new RunAnalytics.Range(from is { } f ? Local(f) : null, to is { } t ? Local(t.AddDays(1)) : null);
    }

    internal async Task AnalyseAsync()
    {
        int generation = ++_generation;
        _summary.Text = "Analysing…";
        var method = _method;
        var range = _range;
        bool simple = _app.Settings.Comparisons.SimpleSumOfBest;
        try
        {
            RunAnalytics.Report report;
            if (_entry is { } id)
            {
                report = await Task.Run(() =>
                {
                    using var snap = _app.WithLibrary(db => db.BeginAnalytics(id));
                    var sob = SumOfSegments.SumOfBest(snap.Run, method, simple, useCurrentRun: false);
                    return RunAnalytics.Build(snap.Run, snap.Source, method, range, TimeZoneInfo.Local, sob) with { Source = "library queries" };
                });
            }
            else
            {
                _memoryRun ??= await Task.Run(() => _app.Engine.CloneRun());
                var run = _memoryRun;
                report = await Task.Run(() => RunAnalytics.Build(run, new RunAnalytics.MemorySource(run), method, range, TimeZoneInfo.Local,
                    SumOfSegments.SumOfBest(run, method, simple, useCurrentRun: false)) with { Source = "splits in use" });
            }
            if (generation != _generation) return; // a newer request (method or range) replaced this one
            _report = report;
            ShowReport(report);
        }
        catch (Exception ex) when (ex is LibraryException or LibraryConflictException or Microsoft.Data.Sqlite.SqliteException or IOException)
        {
            if (generation == _generation) _summary.Text = "Could not read the splits: " + ex.Message;
        }
    }

    private void ShowReport(RunAnalytics.Report report)
    {
        var summary = report.Summary;
        _segmentRows = report.Segments;
        _spreadRows = report.Spread;
        _improvementRows = report.Improvements;
        _segments.SetRows(Enumerable.Range(0, _segmentRows.Count));
        _improvements.SetRows(Enumerable.Range(0, _improvementRows.Count));
        var worst = _segmentRows.Where(s => s.EndedHere > 0).MaxBy(s => s.EndedHere);
        string rangeText = report.Range.IsAll ? "" : $" in this range ({report.UndatedLeftOut:N0} attempts without a start date left out)";
        _summary.Text = $"{summary.AttemptCounter:N0} attempts started (the splits' counter), {report.Retained:N0} recorded. " +
                        $"{summary.Records:N0} recorded{rangeText}: {summary.Completed:N0} finished, {summary.Reset:N0} reset" +
                        (summary.CompletionRate is { } r ? $", {r:P1} finished" : "") + ".\n" +
                        $"Personal Best {Show(summary.PersonalBest)}, Sum of Best {Show(summary.SumOfBest)} (whole run); " +
                        $"best finished {Show(_improvementRows.Count > 0 ? _improvementRows[^1].Time : null)}, average {Show(summary.AverageCompleted)}, " +
                        $"median {Show(summary.MedianCompleted)}, playtime {Show(summary.TotalPlaytime)}" +
                        (summary.AttemptsWithoutDates > 0 ? $" ({summary.AttemptsWithoutDates:N0} attempts without dates: their recorded segment times are counted)" : "") + "." +
                        (worst is null ? "" : $"\nMost resets: {worst.Name} ({worst.EndedHere:N0}).");

        // Consistency: the middle half of each segment's single times.
        var spread = _spreadRows.Where(s => s.InterquartileRange is not null).Select(s => new RunAnalytics.Point(s.Index, s.InterquartileRange!.Value.Ticks, s.Count)).ToList();
        _consistencyChart.Set([new ChartView.Series("Middle half of the times", spread, Ui.Info, ChartView.Kind.Bars)], x => SegmentName((int)x), Ticks,
            "Consistency needs at least one single recorded time per segment.", zeroBased: true);

        // Best finished times over the attempts (reconstructed progression).
        var pb = _improvementRows.Select(i => new RunAnalytics.Point(i.AttemptId, i.Time.Ticks, 1)).ToList();
        _pbChart.Set([new ChartView.Series("Best finished time", pb, Ui.Ahead, ChartView.Kind.Step)], x => "#" + ((long)x).ToString(CultureInfo.InvariantCulture), Ticks,
            pb.Count == 0 ? "No finished attempts with a time in this range." : "",
            note: "Reconstructed from finished attempts in history order: when a Personal Best was accepted is not recorded.",
            references: summary.PersonalBest is { } pbTime ? [new ChartView.Reference(pbTime.Ticks, "Personal Best " + Show(pbTime), Ui.Gold)] : null);

        var resets = _segmentRows.Select(s => new RunAnalytics.Point(s.Index, s.EndedHere, s.EndedHere)).ToList();
        _resetChart.Set(resets.Any(p => p.Y > 0) ? [new ChartView.Series("Resets", resets, Ui.Error, ChartView.Kind.Bars)] : [],
            x => SegmentName((int)x), y => ((long)Math.Round(y)).ToString("N0", CultureInfo.CurrentCulture), "No resets recorded in this range.", zeroBased: true);

        ShowActivity();
        var names = _segmentRows.Select(s => s.Name).ToList();
        int keep = Math.Clamp(_segmentPick.SelectedIndex, 0, Math.Max(0, names.Count - 1));
        _segmentPick.ItemsSource = names;
        _segmentPick.SelectedIndex = names.Count == 0 ? -1 : keep;
        _ = SegmentChartAsync();
    }

    private string SegmentName(int index) => index >= 0 && index < _segmentRows.Count ? _segmentRows[index].Name : "";

    private void ShowActivity()
    {
        if (_report is null) return;
        _dayRows = RunAnalytics.Group(_report.Days, _period);
        _days.SetRows(Enumerable.Range(0, _dayRows.Count).Reverse());
        var attempts = RunAnalytics.Downsample(_dayRows.Select(d => new RunAnalytics.Point(d.Date.DayNumber, d.Attempts, 1)).ToList(), ChartPoints);
        var finished = RunAnalytics.Downsample(_dayRows.Select(d => new RunAnalytics.Point(d.Date.DayNumber, d.Completed, 1)).ToList(), ChartPoints);
        bool bars = _dayRows.Count <= 120;
        _activityChart.Set(_dayRows.Count == 0 ? [] :
            [new ChartView.Series("Attempts", attempts, Ui.Info, bars ? ChartView.Kind.Bars : ChartView.Kind.Line),
             new ChartView.Series("Finished", finished, Ui.Ahead, bars ? ChartView.Kind.Bars : ChartView.Kind.Line)],
            DayLabel, y => ((long)Math.Round(y)).ToString("N0", CultureInfo.CurrentCulture), "No attempts with a start date in this range.", zeroBased: true);
        var rate = _dayRows.Where(d => d.Attempts > 0).Select(d => new RunAnalytics.Point(d.Date.DayNumber, 100.0 * d.Completed / d.Attempts, d.Attempts)).ToList();
        _rateChart.Set(rate.Count < 2 ? [] : [new ChartView.Series("Finished %", RunAnalytics.Downsample(rate, ChartPoints), Ui.Ahead, ChartView.Kind.Line)],
            DayLabel, y => y.ToString("0", CultureInfo.CurrentCulture) + " %", "The completion rate needs attempts on at least two " + _period.ToString().ToLowerInvariant() + "s.", zeroBased: true);
    }

    /// <summary>The picked segment's single times over the attempts (read again for this segment only), downsampled for drawing.</summary>
    private async Task SegmentChartAsync()
    {
        if (_report is not { } report || _segmentPick.SelectedIndex < 0) { _segmentChart.Set([], DayLabel, Ticks, "No segment."); return; }
        int segment = _segmentPick.SelectedIndex, generation = _generation;
        var method = report.Method;
        HashSet<int>? allowed = report.Range.IsAll ? null : [.. report.Attempts.Select(a => a.Id)];
        try
        {
            var series = await Task.Run(() =>
            {
                if (_entry is { } id)
                {
                    using var snap = _app.WithLibrary(db => db.BeginAnalytics(id));
                    return RunAnalytics.SegmentSeries(snap.Source, segment, method, allowed);
                }
                return RunAnalytics.SegmentSeries(new RunAnalytics.MemorySource(_memoryRun!), segment, method, allowed);
            });
            if (generation != _generation || segment != _segmentPick.SelectedIndex) return;
            var shown = RunAnalytics.Downsample(series, ChartPoints);
            var row = _segmentRows[segment];
            var references = new List<ChartView.Reference>();
            if (row.Gold is { } gold) references.Add(new ChartView.Reference(gold.Ticks, "Gold " + Show(gold), Ui.Gold));
            if (row.Median is { } median) references.Add(new ChartView.Reference(median.Ticks, "Median " + Show(median), Ui.Muted));
            _segmentChart.Set(series.Count == 0 ? [] : [new ChartView.Series(row.Name, shown, Ui.Info, series.Count > 200 ? ChartView.Kind.Dots : ChartView.Kind.Line)],
                x => "#" + ((long)x).ToString(CultureInfo.InvariantCulture), Ticks, "No single recorded times for this segment in this range.",
                note: shown.Count < series.Count ? $"{series.Count:N0} times; drawn as the fastest and slowest of each of {shown.Count / 2:N0} consecutive groups." : null,
                references: references);
            _segmentNote.Text = $"{series.Count:N0} single times by attempt number ({(method == TimingMethod.GameTime ? "Game Time" : "Real Time")}). " +
                                "Times after a skipped split cover several segments and are not shown.";
        }
        catch (Exception ex) when (ex is LibraryException or LibraryConflictException or Microsoft.Data.Sqlite.SqliteException or IOException)
        {
            _segmentChart.Set([], DayLabel, Ticks, "Could not read the segment: " + ex.Message);
        }
    }
}
