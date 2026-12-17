using System.Text.RegularExpressions;

namespace LinuxSplit.Visual;

/// <summary>Result of one check on one frame.</summary>
public readonly record struct Match(bool IsMatch, double Confidence, string Detail = "");

/// <summary>Local text recognition (no network). Implemented by <see cref="TesseractOcr"/>.</summary>
public interface IOcrEngine
{
    bool Available { get; }
    /// <summary>Recognises text in a (small) image; null when recognition failed.</summary>
    string? Recognize(RgbaImage image);
}

/// <summary>
/// Evaluates condition trees against frames. Stateless checks (image, colour, brightness) are cached per frame and
/// region, so several rules reading the same region do not repeat the work; stateful checks (scene change, fades,
/// sequences) keep their history per condition node.
/// </summary>
public sealed class FrameAnalyzer
{
    /// <summary>Longest side used when comparing a region with a reference image (box-filtered: reduces noise and cost).</summary>
    public const int CompareSize = 96;

    private readonly Func<string, RgbaImage?> _assets;
    private readonly IOcrEngine? _ocr;
    private readonly Dictionary<Condition, ConditionState> _state = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<(NormRect, int, int), RgbaImage> _regionCache = [];
    private readonly Dictionary<(string, int, int), RgbaImage> _referenceCache = [];
    private RgbaImage? _frame;
    private TimeSpan _now;

    public FrameAnalyzer(Func<string, RgbaImage?> assets, IOcrEngine? ocr = null, Calibration? calibration = null)
    {
        _assets = assets;
        _ocr = ocr;
        Calibration = calibration ?? new Calibration();
    }

    public Calibration Calibration { get; set; }

    /// <summary>Minimum time between two OCR runs of the same region (OCR is expensive).</summary>
    public TimeSpan OcrInterval { get; set; } = TimeSpan.FromMilliseconds(250);

    private sealed class ConditionState
    {
        public RgbaImage? Previous;
        public readonly Queue<double> Brightness = new();
        public int Step;
        public TimeSpan StepAt;
        public string? Text;
        public TimeSpan? TextAt;
    }

    private ConditionState State(Condition c) => _state.TryGetValue(c, out var s) ? s : _state[c] = new ConditionState();

    /// <summary>Forgets history (after a source interruption, so old frames never complete a fade or sequence).</summary>
    public void Reset() => _state.Clear();

    public void BeginFrame(RgbaImage frame, TimeSpan now)
    {
        _frame = frame;
        _now = now;
        _regionCache.Clear();
    }

    /// <summary>Maps a rule region into the calibrated content area of the frame.</summary>
    public NormRect MapRegion(NormRect r)
    {
        var c = Calibration.Content;
        return new NormRect(c.X + r.X * c.W, c.Y + r.Y * c.H, r.W * c.W, r.H * c.H).Clamp();
    }

    /// <summary>The frame region (calibrated, optionally downscaled so its longest side is at most <paramref name="maxSide"/>).</summary>
    public RgbaImage Region(NormRect region, int maxSide = 0) => Region(region, maxSide, smooth: true);

    /// <param name="smooth">Apply the calibration's smoothing (image checks smooth region and reference alike at comparison size instead).</param>
    public RgbaImage Region(NormRect region, int maxSide, bool smooth)
    {
        if (_frame is null) throw new InvalidOperationException("No frame.");
        var px = MapRegion(region).ToPixels(_frame.Width, _frame.Height);
        int w = px.W, h = px.H;
        if (maxSide > 0 && Math.Max(w, h) > maxSide) { double s = (double)maxSide / Math.Max(w, h); w = Math.Max(1, (int)Math.Round(w * s)); h = Math.Max(1, (int)Math.Round(h * s)); }
        var key = (region, w, smooth ? -h : h);
        if (_regionCache.TryGetValue(key, out var cached)) return cached;
        var img = _frame.Crop(px.X, px.Y, px.W, px.H).Resize(w, h);
        if (Calibration.Brightness != 0 || Calibration.Contrast != 1) img = Adjust(img);
        if (smooth && Calibration.Smoothing > 0) img = Calibrator.Smooth(img, Calibration.Smoothing);
        _regionCache[key] = img;
        return img;
    }

    private RgbaImage Adjust(RgbaImage img)
    {
        var o = img.Clone();
        double k = Calibration.Contrast, b = Calibration.Brightness;
        for (int i = 0; i < o.Pixels.Length; i += 4)
            for (int c = 0; c < 3; c++) o.Pixels[i + c] = (byte)Math.Clamp((o.Pixels[i + c] - 128) * k + 128 + b, 0, 255);
        return o;
    }

    private double Threshold(Condition c) => Math.Clamp(c.Threshold + Calibration.ThresholdOffset, 0, 1);

    public Match Evaluate(Condition c)
    {
        switch (c.Kind)
        {
            case ConditionKind.All:
                {
                    double min = 1; bool all = true;
                    foreach (var ch in c.Children) { var m = Evaluate(ch); all &= m.IsMatch; min = Math.Min(min, m.Confidence); }
                    return new(all && c.Children.Count > 0, min);
                }
            case ConditionKind.Any:
                {
                    double max = 0; bool any = false;
                    foreach (var ch in c.Children) { var m = Evaluate(ch); any |= m.IsMatch; max = Math.Max(max, m.Confidence); }
                    return new(any, max);
                }
            case ConditionKind.Not:
                {
                    if (c.Children.Count != 1) return new(false, 0, "invalid NOT");
                    var m = Evaluate(c.Children[0]);
                    return new(!m.IsMatch, 1 - m.Confidence);
                }
            case ConditionKind.Sequence: return Sequence(c);
            case ConditionKind.Image: return Image(c);
            case ConditionKind.Black:
                {
                    var r = Region(c.Region, 160);
                    double limit = c.Level * 255, dark = 0;
                    int n = r.Width * r.Height;
                    for (int i = 0; i < r.Pixels.Length; i += 4) if (Luma(r.Pixels, i) <= limit) dark++;
                    double f = dark / n;
                    return new(f >= Threshold(c), f, $"{f:P0} dark");
                }
            case ConditionKind.Brightness:
                {
                    double b = MeanBrightness(Region(c.Region, 160));
                    return new(c.Compare == Comparison.Above ? b >= c.Level : b <= c.Level, b, $"brightness {b:0.00}");
                }
            case ConditionKind.Color:
                {
                    if (!ProfileValidator.TryParseColor(c.Color, out var rgb)) return new(false, 0, "invalid colour");
                    var r = Region(c.Region, 160);
                    double hit = 0;
                    for (int i = 0; i < r.Pixels.Length; i += 4)
                        if (Math.Abs(r.Pixels[i] - rgb.R) <= c.Tolerance && Math.Abs(r.Pixels[i + 1] - rgb.G) <= c.Tolerance && Math.Abs(r.Pixels[i + 2] - rgb.B) <= c.Tolerance) hit++;
                    double f = hit / (r.Width * r.Height);
                    return new(f >= Threshold(c), f, $"{f:P0} matching colour");
                }
            case ConditionKind.ColorRange:
                {
                    var r = Region(c.Region, 160);
                    double hit = 0;
                    for (int i = 0; i < r.Pixels.Length; i += 4)
                    {
                        var (h, s, v) = Hsv(r.Pixels[i], r.Pixels[i + 1], r.Pixels[i + 2]);
                        bool hue = c.HueMin <= c.HueMax ? h >= c.HueMin && h <= c.HueMax : h >= c.HueMin || h <= c.HueMax;
                        if (hue && s >= c.SatMin && s <= c.SatMax && v >= c.ValMin && v <= c.ValMax) hit++;
                    }
                    double f = hit / (r.Width * r.Height);
                    return new(f >= Threshold(c), f, $"{f:P0} in colour range");
                }
            case ConditionKind.RegionChange:
                {
                    var r = Region(c.Region, 64);
                    var st = State(c);
                    double change = st.Previous is { } p && p.Width == r.Width && p.Height == r.Height ? MeanAbsDiff(p, r, null) : 0;
                    st.Previous = r;
                    return new(change >= c.Level, change, $"changed {change:P0}");
                }
            case ConditionKind.Fade:
                {
                    var st = State(c);
                    double b = MeanBrightness(Region(c.Region, 64));
                    st.Brightness.Enqueue(b);
                    while (st.Brightness.Count > c.Frames) st.Brightness.Dequeue();
                    if (st.Brightness.Count < c.Frames) return new(false, 0, "measuring");
                    var seq = st.Brightness.ToArray();
                    double delta = seq[^1] - seq[0];
                    int steps = 0, agree = 0;
                    for (int i = 1; i < seq.Length; i++) { steps++; if (c.Fade == FadeDirection.Out ? seq[i] <= seq[i - 1] + 0.01 : seq[i] >= seq[i - 1] - 0.01) agree++; }
                    double amount = c.Fade == FadeDirection.Out ? -delta : delta;
                    bool monotone = agree >= steps * Math.Max(0.5, Threshold(c));
                    return new(amount >= c.Level && monotone, Math.Clamp(amount / Math.Max(0.01, c.Level), 0, 1), $"brightness {seq[0]:0.00}→{seq[^1]:0.00}");
                }
            case ConditionKind.Text: return Text(c);
            default: return new(false, 0, "unknown check");
        }
    }

    private Match Image(Condition c)
    {
        double best = 0;
        string bestId = "";
        RgbaImage? mask = c.Mask is { } m ? _assets(m) : null;
        foreach (var id in c.Assets)
        {
            if (_assets(id) is not { } reference) continue;
            // Multi-scale comparison (image pyramid at 96, 48 and 24 px on the longest side, the reference's aspect):
            // the coarse levels carry layout and colour and survive compression and capture noise, the fine level keeps
            // detail in the score. Regions and references of different resolutions are compared at the same sizes.
            double sim = 0;
            int levels = 0;
            if (c.Method == ImageMethod.Histogram)
            {
                // Histograms at (near) native resolution: resampling would mix colours differently when the region shifts.
                var region = Region(c.Region, 160, smooth: true);
                var refImg = Math.Max(reference.Width, reference.Height) > 160 ? ReferenceAt(id, reference, Math.Max(1, reference.Width * 160 / Math.Max(reference.Width, reference.Height)), Math.Max(1, reference.Height * 160 / Math.Max(reference.Width, reference.Height))) : reference;
                if (Calibration.Smoothing > 0) refImg = Smoothed(id + "@hist", refImg);
                var maskRef = mask is null ? null : ReferenceAt("mask:" + c.Mask, mask, refImg.Width, refImg.Height);
                var maskReg = mask is null ? null : ReferenceAt("mask:" + c.Mask, mask, region.Width, region.Height);
                sim = HistogramSimilarity(refImg, maskRef, region, maskReg);
                levels = 1;
            }
            else for (int size = CompareSize; size >= CompareSize / 4; size /= 2)
            {
                double s = Math.Min(1, (double)size / Math.Max(reference.Width, reference.Height));
                int w = Math.Max(1, (int)Math.Round(reference.Width * s)), h = Math.Max(1, (int)Math.Round(reference.Height * s));
                var region = Region(c.Region, 0, smooth: false).Resize(w, h);
                var refSmall = ReferenceAt(id, reference, w, h);
                if (Calibration.Smoothing > 0)
                {
                    // Smooth both sides at comparison size, so a sharp reference is compared like with like.
                    region = Calibrator.Smooth(region, Calibration.Smoothing);
                    refSmall = Smoothed($"{id}@{w}x{h}", refSmall);
                }
                var maskSmall = mask is null ? null : ReferenceAt("mask:" + c.Mask, mask, w, h);
                // Small global gain differences (capture card levels, auto exposure) are compensated within ±15%;
                // larger ones need calibration, so a dimmed or different scene still fails.
                double gain = Math.Clamp(MeanLuma(refSmall, maskSmall) / Math.Max(1, MeanLuma(region, maskSmall)), 0.87, 1.15);
                sim += 1 - MeanAbsDiff(refSmall, region, maskSmall, gain);
                levels++;
            }
            sim /= levels;
            if (sim > best) { best = sim; bestId = id; }
        }
        return new(best >= Threshold(c), best, bestId.Length > 0 ? $"best {bestId} {best:P1}" : "no reference image");
    }

    private readonly Dictionary<(string, int), RgbaImage> _smoothCache = [];

    private RgbaImage Smoothed(string key, RgbaImage img)
    {
        var k = (key, Calibration.Smoothing);
        if (!_smoothCache.TryGetValue(k, out var r)) _smoothCache[k] = r = Calibrator.Smooth(img, Calibration.Smoothing);
        return r;
    }

    private static double MeanLuma(RgbaImage img, RgbaImage? mask)
    {
        double sum = 0, weight = 0;
        for (int i = 0; i < img.Pixels.Length; i += 4)
        {
            double w = mask is null ? 1 : Luma(mask.Pixels, i) / 255;
            sum += Luma(img.Pixels, i) * w;
            weight += w;
        }
        return weight <= 0 ? 0 : sum / weight;
    }

    private RgbaImage ReferenceAt(string key, RgbaImage img, int w, int h)
    {
        var k = (key, w, h);
        if (!_referenceCache.TryGetValue(k, out var r)) _referenceCache[k] = r = img.Resize(w, h);
        return r;
    }

    private Match Text(Condition c)
    {
        if (_ocr is not { Available: true }) return new(false, 0, "text recognition unavailable (install tesseract)");
        var st = State(c);
        if (st.Text is null || st.TextAt is not { } at || _now - at >= OcrInterval)
        {
            var region = Region(c.Region);
            if (region.Height < 32) region = region.Resize(region.Width * 32 / region.Height, 32); // OCR needs some size
            st.Text = _ocr.Recognize(region) ?? "";
            st.TextAt = _now;
        }
        bool ok = TextMatches(st.Text, c);
        return new(ok, ok ? 1 : 0, $"read \"{(st.Text.Length > 40 ? st.Text[..40] + "…" : st.Text)}\"");
    }

    public static bool TextMatches(string text, Condition c)
    {
        string t = Regex.Replace(text, @"\s+", " ").Trim();
        var cmp = c.CaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        return c.TextMatch switch
        {
            TextMatch.Equals => string.Equals(t, c.Text.Trim(), cmp),
            TextMatch.Regex => SafeRegex(t, c),
            _ => t.Contains(c.Text.Trim(), cmp),
        };
    }

    private static bool SafeRegex(string t, Condition c)
    {
        try { return Regex.IsMatch(t, c.Text, c.CaseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(50)); }
        catch (Exception ex) when (ex is ArgumentException or RegexMatchTimeoutException) { return false; }
    }

    /// <summary>Children must become true in order; each step within WithinMs of the previous one.</summary>
    private Match Sequence(Condition c)
    {
        var st = State(c);
        if (c.Children.Count == 0) return new(false, 0);
        if (st.Step > 0 && c.WithinMs > 0 && _now - st.StepAt > TimeSpan.FromMilliseconds(c.WithinMs)) st.Step = 0; // window expired
        if (st.Step >= c.Children.Count) st.Step = 0; // completed last frame: start over
        var m = Evaluate(c.Children[st.Step]);
        // The next step is checked from the following frame on, so each step needs its own frame.
        if (m.IsMatch)
        {
            st.Step++;
            st.StepAt = _now;
        }
        bool done = st.Step >= c.Children.Count;
        return new(done, (double)st.Step / c.Children.Count, $"step {st.Step}/{c.Children.Count}");
    }

    public static double Luma(byte[] p, int i) => 0.299 * p[i] + 0.587 * p[i + 1] + 0.114 * p[i + 2];

    public static double MeanBrightness(RgbaImage img)
    {
        double sum = 0;
        for (int i = 0; i < img.Pixels.Length; i += 4) sum += Luma(img.Pixels, i);
        return sum / (img.Width * img.Height) / 255;
    }

    /// <summary>Mean absolute RGB difference (0..1); a mask's brightness weights each pixel (black = ignored).</summary>
    public static double MeanAbsDiff(RgbaImage a, RgbaImage b, RgbaImage? mask) => MeanAbsDiff(a, b, mask, 1);

    /// <param name="gain">Multiplies <paramref name="b"/>'s pixels before comparing (brightness compensation).</param>
    public static double MeanAbsDiff(RgbaImage a, RgbaImage b, RgbaImage? mask, double gain)
    {
        double sum = 0, weight = 0;
        for (int i = 0; i < a.Pixels.Length; i += 4)
        {
            double w = mask is null ? 1 : Luma(mask.Pixels, i) / 255 * (mask.Pixels[i + 3] / 255.0);
            if (w <= 0) continue;
            // Transparent reference pixels are ignored too (a cut-out reference is its own mask).
            w *= a.Pixels[i + 3] / 255.0;
            sum += w * (Math.Abs(a.Pixels[i] - Math.Min(255, b.Pixels[i] * gain)) + Math.Abs(a.Pixels[i + 1] - Math.Min(255, b.Pixels[i + 1] * gain)) +
                        Math.Abs(a.Pixels[i + 2] - Math.Min(255, b.Pixels[i + 2] * gain))) / 765.0;
            weight += w;
        }
        return weight <= 0 ? 1 : sum / weight;
    }

    /// <summary>
    /// Intersection of soft-binned 8×8×8 colour histograms (0..1). Each image is histogrammed at its own size with its
    /// own copy of the mask (white = counted) and its transparency, so sizes need not match. Soft binning spreads a
    /// pixel over neighbouring bins, so noise near a bin edge does not flip whole colours.
    /// </summary>
    public static double HistogramSimilarity(RgbaImage reference, RgbaImage? referenceMask, RgbaImage region, RgbaImage? regionMask)
    {
        var a = Histogram(reference, referenceMask, reference);
        var b = Histogram(region, regionMask, null);
        double sum = 0;
        for (int k = 0; k < 512; k++) sum += Math.Min(a[k], b[k]);
        return sum;
    }

    private static double[] Histogram(RgbaImage img, RgbaImage? mask, RgbaImage? alphaFrom)
    {
        var h = new double[512];
        double total = 0;
        Span<int> lo = stackalloc int[3];
        Span<double> f = stackalloc double[3];
        for (int i = 0; i < img.Pixels.Length; i += 4)
        {
            double w = (mask is null ? 1 : Luma(mask.Pixels, i) / 255 * (mask.Pixels[i + 3] / 255.0)) * (alphaFrom is null ? 1 : alphaFrom.Pixels[i + 3] / 255.0);
            if (w <= 0) continue;
            for (int c = 0; c < 3; c++)
            {
                double pos = img.Pixels[i + c] / 32.0 - 0.5; // bin centres at 16, 48, …, 240
                int l = (int)Math.Floor(pos);
                f[c] = pos - l;
                lo[c] = l;
            }
            for (int dr = 0; dr < 2; dr++)
                for (int dg = 0; dg < 2; dg++)
                    for (int db = 0; db < 2; db++)
                    {
                        int r = Math.Clamp(lo[0] + dr, 0, 7), g = Math.Clamp(lo[1] + dg, 0, 7), bl = Math.Clamp(lo[2] + db, 0, 7);
                        double wt = w * (dr == 1 ? f[0] : 1 - f[0]) * (dg == 1 ? f[1] : 1 - f[1]) * (db == 1 ? f[2] : 1 - f[2]);
                        h[r << 6 | g << 3 | bl] += wt;
                    }
            total += w;
        }
        if (total > 0) for (int k = 0; k < 512; k++) h[k] /= total;
        return h;
    }

    public static (double H, double S, double V) Hsv(byte r8, byte g8, byte b8)
    {
        double r = r8 / 255.0, g = g8 / 255.0, b = b8 / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
        double h = d == 0 ? 0 : max == r ? 60 * (((g - b) / d) % 6) : max == g ? 60 * ((b - r) / d + 2) : 60 * ((r - g) / d + 4);
        if (h < 0) h += 360;
        return (h, max == 0 ? 0 : d / max, max);
    }
}

/// <summary>Calibration helpers: black-bar detection, level matching, smoothing and the calibrated preview.</summary>
public static class Calibrator
{
    /// <summary>Box blur with the given radius (separable, clamped edges).</summary>
    public static RgbaImage Smooth(RgbaImage src, int radius)
    {
        radius = Math.Clamp(radius, 0, 3);
        if (radius == 0) return src;
        var tmp = new RgbaImage(src.Width, src.Height);
        var o = new RgbaImage(src.Width, src.Height);
        Pass(src, tmp, radius, horizontal: true);
        Pass(tmp, o, radius, horizontal: false);
        return o;
    }

    private static void Pass(RgbaImage src, RgbaImage dst, int r, bool horizontal)
    {
        int w = src.Width, h = src.Height;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int s0 = 0, s1 = 0, s2 = 0, s3 = 0, n = 0;
                for (int d = -r; d <= r; d++)
                {
                    int xx = horizontal ? Math.Clamp(x + d, 0, w - 1) : x, yy = horizontal ? y : Math.Clamp(y + d, 0, h - 1);
                    int i = (yy * w + xx) * 4;
                    s0 += src.Pixels[i]; s1 += src.Pixels[i + 1]; s2 += src.Pixels[i + 2]; s3 += src.Pixels[i + 3]; n++;
                }
                int j = (y * w + x) * 4;
                dst.Pixels[j] = (byte)(s0 / n); dst.Pixels[j + 1] = (byte)(s1 / n); dst.Pixels[j + 2] = (byte)(s2 / n); dst.Pixels[j + 3] = (byte)(s3 / n);
            }
    }

    /// <summary>
    /// Finds the game picture inside black bars (letterbox, pillarbox or both): edge rows/columns that are almost
    /// black are trimmed. Returns the full frame when no bars are found.
    /// </summary>
    public static NormRect DetectContent(RgbaImage frame, double blackLevel = 0.08)
    {
        var img = frame.Width > 640 ? frame.Resize(640, Math.Max(1, frame.Height * 640 / frame.Width)) : frame;
        int w = img.Width, h = img.Height;
        double limit = blackLevel * 255;
        bool Dark(int x0, int y0, int x1, int y1)
        {
            int bright = 0, n = 0;
            for (int y = y0; y < y1; y++) for (int x = x0; x < x1; x++) { n++; if (FrameAnalyzer.Luma(img.Pixels, (y * w + x) * 4) > limit) bright++; }
            return n > 0 && bright <= n * 0.01; // tolerate a few noisy pixels
        }
        int top = 0, bottom = h, left = 0, right = w;
        while (top < h / 2 && Dark(0, top, w, top + 1)) top++;
        while (bottom > h / 2 && Dark(0, bottom - 1, w, bottom)) bottom--;
        while (left < w / 2 && Dark(left, top, left + 1, bottom)) left++;
        while (right > w / 2 && Dark(right - 1, top, right, bottom)) right--;
        if (top >= h / 2 || left >= w / 2) return NormRect.Full; // all black: no content to find
        return new NormRect((double)left / w, (double)top / h, (double)(right - left) / w, (double)(bottom - top) / h).Clamp();
    }

    /// <summary>
    /// Brightness and contrast that make <paramref name="captured"/> match <paramref name="reference"/> in mean and
    /// spread (e.g. a capture card with a different black level or a darker emulator shader).
    /// </summary>
    public static (double Brightness, double Contrast) SuggestLevels(RgbaImage captured, RgbaImage reference)
    {
        var (mc, sc) = Stats(captured);
        var (mr, sr) = Stats(reference);
        double k = sc < 1 ? 1 : Math.Clamp(sr / sc, 0.25, 4);
        double b = mr - (mc - 128) * k - 128; // v' = (v - 128)·k + 128 + b
        return (Math.Clamp(b, -255, 255), k);
    }

    private static (double Mean, double Std) Stats(RgbaImage img)
    {
        double sum = 0, sq = 0;
        int n = img.Width * img.Height;
        for (int i = 0; i < img.Pixels.Length; i += 4) { double l = FrameAnalyzer.Luma(img.Pixels, i); sum += l; sq += l * l; }
        double mean = sum / n;
        return (mean, Math.Sqrt(Math.Max(0, sq / n - mean * mean)));
    }

    /// <summary>The frame as recognition sees it: content area cropped, levels and smoothing applied.</summary>
    public static RgbaImage Preview(RgbaImage frame, Calibration c)
    {
        var a = new FrameAnalyzer(_ => null, calibration: c);
        a.BeginFrame(frame, TimeSpan.Zero);
        var region = a.Region(NormRect.Full);
        return region;
    }
}
