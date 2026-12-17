using System.Diagnostics;
using System.Xml.Linq;
using LinuxSplit.Configuration;
using LinuxSplit.Layout;
using LinuxSplit.Timing;

/// <summary>
/// Splits editor core (Edit Splits): time text, cell editing per timing method, clearing, missing vs zero, precision,
/// derived values, resets, insert/remove/move semantics, custom comparisons, copy/paste, undo/redo, icons and LiveSplit
/// .lss round trips. Uses a synthetic run only.
/// </summary>
internal static class RunEditorTests
{
    private static readonly List<string> Failures = [];
    private static void Check(bool ok, string what) { if (!ok) Failures.Add(what); }

    private static TimeSpan S(double seconds) => TimeSpan.FromTicks((long)Math.Round(seconds * TimeSpan.TicksPerSecond));

    /// <summary>4 segments (a subsplit section), both timing methods, a missing game time, 100 ns precision, history, a comparison, metadata.</summary>
    internal const string Fixture = """
        <?xml version="1.0" encoding="UTF-8"?>
        <Run version="1.7.0">
          <GameIcon />
          <GameName>Editor Test Game</GameName>
          <CategoryName>Any%</CategoryName>
          <LayoutPath></LayoutPath>
          <Metadata><Run id="" /><Platform usesEmulator="False">PC</Platform><Region></Region><Variables /></Metadata>
          <Offset>-00:00:01.5000000</Offset>
          <AttemptCount>5</AttemptCount>
          <AttemptHistory>
            <Attempt id="1" started="03/01/2026 10:00:00" isStartedSynced="True" ended="03/01/2026 10:06:00" isEndedSynced="True"><RealTime>00:06:04</RealTime></Attempt>
            <Attempt id="2" started="03/02/2026 10:00:00" isStartedSynced="True" ended="03/02/2026 10:05:00" isEndedSynced="True" />
            <Attempt id="3" started="03/03/2026 10:00:00" isStartedSynced="True" ended="03/03/2026 10:02:00" isEndedSynced="True" />
          </AttemptHistory>
          <Segments>
            <Segment>
              <Name>-Intro A</Name><Icon />
              <SplitTimes>
                <SplitTime name="Personal Best"><RealTime>00:01:00</RealTime><GameTime>00:00:55</GameTime></SplitTime>
                <SplitTime name="Goal"><RealTime>00:01:00</RealTime></SplitTime>
              </SplitTimes>
              <BestSegmentTime><RealTime>00:00:55</RealTime><GameTime>00:00:50</GameTime></BestSegmentTime>
              <SegmentHistory>
                <Time id="1"><RealTime>00:01:01</RealTime></Time>
                <Time id="2"><RealTime>00:00:58</RealTime></Time>
                <Time id="3"><RealTime>00:01:10</RealTime></Time>
              </SegmentHistory>
            </Segment>
            <Segment>
              <Name>{Act 1}Intro B</Name><Icon />
              <SplitTimes>
                <SplitTime name="Personal Best"><RealTime>00:02:30</RealTime><GameTime>00:02:20</GameTime></SplitTime>
                <SplitTime name="Goal"><RealTime>00:02:00</RealTime></SplitTime>
              </SplitTimes>
              <BestSegmentTime><RealTime>00:01:20</RealTime><GameTime>00:01:20</GameTime></BestSegmentTime>
              <SegmentHistory>
                <Time id="1"><RealTime>00:01:31</RealTime></Time>
                <Time id="2"><RealTime>00:01:25</RealTime></Time>
              </SegmentHistory>
            </Segment>
            <Segment>
              <Name>Boss</Name><Icon />
              <SplitTimes>
                <SplitTime name="Personal Best"><RealTime>00:04:00</RealTime></SplitTime>
                <SplitTime name="Goal"><RealTime>00:03:30</RealTime></SplitTime>
              </SplitTimes>
              <BestSegmentTime><RealTime>00:01:25</RealTime></BestSegmentTime>
              <SegmentHistory>
                <Time id="1"><RealTime>00:01:32</RealTime></Time>
                <Time id="2"><RealTime>00:01:35</RealTime></Time>
              </SegmentHistory>
            </Segment>
            <Segment>
              <Name>End</Name><Icon />
              <SplitTimes>
                <SplitTime name="Personal Best"><RealTime>00:06:00.0000001</RealTime><GameTime>00:05:40</GameTime></SplitTime>
                <SplitTime name="Goal"><RealTime>00:05:30</RealTime></SplitTime>
              </SplitTimes>
              <BestSegmentTime><RealTime>00:01:50</RealTime></BestSegmentTime>
              <SegmentHistory><Time id="1"><RealTime>00:02:00</RealTime></Time></SegmentHistory>
            </Segment>
          </Segments>
          <AutoSplitterSettings />
          <FutureElement keep="yes">kept</FutureElement>
        </Run>
        """;

    internal static Run Load() => LssFile.Parse(XDocument.Parse(Fixture)).Run;

    internal static int SelfTest()
    {
        Failures.Clear();
        try
        {
            Text();
            Cells();
            ClearingAndUndo();
            Comparisons();
            CopyPaste();
            Resets();
            Structure();
            Icons();
            RoundTrip();
            Metadata();
            Performance();
        }
        catch (Exception ex) { Failures.Add("unexpected " + ex); }
        if (Failures.Count > 0)
        {
            foreach (var f in Failures) Console.Error.WriteLine($"FAIL: run-editor: {f}");
            return 3;
        }
        Console.WriteLine("PASS: splits editor (time text and validation; PB split/segment, best segment and comparison edits per timing method; " +
            "missing vs zero; 100 ns precision; Sum of Best and auto golds; clearing; resets and history; insert/remove/move with merged history; " +
            "custom comparisons; copy/paste; undo/redo; icons; metadata editing with unknown-data preservation; LiveSplit .lss round trips; large-run performance).");
        return 0;
    }

    /// <summary>UI-20: platform, emulator, region, run id, variables and custom variables; unknown metadata survives; undo.</summary>
    private static void Metadata()
    {
        var parsed = RunMetadataValues.Parse(Load().MetadataXml);
        Check(parsed.Platform == "PC" && !parsed.UsesEmulator && parsed.Region == "" && parsed.Variables.Count == 0 && parsed.CustomVariables.Count == 0, "metadata: fixture parse");
        Check(RunMetadataValues.Parse(null) == RunMetadataValues.Empty && RunMetadataValues.Parse("<not-xml").Platform == "", "metadata: missing or invalid XML is empty");

        // Unknown attributes and elements, LiveSplit layout, Unicode and punctuation.
        const string original = """<Metadata future="1"><Run id="abc" extra="x" /><Platform usesEmulator="False" note="n">PC</Platform><Region>EUR / PAL</Region><Variables><Variable name="Camera" hint="h">FP/Both</Variable><Variable name="Format">No Intro</Variable></Variables><CustomVariables><Variable name="Seed">42</Variable></CustomVariables><FutureThing a="b"><Child /></FutureThing></Metadata>""";
        var values = RunMetadataValues.Parse(original);
        Check(values.RunId == "abc" && values.Region == "EUR / PAL" && values.Variables.Count == 2 && values.Variables[0] == new MetadataVariable("Camera", "FP/Both") &&
              values.CustomVariables.SequenceEqual([new MetadataVariable("Seed", "42")]), "metadata: full parse");
        Check(values.Apply(original) == original, "metadata: unchanged values keep the XML byte for byte");
        var edited = values with
        {
            Platform = "Nintendo Switch", UsesEmulator = true, Region = "日本", RunId = "",
            Variables = [new("Camera", "TP & \"Classic\" <cam>"), new("Difficulty", "Hard")],
            CustomVariables = [],
        };
        string xml = edited.Apply(original);
        var back = RunMetadataValues.Parse(xml);
        var root = XElement.Parse(xml);
        Check(back.Platform == "Nintendo Switch" && back.UsesEmulator && back.Region == "日本" && back.RunId == "" &&
              back.Variables.SequenceEqual([new MetadataVariable("Camera", "TP & \"Classic\" <cam>"), new MetadataVariable("Difficulty", "Hard")]) && back.CustomVariables.Count == 0,
              "metadata: edited values read back");
        Check((string?)root.Attribute("future") == "1" && (string?)root.Element("Run")?.Attribute("extra") == "x" && (string?)root.Element("Platform")?.Attribute("note") == "n" &&
              (string?)root.Element("Variables")!.Elements().First().Attribute("hint") == "h" && root.Element("FutureThing")?.Element("Child") is not null &&
              root.Element("CustomVariables") is not null, "metadata: unknown attributes and elements preserved");
        Check(root.Elements().Select(e => e.Name.LocalName).SequenceEqual(["Run", "Platform", "Region", "Variables", "CustomVariables", "FutureThing"]), "metadata: element order kept");
        // A file without metadata gets LiveSplit's layout; no CustomVariables element unless needed.
        var fresh = XElement.Parse((RunMetadataValues.Empty with { Platform = "PC" }).Apply(null));
        Check(fresh.Elements().Select(e => e.Name.LocalName).SequenceEqual(["Run", "Platform", "Region", "Variables"]) && (string?)fresh.Element("Platform")?.Attribute("usesEmulator") == "False",
              "metadata: fresh element layout");

        // Validation.
        Check(RunMetadataValues.Empty with { Variables = [new("", "x")] } is var blank && blank.Validate() is not null, "metadata: blank name rejected");
        Check((RunMetadataValues.Empty with { CustomVariables = [new("A", "1"), new(" A ", "2")] }).Validate() is not null, "metadata: duplicate name rejected");
        Check((RunMetadataValues.Empty with { Platform = "bad\u0001" }).Validate() is not null, "metadata: control characters rejected");

        // Through the editor: undo/redo, dirty state, .lss round trip, nothing else changes.
        var e = new RunEditor(Load());
        string? before = e.Working.MetadataXml;
        Check(e.SetMetadata(e.Metadata) is null && !e.CanUndo && !e.IsDirty, "metadata: unchanged values are not an edit");
        Check(e.SetMetadata(RunMetadataValues.Empty with { Variables = [new("", "x")] }) is not null && !e.CanUndo, "metadata: invalid edit refused");
        Check(e.SetMetadata(edited with { CustomVariables = [new("Route", "Glitchless")] }) is null && e.IsDirty && e.CanUndo, "metadata: edit applied");
        var saved = LssFile.Parse(XDocument.Parse(LssFile.Serialize(e.Build()))).Run;
        var reread = RunMetadataValues.Parse(saved.MetadataXml);
        Check(reread.Platform == "Nintendo Switch" && reread.UsesEmulator && reread.Region == "日本" && reread.Variables.Count == 2 &&
              reread.CustomVariables.SequenceEqual([new MetadataVariable("Route", "Glitchless")]) && saved.Segments.Count == Load().Segments.Count &&
              saved.GameName == "Editor Test Game", "metadata: .lss round trip");
        var (platform, _, variables) = LinuxSplit.Timing.RunMetadata.Parse(saved.MetadataXml);
        Check(platform == "Nintendo Switch Emulator" && variables.Contains("Difficulty=Hard"), "metadata: text components see the new values");
        e.Undo();
        Check(e.Working.MetadataXml == before && !e.IsDirty, "metadata: undo restores");
        e.Redo();
        Check(e.Metadata.Region == "日本", "metadata: redo");
    }

    private static void Text()
    {
        bool P(string text, TimeSpan? expected, bool negative = false) =>
            TimeText.TryParse(text, out var v, out var e, negative) && e is null && v == expected;
        bool Bad(string text, bool negative = false) => !TimeText.TryParse(text, out var v, out var e, negative) && v is null && e is not null;
        Check(P("", null) && P("  ", null) && P("-", null) && P("0", TimeSpan.Zero) && P("0:00.000", TimeSpan.Zero), "empty means missing; 0 means zero");
        Check(P("1:23.456", S(83.456)) && P("83.456", S(83.456)) && P("1:02:03", S(3723)) && P("1:23,5", S(83.5)) && P(".5", S(0.5)) &&
              P("100:00:00", TimeSpan.FromHours(100)) && P("125", S(125)) && P("0:00:00.0000001", TimeSpan.FromTicks(1)),
            "time formats (m:ss, seconds, h:mm:ss, comma, 7 decimals)");
        Check(Bad("1:75") && Bad("1:2:3:4") && Bad("abc") && Bad("1:23.45678901") && Bad("-5") && Bad("1:-5") && Bad("1.2.3") && Bad("99999999999999") &&
              Bad("1:") && Bad("1.") , "invalid text is rejected");
        Check(P("-1.5", S(-1.5), negative: true) && P("-0:02", S(-2), negative: true), "negative only where allowed (offset)");
        Check(TimeText.Format(null) == "" && TimeText.Format(TimeSpan.Zero) == "0:00.000" && TimeText.Format(S(83.4567)) == "1:23.456" &&
              TimeText.Format(S(83.4567), exact: true) == "1:23.4567" && TimeText.Format(TimeSpan.FromTicks(36000000001), exact: true) == "1:00:00.0000001" &&
              TimeText.Format(S(-1.5)) == "-0:01.500" && TimeText.Format(TimeSpan.FromHours(30)) == "30:00:00.000",
            "formatting (display truncates; exact keeps every digit; hours beyond a day)");
    }

    private static void Cells()
    {
        var e = new RunEditor(Load());
        Check(e.Count == 4 && e.Name(0) == "Intro A" && e.Group(0) == "Act 1" && e.Group(1) == "Act 1" && e.Group(2) == "" && !e.IsDirty && !e.CanUndo,
            "opens with display names and groups");
        Check(e.Columns.Select(c => c.Title).SequenceEqual(["Group", "Segment name", "PB split", "PB segment", "Best segment", "Goal"]) &&
              !e.Columns[1].IsTime && e.Columns[2].IsCumulative && !e.Columns[3].IsCumulative && !e.Columns[4].IsCumulative && e.Columns[5].IsCumulative, "columns");
        Check(e.Get(1, EditorColumn.SegmentTime) == S(90) && e.Get(1, EditorColumn.SplitTime) == S(150) && e.Get(3, EditorColumn.For("Goal")) == S(330),
            "cumulative and segment values");
        // Game Time: golds 50 + 80, then no gold for Boss; LiveSplit's Sum of Best follows the PB over Boss+End (340 − 140).
        Check(e.SumOfBest(TimingMethod.RealTime) == S(55 + 80 + 85 + 110) && e.SumOfBest(TimingMethod.GameTime) == S(50 + 80 + 200) &&
              e.PossibleTimeSave(TimingMethod.RealTime) == TimeSpan.FromTicks(S(360 - 330).Ticks + 1), "Sum of Best (missing golds filled from the PB, as LiveSplit) and possible time save");

        // Unchanged text keeps full precision and is not a change.
        Check(e.SetCellText(3, EditorColumn.SplitTime, "6:00.0000001") is null && e.SetCellText(0, EditorColumn.SplitTime, " 1:00.000 ") is null &&
              !e.IsDirty && !e.CanUndo && e.Get(3, EditorColumn.SplitTime)!.Value.Ticks == S(360).Ticks + 1, "unchanged text changes nothing");

        // PB split edit: real time only; a faster PB segment lowers the gold.
        var gtBefore = e.Working.Segments.Select(s => s.PersonalBestSplitTime.GameTime).ToList();
        Check(e.SetCellText(0, EditorColumn.SplitTime, "0:58") is null && e.Get(0, EditorColumn.SplitTime) == S(58) && e.Get(0, EditorColumn.BestSegment) == S(55) &&
              e.IsDirty && e.CanUndo && e.TimingChanged, "PB split edit");
        Check(e.SetCellText(0, EditorColumn.SplitTime, "0:50") is null && e.Get(0, EditorColumn.BestSegment) == S(50) && e.Get(1, EditorColumn.BestSegment) == S(80),
            "a faster PB segment becomes the best segment");
        Check(e.Working.Segments.Select(s => s.PersonalBestSplitTime.GameTime).SequenceEqual(gtBefore) && e.Working.Segments[0].BestSegmentTime.GameTime == S(50),
            "game time untouched by real-time edits");

        // Segment time edit shifts later splits (their segment times stay); the other method is untouched.
        var f = new RunEditor(Load());
        Check(f.SetCellText(1, EditorColumn.SegmentTime, "1:20") is null && f.Get(1, EditorColumn.SplitTime) == S(140) && f.Get(2, EditorColumn.SplitTime) == S(230) &&
              f.Get(3, EditorColumn.SplitTime)!.Value.Ticks == S(350).Ticks + 1 && f.Get(2, EditorColumn.SegmentTime) == S(90) && f.Get(1, EditorColumn.BestSegment) == S(80),
            "segment time edit shifts later splits");
        f.Method = TimingMethod.GameTime;
        Check(f.Get(1, EditorColumn.SplitTime) == S(140) && f.Get(3, EditorColumn.SplitTime) == S(340) && f.Get(2, EditorColumn.SplitTime) is null,
            "game time is independent");
        Check(f.SetCellText(2, EditorColumn.SegmentTime, "1:00") is null && f.Get(2, EditorColumn.SplitTime) == S(200) && f.Get(3, EditorColumn.SplitTime) == S(340) &&
              f.Get(2, EditorColumn.BestSegment) == S(60) && f.Get(3, EditorColumn.BestSegment) == S(140),
            "filling a missing game time sets golds from the now-known segments (and does not shift later splits)");
        f.Method = TimingMethod.RealTime;
        Check(f.Get(3, EditorColumn.BestSegment) == S(110), "real-time gold unchanged by game-time edits");

        // Order validation: nothing changes when a split would precede the previous one.
        var g = new RunEditor(Load());
        string? err = g.SetCellText(2, EditorColumn.SplitTime, "1:00");
        Check(err is not null && err.Contains("Segment 3") && g.Get(2, EditorColumn.SplitTime) == S(240) && !g.CanUndo && !g.IsDirty, $"decreasing PB split rejected ({err})");
        Check(g.SetCellText(0, EditorColumn.BestSegment, "abc") is { } parseError && parseError.Contains("h:mm") && !g.IsDirty, "invalid text reports the format");
        Check(g.SetCell(0, EditorColumn.BestSegment, S(-1)) is not null && !g.IsDirty, "negative times rejected");

        // Zero is a time; missing is not.
        Check(g.SetCell(0, EditorColumn.BestSegment, TimeSpan.Zero) is null && g.Get(0, EditorColumn.BestSegment) == TimeSpan.Zero &&
              g.SumOfBest(TimingMethod.RealTime) == S(80 + 85 + 110), "zero is kept as zero");
        var reparsed = LssFile.Parse(XDocument.Parse(LssFile.Serialize(g.Build()))).Run;
        Check(reparsed.Segments[0].BestSegmentTime.RealTime == TimeSpan.Zero && reparsed.Segments[2].BestSegmentTime.GameTime is null,
            "zero and missing survive saving");
    }

    private static void ClearingAndUndo()
    {
        var e = new RunEditor(Load());
        Check(e.Clear(0, 4, 1, 4) is null && e.Get(0, EditorColumn.BestSegment) is null && e.Get(1, EditorColumn.BestSegment) is null &&
              e.Working.Segments[0].BestSegmentTime.GameTime == S(50) && e.SumOfBest(TimingMethod.RealTime) == S(60 + 90 + 85 + 110), "clearing cells (selected method only; Sum of Best from the PB)");
        Check(e.Clear(3, 2, 3, 2) is null && e.Get(3, EditorColumn.SplitTime) is null && e.PersonalBest(TimingMethod.RealTime) is null, "clearing a PB split");
        Check(e.Undo() && e.Get(3, EditorColumn.SplitTime)!.Value.Ticks == S(360).Ticks + 1 && e.Undo() && e.Get(0, EditorColumn.BestSegment) == S(55) &&
              !e.CanUndo && !e.IsDirty && e.CanRedo, "undo restores exact values");
        Check(e.Redo() && e.Get(0, EditorColumn.BestSegment) is null && e.CanRedo && e.IsDirty, "redo");
        e.SetName(0, "Renamed");
        Check(!e.CanRedo && e.Undo() && e.Name(0) == "Intro A", "a new change clears redo; renames undo");
        for (int i = 0; i < RunEditor.MaxUndo + 20; i++) e.SetName(0, "n" + i);
        int steps = 0;
        while (e.Undo()) steps++;
        Check(steps == RunEditor.MaxUndo, $"undo history is capped ({steps})");
    }

    private static void Comparisons()
    {
        var e = new RunEditor(Load());
        Check(e.AddComparison("Personal Best") is not null && e.AddComparison("best segments") is not null && e.AddComparison("[Race] Bob") is not null &&
              e.AddComparison("goal") is not null && e.AddComparison("  ") is not null && e.AddComparison(new string('x', 101)) is not null && !e.IsDirty,
            "reserved, duplicate and empty comparison names rejected");
        Check(e.AddComparison(" Target ", copyPersonalBest: true) is null && e.CustomComparisons.SequenceEqual(["Goal", "Target"]) &&
              e.Get(3, EditorColumn.For("Target")) == e.Get(3, EditorColumn.SplitTime) && e.Working.Segments[1].Comparisons["Target"].GameTime == S(140),
            "add a comparison from the PB (both methods)");
        Check(e.AddComparison("Empty") is null && e.Get(0, EditorColumn.For("Empty")) is null, "add an empty comparison");
        Check(e.SetCellText(1, EditorColumn.For("Empty"), "2:10") is null && e.Get(1, EditorColumn.For("Empty")) == S(130), "edit a comparison time");
        Check(e.RenameComparison("Goal", "Target") is not null && e.RenameComparison("Goal", "Old Goal") is null &&
              e.CustomComparisons.SequenceEqual(["Old Goal", "Target", "Empty"]) && e.Get(2, EditorColumn.For("Old Goal")) == S(210) &&
              !e.Working.Segments[2].Comparisons.ContainsKey("Goal"), "rename keeps order and times");
        Check(e.RemoveComparison("Target") is null && e.CustomComparisons.SequenceEqual(["Old Goal", "Empty"]) &&
              e.Working.Segments.All(s => !s.Comparisons.ContainsKey("Target")), "delete a comparison");
        var saved = LssFile.Parse(XDocument.Parse(LssFile.Serialize(e.Build()))).Run;
        Check(saved.CustomComparisons.SequenceEqual(["Old Goal", "Empty"]) && saved.Segments[1].Comparisons["Empty"].RealTime == S(130) &&
              saved.Segments[0].Comparisons.GetValueOrDefault("Empty").RealTime is null, "comparisons are saved to .lss");
        Check(e.Undo() && e.CustomComparisons.Contains("Target") && e.Undo() && e.CustomComparisons.Contains("Goal"), "comparison changes undo");
    }

    private static void CopyPaste()
    {
        var e = new RunEditor(Load());
        string copied = e.Copy(0, 2, 1, 4);
        Check(copied == "1:00.000\t1:00.000\t0:55.000\n2:30.000\t1:30.000\t1:20.000\n", $"copy is tab-separated exact text ({copied})");
        Check(e.Copy(3, 2, 3, 2) == "6:00.0000001\n", "copy keeps 100 ns precision");
        Check(e.Paste(0, 5, 1, 5, "1:05\n2:05\n") is null && e.Get(0, EditorColumn.For("Goal")) == S(65) && e.Get(1, EditorColumn.For("Goal")) == S(125),
            "paste a column into a comparison");
        Check(e.Undo() && e.Get(0, EditorColumn.For("Goal")) == S(60), "paste is one undo step");
        Check(e.Paste(0, 4, 3, 4, "1:00") is null && Enumerable.Range(0, 4).All(r => e.Get(r, EditorColumn.BestSegment) == S(60)), "a single value fills the selection");
        e.Undo();
        Check(e.Paste(0, 4, 0, 4, "1:00\tabc") is not null && e.Paste(3, 4, 3, 4, "1\n2") is not null && e.Paste(0, 5, 0, 5, "1\t2") is not null &&
              !e.IsDirty, "invalid or oversized pastes change nothing");
        Check(e.Paste(0, 2, 0, 2, copied) is null && e.Get(1, EditorColumn.SplitTime) == S(150) && !e.IsDirty, "pasting copied values back is no change");
        Check(e.Paste(2, 4, 2, 4, "\n") is null && e.Get(2, EditorColumn.BestSegment) is null, "pasting an empty value clears");
        var before = LssFile.Fingerprint(e.Build());
        Check(e.Paste(0, 0, 0, 0, "Act 1\tFirst\t0:59\nAct 1\tSecond\tbad") is { } mixedError && mixedError.Contains("row 2") && e.Name(0) == "Intro A" &&
              LssFile.Fingerprint(e.Build()) == before, "a mixed name/time paste with an invalid time changes nothing");
        Check(e.Paste(0, 0, 0, 0, "Act 1\tFirst\t0:59\nAct 1\tSecond\t2:31") is null && e.Name(0) == "First" && e.Name(1) == "Second" &&
              e.Get(1, EditorColumn.SplitTime) == S(151) && e.Undo() && e.Name(0) == "Intro A" && e.Get(0, EditorColumn.SplitTime) == S(60),
            "names, groups and times paste together as one undo step");
        Check(e.Copy([3, 1], 1, 2) == "End\t6:00.0000001\nIntro B\t2:30.000\n", "copy of a non-contiguous row selection");
        Check(e.Clear([(0, EditorColumn.Group), (2, EditorColumn.SplitTime)]) is null && e.Group(0) == "" && e.Get(2, EditorColumn.SplitTime) is null &&
              e.Group(1) == "Act 1", "clearing non-contiguous cells");
    }

    private static void Resets()
    {
        var source = Load();
        var e = new RunEditor(source);
        Check(e.ResetPersonalBest() is null && e.Working.Segments.All(s => s.PersonalBestSplitTime == TimePair.Empty) &&
              e.Working.Segments[0].BestSegmentTime.RealTime == S(55), "reset PB (both methods; golds kept)");
        Check(e.ResetBestSegments() is null && e.Working.Segments.All(s => s.BestSegmentTime == TimePair.Empty) &&
              e.SumOfBest(TimingMethod.RealTime) is null, "reset best segments");
        Check(e.ClearSegmentHistory() is null && e.Working.Segments.All(s => s.SegmentHistory.Count == 0) && e.Working.AttemptHistory.Count == 3,
            "clear segment history (attempts kept)");
        e = new RunEditor(source);
        Check(e.ClearAttemptHistory() is null && e.Working.AttemptHistory.Count == 0 && e.Working.Segments.All(s => s.SegmentHistory.Count == 0) &&
              e.Working.AttemptCount == 5 && e.Get(0, EditorColumn.SplitTime) == S(60), "clear attempt history (with its segment history; count and PB kept)");
        Check(e.ResetAttemptCount() is null && e.Working.AttemptCount == 0 && e.SetAttemptCount(-1) is not null && e.SetAttemptCount(12) is null &&
              e.Working.AttemptCount == 12, "attempt count");
        e = new RunEditor(source);
        e.SetIcon(1, "iconblob");
        Check(e.ResetAllTiming() is null, "reset all timing");
        var w = e.Build();
        Check(w.Segments.All(s => s.PersonalBestSplitTime == TimePair.Empty && s.BestSegmentTime == TimePair.Empty && s.SegmentHistory.Count == 0 &&
                                  s.Comparisons.Values.All(c => c == TimePair.Empty)) && w.AttemptHistory.Count == 0 && w.AttemptCount == 0,
            "all timing data removed");
        Check(w.Segments.Select(s => s.Name).SequenceEqual(source.Segments.Select(s => s.Name)) && w.CustomComparisons.SequenceEqual(["Goal"]) &&
              w.Offset == S(-1.5) && w.MetadataXml == source.MetadataXml && w.UnknownXml.SequenceEqual(source.UnknownXml) && w.Segments[1].Icon == "iconblob" &&
              w.GameName == source.GameName, "structure, names, comparison names, offset, metadata, icons and unknown data kept");
        Check(source.Segments[0].PersonalBestSplitTime.RealTime == S(60) && source.AttemptHistory.Count == 3, "the opened run itself is never modified");
        int undo = 0;
        while (e.Undo()) undo++;
        Check(!e.IsDirty && LssFile.Fingerprint(e.Build()) == LssFile.Fingerprint(source), "everything undoes back to the original");
    }

    private static void Structure()
    {
        var source = Load();
        // Move End to the top: segment durations travel with segments; the final time stays.
        var e = new RunEditor(source);
        Check(e.Move([3], 0) is null && e.Name(0) == "End" && e.Get(0, EditorColumn.SplitTime)!.Value.Ticks == S(120).Ticks + 1 &&
              e.Get(3, EditorColumn.SplitTime)!.Value.Ticks == S(360).Ticks + 1 && e.Get(0, EditorColumn.BestSegment) == S(110) &&
              e.Working.Segments[0].SegmentHistory[1].RealTime == S(120) && e.Get(1, EditorColumn.SegmentTime) == S(60) &&
              e.Get(0, EditorColumn.For("Goal")) == S(120) && e.Get(3, EditorColumn.For("Goal")) == S(330), "move carries times, golds and history");
        Check(e.Undo() && LssFile.Fingerprint(e.Build()) == LssFile.Fingerprint(source), "move undoes exactly");
        Check(e.Move([0, 1], 2) is null && e.Name(2) == "Intro A" && e.Name(3) == "Intro B" && e.Group(2) == "Act 1" && e.Group(3) == "Act 1" &&
              e.Build().Segments.Select(s => s.Name).SequenceEqual(["Boss", "End", "-Intro A", "{Act 1}Intro B"]), "multi-row move keeps groups and order");
        Check(e.Move([2, 3], 2) is null && e.CanUndo, "a no-op move is no change");

        // Remove the first segment: its time merges into the next segment.
        e = new RunEditor(source);
        Check(e.Remove([0]) is null && e.Count == 3 && e.Name(0) == "Intro B" && e.Get(0, EditorColumn.SplitTime) == S(150) &&
              e.Working.Segments[0].SegmentHistory.Count == 2 && e.Working.Segments[0].SegmentHistory[1].RealTime == S(152) &&
              e.Working.Segments[0].SegmentHistory[2].RealTime == S(143) && e.Get(0, EditorColumn.BestSegment) == S(143),
            "remove merges history into the next segment and recalculates its gold");
        e.Method = TimingMethod.GameTime;
        Check(e.Get(0, EditorColumn.BestSegment) == S(140), "game-time gold from the PB when there is no history");
        Check(e.Remove([0, 1, 2]) is not null && e.Count == 3, "at least one segment remains");
        Check(e.Remove([2]) is null && e.Count == 2 && e.Name(1) == "Boss", "remove the last segment");
        Check(e.Insert(1) is null && e.Count == 3 && e.Name(1) == "" && e.Get(1, EditorColumn.SplitTime) is null && e.Insert(3, "Credits", "Finale") is null &&
              e.Group(3) == "Finale", "insert empty segments");
        var g = new RunEditor(source);
        Check(g.Insert(1, "Middle") is null && g.Group(1) == "Act 1" && g.Insert(3, "After") is null && g.Group(3) == "", "inserted rows join the section they land in");
        Check(g.Build().Segments.Select(s => s.Name).SequenceEqual(["-Intro A", "-Middle", "{Act 1}Intro B", "After", "Boss", "End"]), "groups encode as subsplits");
        Check(g.SetGroup(4, "Finale") is null && g.SetGroup(5, " Finale ") is null &&
              g.Build().Segments.Select(s => s.Name).TakeLast(2).SequenceEqual(["-Boss", "{Finale}End"]), "grouping existing segments");
        Check(new RunEditor(source).Build().Segments.Select(s => s.Name).SequenceEqual(source.Segments.Select(s => s.Name)), "unchanged names stay verbatim");
    }

    private static void Icons()
    {
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0, (byte)'I', (byte)'E', (byte)'N', (byte)'D', 0xAE, 0x42, 0x60, 0x82];
        string? blob = IconBlob.Encode(png, out var error);
        Check(blob is not null && error is null && blob.StartsWith("AAEAAAD/////AQAAAAAAAAAMAgAAAFFTeXN0ZW0uRHJhd2luZy", StringComparison.Ordinal) &&
              Convert.FromBase64String(blob).AsSpan().IndexOf("System.Drawing.Bitmap"u8) > 0, "icon is LiveSplit's serialised Bitmap form");
        Check(LslFile.ExtractImage(blob) is { Extension: ".png" } image && image.Data.SequenceEqual(png), "the icon image extracts back unchanged");
        Check(IconBlob.Encode("hello"u8.ToArray(), out var e1) is null && e1 is not null && IconBlob.Encode([], out _) is null &&
              IconBlob.Encode([.. png, .. new byte[IconBlob.MaxImageBytes]], out var e2) is null && e2!.Contains("KB"), "non-images and oversized files rejected");
        var e = new RunEditor(Load());
        e.SetIcon(2, blob);
        e.SetGameIcon(blob);
        var saved = LssFile.Parse(XDocument.Parse(LssFile.Serialize(e.Build()))).Run;
        Check(saved.Segments[2].Icon == blob && saved.GameIcon == blob && saved.Segments[0].Icon is null, "icons are saved to .lss");
        Check(e.SetIcon(2, null) is null && e.Icon(2) is null && e.Undo() && e.Icon(2) == blob, "removing an icon undoes");
    }

    private static void RoundTrip()
    {
        var source = Load();
        var e = new RunEditor(source);
        Check(LssFile.Fingerprint(e.Build()) == LssFile.Fingerprint(source), "opening and building without edits is lossless");
        e.SetCellText(1, EditorColumn.SplitTime, "2:29.9999999");
        e.SetName(2, "Boss Fight");
        e.Method = TimingMethod.GameTime;
        e.SetCellText(2, EditorColumn.SplitTime, "3:50");
        var built = e.Build();
        string xml = LssFile.Serialize(built);
        var again = LssFile.Parse(XDocument.Parse(xml)).Run;
        Check(LssFile.Fingerprint(again) == LssFile.Fingerprint(built), "edited run round-trips through .lss");
        Check(xml.Contains("<RealTime>00:02:29.9999999</RealTime>") && xml.Contains("<FutureElement keep=\"yes\">kept</FutureElement>") &&
              xml.Contains("<Platform usesEmulator=\"False\">PC</Platform>") && xml.Contains("<Name>-Intro A</Name>") && xml.Contains("<Name>{Act 1}Intro B</Name>") &&
              xml.Contains("<Name>Boss Fight</Name>"), "LiveSplit text: precision, unknown elements, metadata, subsplit names");
        Check(again.Segments[2].PersonalBestSplitTime == new TimePair(S(240), S(230)) && again.Segments[1].PersonalBestSplitTime.GameTime == S(140),
            "real and game time saved independently");
        var engine = new TimerEngine(again);
        Check(engine.Snapshot().SumOfBestMs == e.SumOfBest(TimingMethod.RealTime)!.Value.TotalMilliseconds, "the timer's Sum of Best matches the editor");
        var clean = new RunEditor(again);
        clean.MarkApplied(again);
        Check(!clean.IsDirty && !clean.TimingChanged, "applied state is clean");
    }

    private static void Performance()
    {
        var run = Run.Create("Big", "Any%", [.. Enumerable.Range(1, 80).Select(i => $"Segment {i}")]);
        for (int i = 0; i < run.Segments.Count; i++)
        {
            run.Segments[i].PersonalBestSplitTime = new TimePair(S(60 * (i + 1)), S(55 * (i + 1)));
            run.Segments[i].BestSegmentTime = new TimePair(S(50), S(45));
            for (int a = 1; a <= 1500; a++) run.Segments[i].SegmentHistory[a] = new TimePair(S(60 + a % 7), S(55 + a % 5));
        }
        var e = new RunEditor(run);
        var sw = Stopwatch.StartNew();
        for (int i = 0; i < 20; i++) e.SetCellText(i, EditorColumn.BestSegment, $"0:{40 + i % 9}.5");
        e.Move([5], 50);
        e.Undo();
        sw.Stop();
        Check(sw.Elapsed < TimeSpan.FromSeconds(4), $"80 segments × 1500 attempts: 22 edits in {sw.ElapsedMilliseconds} ms");
        Console.WriteLine($"run-editor: 80 segments × 1500 attempts, 22 edits in {sw.ElapsedMilliseconds} ms");
    }
}
