using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using LinuxSplit.Integration;
using LinuxSplit.Layout;

namespace LinuxSplit.Desktop;

/// <summary>
/// Splits → Session Summary…: today's numbers and earlier days, from Run Statistics (counted once from the timer's
/// events; a day starts at the statistics rollover time, local time). Official attempts and Practice Mode attempts are
/// separate columns: practice never counts as an official attempt. Days recorded before a number existed show 0 for
/// it; no days are made up from splits history (their start dates do not say which session they belonged to).
/// </summary>
internal sealed class SessionSummaryWindow : Window
{
    private readonly AppController _app;
    private readonly TextBlock _today = new() { TextWrapping = TextWrapping.Wrap };
    private readonly VirtualTable _days = new() { EmptyText = "No statistics recorded yet (Settings → Run statistics)." };
    private List<(string Day, DayStatistics Stats)> _rows = [];

    public SessionSummaryWindow(AppController app)
    {
        _app = app;
        Title = "Session Summary";
        Width = 940;
        Height = 560;
        MinWidth = 600;
        MinHeight = 360;
        Icon = Branding.WindowIcon();
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        static string N(int v) => v.ToString("N0", CultureInfo.CurrentCulture);
        static string T(long ticks) => ticks == 0 ? "—" : TimeText.Format(TimeSpan.FromTicks(ticks));
        _days.SetColumns(
        [
            new("Day", 100, i => _rows[i].Day),
            new("Splits", 220, i => $"{_rows[i].Stats.Game} — {_rows[i].Stats.Category}"),
            new("Attempts", 74, i => N(_rows[i].Stats.Attempts), true),
            new("Finished", 74, i => N(_rows[i].Stats.Completed), true),
            new("Resets", 64, i => N(_rows[i].Stats.Resets), true),
            new("PBs", 50, i => N(_rows[i].Stats.PersonalBests), true, Color: _ => Ui.Ahead),
            new("Golds", 56, i => N(_rows[i].Stats.Golds), true, Color: _ => Ui.Gold),
            new("Playtime", 90, i => T(_rows[i].Stats.PlaytimeTicks), true),
            new("Practice", 70, i => N(_rows[i].Stats.PracticeAttempts), true, Tip: "Practice Mode attempts (not official attempts)."),
            new("Practice time", 96, i => T(_rows[i].Stats.PracticeTicks), true),
        ]);
        var close = Ui.SecondaryButton("Close");
        close.Click += (_, _) => Close();
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        Content = new DockPanel
        {
            Children =
            {
                Ui.Docked(Ui.Header("Session Summary", "Run statistics by day"), Dock.Top),
                Ui.Docked(Ui.Footer(null, close), Dock.Bottom),
                new DockPanel
                {
                    Margin = new Thickness(16, 8, 16, 8),
                    Children =
                    {
                        Ui.Docked(Ui.Panel(_today, "Today"), Dock.Top),
                        Ui.Docked(new TextBlock
                        {
                            Text = "A day starts at the statistics rollover time (Settings → Run statistics). Playtime is each attempt's Real Time when it ended. " +
                                   "Numbers LinuXSplit did not record yet on a day show as 0 or —.",
                            TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 8, 0, 6),
                        }.Classes("muted"), Dock.Top),
                        new Border { Child = _days }.Classes("table"),
                    },
                },
            },
        };
        Refresh();
        app.Statistics.Changed += OnChanged;
        Closed += (_, _) => app.Statistics.Changed -= OnChanged;
    }

    private void OnChanged() => Avalonia.Threading.Dispatcher.UIThread.Post(Refresh);

    internal string TodayText => _today.Text ?? "";

    private void Refresh()
    {
        var run = _app.Engine.Run;
        var snap = _app.Statistics.Snapshot(run.GameName, run.CategoryName);
        var s = snap.Run;
        var all = snap.AllGames;
        string Line(DayStatistics d) =>
            $"{d.Attempts:N0} attempts, {d.Completed:N0} finished, {d.Resets:N0} resets, {d.PersonalBests:N0} Personal Bests, {d.Golds:N0} golds, " +
            $"playtime {TimeText.Format(TimeSpan.FromTicks(d.PlaytimeTicks))}; practice: {d.PracticeAttempts:N0} attempts ({d.PracticeCompleted:N0} completed), " +
            $"{TimeText.Format(TimeSpan.FromTicks(d.PracticeTicks))}";
        var companion = _app.Companions.Load(_app.SplitsIdentity, out _);
        string goals = "";
        if (_app.SplitsIdentity.Length > 0 && (companion.Goals.FullRun is not null || companion.Goals.SumOfBest is not null || companion.Goals.Segments.Count > 0))
        {
            var method = companion.Goals.TimingMethod == "GameTime" ? Timing.TimingMethod.GameTime : Timing.TimingMethod.RealTime;
            var lines = LinuxSplit.Configuration.GoalProgress.Compute(run, companion.Goals, _app.Engine.SumOfBest(method));
            goals = $"\nGoals for these splits: {lines.Count(l => l.Reached)} of {lines.Count} reached (Splits → Notes & Goals…).";
        }
        _today.Text = (_app.Settings.Statistics.Enabled ? "" : "Run statistics are turned off (Settings → Run statistics); nothing new is counted.\n") +
                      $"{snap.Day} — {run.GameName} — {run.CategoryName}: {Line(s)}.\nAll splits: {Line(all)}." + goals;
        _rows = [.. _app.Statistics.History(366)];
        _days.SetRows(Enumerable.Range(0, _rows.Count));
    }
}
