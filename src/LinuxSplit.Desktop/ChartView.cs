using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using LinuxSplit.Timing;

namespace LinuxSplit.Desktop;

/// <summary>
/// A small chart for Run Analytics: lines, steps, dots or bars over at most a few hundred points (series are
/// downsampled before they get here, see <see cref="RunAnalytics.Downsample"/>). Drawn directly, only when the data, the
/// size or the hovered point changes: no animation, no timer, no browser. Pointing at the chart shows the nearest
/// point's values; the same numbers are in the tables next to it, so the chart is never the only place a value is shown.
/// </summary>
internal sealed class ChartView : Control
{
    public enum Kind { Line, Step, Dots, Bars }

    public sealed record Series(string Name, IReadOnlyList<RunAnalytics.Point> Points, IBrush Brush, Kind Kind);

    public sealed record Reference(double Y, string Label, IBrush Brush);

    private static readonly Typeface Face = Typeface.Default;
    private static readonly IPen Grid = new Pen(new SolidColorBrush(Color.Parse("#22222A")), 1);
    private IReadOnlyList<Series> _series = [];
    private IReadOnlyList<Reference> _references = [];
    private Func<double, string> _xLabel = x => x.ToString(CultureInfo.CurrentCulture);
    private Func<double, string> _yLabel = y => y.ToString(CultureInfo.CurrentCulture);
    private string _empty = "No data.";
    private string? _note;
    private bool _zeroBased;
    private (int Series, int Index)? _hover;

    public ChartView()
    {
        MinHeight = 180;
        ClipToBounds = true;
        Focusable = false;
    }

    /// <summary>The series to draw. <paramref name="empty"/> is shown when no series has a point; <paramref name="note"/> under the chart (e.g. downsampling).</summary>
    public void Set(IReadOnlyList<Series> series, Func<double, string> xLabel, Func<double, string> yLabel, string empty,
        string? note = null, bool zeroBased = false, IReadOnlyList<Reference>? references = null)
    {
        _series = series;
        _xLabel = xLabel;
        _yLabel = yLabel;
        _empty = empty;
        _note = note;
        _zeroBased = zeroBased;
        _references = references ?? [];
        _hover = null;
        AutomationProperties.SetName(this, Describe());
        InvalidateVisual();
    }

    /// <summary>A plain-text description for screen readers: what is drawn and its range.</summary>
    internal string Describe()
    {
        var points = _series.SelectMany(s => s.Points).ToList();
        if (points.Count == 0) return "Chart: " + _empty;
        return $"Chart: {string.Join(", ", _series.Where(s => s.Points.Count > 0).Select(s => s.Name))}; " +
               $"{_xLabel(points.Min(p => p.X))} to {_xLabel(points.Max(p => p.X))}; values {_yLabel(points.Min(p => p.Y))} to {_yLabel(points.Max(p => p.Y))}.";
    }

    private Rect Plot => new(72, 10, Math.Max(10, Bounds.Width - 84), Math.Max(10, Bounds.Height - 10 - (_note is null ? 26 : 44)));

    private (double X0, double X1, double Y0, double Y1, bool Bars) Extent()
    {
        var all = _series.SelectMany(s => s.Points).ToList();
        bool bars = _series.Any(s => s.Kind == Kind.Bars);
        double x0 = all.Min(p => p.X), x1 = all.Max(p => p.X);
        double y0 = all.Min(p => p.Y), y1 = all.Max(p => p.Y);
        foreach (var r in _references) { y0 = Math.Min(y0, r.Y); y1 = Math.Max(y1, r.Y); }
        if (_zeroBased || bars) y0 = Math.Min(0, y0);
        if (bars) { x0 -= 0.5; x1 += 0.5; }
        if (x1 <= x0) { x0 -= 1; x1 += 1; }
        if (y1 <= y0) { y1 = y0 + Math.Max(1, Math.Abs(y0) * 0.1); }
        double pad = (y1 - y0) * 0.06;
        return (x0, x1, _zeroBased || bars ? y0 : y0 - pad, y1 + pad, bars);
    }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Ui.SunkenSurface, new Rect(Bounds.Size));
        var plot = Plot;
        if (!_series.Any(s => s.Points.Count > 0))
        {
            Text(context, _empty, Ui.Muted, 13, new Point(Bounds.Width / 2, Bounds.Height / 2), center: true, maxWidth: Bounds.Width - 32);
            return;
        }
        var (x0, x1, y0, y1, bars) = Extent();
        double X(double x) => plot.X + (x - x0) / (x1 - x0) * plot.Width;
        double Y(double y) => plot.Bottom - (y - y0) / (y1 - y0) * plot.Height;

        for (int g = 0; g <= 4; g++)
        {
            double y = y0 + (y1 - y0) * g / 4;
            context.DrawLine(Grid, new Point(plot.X, Y(y)), new Point(plot.Right, Y(y)));
            Text(context, _yLabel(y), Ui.Muted, 11, new Point(plot.X - 6, Y(y) - 7), right: true);
        }
        var xs = _series.SelectMany(s => s.Points).Select(p => p.X).ToList();
        Text(context, _xLabel(xs.Min()), Ui.Muted, 11, new Point(plot.X, plot.Bottom + 4));
        Text(context, _xLabel(xs.Max()), Ui.Muted, 11, new Point(plot.Right, plot.Bottom + 4), right: true);
        if (_note is not null) Text(context, _note, Ui.Muted, 11, new Point(plot.X, plot.Bottom + 22), maxWidth: plot.Width);

        foreach (var r in _references)
        {
            var pen = new Pen(r.Brush, 1, new DashStyle([4, 4], 0));
            context.DrawLine(pen, new Point(plot.X, Y(r.Y)), new Point(plot.Right, Y(r.Y)));
            Text(context, r.Label, r.Brush, 11, new Point(plot.Right - 4, Y(r.Y) - 15), right: true);
        }

        int barSeries = _series.Count(s => s.Kind == Kind.Bars);
        int barIndex = 0;
        foreach (var s in _series)
        {
            if (s.Points.Count == 0) continue;
            var pen = new Pen(s.Brush, 2);
            switch (s.Kind)
            {
                case Kind.Bars:
                {
                    double slot = plot.Width / Math.Max(1, x1 - x0);
                    double width = Math.Max(1, slot * 0.8 / barSeries);
                    foreach (var p in s.Points)
                    {
                        double left = X(p.X) - slot * 0.4 + barIndex * width;
                        double top = Y(Math.Max(p.Y, 0)), bottom = Y(Math.Min(p.Y, 0));
                        context.FillRectangle(s.Brush, new Rect(left, top, Math.Max(1, width - 1), Math.Max(1, bottom - top)));
                    }
                    barIndex++;
                    break;
                }
                case Kind.Dots:
                    foreach (var p in s.Points) context.DrawEllipse(s.Brush, null, new Point(X(p.X), Y(p.Y)), 2, 2);
                    break;
                default:
                {
                    var geometry = new StreamGeometry();
                    using (var g = geometry.Open())
                    {
                        g.BeginFigure(new Point(X(s.Points[0].X), Y(s.Points[0].Y)), false);
                        for (int i = 1; i < s.Points.Count; i++)
                        {
                            if (s.Kind == Kind.Step) g.LineTo(new Point(X(s.Points[i].X), Y(s.Points[i - 1].Y)));
                            g.LineTo(new Point(X(s.Points[i].X), Y(s.Points[i].Y)));
                        }
                        if (s.Kind == Kind.Step) g.LineTo(new Point(plot.Right, Y(s.Points[^1].Y)));
                        g.EndFigure(false);
                    }
                    context.DrawGeometry(null, pen, geometry);
                    if (s.Points.Count <= 60) foreach (var p in s.Points) context.DrawEllipse(s.Brush, null, new Point(X(p.X), Y(p.Y)), 2.5, 2.5);
                    break;
                }
            }
        }

        if (_hover is { } h && h.Series < _series.Count && h.Index < _series[h.Series].Points.Count)
        {
            var s = _series[h.Series];
            var p = s.Points[h.Index];
            context.DrawEllipse(null, new Pen(Ui.Text, 1.5), new Point(X(p.X), Y(p.Y)), 5, 5);
            string label = $"{s.Name}: {_yLabel(p.Y)} at {_xLabel(p.X)}" + (p.Count > 1 ? $" ({p.Count:N0} values in this part)" : "");
            Text(context, label, Ui.Text, 12, new Point(plot.Right, plot.Y), right: true, back: true);
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!_series.Any(s => s.Points.Count > 0)) return;
        var plot = Plot;
        var (x0, x1, y0, y1, _) = Extent();
        var pos = e.GetPosition(this);
        (int, int)? best = null;
        double bestDistance = 24 * 24;
        for (int si = 0; si < _series.Count; si++)
            for (int i = 0; i < _series[si].Points.Count; i++)
            {
                var p = _series[si].Points[i];
                double dx = plot.X + (p.X - x0) / (x1 - x0) * plot.Width - pos.X;
                double dy = _series[si].Kind == Kind.Bars ? 0 : plot.Bottom - (p.Y - y0) / (y1 - y0) * plot.Height - pos.Y;
                double d = dx * dx + dy * dy;
                if (d < bestDistance) { bestDistance = d; best = (si, i); }
            }
        if (best != _hover) { _hover = best; InvalidateVisual(); }
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (_hover is not null) { _hover = null; InvalidateVisual(); }
    }

    private static void Text(DrawingContext context, string text, IBrush brush, double size, Point at, bool right = false, bool center = false, double? maxWidth = null, bool back = false)
    {
        var f = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Face, size, brush);
        if (maxWidth is { } w && w > 20) f.MaxTextWidth = w;
        double x = right ? at.X - f.Width : center ? at.X - f.Width / 2 : at.X;
        double y = center ? at.Y - f.Height / 2 : at.Y;
        if (back) context.FillRectangle(Ui.ElevatedSurface, new Rect(x - 4, y - 2, f.Width + 8, f.Height + 4));
        context.DrawText(f, new Point(x, y));
    }
}
