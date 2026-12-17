using LinuxSplit.Configuration;
using LinuxSplit.Layout;
using LinuxSplit.Timing;

/// <summary>
/// Layout Editor core: preview simulation (every scenario's phase, deltas, golds and finish; the source run and the real
/// timer stay untouched), hidden components (desktop/web evaluation, JSON defaults, LiveSplit export), the component
/// catalogue and search, undo/redo with merged edits, and copy/paste/reset of component settings. Synthetic data only.
/// </summary>
internal static class LayoutEditorTests
{
    private static readonly List<string> Failures = [];
    private static void Check(bool ok, string what) { if (!ok) Failures.Add(what); }
    private static TimeSpan S(double s) => TimeSpan.FromSeconds(s);

    internal static int SelfTest()
    {
        Failures.Clear();
        try
        {
            Simulation();
            Hidden();
            Catalogue();
            History();
            Settings();
        }
        catch (Exception ex) { Failures.Add("unexpected " + ex); }
        if (Failures.Count > 0)
        {
            foreach (var f in Failures) Console.Error.WriteLine($"FAIL: layout-editor: {f}");
            return 3;
        }
        Console.WriteLine("PASS: layout editor (preview simulation of every timer state without touching the real run; hidden components on " +
            "desktop, web and LiveSplit export; component catalogue and search; undo/redo with merged edits; copy, paste and reset of settings).");
        return 0;
    }

    /// <summary>5 segments with PB, golds and history in both methods; a custom comparison.</summary>
    internal static Run Fixture()
    {
        var run = Run.Create("Preview Game", "Any%", "One", "Two", "Three", "Four", "Five");
        double[] pb = [60, 130, 190, 260, 330], gold = [55, 60, 52, 62, 63];
        for (int i = 0; i < 5; i++)
        {
            run.Segments[i].PersonalBestSplitTime = new TimePair(S(pb[i]), S(pb[i] - 5));
            run.Segments[i].BestSegmentTime = new TimePair(S(gold[i]), S(gold[i] - 1));
            run.Segments[i].SegmentHistory[1] = new TimePair(S(gold[i] + 3), null);
            run.Segments[i].Comparisons["Goal"] = new TimePair(S(pb[i] - 10), S(pb[i] - 15));
        }
        run.CustomComparisons.Add("Goal");
        run.AttemptCount = 3;
        run.AttemptHistory.Add(new Attempt(1, new TimePair(S(345), null), null, null, null));
        return run;
    }

    private static void Simulation()
    {
        var source = Fixture();
        var before = LssFile.Hash(source);
        var real = new TimerEngine(source);
        long realVersion = real.StateVersion;

        foreach (var method in new[] { TimingMethod.RealTime, TimingMethod.GameTime })
        {
            string m = method == TimingMethod.RealTime ? "RT" : "GT";
            TimerDisplayState Sim(PreviewScenario s, string comparison = TimerEngine.PersonalBestComparison) =>
                PreviewSimulation.Create(source, s, method, comparison).Snapshot();
            double? LastDelta(TimerDisplayState st, int back = 0) =>
                st.Segments.Where(x => (method == TimingMethod.RealTime ? x.SplitRealMs : x.SplitGameMs) is not null).Reverse().Skip(back).FirstOrDefault()?.DeltaMs;

            var idle = Sim(PreviewScenario.NotRunning);
            Check(idle.Phase == "NotRunning" && idle.TimingMethod == (method == TimingMethod.RealTime ? "RealTime" : "GameTime"), $"{m}: not running");
            var running = Sim(PreviewScenario.Running);
            Check(running.Phase == "Running" && running.CurrentSplitIndex == 2 && Math.Abs(LastDelta(running) ?? 99) < 1, $"{m}: running at pace, third segment ({running.CurrentSplitIndex}, {LastDelta(running)})");
            var paused = Sim(PreviewScenario.Paused);
            Check(paused.Phase == "Paused" && paused.CurrentSplitIndex == 2, $"{m}: paused");
            var ahead = Sim(PreviewScenario.Ahead);
            Check(LastDelta(ahead) < 0 && LastDelta(ahead) < LastDelta(ahead, 1), $"{m}: ahead and gaining ({LastDelta(ahead)}, {LastDelta(ahead, 1)})");
            var behind = Sim(PreviewScenario.Behind);
            Check(LastDelta(behind) > 0 && LastDelta(behind) > LastDelta(behind, 1), $"{m}: behind and losing");
            var gaining = Sim(PreviewScenario.Gaining);
            Check(LastDelta(gaining) > 0 && LastDelta(gaining) < LastDelta(gaining, 1), $"{m}: behind but gaining ({LastDelta(gaining)}, {LastDelta(gaining, 1)})");
            var losing = Sim(PreviewScenario.Losing);
            Check(LastDelta(losing) < 0 && LastDelta(losing) > LastDelta(losing, 1), $"{m}: ahead but losing ({LastDelta(losing)}, {LastDelta(losing, 1)})");
            var gold = Sim(PreviewScenario.Gold);
            Check(gold.Segments[1].Gold && gold.Phase == "Running" && LastDelta(gold) < 0, $"{m}: the last split is a gold");
            var done = Sim(PreviewScenario.Completed);
            var last = done.Segments[^1];
            Check(done.Phase == "Ended" && last.DeltaMs > 0, $"{m}: completed behind the PB ({done.Phase}, {last.DeltaMs})");
            var pb = Sim(PreviewScenario.NewPersonalBest);
            Check(pb.Phase == "Ended" && pb.Segments[^1].DeltaMs < 0, $"{m}: new personal best");
            var goal = Sim(PreviewScenario.Ahead, "Goal");
            Check(goal.Comparison == "Goal" && LastDelta(goal) < 0, $"{m}: the selected comparison is used");
        }
        // Single-segment runs and runs without times.
        var empty = Run.Create("G", "C", "Only");
        foreach (PreviewScenario s in Enum.GetValues<PreviewScenario>())
        {
            if (s == PreviewScenario.Live) continue;
            var st = PreviewSimulation.Create(empty, s, TimingMethod.RealTime, TimerEngine.PersonalBestComparison).Snapshot();
            Check(st.Segments.Count == 1, $"{s}: single segment without times");
        }
        bool threw = false;
        try { PreviewSimulation.Create(source, PreviewScenario.Live, TimingMethod.RealTime, ""); } catch (ArgumentException) { threw = true; }
        Check(threw, "Live is not simulated");

        Check(LssFile.Hash(source) == before && source.Segments.All(s => s.SplitTime == default) && source.AttemptHistory.Count == 1 &&
              source.AttemptCount == 3, "the source run is untouched (times, golds, history, attempts)");
        Check(real.StateVersion == realVersion && real.Phase == RunPhase.NotRunning, "the real timer is untouched");
    }

    private static void Hidden()
    {
        var run = Fixture();
        var engine = new TimerEngine(run);
        var layout = new LayoutDocument { Components = [new TitleComponent(), new TimerComponent { Enabled = false }, new SumOfBestComponent()] };
        var eval = LayoutEvaluator.Evaluate(layout, engine.Snapshot(), 0);
        Check(eval.Count == 2 && eval.All(e => e.Component is not TimerComponent), "hidden components are not evaluated");
        var json = layout.ToJson();
        var back = LayoutDocument.FromJson(json);
        Check(!back.Components[1].Enabled && back.Components[0].Enabled, "hidden flag round-trips");
        var old = LayoutDocument.FromJson(json.Replace("\"enabled\":true,", "").Replace("\"enabled\": true,", ""));
        Check(old.Components[0].Enabled, "layouts without the flag show every component");
        // Web displays use the same evaluator (DisplaySnapshot), so they hide it too.
        var (lsl, limits) = LslFile.Export(layout);
        Check(!lsl.Contains("LiveSplit.Timer.dll") && limits.Any(l => l.Contains("hidden")), "LiveSplit export omits hidden components and says so");
    }

    private static void Catalogue()
    {
        Check(ComponentCatalogue.All.Select(i => i.Type).OrderBy(t => t).SequenceEqual(LayoutDocument.ComponentTypes.OrderBy(t => t)),
              "the catalogue lists every component type once");
        Check(ComponentCatalogue.All.All(i => LayoutDocument.CreateComponent(i.Type).DisplayName == i.Name && i.Description.Length > 10),
              "catalogue names match the components; every entry has a description");
        Check(ComponentCatalogue.All.Where(i => i.Matches("best possible")).Select(i => i.Type).SequenceEqual(["sumOfBest", "runPrediction", "possibleTimeSave"]) &&
              ComponentCatalogue.All.Count(i => i.Matches("SPLITS")) >= 2 && ComponentCatalogue.All.All(i => i.Matches("")) &&
              ComponentCatalogue.All.Where(i => i.Matches("statistics")).All(i => i.Category == ComponentCategory.Statistics) &&
              !ComponentCatalogue.All.Any(i => i.Matches("zzz")), "search by name, description and category");
        Check(ComponentCatalogue.Of(new DeltaComponent())?.Category == ComponentCategory.Comparisons && ComponentCatalogue.Of(new UnsupportedComponent()) is null,
              "existing components map to their entries");
    }

    private static void History()
    {
        var doc = LayoutDocument.CreateDefault();
        var h = new LayoutEditHistory(doc);
        Check(!h.CanUndo && !h.IsDirty && !h.Record(doc), "a fresh history is clean; recording an unchanged document is not a step");
        doc.Width = 320;
        Check(h.Record(doc, "Width") && h.IsDirty, "an edit is recorded");
        doc.Width = 330;
        h.Record(doc, "Width");
        doc.Width = 340;
        h.Record(doc, "Width");
        doc.Components.RemoveAt(0);
        h.Record(doc);
        var undone = h.Undo();
        Check(undone?.Components.Count == 6 && undone.Width == 340, "undo restores the removed component");
        undone = h.Undo();
        Check(undone?.Width == LayoutDocument.CreateDefault().Width && !h.CanUndo && !h.IsDirty, "consecutive edits of one setting are one undo step");
        var redone = h.Redo();
        Check(redone?.Width == 340 && h.CanRedo, "redo");
        h.MarkSaved();
        Check(!h.IsDirty, "saved state is clean");
        var again = h.Current;
        again.Width = 400;
        h.Record(again);
        Check(!h.CanRedo && h.IsDirty, "a new edit clears redo");
        for (int i = 0; i < LayoutEditHistory.MaxSteps + 20; i++) { again.Width = 100 + i; h.Record(again); }
        int steps = 0;
        while (h.Undo() is not null) steps++;
        Check(steps == LayoutEditHistory.MaxSteps, $"undo is bounded ({steps})");
    }

    private static void Settings()
    {
        var a = new TimerComponent { Decimals = 1, FontSize = 31, Enabled = true };
        var b = new TimerComponent { Enabled = false };
        var pasted = ComponentSettings.Paste(b, ComponentSettings.Copy(a)) as TimerComponent;
        Check(pasted is { Decimals: 1, FontSize: 31, Enabled: false }, "paste copies settings and keeps the target's visibility");
        Check(ComponentSettings.Paste(new DeltaComponent(), ComponentSettings.Copy(a)) is null && ComponentSettings.Paste(b, "{not json") is null,
              "paste refuses other component types and invalid data");
        var reset = ComponentSettings.Reset(new TimerComponent { Decimals = 0, Enabled = false, LiveSplitXml = "<x/>" }) as TimerComponent;
        Check(reset is { Decimals: 2, Enabled: false, LiveSplitXml: "" }, "reset restores defaults and keeps visibility");
        Check(ComponentSettings.Reset(new UnsupportedComponent()) is null, "unsupported components cannot be reset");
    }
}
