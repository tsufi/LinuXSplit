using System.IO.Compression;
using LinuxSplit.Configuration;
using LinuxSplit.Layout;
using LinuxSplit.Timing;

/// <summary>Phase 3 self-tests for the renderer-independent layout library and configuration storage.</summary>
internal static class LayoutTests
{
    private static readonly List<string> Failures = [];

    private static void Check(bool condition, string message)
    {
        if (!condition) Failures.Add(message);
    }

    internal static int SelfTest()
    {
        Failures.Clear();
        string root = Path.Combine(Path.GetTempPath(), $"linuxsplit-layout-test-{Environment.ProcessId}");
        try
        {
            Documents();
            Formatting();
            SplitWindow();
            Evaluation();
            Store(Path.Combine(root, "a"));
            Packages(Path.Combine(root, "b"), Path.Combine(root, "c"));
            Splits(Path.Combine(root, "d"));
            LiveSplitLayouts(Path.Combine(root, "e"));
            Database(Path.Combine(root, "f"));
            SubsplitsAndComponents(Path.Combine(root, "g"));
            ResponsiveSplits();
        }
        catch (Exception ex)
        {
            Failures.Add($"unexpected {ex}");
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
        if (Failures.Count > 0)
        {
            foreach (var f in Failures) Console.Error.WriteLine($"FAIL: layout: {f}");
            return 3;
        }
        Console.WriteLine("PASS: LiveSplit .lss (1.7.0 + legacy, PB/golds/history/comparisons/icons/metadata/ASL settings, 100 ns precision, " +
            "Unicode, unknown elements kept, DTD/malformed/invalid rejected, streamed writer identical to the document writer).");
        Console.WriteLine("PASS: LiveSplit .lsl import (components, colours, gradients, fonts, background image, unsupported placeholders, " +
            "missing assets, report) and export round trip.");
        Console.WriteLine("PASS: autosplitter database (parse, search, https-only downloads, safe names, size limits, atomic install, " +
            "dependencies resolved, approval by content hash, update/rollback, offline cache).");
        Console.WriteLine("PASS: subsplits (LiveSplit notation, sections, expansion on split/undo/skip/reset, options, toggles, data untouched), " +
            "comparison time, manual game time parsing, .lsl Subsplits/ComparisonTime/ManualGameTime import and export.");
        Console.WriteLine("PASS: responsive split lists (rows fit the height, current split kept visible, no overflow, spare space when all fit, " +
            "subsplit headings counted, fixed count and imported layouts unaffected, auto-fill shortcut identical to full evaluation).");
        Console.WriteLine("PASS: layouts (versioned JSON, validation, formatting, split window, evaluation incl. colours and live " +
            "extrapolation), profiles, rule switching, backups/restore, config export/import (preview, path and size checks).");
        return 0;
    }

    private static void Documents()
    {
        var doc = LayoutDocument.CreateDefault();
        doc.Components.Add(new TextComponent { Left = "Hi", Right = "there" });
        doc.Components[0].Background = new Background { Kind = BackgroundKind.VerticalGradient, Color1 = "#112233", Color2 = "#FF000000" };
        var back = LayoutDocument.FromJson(doc.ToJson());
        Check(back.Components.Select(c => c.GetType()).SequenceEqual(doc.Components.Select(c => c.GetType())) &&
            back.Components[^1] is TextComponent { Right: "there" } && back.Components[0].Background?.Kind == BackgroundKind.VerticalGradient,
            "layout JSON round trip keeps component types and settings");
        Check(doc.ToJson().Contains("\"type\": \"splits\"") && doc.ToJson().Contains("\"schemaVersion\": 4"), "type discriminator and schema version");
        Check(Throws(() => LayoutDocument.FromJson("{\"schemaVersion\":99,\"name\":\"x\"}")), "newer schema is rejected");
        Check(Throws(() => LayoutDocument.FromJson("{\"name\":\"x\",\"style\":{\"textColor\":\"red\"}}")), "invalid colour is rejected");
        Check(Throws(() => LayoutDocument.FromJson("{\"name\":\"x\",\"components\":[{\"type\":\"evil\"}]}")), "unknown component type is rejected");
        Check(LayoutColor.TryParse("#abc", out var c) && c == new LayoutColor(255, 0xAA, 0xBB, 0xCC), "#RGB colours");
    }

    private static void Formatting()
    {
        Check(TimeFormat.Timer(12345) == "12.34" && TimeFormat.Timer(83450) == "1:23.45" && TimeFormat.Timer(3723450) == "1:02:03.45" &&
            TimeFormat.Timer(999, 0) == "0" && TimeFormat.Timer(null) == "-", "timer format");
        Check(TimeFormat.Delta(-5300) == "−5.3" && TimeFormat.Delta(65000) == "+1:05.0" && TimeFormat.Delta(0) == "+0.0", "delta format");
    }

    private static void SplitWindow()
    {
        string W(int count, int current, int visible = 10) =>
            string.Join(",", LayoutEvaluator.SplitWindow(count, current, visible, 1, alwaysShowLast: true));
        Check(W(20, 0) == "0,1,2,3,4,5,6,7,8,19", $"window at start ({W(20, 0)})");
        Check(W(20, 15) == "8,9,10,11,12,13,14,15,16,19", $"window follows current with one upcoming ({W(20, 15)})");
        Check(W(20, 19) == "10,11,12,13,14,15,16,17,18,19", $"window at the end ({W(20, 19)})");
        Check(W(5, -1) == "0,1,2,3,4", "short run shows everything");
        Check(W(20, 5, 1) == "5" && W(20, -1, 1) == "0" && W(20, 19, 1) == "19" && W(20, 5, 2) == "5,19" && W(20, 18, 2) == "18,19",
            $"single-row (and two-row) windows show the current split, not the last ({W(20, 5, 1)}, {W(20, 5, 2)})");
    }

    private static void Evaluation()
    {
        var clock = new ManualTimerClock();
        var engine = new TimerEngine(Run.Create("Game", "Any%", "A", "B", "C"), clock) { ManualRepeatGuard = TimeSpan.Zero };
        void Attempt(params int[] seconds)
        {
            engine.Execute(TimerCommand.Start);
            foreach (int s in seconds) { clock.Advance(TimeSpan.FromSeconds(s)); engine.Execute(TimerCommand.Split); }
        }
        Attempt(10, 10, 10);
        engine.Execute(TimerCommand.Reset);
        Attempt(8, 15);                                         // A: gold and ahead, B: behind
        clock.Advance(TimeSpan.FromSeconds(1));
        var state = engine.Snapshot();
        var layout = LayoutDocument.CreateDefault();
        var eval = LayoutEvaluator.Evaluate(layout, state, state.Basis.MonotonicMs, new AutosplitterInfo("RE9112", true, "re9", 42, "Pre-1.2.0.0", null));
        var style = layout.Style;
        var splits = eval.Single(e => e.Component is SplitsComponent).Rows;
        Check(splits[0].Cells[1] is { Text: "−2.0" } a && a.Color == LayoutColor.Parse(style.GoldColor, default), $"gold delta ({splits[0].Cells[1]})");
        Check(splits[1].Cells[1] is { Text: "+3.0" } b && b.Color == LayoutColor.Parse(style.BehindColor, default), $"behind delta ({splits[1].Cells[1]})");
        Check(splits[2].Highlight is not null && splits[2].Cells[^1].Text == "30", "current split highlighted with its comparison time");
        var timer = eval.Single(e => e.Component is TimerComponent).Rows[0].Cells[^1];
        Check(timer.Text == "24.00" && timer.Role == CellRole.Timer && timer.Color == LayoutColor.Parse(style.AheadColor, default),
            $"timer text/colour ({timer})");
        var later = LayoutEvaluator.Evaluate(layout, state, state.Basis.MonotonicMs + 1500);
        Check(later.Single(e => e.Component is TimerComponent).Rows[0].Cells[^1].Text == "25.50", "timer extrapolates from the timing basis");
        var prev = eval.Single(e => e.Component is PreviousSegmentComponent).Rows[0].Cells[1];
        Check(prev.Text == "+5.0", $"previous segment = time lost in the last segment ({prev.Text})");
        // LiveSplit's Sum of Best component counts the current run (useCurrentRun: true): the 8 s first segment of this
        // attempt is already included (8 + 10 + 10).
        var sob = eval.Single(e => e.Component is SumOfBestComponent).Rows[0].Cells[1].Text;
        Check(sob == "28.00", $"sum of best includes the current run's segments, as LiveSplit's component does ({sob})");
        Check(eval.Single(e => e.Component is AutosplitterStatusComponent).Rows[0].Cells[1].Text.Contains("re9 (42)"), "autosplitter status");
        Check(eval.Single(e => e.Component is TitleComponent).Rows[0].Cells[0].Text == "Game - Any%", "title");

        engine.Execute(TimerCommand.SetTimingMethod, method: TimingMethod.GameTime);
        var gt = LayoutEvaluator.Evaluate(layout, engine.Snapshot(), clock.Now.TotalMilliseconds);
        Check(gt.Single(e => e.Component is TimerComponent).Rows[0].Cells[^1].Text == "-", "uninitialised game time shows '-'");
    }

    private static void Store(string root)
    {
        var store = new ConfigStore(root);
        var doc = store.LoadLayout("Default");
        Check(store.ListLayouts().SequenceEqual(["Default"]) && doc.Components.Count > 0, "missing Default layout is created");
        doc.Width = 400;
        store.SaveLayout(doc);
        Check(store.ListBackups("Default").Count == 1 && store.LoadLayout("Default").Width == 400, "saving over a layout backs it up");
        var restored = store.RestoreBackup(store.ListBackups("Default")[0]);
        Check(restored.Width == 300 && store.LoadLayout("Default").Width == 300 && store.ListBackups("Default").Count == 2, "restore (current version backed up first)");
        for (int i = 0; i < ConfigStore.MaxBackupsPerLayout + 5; i++) store.Backup("Default");
        Check(store.ListBackups("Default").Count == ConfigStore.MaxBackupsPerLayout, "backups are pruned");
        Check(Throws(() => store.SaveLayout(new LayoutDocument { Name = "../evil" })) && !ConfigStore.IsValidName("a/b") && ConfigStore.IsValidName("RE9 (Any%)") &&
            !ConfigStore.IsValidName("..") && !ConfigStore.IsValidName("a@b"),
            "layout names cannot escape the layouts directory");
        var other = LayoutDocument.CreateDefault();
        other.Name = "Big";
        store.SaveLayout(other);
        store.DeleteLayout("Big");
        Check(!store.ListLayouts().Contains("Big") && store.ListBackups("Big").Count == 1, "delete keeps a backup");

        var settings = new AppSettings
        {
            ActiveLayout = "Default",
            LayoutRules = [new() { Game = "RE9", Layout = "RE9" }, new() { Game = "RE9", Category = "NG+", Layout = "RE9 NG+" }],
        };
        Check(LayoutSelector.Select(settings, "re9", "Any%") == "RE9" && LayoutSelector.Select(settings, "RE9", "ng+") == "RE9 NG+" &&
            LayoutSelector.Select(settings, "Other", "") == "Default", "automatic layout switching: exact, game-only, default");
        settings.AutoSwitchLayouts = false;
        Check(LayoutSelector.Select(settings, "RE9", "NG+") == "Default", "manual override");
        store.SaveSettings(settings);
        Check(store.LoadSettings().LayoutRules.Count == 2, "settings round trip");

        var run = Run.Create("G", "C", "A", "B");
        run.AttemptCount = 3;
        run.Segments[0].PersonalBestSplitTime = new TimePair(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(8));
        run.Segments[1].BestSegmentTime = new TimePair(TimeSpan.FromSeconds(5), null);
        run.Segments[1].SegmentHistory[2] = new TimePair(TimeSpan.FromSeconds(6), null);
        run.AttemptHistory.Add(new Attempt(2, new TimePair(TimeSpan.FromSeconds(16), null), DateTimeOffset.UnixEpoch, null, TimeSpan.Zero));
        store.SaveRun(run);
        var loaded = store.LoadRun();
        Check(loaded is { GameName: "G", AttemptCount: 3 } && loaded.Segments.Count == 2 &&
            loaded.Segments[0].PersonalBestSplitTime == run.Segments[0].PersonalBestSplitTime &&
            loaded.Segments[1].BestSegmentTime.RealTime == TimeSpan.FromSeconds(5) && loaded.Segments[1].SegmentHistory[2].RealTime == TimeSpan.FromSeconds(6) &&
            loaded.AttemptHistory.Single().Time.RealTime == TimeSpan.FromSeconds(16), "run data (PB, golds, histories) round trip");
        File.WriteAllText(store.RunPath, "{broken");
        Check(store.LoadRun() is null, "a corrupt run file falls back instead of crashing");
    }

    private static void Packages(string sourceRoot, string targetRoot)
    {
        var source = new ConfigStore(sourceRoot);
        var s = new AppSettings { AutosplitterPath = "/home/me/secret/RE9.asl", Fps = 15 };
        source.SaveSettings(s);
        var layout = LayoutDocument.CreateDefault();
        layout.Name = "Stream";
        layout.Style.Background = new Background { Kind = BackgroundKind.Image, ImagePath = "/home/me/bg.png" };
        source.SaveLayout(layout);
        source.LoadLayout("Default");
        string package = Path.Combine(sourceRoot, "export.lxsconfig");
        ConfigPackage.Export(package, source);

        var target = new ConfigStore(targetRoot);
        var existing = LayoutDocument.CreateDefault();
        existing.Width = 500;
        target.SaveLayout(existing);
        target.SaveSettings(new AppSettings { AutosplitterPath = "/mine.asl" });
        var preview = ConfigPackage.Preview(package, target);
        Check(preview.LayoutsAdded.SequenceEqual(["Stream"]) && preview.LayoutsChanged.SequenceEqual(["Default"]) && preview.SettingsChanges.Contains("fps"),
            $"import preview ({preview.Describe()})");
        Check(preview.Settings!.AutosplitterPath == "" && preview.Layouts["Stream"].Style.Background.ImagePath == "", "machine-specific paths are not exported");
        ConfigPackage.Apply(preview, target);
        Check(target.LoadLayout("Default").Width == 300 && target.ListBackups("Default").Count == 1 && target.LoadSettings() is { Fps: 15, AutosplitterPath: "/mine.asl" },
            "apply replaces layouts (with backup) and keeps local machine paths");

        string Bad(string entry, string content = "{}")
        {
            string path = Path.Combine(targetRoot, Guid.NewGuid().ToString("N") + ".lxsconfig");
            using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
            using (var w = new StreamWriter(zip.CreateEntry("manifest.json").Open())) w.Write("{\"format\":\"linuxsplit-config\",\"version\":1}");
            using (var w = new StreamWriter(zip.CreateEntry(entry).Open())) w.Write(content);
            return path;
        }
        Check(Throws(() => ConfigPackage.Preview(Bad("../evil.json"), target)), "path traversal entry is rejected");
        Check(Throws(() => ConfigPackage.Preview(Bad("layouts/../../x.layout.json"), target)), "traversal inside layouts/ is rejected");
        Check(Throws(() => ConfigPackage.Preview(Bad("layouts/big.layout.json", new string(' ', (int)ConfigPackage.MaxEntryBytes + 10)), target)),
            "oversized entry is rejected");
        Check(Throws(() => ConfigPackage.Preview(Bad("layouts/x.layout.json", "{\"name\":\"x\",\"width\":-5}"), target)), "invalid layout is rejected before changes");
        Check(target.ListLayouts().SequenceEqual(["Default", "Stream"]), "rejected imports change nothing");
    }

    private const string Lss17 = """
        <?xml version="1.0" encoding="UTF-8"?>
        <Run version="1.7.0">
          <GameIcon><![CDATA[AAEAAAD/////iconbytes]]></GameIcon>
          <GameName>Résident Évil ☆ &amp; &lt;Requiem&gt;</GameName>
          <CategoryName>Any% (日本語)</CategoryName>
          <LayoutPath>C:\layouts\re9.lsl</LayoutPath>
          <Metadata>
            <Run id="" />
            <Platform usesEmulator="False">
            </Platform>
            <Region>
            </Region>
            <Variables />
          </Metadata>
          <Offset>-00:00:01.5000000</Offset>
          <AttemptCount>7</AttemptCount>
          <AttemptHistory>
            <Attempt id="1" started="03/25/2026 20:13:02" isStartedSynced="True" ended="03/25/2026 20:16:13" isEndedSynced="False" />
            <Attempt id="2" started="03/27/2026 21:39:24" isStartedSynced="True" ended="03/27/2026 21:58:09" isEndedSynced="True">
              <RealTime>00:00:52.0685568</RealTime>
              <GameTime>00:00:34.7622499</GameTime>
              <PauseTime>00:00:03.1000001</PauseTime>
            </Attempt>
          </AttemptHistory>
          <Segments>
            <Segment>
              <Name>Hôtel "Wrenwood"</Name>
              <Icon><![CDATA[segmenticon]]></Icon>
              <SplitTimes>
                <SplitTime name="Personal Best">
                  <RealTime>00:00:52.0685568</RealTime>
                  <GameTime>00:00:34.7622499</GameTime>
                </SplitTime>
                <SplitTime name="My Goal" />
              </SplitTimes>
              <BestSegmentTime>
                <RealTime>00:00:13.1085110</RealTime>
              </BestSegmentTime>
              <SegmentHistory>
                <Time id="1">
                  <RealTime>00:00:52.0463145</RealTime>
                </Time>
                <Time id="-3">
                  <GameTime>1.00:00:00.0000001</GameTime>
                </Time>
              </SegmentHistory>
            </Segment>
            <Segment>
              <Name>End</Name>
              <Icon />
              <SplitTimes>
                <SplitTime name="Personal Best" />
                <SplitTime name="My Goal">
                  <RealTime>00:05:00</RealTime>
                </SplitTime>
              </SplitTimes>
              <BestSegmentTime />
              <SegmentHistory />
            </Segment>
          </Segments>
          <AutoSplitterSettings>
            <Version>1.5</Version>
            <ScriptPath>C:\LiveSplit\Components\RE9112.asl</ScriptPath>
            <Start>True</Start>
            <Reset>False</Reset>
            <Split>True</Split>
            <CustomSettings>
              <Setting id="Main" type="bool">True</Setting>
              <Setting id="NoIntro" type="bool">False</Setting>
            </CustomSettings>
          </AutoSplitterSettings>
          <FutureThing a="1">kept</FutureThing>
        </Run>
        """;

    private static void Splits(string dir)
    {
        Directory.CreateDirectory(dir);
        string file = Path.Combine(dir, "a.lss");
        File.WriteAllText(file, Lss17);
        var (run, report) = LssFile.Load(file);
        var a = run.Segments[0];
        Check(run.GameName == "Résident Évil ☆ & <Requiem>" && run.CategoryName == "Any% (日本語)" && a.Name == "Hôtel \"Wrenwood\"",
            "Unicode and special characters");
        Check(run.Offset == TimeSpan.FromSeconds(-1.5) && run.AttemptCount == 7 && run.AttemptHistory.Count == 2, "offset and attempts");
        Check(a.PersonalBestSplitTime.RealTime!.Value.Ticks == TimeSpan.Parse("00:00:52.0685568").Ticks && a.BestSegmentTime.GameTime is null,
            "PB/gold with 100 ns precision; missing values stay missing");
        Check(run.AttemptHistory[1] is { Index: 2, EndedSynced: true } h && h.PauseTime == TimeSpan.Parse("00:00:03.1000001") &&
            h.Started == new DateTimeOffset(2026, 3, 27, 21, 39, 24, TimeSpan.Zero) && !run.AttemptHistory[0].EndedSynced, "attempt details");
        Check(a.SegmentHistory[-3].GameTime == TimeSpan.Parse("1.00:00:00.0000001") && run.CustomComparisons.SequenceEqual(["My Goal"]) &&
            run.Segments[1].Comparisons["My Goal"].RealTime == TimeSpan.FromMinutes(5), "segment history (negative ids, days) and custom comparisons");
        Check(run.GameIcon == "AAEAAAD/////iconbytes" && a.Icon == "segmenticon" && run.Segments[1].Icon is null, "icons preserved verbatim");
        Check(LssFile.AutosplitterSettings(run) is { Start: true, Reset: false } asl && asl.Settings["Main"] && !asl.Settings["NoIntro"] &&
            asl.ScriptPath.EndsWith("RE9112.asl"), "autosplitter settings");
        Check(report.Warnings.Any(w => w.Contains("FutureThing")) && report.Notes.Any(n => n.Contains("icon")), $"report ({report.Describe()})");

        string saved = Path.Combine(dir, "b.lss");
        LssFile.Save(run, saved);
        var (again, _) = LssFile.Load(saved);
        Check(LssFile.Fingerprint(run) == LssFile.Fingerprint(again), "round trip keeps everything");
        string text = File.ReadAllText(saved);
        Check(text.Contains("<RealTime>00:00:52.0685568</RealTime>") && text.Contains("started=\"03/27/2026 21:39:24\"") &&
            text.Contains("<FutureThing a=\"1\">kept</FutureThing>") && text.Contains("<Run version=\"1.7.0\">"), "LiveSplit 1.7.0 text format");

        LssFile.SetAutosplitterSettings(again, "/x/RE9112.asl", new Dictionary<string, bool> { ["NoIntro"] = true, ["New"] = false });
        Check(LssFile.AutosplitterSettings(again) is { } asl2 && asl2.Settings["NoIntro"] && asl2.Settings.ContainsKey("New") && asl2.Settings["Main"],
            "autosplitter settings can be updated in place");

        File.WriteAllText(file, """
            <?xml version="1.0"?>
            <Run version="1.4">
              <GameName>Old</GameName>
              <RunHistory><Time id="1">00:10:00</Time></RunHistory>
              <Segments>
                <Segment><Name>A</Name><PersonalBestSplitTime>00:01:00.5</PersonalBestSplitTime><BestSegmentTime>00:00:59</BestSegmentTime></Segment>
              </Segments>
            </Run>
            """);
        var (old, oldReport) = LssFile.Load(file);
        Check(old.Segments[0].PersonalBestSplitTime.RealTime == TimeSpan.FromSeconds(60.5) && old.Segments[0].BestSegmentTime.RealTime == TimeSpan.FromSeconds(59) &&
            old.AttemptHistory.Single().Time.RealTime == TimeSpan.FromMinutes(10) && oldReport.Warnings.Any(w => w.Contains("Old file version")), "legacy file version");
        LssWriterTests.Run([run, again, old], Check);

        string secret = Path.Combine(dir, "secret.txt");
        File.WriteAllText(secret, "TOP");
        foreach (var (bad, what) in new[]
        {
            ($"<?xml version=\"1.0\"?><!DOCTYPE Run [<!ENTITY x SYSTEM \"file://{secret}\">]><Run><GameName>&x;</GameName></Run>", "external entity"),
            ("<Run><GameName>unclosed</Run>", "malformed XML"),
            ("<Layout />", "wrong root"),
            ("<Run><Segments><Segment><Name>A</Name><BestSegmentTime><RealTime>soon</RealTime></BestSegmentTime></Segment></Segments></Run>", "invalid time"),
        })
        {
            File.WriteAllText(file, bad);
            Check(Throws(() => LssFile.Load(file)), $".lss {what} is rejected");
        }
    }

    /// <summary>Paths of elements whose text or children differ (order-sensitive), for round-trip checks.</summary>
    internal static List<string> XmlDifferences(System.Xml.Linq.XElement a, System.Xml.Linq.XElement b, string path = "")
    {
        var result = new List<string>();
        string here = path + "/" + a.Name.LocalName;
        if (a.Name != b.Name) { result.Add($"{here}: element {b.Name} instead"); return result; }
        if (!a.HasElements || !b.HasElements)
        {
            if (a.HasElements != b.HasElements || a.Value.Trim() != b.Value.Trim()) result.Add($"{here}: '{Short(a.Value)}' → '{Short(b.Value)}'");
            return result;
        }
        var ea = a.Elements().ToList();
        var eb = b.Elements().ToList();
        for (int i = 0; i < Math.Max(ea.Count, eb.Count); i++)
        {
            if (i >= ea.Count) { result.Add($"{here}: added {eb[i].Name}"); continue; }
            if (i >= eb.Count) { result.Add($"{here}: removed {ea[i].Name}"); continue; }
            result.AddRange(XmlDifferences(ea[i], eb[i], here + $"[{i}]"));
        }
        return result;
    }

    private static string Short(string s) => s.Trim().Length > 40 ? s.Trim()[..40] + "…" : s.Trim();

    internal static string FontBlob(string family, float size)
    {
        var bytes = new List<byte>();
        bytes.AddRange(new byte[] { 0, 1, 0, 0, 0, 0xFF, 0xFF, 0xFF, 0xFF, 1, 0, 0, 0, 0, 0, 0, 0, 0x0C, 2, 0, 0, 0 });
        bytes.AddRange(System.Text.Encoding.UTF8.GetBytes("\u0013System.Drawing.Font\u0004\u0000\u0000\u0000\u0004Name\u0004Size"));
        bytes.AddRange(new byte[] { 0x06, 3, 0, 0, 0, (byte)family.Length });
        bytes.AddRange(System.Text.Encoding.UTF8.GetBytes(family));
        bytes.AddRange(BitConverter.GetBytes(size));
        return Convert.ToBase64String([.. bytes]);
    }

    private static void LiveSplitLayouts(string dir)
    {
        Directory.CreateDirectory(dir);
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, (byte)'I', (byte)'E', (byte)'N', (byte)'D', 0xAE, 0x42, 0x60, 0x82];
        string image = Convert.ToBase64String([.. "header"u8.ToArray(), .. png, 9, 9]);
        string Lsl(string bgType, string bgImage) => $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <Layout version="1.6.1">
              <Mode>Vertical</Mode><VerticalWidth>413</VerticalWidth><HorizontalWidth>-1</HorizontalWidth>
              <Settings>
                <TextColor>FFEEEEEE</TextColor><BackgroundColor>FF0F0F0F</BackgroundColor><BackgroundColor2>FF222222</BackgroundColor2>
                <SeparatorsColor>24FFFFFF</SeparatorsColor><PersonalBestColor>FF16A6FF</PersonalBestColor>
                <AheadGainingTimeColor>FF00CC36</AheadGainingTimeColor><BehindLosingTimeColor>FFCC1200</BehindLosingTimeColor>
                <BestSegmentColor>FFD8AF1F</BestSegmentColor><NotRunningColor>FFACACAC</NotRunningColor><PausedColor>FF7A7A7A</PausedColor>
                <TextFont><![CDATA[{FontBlob("DejaVu Sans", 12.5f)}]]></TextFont>
                <TimerFont><![CDATA[{FontBlob("Century Gothic", 43.75f)}]]></TimerFont>
                <DropShadows>True</DropShadows>
                <BackgroundType>{bgType}</BackgroundType>
                <BackgroundImage>{bgImage}</BackgroundImage>
                <ImageOpacity>0.5</ImageOpacity>
                <ImageBlur>0.45</ImageBlur>
              </Settings>
              <Components>
                <Component><Path>LiveSplit.Title.dll</Path><Settings><ShowGameName>True</ShowGameName><ShowCategoryName>False</ShowCategoryName>
                  <BackgroundColor>FF2A2A2A</BackgroundColor><BackgroundColor2>FF131313</BackgroundColor2><BackgroundGradient>Vertical</BackgroundGradient></Settings></Component>
                <Component><Path>LiveSplit.WorldRecord.dll</Path><Settings><Version>1.6</Version><GraphHeight>80</GraphHeight></Settings></Component>
                <Component><Path>LiveSplit.Splits.dll</Path><Settings><VisualSplitCount>16</VisualSplitCount><SplitPreviewCount>2</SplitPreviewCount>
                  <CurrentSplitTopColor>FF3373F4</CurrentSplitTopColor><Columns><Settings><Name>+/-</Name><Type>Delta</Type><Comparison>Best Segments</Comparison></Settings>
                  <Settings><Name>Time</Name><Type>SplitTime</Type></Settings></Columns></Settings></Component>
                <Component><Path></Path><Settings /></Component>
                <Component><Path>LiveSplit.Timer.dll</Path><Settings><TimerHeight>69</TimerHeight><TimerFormat>1.234</TimerFormat><TimingMethod>Game Time</TimingMethod></Settings></Component>
                <Component><Path>LiveSplit.Delta.dll</Path><Settings /></Component>
                <Component><Path>LiveSplit.Text.dll</Path><Settings><Text1>Seed</Text1><Text2>42 ☆</Text2></Settings></Component>
                <Component><Path>LiveSplit.ScriptableAutoSplit.dll</Path><Settings><ScriptPath>C:\x\RE9.asl</ScriptPath></Settings></Component>
              </Components>
            </Layout>
            """;
        string file = Path.Combine(dir, "a.lsl");
        File.WriteAllText(file, Lsl("Image", image));
        string assets = Path.Combine(dir, "assets");
        var (doc, report) = LslFile.Import(file, assets);
        string types = string.Join(",", doc.Components.Select(c => c.GetType().Name.Replace("Component", "")));
        Check(types == "Title,Unsupported,Splits,Separator,Timer,Delta,Text,Unsupported", $"component order and types ({types})");
        Check(doc.Width == 413 && doc.Style.TextColor == "#FFEEEEEE" && doc.Style.FontFamily == "DejaVu Sans" && doc.Style.FontSize == 12.5,
            $"layout width, colours and text font ({doc.Style.FontFamily} {doc.Style.FontSize})");
        Check(doc.Components[0] is TitleComponent { ShowCategory: false, Background.Kind: BackgroundKind.VerticalGradient }, "title settings and gradient");
        Check(doc.Components[2] is SplitsComponent { VisibleSplits: 16, UpcomingSplits: 2, ShowDelta: true, AutoFill: true } && doc.Components[3] is SeparatorComponent { Color: "#24FFFFFF" },
            "splits and separator");
        Check(doc.Components[4] is TimerComponent { Decimals: 3, Source: TimerSource.GameTime, TimerFontSize: 67.1, Height: 69, DecimalsScale: 0.7, ShowGradient: true } &&
            doc.Components[6] is TextComponent { Right: "42 ☆" }, $"timer (LiveSplit font scaling, gradient and decimals by default) and text ({(doc.Components[4] is TimerComponent tc ? $"{tc.TimerFontSize} {tc.Height} {tc.DecimalsScale}" : "")})");
        Check(doc.Components[1] is UnsupportedComponent { OriginalPath: "LiveSplit.WorldRecord.dll", ShowPlaceholder: true } g && g.OriginalSettingsXml.Contains("GraphHeight") &&
            doc.Components[7] is UnsupportedComponent { ShowPlaceholder: false }, "unsupported components are kept, the autosplitter hidden");
        Check(doc.Style.Background.ImageBlur == 0.45 && !report.Describe().Contains("blur", StringComparison.OrdinalIgnoreCase), $"background image blur is imported ({doc.Style.Background.ImageBlur})");
        Check(doc.Style.Background is { Kind: BackgroundKind.Image, ImageOpacity: 0.5 } bg && File.Exists(bg.ImagePath) && File.ReadAllBytes(bg.ImagePath).SequenceEqual(png),
            "embedded background PNG is extracted");
        string all = report.Describe();
        Check(all.Contains("WorldRecord.dll is not supported") && all.Contains("Century Gothic") && !all.Contains("DropShadows") && doc.Style.DropShadows && !all.Contains("Best Segments") &&
            doc.Components[2] is SplitsComponent { Columns: [{ Name: "+/-", Comparison: "Best Segments", UpdateWith: ColumnUpdateWith.Delta }, { Name: "Time" }] } &&
            all.Contains("autosplitter"), $"import report lists unsupported components, settings and approximations ({all})");

        File.WriteAllText(file, Lsl("Image", ""));
        var (noImage, missing) = LslFile.Import(file, assets);
        Check(noImage.Style.Background.ImagePath == "" && missing.Warnings.Any(w => w.StartsWith("Missing asset")), "missing background image is reported");

        var (xml, limits) = LslFile.Export(doc);
        File.WriteAllText(Path.Combine(dir, "b.lsl"), xml);
        var (back, _) = LslFile.Import(Path.Combine(dir, "b.lsl"), assets);
        Check(string.Join(",", back.Components.Select(c => c.GetType().Name)) == string.Join(",", doc.Components.Select(c => c.GetType().Name)) &&
            back.Components[1] is UnsupportedComponent { OriginalPath: "LiveSplit.WorldRecord.dll" } g2 && g2.OriginalSettingsXml.Contains("GraphHeight") &&
            back.Components[4] is TimerComponent { Decimals: 3, Source: TimerSource.GameTime } && limits.Any(l => l.Contains("Padding")) &&
            back.Style.Background.ImageBlur == 0.45 && xml.Split("<ImageBlur>").Length == 2,
            "export keeps components (unsupported ones verbatim) and lists its limitations");

        var state = new TimerEngine(Run.Create("G", "C", "A")).Snapshot();
        var rows = LayoutEvaluator.Evaluate(doc, state, 0);
        Check(rows.Any(r => r.Component is UnsupportedComponent && r.Rows[0].Cells[0].Text.Contains("WorldRecord.dll")) &&
            rows.Any(r => r.Component is DeltaComponent && r.Rows[0].Cells[1].Text == "-") && !rows.Any(r => r.Component is UnsupportedComponent { ShowPlaceholder: false }),
            "placeholders and delta render; hidden placeholders do not");
        Check(Throws(() => { File.WriteAllText(file, "<Run />"); LslFile.Import(file, assets); }), "a non-layout file is rejected");
    }

    private const string DatabaseXml = """
        <?xml version="1.0" encoding="UTF-8"?>
        <AutoSplitters>
          <AutoSplitter>
            <Games><Game>Resident Evil Requiem</Game><Game>RE9</Game></Games>
            <URLs>
              <URL>https://example.org/Niko/RE9.asl</URL>
              <URL>https://example.org/Niko/RE9.Settings.xml</URL>
              <URL>https://example.org/ru-mii/uhara10</URL>
            </URLs>
            <Type>Script</Type><Description>Autostart by Nikoheart</Description><Website>https://example.org/re9</Website>
          </AutoSplitter>
          <AutoSplitter><Games><Game>Resident Evil 2</Game></Games><URLs><URL>https://example.org/re2.wasm</URL></URLs>
            <Type>Script</Type><ScriptType>AutoSplittingRuntime</ScriptType><Description>wasm</Description></AutoSplitter>
          <AutoSplitter><Games><Game>Old Game</Game></Games><URLs><URL>https://example.org/Old.dll</URL></URLs><Type>Component</Type><Description>dll</Description></AutoSplitter>
          <AutoSplitter><Games><Game>Evil Game</Game></Games><URLs><URL>https://example.org/a/%2E%2E%2F%2E%2E%2Fevil.asl</URL></URLs><Type>Script</Type><Description>x</Description></AutoSplitter>
          <AutoSplitter><Games><Game>Plain Game</Game></Games><URLs><URL>http://example.org/plain.asl</URL></URLs><Type>Script</Type><Description>x</Description></AutoSplitter>
        </AutoSplitters>
        """;

    private static void Database(string dir)
    {
        Directory.CreateDirectory(dir);
        var files = new Dictionary<string, byte[]>
        {
            ["https://example.org/Niko/RE9.asl"] = "state(\"re9\") {} startup { File.ReadAllBytes(\"Components/uhara10\"); vars.x = \"Components/RE9.Settings.xml\"; }"u8.ToArray(),
            ["https://example.org/Niko/RE9.Settings.xml"] = "<Settings />"u8.ToArray(),
            ["https://example.org/ru-mii/uhara10"] = [1, 2, 3],
            [AutosplitterDatabase.OfficialUrl] = System.Text.Encoding.UTF8.GetBytes(DatabaseXml),
        };
        bool online = true;
        int downloads = 0;
        byte[] Fake(Uri uri, long max)
        {
            downloads++;
            if (!online) throw new HttpRequestException("offline");
            return files.TryGetValue(uri.ToString(), out var data) ? data : throw new HttpRequestException("404 " + uri);
        }
        var store = new AutosplitterStore(Path.Combine(dir, "data"), Path.Combine(dir, "cache"), Fake);
        var (entries, fromCache, _, error) = store.LoadDatabase(refresh: true);
        Check(entries.Count == 5 && !fromCache && error is null && File.Exists(store.DatabaseCachePath), "database download and cache");
        var re9 = AutosplitterDatabase.Search(entries, "resident evil requiem").First();
        Check(re9.IsAsl && re9.Source == "example.org/Niko" && re9.Urls.Count == 3 && AutosplitterDatabase.Search(entries, "re-9").Contains(re9) &&
            AutosplitterDatabase.Search(entries, "resident evil")[0].Games[0] == "Resident Evil 2", "search by game name (punctuation/case-insensitive, exact first)");
        Check(!entries[1].IsAsl && entries[1].IsWasm && entries[1].IsInstallable && entries[1].Support == "WebAssembly autosplitter" &&
              !entries[2].IsInstallable && entries[2].Support.Contains("never loads DLLs"), "WASM entries are installable; DLL entries are listed but not installable");

        var installed = store.Install(re9);
        string script = store.ScriptPath(installed)!;
        Check(File.Exists(script) && File.Exists(Path.Combine(Path.GetDirectoryName(script)!, "uhara10")) && !installed.Approved,
            "install puts all files in Components/, unverified");
        Check(LinuxSplit.Asl.AslSession.ResolveBaseDir(script, null).Missing.Count == 0, "installed dependencies are resolved automatically");

        Check(Throws(() => store.Install(entries[3])) && Throws(() => store.Install(entries[4])) && Throws(() => store.Install(entries[2])),
            "traversal names, plain http and DLL entries are refused");
        files["https://example.org/re2.wasm"] = [0x00, 0x61, 0x73, 0x6D, 0x01, 0x00, 0x00, 0x00];
        var module = store.Install(entries[1]);
        string? modulePath = store.ScriptPath(module);
        Check(modulePath?.EndsWith("/Components/re2.wasm", StringComparison.Ordinal) == true && File.Exists(modulePath) && !module.Approved &&
              store.Approve(module.Id).Approved, "WebAssembly modules install into managed storage, unverified until approved");
        files["https://example.org/Niko/RE9.Settings.xml"] = new byte[AutosplitterStore.MaxFileBytes + 1];
        Check(Throws(() => store.Install(re9)) && store.Get(re9.Id)!.Versions.Count == 1 &&
            !Directory.EnumerateDirectories(Path.Combine(store.Root, re9.Id), ".download-*").Any(), "a failed update leaves the installed version untouched");
        files["https://example.org/Niko/RE9.Settings.xml"] = "<Settings />"u8.ToArray();

        store.Approve(re9.Id);
        Check(store.Get(re9.Id)!.Approved, "explicit approval");
        var same = store.Install(re9);
        Check(same.Versions.Count == 2 && same.Approved, "an update with the same script keeps the approval");
        files["https://example.org/Niko/RE9.asl"] = "state(\"re9\") {} startup { }"u8.ToArray();
        var changed = store.Install(re9);
        Check(changed.Versions.Count == 3 && !changed.Approved, "changed script code needs a new approval");
        var back = store.Rollback(re9.Id);
        Check(back.Current == changed.Versions[1].Folder && back.Approved, "rollback to the previous (approved) version");
        store.Install(re9);
        Check(store.Get(re9.Id)!.Versions.Count == AutosplitterStore.KeepVersions, "old versions are pruned");

        online = false;
        var offline = store.LoadDatabase(refresh: true);
        Check(offline.Entries.Count == 5 && offline.FromCache && offline.Error is not null, "offline: the cached database is used");
        online = true;
        files[AutosplitterDatabase.OfficialUrl] = "<not-a-database />"u8.ToArray();
        var corrupt = store.LoadDatabase(refresh: true);
        Check(corrupt.Entries.Count == 5 && corrupt.Error is not null, "an invalid download does not replace the cache");
        store.Remove(re9.Id);
        store.Remove(entries[1].Id);
        Check(store.List().Count == 0, "remove");

        string real = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Documents", "splits", "LiveSplit.AutoSplitters.xml");
        if (File.Exists(real)) // optional local check against the real database (read-only)
        {
            var all = AutosplitterDatabase.Parse(real);
            var hit = AutosplitterDatabase.Search(all, "Resident Evil Requiem");
            Check(all.Count > 1000 && hit.Count > 0 && hit[0].IsAsl, $"real database parses ({all.Count} entries)");
        }
    }

    private static void SubsplitsAndComponents(string dir)
    {
        string[] names = ["-A1", "-A2", "{Section A}A3", "B", "-C1", "{Section C}C2"];
        var sections = Subsplits.Parse(names);
        Check(sections.Count == 3 && sections[0] is { Name: "Section A", First: 0, Last: 2, IsGroup: true } && sections[1] is { Name: "B", IsGroup: false } &&
            sections[2] is { Name: "Section C", First: 4, Last: 5 }, "sections from LiveSplit notation");
        Check(Subsplits.DisplayName("-A1") == "A1" && Subsplits.DisplayName("{Section A}A3") == "A3" && Subsplits.DisplayName("Plain {x}") == "Plain {x}" &&
            Subsplits.Parse(["-a", "-b"]) is [{ IsGroup: true, Last: 1 }] && Subsplits.Parse(["{Solo}x"]) is [{ Name: "Solo", IsGroup: true }],
            "display names and edge cases (trailing subsplits, single-segment section)");
        Check(Subsplits.Encode(Subsplits.Decode(names)).SequenceEqual(names) &&
            Subsplits.Encode([("x", "G"), ("y", "G"), ("z", ""), ("w", "H")]).SequenceEqual(["-x", "{G}y", "z", "{H}w"]) &&
            Subsplits.Encode(Subsplits.Decode(["- a", "{S} b", "-c", "D"])).SequenceEqual(["- a", "{S} b", "-c", "D"]), "editor encoding without typed syntax (spacing and plain closers kept)");
        foreach (string lss in Directory.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Documents", "splits"))
                     ? Directory.EnumerateFiles(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Documents", "splits"), "*.lss", SearchOption.AllDirectories) : [])
        {
            var real = LssFile.Load(lss).Run.Segments.Select(x => x.Name).ToList(); // optional, read-only
            Check(Subsplits.Encode(Subsplits.Decode(real)).SequenceEqual(real), $"real RE9 names decode/encode unchanged ({Path.GetFileName(lss)})");
        }

        var clock = new ManualTimerClock();
        var engine = new TimerEngine(Run.Create("G", "C", names), clock) { ManualRepeatGuard = TimeSpan.Zero };
        var layout = new LayoutDocument { Components = [new SubsplitsComponent { VisibleSplits = 20, AutoFill = false }] };
        string Rows(IReadOnlySet<int>? toggled = null, SubsplitsComponent? c = null)
        {
            if (c is not null) layout.Components[0] = c;
            var rows = LayoutEvaluator.Evaluate(layout, engine.Snapshot(), clock.Now.TotalMilliseconds, null, toggled)[0].Rows;
            return string.Join("|", rows.Where(r => r.Cells.Count > 0).Select(r => (r.Indent > 0 ? ">" : "") + r.Cells[0].Text + (r.Highlight is not null && r.Cells[0].Bold == false && r.Indent >= 0 && r.Highlight != LayoutColor.Parse("#40FFFFFF", default) ? "*" : "")));
        }
        Check(Rows() == "Section A|>A1|>A2|>A3|B|Section C", $"before the run: the first section is expanded, nothing highlighted ({Rows()})");
        engine.Execute(TimerCommand.Start);
        Check(Rows() == "Section A|>A1*|>A2|>A3|B|Section C", $"active section expanded with heading, current subsplit highlighted ({Rows()})");
        void Split() { clock.Advance(TimeSpan.FromSeconds(1)); engine.Execute(TimerCommand.Split); }
        Split(); Split(); Split();
        Check(Rows() == "Section A|B*|Section C", $"next section: previous collapses ({Rows()})");
        Split();
        Check(Rows() == "Section A|B|Section C|>C1*|>C2", $"entering a group expands it ({Rows()})");
        engine.Execute(TimerCommand.UndoSplit);
        Check(Rows() == "Section A|B*|Section C", $"undo returns to the previous section ({Rows()})");
        Check(Rows(new HashSet<int> { 0 }) == "Section A|>A1|>A2|>A3|B*|Section C", "manual toggle expands an inactive section");
        Check(Rows(c: new SubsplitsComponent { VisibleSplits = 20, AutoFill = false, AlwaysShowSubsplits = true }).Split('|').Length == 8, "Always Show Subsplits");
        Check(Rows(c: new SubsplitsComponent { VisibleSplits = 20, AutoFill = false, OnlyCurrentSection = true }) == "B*", "Only Current Section");
        layout.Components[0] = new SubsplitsComponent { VisibleSplits = 20, AutoFill = false };
        Split();
        engine.Execute(TimerCommand.SkipSplit);
        Check(Rows() == "Section A|B|Section C|>C1|>C2*", $"skip moves within the section ({Rows()})");
        string before = engine.Snapshot().ToJson().Replace(engine.Snapshot().Basis.MonotonicMs.ToString(), "");
        var namesBefore = engine.Run.Segments.Select(x => x.Name).ToList();
        LayoutEvaluator.Evaluate(layout, engine.Snapshot(), 0, null, new HashSet<int> { 0, 2 });
        Check(engine.Run.Segments.Select(x => x.Name).SequenceEqual(names) && engine.CurrentSplitIndex == 5 && engine.Run.Segments[3].SplitTime.RealTime == TimeSpan.FromSeconds(5),
            "grouping never changes names, indexes or times");
        engine.Execute(TimerCommand.Reset);
        Check(Rows() == "Section A|>A1|>A2|>A3|B|Section C" && engine.Run.Segments[2].PersonalBestSplitTime.RealTime is null,
            $"after reset the first section is expanded again ({Rows()})");

        // Comparison Time and typed times.
        var ct = new TimerEngine(Run.Create("G", "C", "A", "B"), clock) { ManualRepeatGuard = TimeSpan.Zero };
        ct.Execute(TimerCommand.Start); clock.Advance(TimeSpan.FromSeconds(10)); ct.Execute(TimerCommand.Split); clock.Advance(TimeSpan.FromSeconds(5)); ct.Execute(TimerCommand.Split);
        ct.Execute(TimerCommand.Reset);
        ct.Execute(TimerCommand.Start);
        string Value(ComparisonTimeComponent c) => LayoutEvaluator.Evaluate(new LayoutDocument { Components = [c] }, ct.Snapshot(), 0)[0].Rows[0].Cells[1].Text;
        Check(Value(new() { Comparison = "Personal Best" }) == "15" && Value(new() { TimeType = ComparisonTimeType.CurrentSplit }) == "10" &&
            Value(new() { TimeType = ComparisonTimeType.CurrentSegment, Comparison = "Best Segments", Decimals = 1 }) == "10.0", "comparison time variants");
        string Label(ComparisonTimeComponent c) => LayoutEvaluator.Evaluate(new LayoutDocument { Components = [c] }, ct.Snapshot(), 0)[0].Rows[0].Cells[0].Text;
        Check(Value(new() { TimingMethod = TimerSource.GameTime }) == "-" && Label(new() { TimingMethod = TimerSource.GameTime }) == "Personal Best Final Time (Game Time)"
            && Value(new() { TimingMethod = TimerSource.RealTime }) == "15", "comparison time in its own timing method (no game times here)");
        ct.Execute(TimerCommand.Reset);
        Check(Value(new() { TimeType = ComparisonTimeType.CurrentSplit }) == "-" && Value(new() { TimeType = ComparisonTimeType.CurrentSegment }) == "-"
            && Value(new()) == "15", "before the run: no split or segment comparison time (LiveSplit), the final time");
        Check(TimeFormat.TryParse("83.45", out var a) && a == TimeSpan.FromSeconds(83.45) && TimeFormat.TryParse("1:23.5", out var b) && b == TimeSpan.FromSeconds(83.5) &&
            TimeFormat.TryParse("1:02:03", out var h) && h == new TimeSpan(1, 2, 3) && !TimeFormat.TryParse("1:x", out _) && !TimeFormat.TryParse("-5", out _),
            "typed time parsing");

        Directory.CreateDirectory(dir);
        string lsl = Path.Combine(dir, "s.lsl");
        File.WriteAllText(lsl, """
            <?xml version="1.0"?><Layout version="1.6.1"><Mode>Vertical</Mode><VerticalWidth>300</VerticalWidth><Settings><ThinSeparatorsColor>40FFFFFF</ThinSeparatorsColor></Settings><Components>
            <Component><Path>LiveSplit.Subsplits.dll</Path><Settings><VisualSplitCount>8</VisualSplitCount><ShowHeader>True</ShowHeader><HeaderTimes>False</HeaderTimes>
              <IndentSubsplits>True</IndentSubsplits><HeaderTopColor>2BFFFFFF</HeaderTopColor><CurrentSplitTopColor>FF334AF4</CurrentSplitTopColor><SectionTimer>True</SectionTimer></Settings></Component>
            <Component><Path>LiveSplit.ManualGameTime.dll</Path><Settings><UseSegmentTimes>False</UseSegmentTimes></Settings></Component>
            <Component><Path>LiveSplit.ComparisonTime.dll</Path><Settings><Comparison>Personal Best</Comparison><Accuracy>Tenths</Accuracy><Type>FinalTime</Type></Settings></Component>
            </Components></Layout>
            """);
        var (doc, report) = LslFile.Import(lsl, dir);
        Check(doc.Components[0] is SubsplitsComponent { VisibleSplits: 8, HeaderTimes: false, HeaderColor: "#2BFFFFFF", Indent: 14, SeparatorColor: "#40FFFFFF" } &&
            doc.Components[1] is ManualGameTimeComponent { UseSegmentTimes: false } && doc.Components[2] is ComparisonTimeComponent { Comparison: "Personal Best", Decimals: 1 } &&
            doc.Components[0] is SubsplitsComponent { SectionTimer: true } && !report.Warnings.Any(w => w.Contains("section timer", StringComparison.OrdinalIgnoreCase)),
            $"Subsplits (section timer supported), Manual Game Time and Comparison Time import ({report.Describe()})");
        File.WriteAllText(Path.Combine(dir, "t.lsl"), LslFile.Export(doc).Xml);
        var (back, _) = LslFile.Import(Path.Combine(dir, "t.lsl"), dir);
        Check(back.Components[0] is SubsplitsComponent { VisibleSplits: 8, HeaderTimes: false } && back.Components[1] is ManualGameTimeComponent { UseSegmentTimes: false } &&
            back.Components[2] is ComparisonTimeComponent { Decimals: 1, Comparison: "Personal Best" }, "export round trip");
    }

    private static void ResponsiveSplits()
    {
        var clock = new ManualTimerClock();
        var engine = new TimerEngine(Run.Create("G", "C", [.. Enumerable.Range(1, 30).Select(i => $"S{i}")]), clock) { ManualRepeatGuard = TimeSpan.Zero };
        var layout = LayoutDocument.CreateDefault();
        Check(layout.Components.OfType<SplitsComponent>().Single().AutoFill && ((SplitsComponent)LayoutDocument.CreateComponent("splits")).AutoFill &&
            LayoutDocument.FromJson("{\"name\":\"Old\",\"components\":[{\"type\":\"splits\",\"visibleSplits\":8}]}").Components.OfType<SplitsComponent>().Single() is { AutoFill: true, VisibleSplits: 8 },
            "auto-fill is on for new layouts and for layouts saved before the setting (their count is kept for fixed mode)");
        var v1 = LayoutDocument.FromJson("{\"schemaVersion\":1,\"name\":\"Imported\",\"components\":[{\"type\":\"splits\",\"autoFill\":false},{\"type\":\"subsplits\",\"autoFill\":false}]}");
        var v2 = LayoutDocument.FromJson("{\"schemaVersion\":2,\"name\":\"Fixed\",\"components\":[{\"type\":\"splits\",\"autoFill\":false}]}");
        Check(v1.SchemaVersion == LayoutDocument.CurrentSchemaVersion && v1.Components.All(c => c is SplitsComponent { AutoFill: true } or SubsplitsComponent { AutoFill: true }) &&
            v2.Components[0] is SplitsComponent { AutoFill: false }, "version-1 layouts migrate to AutoFill; a version-2 choice of fixed mode is kept");
        int Rows(double height, out double used, out IReadOnlyList<EvaluatedComponent> eval)
        {
            eval = LayoutEvaluator.Evaluate(layout, engine.Snapshot(), clock.Now.TotalMilliseconds, null, null, null, height);
            used = LayoutMetrics.Heights(eval, height).Sum();
            return eval.First(e => e.Component is SplitsComponent).Rows.Count;
        }
        int small = Rows(300, out double usedSmall, out _), large = Rows(600, out double usedLarge, out var evalLarge);
        Check(small >= 3 && large > small && usedSmall <= 300.5 && usedLarge <= 600.5, $"more rows fit in a taller window ({small} → {large}) without overflow");
        var timerIndex = evalLarge.ToList().FindIndex(e => e.Component is TimerComponent);
        var heights = LayoutMetrics.Heights(evalLarge, 600);
        Check(Math.Abs(heights.Sum() - 600) < 0.5 && heights[timerIndex] == LayoutMetrics.ContentHeight(evalLarge[timerIndex]),
            "the split list takes the remaining height, anchoring the timer and components below it to the bottom");
        int all = Rows(5000, out double usedTall, out var evalTall);
        Check(all == 30 && LayoutMetrics.ContentHeight(evalTall.First(e => e.Fill)) < LayoutMetrics.Heights(evalTall, 5000).First(h => h > 1000),
            "when every split fits, the extra space stays empty");

        engine.Execute(TimerCommand.Start);
        for (int i = 0; i < 25; i++) { clock.Advance(TimeSpan.FromSeconds(1)); engine.Execute(TimerCommand.Split); }
        var current = LayoutEvaluator.Evaluate(layout, engine.Snapshot(), clock.Now.TotalMilliseconds, null, null, null, 300).First(e => e.Component is SplitsComponent);
        Check(current.Rows.Any(r => r.Highlight is not null && r.Cells[0].Text == "S26"), "the current split stays visible when space is short");

        var capped = new LayoutDocument { Components = [new SplitsComponent { VisibleSplits = 8 }, new TimerComponent()] };
        Check(LayoutEvaluator.Evaluate(capped, engine.Snapshot(), 0, null, null, null, 2000)[0].Rows.Count == 30,
            "with AutoFill a taller window shows more than the configured (e.g. imported) count");
        var tiny = LayoutEvaluator.Evaluate(layout, engine.Snapshot(), clock.Now.TotalMilliseconds, null, null, null,
            LayoutMetrics.Heights(LayoutEvaluator.Evaluate(layout, engine.Snapshot(), 0), null).Where((_, i) => !(layout.Components[i] is SplitsComponent)).Sum() + 14 * 1.3 + 5);
        var tinyRows = tiny.First(e => e.Component is SplitsComponent).Rows;
        Check(tinyRows.Count == 1 && tinyRows[0].Cells[0].Text == "S26", $"one-row Splits shows the current split ({tinyRows.Count}: {tinyRows.FirstOrDefault()?.Cells[0].Text})");
        var fixedLayout = new LayoutDocument { Components = [new SplitsComponent { VisibleSplits = 5, AutoFill = false }, new TimerComponent()] };
        Check(LayoutEvaluator.Evaluate(fixedLayout, engine.Snapshot(), 0, null, null, null, 2000)[0].Rows.Count == 5, "a fixed split count is kept");

        var names = Enumerable.Range(1, 30).Select(i => i % 5 == 0 ? $"{{Sec {i / 5}}}E{i}" : $"-s{i}").ToArray();
        var subEngine = new TimerEngine(Run.Create("G", "C", names), clock) { ManualRepeatGuard = TimeSpan.Zero };
        var subLayout = new LayoutDocument { Components = [new SubsplitsComponent { VisibleSplits = 8 }, new TimerComponent()] };
        subEngine.Execute(TimerCommand.Start);
        for (int i = 0; i < 12; i++) { clock.Advance(TimeSpan.FromSeconds(1)); subEngine.Execute(TimerCommand.Split); }
        var sub = LayoutEvaluator.Evaluate(subLayout, subEngine.Snapshot(), 0, null, null, null, 260);
        double subUsed = LayoutMetrics.ContentHeight(sub[0]) + LayoutMetrics.ContentHeight(sub[1]);
        Check(subUsed <= 260.5 && sub[0].Rows.Any(r => r.Highlight is not null && r.Cells.Count > 0 && r.Cells[0].Text == "s13") &&
            sub[0].Rows.Any(r => r.Cells.Count > 0 && r.Cells[0].Text == "Sec 3"), "subsplits: headings and the active section fit, the current subsplit visible");
        var subTiny = LayoutEvaluator.Evaluate(new LayoutDocument { Components = [new SubsplitsComponent()] }, subEngine.Snapshot(), 0, null, null, null, 14 * 1.3 + 5);
        Check(subTiny[0].Rows.Where(r => r.Cells.Count > 0).Select(r => r.Cells[0].Text).SequenceEqual(["s13"]),
            $"one-row Subsplits shows the current subsplit, not a heading or the last split ({string.Join(",", subTiny[0].Rows.Where(r => r.Cells.Count > 0).Select(r => r.Cells[0].Text))})");
        FillShortcutMatchesFullEvaluation();
    }

    /// <summary>
    /// The auto-fill search evaluates only the component being sized (Stage G.3); the result must be what evaluating the
    /// whole layout at every step gave, for split lists, subsplits, two auto-fill lists, styling and any height.
    /// </summary>
    private static void FillShortcutMatchesFullEvaluation()
    {
        var clock = new ManualTimerClock();
        var names = Enumerable.Range(1, 40).Select(i => i % 6 == 0 ? $"{{Part {i / 6}}}End {i}" : i % 3 == 0 ? $"-sub {i}" : $"Split {i}").ToArray();
        var engine = new TimerEngine(Run.Create("G", "C", names), clock) { ManualRepeatGuard = TimeSpan.Zero };
        var styled = LayoutDocument.CreateDefault();
        styled.Style.DropShadows = true;
        styled.Style.ComponentSpacing = 3;
        styled.Components.Insert(0, new SubsplitsComponent { ShowColumnLabels = true });
        var layouts = new[]
        {
            LayoutDocument.CreateDefault(), styled,
            new LayoutDocument { Components = [new TitleComponent(), new SubsplitsComponent(), new GraphComponent(), new TimerComponent(), new SumOfBestComponent { TwoRows = true }] },
            new LayoutDocument { Components = [new SplitsComponent(), new TimerComponent(), new SplitsComponent { ShowColumnLabels = true }] },
        };
        var options = new System.Text.Json.JsonSerializerOptions { NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals };
        int compared = 0, different = 0;
        string? first = null;
        void Compare(LayoutDocument layout, double height, IReadOnlySet<int>? toggled)
        {
            var state = engine.Snapshot();
            string fast = System.Text.Json.JsonSerializer.Serialize(LayoutEvaluator.Evaluate(layout, state, clock.Now.TotalMilliseconds, null, toggled, null, height).Select(e => e.Rows), options);
            LayoutEvaluator.FullEvaluationForVerification = true;
            string full;
            try { full = System.Text.Json.JsonSerializer.Serialize(LayoutEvaluator.Evaluate(layout, state, clock.Now.TotalMilliseconds, null, toggled, null, height).Select(e => e.Rows), options); }
            finally { LayoutEvaluator.FullEvaluationForVerification = false; }
            compared++;
            if (fast != full) { different++; first ??= $"{layout.Components.Count} components, height {height}, split {state.CurrentSplitIndex}"; }
        }
        for (int split = 0; split <= 40; split += 3)
        {
            foreach (var layout in layouts)
                foreach (double height in new[] { 20.0, 90, 180, 260, 333.3, 480, 750, 1200, 4000 })
                    Compare(layout, height, split % 2 == 0 ? null : new HashSet<int> { 5, 17 });
            if (split == 0) engine.Execute(TimerCommand.Start);
            for (int k = 0; k < 3 && engine.Phase == RunPhase.Running; k++) { clock.Advance(TimeSpan.FromSeconds(2)); engine.Execute(k == 1 ? TimerCommand.SkipSplit : TimerCommand.Split); }
        }
        Check(compared > 400 && different == 0, $"the auto-fill shortcut gives what full evaluation gave ({compared} cases, {different} different{(first is null ? "" : ", first: " + first)})");
    }

    private static bool Throws(Action action)
    {
        try { action(); return false; }
        catch (Exception ex) when (ex is LayoutFormatException or ArgumentException or InvalidDataException or System.Text.Json.JsonException or IOException or HttpRequestException) { return true; }
    }
}
