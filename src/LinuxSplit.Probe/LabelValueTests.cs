using System.Text.Json.Nodes;
using System.Xml.Linq;
using LinuxSplit.Configuration;
using LinuxSplit.Layout;
using LinuxSplit.Timing;
using LinuxSplit.Web;

/// <summary>
/// Stage E.4 two-row information components: LiveSplit's Display2Rows for the label/value components (label row, value
/// row, own alignments, label/value fonts and colours), LiveSplit import/export, saved layouts and the web display.
/// </summary>
internal static class LabelValueTests
{
    private static readonly List<string> Failures = [];
    private static void Check(bool ok, string what) { if (!ok) Failures.Add(what); }

    internal static int SelfTest()
    {
        Failures.Clear();
        try
        {
            Rows();
            Sizing();
            Lsl();
            Saved();
            Web();
            Browser().GetAwaiter().GetResult();
        }
        catch (Exception ex) { Failures.Add("unexpected " + ex); }
        if (Failures.Count > 0)
        {
            foreach (var f in Failures) Console.Error.WriteLine($"FAIL: label-value: {f}");
            return 3;
        }
        Console.WriteLine("PASS: label-value (two rows for every label/value component, alignments, fonts and colours; LiveSplit Display2Rows import/export; saved layouts; web snapshot and browser)");
        return 0;
    }

    private static IReadOnlyList<EvaluatedComponent> Eval(LayoutDocument layout, TimerEngine e, ManualTimerClock c) =>
        LayoutEvaluator.Evaluate(layout, e.Snapshot(), c.Now.TotalMilliseconds);

    /// <summary>Every label/value component, one row and two rows.</summary>
    private static LabelValueComponent[] All() =>
    [
        new PreviousSegmentComponent(), new SumOfBestComponent(), new TextComponent { Left = "L", Right = "R" }, new PossibleTimeSaveComponent(),
        new RunPredictionComponent(), new TotalPlaytimeComponent(), new CurrentComparisonComponent(), new CurrentTimingMethodComponent(),
        new CounterComponent(), new PbChanceComponent(), new DeltaComponent(), new ComparisonTimeComponent(),
    ];

    private static void Rows()
    {
        var (e, c) = ComponentTests.Run3();
        var one = Eval(new LayoutDocument { Components = [.. All()] }, e, c);
        var twoComponents = All();
        foreach (var x in twoComponents) x.TwoRows = true;
        var two = Eval(new LayoutDocument { Components = [.. twoComponents] }, e, c);
        Check(one.Count == twoComponents.Length && two.Count == one.Count, $"every component is shown ({one.Count}, {two.Count})");
        for (int i = 0; i < Math.Min(one.Count, two.Count); i++)
        {
            string name = one[i].Component.DisplayName;
            var row = one[i].Rows[0];
            Check(one[i].Rows.Count == 1 && row.Cells.Count == 2, $"{name}: one row of label and value");
            Check(two[i].Rows.Count == 2 && two[i].Rows.All(r => r.Cells.Count == 1), $"{name}: two rows of one cell each");
            if (two[i].Rows.Count != 2 || row.Cells.Count != 2) continue;
            var (label, value) = (two[i].Rows[0].Cells[0], two[i].Rows[1].Cells[0]);
            Check(label.Text == row.Cells[0].Text && value.Text == row.Cells[1].Text, $"{name}: the label above, the value below ({label.Text} / {value.Text})");
            Check(label.Align == TextAlign.Left && value.Align == TextAlign.Right, $"{name}: LiveSplit's alignment (label left, value right)");
            Check(label.FontSize == row.Cells[0].FontSize && value.FontSize == row.Cells[1].FontSize && value.Color == row.Cells[1].Color,
                $"{name}: fonts and colours are kept");
            double h1 = LayoutMetrics.ContentHeight(one[i]), h2 = LayoutMetrics.ContentHeight(two[i]);
            Check(h2 > h1 * 1.5, $"{name}: two rows are taller ({h1:0.#} → {h2:0.#})");
        }

        var sob = new SumOfBestComponent { TwoRows = true, LabelAlign = TextAlign.Center, ValueAlign = TextAlign.Left, TextColor = "#FF00FF00", ValueColor = "#FFFF0000",
            Font = new FontSpec { Family = "Label Font", Size = 11 }, TimesFont = new FontSpec { Family = "Value Font", Size = 22, Bold = true } };
        var r = Eval(new LayoutDocument { Components = [sob] }, e, c)[0].Rows;
        Check(r[0].Cells[0].Align == TextAlign.Center && r[1].Cells[0].Align == TextAlign.Left, "own label and value alignments");
        Check(r[0].Cells[0] is { Family: "Label Font", FontSize: 11 } && r[0].Cells[0].Color == new LayoutColor(255, 0, 255, 0), "label font and colour");
        Check(r[1].Cells[0] is { Family: "Value Font", FontSize: 22, Bold: true } && r[1].Cells[0].Color == new LayoutColor(255, 255, 0, 0), "value font and colour");

        var lone = new TextComponent { Left = "only", TwoRows = true, Align = TextAlign.Center };
        var lr = Eval(new LayoutDocument { Components = [lone] }, e, c)[0].Rows;
        Check(lr.Count == 1 && lr[0].Cells[0].Align == TextAlign.Center, "a Text without a right part stays one centred row");
    }

    /// <summary>
    /// LiveSplit 1.8's two-row geometry: each row is 0.9 of its font's line spacing (InfoTextComponent: 0.9 × (value
    /// line + label line), no padding), imported layouts reach LiveSplit's height without padding, and a horizontal
    /// layout always shows two rows.
    /// </summary>
    private static void Sizing()
    {
        var clock = new ManualTimerClock();
        var e = new TimerEngine(Run.Create("G", "C", "A", "B"), clock);
        var sob = new SumOfBestComponent { TwoRows = true };
        var layout = new LayoutDocument { Style = { FontFamily = "Segoe UI", FontSize = 16 }, Components = [sob, new SumOfBestComponent()] };
        var rows = Eval(layout, e, clock)[0].Rows;
        double expected = 0.9 * 1.33 * 16;
        Check(rows.Count == 2 && rows.All(r => Math.Abs(LayoutMetrics.RowHeight(r) - expected) < 0.01),
            $"two rows: 0.9 × line spacing each ({string.Join(", ", rows.Select(r => LayoutMetrics.RowHeight(r).ToString("0.##")))} vs {expected:0.##})");
        sob.TimesFont = new FontSpec { Size = 24 };
        rows = Eval(layout, e, clock)[0].Rows;
        Check(LayoutMetrics.RowHeight(rows[1]) > LayoutMetrics.RowHeight(rows[0]) + 5, "a larger value font makes the value row taller");
        sob.TimesFont = null;
        layout.Direction = LayoutDirection.Horizontal;
        var horizontal = Eval(layout, e, clock);
        Check(horizontal.All(c => c.Rows.Count == 2), "horizontal layout: information components always show two rows (LiveSplit)");

        // Imported: LiveSplit's height (0.9 × (times line + text line) units, Segoe UI 1.33) with no padding needed.
        string xml = $$"""
            <Layout version="1.6.1"><Mode>Vertical</Mode><VerticalWidth>300</VerticalWidth><Settings>
              <TextFont><![CDATA[{{LayoutTests.FontBlob("Segoe UI", 16)}}]]></TextFont><TimesFont><![CDATA[{{LayoutTests.FontBlob("Segoe UI", 20)}}]]></TimesFont></Settings><Components>
              <Component><Path>LiveSplit.PreviousSegment.dll</Path><Settings><Display2Rows>True</Display2Rows></Settings></Component>
              <Component><Path>LiveSplit.PreviousSegment.dll</Path><Settings><Display2Rows>False</Display2Rows></Settings></Component>
              <Component><Path>LiveSplit.Text.dll</Path><Settings><Display2Rows>True</Display2Rows><Text1>a</Text1><Text2>b</Text2></Settings></Component>
            </Components></Layout>
            """;
        string dir = Path.Combine(Path.GetTempPath(), $"lxs-labelvalue-size-{Environment.ProcessId}");
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "s.lsl"), xml);
            var (doc, _) = LslFile.Import(Path.Combine(dir, "s.lsl"), Path.Combine(dir, "assets"));
            var eval = LayoutEvaluator.Evaluate(doc, e.Snapshot(), 0);
            double two = LayoutMetrics.ContentHeight(eval[0]), one = LayoutMetrics.ContentHeight(eval[1]), text = LayoutMetrics.ContentHeight(eval[2]);
            // LiveSplit units (Segoe UI: line 1.33 em): one row 25 (as imported); two rows 0.9 × (value line + label line):
            // Previous Segment's value in the times font (20), the Text component's in the text font (16).
            double timeTwo = 0.9 * 1.33 * (20 + 16), textTwo = 0.9 * 1.33 * (16 + 16);
            // This file's scale is 1 (a one-row Text-sized row: 25 units = 20.8 px of text + 2 × 2.1 padding).
            Check(Math.Abs(doc.Components[1].Padding - 2.1) < 0.01 && Math.Abs(two - timeTwo) < 0.05 && Math.Abs(text - textTwo) < 0.05 && doc.Components[0].Padding == 0,
                $"imported two-row heights as in LiveSplit, no padding ({two:0.##} vs {timeTwo:0.##}, {text:0.##} vs {textTwo:0.##}; one row {one:0.##})");
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    private static void Lsl()
    {
        string xml = """
            <Layout version="1.6.1"><Mode>Vertical</Mode><VerticalWidth>300</VerticalWidth><Settings><TextColor>FFFFFFFF</TextColor></Settings><Components>
              <Component><Path>LiveSplit.PreviousSegment.dll</Path><Settings><Version>1.6</Version><Display2Rows>True</Display2Rows></Settings></Component>
              <Component><Path>LiveSplit.Delta.dll</Path><Settings><Version>1.4</Version><OverrideTextColor>True</OverrideTextColor><TextColor>FF00FF00</TextColor><Display2Rows>True</Display2Rows></Settings></Component>
              <Component><Path>LiveSplit.ComparisonTime.dll</Path><Settings><Version>1.0</Version><Display2Rows>True</Display2Rows></Settings></Component>
              <Component><Path>LiveSplit.TotalPlaytime.dll</Path><Settings><Version>1.6</Version><Display2Rows>False</Display2Rows></Settings></Component>
            </Components></Layout>
            """;
        string dir = Path.Combine(Path.GetTempPath(), $"lxs-labelvalue-{Environment.ProcessId}");
        Directory.CreateDirectory(dir);
        try
        {
            string path = Path.Combine(dir, "two-rows.lsl");
            File.WriteAllText(path, xml);
            var (doc, report) = LslFile.Import(path, Path.Combine(dir, "assets"));
            Check(doc.Components[0] is PreviousSegmentComponent { TwoRows: true } && doc.Components[1] is DeltaComponent { TwoRows: true, TextColor: "#FF00FF00" } &&
                  doc.Components[2] is ComparisonTimeComponent { TwoRows: true } && doc.Components[3] is TotalPlaytimeComponent { TwoRows: false },
                "Display2Rows imported (Previous Segment, Delta with its label colour, Comparison Time; off stays off)");
            Check(!report.Warnings.Any(w => w.Contains("two-row", StringComparison.OrdinalIgnoreCase)), $"two rows are no longer reported ({string.Join(" | ", report.Warnings)})");
            Check(doc.Components[0].Padding < new PreviousSegmentComponent().Padding + 0.01, $"two-row padding from the two-row height ({doc.Components[0].Padding})");
            var (exported, _) = LslFile.Export(doc);
            var diff = LayoutTests.XmlDifferences(XElement.Parse(xml), XElement.Parse(exported[exported.IndexOf('<', 1)..]));
            Check(diff.Count == 0, $"unchanged export reproduces the file ({string.Join("; ", diff.Take(5))})");
            ((LabelValueComponent)doc.Components[0]).TwoRows = false;
            ((LabelValueComponent)doc.Components[3]).TwoRows = true;
            var edited = XElement.Parse(LslFile.Export(doc).Xml is var x ? x[x.IndexOf('<', 1)..] : "");
            var values = edited.Descendants("Component").Select(cmp => (string?)cmp.Element("Settings")?.Element("Display2Rows")).ToList();
            Check(values.SequenceEqual(["False", "True", "True", "True"]), $"edited two rows are exported ({string.Join(",", values)})");
            var fresh = new LayoutDocument { Components = [new SumOfBestComponent { TwoRows = true }, new DeltaComponent { TwoRows = true }] };
            string created = LslFile.Export(fresh).Xml;
            Check(System.Text.RegularExpressions.Regex.Matches(created, "<Display2Rows>True</Display2Rows>").Count == 2, "new components export Display2Rows");
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    private static void Saved()
    {
        var doc = new LayoutDocument { Components = [new CounterComponent { TwoRows = true, LabelAlign = TextAlign.Right, ValueAlign = TextAlign.Center }, new SumOfBestComponent()] };
        var back = LayoutDocument.FromJson(doc.ToJson());
        Check(back.Components[0] is CounterComponent { TwoRows: true, LabelAlign: TextAlign.Right, ValueAlign: TextAlign.Center }, "two rows and alignments are saved");
        Check(back.Components[1] is SumOfBestComponent { TwoRows: false, LabelAlign: TextAlign.Left, ValueAlign: TextAlign.Right }, "defaults: one row, label left, value right");
        string old = """{"schemaVersion":4,"components":[{"type":"sumOfBest","label":"Sum of Best"}]}""";
        Check(LayoutDocument.FromJson(old).Components[0] is SumOfBestComponent { TwoRows: false }, "older layouts stay on one row");
    }

    private static void Web()
    {
        var (e, _) = ComponentTests.Run3();
        var layout = new LayoutDocument { Components = [new SumOfBestComponent { TwoRows = true }, new CurrentComparisonComponent()] };
        var snap = DisplaySnapshot.Build(new WebDisplay { Name = "Two rows", Layout = "active" }, new Source(e, layout), layout, null, _ => null);
        var comps = snap["layout"]!["components"]!.AsArray();
        var rows = comps[0]!["rows"]!.AsArray();
        Check(rows.Count == 2 && (string?)rows[0]!["cells"]![0]!["a"] == "left" && (string?)rows[1]!["cells"]![0]!["a"] == "right", $"two rows in the snapshot ({comps[0]!.ToJsonString()})");
        Check(comps[1]!["rows"]!.AsArray().Count == 1, "one-row components unchanged");
    }

    private sealed class Source(TimerEngine engine, LayoutDocument active) : IDisplaySource
    {
        public TimerDisplayState State() => engine.Snapshot();
        public double NowMs => engine.Clock.Now.TotalMilliseconds;
        public LayoutDocument? Layout(string spec) => spec == "active" ? active : null;
        public AutosplitterInfo? Autosplitter => null;
        public IReadOnlySet<int>? ToggledSections => null;
    }

    /// <summary>In a real browser the value row's lone right-aligned cell sits at the right edge.</summary>
    private static async Task Browser()
    {
        if (BrowserShot.FindBrowser() is null) { Console.WriteLine("SKIP: label-value browser rendering (no Chromium-based browser installed)"); return; }
        string dir = Path.Combine(Path.GetTempPath(), $"lxs-labelvalue-web-{Environment.ProcessId}");
        Directory.CreateDirectory(dir);
        var (engine, _) = ComponentTests.Run3();
        var layout = new LayoutDocument { Width = 320, Components = [new SumOfBestComponent { TwoRows = true }, new CurrentComparisonComponent { TwoRows = true, ValueAlign = TextAlign.Center }] };
        var settings = new WebServerSettings { Port = WebTransparencyTests.FreePortPair() };
        var display = new WebDisplay { Name = "Two rows", Layout = "active", Fps = 30 };
        settings.Displays.Add(display);
        var server = new DisplayServer(new Source(engine, layout), () => settings, new ThemeStore(Path.Combine(dir, "themes")));
        server.Start();
        try
        {
            await using var b = await BrowserShot.Open(400, 300);
            await b.Navigate(server.DisplayUrl(display));
            await Task.Delay(1500);
            var result = await b.Evaluate("""
                (() => {
                  const out = [];
                  for (const comp of document.querySelectorAll(".lxs-comp")) {
                    const rows = [...comp.querySelectorAll(".lxs-row")].map(r => {
                      const rr = r.getBoundingClientRect(), c = r.querySelector(".lxs-cell"), cr = c.getBoundingClientRect(), tr = document.createRange();
                      tr.selectNodeContents(c);
                      const t = tr.getBoundingClientRect();
                      return { top: rr.top, left: t.left - rr.left, right: rr.right - t.right };
                    });
                    out.push(rows);
                  }
                  return JSON.stringify(out);
                })()
                """);
            var j = JsonNode.Parse((string)result!)!.AsArray();
            var sob = j[0]!.AsArray();
            Check(sob.Count == 2 && (double)sob[1]!["top"]! > (double)sob[0]!["top"]! && (double)sob[0]!["left"]! < 20 && (double)sob[1]!["right"]! < 20,
                $"browser: label at the left on the first row, value at the right below ({j[0]})");
            var cc = j[1]!.AsArray();
            Check(cc.Count == 2 && Math.Abs((double)cc[1]!["left"]! - (double)cc[1]!["right"]!) < 12, $"browser: centred value ({j[1]})");
        }
        finally
        {
            server.Dispose();
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }
}
