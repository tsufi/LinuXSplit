using System.Text.Json.Nodes;
using LinuxSplit.Web;
using LinuxSplit.Configuration;
using System.Xml.Linq;
using LinuxSplit.Layout;
using LinuxSplit.Timing;

/// <summary>
/// Stage D components, checked against values worked out by hand from LiveSplit's formulas. Synthetic runs only.
/// </summary>
internal static class ComponentTests
{
    private static readonly List<string> Failures = [];
    private static void Check(bool ok, string what) { if (!ok) Failures.Add(what); }
    private static TimeSpan S(double s) => TimeSpan.FromSeconds(s);
    private static bool Near(double a, double b, double tolerance = 0.26) => Math.Abs(a - b) <= tolerance;

    internal static int SelfTest()
    {
        Failures.Clear();
        try
        {
            Graph();
            GraphLslRoundTrip();
            PossibleTimeSave();
            RunPrediction();
            Playtime();
            InfoComponents();
            InfoLslRoundTrip();
            DetailedTimer();
            DetailedTimerLsl();
            Counter();
            HotkeyIndicator();
            PbChance();
            SplitColumns();
            SplitColumnsLsl();
            SubsplitColumns();
            CustomVariableColumns();
            SubsplitColumnsLsl();
            Browser().GetAwaiter().GetResult();
        }
        catch (Exception ex) { Failures.Add("unexpected " + ex); }
        if (Failures.Count > 0)
        {
            foreach (var f in Failures) Console.Error.WriteLine($"FAIL: components: {f}");
            return 3;
        }
        Console.WriteLine("PASS: components (Graph: deltas, edge and middle, gridlines, fills, live delta, best segments, flip; " +
            "Possible Time Save and Total (merged segments, live limit), Current Pace / Best Possible Time, Total Playtime, " +
            "Current Comparison, Timing Method, Blank Space, Detailed Timer (segment timer, comparisons, split names, hiding), Counter, Hotkey Indicator, PB Chance (livesplit-core's tests), split columns (start/update/trigger, comparison and timing method overrides, two rows, decimals); LiveSplit import/export).");
        return 0;
    }

    /// <summary>Three segments, Personal Best 1:00 / 2:00 / 3:00 in both timing methods; golds 50 s each.</summary>
    internal static (TimerEngine Engine, ManualTimerClock Clock) Run3(bool start = true)
    {
        var run = Run.Create("Graph Game", "Any%", "A", "B", "C");
        for (int i = 0; i < 3; i++)
        {
            run.Segments[i].PersonalBestSplitTime = new TimePair(S(60 * (i + 1)), S(60 * (i + 1)));
            run.Segments[i].BestSegmentTime = new TimePair(S(50), S(50));
        }
        var clock = new ManualTimerClock();
        var engine = new TimerEngine(run, clock);
        clock.Advance(S(1));
        if (start) engine.Execute(TimerCommand.Start);
        return (engine, clock);
    }

    /// <summary>The value (rightmost cell) and label of a one-row component.</summary>
    private static (string Label, string Value) Info(TimerEngine engine, ManualTimerClock clock, LayoutComponent c)
    {
        var layout = new LayoutDocument { Width = 300, Components = [c] };
        var rows = LayoutEvaluator.Evaluate(layout, engine.Snapshot(), clock.Now.TotalMilliseconds)[0].Rows;
        return (rows[0].Cells[0].Text, rows[0].Cells[^1].Text);
    }

    private static void PossibleTimeSave()
    {
        var single = new PossibleTimeSaveComponent();
        var total = new PossibleTimeSaveComponent { Total = true };
        var (idle, idleClock) = Run3(start: false);
        Check(Info(idle, idleClock, single) == ("Possible Time Save", "-"), $"not running: no possible time save ({Info(idle, idleClock, single)})");
        // Not running: every segment, 60 − 50 = 10 s each.
        Check(Info(idle, idleClock, total) == ("Total Possible Time Save", "30.00"), $"total before the start ({Info(idle, idleClock, total)})");

        var (engine, clock) = Run3();
        Check(Info(engine, clock, single).Value == "10.00", $"first segment: 1:00 − 0:50 ({Info(engine, clock, single).Value})");
        clock.Advance(S(62)); engine.Execute(TimerCommand.Split);
        clock.Advance(S(58)); // 2:00 in: the segment delta is 120 − 120 − (62 − 60) = −2, so only 2 s are left to save
        Check(Info(engine, clock, single).Value == "10.00", "the single value is not limited live (LiveSplit)");
        Check(Info(engine, clock, total).Value == "12.00", $"total: live 2 s + 10 s for the last segment ({Info(engine, clock, total).Value})");
        clock.Advance(S(10)); // now behind on the segment: nothing left of it
        Check(Info(engine, clock, total).Value == "10.00", $"total: a lost segment counts 0 ({Info(engine, clock, total).Value})");
        var best = new PossibleTimeSaveComponent { Comparison = ComparisonNames.BestSegments };
        Check(Info(engine, clock, best) == ("Possible Time Save (Best)", "0.00"), $"against Best Segments: nothing to save ({Info(engine, clock, best)})");
        clock.Advance(S(60)); engine.Execute(TimerCommand.Split);
        clock.Advance(S(60)); engine.Execute(TimerCommand.Split);
        Check(Info(engine, clock, total).Value == "0.00" && Info(engine, clock, single).Value == "-", "finished: total 0, single none");

        // A missing comparison split merges segments: at C, 3:00 − 1:00 − (50 + 50) = 20 s.
        var (merged, mClock) = Run3();
        merged.Run.Segments[1].PersonalBestSplitTime = TimePair.Empty;
        mClock.Advance(S(60)); merged.Execute(TimerCommand.Split);
        mClock.Advance(S(60)); merged.Execute(TimerCommand.Split);
        Check(Info(merged, mClock, single).Value == "20.00", $"segments without a comparison split are merged ({Info(merged, mClock, single).Value})");
        var drop = new PossibleTimeSaveComponent { Decimals = 3, DropDecimals = true };
        Check(Info(merged, mClock, drop).Value == "20.000", "decimals kept below a minute");
    }

    private static void RunPrediction()
    {
        var pace = new RunPredictionComponent();
        var bpt = new RunPredictionComponent { Comparison = ComparisonNames.BestSegments };
        var (idle, idleClock) = Run3(start: false);
        Check(Info(idle, idleClock, pace) == ("Current Pace", "-"), $"no pace before the start ({Info(idle, idleClock, pace)})");
        Check(Info(idle, idleClock, bpt) == ("Best Possible Time", "2:30"), $"best possible time before the start ({Info(idle, idleClock, bpt)})");
        var (engine, clock) = Run3();
        clock.Advance(S(62)); engine.Execute(TimerCommand.Split);
        clock.Advance(S(38)); // 1:40, ahead of 2:00: the last delta (+2) counts
        Check(Info(engine, clock, pace).Value == "3:02", $"pace: 3:00 + 2 ({Info(engine, clock, pace).Value})");
        clock.Advance(S(25)); // 2:05: the live delta +5 is worse
        Check(Info(engine, clock, pace).Value == "3:05", $"pace follows the live delta ({Info(engine, clock, pace).Value})");
        // Against Best Segments (0:50 / 1:40 / 2:30): live 2:05 − 1:40 = +25 beats the last delta 1:02 − 0:50 = +12.
        Check(Info(engine, clock, bpt).Value == "2:55", $"best possible time: 2:30 + 25 ({Info(engine, clock, bpt).Value})");
        Check(Info(engine, clock, new RunPredictionComponent { Comparison = ComparisonNames.AverageSegments }).Label == "Predicted Time" &&
              Info(engine, clock, new RunPredictionComponent { Comparison = "Latest Run" }).Label == "Current Pace (Latest)", "names follow the comparison");
        clock.Advance(S(60)); engine.Execute(TimerCommand.Split);
        clock.Advance(S(10)); engine.Execute(TimerCommand.Split);
        Check(engine.Phase == RunPhase.Ended && Info(engine, clock, pace).Value == "3:15", $"finished: the final time ({Info(engine, clock, pace).Value})");
    }

    private static void Playtime()
    {
        Check(LayoutEvaluator.Playtime(90_061_000, false) == "1d 1:01:01" && LayoutEvaluator.Playtime(90_061_000, true) == "25:01:01" &&
              LayoutEvaluator.Playtime(65_000, false) == "1:05" && LayoutEvaluator.Playtime(65_000, true) == "1:05" && LayoutEvaluator.Playtime(3_725_000, false) == "1:02:05",
            "playtime formats (days, total hours)");
        var c = new TotalPlaytimeComponent();
        var (engine, clock) = Run3();
        Check(Info(engine, clock, c) == ("Total Playtime", "0:00"), $"a new run starts at 0:00 ({Info(engine, clock, c)})");
        clock.Advance(S(100));
        engine.Execute(TimerCommand.Pause);
        clock.Advance(S(500));
        Check(Info(engine, clock, c).Value == "1:40", $"pauses do not count ({Info(engine, clock, c).Value})");
        engine.Execute(TimerCommand.Resume);
        foreach (int seg in new[] { 20, 30, 35 }) { clock.Advance(S(seg)); engine.Execute(TimerCommand.Split); }
        Check(Info(engine, clock, c).Value == "3:05", $"finished attempt: 3:05 ({Info(engine, clock, c).Value})");
        clock.Advance(S(30));
        engine.Execute(TimerCommand.Reset);
        Check(Info(engine, clock, c).Value == "3:05", $"after the reset the attempt is in the history ({Info(engine, clock, c).Value})");
        engine.Execute(TimerCommand.Start);
        clock.Advance(S(10));
        Check(Info(engine, clock, c).Value == "3:15", $"history plus the running attempt ({Info(engine, clock, c).Value})");
    }

    private static void InfoComponents()
    {
        var (engine, clock) = Run3();
        Check(Info(engine, clock, new CurrentComparisonComponent()) == ("Comparing Against", "Personal Best"), "current comparison");
        Check(Info(engine, clock, new CurrentTimingMethodComponent()) == ("Timing Method", "Real Time"), "current timing method");
        var layout = new LayoutDocument { Width = 300, Components = [new BlankSpaceComponent { Height = 37 }] };
        var blank = LayoutEvaluator.Evaluate(layout, engine.Snapshot(), clock.Now.TotalMilliseconds)[0];
        Check(LayoutMetrics.ContentHeight(blank) == 37 && blank.Rows[0].Cells.Count == 0, "blank space is empty and as high as set");
        foreach (string type in LayoutDocument.ComponentTypes)
            Check(ComponentCatalogue.Find(type) is { } info && ComponentCatalogue.Of(LayoutDocument.CreateComponent(type)) == info, $"catalogue entry for {type}");
    }

    private static void InfoLslRoundTrip()
    {
        string xml = """
            <Layout version="1.6.1"><Mode>Vertical</Mode><VerticalWidth>300</VerticalWidth><Settings><TextColor>FFFFFFFF</TextColor></Settings><Components>
              <Component><Path>LiveSplit.PossibleTimeSave.dll</Path><Settings><Version>1.5</Version><OverrideTextColor>True</OverrideTextColor><TextColor>FF112233</TextColor>
                <Accuracy>Tenths</Accuracy><DropDecimals>True</DropDecimals><Comparison>Best Segments</Comparison><Display2Rows>False</Display2Rows><TotalTimeSave>True</TotalTimeSave></Settings></Component>
              <Component><Path>LiveSplit.RunPrediction.dll</Path><Settings><Version>1.4</Version><Accuracy>Hundredths</Accuracy><Comparison>Average Segments</Comparison><Display2Rows>True</Display2Rows></Settings></Component>
              <Component><Path>LiveSplit.TotalPlaytime.dll</Path><Settings><Version>1.6</Version><ShowTotalHours>True</ShowTotalHours></Settings></Component>
              <Component><Path>LiveSplit.CurrentComparison.dll</Path><Settings><Version>1.4</Version></Settings></Component>
              <Component><Path>LiveSplit.BlankSpace.dll</Path><Settings><SpaceHeight>40</SpaceHeight><FutureBlankSetting>1</FutureBlankSetting></Settings></Component>
            </Components></Layout>
            """;
        string dir = Path.Combine(Path.GetTempPath(), $"lxs-components-{Environment.ProcessId}");
        Directory.CreateDirectory(dir);
        try
        {
            string path = Path.Combine(dir, "info.lsl");
            File.WriteAllText(path, xml);
            var (doc, report) = LslFile.Import(path, Path.Combine(dir, "assets"));
            Check(doc.Components is [PossibleTimeSaveComponent { Total: true, Decimals: 1, DropDecimals: true, Comparison: "Best Segments", TextColor: "#FF112233" },
                    RunPredictionComponent { Decimals: 2, Comparison: "Average Segments" }, TotalPlaytimeComponent { ShowTotalHours: true },
                    CurrentComparisonComponent, BlankSpaceComponent { Height: 40 }],
                $"info components imported ({string.Join(", ", doc.Components.Select(c => c.GetType().Name))})");
            Check(!report.Warnings.Any(w => w.Contains("two-row") || w.Contains("not supported;")) && doc.Components[1] is RunPredictionComponent { TwoRows: true } &&
                  doc.Components[0] is PossibleTimeSaveComponent { TwoRows: false }, $"two rows imported, nothing reported ({string.Join(" | ", report.Warnings)})");
            var (exported, _) = LslFile.Export(doc);
            var diff = LayoutTests.XmlDifferences(XElement.Parse(xml), XElement.Parse(exported[exported.IndexOf('<', 1)..]));
            Check(diff.Count == 0, $"unchanged export reproduces the file ({string.Join("; ", diff.Take(5))})");
            ((RunPredictionComponent)doc.Components[1]).Comparison = "Personal Best";
            ((BlankSpaceComponent)doc.Components[4]).Height = 10;
            var fresh = new LayoutDocument { Width = 300, Components = [new TotalPlaytimeComponent(), new PossibleTimeSaveComponent()] };
            string edited = LslFile.Export(doc).Xml, created = LslFile.Export(fresh).Xml;
            Check(edited.Contains("<Comparison>Personal Best</Comparison>") && edited.Contains("<SpaceHeight>10</SpaceHeight>") && edited.Contains("<FutureBlankSetting>1</FutureBlankSetting>"),
                "edited values are written, unknown settings kept");
            Check(created.Contains("LiveSplit.TotalPlaytime.dll") && created.Contains("<ShowTotalHours>False</ShowTotalHours>") &&
                  created.Contains("LiveSplit.PossibleTimeSave.dll") && created.Contains("<TotalTimeSave>False</TotalTimeSave>"), "new components export as LiveSplit components");
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    private static LayoutRow DetailedRow(TimerEngine engine, ManualTimerClock clock, DetailedTimerComponent c)
    {
        var layout = new LayoutDocument { Width = 300, Components = [c] };
        var rows = LayoutEvaluator.Evaluate(layout, engine.Snapshot(), clock.Now.TotalMilliseconds)[0].Rows;
        Check(rows.Count == 1 && rows[0].Detailed is not null && rows[0].Cells.Count == 7, "detailed timer: one row with seven cells");
        return rows[0];
    }

    private static string Texts(LayoutRow row) => string.Join("|", row.Cells.Select(c => c.Text));

    private static void DetailedTimer()
    {
        var c = new DetailedTimerComponent();
        var (idle, idleClock) = Run3(start: false);
        var row = DetailedRow(idle, idleClock, c);
        // 75 px: 60 % for the timer (45 px, digits 43.75 px), 40 % for two comparison lines of 15 px.
        Check(row.Detailed == new LayoutDetailedTimer(45, 15, 15) && Near(row.Cells[1].FontSize, 43.75, 0.01) && Near(row.Cells[6].FontSize, 29.17, 0.01),
            $"heights and timer sizes ({row.Detailed}, {row.Cells[1].FontSize}, {row.Cells[6].FontSize})");
        Check(Texts(row) == "|0.00|||||0.00", $"before the start only the timers show ({Texts(row)})");

        var (engine, clock) = Run3();
        clock.Advance(S(62)); engine.Execute(TimerCommand.Split);
        clock.Advance(S(38));
        row = DetailedRow(engine, clock, c);
        // Segment B: PB 2:00 − 1:00 = 1:00, best 0:50; 38 s into the segment.
        Check(Texts(row) == "|1:40.00|PB:|1:00.00|Best:|50.00|38.00", $"timer, comparisons and segment timer ({Texts(row)})");
        Check(row.Cells[6].Live is { OffsetMs: 62_000, Game: false } && row.Cells[1].Live is { OffsetMs: 0 }, "displays animate both timers (segment from the last split)");
        var hidden = DetailedRow(engine, clock, new DetailedTimerComponent { Comparison2 = ComparisonNames.PersonalBest });
        Check(hidden.Detailed == new LayoutDetailedTimer(45, 30, 0) && Texts(hidden) == "|1:40.00|PB:|1:00.00|||38.00",
            $"the same comparison twice is shown once, on the whole lower part ({hidden.Detailed}; {Texts(hidden)})");
        clock.Advance(S(20)); engine.Execute(TimerCommand.Split);
        clock.Advance(S(65)); engine.Execute(TimerCommand.Split);
        row = DetailedRow(engine, clock, c);
        Check(Texts(row) == "|3:05.00|PB:|1:00.00|Best:|50.00|1:05.00" && row.Cells[6].Live is { OffsetMs: 120_000 },
            $"finished: the last segment stays ({Texts(row)})");

        // The comparison times use the component's timing method (LiveSplit): game times differ from real times here.
        var (gameEngine, gameClock) = Run3();
        for (int i = 0; i < 3; i++)
        {
            gameEngine.Run.Segments[i].PersonalBestSplitTime = new TimePair(S(60 * (i + 1)), S(40 * (i + 1)));
            gameEngine.Run.Segments[i].BestSegmentTime = new TimePair(S(50), S(30));
        }
        gameEngine.Execute(TimerCommand.Reset);
        gameClock.Advance(S(1)); // past the repeat guard of the first Start
        gameEngine.Execute(TimerCommand.Start);
        string Comparisons(TimerSource source) => string.Join("|", DetailedRow(gameEngine, gameClock, new DetailedTimerComponent { Source = source }).Cells.Skip(2).Take(4).Select(x => x.Text));
        Check(Comparisons(TimerSource.RealTime) == "PB:|1:00.00|Best:|50.00" && Comparisons(TimerSource.GameTime) == "PB:|40.00|Best:|30.00",
            $"detailed timer comparisons in its own timing method ({Comparisons(TimerSource.RealTime)} / {Comparisons(TimerSource.GameTime)})");

        var run = Run.Create("Names", "Any%", "-Intro", "{Act 1} Boss", "End");
        var namesClock = new ManualTimerClock();
        var names = new TimerEngine(run, namesClock);
        names.Execute(TimerCommand.Start);
        var named = new DetailedTimerComponent { ShowSplitName = true };
        string first = DetailedRow(names, namesClock, named).Cells[0].Text;
        namesClock.Advance(S(5)); names.Execute(TimerCommand.Split);
        string second = DetailedRow(names, namesClock, named).Cells[0].Text;
        Check(first == "Intro" && second == "Boss", $"split names without subsplit prefix or section ({first}, {second})");
    }

    private static void Counter()
    {
        var (engine, clock) = Run3();
        var a = new CounterComponent { Label = "Deaths", InitialValue = 3 };
        var b = new CounterComponent { Label = "Resets" };
        var layout = new LayoutDocument { Width = 300, Components = [a, new TimerComponent(), b] };
        string Values(IReadOnlyList<int>? counters) => string.Join(",", LayoutEvaluator.Evaluate(layout, engine.Snapshot(), clock.Now.TotalMilliseconds, counters: counters)
            .Where(e => e.Component is CounterComponent).Select(e => e.Rows[0].Cells[0].Text + "=" + e.Rows[0].Cells[^1].Text));
        Check(Values(null) == "Deaths=3,Resets=0" && Values([10, -2]) == "Deaths=10,Resets=-2" && Values([7]) == "Deaths=7,Resets=0",
            $"counter values by position, initial values otherwise ({Values(null)} / {Values([10, -2])})");

        string xml = """
            <Layout version="1.6.1"><Mode>Vertical</Mode><VerticalWidth>300</VerticalWidth><Settings><TextColor>FFFFFFFF</TextColor></Settings><Components>
              <Component><Path>LiveSplit.Counter.dll</Path><Settings><Version>1.0</Version><GlobalHotkeysEnabled>False</GlobalHotkeysEnabled><OverrideTextColor>False</OverrideTextColor>
                <CounterTextColor>FFFFFFFF</CounterTextColor><CounterValueColor>FFFFFFFF</CounterValueColor><BackgroundColor>00FFFFFF</BackgroundColor><BackgroundColor2>00FFFFFF</BackgroundColor2>
                <BackgroundGradient>Plain</BackgroundGradient><CounterText>Deaths:</CounterText><InitialValue>2</InitialValue><Increment>3</Increment>
                <IncrementKey>Add</IncrementKey><DecrementKey>Subtract</DecrementKey><ResetKey>None</ResetKey></Settings></Component>
            </Components></Layout>
            """;
        string dir = Path.Combine(Path.GetTempPath(), $"lxs-counter-{Environment.ProcessId}");
        Directory.CreateDirectory(dir);
        try
        {
            string path = Path.Combine(dir, "counter.lsl");
            File.WriteAllText(path, xml);
            var (doc, report) = LslFile.Import(path, Path.Combine(dir, "assets"));
            Check(doc.Components is [CounterComponent { Label: "Deaths:", InitialValue: 2, Increment: 3, UseHotkeys: true }], "counter imported");
            Check(report.Describe().Contains("increase: Add, decrease: Subtract") && report.Describe().Contains("Settings → Hotkeys"), $"its keys are reported, not taken over ({report.Describe()})");
            var (exported, _) = LslFile.Export(doc);
            var diff = LayoutTests.XmlDifferences(XElement.Parse(xml), XElement.Parse(exported[exported.IndexOf('<', 1)..]));
            Check(diff.Count == 0, $"unchanged counter export reproduces the file ({string.Join("; ", diff.Take(5))})");
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    // livesplit-core's analysis::pb_chance tests (commit 79c90d3), with its test helpers: game time, splits at given times.
    private static TimerEngine PbTimer(params string[] names) => new(Run.Create("PB Chance", "Any%", names), new ManualTimerClock());

    /// <summary>Real time passes between commands (the engine ignores repeated presses within the same instant).</summary>
    private static void Tick(TimerEngine t) => ((ManualTimerClock)t.Clock).Advance(S(1));

    private static void PbStart(TimerEngine t)
    {
        t.Execute(TimerCommand.SetTimingMethod, method: TimingMethod.GameTime);
        Tick(t);
        t.Execute(TimerCommand.Start);
        t.Execute(TimerCommand.InitializeGameTime);
        t.Execute(TimerCommand.PauseGameTime);
        t.Execute(TimerCommand.SetGameTime, value: TimeSpan.Zero);
    }

    private static void PbProgress(TimerEngine t, params double[] splits)
    {
        foreach (double split in splits)
        {
            t.Execute(TimerCommand.SetGameTime, value: S(split));
            Tick(t);
            t.Execute(TimerCommand.Split);
        }
    }

    private static void PbRun(TimerEngine t, params double[] splits)
    {
        PbStart(t);
        PbProgress(t, splits);
        Tick(t);
        t.Execute(TimerCommand.Reset);
    }

    private static int Chance(TimerEngine t) => (int)Math.Round(t.Snapshot().PbChance * 100);

    private static void PbChance()
    {
        var t = PbTimer("A");
        Check(Chance(t) == 100, "PB chance: 100 % without any times");
        t = PbTimer("A", "B");
        PbRun(t, 10); PbRun(t, 8); PbRun(t, 12);
        Check(Chance(t) == 100, $"PB chance: 100 % with history but no PB ({Chance(t)})");
        t = PbTimer("A");
        PbRun(t, 10); PbRun(t, 8); PbRun(t, 12);
        PbStart(t); PbProgress(t, 7);
        Check(t.Phase == RunPhase.Ended && Chance(t) == 100, $"PB chance: 100 % when the PB has just been beaten ({Chance(t)})");
        t = PbTimer("A");
        PbRun(t, 10); PbRun(t, 8); PbRun(t, 12);
        PbStart(t); PbProgress(t, 9);
        Check(t.Phase == RunPhase.Ended && Chance(t) == 0, $"PB chance: 0 % when it has not been beaten ({Chance(t)})");
        t = PbTimer("A");
        PbRun(t, 10);
        Check(Chance(t) == 50, $"PB chance: 50 % after one run ({Chance(t)})");
        t = PbTimer("A");
        PbRun(t, 10); PbRun(t, 20);
        Check(Chance(t) == 0, $"PB chance: 0 % if the PB is optimal ({Chance(t)})");
        foreach (var (split, expected) in new[] { (5.0, 100), (15.0, 0), (11.0, 50) })
        {
            t = PbTimer("A", "B");
            PbRun(t, 11, 20);
            PbStart(t); PbProgress(t, split);
            Check(Chance(t) == expected, $"PB chance after one run, split at {split}: {expected} % ({Chance(t)})");
        }
        foreach (var (split, above) in new[] { (10.5, false), (8.5, true) })
        {
            t = PbTimer("A", "B");
            foreach (double second in new[] { 28.0, 27, 26, 25, 24 }) PbRun(t, 20, second);
            PbRun(t, 10, 15);
            PbStart(t); PbProgress(t, split);
            int c = Chance(t);
            Check(c > 0 && c < 100 && (above ? c > 50 : c < 50), $"PB chance {(above ? "above" : "below")} 50 % at {split} ({c})");
        }
        t = PbTimer("A", "B");
        PbRun(t, 20, 26); PbRun(t, 20, 26); PbRun(t, 10, 15); PbRun(t, 20, 24); PbRun(t, 20, 24);
        PbStart(t); PbProgress(t, 10);
        Check(Chance(t) is > 50 and < 100, $"PB chance prefers recent history ({Chance(t)})");
        t = PbTimer("A", "B");
        PbRun(t, 10, 16); PbRun(t, 8, 19); PbRun(t, 12, 20);
        PbStart(t); PbProgress(t, 7);
        t.Execute(TimerCommand.SetGameTime, value: S(21));
        Check(Chance(t) == 0 && t.Snapshot().PbChanceLive == false, $"PB chance: 0 % once the PB is out of reach ({Chance(t)})");
        Check(LayoutEvaluator.PbChanceText(0.4249) == "42.5%" && LayoutEvaluator.PbChanceText(1) == "100.0%" && LayoutEvaluator.PbChanceText(0) == "0.0%", "PB chance text");
    }

    private static void HotkeyIndicator()
    {
        var (engine, clock) = Run3();
        var layout = new LayoutDocument { Width = 300, Components = [new HotkeyIndicatorComponent { Height = 4 }] };
        LayoutRow Bar(bool on) => LayoutEvaluator.Evaluate(layout, engine.Snapshot(), clock.Now.TotalMilliseconds, globalHotkeys: on)[0].Rows[0];
        Check(Bar(true) is { SeparatorThickness: 4 } on && on.Highlight == new LayoutColor(255, 41, 204, 84) && Bar(false).Highlight == new LayoutColor(255, 204, 55, 41),
            "hotkey indicator: green while global hotkeys are on, red while off, 4 px");
        string xml = """
            <Layout version="1.6.1"><Mode>Vertical</Mode><VerticalWidth>300</VerticalWidth><Settings><TextColor>FFFFFFFF</TextColor></Settings><Components>
              <Component><Path>LiveSplit.HotkeyIndicator.dll</Path><Settings><HotkeysOnColor>FF00FF00</HotkeysOnColor><HotkeysOffColor>FFFF0000</HotkeysOffColor>
                <IndicatorHeight>5</IndicatorHeight><IndicatorWidth>3</IndicatorWidth></Settings></Component>
            </Components></Layout>
            """;
        string dir = Path.Combine(Path.GetTempPath(), $"lxs-indicator-{Environment.ProcessId}");
        Directory.CreateDirectory(dir);
        try
        {
            string path = Path.Combine(dir, "indicator.lsl");
            File.WriteAllText(path, xml);
            var (doc, _) = LslFile.Import(path, Path.Combine(dir, "assets"));
            Check(doc.Components is [HotkeyIndicatorComponent { Height: 5, OnColor: "#FF00FF00", OffColor: "#FFFF0000" }], "hotkey indicator imported");
            var (exported, _) = LslFile.Export(doc);
            var diff = LayoutTests.XmlDifferences(XElement.Parse(xml), XElement.Parse(exported[exported.IndexOf('<', 1)..]));
            Check(diff.Count == 0, $"unchanged hotkey indicator export reproduces the file ({string.Join("; ", diff.Take(5))})");
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    private static void DetailedTimerLsl()
    {
        string xml = """
            <Layout version="1.6.1"><Mode>Vertical</Mode><VerticalWidth>300</VerticalWidth><Settings><TextColor>FFFFFFFF</TextColor></Settings><Components>
              <Component><Path>LiveSplit.DetailedTimer.dll</Path><Settings><Version>1.5</Version><Height>80</Height><Width>200</Width><SegmentTimerSizeRatio>50</SegmentTimerSizeRatio>
                <TimerShowGradient>False</TimerShowGradient><OverrideTimerColors>True</OverrideTimerColors><SegmentTimerShowGradient>True</SegmentTimerShowGradient>
                <TimerFormat>1.23</TimerFormat><SegmentTimerFormat>0:01.2</SegmentTimerFormat><SegmentTimesAccuracy>Tenths</SegmentTimesAccuracy>
                <TimerColor>FF112233</TimerColor><SegmentTimerColor>FFAAAAAA</SegmentTimerColor><SegmentLabelsColor>FFFFFFFF</SegmentLabelsColor><SegmentTimesColor>FFEEEEEE</SegmentTimesColor>
                <DisplayIcon>False</DisplayIcon><IconSize>40</IconSize><ShowSplitName>True</ShowSplitName><SplitNameColor>FFFFFFFF</SplitNameColor>
                <BackgroundColor>00FFFFFF</BackgroundColor><BackgroundColor2>00FFFFFF</BackgroundColor2><BackgroundGradient>Plain</BackgroundGradient>
                <Comparison>Current Comparison</Comparison><Comparison2>Best Segments</Comparison2><HideComparison1>False</HideComparison1><HideComparison>True</HideComparison>
                <TimingMethod>Game Time</TimingMethod><DecimalsSize>35</DecimalsSize><SegmentTimerDecimalsSize>40</SegmentTimerDecimalsSize></Settings></Component>
            </Components></Layout>
            """;
        string dir = Path.Combine(Path.GetTempPath(), $"lxs-detailed-{Environment.ProcessId}");
        Directory.CreateDirectory(dir);
        try
        {
            string path = Path.Combine(dir, "detailed.lsl");
            File.WriteAllText(path, xml);
            var (doc, report) = LslFile.Import(path, Path.Combine(dir, "assets"));
            Check(doc.Components is [DetailedTimerComponent { Height: 80, SegmentTimerRatio: 50, ShowGradient: false, OverrideColor: true, Color: "#FF112233",
                    Decimals: 2, SegmentDecimals: 1, SegmentFormat: TimeDigits.Minutes, SegmentTimesDecimals: 1, ShowSplitName: true, HideComparison2: true,
                    Source: TimerSource.GameTime, SegmentTimesColor: "#FFEEEEEE", DecimalsScale: 0.7, SegmentDecimalsScale: 0.8 }],
                $"detailed timer imported ({string.Join(", ", doc.Components.Select(c => c.GetType().Name))})");
            Check(!report.Warnings.Any(w => w.Contains("Detailed")), $"nothing to report ({string.Join(" | ", report.Warnings)})");
            var (exported, _) = LslFile.Export(doc);
            var diff = LayoutTests.XmlDifferences(XElement.Parse(xml), XElement.Parse(exported[exported.IndexOf('<', 1)..]));
            Check(diff.Count == 0, $"unchanged export reproduces the file ({string.Join("; ", diff.Take(5))})");
            var d = (DetailedTimerComponent)doc.Components[0];
            d.HideComparison2 = false;
            d.Comparison2 = "Average Segments";
            string edited = LslFile.Export(doc).Xml;
            Check(edited.Contains("<HideComparison>False</HideComparison>") && edited.Contains("<Comparison2>Average Segments</Comparison2>") && edited.Contains("<IconSize>40</IconSize>"),
                "edited values are written, unknown ones kept");
            string created = LslFile.Export(new LayoutDocument { Width = 300, Components = [new DetailedTimerComponent()] }).Xml;
            Check(created.Contains("LiveSplit.DetailedTimer.dll") && created.Contains("<SegmentTimerSizeRatio>40</SegmentTimerSizeRatio>") && created.Contains("<SegmentLabelsFont>"),
                "a new Detailed Timer exports with LiveSplit's settings, fonts included");
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    private sealed class Source(TimerEngine engine, LayoutDocument active) : IDisplaySource
    {
        public TimerDisplayState State() => engine.Snapshot();
        public double NowMs => engine.Clock.Now.TotalMilliseconds;
        public LayoutDocument? Layout(string spec) => spec == "active" ? active : null;
        public AutosplitterInfo? Autosplitter => null;
        public IReadOnlySet<int>? ToggledSections => null;
        public LayoutIcons? Icons => null;
    }

    /// <summary>The web display draws the Graph (SVG) and places the Detailed Timer's cells like the desktop does.</summary>
    private static async Task Browser()
    {
        if (BrowserShot.FindBrowser() is null) { Console.WriteLine("SKIP: components browser rendering (no Chromium-based browser installed)"); return; }
        string dir = Path.Combine(Path.GetTempPath(), $"lxs-components-web-{Environment.ProcessId}");
        Directory.CreateDirectory(dir);
        var (engine, clock) = Run3();
        clock.Advance(S(62)); engine.Execute(TimerCommand.Split);
        clock.Advance(S(38));
        var layout = new LayoutDocument { Width = 320, Components = [new DetailedTimerComponent(), new GraphComponent(), new RunPredictionComponent()] };
        var settings = new WebServerSettings { Port = WebTransparencyTests.FreePortPair() };
        var display = new WebDisplay { Name = "Components", Layout = "active", Fps = 30 };
        settings.Displays.Add(display);
        var server = new DisplayServer(new Source(engine, layout), () => settings, new ThemeStore(Path.Combine(dir, "themes")));
        server.Start();
        try
        {
            await using var b = await BrowserShot.Open(400, 400);
            await b.Navigate(server.DisplayUrl(display));
            await Task.Delay(1500);
            var result = await b.Evaluate("""
                (async () => {
                  const row = document.querySelector(".lxs-detailed");
                  const r = [...row.children].map(e => e.getBoundingClientRect());
                  const box = row.getBoundingClientRect(), seg = row.children[6];
                  const t1 = seg.textContent; await new Promise(res => setTimeout(res, 250)); const t2 = seg.textContent;
                  const svg = document.querySelector(".lxs-graph svg");
                  return JSON.stringify({
                    texts: [...row.children].map(e => e.textContent),
                    timerRight: box.right - r[1].right, segRight: box.right - r[6].right, timerMid: (r[1].top + r[1].bottom) / 2 - box.top, segMid: (r[6].top + r[6].bottom) / 2 - box.top,
                    linesOrdered: r[2].top < r[4].top, timesAfterLabels: r[3].left - Math.max(r[2].right, r[4].right), timesAligned: Math.abs(r[3].left - r[5].left),
                    height: box.height, moving: t1 !== t2, graph: svg ? svg.querySelectorAll("line").length : 0,
                  });
                })()
                """);
            var j = JsonNode.Parse((string)result!)!;
            var texts = j["texts"]!.AsArray().Select(t => (string?)t).ToList();
            Check(texts.Count == 7 && texts[2] == "PB:" && texts[3] == "1:00.00" && texts[4] == "Best:" && texts[5] == "50.00", $"browser: detailed timer texts ({j["texts"]})");
            Check(Math.Abs((double)j["timerRight"]!) < 8 && Math.Abs((double)j["segRight"]!) < 8 && Math.Abs((double)j["timerMid"]! - 22.5) < 2 && Math.Abs((double)j["segMid"]! - 60) < 2,
                $"browser: both timers at the right, centred in the upper 45 px and the lower 30 px ({j})");
            Check((bool?)j["linesOrdered"] == true && (double)j["timesAfterLabels"]! >= 8 && (double)j["timesAligned"]! < 1, $"browser: comparison lines, times after the labels ({j})");
            Check(Math.Abs((double)j["height"]! - 75) < 1 && (bool?)j["moving"] == true, $"browser: 75 px high, segment timer running ({j["height"]}, {j["moving"]})");
            Check((int?)j["graph"] > 2, $"browser: the graph is drawn ({j["graph"]} lines)");
        }
        finally
        {
            server.Dispose();
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    private static LayoutGraph GraphOf(TimerEngine engine, ManualTimerClock clock, GraphComponent g)
    {
        var layout = new LayoutDocument { Width = 300, Components = [g] };
        var rows = LayoutEvaluator.Evaluate(layout, engine.Snapshot(), clock.Now.TotalMilliseconds)[0].Rows;
        Check(rows.Count == 3 && rows[0].SeparatorThickness == 1 && rows[2].SeparatorThickness == 1 && rows[1].Height == g.Height, "graph rows: line, graph, line");
        return rows[1].Graph!;
    }

    private static void Graph()
    {
        // Finished run 62 / 115 / 185 s against 60 / 120 / 180: deltas +2, −5, +5 (max 5, min −5, total −10).
        var (engine, clock) = Run3();
        foreach (double seg in new[] { 62, 53, 70 }) { clock.Advance(S(seg)); engine.Execute(TimerCommand.Split); }
        var g = GraphOf(engine, clock, new GraphComponent { IsLiveGraph = false });
        // edge = 200 / (10000 + 400) × (120 − 10) + 5 = 7.1154; middle = 0.5 × (60 − 7.1154) × 2 + 7.1154 = 60.
        Check(Near(g.Middle, 60) && g.Height == 120 && g.NominalWidth == 300, $"middle line ({g.Middle})");
        // Points: x = split / 185 s × 300; y = (d − 5000) / −10000 × 105.769 + 7.115.
        var expected = new (double X, double Y)[] { (300, 7.12), (186.49, 112.88), (100.54, 38.85), (0, 60) };
        Check(g.Lines.Count == 3 && g.Lines.All(l => l.Dot), $"three lines with points ({g.Lines.Count})");
        for (int i = 0; i < Math.Min(3, g.Lines.Count); i++)
            Check(Near(g.Lines[i].From.X, expected[i].X) && Near(g.Lines[i].From.Y, expected[i].Y) && Near(g.Lines[i].To.X, expected[i + 1].X) && Near(g.Lines[i].To.Y, expected[i + 1].Y),
                  $"line {i}: {g.Lines[i].From} → {g.Lines[i].To}");
        // Gridlines: 1 s × 6ⁿ until fewer than width/20: 36 s → every 58.38 px; vertical step 6 s = 63.46 px → lines at 59 and 60.
        Check(g.GridX.Count == 5 && Near(g.GridX[0], 58.38) && Near(g.GridX[4], 291.89), $"vertical gridlines ({string.Join(", ", g.GridX)})");
        Check(g.GridY.SequenceEqual([59.0, 60.0]), $"horizontal gridlines ({string.Join(", ", g.GridY)})");
        // Fills: crossing the middle at 125.1 and 243.2 px; behind, ahead, behind.
        var white50 = new LayoutColor(50, 255, 255, 255);
        Check(g.Fills.Count == 4 && g.Fills.All(f => f.Color == white50), $"four complete fills ({g.Fills.Count})");
        if (g.Fills.Count == 4)
            Check(Near(g.Fills[1].Points[^1].X, 125.1) && Near(g.Fills[2].Points[^1].X, 243.24) && Near(g.Fills[3].Points[1].X, 300) && Near(g.Fills[3].Points[1].Y, 7.12),
                  "fills cross the middle line where the graph does");
        Check(g.Behind == new LayoutColor(255, 115, 40, 40) && g.Ahead == new LayoutColor(255, 40, 115, 52) && g.Shadow == new LayoutColor(0x38, 0, 0, 0), "LiveSplit's default colours");

        // Flipped: same picture upside down.
        var flipped = GraphOf(engine, clock, new GraphComponent { IsLiveGraph = false, FlipGraph = true });
        Check(Near(flipped.Middle, 60) && Near(flipped.Lines[0].From.Y, 120 - 7.12) && flipped.ShadowDirection == -1 && flipped.GridY.SequenceEqual([61.0, 60.0]), "flipped graph");

        // Best segments: segment B (53 s) is not below the 50 s gold, A and C are not either; a 45 s segment is.
        var (e2, c2) = Run3();
        foreach (double seg in new[] { 62, 45, 70 }) { c2.Advance(S(seg)); e2.Execute(TimerCommand.Split); }
        var gold = GraphOf(e2, c2, new GraphComponent { IsLiveGraph = false, ShowBestSegments = true });
        var goldColor = new LayoutColor(255, 216, 175, 31);
        Check(gold.Lines.Count == 3 && gold.Lines[1].Color == goldColor && gold.Lines[0].Color != goldColor && gold.Lines[2].Color != goldColor,
              $"the gold segment's line is gold ({string.Join(", ", gold.Lines.Select(l => l.Color))})");
        var plain = GraphOf(e2, c2, new GraphComponent { IsLiveGraph = false });
        Check(plain.Lines.All(l => l.Color != goldColor), "no gold without Show best segments");

        // Live graph, behind: 62 s split, now 130 s into B (comparison 120 s): live delta +10 s at the right edge.
        var (e3, c3) = Run3();
        c3.Advance(S(62)); e3.Execute(TimerCommand.Split);
        c3.Advance(S(68));
        var live = GraphOf(e3, c3, new GraphComponent());
        // total = −10 s (max 10, min 0): edge 7.1154, middle = −(10000/−10000) × 105.769 + 7.115 = 112.88.
        Check(live.Lines.Count == 2 && Near(live.Lines[0].From.X, 300) && !live.Lines[0].Dot && Near(live.Lines[0].From.Y, 7.12) &&
              Near(live.Lines[0].To.X, 62.0 / 130 * 300) && live.Lines[1].Dot, $"live delta at the right edge, without a point ({string.Join(" | ", live.Lines)})");
        Check(Near(live.Middle, 112.88) && live.Fills.Any(f => f.Color == new LayoutColor(25, 255, 255, 255)), "the live piece uses the partial fill colour");
        // Live graph, ahead: now 100 s into B: no live delta, the graph ends at the last split and spans the current time.
        var (e4, c4) = Run3();
        c4.Advance(S(62)); e4.Execute(TimerCommand.Split);
        c4.Advance(S(38));
        var ahead = GraphOf(e4, c4, new GraphComponent());
        Check(ahead.Lines.Count == 1 && Near(ahead.Lines[0].From.X, 62.0 / 100 * 300), $"ahead: no live delta; x scales to the current time ({string.Join(" | ", ahead.Lines)})");
        // Not running: an empty graph with the background only.
        var (e5, c5) = (new TimerEngine(Run3().Engine.Run), new ManualTimerClock());
        var idle = GraphOf(e5, c5, new GraphComponent());
        Check(idle.Lines.Count == 0 && idle.GridX.Count == 0 && Near(idle.Middle, 60), "not running: background only");
        // Game time uses game-time deltas; a missing comparison falls back to the current one.
        var (e6, c6) = Run3();
        e6.Execute(TimerCommand.SetTimingMethod, method: TimingMethod.GameTime);
        e6.Execute(TimerCommand.InitializeGameTime);
        c6.Advance(S(62)); e6.Execute(TimerCommand.Split);
        var gt = GraphOf(e6, c6, new GraphComponent { IsLiveGraph = false, Comparison = "No Such Comparison" });
        Check(gt.Lines.Count == 1 && Near(gt.Lines[0].From.X, 300), $"game time graph, unknown comparison falls back ({gt.Lines.Count})");
        // Unchanged input gives an equal key (web displays only get visible changes).
        Check(GraphOf(engine, clock, new GraphComponent { IsLiveGraph = false }).Key() == g.Key(), "stable graph key");
    }

    private static void GraphLslRoundTrip()
    {
        string lsl = """
            <?xml version="1.0" encoding="UTF-8"?>
            <Layout version="1.6.1"><Mode>Vertical</Mode><X>0</X><Y>0</Y><VerticalWidth>300</VerticalWidth><VerticalHeight>400</VerticalHeight><HorizontalWidth>-1</HorizontalWidth><HorizontalHeight>-1</HorizontalHeight>
            <Settings><TextColor>FFFFFFFF</TextColor><BackgroundColor>FF0F0F0F</BackgroundColor></Settings>
            <Components>
              <Component><Path>LiveSplit.Graph.dll</Path><Settings><Version>1.4</Version><Height>150</Height><Width>200</Width>
                <BehindGraphColor>FF800000</BehindGraphColor><AheadGraphColor>FF008000</AheadGraphColor><GridlinesColor>50000000</GridlinesColor>
                <PartialFillColor>20FFFFFF</PartialFillColor><CompleteFillColor>40FFFFFF</CompleteFillColor>
                <GraphColor>FFFFFF00</GraphColor><ShadowsColor>38000000</ShadowsColor><GraphLinesColor>FF00FFFF</GraphLinesColor>
                <LiveGraph>False</LiveGraph><FlipGraph>True</FlipGraph><Comparison>Best Segments</Comparison><ShowBestSegments>True</ShowBestSegments>
                <GraphGoldColor>FFFFD700</GraphGoldColor><FutureSetting>kept</FutureSetting></Settings></Component>
            </Components></Layout>
            """;
        string dir = Path.Combine(Path.GetTempPath(), "lxs-component-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string file = Path.Combine(dir, "graph.lsl");
        File.WriteAllText(file, lsl.Trim());
        LayoutDocument doc;
        ImportReport report;
        try { (doc, report) = LslFile.Import(file, Path.Combine(dir, "assets"), "graph"); }
        finally { Directory.Delete(dir, recursive: true); }
        var g = doc.Components.OfType<GraphComponent>().SingleOrDefault();
        Check(g is { IsLiveGraph: false, FlipGraph: true, ShowBestSegments: true, Comparison: "Best Segments", GraphColor: "#FFFFFF00", GraphLinesColor: "#FF00FFFF",
                     BehindGraphColor: "#FF800000", PartialFillColorAhead: "#20FFFFFF", PartialFillColorBehind: "#20FFFFFF", CompleteFillColorAhead: "#40FFFFFF" },
              "Graph imported with its settings (version 1.4 shared fill colours)");
        Check(g is not null && Math.Abs(g.Height / doc.LiveSplitScale - 150) < 1, $"graph height keeps LiveSplit's proportion ({g?.Height}, scale {doc.LiveSplitScale})");
        Check(!report.Warnings.Any(w => w.Contains("Graph")), "no unsupported warning for the Graph");
        var (xml, limits) = LslFile.Export(doc);
        var settings = XDocument.Parse(xml).Descendants("Component").Single().Element("Settings")!;
        Check((string?)settings.Element("FutureSetting") == "kept" && (string?)settings.Element("LiveGraph") == "False" && (string?)settings.Element("Comparison") == "Best Segments" &&
              (string?)settings.Element("GraphColor") == "FFFFFF00", "export keeps unknown settings and writes the graph's values");
        Check(Math.Abs(double.Parse((string?)settings.Element("Height") ?? "0", System.Globalization.CultureInfo.InvariantCulture) - 150) < 1, "exported height in LiveSplit units");
        g!.ShowGridlines = false;
        g.LineWidth = 3;
        (xml, limits) = LslFile.Export(doc);
        settings = XDocument.Parse(xml).Descendants("Component").Single().Element("Settings")!;
        Check((string?)settings.Element("GridlinesColor") == "00000000" && limits.Any(l => l.Contains("line thickness")), "hidden gridlines export as transparent; line thickness is reported");
    }

    /// <summary>Custom split columns on <see cref="Run3"/> (PB 1:00/2:00/3:00, golds 50 s), worked out from livesplit-core's rules.</summary>
    private static void SplitColumns()
    {
        SplitColumn Col(string name, string type, string comparison = "Current Comparison", TimerSource method = TimerSource.Current) =>
            SplitColumn.FromLiveSplit(name, type, comparison, method);
        var splits = new SplitsComponent
        {
            AutoFill = false, VisibleSplits = 3, ShowIcons = false, SegmentTimeDecimals = 1, ShowColumnLabels = true,
            Columns =
            [
                Col("+/-", "Delta"), Col("Time", "SplitTime"), Col("Seg", "SegmentTime"), Col("DoS", "DeltaorSplitTime"), Col("SD", "SegmentDelta"),
                new SplitColumn { Name = "PTS", StartWith = ColumnStartWith.PossibleTimeSave, UpdateWith = ColumnUpdateWith.DontUpdate },
                Col("BS", "SplitTime", "Best Segments"), Col("GT", "SplitTime", method: TimerSource.GameTime),
            ],
        };
        var names = splits.Columns.Select(c => c.Name).ToList();
        IReadOnlyList<LayoutRow> Rows(TimerEngine e, ManualTimerClock c) =>
            LayoutEvaluator.Evaluate(new LayoutDocument { Width = 600, Components = [splits] }, e.Snapshot(), c.Now.TotalMilliseconds)[0].Rows;
        // Cells left to right: the name, then the columns from the last to the first (the first column is the rightmost).
        LayoutCell Cell(IReadOnlyList<LayoutRow> rows, int segment, string column) => rows[segment + 1].Cells[1 + names.Count - 1 - names.IndexOf(column)];
        string Text(IReadOnlyList<LayoutRow> rows, int segment, params string[] columns) => string.Join(" ", columns.Select(c => Cell(rows, segment, c).Text));

        var (idle, idleClock) = Run3(start: false);
        var rows = Rows(idle, idleClock);
        Check(string.Join(" ", rows[0].Cells.Skip(1).Select(c => c.Text)) == "GT BS PTS SD DoS Seg Time +/-", $"column labels left to right ({string.Join(" ", rows[0].Cells.Select(c => c.Text))})");
        Check(Text(rows, 0, "+/-", "Time", "Seg", "DoS", "SD", "PTS", "BS", "GT") == " 1:00 1:00.0 1:00  10.0 50 1:00",
            $"not running: start values (empty, comparison time, comparison segment, possible time save; Best Segments, game time) ({Text(rows, 0, "+/-", "Time", "Seg", "DoS", "SD", "PTS", "BS", "GT")})");

        var (e, clock) = Run3();
        clock.Advance(S(30));
        Check(Text(Rows(e, clock), 0, "+/-", "Time", "DoS", "SD") == " 1:00 1:00 ", $"30 s in: no live delta yet ({Text(Rows(e, clock), 0, "+/-", "Time", "DoS", "SD")})");
        clock.Advance(S(35));
        splits.DeltasColor = "#FF112233";
        rows = Rows(e, clock);
        Check(Text(rows, 0, "+/-", "Time", "DoS", "SD") == "+5.0 1:00 +5.0 +5.0" && Cell(rows, 0, "+/-").Color == new LayoutColor(255, 0x11, 0x22, 0x33),
            $"65 s in: live deltas once behind, in the deltas colour ({Text(rows, 0, "+/-", "Time", "DoS", "SD")})");
        splits.DeltasColor = "";
        e.Execute(TimerCommand.Split);
        clock.Advance(S(40));
        e.Execute(TimerCommand.Split);
        clock.Advance(S(1));
        rows = Rows(e, clock);
        var layoutStyle = new LayoutStyle();
        Check(Text(rows, 0, "+/-", "Time", "Seg", "DoS", "SD", "PTS", "BS", "GT") == "+5.0 1:05 1:05.0 +5.0 +5.0 10.0 1:05 -" &&
              Cell(rows, 0, "+/-").Color == LayoutColor.Parse(layoutStyle.BehindColor, default),
            $"finished split: delta (behind colour), split and segment times, kept possible time save, game time missing ({Text(rows, 0, "+/-", "Time", "Seg", "DoS", "SD", "PTS", "BS", "GT")})");
        Check(Text(rows, 1, "+/-", "SD") == "−15.0 −20.0" && Cell(rows, 1, "+/-").Color == LayoutColor.Parse(layoutStyle.GoldColor, default),
            $"a gold: split and segment deltas in the best segment colour ({Text(rows, 1, "+/-", "SD")})");
        Check(Text(rows, 2, "+/-", "Time", "Seg") == " 3:00 1:00.0", $"upcoming split ({Text(rows, 2, "+/-", "Time", "Seg")})");

        // Decimals, LiveSplit's DropDecimals and two rows.
        Check(TimeFormat.Delta(65_000, 1, dropDecimals: true) == "+1:05" && TimeFormat.Delta(5_250, 2) == "+5.25" && TimeFormat.Delta(-5_000) == "−5.0", "delta decimals and DropDecimals");
        splits.TwoRows = true;
        splits.ShowColumnLabels = false;
        rows = Rows(e, clock);
        Check(rows.Count == 6 && rows[0].Cells.Count == 1 && rows[1].Cells.Count == names.Count + 1 && rows[2].Cells.Count == 1,
            $"two rows: the name, then the columns ({rows.Count} rows: {string.Join(",", rows.Select(r => r.Cells.Count))})");
        var legacy = SplitColumn.Legacy(delta: true, segment: true, deltaRightmost: false);
        Check(string.Join(",", legacy.Select(c => c.LiveSplitType)) == "SplitTime,SegmentTime,Delta" &&
              string.Join(",", SplitColumn.Legacy(true, false, true).Select(c => c.Name)) == "+/-,Time", "legacy columns in LiveSplit order");
        Check(SplitColumn.LiveSplitTypes.All(t => SplitColumn.FromLiveSplit("x", t.Type).LiveSplitType == t.Type) &&
              new SplitColumn { StartWith = ColumnStartWith.PossibleTimeSave, UpdateWith = ColumnUpdateWith.SegmentDelta }.LiveSplitType == "SegmentDelta",
            "LiveSplit column types round-trip; other combinations export as the nearest type");
    }

    private static void SplitColumnsLsl()
    {
        string xml = """
            <Layout version="1.6.1"><Mode>Vertical</Mode><VerticalWidth>300</VerticalWidth><Settings><TextColor>FFFFFFFF</TextColor></Settings><Components>
              <Component><Path>LiveSplit.Splits.dll</Path><Settings><Version>1.6</Version><VisualSplitCount>8</VisualSplitCount><SplitTimesAccuracy>Tenths</SplitTimesAccuracy>
                <DeltasAccuracy>Hundredths</DeltasAccuracy><DropDecimals>False</DropDecimals><Display2Rows>True</Display2Rows><OverrideDeltasColor>True</OverrideDeltasColor>
                <DeltasColor>FF00FF00</DeltasColor><OverrideTimesColor>True</OverrideTimesColor><BeforeTimesColor>FF010203</BeforeTimesColor><CurrentTimesColor>FFFFFFFF</CurrentTimesColor>
                <AfterTimesColor>FF040506</AfterTimesColor><FutureSplitsSetting>kept</FutureSplitsSetting><Columns>
                <Settings><Version>1.5</Version><Name>Lap</Name><Type>CustomVariable</Type><Comparison>Current Comparison</Comparison><TimingMethod>Current Timing Method</TimingMethod></Settings>
                <Settings><Version>1.5</Version><Name>Gold</Name><Type>SegmentDeltaorSegmentTime</Type><Comparison>Best Segments</Comparison><TimingMethod>Game Time</TimingMethod></Settings>
              </Columns></Settings></Component>
            </Components></Layout>
            """;
        string dir = Path.Combine(Path.GetTempPath(), $"lxs-columns-{Environment.ProcessId}");
        Directory.CreateDirectory(dir);
        try
        {
            string path = Path.Combine(dir, "columns.lsl");
            File.WriteAllText(path, xml);
            var (doc, report) = LslFile.Import(path, Path.Combine(dir, "assets"));
            Check(doc.Components is [SplitsComponent
                {
                    SplitTimeDecimals: 1, DeltaDecimals: 2, DeltaDropDecimals: false, SegmentTimeDecimals: 1, TwoRows: true, DeltasColor: "#FF00FF00",
                    BeforeTimesColor: "#FF010203", AfterTimesColor: "#FF040506",
                    Columns: [{ Variable: "Lap" }, { Name: "Gold", Comparison: "Best Segments", TimingMethod: TimerSource.GameTime, StartWith: ColumnStartWith.ComparisonSegmentTime,
                        UpdateWith: ColumnUpdateWith.SegmentDeltaWithFallback, UpdateTrigger: ColumnUpdateTrigger.Contextual }]
                }], "split display settings and columns imported");
            Check(report.Notes.Count(w => w.Contains("custom variable")) == 1 && report.Warnings.Count == 0,
                $"custom variable columns are noted, nothing is unsupported ({string.Join(" | ", report.Warnings)})");
            var (exported, _) = LslFile.Export(doc);
            var diff = LayoutTests.XmlDifferences(XElement.Parse(xml), XElement.Parse(exported[exported.IndexOf('<', 1)..]));
            Check(diff.Count == 0, $"unchanged export reproduces the file ({string.Join("; ", diff.Take(5))})");
            var sp = (SplitsComponent)doc.Components[0];
            sp.Columns![1].Comparison = "Personal Best";
            sp.Columns.Add(SplitColumn.FromLiveSplit("Time", "SplitTime"));
            sp.DeltaDropDecimals = true;
            string edited = LslFile.Export(doc).Xml;
            var columns = XElement.Parse(edited[edited.IndexOf('<', 1)..]).Descendants("Columns").Single().Elements("Settings").ToList();
            Check(columns.Count == 3 && (string?)columns[0].Element("Type") == "CustomVariable" && (string?)columns[0].Element("Name") == "Lap" &&
                  (string?)columns[1].Element("Comparison") == "Personal Best" && (string?)columns[1].Element("TimingMethod") == "Game Time" &&
                  (string?)columns[2].Element("Type") == "SplitTime" && edited.Contains("<DropDecimals>True</DropDecimals>") && edited.Contains("<FutureSplitsSetting>kept</FutureSplitsSetting>"),
                "edited columns and settings are written, unknown settings kept");

            // A layout saved before split display settings (schema 2): the settings and unchanged columns come from its LiveSplit settings.
            string component = XElement.Parse(xml).Descendants("Component").Single().ToString(SaveOptions.DisableFormatting);
            string v2 = new System.Text.Json.Nodes.JsonObject
            {
                ["schemaVersion"] = 2, ["name"] = "Old",
                ["components"] = new System.Text.Json.Nodes.JsonArray(new System.Text.Json.Nodes.JsonObject
                    { ["type"] = "splits", ["showDelta"] = true, ["showSegmentTime"] = true, ["deltaRightmost"] = true, ["liveSplitXml"] = component }),
            }.ToJsonString();
            var migrated = LayoutDocument.FromJson(v2);
            Check(migrated.Components is [SplitsComponent { DeltaDecimals: 2, TwoRows: true, Columns.Count: 2 }] && migrated.SchemaVersion == LayoutDocument.CurrentSchemaVersion,
                "schema-2 layouts take their split settings and unchanged columns from the LiveSplit settings");
            var changed = LayoutDocument.FromJson(v2.Replace("\"showSegmentTime\":true", "\"showSegmentTime\":false"));
            Check(changed.Components is [SplitsComponent { DeltaDecimals: 2, Columns: null }], "changed legacy columns are kept");
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    /// <summary>
    /// Custom columns in Subsplits (the same column engine as Splits): subsplit rows, collapsed sections (whole-section
    /// values, as LiveSplit's Subsplits), headings (section times, not columns), skipped splits, two rows and labels.
    /// </summary>
    private static void SubsplitColumns()
    {
        string[] names = ["-A1", "{Sec A}A2", "B", "-C1", "{Sec C}C2"];
        var run = Run.Create("G", "C", names);
        for (int i = 0; i < names.Length; i++)
        {
            run.Segments[i].PersonalBestSplitTime = new TimePair(S(60 * (i + 1)), S(60 * (i + 1)));
            run.Segments[i].BestSegmentTime = new TimePair(S(50), S(50));
        }
        var clock = new ManualTimerClock();
        var e = new TimerEngine(run, clock) { ManualRepeatGuard = TimeSpan.Zero };
        var sub = new SubsplitsComponent
        {
            AutoFill = false, VisibleSplits = 20, ShowIcons = false, ShowSectionIcon = false, SectionSeparators = false, ShowColumnLabels = true,
            Columns =
            [
                SplitColumn.FromLiveSplit("+/-", "Delta"), SplitColumn.FromLiveSplit("Time", "SplitTime"), SplitColumn.FromLiveSplit("Seg", "SegmentTime"),
                SplitColumn.FromLiveSplit("SD", "SegmentDelta"),
                new SplitColumn { Name = "BS", StartWith = ColumnStartWith.ComparisonSegmentTime, UpdateWith = ColumnUpdateWith.DontUpdate, Comparison = "Best Segments" },
            ],
        };
        var cols = sub.Columns.Select(c => c.Name).ToList();
        IReadOnlySet<int> toggled = new HashSet<int>();
        IReadOnlyList<LayoutRow> Rows() => LayoutEvaluator.Evaluate(new LayoutDocument { Width = 600, Components = [sub] }, e.Snapshot(), clock.Now.TotalMilliseconds, null, toggled)[0].Rows;
        LayoutRow Row(IReadOnlyList<LayoutRow> rows, string name) => rows.First(r => r.Cells.Count > 0 && r.Cells[0].Text == name);
        string Text(IReadOnlyList<LayoutRow> rows, string name, params string[] columns)
        {
            var row = Row(rows, name);
            return string.Join(" ", columns.Select(c => row.Cells[1 + cols.Count - 1 - cols.IndexOf(c)].Text));
        }

        var rows = Rows();
        Check(string.Join(" ", rows[0].Cells.Skip(1).Select(c => c.Text)) == "BS SD Seg Time +/-", $"Subsplits column labels ({string.Join(" ", rows[0].Cells.Select(c => c.Text))})");
        Check(Text(rows, "A1", "+/-", "Time", "Seg", "BS") == " 1:00 1:00.0 50.0" && Text(rows, "Sec C", "+/-", "Time", "Seg", "BS") == " 5:00 2:00.0 1:40.0",
            $"before the run: subsplit start values; a collapsed section shows the section's comparison and best segments ({Text(rows, "Sec C", "+/-", "Time", "Seg", "BS")})");
        Check(Row(rows, "Sec A").Cells.Count != cols.Count + 1, "an expanded section's heading shows section times, not columns");

        clock.Advance(S(1));
        e.Execute(TimerCommand.Start);
        clock.Advance(S(55)); e.Execute(TimerCommand.Split);
        clock.Advance(S(70)); e.Execute(TimerCommand.Split);
        rows = Rows();
        Check(Text(rows, "Sec A", "+/-", "Time", "Seg", "SD", "BS") == "+5.0 2:05 2:05.0 +5.0 1:40.0",
            $"finished collapsed section: last split delta and time, section time and section delta ({Text(rows, "Sec A", "+/-", "Time", "Seg", "SD", "BS")})");
        Check(Row(rows, "B").Highlight is not null && Text(rows, "B", "Time") == "3:00", "the current single split is highlighted, its time column waits for the split");
        clock.Advance(S(65)); e.Execute(TimerCommand.Split);
        rows = Rows();
        Check(Text(rows, "C1", "Time") == "4:00" && Row(rows, "C1").Highlight is not null && Row(rows, "C1").Indent > 0, "entering a section expands it; the current subsplit is highlighted");
        e.Execute(TimerCommand.SkipSplit);
        clock.Advance(S(120));
        rows = Rows();
        Check(Text(rows, "C1", "+/-", "Time", "Seg") == "- - -", $"a skipped split has no times ({Text(rows, "C1", "+/-", "Time", "Seg")})");
        Check(Text(rows, "C2", "+/-", "Time") == "+10.0 5:00", $"current subsplit: live delta once behind ({Text(rows, "C2", "+/-", "Time")})");
        toggled = new HashSet<int> { 2 };
        rows = Rows();
        Check(Text(rows, "Sec C", "+/-", "Time") == "+10.0 5:00" && Row(rows, "Sec C").Highlight is not null,
            $"a collapsed current section shows the live values and is highlighted ({Text(rows, "Sec C", "+/-", "Time")})");
        toggled = new HashSet<int>();

        sub.TwoRows = true;
        sub.ShowColumnLabels = false;
        rows = Rows();
        int named = rows.Count(r => r.Cells.Count == 1), timed = rows.Count(r => r.Cells.Count > 1 && r.Cells[0].Text == "");
        Check(named == timed && named == 5 && rows.Count == 10, $"two rows: every row is a name row and a times row ({rows.Count}: {string.Join(",", rows.Select(r => r.Cells.Count))})");
        Check(LayoutMetrics.FillRowHeight(sub, new LayoutStyle()) == 2 * LayoutMetrics.FillRowHeight(new SubsplitsComponent(), new LayoutStyle()),
            "minimum window size counts two rows per split");

        // The legacy columns stay as they were, with the shared decimals.
        var legacy = new SubsplitsComponent { AutoFill = false, VisibleSplits = 20, ShowIcons = false, DeltaDecimals = 2 };
        sub = legacy;
        cols = ["Time", "+/-"]; // legacy order: delta left of the time
        rows = Rows();
        Check(Text(rows, "Sec A", "+/-", "Time") == "+5.00 2:05", $"legacy Subsplits columns use the delta decimals ({Text(rows, "Sec A", "+/-", "Time")})");
    }

    /// <summary>Subsplits custom columns and display settings import, export unchanged, edit and migrate from schema 3.</summary>
    private static void SubsplitColumnsLsl()
    {
        string xml = """
            <Layout version="1.6.1"><Mode>Vertical</Mode><VerticalWidth>300</VerticalWidth><Settings><TextColor>FFFFFFFF</TextColor></Settings><Components>
              <Component><Path>LiveSplit.Subsplits.dll</Path><Settings><Version>1.7</Version><VisualSplitCount>8</VisualSplitCount><SplitTimesAccuracy>Tenths</SplitTimesAccuracy>
                <DeltasAccuracy>Hundredths</DeltasAccuracy><DropDecimals>True</DropDecimals><Display2Rows>True</Display2Rows><OverrideDeltasColor>False</OverrideDeltasColor>
                <DeltasColor>FFFFFFFF</DeltasColor><OverrideTimesColor>False</OverrideTimesColor><HeaderComparison>Current Comparison</HeaderComparison><FutureSetting>kept</FutureSetting><Columns>
                <Settings><Version>1.5</Version><Name>PB</Name><Type>Delta</Type><Comparison>Personal Best</Comparison><TimingMethod>Real Time</TimingMethod></Settings>
                <Settings><Version>1.5</Version><Name>Time</Name><Type>SplitTime</Type><Comparison>Current Comparison</Comparison><TimingMethod>Current Timing Method</TimingMethod></Settings>
              </Columns></Settings></Component>
            </Components></Layout>
            """;
        string dir = Path.Combine(Path.GetTempPath(), $"lxs-subcolumns-{Environment.ProcessId}");
        Directory.CreateDirectory(dir);
        try
        {
            string path = Path.Combine(dir, "sub.lsl");
            File.WriteAllText(path, xml);
            var (doc, report) = LslFile.Import(path, Path.Combine(dir, "assets"));
            Check(doc.Components is [SubsplitsComponent
                {
                    SplitTimeDecimals: 1, DeltaDecimals: 2, DeltaDropDecimals: true, TwoRows: true, DeltasColor: "",
                    Columns: [{ Name: "PB", Comparison: "Personal Best", TimingMethod: TimerSource.RealTime }, { Name: "Time" }]
                }], "Subsplits display settings and columns imported");
            Check(!report.Warnings.Any(w => w.Contains("Display2Rows") || w.Contains("compares against")), $"no two-row or comparison warnings ({string.Join(" | ", report.Warnings)})");
            var (exported, _) = LslFile.Export(doc);
            var diff = LayoutTests.XmlDifferences(XElement.Parse(xml), XElement.Parse(exported[exported.IndexOf('<', 1)..]));
            Check(diff.Count == 0, $"unchanged Subsplits export reproduces the file ({string.Join("; ", diff.Take(5))})");
            var ss = (SubsplitsComponent)doc.Components[0];
            ss.Columns!.RemoveAt(0);
            ss.TwoRows = false;
            string edited = LslFile.Export(doc).Xml;
            var columns = XElement.Parse(edited[edited.IndexOf('<', 1)..]).Descendants("Columns").Single().Elements("Settings").ToList();
            Check(columns.Count == 1 && (string?)columns[0].Element("Name") == "Time" && edited.Contains("<Display2Rows>False</Display2Rows>") && edited.Contains("<FutureSetting>kept</FutureSetting>"),
                "edited Subsplits columns are written, unknown settings kept");

            // Saved before Subsplits had these settings (schema 3): taken from the LiveSplit settings when the columns were not changed.
            string component = XElement.Parse(xml).Descendants("Component").Single().ToString(SaveOptions.DisableFormatting);
            string v3 = new System.Text.Json.Nodes.JsonObject
            {
                ["schemaVersion"] = 3, ["name"] = "Old",
                ["components"] = new System.Text.Json.Nodes.JsonArray(new System.Text.Json.Nodes.JsonObject
                    { ["type"] = "subsplits", ["showDelta"] = true, ["showSegmentTime"] = false, ["deltaRightmost"] = true, ["liveSplitXml"] = component }),
            }.ToJsonString();
            var migrated = LayoutDocument.FromJson(v3);
            Check(migrated.Components is [SubsplitsComponent { DeltaDecimals: 2, TwoRows: true, Columns.Count: 2 }] && migrated.SchemaVersion == LayoutDocument.CurrentSchemaVersion,
                "schema-3 Subsplits take their display settings and unchanged columns from the LiveSplit settings");
            var changed = LayoutDocument.FromJson(v3.Replace("\"showSegmentTime\":false", "\"showSegmentTime\":true"));
            Check(changed.Components is [SubsplitsComponent { DeltaDecimals: 2, Columns: null }], "changed legacy Subsplits columns are kept");
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    /// <summary>Custom variable columns (livesplit-core): the value stored at each split, the live value on the current split.</summary>
    private static void CustomVariableColumns()
    {
        var (e, clock) = Run3(start: false);
        e.Run.MetadataXml = "<Metadata><Run id=\"\" /><CustomVariables><Variable name=\"Route\">Glitchless</Variable></CustomVariables></Metadata>";
        var splits = new SplitsComponent
        {
            AutoFill = false, VisibleSplits = 3, ShowIcons = false,
            Columns = [new SplitColumn { Name = "Lap", Variable = "Lap" }, new SplitColumn { Name = "Route", Variable = "Route" }, new SplitColumn { Name = "Missing", Variable = "Nope" }],
        };
        string Cells(int segment)
        {
            var rows = LayoutEvaluator.Evaluate(new LayoutDocument { Width = 600, Components = [splits] }, e.Snapshot(), clock.Now.TotalMilliseconds)[0].Rows;
            return string.Join("|", rows[segment].Cells.Skip(1).Reverse().Select(c => c.Text));
        }
        Check(Cells(0) == "||", $"not running: no variable values ({Cells(0)})");
        long version = e.StateVersion;
        Check(e.SetCustomVariable("Lap", "1") && e.StateVersion > version && !e.SetCustomVariable("Lap", "1") && e.StateVersion == version + 1,
            "setting a variable bumps the state version once; an unchanged value does not refresh displays");
        e.Execute(TimerCommand.Start);
        Check(Cells(0) == "1|Glitchless|" && Cells(1) == "||", $"current split: live values (autosplitter and permanent), missing variable empty ({Cells(0)} / {Cells(1)})");
        clock.Advance(S(60)); e.Execute(TimerCommand.Split);
        e.SetCustomVariable("Lap", "2");
        Check(Cells(0) == "1|Glitchless|" && Cells(1) == "2|Glitchless|", $"a finished split keeps the value from its split ({Cells(0)} / {Cells(1)})");
        e.Execute(TimerCommand.SkipSplit);
        Check(Cells(1) == "||" && Cells(2) == "2|Glitchless|", $"a skipped split stores no values ({Cells(1)} / {Cells(2)})");
        e.Execute(TimerCommand.UndoSplit);
        clock.Advance(S(1));
        e.Execute(TimerCommand.UndoSplit);
        Check(Cells(0) == "2|Glitchless|", $"undo clears the stored values; the current split shows live values again ({Cells(0)})");
        e.Execute(TimerCommand.Reset);
        Check(Cells(0) == "||" && e.Snapshot().Segments.All(s => s.Variables is null), "reset clears the stored values");
        Check(!e.Snapshot().ToJson().Contains("\"variables\":null"), "no variables: nothing extra in the snapshot JSON");
    }
}
