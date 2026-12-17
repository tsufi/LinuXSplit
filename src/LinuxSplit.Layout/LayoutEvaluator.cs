using LinuxSplit.Timing;

namespace LinuxSplit.Layout;

/// <summary>Autosplitter state shown by <see cref="AutosplitterStatusComponent"/>.</summary>
public sealed record AutosplitterInfo(string ScriptName, bool Attached, string? Process, int? Pid, string? Version, string? LastError);

public enum CellRole { Normal, Timer, Small }

/// <summary>A time that clients animate from the timing basis: shown value = current time − <see cref="OffsetMs"/>.</summary>
public sealed record LiveTime(bool Game, int Decimals, double OffsetMs = 0, TimeDigits Digits = TimeDigits.Automatic);

/// <summary>Segment and game icons (image files extracted from the splits file), passed to the evaluator.</summary>
public sealed record LayoutIcons(string? Game, IReadOnlyList<string?> Segments)
{
    public bool AnySegment => Segments.Any(s => s is not null);
    public string? Segment(int i) => i >= 0 && i < Segments.Count ? Segments[i] : null;
}

/// <summary>
/// One piece of text. <see cref="FontSize"/> is absolute (already resolved from layout defaults), and so is
/// <see cref="Family"/> (empty = the renderer's default font). <see cref="Color2"/> makes a top-to-bottom gradient
/// from <see cref="LayoutCell.Color"/>. <see cref="DecimalScale"/> below 1 draws the decimals smaller (timers).
/// <see cref="Live"/> marks a running time that browsers animate. <see cref="Rainbow"/> marks LiveSplit's rainbow
/// best-segment colour (the colour is the current one; renderers may animate it).
/// </summary>
public sealed record LayoutCell(string Text, LayoutColor Color, TextAlign Align, double FontSize, bool Bold = false, CellRole Role = CellRole.Normal)
{
    public string Family { get; init; } = "";
    public bool Italic { get; init; }
    public LayoutColor? Color2 { get; init; }
    public double DecimalScale { get; init; } = 1;
    /// <summary>Own colour for the decimals (after the last "."), with <see cref="DecimalColor2"/> for a gradient; null = the cell's colours.</summary>
    public LayoutColor? DecimalColor { get; init; }
    public LayoutColor? DecimalColor2 { get; init; }
    /// <summary>True when the decimals are drawn separately (smaller or in their own colour).</summary>
    public bool SplitsDecimals => DecimalScale < 0.999 || DecimalColor is not null;
    public LiveTime? Live { get; init; }
    public bool Rainbow { get; init; }
}

/// <summary>
/// A row of cells; <see cref="Highlight"/> paints the row background (current split; <see cref="Highlight2"/> makes it a
/// vertical gradient) or is the separator colour. <see cref="Indent"/> shifts left-aligned cells; <see cref="Section"/>
/// marks rows that toggle a subsplit section when clicked. <see cref="Height"/> overrides the font-based height.
/// <see cref="IconSize"/> &gt; 0 reserves space for an icon at the left; <see cref="Icon"/> is the image file to draw there.
/// </summary>
public sealed record LayoutRow(IReadOnlyList<LayoutCell> Cells, LayoutColor? Highlight = null, double SeparatorThickness = 0, double Indent = 0, int? Section = null,
    double? Height = null, LayoutColor? Highlight2 = null, string? Icon = null, double IconSize = 0)
{
    /// <summary>A pace graph drawn across the whole row (the row has no cells; its height is the graph's).</summary>
    public LayoutGraph? Graph { get; init; }
    /// <summary>A Detailed Timer: its seven cells are placed in two parts of the row (see <see cref="LayoutDetailedTimer"/>).</summary>
    public LayoutDetailedTimer? Detailed { get; init; }
    /// <summary>The row's own background under the highlight (alternating split rows, subsplit rows), with <see cref="Fill2"/> for a gradient.</summary>
    public LayoutColor? Fill { get; init; }
    public LayoutColor? Fill2 { get; init; }
}

/// <summary><see cref="Fill"/>: the component takes the remaining height (auto-fill split lists); its rows start at the top.</summary>
public sealed record EvaluatedComponent(LayoutComponent Component, IReadOnlyList<LayoutRow> Rows, Background? Background, double Padding, bool Fill = false)
{
    // Resolved styling (the component's setting, else the layout's), so every renderer draws the same thing.
    public LayoutColor? Shadow { get; init; }
    public LayoutColor? Outline { get; init; }
    public double Opacity { get; init; } = 1;
    public LayoutColor? Border { get; init; }
    public double BorderThickness { get; init; }
    public double MinHeight { get; init; }
    public VerticalAlign VerticalAlign { get; init; }
}

/// <summary>
/// How a Detailed Timer row places its cells, which are always, in order: split name, timer, first comparison label,
/// its time, second label, its time, segment timer. The upper part (<see cref="TopHeight"/>) has the name at the left
/// and the timer at the right; below, the comparison lines (heights <see cref="Line1Height"/> and
/// <see cref="Line2Height"/>; 0 = hidden) have the label at the left and the time after the widest label, and the
/// segment timer is at the right across both lines.
/// </summary>
public sealed record LayoutDetailedTimer(double TopHeight, double Line1Height, double Line2Height)
{
    /// <summary>Space between the widest label and the times (LiveSplit: 10 px).</summary>
    public const double LabelGap = 10;
    public double BottomHeight => Line1Height + Line2Height;
}

/// <summary>Row and component heights shared by every renderer (native and browser), so sizing is identical.</summary>
public static class LayoutMetrics
{
    public const double LineHeight = 1.3;
    /// <summary>A row of a two-row information component: this share of its font's line spacing (LiveSplit 1.8: 0.9).</summary>
    public const double TwoRowLine = 0.9;

    /// <summary>
    /// The line spacing of a font in ems as LiveSplit measures it (GDI+ MeasureString height): Segoe UI 1.33, others
    /// about 1.2. Used where LiveSplit sizes by measured text (two-row information components, imported heights).
    /// </summary>
    public static double LineEm(string family) => family.Trim().Equals("Segoe UI", StringComparison.OrdinalIgnoreCase) ? 1.33 : 1.2;
    /// <summary>Space between an icon and the text after it.</summary>
    public const double IconGap = 5;

    public static double RowHeight(LayoutRow row) =>
        row.SeparatorThickness > 0 ? row.SeparatorThickness
        : row.Height ?? (row.Cells.Count == 0 ? 0 : row.Cells.Max(c => c.FontSize)) * LineHeight;

    public static double ContentHeight(EvaluatedComponent c) => Math.Max(c.Rows.Sum(RowHeight) + 2 * c.Padding, c.MinHeight);

    /// <summary>Layout space that is not a component: border, padding around and spacing between <paramref name="count"/> components.</summary>
    public static double Chrome(LayoutStyle style, int count) =>
        2 * (Clean(style.BorderThickness) + Clean(style.LayoutPadding)) + Clean(style.ComponentSpacing) * Math.Max(0, count - 1);

    /// <summary>LiveSplit's text outline width for a font size (pen width, centred on the glyph edge).</summary>
    public static double OutlineWidth(double fontSize) => 2.1 + fontSize * 0.055;

    /// <summary>Widths of the components of a horizontal layout: own widths, the rest shared equally.</summary>
    public static double[] Widths(IReadOnlyList<EvaluatedComponent> components, double total)
    {
        var own = components.Select(c => Clean(c.Component.HorizontalWidth)).ToArray();
        int shared = own.Count(w => w <= 0);
        double rest = Math.Max(0, total - own.Sum());
        return [.. own.Select(w => w > 0 ? w : shared > 0 ? rest / shared : 0)];
    }

    /// <summary>A size setting: negative, NaN or infinite values count as 0, and at most 1000 px.</summary>
    public static double Clean(double v) => double.IsFinite(v) ? Math.Clamp(v, 0, 1000) : 0;

    /// <summary>The height of one row of an auto-fill split list (for minimum window sizes).</summary>
    public static double FillRowHeight(LayoutComponent c, LayoutStyle style)
    {
        var list = c as ISplitList;
        double rows = list is { TwoRows: true } ? 2 : 1;
        if (list is { RowHeight: > 0 }) return rows * list.RowHeight;
        double size = c.Font is { Size: > 0 } f ? f.Size : c.FontSize > 0 ? c.FontSize : style.FontSize;
        return rows * size * LineHeight;
    }

    /// <summary>Heights per component for a vertical layout: fill components share the space left by the others.</summary>
    public static double[] Heights(IReadOnlyList<EvaluatedComponent> components, double? available)
    {
        var heights = components.Select(ContentHeight).ToArray();
        int fills = components.Count(c => c.Fill);
        if (available is not { } total || fills == 0) return heights;
        double share = Math.Max(0, total - heights.Where((_, i) => !components[i].Fill).Sum()) / fills;
        for (int i = 0; i < heights.Length; i++)
            if (components[i].Fill) heights[i] = Math.Max(heights[i], share);
        return heights;
    }
}

/// <summary>
/// Turns a <see cref="LayoutDocument"/> and a <see cref="TimerDisplayState"/> into rows of styled text. This is all
/// the timing-dependent logic a renderer needs (formatting, colours, fonts, split window, live extrapolation from the
/// timing basis); renderers only draw rows. Pure and deterministic for a given <paramref name="nowMonotonicMs"/>.
/// </summary>
public static partial class LayoutEvaluator
{
    /// <param name="toggledSections">Subsplit sections the user toggled (expanded ↔ collapsed relative to the automatic state).</param>
    /// <param name="icons">Game and segment icon files (null = no icons).</param>
    public static IReadOnlyList<EvaluatedComponent> Evaluate(LayoutDocument layout, TimerDisplayState state, double nowMonotonicMs,
        AutosplitterInfo? autosplitter = null, IReadOnlySet<int>? toggledSections = null, string? manualGameTimeInput = null,
        double? availableHeight = null, LayoutIcons? icons = null, IReadOnlyList<int>? counters = null, bool globalHotkeys = false)
    {
        var input = new Input(autosplitter, toggledSections, manualGameTimeInput, icons, counters, globalHotkeys);
        var result = EvaluateWith(layout, state, nowMonotonicMs, input, null);
        if (availableHeight is not { } available || layout.Direction != LayoutDirection.Vertical || !result.Any(r => r.Fill)) return result;

        // Responsive split lists: give auto-fill components the height the others leave, and show as many rows as
        // fit (the window around the current split keeps it visible). If everything fits, the rest stays empty.
        // Only the auto-fill components change with the number of rows shown, and components are evaluated
        // independently, so the search evaluates just the one being sized and the result keeps the other components
        // from the first evaluation (before Stage G.3, every step evaluated the whole layout: up to ~8 times a frame).
        bool shortcut = !FullEvaluationForVerification;
        var fills = result.Select((r, i) => (r, i)).Where(x => x.r.Fill).ToList();
        double share = Math.Max(0, available - LayoutMetrics.Chrome(layout.Style, result.Count) - result.Where(r => !r.Fill).Sum(LayoutMetrics.ContentHeight)) / fills.Count;
        var visible = new Dictionary<LayoutComponent, int>();
        foreach (var (fill, _) in fills)
        {
            // With AutoFill the height alone decides; the configured count only applies to fixed mode.
            int max = Math.Max(1, state.Segments.Count * 2 + 2); // upper bound on rows (segments + headings + separators)
            int lo = 1, hi = max;
            double Height(int n)
            {
                visible[fill.Component] = n;
                return LayoutMetrics.ContentHeight(EvaluateWith(layout, state, nowMonotonicMs, input, visible, shortcut ? fill.Component : null)
                    .First(r => r.Component == fill.Component));
            }
            if (Height(hi) > share)
            {
                while (lo < hi)
                {
                    int mid = (lo + hi + 1) / 2;
                    if (Height(mid) <= share) lo = mid; else hi = mid - 1;
                }
                hi = lo;
            }
            visible[fill.Component] = hi;
        }
        if (!shortcut) return EvaluateWith(layout, state, nowMonotonicMs, input, visible);
        var final = result.ToArray();
        foreach (var (fill, i) in fills) final[i] = EvaluateWith(layout, state, nowMonotonicMs, input, visible, fill.Component)[0];
        return final;
    }

    /// <summary>
    /// For tests on the calling thread: evaluate auto-fill layouts the way it was done before Stage G.3 (the whole layout
    /// at every step), to check that the shortcut gives the same result.
    /// </summary>
    [ThreadStatic] public static bool FullEvaluationForVerification;

    /// <param name="Counters">Current values of the layout's Counter components, in layout order (null = initial values).</param>
    private sealed record Input(AutosplitterInfo? Autosplitter, IReadOnlySet<int>? Toggled, string? ManualInput, LayoutIcons? Icons, IReadOnlyList<int>? Counters, bool GlobalHotkeys = false);

    private static IReadOnlyList<EvaluatedComponent> EvaluateWith(LayoutDocument layout, TimerDisplayState state, double nowMonotonicMs,
        Input input, IReadOnlyDictionary<LayoutComponent, int>? visibleOverride, LayoutComponent? only = null)
    {
        int Visible(LayoutComponent c, int configured) => visibleOverride is not null && visibleOverride.TryGetValue(c, out int n) ? n : configured;
        var style = layout.Style;
        var text = LayoutColor.Parse(style.TextColor, new(255, 255, 255, 255));
        var ctx = new Context(layout, state, nowMonotonicMs, input.Autosplitter, text, input.Icons);
        string? manual = input.ManualInput;
        var result = new List<EvaluatedComponent>(layout.Components.Count);
        foreach (var component in layout.Components)
        {
            if (!component.Enabled || (only is not null && !ReferenceEquals(component, only))) continue;
            var rows = component switch
            {
                TitleComponent c => Title(c, ctx),
                SplitsComponent c => Splits(c, ctx, Visible(c, c.VisibleSplits)),
                SubsplitsComponent c => SubsplitRows(c, ctx, input.Toggled ?? new HashSet<int>(), Visible(c, c.VisibleSplits)),
                TimerComponent c => Timer(c, ctx),
                PreviousSegmentComponent c => PreviousSegment(c, ctx),
                SumOfBestComponent c => [Pair(c, ctx, c.Label, TimeFormat.Split(state.SumOfBestMs, 2), ctx.Text(c))],
                TextComponent c => TextRows(c, ctx),
                SeparatorComponent c => [new LayoutRow([], LayoutColor.Parse(c.Color, new(64, 255, 255, 255)), Math.Max(0.5, c.Thickness))],
                AutosplitterStatusComponent c => AutosplitterRows(c, ctx),
                DeltaComponent c => DeltaRows(c, ctx),
                ComparisonTimeComponent c => ComparisonTimeRows(c, ctx),
                GraphComponent c => GraphRows(c, ctx, layout.Direction == LayoutDirection.Vertical
                    ? layout.Width : layout.Width / Math.Max(1, layout.Components.Count(x => x.Enabled))),
                PossibleTimeSaveComponent c => PossibleTimeSaveRows(c, ctx),
                RunPredictionComponent c => RunPredictionRows(c, ctx),
                TotalPlaytimeComponent c => TotalPlaytimeRows(c, ctx),
                CurrentComparisonComponent c => [TextPair(c, ctx, c.Label, state.Comparison)],
                CurrentTimingMethodComponent c => [TextPair(c, ctx, c.Label, ctx.GameTime ? "Game Time" : "Real Time")],
                BlankSpaceComponent c => [new LayoutRow([], Height: Math.Max(0, c.Height))],
                DetailedTimerComponent c => DetailedTimerRows(c, ctx),
                HotkeyIndicatorComponent c => [new LayoutRow([], LayoutColor.Parse(input.GlobalHotkeys ? c.OnColor : c.OffColor, new(255, 255, 255, 255)), Math.Max(1, c.Height))],
                PbChanceComponent c => [Pair(c, ctx, c.Label, PbChanceText(state.PbChance), ctx.Text(c))],
                CounterComponent c => [TextPair(c, ctx, c.Label, CounterValue(layout, c, input.Counters).ToString(System.Globalization.CultureInfo.InvariantCulture))],
                ManualGameTimeComponent c => [Pair(c, ctx, c.Label, string.IsNullOrEmpty(manual) ? "type a time, Enter" : manual + "_",
                    string.IsNullOrEmpty(manual) ? ctx.NotRunning : ctx.Text(c))],
                UnsupportedComponent c => c.ShowPlaceholder
                    ? [new LayoutRow([ctx.TextCell(c, $"[{c.OriginalPath} is not supported]", ctx.NotRunning, TextAlign.Center, 0.8) with { Role = CellRole.Small }])]
                    : [],
                _ => [],
            };
            // LiveSplit draws information components in two rows when asked, and always in a horizontal layout.
            if (component is LabelValueComponent labelValue && (labelValue.TwoRows || layout.Direction == LayoutDirection.Horizontal))
                rows = LabelValueRows(rows, labelValue);
            bool fill = component is SplitsComponent { AutoFill: true } or SubsplitsComponent { AutoFill: true };
            if (rows.Count > 0 || fill) result.Add(Styled(new EvaluatedComponent(component, rows, ResolvedBackground(component, ctx), component.Padding, fill), ctx));
        }
        return result;
    }

    /// <summary>The component's text effects, opacity, border and sizing, resolved against the layout style.</summary>
    private static EvaluatedComponent Styled(EvaluatedComponent e, Context ctx)
    {
        var c = e.Component;
        var style = ctx.Layout.Style;
        static LayoutColor? Visible(LayoutColor color) => color.A > 0 ? color : null;
        var shadow = c.ShadowColor.Length > 0 ? Visible(LayoutColor.Parse(c.ShadowColor, default))
            : style.DropShadows ? Visible(LayoutColor.Parse(style.ShadowColor, new(128, 0, 0, 0))) : null;
        var outline = Visible(LayoutColor.Parse(c.OutlineColor.Length > 0 ? c.OutlineColor : style.TextOutlineColor, default));
        var border = c.BorderColor.Length > 0 && c.BorderThickness > 0 ? Visible(LayoutColor.Parse(c.BorderColor, default)) : null;
        return e with
        {
            Shadow = shadow, Outline = outline, Border = border, BorderThickness = border is null ? 0 : LayoutMetrics.Clean(c.BorderThickness),
            Opacity = double.IsFinite(c.Opacity) ? Math.Clamp(c.Opacity, 0.1, 1) : 1,
            MinHeight = LayoutMetrics.Clean(c.MinHeight), VerticalAlign = c.VerticalAlign,
        };
    }

    /// <summary>
    /// The background to draw: LiveSplit's delta-coloured timer backgrounds become concrete colours (the timer colour
    /// with half the saturation and a quarter of the value; plain: 7/12 of its alpha, gradients: 1/6 to full), alternating
    /// split rows are drawn per row (none for the component), other kinds as they are.
    /// </summary>
    private static Background? ResolvedBackground(LayoutComponent c, Context ctx)
    {
        var bg = c.Background;
        if (bg is null) return null;
        if (bg.Kind == BackgroundKind.Alternating) return c is ISplitList ? null : bg;
        if (bg.Kind is not (BackgroundKind.PlainDelta or BackgroundKind.VerticalDelta or BackgroundKind.HorizontalDelta)) return bg;
        var kind = bg.Kind switch { BackgroundKind.VerticalDelta => BackgroundKind.VerticalGradient, BackgroundKind.HorizontalDelta => BackgroundKind.HorizontalGradient, _ => BackgroundKind.Solid };
        TimerSource? source = c switch { TimerComponent t => t.Source, DetailedTimerComponent d => d.Source, _ => null };
        if (source is null) return new Background { Kind = kind, Color1 = bg.Color1, Color2 = bg.Color2 };
        bool game = source switch { TimerSource.RealTime => false, TimerSource.GameTime => true, _ => ctx.GameTime };
        var tc = TimerColor(ctx, game, ctx.Time(game));
        var (hue, saturation, value) = tc.ToHsv();
        var dark = LayoutColor.FromHsv(hue, saturation * 0.5, value * 0.25);
        return kind == BackgroundKind.Solid
            ? new Background { Kind = kind, Color1 = (dark with { A = (byte)(tc.A * 7 / 12) }).ToString(), Color2 = "" }
            : new Background { Kind = kind, Color1 = (dark with { A = (byte)(tc.A / 6) }).ToString(), Color2 = (dark with { A = tc.A }).ToString() };
    }

    /// <summary>LiveSplit's alternating split row background (Color1 on even rows, Color2 on odd ones; the label row shifts them).</summary>
    private static LayoutColor? AlternatingFill(LayoutComponent c, int segment, bool labels)
    {
        if (c.Background is not { Kind: BackgroundKind.Alternating } bg) return null;
        var color = (segment % 2) + (labels ? 1 : 0) == 1 ? LayoutColor.Parse(bg.Color2, default) : LayoutColor.Parse(bg.Color1, default);
        return color.A > 0 ? color : null;
    }

    private sealed class Context(LayoutDocument layout, TimerDisplayState state, double now, AutosplitterInfo? asl, LayoutColor text, LayoutIcons? icons)
    {
        public LayoutDocument Layout => layout;
        public TimerDisplayState State => state;
        public AutosplitterInfo? Asl => asl;
        public LayoutIcons? Icons => icons;
        public double Now => now;
        public LayoutColor Default => text;
        public bool GameTime => state.TimingMethod == nameof(TimingMethod.GameTime);
        public LayoutColor Ahead => LayoutColor.Parse(layout.Style.AheadColor, text);
        public LayoutColor AheadLosing => LayoutColor.Parse(layout.Style.AheadLosingColor, Ahead);
        public LayoutColor BehindGaining => LayoutColor.Parse(layout.Style.BehindGainingColor, Behind);
        public LayoutColor Behind => LayoutColor.Parse(layout.Style.BehindColor, text);
        public LayoutColor Gold => LayoutColor.Parse(layout.Style.GoldColor, text);
        public LayoutColor Paused => LayoutColor.Parse(layout.Style.PausedColor, text);
        public LayoutColor NotRunning => LayoutColor.Parse(layout.Style.NotRunningColor, text);
        public LayoutColor Text(LayoutComponent c) => c.TextColor.Length > 0 ? LayoutColor.Parse(c.TextColor, text) : text;
        /// <summary>The value colour of label/value components (its own, else the text colour).</summary>
        public LayoutColor Value(LayoutComponent c) => c.ValueColor.Length > 0 ? LayoutColor.Parse(c.ValueColor, Text(c)) : Text(c);
        public bool Active => state.Phase is "Running" or "Paused";

        /// <summary>The component's text font size: its own font, its size override, or the layout's.</summary>
        public double FontSize(LayoutComponent c) => c.Font is { Size: > 0 } f ? f.Size : c.FontSize > 0 ? c.FontSize : layout.Style.FontSize;

        private (string Family, bool Bold, bool Italic) TextFace(LayoutComponent c) =>
            c.Font is { } f ? (f.Family.Length > 0 ? f.Family : layout.Style.FontFamily, f.Bold, f.Italic) : (layout.Style.FontFamily, layout.Style.FontBold, layout.Style.FontItalic);

        /// <summary>A cell in the component's text font (names, labels).</summary>
        public LayoutCell TextCell(LayoutComponent c, string value, LayoutColor color, TextAlign align, double scale = 1, bool bold = false, double? size = null)
        {
            var (family, b, i) = TextFace(c);
            return new LayoutCell(value, color, align, size ?? FontSize(c) * scale, bold || b) { Family = family, Italic = i };
        }

        /// <summary>The times font size for a component: an own size wins, else the layout's times font size or text size.</summary>
        public double TimesSize(LayoutComponent c) =>
            c.TimesFont is { Size: > 0 } own ? own.Size
            : c.Font is { Size: > 0 } || c.FontSize > 0 ? FontSize(c) : layout.Style.TimesFont.Size > 0 ? layout.Style.TimesFont.Size : layout.Style.FontSize;

        /// <summary>A cell in the layout's times font (split times, deltas, values).</summary>
        public LayoutCell TimeCell(LayoutComponent c, string value, LayoutColor color, double? size = null)
        {
            var t = c.TimesFont ?? layout.Style.TimesFont;
            string family = t.Family.Length > 0 ? t.Family : c.TimesFont is not null && layout.Style.TimesFont.Family.Length > 0 ? layout.Style.TimesFont.Family : TextFace(c).Family;
            return new LayoutCell(value, color, TextAlign.Right, size ?? TimesSize(c), t.Bold) { Family = family, Italic = t.Italic };
        }

        /// <summary>A timer cell in the component's own timer font (LiveSplit 1.8 font override), else the layout's timer font.</summary>
        public LayoutCell TimerCell(FontSpec? own, string value, LayoutColor color, double size, TextAlign align)
        {
            var t = own ?? layout.Style.TimerFont;
            string family = t.Family.Length > 0 ? t.Family : layout.Style.TimerFont.Family.Length > 0 ? layout.Style.TimerFont.Family : layout.Style.FontFamily;
            return new LayoutCell(value, color, align, size, t.Bold, CellRole.Timer) { Family = family, Italic = t.Italic };
        }

        /// <summary>Current time extrapolated from the timing basis.</summary>
        public double? Time(bool game)
        {
            var b = state.Basis;
            double elapsed = Math.Max(0, now - b.MonotonicMs);
            return game ? b.GameMs + (b.GameRunning ? elapsed : 0) : b.RealMs + (b.RealRunning ? elapsed : 0);
        }

        public double? Split(SegmentDisplay s) => GameTime ? s.SplitGameMs : s.SplitRealMs;

        public bool Done(int i) => i < state.CurrentSplitIndex || state.Phase == "Ended";

        /// <summary>LiveSplit's GetLastDelta: the delta of the last finished split at or before <paramref name="i"/>.</summary>
        public double? LastDelta(int i)
        {
            for (int k = Math.Min(i, state.Segments.Count - 1); k >= 0; k--)
                if (Done(k) && state.Segments[k].DeltaMs is { } d) return d;
            return null;
        }

        /// <summary>
        /// LiveSplit's GetSplitColor: ahead (gaining or losing compared with the previous split's delta), behind (gaining
        /// or losing), and the best segment colour (or rainbow) for golds.
        /// </summary>
        public (LayoutColor Color, bool Rainbow) SplitColor(int i, double delta, bool segmentDeltas, bool bestSegments)
        {
            if (bestSegments && layout.Style.ShowBestSegments && i >= 0 && i < state.Segments.Count && state.Segments[i].Gold)
                return BestSegment();
            double? last = segmentDeltas && i > 0 ? LastDelta(i - 1) : null;
            if (delta <= 0) return (last is { } l && delta > l ? AheadLosing : Ahead, false);
            return (last is { } m && delta < m ? BehindGaining : Behind, false);
        }

        /// <summary>The best segment colour, or LiveSplit's rainbow: hue steps 10° every 100 ms, mixed 2:1 with white.</summary>
        public (LayoutColor Color, bool Rainbow) BestSegment()
        {
            if (!layout.Style.UseRainbowColor) return (Gold, false);
            double wall = state.Basis.WallClockUnixMs + (now - state.Basis.MonotonicMs);
            return (LayoutColor.Rainbow(wall), true);
        }
    }

    private static LayoutCell Colored(LayoutCell cell, (LayoutColor Color, bool Rainbow) c) => cell with { Color = c.Color, Rainbow = c.Rainbow };

    /// <summary>A label/value row; a value in the plain text colour takes the component's value colour.</summary>
    private static LayoutRow Pair(LayoutComponent c, Context ctx, string left, string right, LayoutColor rightColor) =>
        new([ctx.TextCell(c, left, ctx.Text(c), TextAlign.Left), ctx.TimeCell(c, right, rightColor == ctx.Text(c) ? ctx.Value(c) : rightColor)]);

    /// <summary>
    /// LiveSplit's Display2Rows for label/value components: each label/value row becomes a label row and a value row,
    /// with their own alignments. Rows that are not a label and a value (a lone text, an error line) stay as they are.
    /// </summary>
    private static List<LayoutRow> LabelValueRows(List<LayoutRow> rows, LabelValueComponent c)
    {
        var result = new List<LayoutRow>(rows.Count * 2);
        foreach (var row in rows)
        {
            if (row.Cells.Count != 2 || row.Graph is not null || row.Detailed is not null) { result.Add(row); continue; }
            // LiveSplit's two-row height: 0.9 × (label line + value line), no extra spacing.
            result.Add(row with { Cells = [row.Cells[0] with { Align = c.LabelAlign }], Height = row.Height / 2 ?? LayoutMetrics.TwoRowLine * LayoutMetrics.LineEm(row.Cells[0].Family) * row.Cells[0].FontSize });
            result.Add(row with { Cells = [row.Cells[1] with { Align = c.ValueAlign }], Height = row.Height / 2 ?? LayoutMetrics.TwoRowLine * LayoutMetrics.LineEm(row.Cells[1].Family) * row.Cells[1].FontSize });
        }
        return result;
    }

    /// <summary>The value of a Counter: its entry in <paramref name="values"/> (by position among the layout's counters), else its initial value.</summary>
    public static int CounterValue(LayoutDocument layout, CounterComponent c, IReadOnlyList<int>? values)
    {
        int k = layout.Components.OfType<CounterComponent>().TakeWhile(x => !ReferenceEquals(x, c)).Count();
        return values is not null && k < values.Count ? values[k] : c.InitialValue;
    }

    /// <summary>livesplit-core's PB Chance text: per mille, rounded, shown with one decimal ("42.5%").</summary>
    public static string PbChanceText(double chance)
    {
        int permille = (int)(Math.Clamp(chance, 0, 1) * 1000 + 0.5);
        return $"{permille / 10}.{permille % 10}%";
    }

    /// <summary>A label and a text value (LiveSplit's InfoTextComponent), both in the text font.</summary>
    private static LayoutRow TextPair(LayoutComponent c, Context ctx, string left, string right) =>
        new([ctx.TextCell(c, left, ctx.Text(c), TextAlign.Left), ctx.TextCell(c, right, ctx.Value(c), TextAlign.Right)]);

    /// <summary>LiveSplit's extended category name: "Any% (variable values, platform, region)".</summary>
    public static string ExtendedCategory(RunDisplay run, bool variables, bool platform, bool region)
    {
        var extra = new List<string>();
        if (variables) extra.AddRange((run.Variables ?? []).Select(v => v[(v.IndexOf('=') + 1)..]));
        if (platform && run.Platform.Length > 0) extra.Add(run.Platform);
        if (region && run.Region.Length > 0) extra.Add(run.Region);
        extra = extra.Where(x => x.Length > 0 && !run.Category.Contains(x, StringComparison.OrdinalIgnoreCase)).Distinct().ToList();
        return extra.Count == 0 ? run.Category : $"{run.Category} ({string.Join(", ", extra)})";
    }

    /// <summary>
    /// LiveSplit's Title: game and category on one line or two, the game icon at the left, and the attempt count (or
    /// finished/attempts) at the bottom right.
    /// </summary>
    private static List<LayoutRow> Title(TitleComponent c, Context ctx)
    {
        var run = ctx.State.Run;
        string game = c.ShowGame ? run.Game : "";
        string category = c.ShowCategory ? ExtendedCategory(run, c.ShowVariables, c.ShowPlatform, c.ShowRegion) : "";
        int finished = run.FinishedRuns + (ctx.State.Phase == "Ended" ? 1 : 0);
        string count = c.ShowAttemptCount && c.ShowFinishedRunsCount ? $"{finished}/{run.AttemptCount}"
            : c.ShowAttemptCount ? run.AttemptCount.ToString() : c.ShowFinishedRunsCount ? finished.ToString() : "";
        string? icon = c.ShowGameIcon ? ctx.Icons?.Game : null;
        var align = c.Alignment == TitleAlignment.Center || (c.Alignment == TitleAlignment.Auto && icon is null) ? TextAlign.Center : TextAlign.Left;
        double size = ctx.FontSize(c);
        var color = ctx.Text(c);
        LayoutCell Count() => ctx.TextCell(c, count, color, TextAlign.Right, 0.85);
        var lines = c.SingleLine || game.Length == 0 || category.Length == 0
            ? new List<string> { string.Join(" - ", new[] { game, category }.Where(x => x.Length > 0)) }
            : [game, category];
        if (lines[0].Length == 0) lines[0] = "LinuXSplit";
        // LiveSplit's title is 1.7 text lines high; two lines share that height.
        double rowHeight = lines.Count == 2 ? size * 1.15 : size * LayoutMetrics.LineHeight;
        double iconSize = icon is null ? 0 : Math.Max(8, rowHeight * lines.Count - 4);
        var rows = new List<LayoutRow>();
        for (int i = 0; i < lines.Count; i++)
        {
            var cells = new List<LayoutCell> { ctx.TextCell(c, lines[i], color, align, bold: true) };
            if (i == lines.Count - 1 && count.Length > 0) cells.Add(Count());
            rows.Add(new LayoutRow(cells, Height: lines.Count == 2 ? rowHeight : null,
                Icon: i == 0 ? icon : null, IconSize: i == 0 ? iconSize : 0, Indent: i > 0 && icon is not null ? iconSize + LayoutMetrics.IconGap : 0));
        }
        return rows;
    }

/// <summary>Which split indices are visible (LiveSplit-like window around the current split).</summary>
    public static IReadOnlyList<int> SplitWindow(int count, int current, int visible, int upcoming, bool alwaysShowLast)
    {
        if (count == 0 || visible <= 0) return [];
        visible = Math.Min(visible, count);
        int focus = Math.Clamp(current < 0 ? 0 : current, 0, count - 1);
        // The current row always wins: the last split is only pinned when at least two rows fit and it is not the
        // current one, and upcoming rows never push the current row out of a small window.
        bool reserveLast = alwaysShowLast && visible < count && visible >= 2 && focus != count - 1;
        int window = visible - (reserveLast ? 1 : 0);
        int maxStart = Math.Max(0, count - (reserveLast ? 1 : 0) - window);
        int up = Math.Min(Math.Max(0, upcoming), window - 1);
        int start = Math.Clamp(focus + up - window + 1, 0, maxStart);
        start = Math.Clamp(start, Math.Max(0, focus - window + 1), Math.Min(focus, maxStart));
        var indices = Enumerable.Range(start, window).ToList();
        if (reserveLast && !indices.Contains(count - 1)) indices.Add(count - 1);
        return indices;
    }

    /// <summary>Icon space for a split list: reserved for every row when any segment has an icon (like LiveSplit).</summary>
    private static double IconSpace(Context ctx, bool show, double size) => show && ctx.Icons is { AnySegment: true } && size > 0 ? size : 0;

    private static List<LayoutRow> Splits(SplitsComponent c, Context ctx, int visibleSplits)
    {
        var state = ctx.State;
        var segments = state.Segments;
        var current = LayoutColor.Parse(c.CurrentSplitColor, new(255, 51, 115, 244));
        LayoutColor? current2 = c.CurrentSplitColor2.Length > 0 ? LayoutColor.Parse(c.CurrentSplitColor2, current) : null;
        double iconSize = IconSpace(ctx, c.ShowIcons, c.IconSize);
        double? height = c.RowHeight > 0 ? c.RowHeight : null;
        var rows = new List<LayoutRow>();
        if (c.ShowColumnLabels) rows.Add(ColumnLabels(c, ctx, height, iconSize));
        foreach (int i in SplitWindow(segments.Count, state.CurrentSplitIndex, visibleSplits, c.UpcomingSplits, c.AlwaysShowLastSplit))
        {
            bool isCurrent = i == state.CurrentSplitIndex && ctx.Active;
            var name = ctx.TextCell(c, c.CleanSubsplitNames ? Subsplits.DisplayName(segments[i].Name) : segments[i].Name, ctx.Text(c), TextAlign.Left);
            string? icon = iconSize > 0 ? ctx.Icons!.Segment(i) : null;
            var row = new LayoutRow([name, .. SplitCells(c, ctx, i, ctx.Text(c))], isCurrent ? current : null, Height: height, Highlight2: isCurrent ? current2 : null,
                Icon: icon, IconSize: iconSize) { Fill = AlternatingFill(c, i, c.ShowColumnLabels) };
            if (c.TwoRows) rows.AddRange(TwoRows(row, ctx, c)); else rows.Add(row);
        }
        return rows;
    }

    /// <summary>Delta/segment/time cells for segment <paramref name="i"/> (shared by split rows and collapsed sections).</summary>
    private static List<LayoutCell> TimeCells(LayoutComponent c, Context ctx, int i, bool showDelta, bool showSegment, LayoutColor text, double? size = null)
    {
        var cells = TimeCellsInOrder(c, ctx, i, showDelta, showSegment, text, size);
        if (showDelta && c is ISplitList { DeltaRightmost: true })
        {
            var delta = cells[0];
            cells.RemoveAt(0);
            cells.Add(delta); // right-aligned cells are placed from the right: the last cell is the rightmost
        }
        return cells;
    }

    /// <summary>A label row for a split list's columns, aligned with the time columns.</summary>
    private static LayoutRow LabelRow(LayoutComponent c, Context ctx, bool showDelta, bool showSegment, double? height, double iconSize)
    {
        var labels = new List<string>();
        if (showDelta) labels.Add("+/-");
        if (showSegment) labels.Add("Segment");
        labels.Add("Time");
        if (showDelta && c is ISplitList { DeltaRightmost: true }) { labels.RemoveAt(0); labels.Add("+/-"); }
        return new LayoutRow([ctx.TextCell(c, "", ctx.Text(c), TextAlign.Left), .. labels.Select(l => ctx.TextCell(c, l, ctx.Text(c), TextAlign.Right, size: ctx.TimesSize(c)))],
            Height: height, IconSize: iconSize);
    }

    private static List<LayoutCell> TimeCellsInOrder(LayoutComponent c, Context ctx, int i, bool showDelta, bool showSegment, LayoutColor text, double? size)
    {
        var state = ctx.State;
        var s = state.Segments[i];
        bool done = ctx.Done(i);
        bool isCurrent = i == state.CurrentSplitIndex && ctx.Active;
        var cells = new List<LayoutCell>();
        // Split list display settings (shared by Splits and Subsplits).
        var (splitDecimals, deltaDecimals, drop, segmentDecimals) = c is ISplitList sp
            ? (Math.Clamp(sp.SplitTimeDecimals, 0, 3), Math.Clamp(sp.DeltaDecimals, 0, 3), sp.DeltaDropDecimals, Math.Clamp(sp.SegmentTimeDecimals, 0, 3))
            : (0, 1, false, 1);
        var timesText = c is ISplitList own && (done ? own.BeforeTimesColor : isCurrent ? own.CurrentTimesColor : own.AfterTimesColor) is { Length: > 0 } tc
            ? LayoutColor.Parse(tc, text) : text;
        if (showDelta)
        {
            var cell = ctx.TimeCell(c, "", text, size);
            if (done && s.DeltaMs is { } d) cell = Colored(cell with { Text = TimeFormat.Delta(d, deltaDecimals, drop) }, ctx.SplitColor(i, d, true, true));
            else if (isCurrent && s.ComparisonMs is { } cmp && ctx.Time(ctx.GameTime) is { } now && now > cmp)
                cell = Colored(cell with { Text = TimeFormat.Delta(now - cmp, deltaDecimals, drop) }, ctx.SplitColor(i, now - cmp, true, false)); // live delta once behind
            cells.Add(cell);
        }
        if (showSegment) cells.Add(ctx.TimeCell(c, done ? TimeFormat.Split(s.SegmentMs, segmentDecimals) : "", timesText, size));
        cells.Add(ctx.TimeCell(c, TimeFormat.Split(done ? ctx.Split(s) : s.ComparisonMs, splitDecimals), timesText, size));
        return cells;
    }

    /// <summary>
    /// LiveSplit Classic's Subsplits view. The active section (containing the current split, or the last one once
    /// finished) is expanded: an optional heading, then its subsplits indented. Other sections are collapsed to one row
    /// with the section's final split time. Manual toggles flip a section. The heading shows, like LiveSplit, the
    /// section's delta once it is finished (else its comparison time), and optionally a live section timer.
    /// </summary>
    private static List<LayoutRow> SubsplitRows(SubsplitsComponent c, Context ctx, IReadOnlySet<int> toggled, int visibleRows)
    {
        var state = ctx.State;
        var names = state.Segments.Select(x => x.Name).ToList();
        var sections = Subsplits.Parse(names);
        if (sections.Count == 0) return [];
        int current = state.Phase == "Ended" ? names.Count - 1 : state.CurrentSplitIndex;
        bool active = ctx.Active;
        // Before a run the first section is active (expanded, nothing highlighted).
        var activeSection = sections.FirstOrDefault(x => x.Contains(Math.Max(0, current)));
        double size = ctx.FontSize(c);
        double headerSize = c.HeaderFontSize > 0 ? c.HeaderFontSize : size;
        var text = ctx.Text(c);
        var subText = c.SubsplitTextColor.Length > 0 ? LayoutColor.Parse(c.SubsplitTextColor, text) : text;
        var headerText = c.HeaderTextColor.Length > 0 ? LayoutColor.Parse(c.HeaderTextColor, text) : text;
        var headerTimes = c.HeaderTimesColor.Length > 0 ? LayoutColor.Parse(c.HeaderTimesColor, text) : headerText;
        var highlight = LayoutColor.Parse(c.CurrentSplitColor, new(255, 51, 115, 244));
        LayoutColor? highlight2 = c.CurrentSplitColor2.Length > 0 ? LayoutColor.Parse(c.CurrentSplitColor2, highlight) : null;
        var headerColor = LayoutColor.Parse(c.HeaderColor, new(64, 255, 255, 255));
        LayoutColor? headerColor2 = c.HeaderColor2.Length > 0 ? LayoutColor.Parse(c.HeaderColor2, headerColor) : null;
        double iconSize = IconSpace(ctx, c.ShowIcons || c.ShowSectionIcon, c.IconSize);
        double? height = c.RowHeight > 0 ? c.RowHeight : null;
        double headerTimesSize = c.HeaderFontSize > 0 ? c.HeaderFontSize : ctx.TimesSize(c);
        string? Icon(int segment, bool sectionIcon) =>
            iconSize > 0 && (sectionIcon ? c.ShowSectionIcon : c.ShowIcons) ? ctx.Icons!.Segment(segment) : null;
        // Row backgrounds: subsplit rows in the subsplit colour (LiveSplit's OverrideSubsplitColor), else alternating rows.
        LayoutColor? subFill = c.SubsplitColor.Length > 0 && LayoutColor.Parse(c.SubsplitColor, default) is { A: > 0 } sf ? sf : null;
        LayoutColor? subFill2 = subFill is not null && c.SubsplitColor2.Length > 0 ? LayoutColor.Parse(c.SubsplitColor2, subFill.Value) : null;
        LayoutRow Row(List<LayoutCell> cells, LayoutColor? h, LayoutColor? h2, double indent, int? section, string? icon, int? segment = null, bool subsplit = false) =>
            new(cells, h, Indent: indent, Section: section, Height: height, Highlight2: h2, Icon: icon, IconSize: iconSize)
            {
                Fill = subsplit && subFill is not null ? subFill : segment is { } k ? AlternatingFill(c, k, c.ShowColumnLabels) : null,
                Fill2 = subsplit ? subFill2 : null,
            };

        var rows = new List<(LayoutRow Row, int Section)>();
        int focus = 0;
        foreach (var section in sections)
        {
            if (c.OnlyCurrentSection && section != (activeSection ?? sections[0])) continue;
            bool expanded = section.IsGroup && ((c.AlwaysShowSubsplits || section == activeSection) ^ toggled.Contains(section.Index));
            if (!section.IsGroup)
            {
                bool isCurrent = active && current == section.First;
                if (isCurrent || (section == activeSection)) focus = rows.Count;
                rows.Add((Row([ctx.TextCell(c, Subsplits.DisplayName(names[section.First]), text, TextAlign.Left), .. SplitCells(c, ctx, section.First, text)],
                    isCurrent ? highlight : null, isCurrent ? highlight2 : null, 0, null, Icon(section.First, false), section.First), section.Index));
                continue;
            }
            if (!expanded)
            {
                if (section == activeSection) focus = rows.Count;
                bool on = section == activeSection && active;
                // A collapsed section: custom columns show the whole section (LiveSplit's Subsplits); the legacy columns its last split's delta.
                var times = c.Columns is { Count: > 0 } ? SplitCells(c, ctx, section.Last, headerText, section.First, headerTimesSize)
                    : TimeCells(c, ctx, section.Last, c.ShowDelta && c.HeaderTimes, false, headerText, headerTimesSize);
                rows.Add((Row([ctx.TextCell(c, section.Name, headerText, TextAlign.Left, bold: c.HeaderBold, size: headerSize), .. times],
                    on ? highlight : null, on ? highlight2 : null, 0, section.Index, Icon(section.Last, true), section.Last), section.Index));
                continue;
            }
            if (c.ShowHeader)
            {
                if (section == activeSection && !active) focus = rows.Count;
                var cells = new List<LayoutCell> { ctx.TextCell(c, c.HeaderText ? section.Name : "", headerText, TextAlign.Left, bold: c.HeaderBold, size: headerSize) };
                cells.AddRange(HeaderCells(c, ctx, section, headerTimes, headerTimesSize));
                rows.Add((Row(cells, headerColor, headerColor2, 0, section.Index, Icon(section.Last, true)), section.Index));
            }
            for (int i = section.First; i <= section.Last; i++)
            {
                bool isCurrent = active && i == current;
                if (isCurrent || (section == activeSection && !active && i == section.Last)) focus = rows.Count;
                rows.Add((Row([ctx.TextCell(c, Subsplits.DisplayName(names[i]), subText, TextAlign.Left), .. SplitCells(c, ctx, i, subText)],
                    isCurrent ? highlight : null, isCurrent ? highlight2 : null, c.Indent, c.ShowHeader ? null : section.Index,
                    i == section.Last && !c.ShowIconSectionSplit ? null : Icon(i, false), i, subsplit: true), section.Index));
            }
        }

        var visible = SplitWindow(rows.Count, focus, visibleRows, c.UpcomingSplits, c.AlwaysShowLastSplit);
        var result = new List<LayoutRow>();
        if (c.ShowColumnLabels) result.Add(ColumnLabels(c, ctx, height, iconSize));
        int? lastSection = null;
        var separator = LayoutColor.Parse(c.SeparatorColor, new(48, 255, 255, 255));
        foreach (int r in visible)
        {
            if (c.SectionSeparators && lastSection is { } previous && previous != rows[r].Section)
                result.Add(new LayoutRow([], separator, 1));
            if (c.TwoRows) result.AddRange(TwoRows(rows[r].Row, ctx, c)); else result.Add(rows[r].Row);
            lastSection = rows[r].Section;
        }
        return result;
    }

    /// <summary>
    /// A section heading's time cells, as in LiveSplit's Subsplits, against the heading's own comparison and timing
    /// method (HeaderComparison, HeaderTimingMethod; "Current" follows the timer). The section timer shows the live
    /// elapsed time of the active section or a finished section's time. The heading time shows the section delta (a
    /// running section's only once it is behind), else the section's comparison time, or "-" for a finished section
    /// without a delta. Section values subtract the split before the section without searching further back, so a
    /// skipped split there leaves them empty, as in LiveSplit.
    /// </summary>
    private static List<LayoutCell> HeaderCells(SubsplitsComponent c, Context ctx, SplitSection section, LayoutColor timesColor, double size)
    {
        var state = ctx.State;
        bool game = c.HeaderTimingMethod switch { TimerSource.RealTime => false, TimerSource.GameTime => true, _ => ctx.GameTime };
        var t = new ColumnTimes(ctx, ResolveComparison(ctx, c.HeaderComparison), game);
        // LiveSplit's CurrentSplitIndex: -1 before the start, the segment count once finished.
        int current = state.Phase switch { "Ended" => state.Segments.Count, "NotRunning" => -1, _ => state.CurrentSplitIndex };
        int top = section.First, last = section.Last;
        bool finished = last < current;
        double? previousSplit = top > 0 ? t.Split(top - 1) : 0;
        double? sectionComparison = t.Cmp(last) - (top > 0 ? t.Cmp(top - 1) : 0);
        double? sectionTime = top > current ? null : finished ? t.Split(last) - previousSplit : t.Now - previousSplit;
        double? delta = sectionTime - sectionComparison;
        if (!finished && delta < 0) delta = null;
        var cells = new List<LayoutCell>();
        if (c.SectionTimer)
        {
            int decimals = Math.Clamp(c.SectionTimerDecimals, 0, 3);
            var color = finished ? timesColor : LayoutColor.Parse(c.SectionTimerColor, timesColor);
            var cell = ctx.TimeCell(c, TimeFormat.Split(sectionTime, decimals), color, size);
            if (!finished && c.SectionTimerGradient) cell = cell with { Color = color.GradientTop(), Color2 = color.GradientBottom() };
            if (!finished && sectionTime is not null && state.Phase == "Running" && previousSplit is { } offset)
                cell = cell with { Live = new LiveTime(game, decimals, offset) };
            cells.Add(cell);
        }
        if (c.HeaderTimes)
        {
            if (delta is { } d)
                cells.Add(ctx.TimeCell(c, TimeFormat.Delta(d, Math.Clamp(c.DeltaDecimals, 0, 3), c.DeltaDropDecimals), d < 0 ? ctx.Ahead : ctx.Behind, size));
            else
                cells.Add(ctx.TimeCell(c, finished ? "-" : TimeFormat.Split(sectionComparison, Math.Clamp(c.HeaderDecimals, 0, 3)), timesColor, size));
        }
        return cells;
    }

    /// <summary>LiveSplit's Timer colour: not running (or negative) / paused / finished (PB or not) / running against the comparison.</summary>
    private static LayoutColor TimerColor(Context ctx, bool game, double? time)
    {
        var state = ctx.State;
        if (state.Phase == "NotRunning" || time < 0) return ctx.NotRunning;
        if (state.Phase == "Paused") return ctx.Paused;
        if (game && state.Basis.GameTimePaused && state.Phase == "Running") return ctx.Paused;
        if (state.Phase == "Ended")
        {
            double? comparison = state.Segments.Count > 0 ? state.Segments[^1].ComparisonMs : null;
            return comparison is null || time < comparison ? LayoutColor.Parse(ctx.Layout.Style.PersonalBestColor, ctx.Ahead) : ctx.Behind;
        }
        int index = state.CurrentSplitIndex;
        double? current = index >= 0 && index < state.Segments.Count ? state.Segments[index].ComparisonMs : null;
        return current is { } cmp && time is { } t ? ctx.SplitColor(index, t - cmp, true, false).Color : ctx.Ahead;
    }

    private static List<LayoutRow> Timer(TimerComponent c, Context ctx)
    {
        var state = ctx.State;
        bool game = c.Source switch { TimerSource.GameTime => true, TimerSource.RealTime => false, _ => ctx.GameTime };
        double? time = ctx.Time(game);
        var color = TimerColor(ctx, game, time);
        if (c.OverrideColor) color = LayoutColor.Parse(c.Color, color);
        double size = c.TimerFontSize > 0 ? c.TimerFontSize : ctx.FontSize(c) * 2.5;
        int decimals = Math.Clamp(c.Decimals, 0, 3);
        var cell = ctx.TimerCell(c.TimerFont, TimeFormat.Timer(time, decimals, c.Format), color, size, c.Center ? TextAlign.Center : TextAlign.Right) with
        {
            DecimalScale = c.EffectiveDecimalsScale,
            Live = new LiveTime(game, decimals, 0, c.Format),
        };
        if (c.ShowGradient) cell = cell with { Color = color.GradientTop(), Color2 = color.GradientBottom() };
        if (c.OverrideDecimalsColor && LayoutColor.TryParse(c.DecimalsColor, out var dc))
            cell = c.ShowGradient ? cell with { DecimalColor = dc.GradientTop(), DecimalColor2 = dc.GradientBottom() } : cell with { DecimalColor = dc };
        var cells = new List<LayoutCell> { cell };
        if (c.ShowTimingMethodLabel)
            cells.Insert(0, ctx.TextCell(c, game ? "Game Time" : "Real Time", ctx.Text(c), TextAlign.Left, 0.8) with { Role = CellRole.Small });
        return [new LayoutRow(cells, Height: c.Height > 0 ? c.Height : null)];
    }

    private static List<LayoutRow> PreviousSegment(PreviousSegmentComponent c, Context ctx)
    {
        var state = ctx.State;
        int last = state.Phase == "Ended" ? state.Segments.Count - 1 : state.CurrentSplitIndex - 1;
        if (last >= 0 && state.Segments[last].DeltaMs is { } d)
        {
            double previous = 0;
            for (int i = last - 1; i >= 0; i--)
                if (state.Segments[i].DeltaMs is { } p) { previous = p; break; }
            double gained = d - previous;
            // LiveSplit: segment deltas are ahead/behind (no gaining/losing), golds use the best segment colour.
            return [new([ctx.TextCell(c, c.Label, ctx.Text(c), TextAlign.Left), Colored(ctx.TimeCell(c, TimeFormat.Delta(gained), ctx.Text(c)), ctx.SplitColor(last, gained, false, true))])];
        }
        return [Pair(c, ctx, c.Label, "-", ctx.Text(c))];
    }

    private static List<LayoutRow> DeltaRows(DeltaComponent c, Context ctx)
    {
        var state = ctx.State;
        string label = c.Label.Length > 0 ? c.Label : state.Comparison;
        int current = state.CurrentSplitIndex;
        LayoutRow Row(string value, (LayoutColor, bool) color) =>
            new([ctx.TextCell(c, label, ctx.Text(c), TextAlign.Left), Colored(ctx.TimeCell(c, value, ctx.Text(c)), color)]);
        if (ctx.Active && current >= 0 && current < state.Segments.Count &&
            state.Segments[current].ComparisonMs is { } cmp && ctx.Time(ctx.GameTime) is { } now && now > cmp)
            return [Row(TimeFormat.Delta(now - cmp), ctx.SplitColor(current, now - cmp, true, false))];
        int last = state.Phase == "Ended" ? state.Segments.Count - 1 : current - 1;
        for (int i = last; i >= 0; i--)
            if (state.Segments[i].DeltaMs is { } d)
                return [Row(TimeFormat.Delta(d), ctx.SplitColor(i, d, true, false))];
        return [Pair(c, ctx, label, "-", ctx.Text(c))];
    }

    /// <summary>A comparison's cumulative time at segment <paramref name="i"/> (any comparison the timer offers; the selected one comes with the snapshot).</summary>
    private static double? ComparisonAt(Context ctx, string comparison, int i)
    {
        var segments = ctx.State.Segments;
        if (i < 0 || i >= segments.Count) return null;
        if (comparison == ctx.State.Comparison) return segments[i].ComparisonMs;
        if (comparison == "Personal Best") return segments[i].PersonalBestMs;
        if (ctx.State.ComparisonLookup is { } lookup) return lookup.Ms(comparison, i);
        if (comparison != "Best Segments") return segments[i].ComparisonMs;
        double total = 0; // a snapshot from JSON (no lookup): Best Segments as the sum of best segments
        for (int k = 0; k <= i; k++)
        {
            if (segments[k].BestSegmentMs is not { } b) return null;
            total += b;
        }
        return total;
    }

    /// <summary>
    /// LiveSplit's Comparison Time: the comparison's final time, current split time or current segment time, in its own
    /// timing method. Split and segment values are empty before the run; a segment needs both comparison times.
    /// </summary>
    private static List<LayoutRow> ComparisonTimeRows(ComparisonTimeComponent c, Context ctx)
    {
        var state = ctx.State;
        bool game = c.TimingMethod switch { TimerSource.RealTime => false, TimerSource.GameTime => true, _ => ctx.GameTime };
        var t = new ColumnTimes(ctx, ResolveComparison(ctx, c.Comparison), game);
        string comparison = t.Comparison;
        int last = state.Segments.Count - 1;
        bool ended = state.Phase == "Ended", running = state.Phase != "NotRunning";
        int current = ended ? last : state.CurrentSplitIndex;
        double? value = last < 0 ? null : c.TimeType switch
        {
            ComparisonTimeType.FinalTime => t.Cmp(last),
            ComparisonTimeType.CurrentSplit => running && current >= 0 ? t.Cmp(current) : null,
            _ => running && current >= 0 ? t.Cmp(current) - (current > 0 ? t.Cmp(current - 1) : 0) : null,
        };
        string method = c.TimingMethod switch { TimerSource.RealTime => " (Real Time)", TimerSource.GameTime => " (Game Time)", _ => "" };
        string label = c.Label.Length > 0 ? c.Label : c.TimeType switch
        {
            ComparisonTimeType.FinalTime => $"{comparison} Final Time",
            ComparisonTimeType.CurrentSplit => $"{comparison} Split",
            _ => $"{comparison} Segment",
        } + method;
        return [Pair(c, ctx, label, TimeFormat.Split(value, c.Decimals), ctx.Text(c))];
    }

    /// <summary>LiveSplit's Graph with its lines above and below (GraphCompositeComponent).</summary>
    private static List<LayoutRow> GraphRows(GraphComponent c, Context ctx, double nominalWidth)
    {
        var graph = Graph(c, ctx.Layout, ctx.State, ctx.Now, nominalWidth, (comparison, i) => ComparisonAt(ctx, comparison, i));
        var line = LayoutColor.Parse(c.GraphLinesColor, new(255, 255, 255, 255));
        return
        [
            new LayoutRow([], line, 1),
            new LayoutRow([], Height: graph.Height) { Graph = graph },
            new LayoutRow([], line, 1),
        ];
    }

    private static List<LayoutRow> TextRows(TextComponent c, Context ctx)
    {
        if (c.Right.Length == 0) return [new LayoutRow([ctx.TextCell(c, c.Left, ctx.Text(c), c.Align)])];
        var right = ctx.TextCell(c, c.Right, ctx.Value(c), TextAlign.Right);
        // The right text's own font (LiveSplit's Font2): family empty = layout font, size 0 = the component's text size.
        if (c.Font2 is { } f2)
            right = right with
            {
                Family = f2.Family.Length > 0 ? f2.Family : ctx.Layout.Style.FontFamily, FontSize = f2.Size > 0 ? f2.Size : ctx.FontSize(c), Bold = f2.Bold, Italic = f2.Italic,
            };
        return [new LayoutRow([ctx.TextCell(c, c.Left, ctx.Text(c), TextAlign.Left), right])];
    }

    private static List<LayoutRow> AutosplitterRows(AutosplitterStatusComponent c, Context ctx)
    {
        var a = ctx.Asl;
        LayoutRow Row(string left, string right, LayoutColor color) =>
            new([ctx.TextCell(c, left, ctx.Text(c), TextAlign.Left), ctx.TextCell(c, right, color, TextAlign.Right)]);
        if (a is null) return c.ShowWhenDetached ? [Row("Autosplitter", "none", ctx.NotRunning)] : [];
        if (!a.Attached && !c.ShowWhenDetached) return [];
        string right = a.Attached ? $"{a.Process} ({a.Pid}){(string.IsNullOrEmpty(a.Version) ? "" : $" v{a.Version}")}" : "waiting for game";
        var rows = new List<LayoutRow> { Row(a.ScriptName, right, a.Attached ? ctx.Ahead : ctx.NotRunning) };
        if (!string.IsNullOrEmpty(a.LastError))
            rows.Add(new LayoutRow([ctx.TextCell(c, a.LastError.Length > 80 ? a.LastError[..80] + "…" : a.LastError, ctx.Behind, TextAlign.Left, 0.8) with { Role = CellRole.Small }]));
        return rows;
    }
}

/// <summary>LiveSplit-style time formatting.</summary>
public static class TimeFormat
{
    /// <summary>Main timer: "12.34", "1:23.45", "1:02:03.45".</summary>
    /// <param name="digits">Automatic: "15.23", "1:25.43", "1:25:43.82"; Minutes: always "0:15.23"; Hours: always "0:00:15.23".</param>
    /// <remarks>
    /// Display only: the value is truncated (never rounded up) to the shown decimals, as LiveSplit does; the timer's own
    /// precision is unchanged. Negative times (start offsets) get a "−" sign. Same output as display.js format().
    /// </remarks>
    public static string Timer(double? ms, int decimals = 2, TimeDigits digits = TimeDigits.Automatic)
    {
        if (ms is not { } v) return "-";
        decimals = Math.Clamp(decimals, 0, 3);
        var t = TimeSpan.FromMilliseconds(Math.Abs(v));
        string fraction = decimals == 0 ? "" : "." + ((int)(t.Ticks % TimeSpan.TicksPerSecond / Math.Pow(10, 7 - decimals))).ToString(new string('0', decimals));
        string sign = v < 0 ? "−" : "";
        if (t.TotalHours >= 1 || digits == TimeDigits.Hours) return $"{sign}{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}{fraction}";
        if (t.TotalMinutes >= 1 || digits == TimeDigits.Minutes) return $"{sign}{t.Minutes}:{t.Seconds:00}{fraction}";
        return $"{sign}{t.Seconds}{fraction}";
    }

    /// <summary>Split and comparison times: like the timer, "-" when missing.</summary>
    public static string Split(double? ms, int decimals) => ms is null ? "-" : Timer(ms, decimals);

    /// <summary>Parses typed times: "83.45", "1:23.45", "1:02:03.4" (also "1:23,45"). False for anything else or negative values.</summary>
    public static bool TryParse(string text, out TimeSpan value)
    {
        value = default;
        string[] parts = text.Trim().Replace(',', '.').Split(':');
        if (parts.Length is 0 or > 3 || parts.Any(p => p.Length == 0)) return false;
        double seconds = 0;
        foreach (string part in parts)
        {
            if (!double.TryParse(part, System.Globalization.NumberStyles.AllowDecimalPoint, System.Globalization.CultureInfo.InvariantCulture, out double v)) return false;
            seconds = seconds * 60 + v;
        }
        value = TimeSpan.FromSeconds(seconds);
        return true;
    }

    /// <summary>Deltas: "+1.2", "−0:05.3" (one decimal by default; sign always shown).</summary>
    /// <param name="dropDecimals">LiveSplit's DropDecimals: no decimals once the delta is a minute or more.</param>
    public static string Delta(double ms, int decimals = 1, bool dropDecimals = false)
    {
        string body = Timer(Math.Abs(ms), dropDecimals && Math.Abs(ms) >= 60_000 ? 0 : decimals);
        return (ms < 0 ? "−" : "+") + body;
    }
}
