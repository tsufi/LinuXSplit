using LinuxSplit.Timing;

namespace LinuxSplit.Layout;

// Custom split columns, ported from livesplit-core's component::splits::column and analysis::state_helper (MIT,
// Copyright (c) 2017 Christopher Serr, Sergey Papushin, Cris Hall-Ramos; THIRD_PARTY_NOTICES.md), with LiveSplit 1.8's
// colours (finished/current/upcoming times colours, the live delta in the deltas colour).
public static partial class LayoutEvaluator
{
    private enum ColumnFormat { Time, Delta, SegmentTime }

    /// <summary>The times of one column's comparison and timing method (livesplit-core's state helpers on the snapshot).</summary>
    private sealed class ColumnTimes(Context ctx, string comparison, bool game)
    {
        private const string BestSegments = "Best Segments";
        private TimingMethod Method => game ? TimingMethod.GameTime : TimingMethod.RealTime;
        private IReadOnlyList<SegmentDisplay> Segments => ctx.State.Segments;
        public string Comparison => comparison;

        public double? Now => ctx.Time(game);

        public double? Split(int i) => game ? Segments[i].SplitGameMs : Segments[i].SplitRealMs;

        public double? Cmp(int i, string? other = null)
        {
            string name = other ?? comparison;
            if (game == ctx.GameTime) return ComparisonAt(ctx, name, i);
            return ctx.State.ComparisonLookup?.Ms(name, i, Method);
        }

        public double? Best(int i) => game == ctx.GameTime ? Segments[i].BestSegmentMs : ctx.State.ComparisonLookup?.BestSegmentMs(i, Method);

        /// <summary>livesplit-core's segment_time: <paramref name="current"/> minus the last split time before <paramref name="start"/>.</summary>
        public double SegmentTime(int start, double current)
        {
            for (int k = start - 1; k >= 0; k--)
                if (Split(k) is { } split) return current - split;
            return current;
        }

        /// <summary>
        /// livesplit-core's segment_delta: time gained or lost against a comparison from the start of segment
        /// <paramref name="start"/> to the end of segment <paramref name="last"/> (one segment, or a Subsplits section).
        /// </summary>
        public double? SegmentDelta(int start, int last, double current, string? other = null)
        {
            if (Cmp(last, other) is not { } end) return null;
            for (int k = start - 1; k >= 0; k--)
                if (Split(k) is { } split && Cmp(k, other) is { } cmp) return current - end - (split - cmp);
            return current - end;
        }

        /// <summary>livesplit-core's comparison_combined_segment_time, from segment <paramref name="start"/> to <paramref name="i"/>.</summary>
        public double? ComparisonSegment(int start, int i)
        {
            if (comparison == BestSegments)
            {
                double sum = 0;
                for (int k = start; k <= i; k++)
                    if (Best(k) is { } b) sum += b; else return null;
                return sum;
            }
            if (Cmp(i) is not { } time) return null;
            for (int k = start - 1; k >= 0; k--)
                if (Cmp(k) is { } previous) return time - previous;
            return time;
        }

        /// <summary>livesplit-core's last_delta: the newest split at or before <paramref name="i"/> with both times.</summary>
        public double? LastDelta(int i)
        {
            for (int k = Math.Min(i, Segments.Count - 1); k >= 0; k--)
                if (Split(k) is { } split && Cmp(k) is { } cmp) return split - cmp;
            return null;
        }

        /// <summary>livesplit-core's check_live_delta: the live delta once time is being lost (else null).</summary>
        public double? LiveDelta(bool splitDelta)
        {
            int i = ctx.State.CurrentSplitIndex;
            if (!ctx.Active || i < 0 || i >= Segments.Count || Now is not { } now) return null;
            double? cmp = Cmp(i);
            double segment = SegmentTime(i, now);
            double? best = Best(i), bestDelta = SegmentDelta(i, i, now, BestSegments), cmpDelta = SegmentDelta(i, i, now);
            bool show = (splitDelta && (cmp is not { } c || now > c)) || (best is { } b && segment > b && bestDelta > 0) || cmpDelta > 0;
            if (!show) return null;
            return splitDelta ? now - cmp : cmpDelta;
        }
    }

    /// <summary>livesplit-core's split_color for one segment: best segment, ahead/behind (gaining or losing with split deltas), else none.</summary>
    private static (LayoutColor Color, bool Rainbow)? ColumnColor(Context ctx, ColumnTimes t, int top, int i, double? delta, bool splitDeltas)
    {
        // A collapsed Subsplits section uses its last split's best segment flag, as LiveSplit's GetSplitColor does.
        if (ctx.Layout.Style.ShowBestSegments && ctx.State.Segments[i].Gold) return ctx.BestSegment();
        if (delta is not { } d || d == 0) return null;
        double? last = splitDeltas && top > 0 ? t.LastDelta(top - 1) : null;
        if (d < 0) return (last is { } l && d > l ? ctx.AheadLosing : ctx.Ahead, false);
        return (last is { } m && d < m ? ctx.BehindGaining : ctx.Behind, false);
    }

    private static bool SegmentBased(ColumnUpdateWith u) => u is ColumnUpdateWith.SegmentTime or ColumnUpdateWith.SegmentDelta or ColumnUpdateWith.SegmentDeltaWithFallback;

    /// <summary>
    /// One custom column's cell for segment <paramref name="i"/> (livesplit-core's update_time_column). For a collapsed
    /// Subsplits section <paramref name="top"/> is its first segment: segment values then cover the whole section, as
    /// in LiveSplit's Subsplits (split values are those of its last split).
    /// </summary>
    private static LayoutCell ColumnCell(LayoutComponent component, SplitColumn col, Context ctx, int top, int i, LayoutColor text, double? size)
    {
        var c = (ISplitList)component;
        var state = ctx.State;
        bool game = col.TimingMethod switch { TimerSource.RealTime => false, TimerSource.GameTime => true, _ => ctx.GameTime };
        var t = new ColumnTimes(ctx, ResolveComparison(ctx, col.Comparison), game);
        int current = state.CurrentSplitIndex;
        bool done = ctx.Done(i), isCurrent = ctx.Active && current >= top && current <= i;
        LayoutColor Own(string color) => color.Length > 0 ? LayoutColor.Parse(color, text) : text;
        var plain = Own(done ? c.BeforeTimesColor : isCurrent ? c.CurrentTimesColor : c.AfterTimesColor);
        var cell = ctx.TimeCell(component, "", plain, size);
        if (col.Variable.Length > 0)
        {
            // livesplit-core's variable column: the value stored when the segment was split, else the live value on the
            // current split, else empty. Shown in the text colour; never evaluated, only displayed.
            string? variable = state.Segments[i].Variables?.GetValueOrDefault(col.Variable)
                ?? (ctx.Active && i == current ? state.CustomVariables?.GetValueOrDefault(col.Variable) : null);
            return cell with { Text = variable ?? "", Color = text };
        }

        (double? Value, ColumnFormat Format, (LayoutColor, bool)? Color)? update = null;
        if (done || isCurrent)
        {
            bool wait = isCurrent && (col.UpdateTrigger == ColumnUpdateTrigger.OnEndingSegment
                || (col.UpdateTrigger == ColumnUpdateTrigger.Contextual && t.LiveDelta(!SegmentBased(col.UpdateWith)) is null));
            if (!wait) update = UpdateValue(col.UpdateWith, ctx, t, top, i, live: isCurrent);
        }
        if (update is null && col.StartWith == ColumnStartWith.Empty) return cell;
        var (value, format, color) = update ?? StartValue(col.StartWith, state, t, top, i);
        string formatted = format switch
        {
            ColumnFormat.Delta => value is { } d ? TimeFormat.Delta(d, Math.Clamp(c.DeltaDecimals, 0, 3), c.DeltaDropDecimals) : "-",
            ColumnFormat.SegmentTime => TimeFormat.Split(value, Math.Clamp(c.SegmentTimeDecimals, 0, 3)),
            _ => TimeFormat.Split(value, Math.Clamp(c.SplitTimeDecimals, 0, 3)),
        };
        cell = cell with { Text = formatted };
        if (color is { } semantic) return Colored(cell, semantic);
        // LiveSplit shows the live delta in the deltas colour.
        return isCurrent && update is not null && format == ColumnFormat.Delta && c.DeltasColor.Length > 0 ? cell with { Color = Own(c.DeltasColor) } : cell;
    }

    /// <summary>The value before the segment is reached (or while the update waits for its trigger).</summary>
    private static (double?, ColumnFormat, (LayoutColor, bool)?) StartValue(ColumnStartWith start, TimerDisplayState state, ColumnTimes t, int top, int i) => start switch
    {
        ColumnStartWith.ComparisonTime => (t.Cmp(i), ColumnFormat.Time, null),
        ColumnStartWith.ComparisonSegmentTime => (t.ComparisonSegment(top, i), ColumnFormat.SegmentTime, null),
        _ => (SectionTimeSave(state, t, top, i), ColumnFormat.SegmentTime, null),
    };

    /// <summary>Possible time save of segments <paramref name="top"/>..<paramref name="i"/> (their sum for a section).</summary>
    private static double? SectionTimeSave(TimerDisplayState state, ColumnTimes t, int top, int i)
    {
        double? sum = 0;
        for (int k = top; k <= i && sum is not null; k++) sum += PossibleTimeSave(state, k, t.Comparison, false, null, (name, x) => t.Cmp(x, name), t.Split);
        return sum;
    }

    /// <summary>livesplit-core's time_column_update_value for a reached segment (null = no update: DontUpdate).</summary>
    private static (double?, ColumnFormat, (LayoutColor, bool)?)? UpdateValue(ColumnUpdateWith with, Context ctx, ColumnTimes t, int top, int i, bool live)
    {
        bool fallback = with is ColumnUpdateWith.DeltaWithFallback or ColumnUpdateWith.SegmentDeltaWithFallback;
        switch (with)
        {
            case ColumnUpdateWith.SplitTime:
                return (live ? t.Now : t.Split(i), ColumnFormat.Time, null);
            case ColumnUpdateWith.Delta or ColumnUpdateWith.DeltaWithFallback when live:
                return (t.Now - t.Cmp(i), ColumnFormat.Delta, null);
            case ColumnUpdateWith.Delta or ColumnUpdateWith.DeltaWithFallback:
            {
                double? split = t.Split(i), delta = split - t.Cmp(i);
                var color = ColumnColor(ctx, t, top, i, delta, splitDeltas: true);
                return delta is null && fallback ? (split, ColumnFormat.Time, color) : (delta, ColumnFormat.Delta, color);
            }
            case ColumnUpdateWith.SegmentTime:
                return ((live ? t.Now : t.Split(i)) is { } end ? t.SegmentTime(top, end) : null, ColumnFormat.SegmentTime, null);
            case ColumnUpdateWith.SegmentDelta or ColumnUpdateWith.SegmentDeltaWithFallback when live:
                return (t.Now is { } now ? t.SegmentDelta(top, i, now) : null, ColumnFormat.Delta, null);
            case ColumnUpdateWith.SegmentDelta or ColumnUpdateWith.SegmentDeltaWithFallback:
            {
                double? split = t.Split(i), delta = split is { } s ? t.SegmentDelta(top, i, s) : null;
                var color = ColumnColor(ctx, t, top, i, delta, splitDeltas: false);
                return delta is null && fallback
                    ? (split is { } e ? t.SegmentTime(top, e) : null, ColumnFormat.SegmentTime, color)
                    : (delta, ColumnFormat.Delta, color);
            }
            default:
                return null;
        }
    }

    /// <summary>
    /// A split row's time cells for Splits and Subsplits: custom columns (left to right, so the first column ends up
    /// rightmost) or the legacy ones. <paramref name="top"/> is the first segment of a collapsed section (else <paramref name="i"/>).
    /// </summary>
    private static List<LayoutCell> SplitCells(LayoutComponent component, Context ctx, int i, LayoutColor text, int? top = null, double? size = null)
    {
        var c = (ISplitList)component;
        if (c.Columns is not { Count: > 0 } columns) return TimeCells(component, ctx, i, c.ShowDelta, c.ShowSegmentTime, text, size);
        var cells = new List<LayoutCell>(columns.Count);
        for (int k = columns.Count - 1; k >= 0; k--) cells.Add(ColumnCell(component, columns[k], ctx, top ?? i, i, text, size));
        return cells;
    }

    /// <summary>The column label row of a split list (custom column names, or +/-, Segment, Time), aligned with the time columns.</summary>
    private static LayoutRow ColumnLabels(LayoutComponent component, Context ctx, double? height, double iconSize)
    {
        var c = (ISplitList)component;
        if (c.Columns is not { Count: > 0 } columns) return LabelRow(component, ctx, c.ShowDelta, c.ShowSegmentTime, height, iconSize);
        return new LayoutRow([ctx.TextCell(component, "", ctx.Text(component), TextAlign.Left),
            .. Enumerable.Reverse(columns).Select(l => ctx.TextCell(component, l.Name, ctx.Text(component), TextAlign.Right, size: ctx.TimesSize(component)))],
            Height: height, IconSize: iconSize);
    }

    /// <summary>
    /// LiveSplit's Display2Rows: the name (first cell) on its own row and the time cells on a second row below it. The
    /// highlight gradient spans both rows (the first ends, the second starts at the colours' mix).
    /// </summary>
    private static IEnumerable<LayoutRow> TwoRows(LayoutRow row, Context ctx, LayoutComponent component)
    {
        if (row.Cells.Count == 0 || row.SeparatorThickness > 0) { yield return row; yield break; }
        LayoutColor? middle = row.Highlight is { } top && row.Highlight2 is { } bottom ? LayoutColor.Mix(top, bottom) : null;
        yield return row with { Cells = [row.Cells[0]], Highlight2 = middle };
        yield return row with
        {
            Cells = [ctx.TextCell(component, "", ctx.Text(component), TextAlign.Left), .. row.Cells.Skip(1)],
            Highlight = middle ?? row.Highlight, Icon = null,
        };
    }
}
