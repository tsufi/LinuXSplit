using System.Globalization;
using System.Xml.Linq;
using LinuxSplit.Configuration;
using LinuxSplit.Timing;

/// <summary>
/// The streamed splits-file writer against the document writer it replaced (kept here as the reference): the same
/// text for every run, so saved files do not change.
/// </summary>
internal static class LssWriterTests
{
    private const string DateFormat = "MM/dd/yyyy HH:mm:ss";

    public static void Run(IEnumerable<Run> fixtures, Action<bool, string> check)
    {
        var runs = fixtures.ToList();
        runs.Add(ComparisonTests.Large(12, 150));
        var rng = new Random(5);
        for (int i = 0; i < 300; i++) runs.Add(IncrementalMaintenanceTests.RandomRun(rng));
        var odd = LinuxSplit.Timing.Run.Create("A & <B> \"q\" \u2606", "", "x\ty", "", "]]>");
        odd.GameIcon = "a]]>b";
        odd.Segments[0].Icon = "";
        odd.MetadataXml = "<Metadata>\n  <Run id=\"1\" />\n <Platform usesEmulator=\"True\">PC</Platform>\n<Region />\n<Variables><Variable name=\"a\">b</Variable></Variables></Metadata>";
        odd.AutoSplitterSettingsXml = "<AutoSplitterSettings><Version>1.5</Version>\n   <Text>  spaced  </Text></AutoSplitterSettings>";
        odd.UnknownXml.Add("<Future a=\"1\">kept <b>mixed</b> text</Future>");
        odd.UnknownXml.Add("<Empty></Empty>");
        odd.CustomComparisons.Add("Goal & <1>");
        odd.Segments[1].Comparisons["Goal & <1>"] = new TimePair(TimeSpan.FromSeconds(3), null);
        odd.Segments[2].SegmentHistory[-4] = default;
        odd.Segments[2].SegmentHistory[7] = new TimePair(null, TimeSpan.FromDays(1.5));
        odd.AttemptHistory.Add(new Attempt(3, default, new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.FromHours(2)), null, TimeSpan.FromTicks(1), false, true));
        odd.Offset = TimeSpan.FromSeconds(-2.25);
        runs.Add(odd);
        runs.Add(LinuxSplit.Timing.Run.Create("", "", "only"));
        int different = 0;
        string? first = null;
        foreach (var run in runs)
        {
            string expected = Reference(run), actual = LssFile.Serialize(run);
            if (expected != actual) { different++; first ??= FirstDifference(expected, actual); }
        }
        check(different == 0, $"the streamed .lss writer writes what the document writer wrote ({runs.Count} runs, {different} different{(first is null ? "" : ": " + first)})");

        string dir = Path.Combine(Path.GetTempPath(), $"lxs-lss-writer-{Environment.ProcessId}");
        Directory.CreateDirectory(dir);
        try
        {
            string path = Path.Combine(dir, "a.lss");
            LssFile.Save(odd, path);
            byte[] bytes = File.ReadAllBytes(path);
            check(bytes.AsSpan().SequenceEqual(new System.Text.UTF8Encoding(false).GetBytes(Reference(odd))) && Directory.GetFiles(dir).Length == 1,
                "saving writes those bytes (UTF-8 without BOM) and leaves no temporary file");
        }
        finally { Directory.Delete(dir, true); }
    }

    private static string FirstDifference(string a, string b)
    {
        int i = 0;
        while (i < a.Length && i < b.Length && a[i] == b[i]) i++;
        static string Around(string s, int i) => s.Substring(Math.Max(0, i - 40), Math.Min(80, s.Length - Math.Max(0, i - 40))).Replace("\n", "\\n");
        return $"at {i}: «{Around(a, i)}» vs «{Around(b, i)}»";
    }

    // LssFile.Serialize before the streamed writer (Stage G.2), unchanged apart from names.
    internal static string Reference(Run run)
    {
        static XElement TimeElement(string name, TimePair t, params object[] attrs)
        {
            var e = new XElement(name, attrs);
            if (t.RealTime is { } r) e.Add(new XElement("RealTime", LssFile.Format(r)));
            if (t.GameTime is { } g) e.Add(new XElement("GameTime", LssFile.Format(g)));
            return e;
        }
        static XElement Icon(string name, string? icon) => icon is null ? new XElement(name) : new XElement(name, new XCData(icon));

        var root = new XElement("Run", new XAttribute("version", "1.7.0"),
            Icon("GameIcon", run.GameIcon),
            new XElement("GameName", run.GameName),
            new XElement("CategoryName", run.CategoryName),
            new XElement("LayoutPath", run.LayoutPath),
            run.MetadataXml is { } m ? XElement.Parse(m, LoadOptions.PreserveWhitespace) : new XElement("Metadata",
                new XElement("Run", new XAttribute("id", "")), new XElement("Platform", new XAttribute("usesEmulator", "False")),
                new XElement("Region"), new XElement("Variables")),
            new XElement("Offset", LssFile.Format(run.Offset)),
            new XElement("AttemptCount", run.AttemptCount.ToString(CultureInfo.InvariantCulture)),
            new XElement("AttemptHistory", run.AttemptHistory.Select(a =>
            {
                var e = TimeElement("Attempt", a.Time, new XAttribute("id", a.Index));
                if (a.Started is { } s) e.Add(new XAttribute("started", s.UtcDateTime.ToString(DateFormat, CultureInfo.InvariantCulture)),
                    new XAttribute("isStartedSynced", a.StartedSynced ? "True" : "False"));
                if (a.Ended is { } en) e.Add(new XAttribute("ended", en.UtcDateTime.ToString(DateFormat, CultureInfo.InvariantCulture)),
                    new XAttribute("isEndedSynced", a.EndedSynced ? "True" : "False"));
                if (a.PauseTime is { } p) e.Add(new XElement("PauseTime", LssFile.Format(p)));
                return e;
            })),
            new XElement("Segments", run.Segments.Select(s => new XElement("Segment",
                new XElement("Name", s.Name),
                Icon("Icon", s.Icon),
                new XElement("SplitTimes",
                    new[] { TimeElement("SplitTime", s.PersonalBestSplitTime, new XAttribute("name", "Personal Best")) }
                        .Concat(run.CustomComparisons.Select(c => TimeElement("SplitTime", s.Comparisons.GetValueOrDefault(c), new XAttribute("name", c))))),
                TimeElement("BestSegmentTime", s.BestSegmentTime),
                new XElement("SegmentHistory", s.SegmentHistory.Select(h => TimeElement("Time", h.Value, new XAttribute("id", h.Key))))))),
            run.AutoSplitterSettingsXml is { } asl ? XElement.Parse(asl, LoadOptions.PreserveWhitespace) : new XElement("AutoSplitterSettings"));
        foreach (string extra in run.UnknownXml) root.Add(XElement.Parse(extra, LoadOptions.PreserveWhitespace));
        var doc = new XDocument(new XDeclaration("1.0", "UTF-8", null), root);
        return doc.Declaration + "\n" + root.ToString();
    }
}
