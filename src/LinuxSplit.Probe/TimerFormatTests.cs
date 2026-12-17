using System.Text;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using LinuxSplit.Community;
using LinuxSplit.Configuration;
using LinuxSplit.Layout;
using LinuxSplit.Timing;
using LinuxSplit.Visual;
using LinuxSplit.Web;

/// <summary>
/// Timer precision and time format (per Timer component): decimals 0-3, automatic / always minutes / always hours,
/// smaller decimals and their size, decimals colour. Covers the formatter (table, boundaries, a dense property check),
/// the evaluator (offsets, zero, paused, finished), persistence (JSON, migration, configuration backups, community
/// layout packages), LiveSplit import/export, the web snapshot, and the browser formatter's parity and Seconds only.
/// </summary>
internal static class TimerFormatTests
{
    private static readonly List<string> Failures = [];
    private static void Check(bool ok, string what) { if (!ok) Failures.Add(what); }

    private static readonly TimeDigits[] AllDigits = [TimeDigits.Automatic, TimeDigits.Minutes, TimeDigits.Hours];

    internal static int SelfTest()
    {
        Failures.Clear();
        string root = Path.Combine(Path.GetTempPath(), $"lxs-timer-format-{Environment.ProcessId}");
        try
        {
            Directory.CreateDirectory(root);
            Formatter();
            Evaluator();
            Persistence(root);
            LiveSplit(root);
            Web(root);
            Browser(root).GetAwaiter().GetResult();
        }
        catch (Exception ex) { Failures.Add("unexpected " + ex); }
        finally { try { Directory.Delete(root, true); } catch (IOException) { } }
        if (Failures.Count > 0)
        {
            foreach (var f in Failures) Console.Error.WriteLine($"FAIL: timer-format: {f}");
            return 3;
        }
        Console.WriteLine("PASS: timer precision and format (decimals 0-3 × automatic/minutes/hours: table, boundaries, truncation, negatives, dense check; " +
            "small decimals and colour; offsets, zero, paused, finished; precision unchanged; JSON, migration, config backup, community package; " +
            "LiveSplit TimerFormat/DigitsFormat/Accuracy/DecimalsSize import and export; web snapshot; browser parity and Seconds only).");
        return 0;
    }

    /// <summary>Values (ms) around every boundary, incl. negatives (start offsets) and fractions of a millisecond.</summary>
    internal static readonly double[] Values =
    [
        0, 1, 9, 10, 99, 100, 999, 999.5, 1000, 5000, 9999, 10000, 15230, 15234, 59990, 59999, 59999.5, 60000, 60001, 85430, 599999, 600000,
        3599999, 3600000, 3600001, 5143820, 35999999, 36000000, 360000000, -1, -999, -1000, -1500, -5000, -59999, -60000, -65500, -3600000, -3600500,
    ];

    private static void Formatter()
    {
        string F(double? ms, int d, TimeDigits g) => TimeFormat.Timer(ms, d, g);
        var table = new (double? Ms, int D, TimeDigits G, string Expected)[]
        {
            (15230, 2, TimeDigits.Automatic, "15.23"), (85430, 2, TimeDigits.Automatic, "1:25.43"), (5143820, 2, TimeDigits.Automatic, "1:25:43.82"),
            (15230, 2, TimeDigits.Minutes, "0:15.23"), (15230, 2, TimeDigits.Hours, "0:00:15.23"), (85430, 2, TimeDigits.Hours, "0:01:25.43"),
            (5143820, 2, TimeDigits.Minutes, "1:25:43.82"), (15234, 3, TimeDigits.Automatic, "15.234"), (15234, 1, TimeDigits.Automatic, "15.2"),
            (15999, 0, TimeDigits.Automatic, "15"), (15999, 0, TimeDigits.Minutes, "0:15"), (15999, 0, TimeDigits.Hours, "0:00:15"),
            (0, 2, TimeDigits.Automatic, "0.00"), (0, 0, TimeDigits.Automatic, "0"), (0, 3, TimeDigits.Minutes, "0:00.000"), (0, 1, TimeDigits.Hours, "0:00:00.0"),
            (59999, 2, TimeDigits.Automatic, "59.99"), (60000, 2, TimeDigits.Automatic, "1:00.00"), (3599999, 3, TimeDigits.Automatic, "59:59.999"),
            (3600000, 0, TimeDigits.Automatic, "1:00:00"), (36000000, 2, TimeDigits.Automatic, "10:00:00.00"), (360000000, 1, TimeDigits.Minutes, "100:00:00.0"),
            (-5000, 2, TimeDigits.Automatic, "−5.00"), (-5000, 2, TimeDigits.Minutes, "−0:05.00"), (-65500, 1, TimeDigits.Automatic, "−1:05.5"),
            (-1, 2, TimeDigits.Automatic, "−0.00"), (-3600500, 0, TimeDigits.Hours, "−1:00:00"), (null, 2, TimeDigits.Hours, "-"),
            (999.5, 3, TimeDigits.Automatic, "0.999"), (15230, 7, TimeDigits.Automatic, "15.230"), (15230, -2, TimeDigits.Automatic, "15"),
        };
        foreach (var (ms, d, g, expected) in table)
            Check(F(ms, d, g) == expected, $"format {ms} ms, {d} decimals, {g}: '{F(ms, d, g)}' (expected '{expected}')");

        // Dense property check: every combination over many values, incl. every boundary ±1 ms.
        var values = Values.Concat(Enumerable.Range(0, 4000).Select(i => i * 997.0 + (i % 7) * 0.5)).Concat(Values.SelectMany(v => new[] { v - 1, v + 1 })).ToList();
        int bad = 0;
        string? first = null;
        foreach (double v in values)
            foreach (var g in AllDigits)
                for (int d = 0; d <= 3; d++)
                {
                    string text = F(v, d, g);
                    if (!Consistent(text, v, d, g)) { bad++; first ??= $"{v} ms, {d}, {g} → '{text}'"; }
                }
        Check(bad == 0, $"every formatted value parses back to the time truncated to its decimals, with the right units ({bad} bad, first: {first})");
    }

    /// <summary>Text shows the right number of decimals and units, and reads back as the value truncated toward zero.</summary>
    private static bool Consistent(string text, double ms, int decimals, TimeDigits digits)
    {
        bool negative = text.StartsWith('−');
        string body = negative ? text[1..] : text;
        int colons = body.Count(c => c == ':');
        double abs = Math.Abs(ms);
        int needed = abs >= 3600000 || digits == TimeDigits.Hours ? 2 : abs >= 60000 || digits == TimeDigits.Minutes ? 1 : 0;
        if (colons != needed || negative != (ms < 0)) return false;
        int dot = body.IndexOf('.');
        if (decimals == 0 ? dot >= 0 : dot < 0 || body.Length - dot - 1 != decimals) return false;
        double seconds = 0;
        foreach (string part in (dot < 0 ? body : body[..dot]).Split(':')) seconds = seconds * 60 + int.Parse(part);
        if (colons > 0 && body.Split('.')[0].Split(':').Skip(1).Any(p => p.Length != 2)) return false; // "1:05", never "1:5"
        double shown = seconds * 1000 + (dot < 0 ? 0 : int.Parse(body[(dot + 1)..]) * Math.Pow(10, 3 - decimals));
        double step = Math.Pow(10, 3 - decimals);
        return shown <= abs + 1e-6 && abs - shown < step - 1e-9;
    }

    private static LayoutCell TimerCell(LayoutDocument layout, TimerEngine engine, ManualTimerClock clock) =>
        LayoutEvaluator.Evaluate(layout, engine.Snapshot(), clock.Now.TotalMilliseconds)[0].Rows[0].Cells[^1];

    private static void Evaluator()
    {
        var clock = new ManualTimerClock();
        var run = Run.Create("G", "C", "A", "B");
        run.Offset = TimeSpan.FromSeconds(-5);
        var engine = new TimerEngine(run, clock) { ManualRepeatGuard = TimeSpan.Zero };
        var timer = new TimerComponent { Decimals = 2, Format = TimeDigits.Minutes };
        var layout = new LayoutDocument { Components = [timer] };
        var st = layout.Style;
        LayoutColor C(string c) => LayoutColor.Parse(c, default);

        var cell = TimerCell(layout, engine, clock);
        Check(cell is { Text: "−0:05.00", DecimalScale: 1, DecimalColor: null, SplitsDecimals: false } && cell.Color == C(st.NotRunningColor) && cell.Live is { Digits: TimeDigits.Minutes, Decimals: 2 },
            $"before the start: the negative offset, always minutes, default appearance ({cell.Text})");
        engine.Execute(TimerCommand.Start);
        clock.Advance(TimeSpan.FromMilliseconds(4999.6));
        cell = TimerCell(layout, engine, clock);
        Check(cell.Text == "−0:00.00" && cell.Color == C(st.NotRunningColor), $"counting up through the offset ({cell.Text})");
        clock.Advance(TimeSpan.FromMilliseconds(0.4));
        Check(TimerCell(layout, engine, clock).Text == "0:00.00", "zero");
        clock.Advance(TimeSpan.FromMilliseconds(59999));
        Check(TimerCell(layout, engine, clock).Text == "0:59.99", "just below a minute");
        clock.Advance(TimeSpan.FromMilliseconds(1));
        Check(TimerCell(layout, engine, clock).Text == "1:00.00", "minute transition");
        clock.Advance(TimeSpan.FromMilliseconds(3540000 - 1));
        Check(TimerCell(layout, engine, clock).Text == "59:59.99", "just below an hour");
        clock.Advance(TimeSpan.FromMilliseconds(1));
        Check(TimerCell(layout, engine, clock).Text == "1:00:00.00", "hour transition");
        timer.Format = TimeDigits.Hours;
        timer.Decimals = 3;
        clock.Advance(TimeSpan.FromMilliseconds(1234.5));
        engine.Execute(TimerCommand.Pause);
        string paused = TimerCell(layout, engine, clock).Text;
        clock.Advance(TimeSpan.FromSeconds(30));
        cell = TimerCell(layout, engine, clock);
        Check(paused == "1:00:01.234" && cell.Text == paused && cell.Color == C(st.PausedColor), $"paused: frozen and formatted ({paused})");
        engine.Execute(TimerCommand.Resume);
        engine.Execute(TimerCommand.Split);
        engine.Execute(TimerCommand.Split);
        var exact = engine.Snapshot().Basis.RealMs;
        timer.Decimals = 0;
        cell = TimerCell(layout, engine, clock);
        Check(engine.Snapshot().Phase == "Ended" && cell.Text == "1:00:01" && engine.Snapshot().Basis.RealMs == exact && engine.Run.Segments[1].SplitTime.RealTime == TimeSpan.FromMilliseconds(exact!.Value),
            $"finished: formatted to 0 decimals while the recorded time keeps full precision ({cell.Text}, {exact})");

        // Smaller decimals and their colour.
        timer.SmallDecimals = true;
        timer.DecimalsScale = 0.55;
        timer.Decimals = 2;
        timer.OverrideDecimalsColor = true;
        timer.DecimalsColor = "#FF102030";
        cell = TimerCell(layout, engine, clock);
        Check(cell is { DecimalScale: 0.55, SplitsDecimals: true } && cell.DecimalColor == new LayoutColor(255, 0x10, 0x20, 0x30) && cell.DecimalColor2 is null && cell.Color != cell.DecimalColor,
            "smaller decimals with their own colour");
        timer.ShowGradient = true;
        cell = TimerCell(layout, engine, clock);
        Check(cell.DecimalColor == new LayoutColor(255, 0x10, 0x20, 0x30).GradientTop() && cell.DecimalColor2 == new LayoutColor(255, 0x10, 0x20, 0x30).GradientBottom(),
            "gradient decimals use their own colour's gradient");
        timer.OverrideDecimalsColor = false;
        timer.SmallDecimals = false;
        cell = TimerCell(layout, engine, clock);
        Check(cell is { DecimalScale: 1, DecimalColor: null, SplitsDecimals: false }, "decimals inherit the timer colour and size when off");
    }

    private static void Persistence(string dir)
    {
        var timer = new TimerComponent { Decimals = 3, Format = TimeDigits.Hours, SmallDecimals = true, DecimalsScale = 0.6, OverrideDecimalsColor = true, DecimalsColor = "#FF123456" };
        var doc = new LayoutDocument { Name = "Formats", Components = [timer] };
        static bool Same(LayoutComponent c) => c is TimerComponent { Decimals: 3, Format: TimeDigits.Hours, SmallDecimals: true, DecimalsScale: 0.6, OverrideDecimalsColor: true, DecimalsColor: "#FF123456" };
        Check(Same(LayoutDocument.FromJson(doc.ToJson()).Components[0]), "saved and loaded (JSON)");
        Check(new TimerComponent() is { Decimals: 2, Format: TimeDigits.Automatic, SmallDecimals: false, OverrideDecimalsColor: false } &&
              LayoutDocument.CreateDefault().Components.OfType<TimerComponent>().Single().EffectiveDecimalsScale == 1, "defaults keep the existing look");

        LayoutDocument Old(string timerJson) => LayoutDocument.FromJson($$"""{"schemaVersion":2,"name":"Old","components":[{{timerJson}}]}""");
        Check(Old("""{"type":"timer","decimalsScale":0.7}""").Components[0] is TimerComponent { SmallDecimals: true, DecimalsScale: 0.7 } &&
              Old("""{"type":"timer","decimalsScale":1}""").Components[0] is TimerComponent { SmallDecimals: false } &&
              Old("""{"type":"timer"}""").Components[0] is TimerComponent { SmallDecimals: false, EffectiveDecimalsScale: 1 } &&
              Old("""{"type":"timer","decimalsScale":0.5,"smallDecimals":false}""").Components[0] is TimerComponent { SmallDecimals: false },
            "layouts saved before the decimals toggle keep their look");
        Check(Old("""{"type":"timer","decimals":9,"format":"hours"}""").Components[0] is TimerComponent { Decimals: 3, Format: TimeDigits.Hours } &&
              Throws("""{"name":"x","components":[{"type":"timer","format":"days"}]}""") && Throws("""{"name":"x","components":[{"type":"timer","decimalsColor":"blue"}]}"""),
            "out-of-range decimals are clamped; unknown formats and invalid colours are rejected");

        // Configuration backup (.lxsconfig) and restore.
        var source = new ConfigStore(Path.Combine(dir, "cfg-a"));
        source.SaveLayout(doc);
        source.LoadLayout("Default");
        string package = Path.Combine(dir, "backup.lxsconfig");
        ConfigPackage.Export(package, source);
        var target = new ConfigStore(Path.Combine(dir, "cfg-b"));
        ConfigPackage.Apply(ConfigPackage.Preview(package, target), target);
        Check(Same(target.LoadLayout("Formats").Components[0]), "kept by configuration backup and restore");

        // Community layout package (validated and installed like a downloaded one).
        string index = Path.Combine(dir, "index");
        Directory.CreateDirectory(Path.Combine(index, "p"));
        string file = Path.Combine(index, "p", "formats.layout.json");
        File.WriteAllText(file, doc.ToJson());
        var json = new JsonObject
        {
            ["lxsCommunityIndex"] = 1, ["name"] = "t",
            ["entries"] = new JsonArray(new JsonObject
            {
                ["id"] = "formats", ["type"] = "layout", ["name"] = "Formats", ["version"] = "1.0.0", ["license"] = "CC0-1.0",
                ["download"] = new JsonObject { ["url"] = "p/formats.layout.json", ["sha256"] = CommunityIndex.Sha256Hex(File.ReadAllBytes(file)), ["size"] = new FileInfo(file).Length },
            }),
        };
        File.WriteAllText(Path.Combine(index, "index.json"), json.ToJsonString());
        var src = CommunitySource.Parse(index);
        var entry = CommunityIndex.Parse(File.ReadAllBytes(Path.Combine(index, "index.json")), src).Entries.Single();
        var config = new ConfigStore(Path.Combine(dir, "cfg-c"));
        var installer = new CommunityInstaller(new VisualProfileStore(Path.Combine(dir, "visual")), new ThemeStore(Path.Combine(dir, "themes")), config, Path.Combine(dir, "cfg-c", "community-installed.json"));
        using var plan = installer.Inspect(src, entry, file);
        var record = installer.Install(plan, update: false);
        Check(Same(config.LoadLayout(record.LocalId).Components[0]), "kept by community layout packages");
    }

    private static bool Throws(string json)
    {
        try { LayoutDocument.FromJson(json); return false; } catch (LayoutFormatException) { return true; }
    }

    private static string Lsl(string timerSettings) => $"""
        <?xml version="1.0" encoding="UTF-8"?>
        <Layout version="1.6.1"><Mode>Vertical</Mode><VerticalWidth>300</VerticalWidth><VerticalHeight>-1</VerticalHeight><Settings />
          <Components><Component><Path>LiveSplit.Timer.dll</Path><Settings><Version>1.5</Version><TimerHeight>69</TimerHeight>{timerSettings}<FutureTimerSetting>x</FutureTimerSetting></Settings></Component></Components>
        </Layout>
        """;

    private static void LiveSplit(string dir)
    {
        (TimerComponent Timer, ImportReport Report, string Xml) Import(string settings)
        {
            string file = Path.Combine(dir, "t.lsl");
            File.WriteAllText(file, Lsl(settings));
            var (doc, report) = LslFile.Import(file, Path.Combine(dir, "assets"));
            return ((TimerComponent)doc.Components[0], report, LslFile.Export(doc).Xml);
        }
        var cases = new (string Settings, TimeDigits Digits, int Decimals, bool Small, bool Warn)[]
        {
            ("<TimerFormat>1.23</TimerFormat><DecimalsSize>35</DecimalsSize>", TimeDigits.Automatic, 2, true, false),
            ("<TimerFormat>1</TimerFormat><DecimalsSize>50</DecimalsSize>", TimeDigits.Automatic, 0, false, false),
            ("<TimerFormat>0:01.2</TimerFormat>", TimeDigits.Minutes, 1, true, false),
            ("<TimerFormat>0:00:01.234</TimerFormat>", TimeDigits.Hours, 3, true, false),
            ("<TimerFormat>00:01.23</TimerFormat>", TimeDigits.Minutes, 2, true, true),
            ("<TimerFormat>00:00:01</TimerFormat>", TimeDigits.Hours, 0, true, true),
            ("<TimerFormat>01.23</TimerFormat>", TimeDigits.Automatic, 2, true, true),
            ("<DigitsFormat>0:01</DigitsFormat><Accuracy>.234</Accuracy>", TimeDigits.Minutes, 3, true, false),
            ("<DigitsFormat>0:00:01</DigitsFormat><Accuracy>Tenths</Accuracy>", TimeDigits.Hours, 1, true, false),
        };
        foreach (var (settings, digits, decimals, small, warn) in cases)
        {
            var (t, report, xml) = Import(settings);
            Check(t.Format == digits && t.Decimals == decimals && t.SmallDecimals == small && report.Warnings.Any(w => w.Contains("leading zero")) == warn,
                $"import {settings}: {t.Format}/{t.Decimals}/{t.SmallDecimals} warn={report.Warnings.Any(w => w.Contains("leading zero"))}");
            var diff = LayoutTests.XmlDifferences(XElement.Parse(Lsl(settings)), XElement.Parse(xml[xml.IndexOf('<', 1)..]));
            Check(diff.Count == 0 && xml.Contains("<FutureTimerSetting>x</FutureTimerSetting>"), $"unchanged export of {settings} is identical ({string.Join("; ", diff)})");
        }

        // Edited values export as LiveSplit equivalents and import back.
        var native = new LayoutDocument
        {
            Components =
            [
                new TimerComponent { Format = TimeDigits.Minutes, Decimals = 3, SmallDecimals = true, DecimalsScale = 0.6 },
                new TimerComponent { Format = TimeDigits.Hours, Decimals = 0, SmallDecimals = false },
                new TimerComponent { Format = TimeDigits.Automatic, Decimals = 1, SmallDecimals = true, DecimalsScale = 0.8, OverrideDecimalsColor = true },
            ],
        };
        var (exported, limits) = LslFile.Export(native);
        Check(exported.Contains("<TimerFormat>0:01.234</TimerFormat>") && exported.Contains("<TimerFormat>0:00:01</TimerFormat>") && exported.Contains("<TimerFormat>1.2</TimerFormat>") &&
              exported.Contains("<DecimalsSize>30</DecimalsSize>") && exported.Contains("<DecimalsSize>50</DecimalsSize>") && exported.Contains("<DecimalsSize>40</DecimalsSize>") &&
              limits.Any(l => l.Contains("decimals colour")), "export: TimerFormat = digits + accuracy, DecimalsSize, the decimals colour limitation");
        string back = Path.Combine(dir, "native.lsl");
        File.WriteAllText(back, exported);
        var timers = LslFile.Import(back, Path.Combine(dir, "assets")).Layout.Components.OfType<TimerComponent>().ToList();
        Check(timers[0] is { Format: TimeDigits.Minutes, Decimals: 3, SmallDecimals: true } && Math.Abs(timers[0].DecimalsScale - 0.6) < 1e-9 &&
              timers[1] is { Format: TimeDigits.Hours, Decimals: 0, SmallDecimals: false } && timers[2] is { Format: TimeDigits.Automatic, Decimals: 1, SmallDecimals: true },
            "exported timer formats import back");

        string file = Path.Combine(dir, "edit.lsl");
        File.WriteAllText(file, Lsl("<TimerFormat>1.23</TimerFormat><DecimalsSize>35</DecimalsSize>"));
        var (edited, _) = LslFile.Import(file, Path.Combine(dir, "assets"));
        ((TimerComponent)edited.Components[0]).Format = TimeDigits.Hours;
        string editedXml = LslFile.Export(edited).Xml;
        var editedDiff = LayoutTests.XmlDifferences(XElement.Parse(Lsl("<TimerFormat>1.23</TimerFormat><DecimalsSize>35</DecimalsSize>")), XElement.Parse(editedXml[editedXml.IndexOf('<', 1)..]));
        Check(editedDiff.Count == 1 && editedDiff[0].Contains("TimerFormat: '1.23' → '0:00:01.23'"), $"editing the format changes only TimerFormat ({string.Join("; ", editedDiff)})");
    }

    private sealed class Source(TimerEngine engine, LayoutDocument active) : IDisplaySource
    {
        public TimerDisplayState State() => engine.Snapshot();
        public double NowMs => engine.Clock.Now.TotalMilliseconds;
        public LayoutDocument? Layout(string spec) => spec == "active" ? active : null;
        public AutosplitterInfo? Autosplitter => null;
        public IReadOnlySet<int>? ToggledSections => null;
    }

    private static (TimerEngine Engine, LayoutDocument Layout) Setup()
    {
        var clock = new ManualTimerClock();
        var engine = new TimerEngine(Run.Create("G", "C", "A"), clock);
        var layout = new LayoutDocument
        {
            Components =
            [
                new TimerComponent { Decimals = 3, Format = TimeDigits.Hours, SmallDecimals = true, DecimalsScale = 0.5, OverrideDecimalsColor = true, DecimalsColor = "#FF00FF00" },
                new TimerComponent { Decimals = 2, Format = TimeDigits.Minutes },
            ],
        };
        engine.Execute(TimerCommand.Start);
        clock.Advance(TimeSpan.FromMilliseconds(15234));
        return (engine, layout);
    }

    private static void Web(string dir)
    {
        var (engine, layout) = Setup();
        var snap = DisplaySnapshot.Build(new WebDisplay { Name = "W", Layout = "active" }, new Source(engine, layout), layout, null, _ => null);
        var a = snap["layout"]!["components"]![0]!["rows"]![0]!["cells"]![0]!;
        var b = snap["layout"]!["components"]![1]!["rows"]![0]!["cells"]![0]!;
        Check((string?)a["t"] == "0:00:15.234" && (string?)a["fm"] == "h" && (int?)a["d"] == 3 && (double?)a["ds"] == 0.5 && (string?)a["dc"] == "#00ff00",
            $"web snapshot: format, decimals, smaller decimals and colour ({a.ToJsonString()})");
        Check((string?)b["t"] == "0:15.23" && (string?)b["fm"] == "m" && b["ds"] is null && b["dc"] is null, "web snapshot: defaults add no fields");
    }

    private static async Task Browser(string dir)
    {
        if (BrowserShot.FindBrowser() is null) { Console.WriteLine("SKIP: timer-format browser parity (no Chromium-based browser installed)"); return; }
        var (engine, layout) = Setup();
        var settings = new WebServerSettings { Port = WebTransparencyTests.FreePortPair() };
        var display = new WebDisplay { Name = "Formats", Layout = "active", Fps = 30 };
        settings.Displays.Add(display);
        var server = new DisplayServer(new Source(engine, layout), () => settings, new ThemeStore(Path.Combine(dir, "themes")));
        server.Start();
        try
        {
            await using var b = await BrowserShot.Open(400, 200);
            await b.Navigate(server.DisplayUrl(display));
            await Task.Delay(1200);

            // The browser formatter must equal the desktop one for every combination.
            var values = Values.Concat(Enumerable.Range(0, 600).Select(i => i * 6173.0 + (i % 3) * 0.5)).ToList();
            var expected = new StringBuilder();
            foreach (double v in values)
                foreach (var g in AllDigits)
                    for (int d = 0; d <= 3; d++)
                        expected.Append(TimeFormat.Timer(v, d, g)).Append('|');
            string js = $$"""
                (() => { const vs = {{new JsonArray([.. values.Select(v => (JsonNode)v)]).ToJsonString()}}; let out = "";
                  for (const v of vs) for (const g of ["", "m", "h"]) for (let d = 0; d <= 3; d++) out += window.lxsFormat(v, d, g) + "|";
                  return out; })()
                """;
            string actual = (string)(await b.Evaluate(js))!;
            int at = 0;
            while (at < Math.Min(actual.Length, expected.Length) && actual[at] == expected[at]) at++;
            Check(actual == expected.ToString(), $"browser and desktop format identically ({values.Count * 12} cases; first difference near '{expected.ToString().Substring(Math.Max(0, at - 30), Math.Min(60, expected.Length - Math.Max(0, at - 30)))}')");

            string Timers() => "[...document.querySelectorAll('.lxs-cell.timer')].map(e => e.textContent + '/' + e.children.length + '/' + (e.lastChild && e.lastChild.style ? e.lastChild.style.color : '')).join(' ')";
            string before = (string)(await b.Evaluate(Timers()))!;
            Check(System.Text.RegularExpressions.Regex.IsMatch(before, @"^0:00:1\d\.\d{3}/2/rgb\(0, 255, 0\) 0:1\d\.\d\d/0/$"),
                $"browser: hours format with 3 decimals split in their own colour, minutes format with 2 ({before})");

            display.Fps = 1; // Seconds only, for this display
            server.NotifyChanged();
            await Task.Delay(1500);
            string seconds = (string)(await b.Evaluate(Timers()))!;
            Check(!seconds.Split(' ').Any(t => t.Split('/')[0].Contains('.')) && seconds.StartsWith("0:00:1") && ((TimerComponent)layout.Components[0]).Decimals == 3,
                $"Seconds only hides decimals on this display without changing the layout ({seconds})");
        }
        finally { server.Dispose(); }
    }
}
