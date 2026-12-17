using LinuxSplit.Timing;

namespace LinuxSplit.Layout;

// Information components that show one label and one value: Possible Time Save, Current Pace (LiveSplit's Run
// Prediction), Total Playtime, Current Comparison and Current Timing Method. Reimplemented from the documented behaviour
// of the LiveSplit components; every value comes from the run and the timer, nothing is estimated.
public static partial class LayoutEvaluator
{
    /// <summary>A named comparison, or the timer's when it is "Current Comparison" or no longer exists (as LiveSplit).</summary>
    private static string ResolveComparison(Context ctx, string comparison)
    {
        var state = ctx.State;
        if (comparison is "" or "Current Comparison") return state.Comparison;
        return state.Comparisons.Count == 0 || state.Comparisons.Contains(comparison) ? comparison : state.Comparison;
    }

    /// <summary>LiveSplit's GetLastDelta against any comparison: the newest split at or before <paramref name="index"/> with both times.</summary>
    private static double? LastDeltaAgainst(Context ctx, string comparison, int index)
    {
        var segments = ctx.State.Segments;
        for (int i = Math.Min(index, segments.Count - 1); i >= 0; i--)
            if (ComparisonAt(ctx, comparison, i) is { } cmp && ctx.Split(segments[i]) is { } split)
                return split - cmp;
        return null;
    }

    /// <summary>
    /// LiveSplit's GetPossibleTimeSave: the comparison's time for the segment ending at <paramref name="index"/> (merged
    /// with earlier segments while their comparison split is missing) minus the best segments; with
    /// <paramref name="live"/>, at most what is left of the current segment. Never below zero.
    /// </summary>
    internal static double? PossibleTimeSave(TimerDisplayState state, int index, string comparison, bool live, double? currentTime,
        Func<string, int, double?> comparisonAt, Func<int, double?> split)
    {
        var segments = state.Segments;
        int splitIndex = index;
        double previous = 0;
        double? best = segments[splitIndex].BestSegmentMs;
        while (splitIndex > 0 && best is not null)
        {
            if (comparisonAt(comparison, splitIndex - 1) is { } previousSplit)
            {
                previous = previousSplit;
                break;
            }
            splitIndex--;
            best += segments[splitIndex].BestSegmentMs;
        }
        double? time = comparisonAt(comparison, index) - previous - best;
        if (live && splitIndex == state.CurrentSplitIndex)
        {
            double? left = -SegmentTimeOrDelta(index, currentTime, false, comparison, split, comparisonAt);
            if (left < time) time = left;
        }
        return time < 0 ? 0 : time;
    }

    private static List<LayoutRow> PossibleTimeSaveRows(PossibleTimeSaveComponent c, Context ctx)
    {
        var state = ctx.State;
        string comparison = ResolveComparison(ctx, c.Comparison);
        double? Cmp(string name, int i) => ComparisonAt(ctx, name, i);
        double? Split(int i) => i >= 0 && i < state.Segments.Count ? ctx.Split(state.Segments[i]) : null;
        double? now = ctx.Time(ctx.GameTime);
        double? value;
        if (c.Total)
        {
            if (state.Phase == "Ended") value = 0;
            else
            {
                double sum = 0;
                for (int i = Math.Max(0, state.CurrentSplitIndex); i < state.Segments.Count; i++)
                    if (PossibleTimeSave(state, i, comparison, true, now, Cmp, Split) is { } save) sum += save;
                value = sum;
            }
        }
        else
        {
            value = ctx.Active && state.CurrentSplitIndex >= 0 && state.CurrentSplitIndex < state.Segments.Count
                ? PossibleTimeSave(state, state.CurrentSplitIndex, comparison, false, now, Cmp, Split)
                : null;
        }
        string label = c.Label.Length > 0 ? c.Label
            : (c.Total ? "Total " : "") + "Possible Time Save" + (c.Comparison is "" or "Current Comparison" ? "" : $" ({ComparisonNames.Short(comparison)})");
        int decimals = value is { } v && c.DropDecimals && Math.Abs(v) >= 60_000 ? 0 : c.Decimals;
        return [Pair(c, ctx, label, TimeFormat.Split(value, decimals), ctx.Text(c))];
    }

    /// <summary>LiveSplit's Run Prediction name for a comparison.</summary>
    public static string PredictionName(string comparison) => comparison switch
    {
        ComparisonNames.PersonalBest => "Current Pace",
        ComparisonNames.BestSegments => "Best Possible Time",
        ComparisonNames.WorstSegments => "Worst Possible Time",
        ComparisonNames.AverageSegments => "Predicted Time",
        _ => $"Current Pace ({ComparisonNames.Short(comparison)})",
    };

    private static List<LayoutRow> RunPredictionRows(RunPredictionComponent c, Context ctx)
    {
        var state = ctx.State;
        string comparison = ResolveComparison(ctx, c.Comparison);
        string name = PredictionName(comparison);
        int last = state.Segments.Count - 1;
        double? value;
        if (name.StartsWith("Current Pace", StringComparison.Ordinal) && state.Phase == "NotRunning") value = null;
        else if (ctx.Active && state.CurrentSplitIndex >= 0 && state.CurrentSplitIndex <= last)
        {
            int current = state.CurrentSplitIndex;
            double? delta = LastDeltaAgainst(ctx, comparison, current) ?? 0;
            double? live = ctx.Time(ctx.GameTime) - ComparisonAt(ctx, comparison, current);
            if (live > delta) delta = live;
            value = delta + ComparisonAt(ctx, comparison, last);
        }
        else value = state.Phase == "Ended" ? ctx.Split(state.Segments[last]) : ComparisonAt(ctx, comparison, last);
        return [Pair(c, ctx, c.Label.Length > 0 ? c.Label : name, TimeFormat.Split(value, c.Decimals), ctx.Text(c))];
    }

    /// <summary>LiveSplit's Total Playtime formats: "2d 3:04:05" / "3:04:05" / "4:05", or total hours "51:04:05".</summary>
    public static string Playtime(double ms, bool totalHours)
    {
        var t = TimeSpan.FromMilliseconds(Math.Max(0, ms));
        if (totalHours) return TimeFormat.Timer(t.TotalMilliseconds, 0, TimeDigits.Minutes);
        string days = t.TotalDays >= 1 ? $"{(int)t.TotalDays}d " : "";
        return days + (t.TotalHours >= 1 ? $"{t.Hours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}");
    }

    private static List<LayoutRow> TotalPlaytimeRows(TotalPlaytimeComponent c, Context ctx)
    {
        var state = ctx.State;
        double total = state.Run.PlaytimeMs;
        // The running attempt: its real time since the start offset (pauses are already excluded from real time).
        if (ctx.Active && ctx.Time(false) is { } real) total += Math.Max(0, real - (state.Run.OffsetMs ?? 0));
        return [Pair(c, ctx, c.Label, Playtime(total, c.ShowTotalHours), ctx.Text(c))];
    }
}
