using LinuxSplit.Timing;

namespace LinuxSplit.Layout;

/// <summary>A point in graph pixels: X across <see cref="LayoutGraph.NominalWidth"/>, Y down from the top.</summary>
public readonly record struct GraphPoint(double X, double Y);

/// <summary>A filled polygon of the graph.</summary>
public sealed record GraphFill(IReadOnlyList<GraphPoint> Points, LayoutColor Color);

/// <summary>A line of the graph; <see cref="Dot"/> draws a point (radius 2.5) at <see cref="From"/>.</summary>
public sealed record GraphLine(GraphPoint From, GraphPoint To, LayoutColor Color, bool Dot);

/// <summary>
/// A pace graph ready to draw (LiveSplit's Graph). Coordinates are pixels for a graph <see cref="NominalWidth"/> wide
/// and <see cref="Height"/> high; renderers scale X to the width they have. Drawing order: the behind area (top to
/// <see cref="Middle"/>) and the ahead area, gridlines, fills, then lines with their shadows (3 copies offset by
/// (1, k·<see cref="ShadowDirection"/>) for k = 1..3) and points. Flipping is already applied.
/// </summary>
public sealed record LayoutGraph(
    double NominalWidth, double Height, double Middle, bool Flipped,
    LayoutColor Behind, LayoutColor Ahead,
    IReadOnlyList<double> GridX, IReadOnlyList<double> GridY, LayoutColor Grid, double GridWidth,
    IReadOnlyList<GraphFill> Fills, IReadOnlyList<GraphLine> Lines, LayoutColor Shadow, double LineWidth)
{
    public int ShadowDirection => Flipped ? -1 : 1;

    /// <summary>A stable text key of everything drawn (equal keys draw the same picture).</summary>
    public string Key()
    {
        var sb = new System.Text.StringBuilder();
        sb.Append(NominalWidth).Append('|').Append(Height).Append('|').Append(Middle).Append('|').Append(Flipped).Append('|').Append(Behind).Append(Ahead).Append(Grid).Append(Shadow).Append(LineWidth);
        foreach (var x in GridX) sb.Append('x').Append(x);
        foreach (var y in GridY) sb.Append('y').Append(y);
        foreach (var f in Fills) { sb.Append('f').Append(f.Color); foreach (var p in f.Points) sb.Append(p.X).Append(',').Append(p.Y).Append(';'); }
        foreach (var l in Lines) sb.Append('l').Append(l.Color).Append(l.Dot).Append(l.From.X).Append(',').Append(l.From.Y).Append(',').Append(l.To.X).Append(',').Append(l.To.Y);
        return sb.ToString();
    }
}

public static partial class LayoutEvaluator
{
    /// <summary>
    /// LiveSplit's Graph component (GraphComponent.Calculate and DrawUnflipped), reimplemented from its documented
    /// behaviour: deltas per split against the comparison, the live delta (LiveSplit's CheckLiveDelta), the graph edge
    /// and middle line, gridlines every 1 s × 6ⁿ, complete and partial fills, best-segment lines and points. Positions are
    /// rounded to 0.25 px so that unchanged pictures compare equal (web displays only receive visible changes).
    /// </summary>
    internal static LayoutGraph Graph(GraphComponent c, LayoutDocument layout, TimerDisplayState state, double now, double nominalWidth,
        Func<string, int, double?> comparisonAt)
    {
        bool game = state.TimingMethod == nameof(TimingMethod.GameTime);
        var segments = state.Segments;
        int n = segments.Count;
        string comparison = c.Comparison is "" or "Current Comparison" || !state.Comparisons.Contains(c.Comparison) ? state.Comparison : c.Comparison;
        if (state.Comparisons.Count == 0 && c.Comparison is not ("" or "Current Comparison")) comparison = c.Comparison; // snapshots from JSON carry no list
        double? Split(int i) => i < 0 || i >= n ? null : game ? segments[i].SplitGameMs : segments[i].SplitRealMs;
        double? Cmp(string comp, int i) => i < 0 || i >= n ? null : comparisonAt(comp, i);
        var basis = state.Basis;
        double elapsed = Math.Max(0, now - basis.MonotonicMs);
        double? currentTime = game ? basis.GameMs + (basis.GameRunning ? elapsed : 0) : basis.RealMs + (basis.RealRunning ? elapsed : 0);
        double? realTime = basis.RealMs + (basis.RealRunning ? elapsed : 0);
        bool notRunning = state.Phase == "NotRunning";
        bool active = state.Phase is "Running" or "Paused";
        int current = state.CurrentSplitIndex;

        // ---- Calculate: final split, deltas, live delta
        double finalSplit = 0;
        if (c.IsLiveGraph) { if (!notRunning) finalSplit = currentTime ?? realTime ?? 0; }
        else for (int i = 0; i < n; i++) if (Split(i) is { } s) finalSplit = s;
        var deltas = new List<double?>(n + 1);
        double maxDelta = 0, minDelta = 0;
        for (int i = 0; i < n; i++)
        {
            double? d = Split(i) - Cmp(comparison, i);
            if (d > maxDelta) maxDelta = d.Value;
            if (d < minDelta) minDelta = d.Value;
            deltas.Add(d);
        }
        bool liveActive = false;
        if (c.IsLiveGraph && active && current >= 0 && current < n)
        {
            double? curSplit = Cmp(comparison, current);
            double? live = CheckLiveDelta(layout.Style.ShowBestSegments, current, comparison, currentTime, Split, Cmp, segments[current].BestSegmentMs);
            if (live is null && curSplit is not null && currentTime - curSplit > minDelta) live = currentTime - curSplit;
            if (live is { } l)
            {
                if (l > maxDelta) maxDelta = l;
                if (l < minDelta) minDelta = l;
                deltas.Add(l);
                liveActive = true;
            }
        }

        // ---- Geometry (LiveSplit draws in a width × height box; X here is in nominal pixels)
        double width = Math.Max(1, nominalWidth), height = Math.Max(1, c.Height);
        double totalDelta = minDelta - maxDelta;
        const double edgeValue = 200, edgeMin = 5;
        double graphEdge = 0, graphHeight = height / 2, middle = graphHeight;
        if (totalDelta != 0)
        {
            graphEdge = edgeValue / (-totalDelta + edgeValue * 2) * (graphHeight * 2 - edgeMin * 2) + edgeMin;
            middle = -(maxDelta / totalDelta) * (graphHeight - graphEdge) * 2 + graphEdge;
        }
        double Y(double delta) => totalDelta == 0 ? graphHeight : (delta - maxDelta) / totalDelta * (graphHeight - graphEdge) * 2 + graphEdge;
        double X(double ms) => finalSplit > 0 ? ms / finalSplit * width : 0;

        var gridX = new List<double>();
        var gridY = new List<double>();
        if (c.ShowGridlines)
        {
            double gx = -1, gy = -1;
            if (!notRunning && finalSplit > 0)
            {
                gx = 1000;
                while (finalSplit / gx > width / 20) gx *= 6;
                gx = gx / finalSplit * width;
            }
            if (!notRunning && totalDelta < 0)
            {
                gy = 1000;
                while (-totalDelta / gy > (graphHeight - graphEdge) * 2 / 20) gy *= 6;
                gy = gy / -totalDelta * (graphHeight - graphEdge) * 2;
            }
            if (gx > 0) for (double x = gx; x < width; x += gx) gridX.Add(x);
            // LiveSplit draws at least the lines at the middle (also without a vertical grid step).
            for (double y = middle - 1; y > 0; y -= gy) { gridY.Add(y); if (gy < 0) break; }
            for (double y = middle; y < graphHeight * 2; y += gy) { gridY.Add(y); if (gy < 0) break; }
        }

        var completeAhead = LayoutColor.Parse(c.CompleteFillColorAhead, new(50, 255, 255, 255));
        var completeBehind = LayoutColor.Parse(c.CompleteFillColorBehind, new(50, 255, 255, 255));
        var partialAhead = LayoutColor.Parse(c.PartialFillColorAhead, new(25, 255, 255, 255));
        var partialBehind = LayoutColor.Parse(c.PartialFillColorBehind, new(25, 255, 255, 255));
        var fills = new List<GraphFill>();
        var circles = new List<GraphPoint>();
        if (deltas.Count > 0)
        {
            double heightOne = totalDelta != 0 ? -maxDelta / totalDelta * (graphHeight - graphEdge) * 2 + graphEdge : graphHeight;
            double heightTwo = 0, widthOne = 0, widthTwo = 0;
            var points = new List<GraphPoint> { new(0, middle) };
            circles.Add(new GraphPoint(widthOne, heightOne));
            void FinalPolygon()
            {
                points.Add(new GraphPoint(points[^1].X, middle));
                if (points.Count > 1) fills.Add(new GraphFill([.. points], points[^2].Y > middle ? completeAhead : completeBehind));
            }
            int last = deltas.Count - 1;
            for (int y = 0; y < deltas.Count; y++)
            {
                while (deltas[y] is null && y < last) y++;
                if (deltas[y] is not { } d)
                {
                    FinalPolygon();
                    continue;
                }
                bool liveNode = y == last && liveActive;
                // Right side of this piece.
                if (liveNode) widthTwo = width;
                else if (Split(y) is { } st) widthTwo = X(st);
                heightTwo = Y(d);
                // Fill beneath it.
                double ratioSign = (heightTwo - middle) / (heightOne - middle);
                if (ratioSign > 0)
                {
                    if (liveNode) fills.Add(new GraphFill([new(widthOne, middle), new(widthOne, heightOne), new(widthTwo, heightTwo), new(widthTwo, middle)], heightTwo > middle ? partialAhead : partialBehind));
                    else points.Add(new GraphPoint(widthTwo, heightTwo));
                }
                else
                {
                    double ratio = (heightOne - middle) / (heightOne - heightTwo);
                    if (double.IsNaN(ratio)) ratio = 0;
                    double cross = widthOne + (widthTwo - widthOne) * ratio;
                    if (liveNode)
                    {
                        if (totalDelta != 0)
                        {
                            fills.Add(new GraphFill([new(widthOne, middle), new(widthOne, heightOne), new(cross, middle)], heightOne > middle ? partialAhead : partialBehind));
                            fills.Add(new GraphFill([new(cross, middle), new(widthTwo, heightTwo), new(widthTwo, middle)], heightTwo > middle ? partialAhead : partialBehind));
                        }
                    }
                    else
                    {
                        points.Add(new GraphPoint(cross, middle));
                        fills.Add(new GraphFill([.. points], heightOne > middle ? completeAhead : completeBehind));
                        points.Clear();
                        points.Add(new GraphPoint(cross, middle));
                        points.Add(new GraphPoint(widthTwo, heightTwo));
                    }
                }
                if (y == last) FinalPolygon();
                circles.Add(new GraphPoint(widthTwo, heightTwo));
                // Left side of the next piece.
                heightOne = Y(d);
                if (y != last && Split(y) is { } sl) widthOne = X(sl);
            }
        }

        // ---- Lines and points, from the last node back to the start
        var graphColor = LayoutColor.Parse(c.GraphColor, new(255, 255, 255, 255));
        var goldColor = LayoutColor.Parse(c.GraphGoldColor, new(255, 216, 175, 31));
        var lines = new List<GraphLine>();
        if (circles.Count > 0)
        {
            circles.Reverse();
            var previous = circles[0];
            int i = deltas.Count - 1;
            foreach (var circle in circles.Skip(1))
            {
                while (i >= 0 && deltas[i] is null) i--;
                bool finalDelta = previous.X == width && liveActive;
                bool gold = !finalDelta && c.ShowBestSegments && i < n && CheckBestSegment(i, Split, Cmp, segments[i].BestSegmentMs);
                lines.Add(new GraphLine(previous, circle, gold ? goldColor : graphColor, !finalDelta));
                previous = circle;
                i--;
            }
        }

        // ---- Flip, round, package
        double R(double v) => Math.Round(v * 4) / 4;
        double F(double y) => R(c.FlipGraph ? height - y : y);
        GraphPoint P(GraphPoint p) => new(R(p.X), F(p.Y));
        return new LayoutGraph(width, height, F(middle), c.FlipGraph,
            LayoutColor.Parse(c.BehindGraphColor, new(255, 115, 40, 40)), LayoutColor.Parse(c.AheadGraphColor, new(255, 40, 115, 52)),
            [.. gridX.Select(R)], [.. gridY.Select(F)], LayoutColor.Parse(c.GridlinesColor, new(0x50, 0, 0, 0)), 2,
            [.. fills.Select(f => f with { Points = [.. f.Points.Select(P)] })],
            [.. lines.Select(l => l with { From = P(l.From), To = P(l.To) })],
            LayoutColor.Parse(c.ShadowsColor, new(0x38, 0, 0, 0)), Math.Clamp(c.LineWidth, 0.5, 6));
    }

    /// <summary>
    /// LiveSplit's GetSegmentTimeOrSegmentDelta: the time since the last split before <paramref name="index"/> (segment time),
    /// or the segment delta against <paramref name="comparison"/>, from <paramref name="time"/>.
    /// </summary>
    internal static double? SegmentTimeOrDelta(int index, double? time, bool segmentTime, string comparison, Func<int, double?> split, Func<string, int, double?> cmp)
    {
        if (time is null) return null;
        for (int x = index - 1; x >= 0; x--)
        {
            if (split(x) is not { } splitTime) continue;
            if (segmentTime) return time - splitTime;
            if (cmp(comparison, x) is { } cx) return time - cmp(comparison, index) - (splitTime - cx);
        }
        return segmentTime ? time : time - cmp(comparison, index);
    }

    /// <summary>LiveSplit's CheckLiveDelta with split deltas: the live delta to show for the current split, or null.</summary>
    internal static double? CheckLiveDelta(bool showBestSegments, int current, string comparison, double? currentTime, Func<int, double?> split,
        Func<string, int, double?> cmp, double? bestSegment)
    {
        double? curSplit = cmp(comparison, current);
        double? curSegment = SegmentTimeOrDelta(current, currentTime, true, comparison, split, cmp);
        double? bestSegmentDelta = SegmentTimeOrDelta(current, currentTime, false, "Best Segments", split, cmp);
        double? comparisonDelta = SegmentTimeOrDelta(current, currentTime, false, comparison, split, cmp);
        if (currentTime > curSplit || (showBestSegments && bestSegment is not null && curSegment > bestSegment && bestSegmentDelta > 0) || comparisonDelta > 0)
            return currentTime - curSplit;
        return null;
    }

    /// <summary>LiveSplit's CheckBestSegment: the segment ending at split <paramref name="index"/> is a best segment.</summary>
    internal static bool CheckBestSegment(int index, Func<int, double?> split, Func<string, int, double?> cmp, double? bestSegment)
    {
        if (split(index) is null) return false;
        double? delta = SegmentTimeOrDelta(index, split(index), false, "Best Segments", split, cmp);
        double? segment = SegmentTimeOrDelta(index, split(index), true, "", split, cmp);
        return bestSegment is null || segment < bestSegment || delta < 0;
    }
}
