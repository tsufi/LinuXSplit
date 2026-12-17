using System.Text.RegularExpressions;
using LinuxSplit.Timing;

namespace LinuxSplit.Layout;

public static partial class LayoutEvaluator
{
    /// <summary>LiveSplit's timer digit size for a timer of a given height (43.75 px digits at 45 px).</summary>
    private const double TimerEmPerHeight = 43.75 / 45;

    [GeneratedRegex(@"^{(.+)}\s*(.+)$")]
    private static partial Regex SectionName();

    /// <summary>
    /// LiveSplit's Detailed Timer (reimplemented from its documented behaviour): the timer, the segment timer (time
    /// since the last split; the start offset before the run), the current segment's time in two comparisons (Best
    /// Segments uses the best segment itself) and the split name without its subsplit prefix or {section}.
    /// Comparison times use the component's timing method.
    /// </summary>
    private static List<LayoutRow> DetailedTimerRows(DetailedTimerComponent c, Context ctx)
    {
        var state = ctx.State;
        var segments = state.Segments;
        bool game = c.Source switch { TimerSource.GameTime => true, TimerSource.RealTime => false, _ => ctx.GameTime };
        double height = Math.Max(20, c.Height), ratio = Math.Clamp(c.SegmentTimerRatio, 10, 90) / 100;
        double top = height * (1 - ratio), bottom = height * ratio;

        // The run timer, coloured like the Timer component.
        double? time = ctx.Time(game);
        var color = c.OverrideColor ? LayoutColor.Parse(c.Color, TimerColor(ctx, game, time)) : TimerColor(ctx, game, time);
        var timer = DetailedTimerCell(ctx, c.TimerFont, time, c.Decimals, c.Format, c.TimerFontSize > 0 ? c.TimerFontSize : top * TimerEmPerHeight,
            c.DecimalsScale, color, c.ShowGradient, game, 0);

        // The segment timer: since the last split (before the start: the run's start offset).
        int ended = state.Phase == "Ended" ? 1 : 0;
        double? lastSplit = 0;
        if (state.CurrentSplitIndex > ended)
        {
            var previous = segments[state.CurrentSplitIndex - 1 - ended];
            lastSplit = game ? previous.SplitGameMs : previous.SplitRealMs;
        }
        bool idle = state.Phase == "NotRunning";
        double? segmentTime = idle ? state.Run.OffsetMs ?? 0 : time - lastSplit;
        var segmentColor = LayoutColor.Parse(c.SegmentTimerColor, new(255, 170, 170, 170));
        var segmentTimer = DetailedTimerCell(ctx, c.TimerFont, segmentTime, c.SegmentDecimals, c.SegmentFormat,
            c.SegmentTimerFontSize > 0 ? c.SegmentTimerFontSize : bottom * TimerEmPerHeight, c.SegmentDecimalsScale, segmentColor,
            c.SegmentTimerShowGradient, game, idle || lastSplit is null ? null : lastSplit.Value);

        // Comparisons: "Current Comparison", "None" and missing ones mean the timer's comparison.
        string Resolve(string name) => name is "" or ComparisonNames.CurrentComparison or ComparisonNames.None ||
            (state.Comparisons.Count > 0 && !state.Comparisons.Contains(name)) ? state.Comparison : name;
        string first = Resolve(c.Comparison), second = Resolve(c.Comparison2);
        bool hide1 = c.HideComparison1, hide2 = c.HideComparison2 || (!hide1 && first == second);
        int visible = (hide1 ? 0 : 1) + (hide2 ? 0 : 1);
        double line = bottom / Math.Max(1, visible);

        int index = state.CurrentSplitIndex - (state.CurrentSplitIndex == segments.Count ? 1 : 0);
        bool active = state.CurrentSplitIndex >= 0 && index >= 0 && index < segments.Count;
        // LiveSplit: the comparison times use the component's timing method, like its timers.
        double? SegmentTime(string comparison)
        {
            var t = new ColumnTimes(ctx, comparison, game);
            if (comparison == ComparisonNames.BestSegments) return t.Best(index);
            if (index == 0) return t.Cmp(0);
            return t.Cmp(index) - t.Cmp(index - 1);
        }
        string name = "";
        if (active && c.ShowSplitName)
        {
            name = segments[index].Name;
            if (name.StartsWith('-') && index < segments.Count - 1) name = name[1..];
            else if (SectionName().Match(name) is { Success: true } m) name = m.Groups[2].Value;
        }

        var labelColor = LayoutColor.Parse(c.SegmentLabelsColor, ctx.Default);
        var timesColor = LayoutColor.Parse(c.SegmentTimesColor, ctx.Default);
        LayoutCell Label(string comparison, bool hidden) =>
            FontCell(ctx, c, c.SegmentLabelsFont, active && !hidden ? ComparisonNames.Short(comparison) + ":" : "", labelColor, TextAlign.Left);
        LayoutCell Time(string comparison, bool hidden) =>
            FontCell(ctx, c, c.SegmentTimesFont, active && !hidden ? TimeFormat.Split(SegmentTime(comparison), c.SegmentTimesDecimals) : "", timesColor, TextAlign.Left);

        var cells = new List<LayoutCell>
        {
            FontCell(ctx, c, c.SplitNameFont, name, LayoutColor.Parse(c.SplitNameColor, ctx.Default), TextAlign.Left),
            timer,
            Label(first, hide1), Time(first, hide1),
            Label(second, hide2), Time(second, hide2),
            segmentTimer,
        };
        return [new LayoutRow(cells, Height: height) { Detailed = new LayoutDetailedTimer(top, hide1 ? 0 : line, hide2 ? 0 : line) }];
    }

    /// <summary>A timer cell; <paramref name="liveOffset"/> (null = static) makes displays animate it as current time − offset.</summary>
    private static LayoutCell DetailedTimerCell(Context ctx, FontSpec? font, double? time, int decimals, TimeDigits digits, double size, double decimalsScale,
        LayoutColor color, bool gradient, bool game, double? liveOffset)
    {
        decimals = Math.Clamp(decimals, 0, 3);
        var cell = ctx.TimerCell(font, TimeFormat.Timer(time ?? 0, decimals, digits), color, Math.Max(4, size), TextAlign.Right) with
        {
            DecimalScale = Math.Clamp(decimalsScale, 0.2, 1),
            Live = liveOffset is { } o ? new LiveTime(game, decimals, o, digits) : null,
        };
        return gradient ? cell with { Color = color.GradientTop(), Color2 = color.GradientBottom() } : cell;
    }

    /// <summary>A text cell in a component's own font (family empty = layout font, size 0 = component text size).</summary>
    private static LayoutCell FontCell(Context ctx, LayoutComponent c, FontSpec? font, string text, LayoutColor color, TextAlign align)
    {
        var style = ctx.Layout.Style;
        return new LayoutCell(text, color, align, font is { Size: > 0 } ? font.Size : ctx.FontSize(c), font?.Bold ?? false)
        {
            Family = font is { Family.Length: > 0 } ? font.Family : style.FontFamily,
            Italic = font?.Italic ?? false,
        };
    }
}
