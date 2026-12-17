using System.Text.Json.Nodes;
using System.Xml.Linq;
using LinuxSplit.Configuration;
using LinuxSplit.Layout;
using LinuxSplit.Timing;
using LinuxSplit.Web;


/// <summary>
/// LiveSplit layout appearance compatibility: the 1.6.1 fixtures in docs/layout-fixtures (built like real Resident
/// Evil layouts), fonts and scaling, the four delta colours, rainbow golds, timer gradient/decimals/centring, title,
/// icons, section timer, row heights, export that keeps unchanged and unknown settings, and browser rendering.
/// Everything runs in temporary folders.
/// </summary>
internal static class LayoutCompatTests
{
    private static readonly List<string> Failures = [];

    private static void Check(bool ok, string what)
    {
        if (!ok) Failures.Add(what);
    }

    /// <summary>A 1×1 PNG, wrapped like LiveSplit's BinaryFormatter Bitmap blobs (header and trailer bytes around it).</summary>
    internal static string IconBlob(byte tag) =>
        Convert.ToBase64String([.. "\u0000\u0001BinaryFormatter System.Drawing.Bitmap Data"u8.ToArray(), tag, .. Png, 0x0B]);

    internal static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    internal static string? Fixture(string name)
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "docs", "layout-fixtures", name))) return Path.Combine(d.FullName, "docs", "layout-fixtures", name);
        string cwd = Path.Combine(Environment.CurrentDirectory, "docs", "layout-fixtures", name);
        return File.Exists(cwd) ? cwd : null;
    }

    internal static int SelfTest()
    {
        Failures.Clear();
        string root = Path.Combine(Path.GetTempPath(), $"lxs-layout-compat-{Environment.ProcessId}");
        try
        {
            Directory.CreateDirectory(root);
            Fixtures(root);
            Fonts();
            Documents();
            Colours();
            TimerAndTitle();
            Icons(root);
            SectionTimer();
            HeaderSettings(root);
            VersionFixtures(root);
            UnknownJson();
            RowsAndLabels();
            NativeExport(root);
            WebSnapshot(root);
            Browser(root).GetAwaiter().GetResult();
        }
        catch (Exception ex) { Failures.Add("unexpected " + ex); }
        finally { try { Directory.Delete(root, true); } catch (IOException) { } }
        if (Failures.Count > 0)
        {
            foreach (var f in Failures) Console.Error.WriteLine($"FAIL: layout-compat: {f}");
            return 3;
        }
        Console.WriteLine("PASS: LiveSplit layout compatibility (1.6.1 fixtures: scale, fonts with units/styles/fallbacks, four delta colours, rainbow, shadows, " +
            "timer gradient/centre/decimals, title finished runs/two lines/variables/icon, segment and section icons, section timer, column labels and order, " +
            "row heights, AlwaysOnTop/pass-through settings; unchanged export identical incl. unknown settings, edited export changes only edited values; " +
            "native round trip; web snapshot and browser rendering).");
        return 0;
    }

    private static (LayoutDocument Doc, ImportReport Report, string Path) Import(string name, string dir)
    {
        string path = Fixture(name) ?? throw new FileNotFoundException("docs/layout-fixtures/" + name);
        var (doc, report) = LslFile.Import(path, Path.Combine(dir, "assets"));
        return (doc, report, path);
    }

    private static List<string> Differences(string originalPath, string exportedXml)
    {
        var original = XElement.Parse(File.ReadAllText(originalPath).TrimStart('﻿'));
        original.SetAttributeValue("version", "1.6.1");
        return LayoutTests.XmlDifferences(original, XElement.Parse(exportedXml[exportedXml.IndexOf('<', 1)..]));
    }

    private static void Fixtures(string dir)
    {
        var (doc, report, path) = Import("splits-1.6.1.lsl", dir);
        // LiveSplit scales the layout to its 573 px window: title 1.7 lines + 16 rows + label row of 28.6 + timer 69 + 25 + graph 60 with its two 1 px lines.
        double expected = 573 / (16 * 1.33 * 1.7 + 25 + 17 * 28.6 + 69 + 25 + 60 + 2);
        Check(Math.Abs(doc.LiveSplitScale - expected) < 0.01, $"window scale ({doc.LiveSplitScale:0.###}, expected {expected:0.###})");
        double s = doc.LiveSplitScale;
        var st = doc.Style;
        Check(st is { FontFamily: "Segoe UI", FontBold: false, TimesFont: { Family: "Segoe UI", Bold: true }, TimerFont: { Family: "Century Gothic", Bold: true } } &&
              Math.Abs(st.FontSize - 16 * s) < 0.02 && Math.Abs(st.TimesFont.Size - 16 * s) < 0.02,
            $"text, times and timer fonts in pixels, scaled, with styles ({st.FontFamily} {st.FontSize} / {st.TimesFont.Family} {st.TimesFont.Size} {st.TimesFont.Bold})");
        Check(st is { AheadColor: "#FF00CC36", AheadLosingColor: "#FF52CC73", BehindGainingColor: "#FFCC5C52", BehindColor: "#FFCC1200", DropShadows: true,
            ShadowColor: "#80000000", UseRainbowColor: false, ShowBestSegments: true }, "four delta colours, shadows, best segments");
        Check(doc is { AlwaysOnTop: WindowTopmost.Always, MousePassThroughWhileRunning: true }, "AlwaysOnTop and MousePassThroughWhileRunning are kept");
        var title = (TitleComponent)doc.Components[0];
        Check(title is { ShowFinishedRunsCount: true, ShowGameIcon: true, SingleLine: false, ShowPlatform: true, ShowVariables: true, Alignment: TitleAlignment.Auto,
            Font: { Family: "Times New Roman", Italic: true, Bold: false } } && Math.Abs(title.Font.Size - 16 * s) < 0.02,
            $"title settings; its 12 pt title font is 16 px ({title.Font?.Size})");
        var splits = (SplitsComponent)doc.Components[2];
        Check(splits is { ShowColumnLabels: true, DeltaRightmost: false, ShowIcons: true, CurrentSplitColor2: "#FF153574", Padding: 0 } &&
              Math.Abs(splits.RowHeight - 28.6 * s) < 0.02 && Math.Abs(splits.IconSize - 24 * s) < 0.02, $"splits rows, icons, labels, gradient ({splits.RowHeight}, {splits.IconSize})");
        var timer = (TimerComponent)doc.Components[3];
        Check(timer is { ShowGradient: true, Center: false, SmallDecimals: true, DecimalsScale: 0.7, OverrideColor: false } && Math.Abs(timer.Height - 69 * s) < 0.02 &&
              Math.Abs(timer.TimerFontSize - Math.Round(43.75 * 69 / 45 * s, 1)) < 0.05, $"timer height, digits and decimals ({timer.Height}, {timer.TimerFontSize})");
        Check(doc.Components[5] is GraphComponent { IsLiveGraph: true, ShowBestSegments: true, Padding: 0 } graph && Math.Abs(graph.Height - 60 * s) < 0.02,
            "the Graph is imported with its settings (scaled height)");
        string all = report.Describe();
        foreach (string gone in new[] { "DropShadows", "UseRainbowColor", "ShowGradient", "CenterTimer", "ShowFinishedRunsCount", "icons are not displayed", "game icons",
                     "approximated by the layout font", "Ahead-losing", "ShowColumnLabels", "MousePassThrough" })
            Check(!report.Warnings.Any(w => w.Contains(gone, StringComparison.OrdinalIgnoreCase)), $"no warning for supported '{gone}'");
        Check(!report.Warnings.Any(w => w.Contains("Graph")), "the supported Graph is not reported as missing");
        Check(all.Contains("Segoe UI") && all.Contains("Noto Sans"), "the report names the font fallbacks");

        var (xml, _) = LslFile.Export(doc);
        var diff = Differences(path, xml);
        Check(diff.Count == 0, $"unchanged export reproduces the file ({string.Join("; ", diff.Take(5))})");
        Check(xml.Contains("<FutureLayoutSetting>kept as is</FutureLayoutSetting>") && xml.Contains("<FutureSplitsSetting>kept as is</FutureSplitsSetting>") &&
              xml.Contains("<FutureGraphSetting>kept as is</FutureGraphSetting>") && xml.Contains("<Height>60</Height>"), "unknown layout and component settings are kept");

        // Edit some values: only those elements change, and they import back.
        st.TimesFont.Bold = false;
        st.AheadLosingColor = "#FF112233";
        title.ShowFinishedRunsCount = false;
        timer.DecimalsScale = 0.5;
        timer.Center = true;
        splits.ShowColumnLabels = false;
        splits.Columns!.Reverse(); // imported columns are custom columns: the delta becomes the first (rightmost) one
        var (edited, _) = LslFile.Export(doc);
        // VerticalHeight changes too: LiveSplit then keeps the same scale with one row less.
        string[] edits = ["VerticalHeight", "AheadLosingTimeColor", "CenterTimer", "DecimalsSize", "ShowColumnLabels", "ShowFinishedRunsCount", "TimesFont", "Columns"];
        var editDiff = Differences(path, edited);
        Check(editDiff.All(d => edits.Any(d.Contains)) && edits.All(e => editDiff.Any(d => d.Contains(e))),
            $"edited export changes exactly the edited values ({string.Join("; ", editDiff.Take(12))})");
        string file = Path.Combine(dir, "edited.lsl");
        File.WriteAllText(file, edited);
        var (back, _) = LslFile.Import(file, Path.Combine(dir, "assets"));
        Check(back.Style.TimesFont.Bold == false && back.Style.AheadLosingColor == "#FF112233" && back.Components[0] is TitleComponent { ShowFinishedRunsCount: false } &&
              back.Components[3] is TimerComponent { DecimalsScale: 0.5, Center: true } && back.Components[2] is SplitsComponent { ShowColumnLabels: false, DeltaRightmost: true } &&
              Math.Abs(back.LiveSplitScale - s) < 0.002 && Math.Abs(back.Style.FontSize - st.FontSize) < 0.02, "edited values import back (same scale and sizes)");

        var (sub, subReport, subPath) = Import("subsplits-1.6.1.lsl", dir);
        Check(Math.Abs(sub.LiveSplitScale - 1.128) < 0.01 && sub.Style is { FontFamily: "Times New Roman", UseRainbowColor: true, TimerFont.Family: "Tahoma" },
            $"subsplits fixture scale and fonts ({sub.LiveSplitScale:0.###})");
        Check(sub.Components[2] is SubsplitsComponent { SectionTimer: true, SectionTimerColor: "#00049BD0", SectionTimerGradient: true, SectionTimerDecimals: 1, HeaderDecimals: 1,
            HeaderColor: "#2BFFFFFF", HeaderColor2: "#D8000000", DeltaRightmost: true, ShowSectionIcon: true, ShowIconSectionSplit: true, CurrentSplitColor2: "#FF231574" },
            "subsplits section timer, heading gradient, column order and icons");
        Check(sub.Components[3] is TimerComponent { Center: true } st2 && Math.Abs(st2.DecimalsScale - 0.54) < 1e-9, "centred timer with 27% decimals");
        Check(!subReport.Warnings.Any(w => w.Contains("section timer", StringComparison.OrdinalIgnoreCase) || w.Contains("icons")), "no section timer or icon warnings");
        var subDiff = Differences(subPath, LslFile.Export(sub).Xml);
        Check(subDiff.Count == 0, $"unchanged subsplits export reproduces the file ({string.Join("; ", subDiff.Take(5))})");
    }

    private static void Fonts()
    {
        XElement F(string blob) => new("S", new XElement("F", blob));
        Check(LslFile.Font(F(LslFile.FontBlob("Tahoma", 21.5f, true, true)), "F") is { Family: "Tahoma", Size: 21.5f, Bold: true, Italic: true }, "font blob round trip");
        Check(FontFallbacks.For("Tahoma") is ["Tahoma", "DejaVu Sans", ..] && FontFallbacks.For("Times New Roman").Contains("Liberation Serif") &&
              FontFallbacks.For("My Font") is ["My Font"] && FontFallbacks.For("") is [] && FontFallbacks.Generic("Times New Roman") == "serif",
            "Windows fonts fall back to similar fonts");
        Check(DisplaySnapshot.FontStack("Times New Roman").StartsWith("\"Times New Roman\", \"Liberation Serif\"") && DisplaySnapshot.FontStack("Times New Roman").EndsWith("serif") &&
              DisplaySnapshot.FontStack("").Contains("JetBrains Mono"), "browser font stacks with fallbacks");

        var layout = new LayoutDocument
        {
            Style = { FontFamily = "Text Font", FontSize = 15, FontItalic = true, TimesFont = { Family = "Times Font", Size = 17, Bold = true }, TimerFont = { Family = "Timer Font", Bold = false } },
            Components =
            [
                new SplitsComponent { AutoFill = false, VisibleSplits = 2 },
                new SplitsComponent { AutoFill = false, VisibleSplits = 2, Font = new FontSpec { Family = "Own", Size = 20, Bold = true } },
                new TimerComponent(),
            ],
        };
        var eval = LayoutEvaluator.Evaluate(layout, new TimerEngine(Run.Create("G", "C", "A", "B")).Snapshot(), 0);
        var row = eval[0].Rows[0];
        Check(row.Cells[0] is { Family: "Text Font", FontSize: 15, Italic: true, Bold: false } && row.Cells[^1] is { Family: "Times Font", FontSize: 17, Bold: true },
            $"names use the text font, times the times font ({row.Cells[0].Family} {row.Cells[^1].Family} {row.Cells[^1].FontSize})");
        var own = eval[1].Rows[0];
        Check(own.Cells[0] is { Family: "Own", FontSize: 20, Bold: true, Italic: false } && own.Cells[^1] is { Family: "Times Font", FontSize: 20 },
            "a component's own font replaces the text font (and sets its times size)");
        Check(eval[2].Rows[0].Cells[^1] is { Family: "Timer Font", Bold: false, Role: CellRole.Timer }, "the timer uses the timer font");
    }

    private static void Documents()
    {
        var old = LayoutDocument.FromJson("""{"schemaVersion":2,"name":"Old","components":[{"type":"title"},{"type":"timer"},{"type":"splits"},{"type":"subsplits"}]}""");
        Check(old.Components[0] is TitleComponent { SingleLine: true, ShowFinishedRunsCount: false, Alignment: TitleAlignment.Auto } &&
              old.Components[1] is TimerComponent { ShowGradient: false, SmallDecimals: false, EffectiveDecimalsScale: 1, Center: false, Height: 0 } &&
              old.Components[2] is SplitsComponent { RowHeight: 0, ShowColumnLabels: false } && old.Components[3] is SubsplitsComponent { SectionTimer: false } &&
              old.Style is { DropShadows: false, UseRainbowColor: false, TimerFont.Bold: true } && old.AlwaysOnTop == WindowTopmost.UseAppSetting,
            "existing native layouts keep their look (new settings default to the old behaviour)");
        var doc = new LayoutDocument
        {
            AlwaysOnTop = WindowTopmost.Never, MousePassThroughWhileRunning = true,
            Style = { TimesFont = { Family = "X", Size = 12, Italic = true }, AheadLosingColor = "#FF010203", UseRainbowColor = true, DropShadows = true },
            Components = [new TitleComponent { Font = new FontSpec { Family = "Y", Size = 9 }, SingleLine = false }, new TimerComponent { DecimalsScale = 0.6, ShowGradient = true }],
        };
        var back = LayoutDocument.FromJson(doc.ToJson());
        Check(back is { AlwaysOnTop: WindowTopmost.Never, MousePassThroughWhileRunning: true, Style: { TimesFont: { Family: "X", Size: 12, Italic: true }, AheadLosingColor: "#FF010203", UseRainbowColor: true, DropShadows: true } } &&
              back.Components[0] is TitleComponent { Font: { Family: "Y", Size: 9 }, SingleLine: false } && back.Components[1] is TimerComponent { DecimalsScale: 0.6, ShowGradient: true },
            "new settings are saved and loaded");
        bool Throws(string json) { try { LayoutDocument.FromJson(json); return false; } catch (LayoutFormatException) { return true; } }
        Check(Throws("""{"name":"x","style":{"timesFont":{"size":900}}}""") && Throws("""{"name":"x","components":[{"type":"splits","rowHeight":-1}]}""") &&
              Throws("""{"name":"x","style":{"aheadLosingColor":"green"}}"""), "invalid font sizes, row heights and colours are rejected");
    }

    /// <summary>A run with a 10 s-per-segment PB and best segments of 5 s (so nothing is gold unless wanted).</summary>
    private static (TimerEngine Engine, ManualTimerClock Clock) PbRun(params string[] names)
    {
        var clock = new ManualTimerClock();
        var run = Run.Create("Game", "Any%", names);
        for (int i = 0; i < names.Length; i++)
        {
            run.Segments[i].PersonalBestSplitTime = new TimePair(TimeSpan.FromSeconds(10 * (i + 1)), null);
            run.Segments[i].BestSegmentTime = new TimePair(TimeSpan.FromSeconds(5), null);
        }
        return (new TimerEngine(run, clock) { ManualRepeatGuard = TimeSpan.Zero }, clock);
    }

    private static void Colours()
    {
        var (engine, clock) = PbRun("A", "B", "C", "D", "E");
        engine.Execute(TimerCommand.Start);
        void SplitAt(double total) { clock.Advance(TimeSpan.FromSeconds(total) - TimeSpan.FromMilliseconds(engine.Snapshot().Basis.RealMs ?? 0)); engine.Execute(TimerCommand.Split); }
        SplitAt(9);    // −1.0: ahead (gaining)
        SplitAt(19.5); // −0.5: ahead but losing
        SplitAt(32);   // +2.0: behind and losing
        SplitAt(41);   // +1.0: behind but gaining
        var layout = new LayoutDocument { Style = { ShowBestSegments = false }, Components = [new SplitsComponent { AutoFill = false, VisibleSplits = 5 }, new TimerComponent(), new DeltaComponent()] };
        var st = layout.Style;
        LayoutColor C(string c) => LayoutColor.Parse(c, default);
        var rows = LayoutEvaluator.Evaluate(layout, engine.Snapshot(), clock.Now.TotalMilliseconds)[0].Rows;
        string Got(int i) => $"{rows[i].Cells[1].Text} {rows[i].Cells[1].Color}";
        Check(rows[0].Cells[1].Color == C(st.AheadColor) && rows[1].Cells[1].Color == C(st.AheadLosingColor) &&
              rows[2].Cells[1].Color == C(st.BehindColor) && rows[3].Cells[1].Color == C(st.BehindGainingColor),
            $"split deltas: ahead gaining, ahead losing, behind losing, behind gaining ({Got(0)}, {Got(1)}, {Got(2)}, {Got(3)})");
        LayoutColor TimerAt(double total)
        {
            clock.Advance(TimeSpan.FromSeconds(total) - TimeSpan.FromMilliseconds(engine.Snapshot().Basis.RealMs ?? 0));
            return LayoutEvaluator.Evaluate(layout, engine.Snapshot(), clock.Now.TotalMilliseconds)[1].Rows[0].Cells[^1].Color;
        }
        Check(TimerAt(45) == C(st.AheadColor) && TimerAt(50.5) == C(st.BehindGainingColor) && TimerAt(52) == C(st.BehindColor),
            "timer: ahead, behind but gaining (less than the last delta), behind and losing");
        Check(LayoutEvaluator.Evaluate(layout, engine.Snapshot(), clock.Now.TotalMilliseconds)[2].Rows[0].Cells[1] is { Text: "+2.0" } d && d.Color == C(st.BehindColor),
            "delta component uses the same colour rules");

        // Golds: A (9 s) is faster than its best segment once the best is 10 s.
        var (gold, gc) = PbRun("A", "B");
        foreach (var seg in gold.Run.Segments) seg.BestSegmentTime = new TimePair(TimeSpan.FromSeconds(10), null);
        gold.Execute(TimerCommand.Start);
        gc.Advance(TimeSpan.FromSeconds(9));
        gold.Execute(TimerCommand.Split);
        var goldLayout = new LayoutDocument { Components = [new SplitsComponent { AutoFill = false, VisibleSplits = 2 }] };
        LayoutCell Delta(LayoutDocument l, double at = 0) => LayoutEvaluator.Evaluate(l, gold.Snapshot(), gc.Now.TotalMilliseconds + at)[0].Rows[0].Cells[1];
        Check(Delta(goldLayout).Color == C(goldLayout.Style.GoldColor) && !Delta(goldLayout).Rainbow, "best segment colour");
        goldLayout.Style.ShowBestSegments = false;
        Check(Delta(goldLayout).Color == C(goldLayout.Style.AheadColor), "ShowBestSegments off: golds use the delta colours");
        goldLayout.Style.ShowBestSegments = true;
        goldLayout.Style.UseRainbowColor = true;
        var r1 = Delta(goldLayout);
        var r2 = Delta(goldLayout, 150);
        Check(r1.Rainbow && r1.Color != r2.Color && r1.Color != C(goldLayout.Style.GoldColor) && Math.Min(r1.Color.R, Math.Min(r1.Color.G, r1.Color.B)) >= 85,
            $"rainbow golds change colour every 100 ms and are mixed with white ({r1.Color} → {r2.Color})");
        Check(LayoutColor.Rainbow(0) == new LayoutColor(255, 255, 85, 85) && LayoutColor.Rainbow(1200) == new LayoutColor(255, 85, 255, 85) &&
              LayoutColor.Rainbow(3600) == LayoutColor.Rainbow(0), "rainbow: LiveSplit's hue steps (red, green after 1.2 s, 3.6 s cycle)");
    }

    private static void TimerAndTitle()
    {
        var (engine, clock) = PbRun("A", "B");
        engine.Execute(TimerCommand.Start);
        clock.Advance(TimeSpan.FromSeconds(5.678));
        var timer = new TimerComponent { ShowGradient = true, SmallDecimals = true, DecimalsScale = 0.7, Center = true, Height = 70, TimerFontSize = 50 };
        var layout = new LayoutDocument { Components = [timer] };
        var row = LayoutEvaluator.Evaluate(layout, engine.Snapshot(), clock.Now.TotalMilliseconds)[0].Rows[0];
        var cell = row.Cells[^1];
        var ahead = LayoutColor.Parse(layout.Style.AheadColor, default);
        Check(cell is { Align: TextAlign.Center, DecimalScale: 0.7, FontSize: 50, Text: "5.67", Live.Decimals: 2 } && row.Height == 70 && LayoutMetrics.RowHeight(row) == 70,
            "timer: centred, decimals scale, height, live time");
        Check(cell.Color == ahead.GradientTop() && cell.Color2 == ahead.GradientBottom() && cell.Color.ToHsv().V > ahead.ToHsv().V && cell.Color2!.Value.ToHsv().V < ahead.ToHsv().V,
            $"timer gradient: lighter top, darker bottom (LiveSplit's HSV formula: {cell.Color} / {cell.Color2})");
        timer.OverrideColor = true;
        timer.Color = "#FF102030";
        timer.ShowGradient = false;
        Check(LayoutEvaluator.Evaluate(layout, engine.Snapshot(), clock.Now.TotalMilliseconds)[0].Rows[0].Cells[^1].Color == new LayoutColor(255, 0x10, 0x20, 0x30), "timer colour override");

        // Title: attempts and finished runs (history + the current finished attempt), two lines, variables.
        var run = Run.Create("Resident Evil Requiem", "No intro", "A");
        run.AttemptCount = 5;
        run.AttemptHistory.Add(new Attempt(1, new TimePair(TimeSpan.FromMinutes(90), null), null, null, null));
        run.AttemptHistory.Add(new Attempt(2, TimePair.Empty, null, null, null));
        run.AttemptHistory.Add(new Attempt(3, new TimePair(TimeSpan.FromMinutes(80), null), null, null, null));
        run.MetadataXml = """<Metadata><Run id="" /><Platform usesEmulator="False">PC</Platform><Region>EUR / PAL</Region><Variables><Variable name="Camera">FP/Both</Variable><Variable name="Format">No Intro</Variable></Variables></Metadata>""";
        var tc = new ManualTimerClock();
        var te = new TimerEngine(run, tc) { ManualRepeatGuard = TimeSpan.Zero };
        var title = new TitleComponent { SingleLine = false, ShowFinishedRunsCount = true, ShowVariables = true, ShowPlatform = true };
        var tl = new LayoutDocument { Components = [title] };
        IReadOnlyList<LayoutRow> Rows() => LayoutEvaluator.Evaluate(tl, te.Snapshot(), tc.Now.TotalMilliseconds)[0].Rows;
        var rows = Rows();
        Check(rows.Count == 2 && rows[0].Cells[0].Text == "Resident Evil Requiem" && rows[1].Cells[0].Text == "No intro (FP/Both, PC)" && rows[1].Cells[^1].Text == "2/5",
            $"two-line title with variables and platform (values already in the category are not repeated) and finished/attempts ({string.Join(" | ", rows.SelectMany(r => r.Cells).Select(c => c.Text))})");
        te.Execute(TimerCommand.Start);
        tc.Advance(TimeSpan.FromSeconds(3));
        te.Execute(TimerCommand.Split);
        Check(Rows()[1].Cells[^1].Text == "3/6", $"a finished run counts at once, attempts count at start ({Rows()[1].Cells[^1].Text})");
        te.Execute(TimerCommand.Reset);
        Check(Rows()[1].Cells[^1].Text == "3/6", "after reset the run is in the history (still 3/6)");
        title.ShowAttemptCount = false;
        Check(Rows()[1].Cells[^1].Text == "3", "finished runs only");
        title.SingleLine = true;
        title.ShowFinishedRunsCount = false;
        Check(Rows() is [{ Cells: [{ Text: "Resident Evil Requiem - No intro (FP/Both, PC)", Align: TextAlign.Center }] }], "single-line title without a counter");
    }

    private static void Icons(string dir)
    {
        string cache = Path.Combine(dir, "icons");
        var run = Run.Create("G", "C", "-A1", "-A2", "{Section}A3", "B");
        run.GameIcon = IconBlob(1);
        run.Segments[0].Icon = IconBlob(2);
        run.Segments[2].Icon = IconBlob(3);
        run.Segments[3].Icon = Convert.ToBase64String("no image in here"u8.ToArray());
        var icons = IconCache.For(run, cache);
        Check(icons.Game is { } g && File.ReadAllBytes(g).SequenceEqual(Png) && icons.Segment(0) is not null && icons.Segment(1) is null && icons.Segment(3) is null &&
              icons.Segment(0) != icons.Segment(2), "icons are extracted as PNG files (blobs without an image give none)");
        int files = Directory.GetFiles(cache).Length;
        var again = IconCache.For(run, cache);
        Check(again.Segment(0) == icons.Segment(0) && Directory.GetFiles(cache).Length == files && Directory.GetFiles(cache, "*.none").Length == 1,
            "extraction is cached by content (also for blobs without an image)");
        Check(IconCache.Extract(new string('A', IconCache.MaxBlobChars + 4), cache) is null, "oversized icon blobs are ignored");

        var state = new TimerEngine(run).Snapshot();
        var splits = new SplitsComponent { AutoFill = false, VisibleSplits = 4, IconSize = 20 };
        var layout = new LayoutDocument { Components = [new TitleComponent(), splits] };
        var eval = LayoutEvaluator.Evaluate(layout, state, 0, icons: icons);
        Check(eval[0].Rows[0] is { Icon: not null, IconSize: > 0 } && eval[0].Rows[0].Cells[0].Align == TextAlign.Left, "title shows the game icon and aligns left (Auto)");
        var rows = eval[1].Rows;
        Check(rows[0] is { Icon: not null, IconSize: 20 } && rows[1] is { Icon: null, IconSize: 20 }, "segment icons; rows without an icon keep the space");
        splits.ShowIcons = false;
        Check(LayoutEvaluator.Evaluate(layout, state, 0, icons: icons)[1].Rows.All(r => r.IconSize == 0), "icons can be turned off");
        Check(LayoutEvaluator.Evaluate(layout, state, 0)[1].Rows.All(r => r.IconSize == 0 && r.Icon is null), "no icons without icon data");

        var sub = new SubsplitsComponent { AutoFill = false, VisibleSplits = 10, IconSize = 16 };
        var subLayout = new LayoutDocument { Components = [sub] };
        var subRows = LayoutEvaluator.Evaluate(subLayout, state, 0, icons: icons)[0].Rows.Where(r => r.Cells.Count > 0).ToList();
        Check(subRows[0] is { Section: 0 } h && h.Icon == icons.Segment(2) && subRows[1].Icon == icons.Segment(0) && subRows[3].Icon == icons.Segment(2),
            "subsplits: the heading shows the section's icon, subsplits their own");
        sub.ShowIconSectionSplit = false;
        sub.ShowSectionIcon = false;
        subRows = LayoutEvaluator.Evaluate(subLayout, state, 0, icons: icons)[0].Rows.Where(r => r.Cells.Count > 0).ToList();
        Check(subRows[0].Icon is null && subRows[3].Icon is null && subRows[1].Icon is not null, "section icon and the section split's icon can be hidden");
    }

    private static void SectionTimer()
    {
        var (engine, clock) = PbRun("-A1", "{Section A}A2", "-B1", "{Section B}B2");
        engine.Execute(TimerCommand.Start);
        clock.Advance(TimeSpan.FromSeconds(9)); engine.Execute(TimerCommand.Split);
        clock.Advance(TimeSpan.FromSeconds(9)); engine.Execute(TimerCommand.Split);  // section A: 18 s vs 20 s
        clock.Advance(TimeSpan.FromSeconds(11)); engine.Execute(TimerCommand.Split); // in section B
        clock.Advance(TimeSpan.FromSeconds(2));                                     // 31 s
        var sub = new SubsplitsComponent { AutoFill = false, VisibleSplits = 10, SectionTimer = true, SectionTimerColor = "#00049BD0", SectionSeparators = false };
        var layout = new LayoutDocument { Components = [sub] };
        var rows = LayoutEvaluator.Evaluate(layout, engine.Snapshot(), clock.Now.TotalMilliseconds)[0].Rows;
        var header = rows.First(r => r.Cells[0].Text == "Section B");
        var timer = header.Cells[1];
        Check(timer.Text == "13.0" && timer.Live is { OffsetMs: 18000, Decimals: 1 } && timer.Color2 is not null && timer.Color.A == 255,
            $"section timer: live time since the section began, gradient drawn opaque like LiveSplit ({timer.Text}, {timer.Live}, {timer.Color})");
        Check(header.Cells[2].Text == "20.0", $"active section heading shows the section's comparison time ({header.Cells[2].Text})");
        var collapsed = rows.First(r => r.Cells[0].Text == "Section A");
        Check(collapsed.Cells[1].Text == "−2.0" && collapsed.Cells[^1].Text == "18", "collapsed section: cumulative delta and split time");
        var expanded = LayoutEvaluator.Evaluate(layout, engine.Snapshot(), clock.Now.TotalMilliseconds, null, new HashSet<int> { 0 })[0].Rows.First(r => r.Cells[0].Text == "Section A");
        Check(expanded.Cells[1] is { Text: "18.0", Live: null, Color2: null } && expanded.Cells[2] is { Text: "−2.0" } d && d.Color == LayoutColor.Parse(layout.Style.AheadColor, default),
            $"finished section heading: its time and its section delta ({string.Join(" ", expanded.Cells.Select(c => c.Text))})");
        sub.SectionTimer = false;
        Check(LayoutEvaluator.Evaluate(layout, engine.Snapshot(), clock.Now.TotalMilliseconds)[0].Rows.First(r => r.Cells[0].Text == "Section B").Cells.Count == 2,
            "without the section timer the heading has only its time");
    }

    /// <summary>
    /// Subsplits heading settings (LiveSplit's HeaderComparison, HeaderTimingMethod, HeaderText): an own comparison and
    /// timing method for the heading's times, live delta once behind, finished/upcoming/collapsed sections, skipped splits,
    /// and the LiveSplit import/export.
    /// </summary>
    /// <summary>
    /// Stage F.5: layouts written by different LiveSplit versions (docs/layout-fixtures): 1.2 (MainFont/SplitNamesFont,
    /// one background colour, black = transparent), 1.5 (BackgroundGradient; Text's own fonts) and 1.8 (FontOverrides,
    /// a migrated Text font, a timer font override, unknown future settings). Each is read as LiveSplit reads it,
    /// exported in the current format, read back, and edited.
    /// </summary>
    private static void VersionFixtures(string root)
    {
        string dir = Path.Combine(root, "versions");
        Directory.CreateDirectory(dir);
        (LayoutDocument Doc, ImportReport Report) Import(string path) => LslFile.Import(path, Path.Combine(dir, "assets"));
        (LayoutDocument Doc, string Xml) RoundTrip(LayoutDocument doc, string name)
        {
            var (xml, _) = LslFile.Export(doc);
            string file = Path.Combine(dir, name);
            File.WriteAllText(file, xml);
            return (Import(file).Doc, xml);
        }

        // ---- 1.2
        string legacy = Fixture("legacy-1.2.lsl") ?? throw new FileNotFoundException("legacy-1.2.lsl");
        var (l, lr) = Import(legacy);
        Check(l.Style is { FontFamily: "Verdana", FontBold: false } && l.Style.TimesFont is { Family: "Arial", Bold: true } && lr.Notes.Any(n => n.Contains("LiveSplit 1.2 layout")),
            $"1.2: fonts come from SplitNamesFont and MainFont ({l.Style.FontFamily}, {l.Style.TimesFont.Family})");
        Check(l.Style.Background is { Kind: BackgroundKind.Solid, Color1: "#00000000", Color2: "#00000000" }, $"1.2: a black background is transparent, as in LiveSplit 1.2 ({l.Style.Background.Color1})");
        var (l2, lxml) = RoundTrip(l, "legacy-export.lsl");
        Check(lxml.Contains("<Layout version=\"1.6.1\"") && lxml.Contains("<TextFont>") && lxml.Contains("<TimesFont>") && lxml.Contains("<BackgroundType>SolidColor</BackgroundType>") &&
              l2.Style.FontFamily == "Verdana" && l2.Style.TimesFont.Family == "Arial" && l2.Style.Background.Color1 == "#00000000" && Math.Abs(l2.Style.FontSize - l.Style.FontSize) < 0.05,
            $"1.2: export writes the current format with the same fonts and background ({l2.Style.FontFamily} {l2.Style.FontSize} / {l.Style.FontSize})");
        Check(lxml.Contains("<MainFont>"), "1.2: the old font settings are kept (older LiveSplit versions still read them)");

        // ---- 1.5
        string gradient = Fixture("gradient-1.5.lsl") ?? throw new FileNotFoundException("gradient-1.5.lsl");
        var (g, gr) = Import(gradient);
        Check(g.Style.Background is { Kind: BackgroundKind.VerticalGradient, Color1: "#FF203040", Color2: "#FF000810" }, $"1.5: the gradient comes from BackgroundGradient, not BackgroundType ({g.Style.Background.Kind})");
        var text = (TextComponent)g.Components[0];
        Check(text.Font is { Family: "Georgia", Italic: true, Bold: false }, $"1.5: Text's own left font is used ({text.Font?.Family})");
        Check(text.Font2 is { Family: "Courier New" } && !gr.Warnings.Any(w => w.Contains("right text")), $"1.5: Text's own right font (Font2) is used ({text.Font2?.Family})");
        var textCells = LayoutEvaluator.Evaluate(new LayoutDocument { Style = g.Style, Components = [text] }, new TimerEngine(Run.Create("G", "C", "A")).Snapshot(), 0)[0].Rows[0].Cells;
        Check(textCells is [{ Family: "Georgia", Italic: true }, { Family: "Courier New" }], $"1.5: the left and right texts are drawn in their own fonts ({string.Join(", ", textCells.Select(c => c.Family))})");
        var gdiff = Differences(gradient, LslFile.Export(g).Xml);
        Check(gdiff.Count == 1 && gdiff[0].Contains("BackgroundType") && gdiff[0].Contains("VerticalGradient"), $"1.5: export changes only the background type to what LiveSplit read ({string.Join("; ", gdiff)})");
        var (g2, _) = RoundTrip(g, "gradient-export.lsl");
        Check(g2.Style.Background.Kind == BackgroundKind.VerticalGradient && g2.Components[0] is TextComponent { Font.Family: "Georgia", Font2.Family: "Courier New" }, "1.5: the exported file reads back the same");

        // ---- 1.8
        string modern = Fixture("fontoverrides-1.8.lsl") ?? throw new FileNotFoundException("fontoverrides-1.8.lsl");
        var (m, mr) = Import(modern);
        Check(m.Components[0] is TextComponent { Font: { Family: "Georgia", Italic: true } }, "1.8: a Text font moved into FontOverrides is used");
        Check(m.Components[1] is SplitsComponent { TimesFont: { Family: "Consolas", Bold: true }, Font: null }, "1.8: a times font override becomes the component's own times font");
        // LiveSplit sizes the timer from its own timer font (Impact 30 here, the layout's is Century Gothic 32.25). This
        // timer is limited by the layout width (the size hardly depends on the font's); a low one in a wide layout by its height.
        var ownTimer = (TimerComponent)m.Components[2];
        string low = File.ReadAllText(modern).Replace("<TimerHeight>60</TimerHeight>", "<TimerHeight>20</TimerHeight>").Replace("<VerticalWidth>320</VerticalWidth>", "<VerticalWidth>1200</VerticalWidth>");
        double LowTimerSize(string xml, string name)
        {
            File.WriteAllText(Path.Combine(dir, name), xml);
            return ((TimerComponent)Import(Path.Combine(dir, name)).Doc.Components[2]).TimerFontSize;
        }
        double ownSize = LowTimerSize(low, "low-own.lsl"),
            layoutSize = LowTimerSize(low.Replace("<OverrideTimerFont>True</OverrideTimerFont><TimerFont>", "<OverrideTimerFont>False</OverrideTimerFont><TimerFont>"), "low-layout.lsl");
        Check(ownTimer.TimerFont is { Family: "Impact", Size: 0 } && !mr.Warnings.Any(w => w.Contains("timer font")) && Math.Abs(ownSize / layoutSize - 30 / 32.25) < 0.02,
            $"1.8: a timer font override becomes the Timer's own timer font, sized from it ({ownTimer.TimerFont?.Family}; {ownSize} vs {layoutSize} at a low height)");
        var timerCell = LayoutEvaluator.Evaluate(m, new TimerEngine(Run.Create("G", "C", "A")).Snapshot(), 0)[2].Rows.SelectMany(r => r.Cells).First(c => c.Role == CellRole.Timer);
        Check(timerCell.Family == "Impact" && m.Style.TimerFont.Family == "Century Gothic", $"1.8: the Timer is drawn in its own timer font ({timerCell.Family})");
        var mxml = LslFile.Export(m).Xml;
        var mdiff = Differences(modern, mxml);
        Check(mdiff.Count == 0 && mxml.Contains("<FutureLayoutSetting>kept</FutureLayoutSetting>") && mxml.Contains("<FutureSplitsSetting>kept</FutureSplitsSetting>") && mxml.Contains("<OverrideTimerFont>True</OverrideTimerFont>"),
            $"1.8: unchanged export is identical, unknown settings and the timer font override kept ({string.Join("; ", mdiff.Take(4))})");
        // Edit: the Splits times font changes, the Text font is removed; the Timer's own font stays as it was.
        ((SplitsComponent)m.Components[1]).TimesFont = new FontSpec { Family = "DejaVu Sans Mono", Size = 14, Bold = false };
        m.Components[0].Font = null;
        var (m2, m2xml) = RoundTrip(m, "modern-edited.lsl");
        Check(m2.Components[1] is SplitsComponent { TimesFont: { Family: "DejaVu Sans Mono", Bold: false } editedTimes } && Math.Abs(editedTimes.Size - 14) < 0.05,
            $"1.8: an edited times font is written to FontOverrides and reads back ({(m2.Components[1] as SplitsComponent)?.TimesFont?.Family})");
        Check(m2.Components[0] is TextComponent { Font: null } && m2xml.Split("<OverrideTextFont>True</OverrideTextFont>").Length == 1, "1.8: a removed Text font is written as not overridden");
        Check(XElement.Parse(m2xml[m2xml.IndexOf('<', 1)..]).Element("Components")!.Elements("Component").ElementAt(2).Element("FontOverrides")?.Element("TimerFont") is not null,
            "1.8: the Timer's own font override is left in the file");
        // Edit the Timer's own font: written with the size LiveSplit sizes the timer from, and read back the same.
        ((TimerComponent)m.Components[2]).TimerFont = new FontSpec { Family = "Arial", Bold = true };
        var (m3, m3xml) = RoundTrip(m, "modern-timer.lsl");
        Check(m3.Components[2] is TimerComponent { TimerFont: { Family: "Arial", Bold: true } } t3 && Math.Abs(t3.TimerFontSize - ownTimer.TimerFontSize) < 0.15 && m3xml.Contains("<OverrideTimerFont>True</OverrideTimerFont>"),
            $"1.8: an edited timer font is exported and reads back at the same size ({(m3.Components[2] as TimerComponent)?.TimerFontSize} vs {ownTimer.TimerFontSize})");
        ((TimerComponent)m.Components[2]).TimerFont = null;
        var (m4, m4xml) = RoundTrip(m, "modern-no-timer-font.lsl");
        Check(m4.Components[2] is TimerComponent { TimerFont: null } && !m4xml.Contains("<OverrideTimerFont>True</OverrideTimerFont>"), "1.8: a removed timer font is written as not overridden");

        // A new Text component with its own font: written for LiveSplit 1.8 (FontOverrides) and older (Font1).
        var fresh = new LayoutDocument { Components = [new TextComponent { Left = "A", Right = "B", Font = new FontSpec { Family = "Georgia", Size = 20, Italic = true } }] };
        var (fresh2, freshXml) = RoundTrip(fresh, "fresh.lsl");
        Check(freshXml.Contains("<OverrideFont1>True</OverrideFont1>") && freshXml.Contains("<OverrideTextFont>True</OverrideTextFont>") &&
              fresh2.Components[0] is TextComponent { Font: { Family: "Georgia", Italic: true } freshFont } && Math.Abs(freshFont.Size - 20) < 0.5,
            $"a Text font is exported for old and new LiveSplit versions and reads back ({(fresh2.Components[0] as TextComponent)?.Font?.Size})");

        // New components with a right text font and own timer fonts (Timer and Detailed Timer): exported and read back.
        var fonts = new LayoutDocument
        {
            Components =
            [
                new TextComponent { Left = "A", Right = "B", Font2 = new FontSpec { Family = "Courier New", Size = 18, Bold = true } },
                new TimerComponent { TimerFontSize = 50, Height = 60, TimerFont = new FontSpec { Family = "Impact" } },
                new DetailedTimerComponent { Height = 90, TimerFontSize = 40, SegmentTimerFontSize = 20, TimerFont = new FontSpec { Family = "Georgia", Italic = true } },
            ],
        };
        var (fonts2, fontsXml) = RoundTrip(fonts, "fonts.lsl");
        Check(fontsXml.Contains("<OverrideFont2>True</OverrideFont2>") && fonts2.Components[0] is TextComponent { Font2: { Family: "Courier New", Bold: true } right } && Math.Abs(right.Size - 18) < 0.5,
            $"a Text right font is exported and reads back ({(fonts2.Components[0] as TextComponent)?.Font2?.Size})");
        Check(fonts2.Components[1] is TimerComponent { TimerFont.Family: "Impact" } ft && Math.Abs(ft.TimerFontSize - 50) < 0.5,
            $"a Timer's own timer font is exported and reads back at its size ({(fonts2.Components[1] as TimerComponent)?.TimerFontSize})");
        Check(fonts2.Components[2] is DetailedTimerComponent { TimerFont: { Family: "Georgia", Italic: true } } fdt && Math.Abs(fdt.TimerFontSize - 40) < 0.5,
            $"a Detailed Timer's own timer font is exported and reads back at its size ({(fonts2.Components[2] as DetailedTimerComponent)?.TimerFontSize})");
    }

    /// <summary>Stage F.5: settings from a newer LinuXSplit survive loading and saving here, and are not shared in exports.</summary>
    private static void UnknownJson()
    {
        var layout = new LayoutDocument { Components = [new TextComponent { Left = "x" }] };
        var node = JsonNode.Parse(layout.ToJson())!.AsObject();
        node["futureLayoutSetting"] = "kept";
        node["style"]!["futureStyleSetting"] = 7;
        node["components"]![0]!["futureComponentSetting"] = new JsonObject { ["nested"] = true };
        var loaded = LayoutDocument.FromJson(node.ToJsonString());
        var saved = JsonNode.Parse(loaded.ToJson())!;
        Check((string?)saved["futureLayoutSetting"] == "kept" && (int?)saved["style"]?["futureStyleSetting"] == 7 && (bool?)saved["components"]?[0]?["futureComponentSetting"]?["nested"] == true,
            $"unknown layout, style and component settings are kept when saving ({saved.ToJsonString()[..Math.Min(200, saved.ToJsonString().Length)]})");
        Check(loaded.Clone().Components[0].Unknown?.ContainsKey("futureComponentSetting") == true, "unknown settings survive copying a layout");

        var settings = new AppSettings();
        var s = JsonNode.Parse(settings.ToJson())!.AsObject();
        s["futureSetting"] = "/home/someone/private";
        s["sound"] = new JsonObject { ["outputDevice"] = "game_sink", ["outputDeviceLabel"] = "Game" };
        var loadedSettings = AppSettings.FromJson(s.ToJsonString());
        Check((string?)JsonNode.Parse(loadedSettings.ToJson())!["futureSetting"] == "/home/someone/private" && loadedSettings.Sound.OutputDevice == "game_sink",
            "unknown application settings are kept when saving");
        var shared = JsonNode.Parse(loadedSettings.WithoutMachineSpecific().ToJson())!;
        Check(shared["futureSetting"] is null && (string?)shared["sound"]?["outputDevice"] == "", "shared settings leave out unknown settings and the audio device");
        var old = AppSettings.FromJson("{\"schemaVersion\":1,\"run\":{\"game\":\"G\",\"category\":\"C\",\"segments\":[\"A\"]}}");
        Check(old.Sound.OutputDevice == "" && old.LayoutEditor is { LivePreview: false, PreviewNoticeSeen: false } && old.Unknown is null,
            "settings from before Stage F load with the new defaults (system default output, isolated preview)");
        var oldLayout = LayoutDocument.FromJson("{\"schemaVersion\":4,\"name\":\"Old\",\"style\":{\"background\":{\"kind\":\"Image\",\"imagePath\":\"/x.png\"}},\"components\":[]}");
        Check(oldLayout.Style.Background.ImageBlur == 0 && oldLayout.Unknown is null, "layouts from before Stage F load without blur");
    }

    private static void HeaderSettings(string root)
    {
        var clock = new ManualTimerClock();
        string[] names = ["-A1", "{Sec A}A2", "-B1", "{Sec B}B2", "C"];
        var run = Run.Create("Game", "Any%", names);
        run.CustomComparisons.Add("Goal");
        for (int i = 0; i < names.Length; i++)
        {
            run.Segments[i].PersonalBestSplitTime = new TimePair(TimeSpan.FromSeconds(10 * (i + 1)), TimeSpan.FromSeconds(8 * (i + 1)));
            run.Segments[i].BestSegmentTime = new TimePair(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(4));
            run.Segments[i].Comparisons["Goal"] = new TimePair(TimeSpan.FromSeconds(12 * (i + 1)), null);
        }
        var engine = new TimerEngine(run, clock) { ManualRepeatGuard = TimeSpan.Zero };
        var sub = new SubsplitsComponent { AutoFill = false, VisibleSplits = 20, SectionTimer = true, SectionSeparators = false, ShowSectionIcon = false, ShowIcons = false };
        var layout = new LayoutDocument { Components = [sub] };
        IReadOnlySet<int> toggled = new HashSet<int>();
        LayoutRow Heading(string name) => LayoutEvaluator.Evaluate(layout, engine.Snapshot(), clock.Now.TotalMilliseconds, null, toggled)[0].Rows
            .First(r => r.Cells.Count == 3 && r.Cells[0].Text == name);
        string Times(string name) => string.Join(" ", Heading(name).Cells.Skip(1).Select(c => c.Text));

        Check(Times("Sec A") == "- 20.0", $"before the run: no section time (-), the section's comparison time ({Times("Sec A")})");
        sub.HeaderComparison = "Goal";
        Check(Times("Sec A") == "- 24.0", $"heading comparison: Goal's section time ({Times("Sec A")})");
        sub.HeaderComparison = "Missing comparison";
        Check(Times("Sec A") == "- 20.0", "a comparison the run lacks falls back to the current comparison");
        sub.HeaderComparison = "Current Comparison";
        sub.HeaderTimingMethod = TimerSource.GameTime;
        Check(Times("Sec A") == "- 16.0", $"heading timing method: Game Time comparison ({Times("Sec A")})");

        engine.Execute(TimerCommand.Start);
        engine.Execute(TimerCommand.InitializeGameTime);
        engine.Execute(TimerCommand.SetGameTime, value: TimeSpan.Zero);
        clock.Advance(TimeSpan.FromSeconds(9)); engine.Execute(TimerCommand.Split);
        engine.Execute(TimerCommand.PauseGameTime);
        clock.Advance(TimeSpan.FromSeconds(9)); engine.Execute(TimerCommand.Split); // section A: real 18 vs 20, game 9 vs 16
        engine.Execute(TimerCommand.ResumeGameTime);
        toggled = new HashSet<int> { 0 };
        Check(Times("Sec A") == "9.0 −7.0", $"finished section, Game Time: section time and section delta ({Times("Sec A")})");
        sub.HeaderTimingMethod = TimerSource.RealTime;
        Check(Times("Sec A") == "18.0 −2.0" && Heading("Sec A").Cells[2].Color == LayoutColor.Parse(layout.Style.AheadColor, default),
            $"finished section, Real Time: ahead colour ({Times("Sec A")})");
        sub.HeaderComparison = "Goal";
        Check(Times("Sec A") == "18.0 −6.0", $"finished section against Goal ({Times("Sec A")})");
        sub.HeaderComparison = "Current Comparison";
        toggled = new HashSet<int>();

        clock.Advance(TimeSpan.FromSeconds(15)); // section B: 15 s of 20
        var live = Heading("Sec B");
        Check(Times("Sec B") == "15.0 20.0" && live.Cells[1].Live is { Game: false, OffsetMs: 18000 },
            $"current section, ahead: live section timer and the comparison time, no negative live delta ({Times("Sec B")})");
        clock.Advance(TimeSpan.FromSeconds(7)); // 22 s of 20
        Check(Times("Sec B") == "22.0 +2.0" && Heading("Sec B").Cells[2].Color == LayoutColor.Parse(layout.Style.BehindColor, default),
            $"current section, behind: the live section delta, as LiveSplit ({Times("Sec B")})");
        sub.HeaderTimingMethod = TimerSource.GameTime;
        Check(Times("Sec B") == "22.0 +6.0" && Heading("Sec B").Cells[1].Live is { Game: true, OffsetMs: 9000 },
            $"current section, Game Time: own live timer and delta ({Times("Sec B")})");
        sub.HeaderTimingMethod = TimerSource.Current;

        sub.HeaderText = false;
        Check(LayoutEvaluator.Evaluate(layout, engine.Snapshot(), clock.Now.TotalMilliseconds)[0].Rows.Any(r => r.Cells.Count == 3 && r.Cells[0].Text == "" && r.Cells[2].Text == "+2.0"),
            "HeaderText off hides the section's name on its heading");
        sub.HeaderText = true;

        // A skipped last split of section A: section B has no start, so its heading shows no time and its comparison.
        engine.Execute(TimerCommand.Reset);
        engine.Execute(TimerCommand.Start);
        clock.Advance(TimeSpan.FromSeconds(9)); engine.Execute(TimerCommand.Split);
        engine.Execute(TimerCommand.SkipSplit);
        clock.Advance(TimeSpan.FromSeconds(30));
        toggled = new HashSet<int> { 0 };
        Check(Times("Sec A") == "- -" && Times("Sec B") == "- 20.0",
            $"skipped split: finished section A without time shows -, section B without a start its comparison ({Times("Sec A")} | {Times("Sec B")})");

        // LiveSplit import and export.
        string dir = Path.Combine(root, "header");
        Directory.CreateDirectory(dir);
        string lsl = Path.Combine(dir, "h.lsl");
        File.WriteAllText(lsl, """
            <?xml version="1.0" encoding="UTF-8"?>
            <Layout version="1.6.1"><Mode>Vertical</Mode><VerticalWidth>300</VerticalWidth><Settings></Settings><Components>
            <Component><Path>LiveSplit.Subsplits.dll</Path><Settings><Version>1.6</Version><HeaderText>False</HeaderText><HeaderComparison>Best Segments</HeaderComparison><HeaderTimingMethod>Game Time</HeaderTimingMethod></Settings></Component>
            </Components></Layout>
            """);
        var (doc, report) = LslFile.Import(lsl, dir);
        Check(doc.Components[0] is SubsplitsComponent { HeaderText: false, HeaderComparison: "Best Segments", HeaderTimingMethod: TimerSource.GameTime }
            && !report.Warnings.Any(w => w.Contains("Header", StringComparison.Ordinal)), $"heading settings import ({report.Describe()})");
        string unchanged = LslFile.Export(doc).Xml;
        Check(unchanged.Contains("<HeaderComparison>Best Segments</HeaderComparison>") && unchanged.Contains("<HeaderTimingMethod>Game Time</HeaderTimingMethod>")
            && unchanged.Contains("<HeaderText>False</HeaderText>"), "unchanged export keeps the heading settings");
        ((SubsplitsComponent)doc.Components[0]).HeaderComparison = "Personal Best";
        ((SubsplitsComponent)doc.Components[0]).HeaderTimingMethod = TimerSource.Current;
        string edited = LslFile.Export(doc).Xml;
        Check(edited.Contains("<HeaderComparison>Personal Best</HeaderComparison>") && edited.Contains("<HeaderTimingMethod>Current Timing Method</HeaderTimingMethod>")
            && edited.Contains("<HeaderText>False</HeaderText>"), "edited heading settings are exported");
    }

    private static void RowsAndLabels()
    {
        var names = Enumerable.Range(1, 20).Select(i => $"S{i}").ToArray();
        var state = new TimerEngine(Run.Create("G", "C", names)).Snapshot();
        var splits = new SplitsComponent { RowHeight = 30, Padding = 0 };
        var layout = new LayoutDocument { Components = [splits] };
        var eval = LayoutEvaluator.Evaluate(layout, state, 0, availableHeight: 300);
        Check(eval[0].Rows.Count == 10 && eval[0].Rows.All(r => LayoutMetrics.RowHeight(r) == 30) && LayoutMetrics.FillRowHeight(splits, layout.Style) == 30,
            $"row height decides how many rows fit ({eval[0].Rows.Count})");
        splits.ShowColumnLabels = true;
        eval = LayoutEvaluator.Evaluate(layout, state, 0, availableHeight: 300);
        Check(eval[0].Rows.Count == 10 && eval[0].Rows[0].Cells.Select(c => c.Text).SequenceEqual(["", "+/-", "Time"]), "column labels take one row");
        splits.DeltaRightmost = true;
        var labels = LayoutEvaluator.Evaluate(layout, state, 0, availableHeight: 300)[0].Rows[0];
        Check(labels.Cells.Select(c => c.Text).SequenceEqual(["", "Time", "+/-"]), "LiveSplit column order: delta at the right edge");
    }

    private static void NativeExport(string dir)
    {
        var doc = new LayoutDocument
        {
            Name = "Native", Width = 350, AlwaysOnTop = WindowTopmost.Always, MousePassThroughWhileRunning = true,
            Style =
            {
                FontFamily = "Tahoma", FontSize = 15, FontBold = true, TimesFont = { Family = "Consolas", Size = 14 }, TimerFont = { Family = "Arial", Bold = true, Italic = true },
                AheadLosingColor = "#FF223344", BehindGainingColor = "#FF445566", UseRainbowColor = true, DropShadows = true, ShadowColor = "#40000000", ShowBestSegments = false,
            },
            Components =
            [
                new TitleComponent { SingleLine = false, ShowFinishedRunsCount = true, ShowGameIcon = false, Alignment = TitleAlignment.Left, ShowVariables = true, ShowRegion = true,
                    Font = new FontSpec { Family = "Georgia", Size = 18, Italic = true } },
                new SplitsComponent { RowHeight = 31, IconSize = 18, ShowColumnLabels = true, DeltaRightmost = true, CurrentSplitColor2 = "#FF000080" },
                new SubsplitsComponent { SectionTimer = true, SectionTimerDecimals = 2, HeaderDecimals = 0, HeaderColor2 = "#FF101010", ShowSectionIcon = false, RowHeight = 27 },
                new TimerComponent { Height = 65, TimerFontSize = 52, SmallDecimals = true, DecimalsScale = 0.6, Center = true, ShowGradient = true, OverrideColor = true, Color = "#FFABCDEF" },
            ],
        };
        string file = Path.Combine(dir, "native.lsl");
        File.WriteAllText(file, LslFile.Export(doc).Xml);
        var (back, _) = LslFile.Import(file, Path.Combine(dir, "assets"));
        Check(back.LiveSplitScale == 1 && back.AlwaysOnTop == WindowTopmost.Always && back.MousePassThroughWhileRunning &&
              back.Style is { FontFamily: "Tahoma", FontSize: 15, FontBold: true, TimesFont: { Family: "Consolas", Size: 14 }, TimerFont: { Family: "Arial", Bold: true, Italic: true },
                  AheadLosingColor: "#FF223344", BehindGainingColor: "#FF445566", UseRainbowColor: true, DropShadows: true, ShadowColor: "#40000000", ShowBestSegments: false },
            "native layout: layout settings export and import back");
        Check(back.Components[0] is TitleComponent { SingleLine: false, ShowFinishedRunsCount: true, ShowGameIcon: false, Alignment: TitleAlignment.Left, ShowRegion: true,
                  Font: { Family: "Georgia", Size: 18, Italic: true } } &&
              back.Components[1] is SplitsComponent { RowHeight: 31, IconSize: 18, ShowColumnLabels: true, DeltaRightmost: true, CurrentSplitColor2: "#FF000080" } &&
              back.Components[2] is SubsplitsComponent { SectionTimer: true, SectionTimerDecimals: 2, HeaderDecimals: 0, HeaderColor2: "#FF101010", ShowSectionIcon: false, RowHeight: 27 } &&
              back.Components[3] is TimerComponent { Height: 65, DecimalsScale: 0.6, Center: true, ShowGradient: true, OverrideColor: true, Color: "#FFABCDEF" } t && Math.Abs(t.TimerFontSize - 52) < 0.1,
            $"native layout: component settings export and import back ({(back.Components[3] as TimerComponent)?.TimerFontSize})");
    }

    private sealed class Source(TimerEngine engine, LayoutDocument active, LayoutIcons icons) : IDisplaySource
    {
        public TimerDisplayState State() => engine.Snapshot();
        public double NowMs => engine.Clock.Now.TotalMilliseconds;
        public LayoutDocument? Layout(string spec) => spec == "active" ? active : null;
        public AutosplitterInfo? Autosplitter => null;
        public IReadOnlySet<int>? ToggledSections => null;
        public LayoutIcons? Icons => icons;
    }

    private static (TimerEngine Engine, LayoutDocument Layout, LayoutIcons Icons) WebSetup(string dir)
    {
        var (engine, clock) = PbRun("-A1", "{Section A}A2", "B");
        engine.Run.GameIcon = IconBlob(7);
        engine.Run.Segments[0].Icon = IconBlob(8);
        var icons = IconCache.For(engine.Run, Path.Combine(dir, "web-icons"));
        var layout = new LayoutDocument
        {
            Style = { FontFamily = "Times New Roman", DropShadows = true, UseRainbowColor = true },
            Components =
            [
                new TitleComponent { SingleLine = false },
                new SubsplitsComponent { SectionTimer = true, IconSize = 16, AutoFill = false, VisibleSplits = 6 },
                new TimerComponent { ShowGradient = true, SmallDecimals = true, DecimalsScale = 0.7, Center = true, Height = 60, TimerFontSize = 44 },
            ],
        };
        engine.Execute(TimerCommand.Start);
        clock.Advance(TimeSpan.FromSeconds(4));
        return (engine, layout, icons);
    }

    private static void WebSnapshot(string dir)
    {
        var (engine, layout, icons) = WebSetup(dir);
        var display = new WebDisplay { Name = "Compat", Layout = "active" };
        var urls = new List<string>();
        var snap = DisplaySnapshot.Build(display, new Source(engine, layout, icons), layout, null, p => { urls.Add(p); return "/img/" + (urls.Count - 1); });
        var comps = snap["layout"]!["components"]!.AsArray();
        var titleRow = comps[0]!["rows"]![0]!;
        var subRows = comps[1]!["rows"]!.AsArray();
        var timerCell = comps[2]!["rows"]![0]!["cells"]![0]!;
        Check((string?)snap["layout"]!["shadow"] == "1px 1px 0 rgba(0,0,0,0.502), 2px 2px 0 rgba(0,0,0,0.502)", $"shadow CSS ({snap["layout"]!["shadow"]})");
        Check((string?)titleRow["icon"] == "/img/0" && (double?)titleRow["is"] > 0 && urls[0] == icons.Game, "title icon served through the display's image route");
        Check(subRows.Any(r => (string?)r!["icon"] is not null) && subRows.All(r => r!["sep"]!.GetValue<double>() > 0 || (double?)r["is"] == 16), "segment icons and reserved icon space");
        var header = subRows.First(r => r!["cells"]!.AsArray().Count == 3)!;
        Check(header["cells"]![1]!["g"] is not null && ((double?)header["cells"]![1]!["o"] ?? 0) == 0 && header["cells"]![1]!["c2"] is not null,
            "section timer is a live cell with its offset and gradient");
        Check((string?)timerCell["f"] is { } f && f.StartsWith("\"Times New Roman\"") && (double?)timerCell["ds"] == 0.7 && timerCell["c2"] is not null &&
              (string?)timerCell["a"] == "center" && (bool?)timerCell["g"] == false && (int?)timerCell["d"] == 2,
            "timer cell: font stack with fallbacks, small decimals, gradient, centred, live");
        ((ManualTimerClock)engine.Clock).Advance(TimeSpan.FromMilliseconds(700));
        var later = DisplaySnapshot.Build(display, new Source(engine, layout, icons), layout, null, p => { int i = urls.IndexOf(p); return "/img/" + (i < 0 ? 99 : i); });
        var keyLayout = JsonNode.Parse(DisplaySnapshot.ContentKey(later))!["layout"]!["components"]!.AsArray();
        var liveCells = keyLayout.SelectMany(c => c!["rows"]!.AsArray()).SelectMany(r => r!["cells"]!.AsArray()).Where(c => c!["g"] is not null).ToList();
        Check(liveCells.Count == 2 && liveCells.All(c => c!["t"] is null), "running timer and section timer texts are not part of the content key (clients animate them)");
    }

    private static async Task Browser(string dir)
    {
        if (BrowserShot.FindBrowser() is null) { Console.WriteLine("SKIP: layout-compat browser rendering (no Chromium-based browser installed)"); return; }
        var (engine, layout, icons) = WebSetup(dir);
        var settings = new WebServerSettings { Port = WebTransparencyTests.FreePortPair() };
        var display = new WebDisplay { Name = "Compat", Layout = "active", Fps = 30 };
        settings.Displays.Add(display);
        var server = new DisplayServer(new Source(engine, layout, icons), () => settings, new ThemeStore(Path.Combine(dir, "themes")));
        server.Start();
        try
        {
            await using var b = await BrowserShot.Open(420, 400);
            await b.Navigate(server.DisplayUrl(display));
            await Task.Delay(1500);
            var result = await b.Evaluate("""
                (async () => {
                  const timer = document.querySelector(".lxs-cell.timer");
                  const icons = [...document.querySelectorAll(".lxs-icon")].filter(i => i.style.backgroundImage);
                  const url = icons.length ? icons[0].style.backgroundImage.slice(5, -2) : "";
                  const img = url ? await fetch(url).then(r => r.ok && r.headers.get("content-type") === "image/png") : false;
                  const big = parseFloat(getComputedStyle(timer.firstChild).fontSize), small = parseFloat(getComputedStyle(timer.lastChild).fontSize);
                  const t1 = timer.textContent; await new Promise(r => setTimeout(r, 250)); const t2 = timer.textContent;
                  return JSON.stringify({
                    parts: timer.children.length, ratio: small / big, decimals: timer.lastChild.textContent,
                    gradient: timer.classList.contains("gradient") && getComputedStyle(timer).backgroundImage.startsWith("linear-gradient"),
                    filter: getComputedStyle(timer).filter, centre: getComputedStyle(timer).textAlign,
                    shadow: getComputedStyle(timer.closest(".lxs-comp")).textShadow,
                    font: getComputedStyle(timer).fontFamily, icons: icons.length, img, moving: t1 !== t2,
                  });
                })()
                """);
            var r = JsonNode.Parse((string)result!)!;
            Check((int?)r["parts"] == 2 && Math.Abs((double)r["ratio"]! - 0.7) < 0.02 && ((string?)r["decimals"])?.StartsWith('.') == true,
                $"browser: timer digits and smaller decimals ({r})");
            Check((bool?)r["gradient"] == true && ((string?)r["filter"])?.Contains("drop-shadow") == true && (string?)r["centre"] == "center",
                $"browser: gradient timer with drop shadow, centred ({r["filter"]})");
            Check(((string?)r["shadow"])?.Contains("1px 1px") == true && ((string?)r["font"])?.Contains("Liberation Serif") == true, $"browser: text shadow and font fallbacks ({r["font"]})");
            Check((int?)r["icons"] >= 2 && (bool?)r["img"] == true, $"browser: icons load from the display server ({r["icons"]})");
            Check((bool?)r["moving"] == true, "browser: the timer keeps running with split decimals");
        }
        finally { server.Dispose(); }
    }
}
