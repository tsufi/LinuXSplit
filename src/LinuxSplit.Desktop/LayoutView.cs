using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using LinuxSplit.Layout;
using L = LinuxSplit.Layout;

namespace LinuxSplit.Desktop;

/// <summary>
/// Native renderer for classic layouts. All content comes from <see cref="LayoutEvaluator"/>; this class only measures
/// and draws rows (so a browser renderer can produce the same picture from the same evaluation).
/// </summary>
public sealed class LayoutView : Control
{
    private readonly AppController _app;
    private IReadOnlyList<EvaluatedComponent> _evaluated = [];
    // Decoded background images by path (2 × 8 at most; an image pushed out is freed once no frame draws it).
    private static readonly RenderCache<string, Bitmap?> Images = new(8);

    private readonly List<(Rect Area, int Section)> _sectionRows = [];

    public LayoutView(AppController app)
    {
        _app = app;
        ClipToBounds = true;
        // Clicking a subsplit section row expands or collapses it (display only).
        PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            var p = e.GetPosition(this);
            foreach (var (area, section) in _sectionRows)
            {
                if (!area.Contains(p)) continue;
                _app.ToggleSection(section);
                Refresh();
                e.Handled = true;
                return;
            }
        };
    }

    /// <summary>For tests: the toggle area of each section row from the last render.</summary>
    internal IReadOnlyList<(Rect Area, int Section)> SectionRows => _sectionRows;

    /// <summary>True when an auto-fill split list sizes the layout to the window (instead of the window to the layout).</summary>
    public bool FillsWindow => Doc.Direction == L.LayoutDirection.Vertical &&
                               Doc.Components.Any(c => c is SplitsComponent { AutoFill: true, Enabled: true } or SubsplitsComponent { AutoFill: true, Enabled: true });

    internal IReadOnlyList<EvaluatedComponent> Evaluated => _evaluated;

    public const int MinimumSplitRows = 3;

    /// <summary>
    /// Smallest useful height for an auto-fill layout: every non-split component at its natural height plus
    /// <see cref="MinimumSplitRows"/> split rows (at the split list's font size).
    /// </summary>
    public double MinimumHeight()
    {
        double fixedHeight = _evaluated.Where(e => !e.Fill).Sum(LayoutMetrics.ContentHeight);
        double rows = _evaluated.Where(e => e.Fill).Sum(e => Math.Max(e.MinHeight, MinimumSplitRows * LayoutMetrics.FillRowHeight(e.Component, Doc.Style) + 2 * e.Padding));
        return Math.Ceiling(fixedHeight + rows + LayoutMetrics.Chrome(Doc.Style, _evaluated.Count));
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        if (FillsWindow && Math.Abs(e.NewSize.Height - e.PreviousSize.Height) > 0.5) Refresh();
    }

    /// <summary>
    /// The timer shown instead of the real one (the Layout Editor's simulated states). Null: the real timer.
    /// </summary>
    internal Func<LinuxSplit.Timing.TimerEngine>? EngineSource { get; set; }

    /// <summary>
    /// The layout drawn instead of the app's (the Layout Editor's working copy, so unsaved edits stay in the editor).
    /// Null: the layout shown by the timer window.
    /// </summary>
    internal Func<LayoutDocument>? LayoutSource { get; set; }

    private LayoutDocument Doc => LayoutSource?.Invoke() ?? _app.Layout;

    /// <summary>Re-evaluates the layout; returns true when the required height changed.</summary>
    public bool Refresh()
    {
        double before = TotalHeight();
        Evaluations++;
        long allocated = GC.GetAllocatedBytesForCurrentThread();
        var engine = EngineSource?.Invoke() ?? _app.Engine;
        _evaluated = LayoutEvaluator.Evaluate(Doc, engine.Snapshot(), engine.Clock.Now.TotalMilliseconds, _app.Autosplitter,
            _app.ToggledSections, _app.ManualGameTimeInput, FillsWindow && Bounds.Height > 0 ? Bounds.Height : null, _app.Icons, _app.CounterValues, _app.GlobalHotkeysActive);
        EvaluationBytes += GC.GetAllocatedBytesForCurrentThread() - allocated;
        InvalidateVisual();
        bool changed = Math.Abs(TotalHeight() - before) > 0.5;
        if (changed) InvalidateMeasure();
        return changed;
    }

    /// <summary>True when a rainbow best-segment colour is shown (it changes over time, so the window keeps redrawing).</summary>
    public bool Animating => _evaluated.Any(e => e.Rows.Any(r => r.Cells.Any(c => c.Rainbow)));

    private static Typeface Face(LayoutCell cell, bool bold) =>
        new(Branding.LayoutFont(cell.Family), cell.Italic ? FontStyle.Italic : FontStyle.Normal, bold ? FontWeight.Bold : FontWeight.Normal);

    private static double RowHeight(LayoutRow row) => LayoutMetrics.RowHeight(row);

    private double TotalHeight() => Doc.Direction == LayoutDirection.Vertical
        ? _evaluated.Sum(LayoutMetrics.ContentHeight) + LayoutMetrics.Chrome(Doc.Style, _evaluated.Count)
        : _evaluated.Select(LayoutMetrics.ContentHeight).DefaultIfEmpty(0).Max() + LayoutMetrics.Chrome(Doc.Style, 1);

    protected override Size MeasureOverride(Size availableSize) =>
        FillsWindow && !double.IsInfinity(availableSize.Height)
            ? new Size(Doc.Width, Math.Max(availableSize.Height, 20))
            : new Size(Doc.Width, Math.Max(20, TotalHeight()));

    /// <summary>A solid brush (shared per colour; brushes are never changed after creation).</summary>
    public static IBrush Brush(LayoutColor c)
    {
        if (Brushes.TryGet((c, null), out var brush)) return brush;
        brush = new SolidColorBrush(Color.FromArgb(c.A, c.R, c.G, c.B));
        Brushes.Add((c, null), brush);
        return brush;
    }

    private static Color Avalonia(LayoutColor c) => Color.FromArgb(c.A, c.R, c.G, c.B);

    /// <summary>A solid brush, or a top-to-bottom gradient brush when a second colour is given (shared per colours).</summary>
    public static IBrush Brush(LayoutColor top, LayoutColor? bottom)
    {
        if (bottom is not { } b) return Brush(top);
        if (Brushes.TryGet((top, b), out var brush)) return brush;
        brush = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops = { new GradientStop(Avalonia(top), 0), new GradientStop(Avalonia(b), 1) },
        };
        Brushes.Add((top, b), brush);
        return brush;
    }

    // Render caches (UI thread only; shared by the timer window and the editor preview). Bounded: two generations, so
    // the changing timer digits push old entries out instead of growing the cache.
    private static readonly RenderCache<(LayoutColor, LayoutColor?), IBrush> Brushes = new(256);
    private static readonly RenderCache<(string Text, string Family, bool Bold, bool Italic, double Size, LayoutColor Color, LayoutColor? Color2), FormattedText> Texts_ = new(1024);

    /// <summary>For benchmarks and tests: text layouts created (shaped) so far, and the cache sizes.</summary>
    internal static long TextBuilds;
    /// <summary>For tests: texts this view shaped while drawing (<see cref="TextBuilds"/> counts all views).</summary>
    internal long OwnTextBuilds { get; private set; }
    /// <summary>For tests: frames this view drew.</summary>
    internal long OwnRenders { get; private set; }
    internal static (int Texts, int Outlines, int Brushes) CacheSizes => (Texts_.Count, Outlines.Count, Brushes.Count);

    /// <summary>Empties the render caches (tests; entries are never stale, since their keys hold every input).</summary>
    internal static void ClearRenderCaches()
    {
        Texts_.Clear();
        Outlines.Clear();
        Brushes.Clear();
        Blurred.Clear();
    }

    private static void DrawBackground(DrawingContext ctx, L.Background? bg, Rect rect)
    {
        if (bg is null) return;
        var c1 = LayoutColor.Parse(bg.Color1, new(0, 0, 0, 0));
        var c2 = LayoutColor.Parse(bg.Color2, c1);
        switch (bg.Kind)
        {
            case BackgroundKind.VerticalGradient or BackgroundKind.HorizontalGradient:
                var end = bg.Kind == BackgroundKind.VerticalGradient ? new RelativePoint(0, 1, RelativeUnit.Relative) : new RelativePoint(1, 0, RelativeUnit.Relative);
                ctx.FillRectangle(new LinearGradientBrush
                {
                    StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = end,
                    GradientStops = { new GradientStop(Color.FromArgb(c1.A, c1.R, c1.G, c1.B), 0), new GradientStop(Color.FromArgb(c2.A, c2.R, c2.G, c2.B), 1) },
                }, rect);
                break;
            case BackgroundKind.Image:
                ctx.FillRectangle(Brush(c1), rect);
                if (LoadImage(bg.ImagePath) is { } image)
                    DrawImage(ctx, image, bg, rect);

                break;
            case BackgroundKind.Alternating: // split lists draw it per row; other components: the first colour
                ctx.FillRectangle(Brush(c1), rect);
                break;
            default:
                ctx.FillRectangle(Brush(c1), rect);
                break;
        }
    }

    /// <summary>
    /// A background image with its opacity, fit and alignment, clipped to <paramref name="rect"/>. The decoded bitmap is
    /// cached; nothing is resampled here (the renderer scales it while drawing).
    /// </summary>
    private static void DrawImage(DrawingContext ctx, Bitmap image, L.Background bg, Rect rect)
    {
        double opacity = double.IsFinite(bg.ImageOpacity) ? Math.Clamp(bg.ImageOpacity, 0, 1) : 1;
        if (opacity <= 0 || rect.Width <= 0 || rect.Height <= 0) return;
        var size = image.Size; // placement always uses the original image's size (a blurred copy is smaller)
        double sigma = LayoutImages.BlurSigma(bg.ImageBlur);
        if (sigma > 0 && BlurredImage(image, sigma) is { } blurred) image = blurred;
        using var _ = ctx.PushOpacity(opacity);
        using var clip = ctx.PushClip(rect);
        if (bg.ImageFit == ImageFit.Tile)
        {
            var brush = new ImageBrush(image)
            {
                TileMode = TileMode.Tile, Stretch = Stretch.Fill, // each tile is the original image's size
                DestinationRect = new RelativeRect(rect.X, rect.Y, size.Width, size.Height, RelativeUnit.Absolute),
            };
            ctx.FillRectangle(brush, rect);
            return;
        }
        var target = LayoutImages.Place(size.Width, size.Height, rect.X, rect.Y, rect.Width, rect.Height, bg.ImageFit, bg.ImageAlign);
        ctx.DrawImage(image, new Rect(image.Size), new Rect(target.X, target.Y, target.Width, target.Height));
    }

    // Blurred background images (LiveSplit's ImageBlur), made once per image and blur and kept until pushed out.
    private static readonly RenderCache<(Bitmap Image, double Sigma), Bitmap?> Blurred = new(4);
    /// <summary>For benchmarks and tests: blurred images made so far and the time the last one took.</summary>
    internal static long BlurBuilds;
    internal static double LastBlurMs;

    /// <summary>
    /// A blurred copy of a background image: downscaled (<see cref="LayoutImages.BlurPlan"/>), then blurred with a
    /// Gaussian. Drawn stretched over the original image's place, so position and size do not change.
    /// </summary>
    internal static Bitmap? BlurredImage(Bitmap image, double sigma)
    {
        if (Blurred.TryGet((image, sigma), out var cached)) return cached;
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        var result = MakeBlurred(image, sigma);
        BlurBuilds++;
        LastBlurMs = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        Blurred.Add((image, sigma), result);
        return result;
    }

    /// <summary>Makes a blurred, downscaled copy (no cache; any thread). Null when the image cannot be read (drawn sharp).</summary>
    internal static WriteableBitmap? MakeBlurred(Bitmap image, double sigma)
    {
        try
        {
            var (scale, smallSigma) = LayoutImages.BlurPlan(sigma);
            var px = image.PixelSize;
            var size = new PixelSize(Math.Max(1, (int)Math.Round(px.Width / scale)), Math.Max(1, (int)Math.Round(px.Height / scale)));
            using var small = image.CreateScaledBitmap(size, BitmapInterpolationMode.HighQuality);
            // Converted to premultiplied BGRA (the blur treats every byte alike; premultiplied alpha blurs correctly).
            var blurred = new WriteableBitmap(size, new Vector(96, 96), global::Avalonia.Platform.PixelFormats.Bgra8888, global::Avalonia.Platform.AlphaFormat.Premul);
            using (var frame = blurred.Lock())
            {
                small.CopyPixels(frame);
                var pixels = new byte[size.Width * size.Height * 4];
                for (int y = 0; y < size.Height; y++)
                    System.Runtime.InteropServices.Marshal.Copy(frame.Address + y * frame.RowBytes, pixels, y * size.Width * 4, size.Width * 4);
                LayoutImages.Blur(pixels, size.Width, size.Height, smallSigma);
                for (int y = 0; y < size.Height; y++)
                    System.Runtime.InteropServices.Marshal.Copy(pixels, y * size.Width * 4, frame.Address + y * frame.RowBytes, size.Width * 4);
            }
            return blurred;
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or ArgumentException) { return null; }
    }

    /// <summary>For tests: decoded background images currently kept.</summary>
    internal static int CachedImages { get { lock (Images) return Images.Count; } }

    /// <summary>Entries in the drawing caches (benchmark figures; read on the UI thread).</summary>
    internal static System.Text.Json.Nodes.JsonObject CacheEntries()
    {
        int images;
        lock (Images) images = Images.Count;
        return new() { ["images"] = images, ["blurred"] = Blurred.Count, ["texts"] = Texts_.Count, ["brushes"] = Brushes.Count, ["outlines"] = Outlines.Count };
    }

    /// <summary>Called with every image file loaded for drawing (the application watches it for changes).</summary>
    internal static Action<string>? ImageUsed;

    /// <summary>Drops the decoded images, so changed files are read again on the next frame (blurred copies follow).</summary>
    internal static void ForgetImages()
    {
        lock (Images) Images.Clear();
    }

    internal static Bitmap? LoadImage(string path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        lock (Images)
        {
            if (Images.TryGet(path, out var cached)) return cached;
            ImageUsed?.Invoke(path);
            Bitmap? bitmap = null;
            try { if (File.Exists(path) && new FileInfo(path).Length < 32 << 20) bitmap = new Bitmap(path); }
            catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException or InvalidOperationException) { }
            Images.Add(path, bitmap);
            return bitmap;
        }
    }

    /// <summary>Benchmark counters (UI thread only): layout evaluations, renders and the time spent building render commands.</summary>
    internal static long Evaluations, Renders, RenderTicks;
    /// <summary>Benchmark counters: bytes allocated by layout evaluation (snapshot included) and by building the drawing.</summary>
    internal static long EvaluationBytes, RenderBytes;

    /// <summary>Benchmark: when set, <see cref="LoggedView"/> records each render's start and duration (stopwatch ticks).</summary>
    internal static List<(long Start, long Ticks)>? RenderLog;
    internal static LayoutView? LoggedView;

    public override void Render(DrawingContext ctx)
    {
        Renders++;
        long started = System.Diagnostics.Stopwatch.GetTimestamp(), texts = TextBuilds, allocated = GC.GetAllocatedBytesForCurrentThread();
        try { RenderLayout(ctx); }
        finally
        {
            long ticks = System.Diagnostics.Stopwatch.GetTimestamp() - started;
            RenderTicks += ticks;
            RenderBytes += GC.GetAllocatedBytesForCurrentThread() - allocated;
            if (ReferenceEquals(this, LoggedView)) RenderLog?.Add((started, ticks));
            OwnTextBuilds += TextBuilds - texts; // rendering happens on the UI thread only, so no other view runs meanwhile
            OwnRenders++;
        }
    }

    private void RenderLayout(DrawingContext ctx)
    {
        var layout = Doc;
        var style = layout.Style;
        var bounds = new Rect(Bounds.Size);
        _sectionRows.Clear();
        // LiveSplit's layout opacity: the whole layout (with a transparent window the desktop shows through).
        double layoutOpacity = double.IsFinite(style.Opacity) ? Math.Clamp(style.Opacity, 0.1, 1) : 1;
        using var faded = layoutOpacity < 1 ? ctx.PushOpacity(layoutOpacity) : default(DrawingContext.PushedState?);
        DrawBackground(ctx, style.Background, bounds);
        double border = LayoutMetrics.Clean(style.BorderThickness);
        if (border > 0 && LayoutColor.Parse(style.BorderColor, default) is { A: > 0 } borderColor)
            ctx.DrawRectangle(new Pen(Brush(borderColor), border), bounds.Deflate(border / 2));
        var content = bounds.Deflate(border + LayoutMetrics.Clean(style.LayoutPadding));
        double spacing = LayoutMetrics.Clean(style.ComponentSpacing);
        double inset = LayoutMetrics.Clean(style.ContentInset);
        bool vertical = layout.Direction == LayoutDirection.Vertical;
        var widths = vertical ? null : LayoutMetrics.Widths(_evaluated, content.Width - spacing * Math.Max(0, _evaluated.Count - 1));
        double x = content.X, y = content.Y;
        // Auto-fill split lists take the remaining height, which anchors the components below them to the bottom.
        var heights = LayoutMetrics.Heights(_evaluated, vertical && FillsWindow ? content.Height - spacing * Math.Max(0, _evaluated.Count - 1) : null);
        for (int index = 0; index < _evaluated.Count; index++)
        {
            var component = _evaluated[index];
            double columnWidth = vertical ? content.Width : widths![index];
            double height = vertical ? heights[index] : content.Height;
            var area = new Rect(x, y, Math.Max(0, columnWidth), Math.Max(0, height));
            using (component.Opacity < 1 ? ctx.PushOpacity(component.Opacity) : default(DrawingContext.PushedState?))
            {
                DrawBackground(ctx, component.Background, area);
                if (component.Border is { } bc && component.BorderThickness > 0)
                    ctx.DrawRectangle(new Pen(Brush(bc), component.BorderThickness), area.Deflate(component.BorderThickness / 2));
                // Content taller than needed (minimum height, horizontal layouts): placed per its vertical alignment.
                double natural = component.Rows.Sum(RowHeight) + 2 * component.Padding;
                double free = Math.Max(0, height - natural);
                double rowY = y + component.Padding + component.VerticalAlign switch { VerticalAlign.Center => free / 2, VerticalAlign.Bottom => free, _ => 0 };
                if (component.Fill) rowY = y + component.Padding; // split lists fill from the top
                var columns = ColumnWidths(layout, component.Rows);
                var text = new Rect(x + inset, 0, Math.Max(1, columnWidth - 2 * inset), 0);
                foreach (var row in component.Rows)
                {
                    double rh = RowHeight(row);
                    var rowRect = new Rect(text.X, rowY, text.Width, rh);
                    if (row.Graph is { } graph)
                    {
                        DrawGraph(ctx, graph, new Rect(x, rowY, columnWidth, rh));
                        rowY += rh;
                        continue;
                    }
                    if (row.Detailed is { } detailed)
                    {
                        DrawDetailedTimer(ctx, layout, component, row, detailed, rowRect);
                        rowY += rh;
                        continue;
                    }
                    DrawRow(ctx, layout, component, row, rowRect, columns);
                    DrawIcon(ctx, row, rowRect);
                    if (row.Section is { } section) _sectionRows.Add((new Rect(x, rowY, columnWidth, rh), section));
                    rowY += rh;
                }
            }
            if (vertical) y += height + spacing; else x += columnWidth + spacing;
        }
    }

    /// <summary>
    /// A cell placed in a row: its text (possibly shrunk or trimmed) and position. Timers with smaller decimals have the
    /// decimals in <see cref="Small"/>, drawn right after <see cref="Text"/> on the same baseline.
    /// </summary>
    internal sealed record PlacedCell(LayoutCell Cell, FormattedText Text, Point Origin, double FontSize, FormattedText? Small = null)
    {
        public double Width => Text.Width + (Small?.Width ?? 0);
        public Point SmallOrigin => new(Origin.X + Text.Width, Origin.Y + Text.Baseline - (Small?.Baseline ?? 0));
    }

    /// <summary>The icon at the left of a row: centred in the row, or from its top when it is taller (title over two lines).</summary>
    private static void DrawIcon(DrawingContext ctx, LayoutRow row, Rect rect)
    {
        if (row.Icon is null || row.IconSize <= 0 || LoadImage(row.Icon) is not { } image) return;
        double size = row.IconSize;
        double scale = Math.Min(size / image.Size.Width, size / image.Size.Height);
        double w = image.Size.Width * scale, h = image.Size.Height * scale;
        double top = size <= rect.Height ? rect.Y + (rect.Height - size) / 2 : rect.Y + 2;
        ctx.DrawImage(image, new Rect(image.Size), new Rect(rect.X + (size - w) / 2, top + (size - h) / 2, w, h));
    }

    // ---- Graph: geometry is built once per distinct picture and width, then reused while nothing changes.
    private string? _graphKey;
    private double _graphWidth;
    private List<(Geometry Geometry, IBrush? Fill, IPen? Pen)>? _graphDrawing;
    internal int GraphBuilds { get; private set; }

    /// <summary>For tests: renders the view off-screen (as a frame would), so render-time caches are exercised.</summary>
    internal bool CaptureRendered()
    {
        if (Bounds.Width <= 0 || Bounds.Height <= 0) return false;
        using var bitmap = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize((int)Math.Ceiling(Bounds.Width), (int)Math.Ceiling(Bounds.Height)));
        bitmap.Render(this);
        return true;
    }

    private void DrawGraph(DrawingContext ctx, LayoutGraph g, Rect area)
    {
        string key = g.Key();
        if (_graphDrawing is null || key != _graphKey || Math.Abs(area.Width - _graphWidth) > 0.01)
        {
            _graphDrawing = BuildGraph(g, area.Width);
            _graphKey = key;
            _graphWidth = area.Width;
            GraphBuilds++;
        }
        using (ctx.PushClip(area))
        using (ctx.PushTransform(Matrix.CreateTranslation(area.X, area.Y)))
            foreach (var (geometry, fill, pen) in _graphDrawing)
                ctx.DrawGeometry(fill, pen, geometry);
    }

    /// <summary>The graph's drawing at a width (X scaled from the graph's nominal width), in LiveSplit's order.</summary>
    internal static List<(Geometry, IBrush?, IPen?)> BuildGraph(LayoutGraph g, double width)
    {
        double sx = width / Math.Max(1, g.NominalWidth);
        Point P(GraphPoint p, double dx = 0, double dy = 0) => new(p.X * sx + dx, p.Y + dy);
        var items = new List<(Geometry, IBrush?, IPen?)>
        {
            // Behind above the middle line, ahead below it (swapped when flipped).
            (new RectangleGeometry(new Rect(0, 0, width, Math.Max(0, g.Middle))), Brush(g.Behind), null),
            (new RectangleGeometry(new Rect(0, g.Middle, width, Math.Max(0, g.Height - g.Middle))), Brush(g.Ahead), null),
        };
        if (g.Flipped)
        {
            items[0] = (new RectangleGeometry(new Rect(0, 0, width, Math.Max(0, g.Middle))), Brush(g.Ahead), null);
            items[1] = (new RectangleGeometry(new Rect(0, g.Middle, width, Math.Max(0, g.Height - g.Middle))), Brush(g.Behind), null);
        }
        var gridPen = new Pen(Brush(g.Grid), g.GridWidth);
        foreach (double x in g.GridX) items.Add((new LineGeometry(new Point(x * sx, 0), new Point(x * sx, g.Height)), null, gridPen));
        foreach (double y in g.GridY) items.Add((new LineGeometry(new Point(0, y), new Point(width, y)), null, gridPen));
        foreach (var f in g.Fills)
        {
            if (f.Points.Count < 2) continue;
            var geo = new StreamGeometry();
            using (var c = geo.Open())
            {
                c.BeginFigure(P(f.Points[0]), true);
                foreach (var p in f.Points.Skip(1)) c.LineTo(P(p));
                c.EndFigure(true);
            }
            items.Add((geo, Brush(f.Color), null));
        }
        var shadow = Brush(g.Shadow);
        var shadowPen = new Pen(shadow, g.LineWidth, lineCap: PenLineCap.Round);
        int dir = g.ShadowDirection;
        foreach (var l in g.Lines)
        {
            var brush = Brush(l.Color);
            for (int k = 1; k <= 3; k++) items.Add((new LineGeometry(P(l.From, 1, k * dir), P(l.To, 1, k * dir)), null, shadowPen));
            items.Add((new LineGeometry(P(l.From), P(l.To)), null, new Pen(brush, g.LineWidth, lineCap: PenLineCap.Round)));
            if (!l.Dot) continue;
            var center = P(l.From);
            for (int k = 1; k <= 3; k++) items.Add((new EllipseGeometry(new Rect(center.X - 2.5 + 1, center.Y - 2.5 + k * dir, 5, 5)), shadow, null));
            items.Add((new EllipseGeometry(new Rect(center.X - 2.5, center.Y - 2.5, 5, 5)), brush, null));
        }
        return items;
    }

    /// <summary>The layout's space between a row's columns.</summary>
    private static double Gap(L.LayoutDocument layout) => LayoutMetrics.Clean(layout.Style.CellSpacing);

    /// <summary>
    /// The shaped text of a cell (cached by text, font, size and colours: unchanged texts are not shaped again every
    /// frame). Callers must not change a returned text; <see cref="NewText"/> makes one that may be changed.
    /// </summary>
    private static FormattedText Text(L.LayoutDocument layout, LayoutCell c, double size, string? text = null)
    {
        var key = (text ?? c.Text, c.Family, c.Bold, c.Italic, size, c.Color, c.Color2);
        if (Texts_.TryGet(key, out var cached)) return cached;
        cached = NewText(c, size, text);
        Texts_.Add(key, cached);
        return cached;
    }

    private static FormattedText NewText(LayoutCell c, double size, string? text = null)
    {
        TextBuilds++;
        return new(text ?? c.Text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Face(c, c.Bold), size, Brush(c.Color, c.Color2));
    }

    /// <summary>Splits "1:23.45" into digits and decimals when the decimals are drawn smaller.</summary>
    private static (string Big, string Small)? SplitDecimals(LayoutCell c)
    {
        int dot = c.Text.LastIndexOf('.');
        return c.SplitsDecimals && dot > 0 ? (c.Text[..dot], c.Text[dot..]) : null;
    }

    /// <summary>The cell with the decimals' own colours (when it has them).</summary>
    private static LayoutCell DecimalsCell(LayoutCell c) => c.DecimalColor is { } dc ? c with { Color = dc, Color2 = c.DecimalColor2 } : c;

    /// <summary>Text for a cell at a size; a timer with smaller or differently coloured decimals gets both parts.</summary>
    private static (FormattedText Main, FormattedText? Small) Texts(L.LayoutDocument layout, LayoutCell c, double size) =>
        SplitDecimals(c) is { } parts
            ? (Text(layout, c, size, parts.Big), Text(layout, DecimalsCell(c), size * c.DecimalScale, parts.Small))
            : (Text(layout, c, size), null);

    /// <summary>Per component: the width of each right-aligned column (counted from the right) across all rows, so times line up.</summary>
    internal static double[] ColumnWidths(L.LayoutDocument layout, IEnumerable<LayoutRow> rows)
    {
        var widths = new List<double>();
        foreach (var row in rows)
        {
            var right = row.Cells.Where(c => c.Align == L.TextAlign.Right && c.Role != CellRole.Timer).Reverse().ToList();
            for (int k = 0; k < right.Count; k++)
            {
                double w = right[k].Text.Length == 0 ? 0 : Texts(layout, right[k], right[k].FontSize) is var (m, sm) ? m.Width + (sm?.Width ?? 0) : 0;
                if (k == widths.Count) widths.Add(w); else widths[k] = Math.Max(widths[k], w);
            }
        }
        return [.. widths];
    }

    /// <summary>
    /// Places a row's cells: right-aligned cells in shared columns from the right edge, then left and centred cells in
    /// the remaining space (so a centred title never overlaps the attempt counter). Text that does not fit is shrunk
    /// down to the layout's minimum font scale, then trimmed with "…", per the layout's overflow setting.
    /// </summary>
    internal static List<PlacedCell> PlaceRow(L.LayoutDocument layout, LayoutRow row, Rect rect, IReadOnlyList<double> columns)
    {
        var placed = new List<PlacedCell>();
        double Y(FormattedText t) => rect.Y + (rect.Height - t.Height) / 2;
        var right = row.Cells.Where(c => c.Align == L.TextAlign.Right).Reverse().ToList();
        double rightEdge = rect.Right;
        int column = 0;
        foreach (var cell in right)
        {
            var (t, small) = Texts(layout, cell, cell.FontSize);
            double own = t.Width + (small?.Width ?? 0);
            double width = cell.Role == CellRole.Timer ? own : Math.Max(own, column < columns.Count ? columns[column] : own);
            if (cell.Role != CellRole.Timer) column++;
            if (cell.Text.Length > 0) placed.Add(new PlacedCell(cell, t, new Point(rightEdge - own, Y(t)), cell.FontSize, small));
            if (width > 0) rightEdge -= width + Gap(layout);
        }
        var others = row.Cells.Where(c => c.Align != L.TextAlign.Right).ToList();
        double x = rect.X + row.Indent + (row.IconSize > 0 ? row.IconSize + LayoutMetrics.IconGap : 0);
        double available = Math.Max(1, rightEdge - x);
        foreach (var cell in others)
        {
            double share = available / others.Count;
            if (SplitDecimals(cell) is not null)
            {
                // A centred timer: shrink both parts together when it does not fit.
                var (big, small) = Texts(layout, cell, cell.FontSize);
                double size = cell.FontSize * Math.Min(1, share / Math.Max(1, big.Width + small!.Width));
                if (size < cell.FontSize) (big, small) = Texts(layout, cell, size);
                double tw = big.Width + small!.Width;
                double cx = cell.Align == L.TextAlign.Center ? x + (share - tw) / 2 : x;
                placed.Add(new PlacedCell(cell, big, new Point(Math.Max(x, cx), Y(big)), size, small));
                x += share;
                continue;
            }
            var (t, fitted) = Fit(layout, cell, share);
            double tx = cell.Align == L.TextAlign.Center ? x + (share - t.Width) / 2 : x;
            placed.Add(new PlacedCell(cell, t, new Point(Math.Max(x, tx), Y(t)), fitted));
            x += share;
        }
        return placed;
    }

    private static (FormattedText Text, double Size) Fit(L.LayoutDocument layout, LayoutCell cell, double width)
    {
        double size = cell.FontSize;
        var t = Text(layout, cell, size);
        if (t.Width <= width) return (t, size);
        var overflow = layout.Style.Overflow;
        if (overflow == TextOverflow.ShrinkThenEllipsis)
        {
            size = cell.FontSize * Math.Max(Math.Clamp(layout.Style.MinFontScale, 0.5, 1), width / t.Width);
            t = Text(layout, cell, size);
            if (t.Width <= width) return (t, size);
        }
        t = NewText(cell, size); // trimmed: an own copy (cached texts are shared)
        t.MaxTextWidth = Math.Max(1, width);
        t.MaxLineCount = 1;
        t.Trimming = overflow == TextOverflow.Clip ? TextTrimming.None : TextTrimming.CharacterEllipsis;
        return (t, size);
    }

    /// <summary>
    /// A Detailed Timer (see <see cref="LayoutDetailedTimer"/>): drawn as sub-rows, so text fitting, shadows and small
    /// decimals work as in every other row.
    /// </summary>
    private static void DrawDetailedTimer(DrawingContext ctx, L.LayoutDocument layout, EvaluatedComponent e, LayoutRow row, LayoutDetailedTimer d, Rect rect)
    {
        if (row.Cells.Count < 7) return;
        var c = row.Cells;
        DrawRow(ctx, layout, e, new LayoutRow([c[0], c[1]]), rect.WithHeight(d.TopHeight), []);
        var bottom = new Rect(rect.X, rect.Y + d.TopHeight, rect.Width, d.BottomHeight);
        var segment = c[6];
        var (big, small) = Texts(layout, segment, segment.FontSize);
        DrawRow(ctx, layout, e, new LayoutRow([segment]), bottom, []);
        double labels = 0;
        foreach (var label in new[] { c[2], c[4] })
            if (label.Text.Length > 0) labels = Math.Max(labels, Text(layout, label, label.FontSize).Width);
        double width = Math.Max(1, rect.Width - big.Width - (small?.Width ?? 0) - Gap(layout));
        double lineY = bottom.Y;
        foreach (var (label, time, height) in new[] { (c[2], c[3], d.Line1Height), (c[4], c[5], d.Line2Height) })
        {
            if (height <= 0) continue;
            var line = new Rect(rect.X, lineY, width, height);
            DrawRow(ctx, layout, e, new LayoutRow([label]), line, []);
            DrawRow(ctx, layout, e, new LayoutRow([time], Indent: labels + LayoutDetailedTimer.LabelGap), line, []);
            lineY += height;
        }
    }

    /// <summary>
    /// Glyph outlines by text, font and size, built at the origin and drawn translated: unchanged texts (names, labels,
    /// finished times) are not rebuilt every frame. Bounded; cleared when full.
    /// </summary>
    private static readonly RenderCache<(string Text, bool Decimals, double Width, string Family, bool Bold, bool Italic, double Size), Geometry?> Outlines = new(512);

    /// <summary>For benchmarks and tests: outline geometries built so far.</summary>
    internal static long OutlineBuilds;

    private static void DrawOutline(DrawingContext ctx, FormattedText text, LayoutCell cell, double size, Point origin, LayoutColor color, bool decimals = false)
    {
        // The cell's text, which part (digits or smaller decimals) and the measured width (a trimmed text is narrower).
        var key = (cell.Text, decimals, Math.Round(text.WidthIncludingTrailingWhitespace, 2), cell.Family, cell.Bold, cell.Italic, size);
        if (!Outlines.TryGet(key, out var geometry))
        {
            geometry = text.BuildGeometry(default);
            Outlines.Add(key, geometry);
            OutlineBuilds++;
        }
        if (geometry is null) return;
        using (ctx.PushTransform(Matrix.CreateTranslation(origin.X, origin.Y)))
            ctx.DrawGeometry(null, new Pen(Brush(color), LayoutMetrics.OutlineWidth(size), lineJoin: PenLineJoin.Round), geometry);
    }

    /// <summary>The shadow copy of a placed text: the same text in the shadow colour (cached; a trimmed text is copied with its trimming).</summary>
    private static FormattedText ShadowText(FormattedText text, LayoutCell cell, double size, LayoutColor shadow, string? part)
    {
        var shadowCell = cell with { Color = shadow, Color2 = null };
        if (!(text.MaxTextWidth > 0) || double.IsInfinity(text.MaxTextWidth)) return Text(null!, shadowCell, size, part);
        var trimmed = NewText(shadowCell, size, part);
        trimmed.MaxTextWidth = text.MaxTextWidth;
        trimmed.MaxLineCount = 1;
        trimmed.Trimming = text.Trimming;
        return trimmed;
    }

    private static void DrawRow(DrawingContext ctx, L.LayoutDocument layout, EvaluatedComponent e, LayoutRow row, Rect rect, IReadOnlyList<double> columns)
    {
        var band = new Rect(rect.X - 4, rect.Y, rect.Width + 8, rect.Height);
        if (row.SeparatorThickness > 0)
        {
            ctx.FillRectangle(Brush(row.Highlight ?? new LayoutColor(64, 255, 255, 255)), band.WithHeight(row.SeparatorThickness));
            return;
        }
        if (row.Fill is { } fill) ctx.FillRectangle(Brush(fill, row.Fill2), band);
        if (row.Highlight is { } h) ctx.FillRectangle(Brush(h, row.Highlight2), band);
        using (ctx.PushClip(band))
            foreach (var p in PlaceRow(layout, row, rect, columns))
            {
                if (e.Shadow is { } sc)
                {
                    // LiveSplit's drop shadow: the text in the shadow colour 1 px and 2 px down and right, then the text.
                    var shadow = ShadowText(p.Text, p.Cell, p.FontSize, sc, p.Small is null ? null : SplitDecimals(p.Cell)?.Big);
                    var smallShadow = p.Small is null ? null : ShadowText(p.Small, p.Cell, p.FontSize * p.Cell.DecimalScale, sc, SplitDecimals(p.Cell)?.Small);
                    for (int d = 1; d <= 2; d++)
                    {
                        ctx.DrawText(shadow, p.Origin + new Vector(d, d));
                        if (smallShadow is not null) ctx.DrawText(smallShadow, p.SmallOrigin + new Vector(d, d));
                    }
                }
                if (e.Outline is { } oc)
                {
                    // LiveSplit's text outline: the glyph outlines stroked (round joins) under the text.
                    DrawOutline(ctx, p.Text, p.Cell, p.FontSize, p.Origin, oc);
                    if (p.Small is not null) DrawOutline(ctx, p.Small, p.Cell, p.FontSize * p.Cell.DecimalScale, p.SmallOrigin, oc, decimals: true);
                }
                ctx.DrawText(p.Text, p.Origin);
                if (p.Small is not null) ctx.DrawText(p.Small, p.SmallOrigin);
            }
    }
}

/// <summary>
/// A bounded cache in two generations: entries go into the new one; when it is full it becomes the old one (the
/// previous old one is dropped). A hit in the old generation moves the entry back. At most 2 × capacity entries.
/// </summary>
internal sealed class RenderCache<TKey, TValue>(int capacity) where TKey : notnull
{
    private Dictionary<TKey, TValue> _new = [], _old = [];
    public int Count => _new.Count + _old.Count;

    public bool TryGet(TKey key, out TValue value)
    {
        if (_new.TryGetValue(key, out value!)) return true;
        if (!_old.Remove(key, out value!)) return false;
        Add(key, value);
        return true;
    }

    public void Add(TKey key, TValue value)
    {
        if (_new.Count >= capacity)
        {
            _old = _new;
            _new = new Dictionary<TKey, TValue>(capacity);
        }
        _new[key] = value;
    }

    public void Clear()
    {
        _new.Clear();
        _old.Clear();
    }
}

