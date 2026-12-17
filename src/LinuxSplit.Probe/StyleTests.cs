using System.Text.Json.Nodes;
using System.Xml.Linq;
using LinuxSplit.Configuration;
using LinuxSplit.Layout;
using LinuxSplit.Timing;
using LinuxSplit.Web;

/// <summary>
/// Stage E.3 styling: text outlines and shadows, value colours, own times fonts, opacity, borders, alternating and
/// subsplit row backgrounds, LiveSplit's delta-coloured timer backgrounds, image placement, layout spacing, their
/// LiveSplit import/export, and the same styling in the web display (snapshot and a headless browser when available).
/// </summary>
internal static class StyleTests
{
    private static readonly List<string> Failures = [];
    private static void Check(bool ok, string what) { if (!ok) Failures.Add(what); }
    private static TimeSpan S(double s) => TimeSpan.FromSeconds(s);

    internal static int SelfTest()
    {
        Failures.Clear();
        try
        {
            Resolution();
            RowBackgrounds();
            DeltaBackground();
            Spacing();
            Images();
            Blur();
            Lsl();
            Web();
            Browser().GetAwaiter().GetResult();
        }
        catch (Exception ex) { Failures.Add("unexpected " + ex); }
        if (Failures.Count > 0)
        {
            foreach (var f in Failures) Console.Error.WriteLine($"FAIL: style: {f}");
            return 3;
        }
        Console.WriteLine("PASS: style (outlines, shadows, value colours, times fonts, opacity, borders, alternating and subsplit rows, " +
                          "delta timer backgrounds, image fit/alignment, layout spacing; LiveSplit import/export; web snapshot and browser)");
        return 0;
    }

    /// <summary>LiveSplit's background image blur (Stage F.4): sigma, the downscaling plan and the Gaussian blur itself.</summary>
    private static void Blur()
    {
        Check(LayoutImages.BlurSigma(0.45) == 4.5 && LayoutImages.BlurSigma(2) == 10 && LayoutImages.BlurSigma(double.NaN) == 0 && LayoutImages.BlurSigma(-1) == 0,
            "blur: ImageBlur × 10 image pixels, clamped");
        var (scale, sigma) = LayoutImages.BlurPlan(10);
        Check(Math.Abs(scale - 10 / 1.5) < 1e-9 && Math.Abs(sigma - 1.5) < 1e-9 && LayoutImages.BlurPlan(1.5) == (1, 1.5) && LayoutImages.BlurPlan(0) == (1, 0),
            $"blur: wide blurs downscale first ({scale}, {sigma})");
        const int w = 21, h = 21;
        byte[] Solid(byte v) => Enumerable.Repeat(v, w * h * 4).ToArray();
        var flat = Solid(120);
        LayoutImages.Blur(flat, w, h, 2.5);
        Check(flat.All(b => b == 120), "blur: a flat image stays flat, edges included (edge pixels repeat, no dark border)");
        var dot = Solid(0);
        for (int c = 0; c < 4; c++) dot[(10 * w + 10) * 4 + c] = 255;
        LayoutImages.Blur(dot, w, h, 2);
        int At(int x, int y) => dot[(y * w + x) * 4];
        Check(At(10, 10) < 255 && At(10, 10) > At(11, 10) && At(11, 10) == At(9, 10) && At(10, 11) == At(10, 9) && At(11, 10) == At(10, 11) && At(0, 0) == 0,
            $"blur: a point spreads evenly in all directions ({At(10, 10)}, {At(11, 10)}, {At(9, 10)}, {At(10, 11)})");
        long sum = 0;
        for (int i = 0; i < w * h; i++) sum += dot[i * 4];
        Check(Math.Abs(sum - 255) <= 26, $"blur: brightness is kept within 10 % (tails below half a level round to 0 in 8 bits; {sum} of 255)");
        var untouched = Solid(7);
        untouched[0] = 200;
        LayoutImages.Blur(untouched, w, h, 0);
        Check(untouched[0] == 200, "blur: no blur leaves the image unchanged");

        // Web snapshot: the blur is sent in image pixels; no blur sends nothing.
        var bg = new Background { Kind = BackgroundKind.Image, ImagePath = "/x.png", ImageBlur = 0.3 };
        Check((double?)DisplaySnapshot.Image(bg, _ => "/img/x")?["b"] == 3 && DisplaySnapshot.Image(new Background { Kind = BackgroundKind.Image, ImagePath = "/x.png" }, _ => "/img/x")?["b"] is null,
            "blur: the browser display gets the blur");
    }

    private static IReadOnlyList<EvaluatedComponent> Eval(LayoutDocument layout, TimerEngine e, ManualTimerClock c, double? height = null) =>
        LayoutEvaluator.Evaluate(layout, e.Snapshot(), c.Now.TotalMilliseconds, availableHeight: height);

    private static void Resolution()
    {
        var (e, c) = ComponentTests.Run3();
        var sob = new SumOfBestComponent { ValueColor = "#FF00FF00", TimesFont = new FontSpec { Family = "Mono X", Size = 20, Bold = true } };
        var text = new TextComponent { Left = "L", Right = "R", ShadowColor = "#00000000", OutlineColor = "#FF112233", Opacity = 0.5, BorderColor = "#FFFF0000", BorderThickness = 2 };
        var plain = new PreviousSegmentComponent { Opacity = 7, BorderThickness = 3 };
        var layout = new LayoutDocument { Components = [sob, text, plain] };
        layout.Style.DropShadows = true;
        layout.Style.TextOutlineColor = "#80FFFFFF";
        var r = Eval(layout, e, c);
        var value = r[0].Rows[0].Cells[^1];
        Check(value.Color == new LayoutColor(255, 0, 255, 0) && r[0].Rows[0].Cells[0].Color != value.Color, "value colour on the value only");
        Check(value.Family == "Mono X" && value.FontSize == 20 && value.Bold, $"own times font ({value.Family} {value.FontSize} {value.Bold})");
        Check(r[0].Shadow is { A: 0x80 } && r[0].Outline == new LayoutColor(0x80, 255, 255, 255), "layout shadow and outline are inherited");
        Check(r[1].Shadow is null && r[1].Outline == new LayoutColor(255, 0x11, 0x22, 0x33), "a transparent component shadow turns it off; own outline colour");
        Check(r[1].Opacity == 0.5 && r[1].Border == new LayoutColor(255, 255, 0, 0) && r[1].BorderThickness == 2, "component opacity and border");
        Check(r[2].Opacity == 1 && r[2].Border is null && r[2].BorderThickness == 0, "opacity is clamped; a border needs a colour");
        Check(Math.Abs(LayoutMetrics.OutlineWidth(20) - 3.2) < 1e-9, "LiveSplit's outline width (2.1 + 5.5 % of the size)");
        var counter = new CounterComponent { ValueColor = "#FF0000FF" };
        var cv = Eval(new LayoutDocument { Components = [counter] }, e, c)[0].Rows[0].Cells[^1];
        Check(cv.Color == new LayoutColor(255, 0, 0, 255), "text values (Counter) take the value colour too");
    }

    private static void RowBackgrounds()
    {
        var (e, c) = ComponentTests.Run3();
        var splits = new SplitsComponent { AutoFill = false, VisibleSplits = 3, ShowIcons = false, Background = new Background { Kind = BackgroundKind.Alternating, Color1 = "#10FFFFFF", Color2 = "#20FFFFFF" } };
        var r = Eval(new LayoutDocument { Components = [splits] }, e, c)[0];
        Check(r.Background is null && r.Rows.Select(x => x.Fill?.A).SequenceEqual(new byte?[] { 0x10, 0x20, 0x10 }), "alternating split rows: Color1, Color2, Color1; no component background");
        splits.ShowColumnLabels = true;
        r = Eval(new LayoutDocument { Components = [splits] }, e, c)[0];
        Check(r.Rows.Skip(1).Select(x => x.Fill?.A).SequenceEqual(new byte?[] { 0x20, 0x10, 0x20 }), "column labels shift the alternation (LiveSplit)");
        splits.TwoRows = true;
        r = Eval(new LayoutDocument { Components = [splits] }, e, c)[0];
        Check(r.Rows[1].Fill == r.Rows[2].Fill && r.Rows[1].Fill is not null, "two rows share the split's background");
        var other = new TextComponent { Left = "x", Background = new Background { Kind = BackgroundKind.Alternating, Color1 = "#FF010101" } };
        Check(Eval(new LayoutDocument { Components = [other] }, e, c)[0].Background?.Kind == BackgroundKind.Alternating, "other components keep it (drawn as the first colour)");

        var run = Run.Create("G", "C", "-A1", "{A}A2", "B");
        var clock = new ManualTimerClock();
        var engine = new TimerEngine(run, clock);
        var sub = new SubsplitsComponent { AutoFill = false, VisibleSplits = 10, ShowIcons = false, SubsplitColor = "#30FF0000", SubsplitColor2 = "#60FF0000" };
        var rows = Eval(new LayoutDocument { Components = [sub] }, engine, clock)[0].Rows.Where(x => x.Cells.Count > 0).ToList();
        var a1 = rows.First(x => x.Cells[0].Text == "A1");
        Check(a1.Fill == new LayoutColor(0x30, 255, 0, 0) && a1.Fill2 == new LayoutColor(0x60, 255, 0, 0) && rows.First(x => x.Cells[0].Text == "B").Fill is null,
            "subsplit rows get the subsplit background (gradient), single splits do not");
    }

    private static void DeltaBackground()
    {
        var (e, c) = ComponentTests.Run3();
        c.Advance(S(30)); // 30 s into a 60 s PB split: ahead
        var timer = new TimerComponent { Background = new Background { Kind = BackgroundKind.PlainDelta, Color1 = "#FF000000" } };
        var layout = new LayoutDocument { Components = [timer] };
        var ahead = LayoutColor.Parse(layout.Style.AheadColor, default);
        var (h, s, v) = ahead.ToHsv();
        var expected = LayoutColor.FromHsv(h, s * 0.5, v * 0.25) with { A = (byte)(255 * 7 / 12) };
        var bg = Eval(layout, e, c)[0].Background;
        Check(bg is { Kind: BackgroundKind.Solid } && bg.Color1 == expected.ToString(), $"LiveSplit's PlainWithDeltaColor from the ahead colour ({bg?.Color1} vs {expected})");
        timer.Background.Kind = BackgroundKind.VerticalDelta;
        bg = Eval(layout, e, c)[0].Background;
        Check(bg is { Kind: BackgroundKind.VerticalGradient } && LayoutColor.Parse(bg.Color1, default).A == 255 / 6 && LayoutColor.Parse(bg.Color2, default).A == 255,
            "VerticalWithDeltaColor: 1/6 alpha to full");
        c.Advance(S(60)); // 90 s: behind
        bg = Eval(layout, e, c)[0].Background;
        var behind = LayoutColor.Parse(layout.Style.BehindColor, default).ToHsv();
        Check(LayoutColor.Parse(bg!.Color2, default) == LayoutColor.FromHsv(behind.H, behind.S * 0.5, behind.V * 0.25), "the colour follows the timer (behind)");
    }

    private static void Spacing()
    {
        var (e, c) = ComponentTests.Run3();
        var text = new TextComponent { Left = "x", MinHeight = 80 };
        var layout = new LayoutDocument { Components = [text, new SplitsComponent { ShowIcons = false }] };
        var r = Eval(layout, e, c, 400);
        Check(LayoutMetrics.ContentHeight(r[0]) == 80, "minimum height");
        int rowsPlain = r[1].Rows.Count;
        layout.Style.LayoutPadding = 30;
        layout.Style.ComponentSpacing = 20;
        layout.Style.BorderThickness = 5;
        Check(LayoutMetrics.Chrome(layout.Style, 2) == 2 * 35 + 20, "chrome: border and padding on both sides, spacing between components");
        var splits = new SplitsComponent { ShowIcons = false };
        var three = Run.Create("G", "C", [.. Enumerable.Range(1, 30).Select(i => $"S{i}")]);
        var big = new TimerEngine(three, new ManualTimerClock());
        layout.Components[1] = splits;
        int fewer = Eval(layout, big, new ManualTimerClock(), 400)[1].Rows.Count;
        layout.Style.LayoutPadding = layout.Style.ComponentSpacing = layout.Style.BorderThickness = 0;
        int more = Eval(layout, big, new ManualTimerClock(), 400)[1].Rows.Count;
        Check(fewer < more, $"auto-fill split lists leave room for padding and spacing ({fewer} < {more} rows)");
        layout.Style.LayoutPadding = double.NaN;
        layout.Style.ComponentSpacing = -10;
        Check(LayoutMetrics.Chrome(layout.Style, 3) == 0, "invalid spacing values count as 0");
        var wide = new TextComponent { HorizontalWidth = 100 };
        var widths = LayoutMetrics.Widths([new EvaluatedComponent(wide, [], null, 0), new EvaluatedComponent(new TextComponent(), [], null, 0), new EvaluatedComponent(new TextComponent(), [], null, 0)], 500);
        Check(widths.SequenceEqual([100.0, 200.0, 200.0]), $"horizontal widths: own width, the rest shared ({string.Join(",", widths)})");
        Check(rowsPlain > 0, "split rows evaluated");
    }

    private static void Images()
    {
        // A 200×100 image in a 100×100 area.
        Check(LayoutImages.Place(200, 100, 0, 0, 100, 100, ImageFit.Fill, ImageAlign.Center) == (-50, 0, 200, 100), "Fill covers and crops the centre (LiveSplit)");
        Check(LayoutImages.Place(200, 100, 0, 0, 100, 100, ImageFit.Fill, ImageAlign.Left) == (0, 0, 200, 100), "Fill aligned left keeps the left part");
        Check(LayoutImages.Place(200, 100, 0, 0, 100, 100, ImageFit.Fit, ImageAlign.Center) == (0, 25, 100, 50), "Fit shows the whole image");
        Check(LayoutImages.Place(200, 100, 0, 0, 100, 100, ImageFit.Fit, ImageAlign.Bottom) == (0, 50, 100, 50), "Fit aligned to the bottom");
        Check(LayoutImages.Place(200, 100, 10, 20, 100, 100, ImageFit.Stretch, ImageAlign.Center) == (10, 20, 100, 100), "Stretch");
        Check(LayoutImages.Place(200, 100, 0, 0, 100, 100, ImageFit.Center, ImageAlign.Center) == (-50, 0, 200, 100), "Center: original size");
        Check(LayoutImages.Css(ImageFit.Fill, ImageAlign.Center) == ("cover", "center", "no-repeat") && LayoutImages.Css(ImageFit.Tile, ImageAlign.Center).Repeat == "repeat" &&
              LayoutImages.Css(ImageFit.Fit, ImageAlign.Top) == ("contain", "center top", "no-repeat"), "CSS equivalents");
    }

    private static void Lsl()
    {
        string xml = """
            <Layout version="1.6.1"><Mode>Vertical</Mode><VerticalWidth>300</VerticalWidth><Settings><TextColor>FFFFFFFF</TextColor><TextOutlineColor>FF000000</TextOutlineColor><Opacity>0.8</Opacity></Settings><Components>
              <Component><Path>LiveSplit.Splits.dll</Path><Settings><Version>1.6</Version><BackgroundColor>10FFFFFF</BackgroundColor><BackgroundColor2>20FFFFFF</BackgroundColor2><BackgroundGradient>Alternating</BackgroundGradient></Settings></Component>
              <Component><Path>LiveSplit.Timer.dll</Path><Settings><Version>1.5</Version><BackgroundColor>FF000000</BackgroundColor><BackgroundColor2>FF222222</BackgroundColor2><BackgroundGradient>VerticalWithDeltaColor</BackgroundGradient></Settings></Component>
              <Component><Path>LiveSplit.SumOfBest.dll</Path><Settings><Version>1.4</Version><OverrideTextColor>True</OverrideTextColor><TextColor>FF00FF00</TextColor><OverrideTimeColor>True</OverrideTimeColor><TimeColor>FFFF00FF</TimeColor></Settings></Component>
              <Component><Path>LiveSplit.Subsplits.dll</Path><Settings><Version>1.7</Version><OverrideSubsplitColor>True</OverrideSubsplitColor><SubsplitTopColor>40FF0000</SubsplitTopColor><SubsplitBottomColor>80FF0000</SubsplitBottomColor><SubsplitGradient>Vertical</SubsplitGradient></Settings></Component>
            </Components></Layout>
            """;
        string dir = Path.Combine(Path.GetTempPath(), $"lxs-style-{Environment.ProcessId}");
        Directory.CreateDirectory(dir);
        try
        {
            string path = Path.Combine(dir, "style.lsl");
            File.WriteAllText(path, xml);
            var (doc, report) = LslFile.Import(path, Path.Combine(dir, "assets"));
            Check(doc.Style.TextOutlineColor == "#FF000000" && Math.Abs(doc.Style.Opacity - 0.8) < 1e-9, "layout outline colour and opacity imported");
            Check(doc.Components[0].Background is { Kind: BackgroundKind.Alternating, Color2: "#20FFFFFF" } && doc.Components[1].Background is { Kind: BackgroundKind.VerticalDelta },
                "alternating rows and delta-coloured timer backgrounds imported");
            Check(doc.Components[2] is SumOfBestComponent { TextColor: "#FF00FF00", ValueColor: "#FFFF00FF" }, "label and value colours imported");
            Check(doc.Components[3] is SubsplitsComponent { SubsplitColor: "#40FF0000", SubsplitColor2: "#80FF0000" }, "subsplit row colours imported");
            Check(!report.Warnings.Any(w => w.Contains("outline", StringComparison.OrdinalIgnoreCase) || w.Contains("opacity", StringComparison.OrdinalIgnoreCase) ||
                                              w.Contains("Alternating") || w.Contains("approximated") || w.Contains("value colour") || w.Contains("subsplit row")),
                $"none of these is reported as unsupported ({string.Join(" | ", report.Warnings)})");
            var (exported, _) = LslFile.Export(doc);
            var diff = LayoutTests.XmlDifferences(XElement.Parse(xml), XElement.Parse(exported[exported.IndexOf('<', 1)..]));
            Check(diff.Count == 0, $"unchanged export reproduces the file ({string.Join("; ", diff.Take(5))})");
            doc.Style.TextOutlineColor = "#FF0000FF";
            doc.Style.Opacity = 0.5;
            doc.Components[2].ValueColor = "";
            ((SubsplitsComponent)doc.Components[3]).SubsplitColor = "";
            doc.Components[1].Background!.Kind = BackgroundKind.HorizontalDelta;
            string edited = LslFile.Export(doc).Xml;
            Check(edited.Contains("<TextOutlineColor>FF0000FF</TextOutlineColor>") && edited.Contains("<Opacity>0.5</Opacity>") &&
                  edited.Contains("<OverrideTimeColor>False</OverrideTimeColor>") && edited.Contains("<OverrideSubsplitColor>False</OverrideSubsplitColor>") &&
                  edited.Contains("<BackgroundGradient>HorizontalWithDeltaColor</BackgroundGradient>"), "edited styling is exported");
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    private static void Web()
    {
        var (e, c) = ComponentTests.Run3();
        string image = Path.Combine(Path.GetTempPath(), "lxs-style-image.png");
        var layout = new LayoutDocument
        {
            Components =
            [
                new TextComponent { Left = "a", OutlineColor = "#FF000000", Opacity = 0.6, BorderColor = "#FFFF0000", BorderThickness = 2, MinHeight = 40, VerticalAlign = VerticalAlign.Center,
                    Background = new Background { Kind = BackgroundKind.Image, ImagePath = image, ImageOpacity = 0.4, ImageFit = ImageFit.Fit, ImageAlign = ImageAlign.Top } },
                new SplitsComponent { AutoFill = false, VisibleSplits = 3, ShowIcons = false, Background = new Background { Kind = BackgroundKind.Alternating, Color1 = "#10FFFFFF", Color2 = "#20FFFFFF" } },
                new SumOfBestComponent(),
            ],
        };
        layout.Style.ComponentSpacing = 4;
        layout.Style.Opacity = 0.9;
        var source = new Source(e, layout);
        var display = new WebDisplay { Name = "Style", Layout = "active" };
        var snap = DisplaySnapshot.Build(display, source, layout, null, p => p == image ? "/img/x.png" : null);
        var comps = snap["layout"]!["components"]!.AsArray();
        var first = comps[0]!;
        Check((string?)first["ol"] == "#000000" && (double?)first["op"] == 0.6 && ((string?)first["bd"])?.StartsWith("2px solid") == true && (double?)first["mh"] == 40 &&
              (string?)first["va"] == "center", $"component styling in the snapshot ({first.ToJsonString()[..Math.Min(300, first.ToJsonString().Length)]})");
        Check(first["img"] is JsonObject img && (string?)img["u"] == "/img/x.png" && (string?)img["sz"] == "contain" && (string?)img["p"] == "center top" && (double?)img["o"] == 0.4 &&
              !((string?)first["background"] ?? "").Contains("url("), "image on its own layer with fit, alignment and opacity");
        Check(comps[1]!["rows"]!.AsArray().Select(r => (string?)r!["f"]).Take(2).SequenceEqual(["rgba(255,255,255,0.063)", "rgba(255,255,255,0.125)"]), "alternating row fills");
        Check(comps[2]!["ol"] is null && comps[2]!["op"] is null && comps[2]!["bd"] is null && comps[2]!["img"] is null, "unstyled components send nothing extra");
        Check((double?)snap["layout"]!["gap"] == 4 && (double?)snap["layout"]!["opacity"] == 0.9 && (double?)snap["layout"]!["inset"] == 6 && (double?)snap["layout"]!["cellGap"] == 8,
            "layout spacing and opacity in the snapshot");
    }

    /// <summary>
    /// <c>style-bench</c>: web snapshot size and build time of the default layout and of the same layout with every
    /// Stage E styling feature, timer running (median of 2000 builds after 200 warm-up builds).
    /// </summary>
    internal static int Bench()
    {
        var (e, c) = ComponentTests.Run3();
        c.Advance(S(30));
        var plain = LayoutDocument.CreateDefault();
        var styled = LayoutDocument.CreateDefault();
        styled.Style.TextOutlineColor = "#FF000000";
        styled.Style.DropShadows = true;
        styled.Style.BorderColor = "#FFFF2A3D";
        styled.Style.BorderThickness = 2;
        styled.Style.ComponentSpacing = 4;
        styled.Style.Background = new Background { Kind = BackgroundKind.Image, ImagePath = "/tmp/lxs-bench.png", ImageOpacity = 0.6 };
        foreach (var comp in styled.Components)
        {
            if (comp is SplitsComponent sp)
            {
                sp.Background = new Background { Kind = BackgroundKind.Alternating, Color1 = "#10FFFFFF", Color2 = "#20FFFFFF" };
                sp.Columns = [new SplitColumn { Name = "+/-", UpdateWith = ColumnUpdateWith.Delta }, new SplitColumn { Name = "Seg", UpdateWith = ColumnUpdateWith.SegmentTime },
                    new SplitColumn { Name = "Time", StartWith = ColumnStartWith.ComparisonTime, UpdateWith = ColumnUpdateWith.SplitTime }];
                sp.ShowColumnLabels = true;
            }
            if (comp is TimerComponent t) t.Background = new Background { Kind = BackgroundKind.VerticalDelta, Color1 = "#FF000000", Color2 = "#FF202020" };
            if (comp is LabelValueComponent lv) { lv.TwoRows = true; lv.OutlineColor = "#FF200008"; lv.BorderColor = "#40FFFFFF"; lv.BorderThickness = 1; }
        }
        styled.Components.Add(new SoundComponent());
        foreach (var (name, layout) in new[] { ("default", plain), ("styled", styled) })
        {
            var source = new Source(e, layout);
            var display = new WebDisplay { Name = name, Layout = "active" };
            string Build() => DisplaySnapshot.Build(display, source, layout, null, p => p.Length > 0 ? "/img/0.png" : null).ToJsonString();
            for (int i = 0; i < 200; i++) Build();
            var times = new List<double>();
            int bytes = 0;
            for (int i = 0; i < 2000; i++)
            {
                long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
                bytes = Build().Length;
                times.Add(System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMicroseconds);
                c.Advance(TimeSpan.FromMilliseconds(33));
            }
            times.Sort();
            var evalTimes = new List<double>();
            for (int i = 0; i < 2000; i++)
            {
                long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
                LayoutEvaluator.Evaluate(layout, e.Snapshot(), c.Now.TotalMilliseconds);
                evalTimes.Add(System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMicroseconds);
            }
            evalTimes.Sort();
            Console.WriteLine($"{name}: snapshot {bytes} bytes, build median {times[1000]:0} µs (p95 {times[1900]:0} µs); evaluate median {evalTimes[1000]:0} µs (p95 {evalTimes[1900]:0} µs)");
        }
        return 0;
    }

    private sealed class Source(TimerEngine engine, LayoutDocument active) : IDisplaySource
    {
        public TimerDisplayState State() => engine.Snapshot();
        public double NowMs => engine.Clock.Now.TotalMilliseconds;
        public LayoutDocument? Layout(string spec) => spec == "active" ? active : null;
        public AutosplitterInfo? Autosplitter => null;
        public IReadOnlySet<int>? ToggledSections => null;
    }

    /// <summary>In a real browser: the outline stroke, per-component shadow, opacity, border and row fills are applied.</summary>
    private static async Task Browser()
    {
        if (BrowserShot.FindBrowser() is null) { Console.WriteLine("SKIP: style browser rendering (no Chromium-based browser installed)"); return; }
        string dir = Path.Combine(Path.GetTempPath(), $"lxs-style-web-{Environment.ProcessId}");
        Directory.CreateDirectory(dir);
        var (engine, _) = ComponentTests.Run3();
        var layout = new LayoutDocument
        {
            Width = 320,
            Components =
            [
                new TextComponent { Left = "Outlined", Right = "x", OutlineColor = "#FF0000FF", Opacity = 0.5, BorderColor = "#FFFF0000", BorderThickness = 3 },
                new SplitsComponent { AutoFill = false, VisibleSplits = 3, ShowIcons = false, Background = new Background { Kind = BackgroundKind.Alternating, Color1 = "#10FFFFFF", Color2 = "#20FFFFFF" } },
            ],
        };
        layout.Style.DropShadows = true;
        layout.Style.ComponentSpacing = 7;
        var settings = new WebServerSettings { Port = WebTransparencyTests.FreePortPair() };
        var display = new WebDisplay { Name = "Style", Layout = "active", Fps = 30 };
        settings.Displays.Add(display);
        var server = new DisplayServer(new Source(engine, layout), () => settings, new ThemeStore(Path.Combine(dir, "themes")));
        server.Start();
        try
        {
            await using var b = await BrowserShot.Open(400, 400);
            await b.Navigate(server.DisplayUrl(display));
            await Task.Delay(1500);
            var result = await b.Evaluate("""
                (() => {
                  const comps = document.querySelectorAll(".lxs-comp"), cell = comps[0].querySelector(".lxs-cell"), cs = getComputedStyle(cell), c0 = getComputedStyle(comps[0]);
                  const rows = comps[1].querySelectorAll(".lxs-row");
                  return JSON.stringify({
                    stroke: cs.webkitTextStrokeWidth, strokeColor: cs.webkitTextStrokeColor, order: cs.paintOrder, shadow: c0.textShadow,
                    opacity: c0.opacity, border: c0.borderTopWidth + " " + c0.borderTopColor, gap: getComputedStyle(document.getElementById("lxs-root")).rowGap,
                    fills: [...rows].slice(0, 2).map(r => getComputedStyle(r).backgroundImage),
                  });
                })()
                """);
            var j = JsonNode.Parse((string)result!)!;
            Check(((string?)j["stroke"])?.StartsWith("2.") == true && (string?)j["strokeColor"] == "rgb(0, 0, 255)" && ((string?)j["order"])?.StartsWith("stroke") == true,
                $"browser: LiveSplit outline as a text stroke under the glyphs ({j})");
            Check(((string?)j["shadow"])?.Contains("1px 1px") == true && (string?)j["opacity"] == "0.5" && (string?)j["border"] == "3px rgb(255, 0, 0)" && (string?)j["gap"] == "7px",
                $"browser: shadow, opacity, border and component spacing ({j})");
            Check(j["fills"]!.AsArray().All(f => ((string?)f)?.Contains("gradient") == true) && (string?)j["fills"]![0] != (string?)j["fills"]![1], $"browser: alternating row backgrounds ({j["fills"]})");
        }
        finally
        {
            server.Dispose();
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }
}
