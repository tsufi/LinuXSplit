using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using LinuxSplit.Configuration;
using LinuxSplit.Layout;
using LinuxSplit.Timing;

namespace LinuxSplit.Web;

/// <summary>What displays read from the application. The engine stays the only source of timing.</summary>
public interface IDisplaySource
{
    /// <summary>Authoritative snapshot of the timer engine.</summary>
    TimerDisplayState State();
    /// <summary>The engine's monotonic clock (same clock as <see cref="TimingBasis.MonotonicMs"/>).</summary>
    double NowMs { get; }
    /// <summary>"active" or "layout:&lt;name&gt;"; null if missing. Built-in layouts are resolved by the server.</summary>
    LayoutDocument? Layout(string spec);
    AutosplitterInfo? Autosplitter { get; }
    IReadOnlySet<int>? ToggledSections { get; }
    /// <summary>Game and segment icon files of the current run (null = none).</summary>
    LayoutIcons? Icons => null;
    /// <summary>Today's run statistics as JSON (attempts, resets, completed, last reset split), or null.</summary>
    JsonObject? Statistics => null;
    /// <summary>Values of the Counter components of <paramref name="layout"/> (null = their initial values).</summary>
    IReadOnlyList<int>? Counters(LayoutDocument layout) => null;
    /// <summary>Global hotkeys are registered and not paused (Hotkey Indicator).</summary>
    bool GlobalHotkeysActive => false;
    /// <summary>
    /// A blurred copy of a background image (an image file, usually smaller) and the original image's size, so browsers
    /// show LiveSplit's blur with its edges exactly; null: the page blurs the image itself (CSS, edges fade slightly).
    /// </summary>
    BlurredImage? BlurredBackground(string path, double sigma) => null;
    /// <summary>
    /// How often the image file at <paramref name="path"/> was replaced or changed while in use (0 = never or unknown).
    /// It is part of the image's address, so pages load a changed file instead of showing the one they have.
    /// </summary>
    long ImageVersion(string path) => 0;
}

/// <summary>A pre-blurred background image file and the size of the image it was made from.</summary>
public sealed record BlurredImage(string Path, double Width, double Height);

/// <summary>
/// The per-display message of the display protocol (version 1). The layout part is the shared renderer-independent
/// model (<see cref="LayoutEvaluator"/>); timer cells carry their source and decimals so clients animate them from
/// the timing basis instead of receiving frames.
/// </summary>
public static class DisplaySnapshot
{
    public const int ProtocolVersion = 1;

    private static readonly JsonSerializerOptions StateJson = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static string Css(LayoutColor c) =>
        c.A == 255 ? $"#{c.R:x2}{c.G:x2}{c.B:x2}" : $"rgba({c.R},{c.G},{c.B},{(c.A / 255.0).ToString("0.###", CultureInfo.InvariantCulture)})";

    private static string Css(string color, string fallback = "#00000000") => Css(LayoutColor.Parse(color, LayoutColor.Parse(fallback, default)));

    /// <summary>
    /// CSS background colour or gradient for a layout background. An image is drawn separately (see <see cref="Image"/>),
    /// so its opacity does not fade the colour behind it.
    /// </summary>
    public static string? Background(Background? b, Func<string, string?> imageUrl)
    {
        if (b is null) return null;
        return b.Kind switch
        {
            BackgroundKind.VerticalGradient or BackgroundKind.VerticalDelta => $"linear-gradient(to bottom, {Css(b.Color1)}, {Css(b.Color2)})",
            BackgroundKind.HorizontalGradient or BackgroundKind.HorizontalDelta => $"linear-gradient(to right, {Css(b.Color1)}, {Css(b.Color2)})",
            _ => Css(b.Color1),
        };
    }

    /// <summary>A background image as drawing instructions (url, CSS size/position/repeat, opacity), or null.</summary>
    public static JsonObject? Image(Background? b, Func<string, string?> imageUrl, Func<string, double, BlurredImage?>? blurred = null)
    {
        if (b is not { Kind: BackgroundKind.Image } || imageUrl(b.ImagePath) is not { } url) return null;
        double opacity = double.IsFinite(b.ImageOpacity) ? Math.Clamp(b.ImageOpacity, 0, 1) : 1;
        if (opacity <= 0) return null;
        var (size, position, repeat) = LayoutImages.Css(b.ImageFit, b.ImageAlign);
        var image = new JsonObject { ["u"] = url, ["sz"] = size, ["p"] = position, ["r"] = repeat, ["o"] = Math.Round(opacity, 3) };
        if (LayoutImages.BlurSigma(b.ImageBlur) is var sigma and > 0)
        {
            if (blurred?.Invoke(b.ImagePath, sigma) is { } pre && imageUrl(pre.Path) is { } preUrl)
            {
                // The app's own blurred copy (edges as in LiveSplit). It is smaller than the original: original-size
                // placements (Center, Tile) get the original size explicitly.
                image["u"] = preUrl;
                if (size == "auto") image["sz"] = string.Create(CultureInfo.InvariantCulture, $"{Math.Round(pre.Width, 2)}px {Math.Round(pre.Height, 2)}px");
            }
            else image["b"] = Math.Round(sigma, 2); // LiveSplit's ImageBlur in source-image pixels; the page converts it (CSS blur)
        }
        return image;
    }

    /// <summary>A border as CSS, or null.</summary>
    private static string? Border(LayoutColor? color, double thickness) =>
        color is { } c && thickness > 0 ? $"{Math.Round(thickness, 2).ToString(CultureInfo.InvariantCulture)}px solid {Css(c)}" : null;

    /// <summary>A CSS font stack: the family, its fallbacks for fonts from other systems, then a generic family.</summary>
    public static string FontStack(string family)
    {
        static string Quote(string f) => "\"" + f.Replace("\"", "").Replace("\\", "").Replace("<", "") + "\"";
        var families = FontFallbacks.For(family).Select(Quote).ToList();
        return families.Count == 0 ? "\"JetBrains Mono\", system-ui, sans-serif" : string.Join(", ", families) + ", " + FontFallbacks.Generic(family);
    }

    /// <summary>LiveSplit's drop shadow as CSS (1 px and 2 px down and right), or null.</summary>
    public static string? Shadow(LayoutStyle style) =>
        style.DropShadows && LayoutColor.Parse(style.ShadowColor, default) is { A: > 0 } c ? $"1px 1px 0 {Css(c)}, 2px 2px 0 {Css(c)}" : null;

    /// <summary>Builds the snapshot for one display. <paramref name="layout"/> null means a theme display.</summary>
    public static JsonObject Build(WebDisplay display, IDisplaySource source, LayoutDocument? layout, string? themeId, Func<string, string?> imageUrl)
    {
        var state = source.State();
        double now = source.NowMs;
        var b = state.Basis;
        var message = new JsonObject
        {
            ["type"] = "snapshot",
            ["v"] = ProtocolVersion,
            ["now"] = now,
            ["display"] = new JsonObject
            {
                ["id"] = display.Id, ["name"] = display.Name, ["width"] = display.Width, ["height"] = display.Height,
                ["scale"] = display.Scale, ["transparent"] = display.Transparent, ["fps"] = display.Fps,
                ["font"] = display.FontFamily.Length > 0 ? FontStack(display.FontFamily) : null,
                ["options"] = new JsonObject([.. display.ThemeOptions.Select(kv => KeyValuePair.Create(kv.Key, (JsonNode?)kv.Value))]),
            },
            ["timer"] = new JsonObject
            {
                ["phase"] = state.Phase, ["method"] = state.TimingMethod,
                ["basis"] = new JsonObject
                {
                    ["monotonicMs"] = b.MonotonicMs, ["realMs"] = b.RealMs, ["realRunning"] = b.RealRunning,
                    ["gameMs"] = b.GameMs, ["gameRunning"] = b.GameRunning, ["gameTimePaused"] = b.GameTimePaused,
                },
            },
            ["state"] = JsonSerializer.SerializeToNode(state, StateJson),
            ["stats"] = source.Statistics?.DeepClone(),
        };
        if (layout is null)
        {
            message["layout"] = new JsonObject { ["kind"] = "theme", ["theme"] = themeId };
            return message;
        }
        double? available = display.Height > 0 ? display.Height / Math.Max(0.1, display.Scale) : null;
        var evaluated = LayoutEvaluator.Evaluate(layout, state, now, source.Autosplitter, source.ToggledSections, null, available, source.Icons, source.Counters(layout), source.GlobalHotkeysActive);
        var components = new JsonArray();
        foreach (var e in evaluated)
        {
            var rows = new JsonArray();
            foreach (var row in e.Rows)
            {
                var cells = new JsonArray();
                foreach (var c in row.Cells)
                {
                    var cell = new JsonObject
                    {
                        ["t"] = c.Text, ["c"] = Css(c.Color), ["a"] = c.Align.ToString().ToLowerInvariant(), ["s"] = c.FontSize,
                        ["b"] = c.Bold, ["r"] = c.Role.ToString().ToLowerInvariant(),
                    };
                    if (c.Family.Length > 0) cell["f"] = FontStack(c.Family);
                    if (c.Italic) cell["i"] = true;
                    if (c.Color2 is { } c2) cell["c2"] = Css(c2);
                    if (c.DecimalScale < 0.999) cell["ds"] = Math.Round(c.DecimalScale, 3);
                    if (c.DecimalColor is { } dc) cell["dc"] = Css(dc);
                    if (c.DecimalColor2 is { } dc2) cell["dc2"] = Css(dc2);
                    if (c.Rainbow) cell["rb"] = true;
                    if (c.Live is { } live)
                    {
                        // Animated by the client from the timing basis: value = time − o.
                        cell["g"] = live.Game;
                        cell["d"] = Math.Clamp(live.Decimals, 0, 3);
                        if (live.OffsetMs != 0) cell["o"] = live.OffsetMs;
                        if (live.Digits != TimeDigits.Automatic) cell["fm"] = live.Digits == TimeDigits.Hours ? "h" : "m";
                    }
                    cells.Add(cell);
                }
                var r = new JsonObject
                {
                    ["h"] = row.Highlight is { } h ? Css(h) : null, ["sep"] = row.SeparatorThickness, ["indent"] = row.Indent,
                    ["section"] = row.Section, ["height"] = LayoutMetrics.RowHeight(row), ["cells"] = cells,
                };
                if (row.Highlight2 is { } h2) r["h2"] = Css(h2);
                if (row.Fill is { } fill) r["f"] = row.Fill2 is { } fill2 ? $"linear-gradient(to bottom, {Css(fill)}, {Css(fill2)})" : Css(fill);
                if (row.Graph is { } graph) r["gr"] = GraphJson(graph);
                // Detailed Timer: heights of the upper part and the two comparison lines (0 = hidden); cells are placed by CSS grid.
                if (row.Detailed is { } detailed) r["dt"] = new JsonArray(Math.Round(detailed.TopHeight, 2), Math.Round(detailed.Line1Height, 2), Math.Round(detailed.Line2Height, 2));
                if (row.IconSize > 0)
                {
                    r["is"] = row.IconSize;
                    r["icon"] = row.Icon is { } icon ? imageUrl(icon) : null;
                }
                rows.Add(r);
            }
            var component = new JsonObject
            {
                ["type"] = e.Component.GetType().Name.Replace("Component", "").ToLowerInvariant(),
                ["background"] = display.Transparent ? null : Background(e.Background, imageUrl),
                ["padding"] = e.Padding, ["fill"] = e.Fill, ["height"] = LayoutMetrics.ContentHeight(e), ["rows"] = rows,
            };
            // Styling (only when set, so unstyled layouts send the same messages as before).
            if (!display.Transparent && Image(e.Background, imageUrl, source.BlurredBackground) is { } image) component["img"] = image;
            if (e.Shadow is { } shadow) component["sh"] = $"1px 1px 0 {Css(shadow)}, 2px 2px 0 {Css(shadow)}";
            if (e.Outline is { } outline) component["ol"] = Css(outline);
            if (e.Opacity < 1) component["op"] = Math.Round(e.Opacity, 3);
            if (Border(e.Border, e.BorderThickness) is { } border) component["bd"] = border;
            if (e.MinHeight > 0) component["mh"] = e.MinHeight;
            if (e.VerticalAlign != VerticalAlign.Top) component["va"] = e.VerticalAlign == VerticalAlign.Center ? "center" : "flex-end";
            if (layout.Direction == LayoutDirection.Horizontal && LayoutMetrics.Clean(e.Component.HorizontalWidth) > 0) component["hw"] = LayoutMetrics.Clean(e.Component.HorizontalWidth);
            components.Add(component);
        }
        message["layout"] = new JsonObject
        {
            ["kind"] = "layout",
            ["name"] = layout.Name,
            ["direction"] = layout.Direction.ToString().ToLowerInvariant(),
            ["width"] = layout.Width,
            ["font"] = FontStack(layout.Style.FontFamily),
            ["background"] = display.Transparent ? null : Background(layout.Style.Background, imageUrl),
            ["overflow"] = layout.Style.Overflow.ToString(),
            ["shadow"] = Shadow(layout.Style),
            ["components"] = components,
            ["img"] = display.Transparent ? null : Image(layout.Style.Background, imageUrl, source.BlurredBackground),
            ["opacity"] = double.IsFinite(layout.Style.Opacity) ? Math.Round(Math.Clamp(layout.Style.Opacity, 0.1, 1), 3) : 1,
            ["border"] = Border(LayoutColor.Parse(layout.Style.BorderColor, default) is { A: > 0 } lb ? lb : null, LayoutMetrics.Clean(layout.Style.BorderThickness)),
            ["pad"] = LayoutMetrics.Clean(layout.Style.LayoutPadding),
            ["gap"] = LayoutMetrics.Clean(layout.Style.ComponentSpacing),
            ["inset"] = LayoutMetrics.Clean(layout.Style.ContentInset),
            ["cellGap"] = LayoutMetrics.Clean(layout.Style.CellSpacing),
            ["report"] = new JsonArray([.. WebCompatibility.Report(layout).Select(r => (JsonNode)r)]),
        };
        return message;
    }

    /// <summary>A graph as drawing instructions for the browser (inline SVG, same geometry as the desktop).</summary>
    public static JsonObject GraphJson(LayoutGraph g)
    {
        static double R(double v) => Math.Round(v, 2);
        var fills = new JsonArray();
        foreach (var f in g.Fills)
            fills.Add(new JsonObject { ["c"] = Css(f.Color), ["p"] = string.Join(" ", f.Points.Select(p => $"{R(p.X).ToString(System.Globalization.CultureInfo.InvariantCulture)},{R(p.Y).ToString(System.Globalization.CultureInfo.InvariantCulture)}")) });
        var lines = new JsonArray();
        foreach (var l in g.Lines)
            lines.Add(new JsonArray(R(l.From.X), R(l.From.Y), R(l.To.X), R(l.To.Y), Css(l.Color), l.Dot ? 1 : 0));
        return new JsonObject
        {
            ["w"] = R(g.NominalWidth), ["h"] = R(g.Height), ["m"] = R(g.Middle), ["b"] = Css(g.Behind), ["a"] = Css(g.Ahead),
            ["gx"] = new JsonArray([.. g.GridX.Select(x => (JsonNode)R(x))]), ["gy"] = new JsonArray([.. g.GridY.Select(y => (JsonNode)R(y))]),
            ["gc"] = Css(g.Grid), ["gw"] = g.GridWidth, ["f"] = fills, ["l"] = lines, ["s"] = Css(g.Shadow), ["lw"] = g.LineWidth, ["sd"] = g.ShadowDirection,
        };
    }

    /// <summary>The snapshot without per-message fields (now, seq): equal keys mean nothing visible changed.</summary>
    public static string ContentKey(JsonObject snapshot)
    {
        var copy = (JsonObject)snapshot.DeepClone();
        copy.Remove("now");
        copy.Remove("seq");
        if (copy["timer"]?["basis"] is JsonObject basis) basis.Remove("monotonicMs");
        if (copy["state"] is JsonObject state && state["basis"] is JsonObject sb)
        {
            sb.Remove("monotonicMs");
            sb.Remove("wallClockUnixMs");
            // Running times are interpolated by clients; only discrete changes matter here.
            if ((bool?)sb["realRunning"] == true) sb.Remove("realMs");
            if ((bool?)sb["gameRunning"] == true) sb.Remove("gameMs");
        }
        if (copy["timer"]?["basis"] is JsonObject tb)
        {
            if ((bool?)tb["realRunning"] == true) tb.Remove("realMs");
            if ((bool?)tb["gameRunning"] == true) tb.Remove("gameMs");
        }
        // Live time texts change every frame and rainbow colours every 100 ms; clients draw them.
        foreach (var comp in copy["layout"]?["components"]?.AsArray() ?? [])
            foreach (var row in comp!["rows"]!.AsArray())
                foreach (var cell in row!["cells"]!.AsArray())
                {
                    if (cell!["g"] is not null) cell.AsObject().Remove("t"); // live times: clients draw them
                    if ((bool?)cell["rb"] == true) cell.AsObject().Remove("c"); // rainbow: clients animate the colour
                }
        return copy.ToJsonString();
    }
}
