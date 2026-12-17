using System.Diagnostics;
using System.Xml.Linq;
using LinuxSplit.Configuration;
using LinuxSplit.Layout;
using LinuxSplit.Library;
using LinuxSplit.Timing;

/// <summary>
/// Stage DB-J: histories on demand, streamed .lss reading, streamed import and export.
/// <list type="bullet">
/// <item>The streamed reader gives exactly what the document reader gives (irregular, legacy and hostile files), and
/// reads files above the former 64 MB limit from disk.</item>
/// <item>Opening a library run reads no history; a save after one attempt writes that attempt's entries without reading
/// the history; an editor copy taken before a save keeps its own state.</item>
/// <item>The same timer on the same splits behaves identically with the history in memory and in the library: random
/// timer sessions (with saves, reopening, edits and every kind of reset) compared after every command, then the
/// library entry exported and compared with the in-memory run's file text.</item>
/// <item>Import: cancelling, a damaged file or a budget exceeded leaves no entry; export never leaves a partial file.</item>
/// <item>A version 1 library is upgraded after a verified backup; the upgrade keeps every row.</item>
/// </list>
/// Disposable files in a temporary folder only.
/// </summary>
internal static class OnDemandStorageTests
{
    private static readonly List<string> Failures = [];
    private static readonly List<string> Notes = [];
    private static void Check(bool ok, string what) { if (!ok) Failures.Add(what); }

    internal static int SelfTest() => Run(sessions: 300, seed0: 1);

    /// <summary><c>storage-fuzz [sessions] [seed]</c>: the backend equivalence on many sessions (the self-test runs 300).</summary>
    internal static int Run(int sessions, int seed0)
    {
        Failures.Clear();
        Notes.Clear();
        string root = Path.Combine(Path.GetTempPath(), $"linuxsplit-ondemand-test-{Environment.ProcessId}");
        Directory.CreateDirectory(root);
        try
        {
            StreamedReader(root);
            LargeFile(root);
            OpenReadsNoHistory(root);
            ImportedEntryOpensWithCache(root);
            BackgroundComparisons(root);
            SaveWritesOnlyChanges(root);
            ReplacedFile(root);
            SessionLogBounded(root);
            CopiesKeepTheirState(root);
            EditsAndReorder(root);
            Equivalence(root, sessions, seed0);
            ImportFailures(root);
            ExportSafety(root);
            Upgrade(root);
        }
        catch (Exception ex) { Failures.Add("unexpected " + ex); }
        finally { try { Directory.Delete(root, true); } catch (IOException) { } }
        foreach (var n in Notes) Console.WriteLine("  on-demand storage: " + n);
        if (Failures.Count > 0)
        {
            foreach (var f in Failures.Take(20)) Console.Error.WriteLine($"FAIL: on-demand storage: {f}");
            return 3;
        }
        Console.WriteLine("PASS: on-demand storage (streamed .lss reading equal to the document reader and above 64 MB, open without reading history, " +
            "saves write only changes, copies keep their state, edits and reordering, the same timer results from memory and from the library " +
            $"({sessions} random sessions), import rollback, safe export, schema upgrade with backup).");
        return 0;
    }

    // ------------------------------------------------------------ streamed reader

    private static void StreamedReader(string root)
    {
        int files = 0, differ = 0;
        void Same(string text, string what)
        {
            files++;
            string path = Path.Combine(root, "stream.lss");
            File.WriteAllText(path, text);
            string expected, actual;
            try { var (run, report) = LssFile.Parse(LssFile.ReadXml(path)); expected = LssFile.Serialize(run) + "\n" + LssFile.Fingerprint(run) + report.Describe(); }
            catch (LayoutFormatException ex) { expected = "error"; _ = ex; }
            try { var (run, report) = LssFile.Load(path); actual = LssFile.Serialize(run) + "\n" + LssFile.Fingerprint(run) + report.Describe(); }
            catch (LayoutFormatException ex) { actual = "error"; _ = ex; }
            if (expected != actual) { differ++; if (differ <= 3) Failures.Add($"streamed reader differs from the document reader: {what}"); }
        }
        // Everything a file can hold, as LinuXSplit writes it.
        Same(LssFile.Serialize(StorageTests.Rich()), "rich file");
        // Hand-written variants: legacy times, RunHistory, pre-1.2 PB after SplitTimes, duplicates, namespaces, odd order.
        Same("""
            <?xml version="1.0" encoding="UTF-8"?>
            <Run version="1.4">
              <Segments>
                <Segment><Name>A</Name><SplitTimes><SplitTime name="Personal Best">00:01:00</SplitTime></SplitTimes><PersonalBestSplitTime><RealTime>00:00:59</RealTime></PersonalBestSplitTime>
                  <BestSegmentTime>00:00:50</BestSegmentTime><SegmentHistory><Time id="2">00:00:55</Time><Time id="1"><RealTime>00:00:58</RealTime></Time><Time id="2"><GameTime>00:00:51</GameTime></Time><Time id="x"/></SegmentHistory>
                  <Name>Ignored second name</Name><SegmentHistory><Time id="9"><RealTime>00:00:01</RealTime></Time></SegmentHistory></Segment>
                <Segment/>
                <Junk/>
              </Segments>
              <GameName>First</GameName><GameName>Second</GameName>
              <RunHistory><Time id="1">00:01:00</Time><Time>00:02:00</Time></RunHistory>
              <AttemptHistory><Attempt id="5" started="01/02/2020 03:04:05" isStartedSynced="False"><RealTime>00:03:00</RealTime><PauseTime>00:00:01.5</PauseTime></Attempt></AttemptHistory>
              <x:GameName xmlns:x="urn:other">Namespaced</x:GameName>
              <Future a="1">keep <b>me</b>   </Future>
              <Metadata>
                <Run id="" />
                <Variables />
              </Metadata>
              <AttemptCount>-3</AttemptCount><Offset>-00:00:05</Offset>
            </Run>
            """, "legacy and irregular file");
        Same("<Run version=\"1.7.0\"><GameName>x</GameName></Run>", "no segments");
        Same("<Run><Segments><Segment><Name>A</Name><SegmentHistory><Time id=\"1\"><RealTime>nope</RealTime></Time></SegmentHistory></Segment></Segments></Run>", "invalid time");
        Same("<NotRun/>", "wrong root");
        Same("<?xml version=\"1.0\"?><!DOCTYPE Run [<!ENTITY a \"aaaa\">]><Run><GameName>&a;</GameName></Run>", "DTD refused");
        // Random files written by LinuXSplit from the irregular runs of the maintenance fuzz.
        for (int seed = 1; seed <= 60; seed++) Same(LssFile.Serialize(IncrementalMaintenanceTests.RandomRun(new Random(seed))), $"random file {seed}");
        Check(differ == 0, $"streamed reading equals the document reader ({files} files, {differ} different)");

        // Budgets: an oversized icon, raw element or record is refused with a message, not read into memory.
        string big = Path.Combine(root, "budget.lss");
        File.WriteAllText(big, "<Run><GameIcon><![CDATA[" + new string('A', 3 << 20) + "]]></GameIcon></Run>");
        Check(Throws(() => LssReader.Read(big, new NullSink(), limits: LssReader.Limits.Default with { MaxIconChars = 1 << 20 })), "an icon over its budget is refused");
        File.WriteAllText(big, "<Run><Metadata>" + string.Concat(Enumerable.Repeat("<v>xxxxxxxxxx</v>", 200_000)) + "</Metadata></Run>");
        Check(Throws(() => LssReader.Read(big, new NullSink(), limits: LssReader.Limits.Default with { MaxRawElementChars = 1 << 20 })), "raw XML over its budget is refused");
        File.WriteAllText(big, "<Run><Segments><Segment><SegmentHistory><Time id=\"1\"><RealTime>" + new string('1', 200_000) + "</RealTime></Time></SegmentHistory></Segment></Segments></Run>");
        Check(Throws(() => LssReader.Read(big, new NullSink())), "a history record over its budget (64 Ki characters) is refused");
        File.WriteAllText(big, "<Run><Segments>" + string.Concat(Enumerable.Repeat("<Segment/>", 50)) + "</Segments></Run>");
        Check(Throws(() => LssReader.Read(big, new NullSink(), limits: LssReader.Limits.Default with { MaxSegments = 10 })), "too many segments are refused");
        File.Delete(big);
    }

    private static bool Throws(Action a)
    {
        try { a(); return false; }
        catch (LayoutFormatException) { return true; }
    }

    private sealed class NullSink : ILssSink
    {
        public void SegmentStarted(int index, Segment segment) { }
        public void History(int segment, int attemptId, TimePair time) { }
        public void SegmentEnded(int index, Segment segment) { }
    }

    /// <summary>A file above the former 64 MB limit, written by LinuXSplit and read back from disk (memory and library).</summary>
    private static void LargeFile(string root)
    {
        var run = ScaleData.Generate(100, 26_000, seed: 3);
        string path = Path.Combine(root, "large.lss");
        LssFile.Save(run, path);
        long bytes = new FileInfo(path).Length;
        Check(bytes > 64 << 20, $"the large test file is above 64 MiB ({bytes / 1048576} MiB)");
        var sw = Stopwatch.StartNew();
        var (back, _) = LssFile.Load(path);
        double read = sw.Elapsed.TotalSeconds;
        Check(LssFile.Hash(back) == LssFile.Hash(run), "a file above 64 MiB is read from disk, identical to what was written" + FirstDifference(back, run));
        using var lib = LibraryDatabase.Open(Path.Combine(root, "large.db"), create: true);
        sw.Restart();
        var imported = lib.Import(path, new LibraryDatabase.Source(path, null));
        double import = sw.Elapsed.TotalSeconds;
        Check(imported.ContentHash == LibraryDatabase.ContentHash(new RunCopy(run, [.. run.Segments.Select(s => s.SegmentHistory)])), "the streamed import's content hash equals the in-memory hash");
        string exported = Path.Combine(root, "large-export.lss");
        sw.Restart();
        lib.Export(imported.Id, exported);
        double export = sw.Elapsed.TotalSeconds;
        Check(File.ReadAllBytes(exported).AsSpan().SequenceEqual(File.ReadAllBytes(path)), "imported into the library and exported again: byte-identical to LinuXSplit's file");
        Notes.Add($"{bytes / 1048576.0:0} MiB file ({run.Segments.Sum(s => s.SegmentHistory.Count):N0} history entries): read {read:0.0} s, streamed import {import:0.0} s, streamed export {export:0.0} s");
        File.Delete(path);
        File.Delete(exported);
    }

    // ------------------------------------------------------------ on demand

    private static void OpenReadsNoHistory(string root)
    {
        using var lib = LibraryDatabase.Open(Path.Combine(root, "open.db"), create: true);
        var run = ScaleData.Generate(40, 3000, seed: 5);
        long id = lib.Add(run);
        long before = lib.Store.Queries;
        var loaded = lib.Open(id);
        Check(lib.Store.Queries == before, $"opening a library run reads no history ({lib.Store.Queries - before} history queries)");
        Check(loaded.Run.Segments.All(s => s.SegmentHistory.IsStoredView) && loaded.Run.Segments.Sum(s => s.SegmentHistory.Count) == run.Segments.Sum(s => s.SegmentHistory.Count),
            "the opened run's histories are views of the database with the right sizes");
        before = lib.Store.Queries;
        var e = new TimerEngine(loaded.Run) { ManualRepeatGuard = TimeSpan.Zero };
        _ = e.Snapshot();
        long frame = lib.Store.Queries - before;
        long skipped = run.Segments.Sum(s => s.SegmentHistory.Count(e => e.Value.RealTime is null) + s.SegmentHistory.Count(e => e.Value.GameTime is null));
        long entries = run.Segments.Sum(s => s.SegmentHistory.Count);
        Notes.Add($"40×3000 first frame without a cached Sum of Best: {frame:N0} indexed queries ({skipped:N0} entries without a time, {entries:N0} entries)");
        Check(frame <= 4 * 40 + 2 * skipped, $"the first frame (Sum of Best with skipped splits) reads only entries without a time ({frame} indexed queries)");
        var wait = Stopwatch.StartNew(); // the first frame started the calculation in the background
        while (e.ComparisonsCalculating && wait.Elapsed < TimeSpan.FromMinutes(2)) Thread.Sleep(10);
        before = lib.Store.Queries;
        _ = e.Snapshot();
        long one = lib.Store.Queries - before;
        _ = e.Snapshot();
        Check(lib.Store.Queries == before, $"once calculated, later frames read no history ({one}, {lib.Store.Queries - before - one}; calculating {e.ComparisonsCalculating}; {e.LastCalculationError})");
        var mem = new TimerEngine(LssRoundTrip(run, root)) { ManualRepeatGuard = TimeSpan.Zero };
        foreach (var m in new[] { TimingMethod.RealTime, TimingMethod.GameTime })
            foreach (string c in ComparisonNames.Generated)
                Check(e.ComparisonTimes(c, m)!.SequenceEqual(mem.ComparisonTimes(c, m)!), $"{c} ({m}) from the library equals the in-memory calculation");
        long passes = lib.Store.Queries - before;
        Notes.Add($"40×3000: open {0} history queries; all generated comparisons, both methods: {passes:N0} batched history queries");
    }

    private static void ImportedEntryOpensWithCache(string root)
    {
        var run = ScaleData.Generate(25, 1200, seed: 21);
        string file = Path.Combine(root, "cache.lss");
        LssFile.Save(run, file);
        using var lib = LibraryDatabase.Open(Path.Combine(root, "cache.db"), create: true);
        long id = lib.Import(file).Id;
        long before = lib.Store.Queries;
        var opened = lib.Open(id);
        var e = new TimerEngine(opened.Run) { ManualRepeatGuard = TimeSpan.Zero };
        e.AdoptStoredState(opened.Run, opened.Maintained, opened.Cache);
        _ = e.Snapshot();
        foreach (var m in new[] { TimingMethod.RealTime, TimingMethod.GameTime })
            foreach (string c in ComparisonNames.Generated) _ = e.ComparisonTimes(c, m);
        Check(opened.Cache.Count > 0 && lib.Store.Queries == before, $"an imported entry opens with its comparisons calculated: first frame and every generated comparison without reading history ({lib.Store.Queries - before} queries)");
        var mem = new TimerEngine(LssFile.Load(file).Run);
        foreach (var m in new[] { TimingMethod.RealTime, TimingMethod.GameTime })
        {
            Check(e.SumOfBest(m) == mem.SumOfBest(m), $"the cached Sum of Best ({m}) equals the calculation");
            foreach (string c in ComparisonNames.Generated)
                Check(e.ComparisonTimes(c, m)!.SequenceEqual(mem.ComparisonTimes(c, m)!), $"the cached {c} ({m}) equals the calculation");
        }
        File.Delete(file);
    }

    private static void BackgroundComparisons(string root)
    {
        using var lib = LibraryDatabase.Open(Path.Combine(root, "background.db"), create: true);
        var run = ScaleData.Generate(40, 4000, seed: 23);
        long id = lib.Add(run); // added without a comparison cache: the first display needs the calculation
        var opened = lib.Open(id);
        var clock = new Clock();
        var e = new TimerEngine(opened.Run, clock) { ManualRepeatGuard = TimeSpan.Zero };
        var mem = new TimerEngine(LssRoundTrip(run, root), clock) { ManualRepeatGuard = TimeSpan.Zero };
        foreach (var x in new[] { e, mem }) x.SelectComparison(ComparisonNames.AverageSegments);
        int ready = 0;
        e.CalculationsReady += () => Interlocked.Increment(ref ready);
        var first = e.Snapshot();
        Check(first.ComparisonsCalculating && first.Segments.All(s => s.ComparisonMs is null) && first.SumOfBestMs is null,
            "library splits without a cache: the first frame shows comparisons as being calculated, without values");

        // Frames during the calculation show nothing or exactly the current data's values; a reset meanwhile (new
        // data) discards the older calculation.
        int frames = 0, wrong = 0, pendingFrames = 0;
        bool resetDone = false;
        var deadline = Stopwatch.StartNew();
        while (deadline.Elapsed < TimeSpan.FromSeconds(120))
        {
            var snap = e.Snapshot();
            frames++;
            var expected = mem.ComparisonTimes(ComparisonNames.AverageSegments, TimingMethod.RealTime)!;
            if (snap.ComparisonsCalculating) pendingFrames++;
            for (int i = 0; i < snap.Segments.Count; i++)
            {
                var shown = snap.Segments[i].ComparisonMs;
                if (shown is not null && shown != expected[i]?.TotalMilliseconds) wrong++;
            }
            if (snap.SumOfBestMs is { } sob && sob != mem.SumOfBest(TimingMethod.RealTime)?.TotalMilliseconds) wrong++;
            if (!resetDone && frames == 3)
            {
                foreach (var x in new[] { e, mem })
                {
                    x.Execute(TimerCommand.Start);
                    for (int i = 0; i < 12; i++) { clock.Now += TimeSpan.FromSeconds(30); x.Execute(TimerCommand.Split); }
                    x.Execute(TimerCommand.Reset);
                }
                resetDone = true;
            }
            if (resetDone && frames > 5 && !snap.ComparisonsCalculating && !e.ComparisonsCalculating) break;
            Thread.Sleep(5);
        }
        var last = e.Snapshot();
        var final = mem.ComparisonTimes(ComparisonNames.AverageSegments, TimingMethod.RealTime)!;
        Check(wrong == 0, $"no frame showed values of older data ({frames} frames, {pendingFrames} while calculating, {wrong} wrong values)");
        Check(!last.ComparisonsCalculating && last.Segments.Select(s => s.ComparisonMs).SequenceEqual(final.Select(t => t?.TotalMilliseconds))
              && last.SumOfBestMs == mem.SumOfBest(TimingMethod.RealTime)?.TotalMilliseconds,
            "after the background calculation the comparison and the Sum of Best equal the in-memory timer's");
        Check(ready > 0, "displays are told when the calculation is done");
        Check(last.PbChance == mem.Snapshot().PbChance, $"PB chance from the background curves equals the in-memory timer's ({last.PbChance} / {mem.Snapshot().PbChance})");
        foreach (var m in new[] { TimingMethod.RealTime, TimingMethod.GameTime })
            foreach (string c in ComparisonNames.Generated)
                Check(e.ComparisonTimes(c, m)!.SequenceEqual(mem.ComparisonTimes(c, m)!), $"{c} ({m}) after background calculation equals the in-memory timer");
        Notes.Add($"background comparisons: {frames} frames, {pendingFrames} while calculating, {ready} calculation(s) completed");
    }

    /// <summary>Where two runs' serializations first differ (failure detail), or "".</summary>
    private static string FirstDifference(Run a, Run b)
    {
        string[] x = LssFile.Serialize(a).Split('\n'), y = LssFile.Serialize(b).Split('\n');
        for (int i = 0; i < Math.Max(x.Length, y.Length); i++)
        {
            string l = i < x.Length ? x[i].Trim() : "(end)", r = i < y.Length ? y[i].Trim() : "(end)";
            if (l != r) return $" (line {i + 1}: {l[..Math.Min(l.Length, 160)]} | {r[..Math.Min(r.Length, 160)]})";
        }
        for (int i = 0; i < Math.Min(a.AttemptHistory.Count, b.AttemptHistory.Count); i++)
            if (a.AttemptHistory[i] != b.AttemptHistory[i]) return $" (attempt {i}: {a.AttemptHistory[i]} | {b.AttemptHistory[i]})";
        for (int i = 0; i < Math.Min(a.Segments.Count, b.Segments.Count); i++)
        {
            var (x1, y1) = (a.Segments[i], b.Segments[i]);
            if (x1.Name != y1.Name || x1.Icon != y1.Icon || x1.PersonalBestSplitTime != y1.PersonalBestSplitTime || x1.BestSegmentTime != y1.BestSegmentTime)
                return $" (segment {i} fields: {x1.PersonalBestSplitTime}/{x1.BestSegmentTime} | {y1.PersonalBestSplitTime}/{y1.BestSegmentTime})";
            if (!x1.SegmentHistory.SequenceEqual(y1.SegmentHistory)) return $" (segment {i} history)";
        }
        return $" (serializations equal; hashes differ; header {a.Offset}/{b.Offset} {a.AttemptCount}/{b.AttemptCount} icon {a.GameIcon?.Length}/{b.GameIcon?.Length} meta {a.MetadataXml == b.MetadataXml} as {a.AutoSplitterSettingsXml == b.AutoSplitterSettingsXml} unknown {a.UnknownXml.SequenceEqual(b.UnknownXml)})";
    }

    private static Run LssRoundTrip(Run run, string root)
    {
        string path = Path.Combine(root, "roundtrip.lss");
        LssFile.Save(run, path);
        var back = LssFile.Load(path).Run;
        File.Delete(path);
        return back;
    }

    private static void SaveWritesOnlyChanges(string root)
    {
        using var lib = LibraryDatabase.Open(Path.Combine(root, "save.db"), create: true);
        var run = ScaleData.Generate(50, 4000, seed: 9);
        long id = lib.Add(run);
        var loaded = lib.Open(id);
        var e = new TimerEngine(loaded.Run) { ManualRepeatGuard = TimeSpan.Zero };
        e.ReplaceRun(loaded.Run, loaded.Maintained, loaded.Cache);
        Check(loaded.Maintained == e.RunMaintained, "the upkeep state survives opening");
        var clock = new ManualTimerClock();
        var timed = new TimerEngine(loaded.Run, clock) { ManualRepeatGuard = TimeSpan.Zero };
        timed.ReplaceRun(loaded.Run, loaded.Maintained, loaded.Cache);
        timed.Execute(TimerCommand.Start);
        // A slow attempt (no new best segment or Personal Best): the save writes its own rows only.
        for (int i = 0; i < 50; i++) { clock.Advance(TimeSpan.FromSeconds(400)); timed.Execute(TimerCommand.Split); }
        long before = lib.Store.Queries;
        timed.Execute(TimerCommand.Reset);
        long resetQueries = lib.Store.Queries - before;
        var copy = timed.CopyRunForSaving();
        before = lib.Store.Queries;
        var sw = Stopwatch.StartNew();
        lib.Save(id, copy);
        double ms = sw.Elapsed.TotalMilliseconds;
        Check(lib.Store.Queries == before, $"saving reads no history through the store ({lib.Store.Queries - before})");
        Check(lib.LastSaveRows <= 2 * 50 + 3, $"a save after one attempt writes that attempt's rows ({lib.LastSaveRows}: history, segment sizes, attempt, run)");
        Notes.Add($"50×4000: reset with upkeep {resetQueries} history queries (maintained: {loaded.Maintained}); save {ms:0.0} ms, {lib.LastSaveRows} rows");
        var again = lib.LoadInMemory(id);
        Check(LssFile.Hash(again) == LssFile.Hash(MaterializedClone(timed)), "the saved entry equals the timer's run");
        // A second save writes nothing more for the history (entries already written are skipped).
        lib.Save(id, timed.CopyRunForSaving());
        Check(lib.LastSaveRows <= 2, $"a second save without changes writes no history rows ({lib.LastSaveRows})");
    }

    /// <summary>
    /// A library file replaced at the same path while the process runs (a backup copied over it, a library created
    /// again): opening it reads the new file, not the replaced one, and a save writes every entry the new file lacks,
    /// even one this process saved with the same value into the old file. (Found by the storage soak: the history
    /// store is shared per path and kept reading the deleted file.)
    /// </summary>
    private static void ReplacedFile(string root)
    {
        string path = Path.Combine(root, "replaced.db"), other = Path.Combine(root, "replacement.db");
        var first = ScaleData.Generate(5, 50, seed: 1);
        var second = ScaleData.Generate(5, 50, seed: 2);
        TimerEngine Attempt(LibraryDatabase lib)
        {
            var opened = lib.Open(1);
            var clock = new ManualTimerClock();
            var e = new TimerEngine(opened.Run, clock) { ManualRepeatGuard = TimeSpan.Zero };
            e.AdoptStoredState(opened.Run, opened.Maintained, opened.Cache);
            e.Execute(TimerCommand.Start);
            for (int i = 0; i < 3; i++) { clock.Advance(TimeSpan.FromSeconds(77)); e.Execute(TimerCommand.Split); }
            e.Execute(TimerCommand.Reset);
            lib.Save(1, e.CopyRunForSaving());
            return e;
        }
        using (var lib = LibraryDatabase.Open(path, create: true)) { lib.Add(first); Attempt(lib); }
        using (var lib = LibraryDatabase.Open(other, create: true)) lib.Add(second);
        foreach (string suffix in new[] { "", "-wal", "-shm" }) File.Delete(path + suffix);
        File.Move(other, path);
        using (var lib = LibraryDatabase.Open(path))
        {
            var read = lib.LoadInMemory(1);
            Check(read.Segments.Select(x => x.SegmentHistory.ToList()).SelectMany(x => x).SequenceEqual(second.Segments.SelectMany(x => x.SegmentHistory)),
                "a library replaced at the same path is read from the new file");
            var e = Attempt(lib); // the same attempt: the same entries, with the same values, as saved into the old file
            var expected = MaterializedClone(e);
            Check(LssFile.Hash(lib.LoadInMemory(1)) == LssFile.Hash(expected) && lib.HistoryEntries(1) == expected.Segments.Sum(x => x.SegmentHistory.Count),
                "a save into the replaced library writes the entries saved into the old file before");
        }
    }

    /// <summary>
    /// The store's session log (older values for views taken before a save) keeps only what a live view can need: a view
    /// kept through 300 saves keeps its state, and once no view needs the values the log shrinks. (Found by the storage
    /// soak: the log grew by every save of a session.) The test collects garbage to check that views are held weakly;
    /// the product never forces a collection.
    /// </summary>
    private static void SessionLogBounded(string root)
    {
        using var lib = LibraryDatabase.Open(Path.Combine(root, "session-log.db"), create: true);
        long id = lib.Add(ScaleData.Generate(10, 200, seed: 4));
        var opened = lib.Open(id);
        var clock = new ManualTimerClock();
        var e = new TimerEngine(opened.Run, clock) { ManualRepeatGuard = TimeSpan.Zero };
        e.AdoptStoredState(opened.Run, opened.Maintained, opened.Cache);
        void Attempts(int count)
        {
            for (int i = 0; i < count; i++)
            {
                e.Execute(TimerCommand.Start);
                for (int s = 0; s < 3; s++) { clock.Advance(TimeSpan.FromSeconds(50 + i % 7)); e.Execute(TimerCommand.Split); }
                e.Execute(TimerCommand.Reset);
                lib.Save(id, e.CopyRunForSaving());
            }
        }
        // An old view, kept alive during 300 saves (in its own frame, so no temporary keeps it alive afterwards).
        var (weak, withView) = KeepViewDuringSaves(e.Run.Segments[1].SegmentHistory, () => Attempts(300), lib.Store);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        Check(!weak.IsAlive, "the store holds its views weakly");
        Attempts(70); // the next prune finds no older view
        long without = lib.Store.SessionState.Logged;
        Check(withView >= 300 && without < withView / 2, $"the session log keeps only what live views need ({withView} logged writes while an old view lived, {without} after)");
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static (WeakReference View, long Logged) KeepViewDuringSaves(HistoryMap live, Action saves, HistoryStore store)
    {
        var view = live.Copy();
        var before = view.ToList();
        saves();
        Check(view.ToList().SequenceEqual(before), "a view taken before 300 saves keeps its state");
        return (new WeakReference(view), store.SessionState.Logged);
    }

    private static Run MaterializedClone(TimerEngine e)
    {
        var run = e.CloneRun();
        foreach (var s in run.Segments) s.ReplaceHistory(new HistoryMap(s.SegmentHistory));
        return run;
    }

    private static void CopiesKeepTheirState(string root)
    {
        using var lib = LibraryDatabase.Open(Path.Combine(root, "copies.db"), create: true);
        var run = ScaleData.Generate(5, 100, seed: 2);
        long id = lib.Add(run);
        var opened = lib.Load(id);
        var editorCopy = opened.Clone(shareHistory: false); // an editor's copy, taken before the timer records more
        var expected = editorCopy.Segments.Select(s => s.SegmentHistory.ToArray()).ToList();
        int next = opened.AttemptHistory.Max(a => a.Index) + 1;
        foreach (var s in opened.Segments) s.SegmentHistory[next] = new TimePair(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
        opened.Segments[0].SegmentHistory.Remove(1);
        opened.AttemptHistory.Add(new Attempt(next, default, null, null, null));
        lib.Save(id, new RunCopy(opened, [.. opened.Segments.Select(s => s.SegmentHistory.Snapshot())]));
        bool same = editorCopy.Segments.Select(s => s.SegmentHistory.ToArray()).Zip(expected).All(p => p.First.SequenceEqual(p.Second));
        Check(same, "a copy taken before a save still shows its own history afterwards (no new attempt, no removed entry)");
        Check(opened.Segments[0].SegmentHistory.ContainsKey(next) && !opened.Segments[0].SegmentHistory.ContainsKey(1), "the saved run shows its changes");
        var reloaded = lib.LoadInMemory(id);
        Check(reloaded.Segments[0].SegmentHistory.ContainsKey(next) && !reloaded.Segments[0].SegmentHistory.ContainsKey(1), "the database has the changes");
    }

    private static void EditsAndReorder(string root)
    {
        using var lib = LibraryDatabase.Open(Path.Combine(root, "edits.db"), create: true);
        var run = ScaleData.Generate(6, 300, seed: 4);
        long id = lib.Add(run);
        var opened = lib.Load(id);
        var editor = new RunEditor(opened);
        editor.Move([0], 3);
        editor.Move([5], 1);
        var edited = editor.Build();
        var expected = edited.Clone(shareHistory: false);
        foreach (var s in expected.Segments) s.ReplaceHistory(new HistoryMap(s.SegmentHistory));
        lib.Save(id, new RunCopy(edited, [.. edited.Segments.Select(s => s.SegmentHistory.Snapshot())]));
        Check(lib.LastSaveRows < 50, $"reordering segments moves rows instead of copying history ({lib.LastSaveRows} rows)");
        Check(LssFile.Hash(lib.LoadInMemory(id)) == LssFile.Hash(expected), "reordered segments keep their histories");
        // Clearing a history (in memory afterwards) and deleting attempts.
        var again = lib.Load(id);
        var e2 = new RunEditor(again);
        e2.ClearSegmentHistory();
        var cleared = e2.Build();
        lib.Save(id, new RunCopy(cleared, [.. cleared.Segments.Select(s => s.SegmentHistory.Snapshot())]));
        Check(lib.LoadInMemory(id).Segments.All(s => s.SegmentHistory.Count == 0), "a cleared history is saved");
        Check(Throws<StaleHistoryException>(() => _ = again.Segments[0].SegmentHistory.ToArray()),
            "a view of a history that was replaced and saved reports that it is out of date instead of mixing old and new");
    }

    private static bool Throws<T>(Action a) where T : Exception
    {
        try { a(); return false; }
        catch (T) { return true; }
    }

    // ------------------------------------------------------------ equivalence

    /// <summary>
    /// Random timer sessions on the same splits, one engine with the history in memory (as from a .lss file), one opened
    /// from the library (saved after every reset, sometimes reopened with its cache). Compared after every command:
    /// runs, Sum of Best and every generated comparison in both timing methods; at the end the library entry is
    /// exported and compared with the file the in-memory run writes.
    /// </summary>
    private static void Equivalence(string root, int sessions, int seed0)
    {
        string db = Path.Combine(root, "equivalence.db");
        using var lib = LibraryDatabase.Open(db, create: true);
        int failures = 0, resets = 0, reopened = 0;
        long comparisons = 0, materializedChecks = 0;
        for (int seed = seed0; seed < seed0 + sessions; seed++)
        {
            var rng = new Random(seed);
            var run = IncrementalMaintenanceTests.RandomRun(rng);
            long id = lib.Add(run);
            var clockA = new Clock();
            var clockB = new Clock();
            var a = new TimerEngine(run.Clone(), clockA) { ManualRepeatGuard = TimeSpan.Zero };
            var b = new TimerEngine(LinuxSplit.Timing.Run.Create("x", "y", "z"), clockB) { ManualRepeatGuard = TimeSpan.Zero };
            var opened = lib.Open(id);
            b.ReplaceRun(opened.Run, opened.Maintained, opened.Cache);
            string? difference = null;
            int steps = rng.Next(30, 200);
            for (int step = 0; step < steps && difference is null; step++)
            {
                var advance = TimeSpan.FromMilliseconds(rng.Next(0, 4000));
                clockA.Now += advance;
                clockB.Now += advance;
                if (a.Phase == RunPhase.NotRunning && rng.Next(10) == 0)
                {
                    var edit = Edit(rng);
                    var ea = a.CloneRun();
                    var eb = b.CloneRun();
                    edit(ea);
                    edit(eb);
                    a.ReplaceRun(ea);
                    b.ReplaceRun(eb);
                    lib.Save(id, b.CopyRunForSaving());
                    continue;
                }
                var command = Pick(rng, a);
                bool reset = command is TimerCommand.Reset or TimerCommand.ResetWithoutSaving or TimerCommand.ResetAndSetAsPB;
                TimeSpan? value = command == TimerCommand.SetGameTime ? TimeSpan.FromMilliseconds(rng.Next(0, 200000)) : null;
                a.Execute(command, value: value);
                b.Execute(command, value: value);
                if (reset)
                {
                    resets++;
                    lib.Save(id, b.CopyRunForSaving());
                    if (rng.Next(4) == 0)
                    {
                        // Reopen from the library (cache and upkeep state as saved).
                        var re = lib.Open(id);
                        b.ReplaceRun(re.Run, re.Maintained, re.Cache);
                        a.ReplaceRun(a.CloneRun());
                        reopened++;
                    }
                }
                difference = Compare(a.CloneRun(), b.CloneRun());
                if (difference is null && (reset || rng.Next(8) == 0))
                {
                    foreach (var m in new[] { TimingMethod.RealTime, TimingMethod.GameTime })
                    {
                        if (a.SumOfBest(m) != b.SumOfBest(m)) { difference = $"Sum of Best {m}"; break; }
                        foreach (string c in ComparisonNames.Generated)
                        {
                            comparisons++;
                            if (!a.ComparisonTimes(c, m)!.SequenceEqual(b.ComparisonTimes(c, m)!)) { difference = $"{c} {m}"; break; }
                        }
                    }
                    if (difference is null && reset)
                    {
                        materializedChecks++;
                        difference = MaterializedDifference(b.CloneRun());
                    }
                }
                if (difference is not null) difference = $"seed {seed}, step {step} ({command}): {difference}";
            }
            if (difference is null && a.Phase == RunPhase.NotRunning)
            {
                // The library entry, exported, is the file the in-memory run writes.
                lib.Save(id, b.CopyRunForSaving());
                string file = Path.Combine(root, "equivalence.lss");
                lib.Export(id, file);
                if (File.ReadAllText(file) != LssFile.Serialize(a.Run)) difference = $"seed {seed}: export differs from the in-memory file";
                File.Delete(file);
            }
            if (difference is not null)
            {
                failures++;
                if (failures <= 5) Failures.Add("memory and library give the same timer results: " + difference);
            }
            lib.Remove(id);
        }
        Check(failures == 0, $"memory and library: {sessions} sessions, {failures} different");
        Notes.Add($"equivalence: {sessions} random sessions, {resets:N0} resets (each saved), {reopened} reopenings, {comparisons:N0} generated comparisons compared, " +
                  $"{materializedChecks:N0} background calculations read once vs streamed, {failures} different");
    }

    private static readonly System.Reflection.MethodInfo MaterializeMethod =
        typeof(TimerEngine).GetMethod("Materialize", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
    private static readonly System.Reflection.MethodInfo CurveMethod =
        typeof(GoalComparison).GetMethod("SegmentCurve", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;

    /// <summary>
    /// The background calculation's inputs read once into memory (<c>TimerEngine.Materialize</c>) give exactly the
    /// streamed results: every generated comparison (simple and full Sum of Best), the Best Segments branches and every
    /// PB chance curve. Null when equal.
    /// </summary>
    internal static string? MaterializedDifference(Run stored)
    {
        if (!stored.Segments.Any(s => s.SegmentHistory.IsStoredView)) return null;
        var memory = stored.Clone();
        if (!(bool)MaterializeMethod.Invoke(null, [memory])!) return null;
        if (memory.Segments.Any(s => s.SegmentHistory.IsStoredView)) return "materialized copy still reads the library";
        foreach (var m in new[] { TimingMethod.RealTime, TimingMethod.GameTime })
        {
            var bs = SumOfSegments.BestBranches(stored, m);
            var bm = SumOfSegments.BestBranches(memory, m);
            foreach (bool simple in new[] { false, true })
                foreach (string c in ComparisonNames.Generated)
                {
                    var x = ComparisonGenerator.Generate(stored, c, m, simple, c == ComparisonNames.BestSegments && !simple ? bs : null);
                    var y = ComparisonGenerator.Generate(memory, c, m, simple, c == ComparisonNames.BestSegments && !simple ? bm : null);
                    if ((x is null) != (y is null) || (x is not null && !x.SequenceEqual(y!))) return $"materialized {c} {m} simple={simple}";
                }
            for (int i = 0; i < stored.Segments.Count; i++)
                foreach (bool skip in i == 0 ? new[] { false } : new[] { false, true })
                {
                    var x = (List<(double W, TimeSpan T)>?)CurveMethod.Invoke(null, [stored, m, i, skip]);
                    var y = (List<(double W, TimeSpan T)>?)CurveMethod.Invoke(null, [memory, m, i, skip]);
                    if ((x is null) != (y is null) || (x is not null && !x.SequenceEqual(y!))) return $"materialized PB chance curve {i} {m} skip={skip}";
                }
        }
        return null;
    }

    internal static Action<Run> Edit(Random rng)
    {
        int kind = rng.Next(4), pick = rng.Next(1000), value = rng.Next(-200, 3000), value2 = rng.Next(0, 3000), offset = rng.Next(-5000, 2000);
        int seed = rng.Next();
        return edited =>
        {
            var s = edited.Segments[pick % edited.Segments.Count];
            switch (kind)
            {
                case 0: s.BestSegmentTime = pick % 3 == 0 ? default : new TimePair(TimeSpan.FromMilliseconds(value), TimeSpan.FromMilliseconds(value2)); break;
                case 1:
                    var r = new Random(seed);
                    if (edited.AttemptHistory.Count > 0)
                        RunMaintenance.DeleteAttempts(edited, edited.AttemptHistory.Where(_ => r.Next(4) == 0).Select(x => x.Index).ToList());
                    break;
                case 2: edited.Offset = TimeSpan.FromMilliseconds(offset); break;
                default: s.SegmentHistory.Clear(); break; // a history replaced in memory
            }
        };
    }

    internal static TimerCommand Pick(Random rng, TimerEngine e)
    {
        if (e.Phase == RunPhase.NotRunning) return TimerCommand.Start;
        return rng.Next(100) switch
        {
            < 45 => TimerCommand.Split,
            < 52 => TimerCommand.SkipSplit,
            < 57 => TimerCommand.UndoSplit,
            < 61 => TimerCommand.TogglePause,
            < 64 => TimerCommand.InitializeGameTime,
            < 68 => TimerCommand.SetGameTime,
            < 70 => TimerCommand.PauseGameTime,
            < 72 => TimerCommand.ResumeGameTime,
            < 80 => TimerCommand.Reset,
            < 86 => TimerCommand.ResetWithoutSaving,
            < 88 => TimerCommand.ResetAndSetAsPB,
            _ => TimerCommand.Split,
        };
    }

    internal static string? Compare(Run x, Run y)
    {
        if (x.AttemptHistory.Count != y.AttemptHistory.Count) return "attempt count";
        for (int i = 0; i < x.AttemptHistory.Count; i++)
            if (x.AttemptHistory[i] != y.AttemptHistory[i]) return $"attempt {i}";
        if (x.Segments.Count != y.Segments.Count) return "segments";
        for (int i = 0; i < x.Segments.Count; i++)
        {
            Segment a = x.Segments[i], b = y.Segments[i];
            if (a.BestSegmentTime != b.BestSegmentTime) return $"best segment {i}";
            if (a.PersonalBestSplitTime != b.PersonalBestSplitTime) return $"PB {i}";
            if (a.SegmentHistory.Count != b.SegmentHistory.Count || !a.SegmentHistory.SequenceEqual(b.SegmentHistory)) return $"history of segment {i}";
            if (a.SegmentHistory.FirstKey != b.SegmentHistory.FirstKey || a.SegmentHistory.LastKey != b.SegmentHistory.LastKey) return $"first/last key of segment {i}";
        }
        return x.Offset == y.Offset && x.AttemptCount == y.AttemptCount ? null : "run fields";
    }

    internal sealed class Clock : ITimerClock
    {
        public TimeSpan Now { get; set; }
        public DateTimeOffset WallClock => DateTimeOffset.UnixEpoch + Now;
    }

    // ------------------------------------------------------------ import and export safety

    private static void ImportFailures(string root)
    {
        string db = Path.Combine(root, "import.db");
        using var lib = LibraryDatabase.Open(db, create: true);
        var run = ScaleData.Generate(20, 2000, seed: 8);
        string file = Path.Combine(root, "import.lss");
        LssFile.Save(run, file);
        byte[] original = File.ReadAllBytes(file);
        using (var cancel = new CancellationTokenSource())
        {
            var progress = new SyncProgress<LssProgress>(p => { if (p.Records > 5000) cancel.Cancel(); });
            Check(Throws<OperationCanceledException>(() => lib.Import(file, null, "", progress, cancel.Token)), "a cancelled import stops");
        }
        Check(lib.ListRuns().Count == 0 && lib.TableRows().All(t => t.Rows == 0 || t.Table is "games" or "categories" or "assets") && lib.TableRows().First(t => t.Table == "segment_history").Rows == 0,
            "a cancelled import leaves nothing in the library");
        string broken = Path.Combine(root, "broken.lss");
        File.WriteAllBytes(broken, original[..(original.Length * 2 / 3)]);
        Check(Throws<LayoutFormatException>(() => lib.Import(broken)), "a truncated file is refused");
        Check(lib.ListRuns().Count == 0 && lib.TableRows().First(t => t.Table == "segment_history").Rows == 0, "a truncated file leaves nothing in the library");
        Check(File.ReadAllBytes(file).AsSpan().SequenceEqual(original), "the source file is unchanged");
        var ok = lib.Import(file);
        Check(LssFile.Hash(lib.LoadInMemory(ok.Id)) == LssFile.Hash(LssFile.Load(file).Run), "a complete import equals the file");
        Check(lib.CheckIntegrity().Count == 0, "the library is intact after failed imports");
        File.Delete(broken);
        File.Delete(file);
    }

    private sealed class SyncProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }

    private static void ExportSafety(string root)
    {
        using var lib = LibraryDatabase.Open(Path.Combine(root, "export.db"), create: true);
        long id = lib.Add(ScaleData.Generate(30, 3000, seed: 6));
        string target = Path.Combine(root, "existing.lss");
        File.WriteAllText(target, "the user's existing file");
        using (var cancel = new CancellationTokenSource())
        {
            var progress = new SyncProgress<long>(_ => cancel.Cancel());
            Check(Throws<OperationCanceledException>(() => lib.Export(id, target, progress, cancel.Token)), "a cancelled export stops");
        }
        Check(File.ReadAllText(target) == "the user's existing file", "a cancelled export leaves the existing file as it was");
        Check(Directory.GetFiles(root, "existing.lss*").Length == 1, "a cancelled export leaves no temporary file");
        string sha = lib.Export(id, target);
        Check(sha == Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(target))), "the export's checksum is the file's");
        var (exported, entry) = (LssFile.Load(target).Run, lib.LoadInMemory(id));
        Check(LssFile.Hash(exported) == LssFile.Hash(entry), "an export reads back as the entry" + FirstDifference(exported, entry));
        File.Delete(target);
    }

    // ------------------------------------------------------------ upgrade

    private static void Upgrade(string root)
    {
        // A version 1 library (as the previous release created it).
        string db = Path.Combine(root, "v1.db");
        var run = ScaleData.Generate(10, 500, seed: 12);
        long id;
        using (var lib = LibraryDatabase.Open(db, create: true)) id = lib.Add(run);
        using (var raw = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={db};Pooling=False"))
        {
            raw.Open();
            using var cmd = raw.CreateCommand();
            cmd.CommandText = "DROP TABLE comparison_cache; DROP INDEX attempts_by_id; DROP INDEX segment_history_skipped; ALTER TABLE runs DROP COLUMN maintained; ALTER TABLE segments DROP COLUMN history_count; PRAGMA user_version = 1;";
            cmd.ExecuteNonQuery();
        }
        Check(LibraryDatabase.FileVersion(db) == 1, "the test library is at version 1");
        string backup = Path.Combine(root, "before-upgrade.db");
        using (var lib = LibraryDatabase.Open(db, backupBeforeUpgrade: backup))
        {
            Check(File.Exists(backup) && LibraryDatabase.FileVersion(backup) == 1, "a verified copy of the version 1 library is made before the upgrade");
            Check(LibraryDatabase.FileVersion(db) == Schema.Version, "the library is upgraded");
            Check(LssFile.Hash(lib.LoadInMemory(id)) == LssFile.Hash(run), "the upgraded library holds the same splits");
            Check(lib.Load(id).Segments.Select(s => s.SegmentHistory.Count).SequenceEqual(run.Segments.Select(s => s.SegmentHistory.Count)), "history sizes are filled in by the upgrade");
        }
        foreach (var f in Directory.GetFiles(root, "v1.db*").Concat(Directory.GetFiles(root, "before-upgrade.db*"))) File.Delete(f);
    }
}

/// <summary>
/// Realistic synthetic splits for scale tests (Stage DB-J.8): early, middle and late resets, finished runs, skipped
/// splits (entries without times), missing game time, a few combined segments, the Personal Best's imported history,
/// golds and Personal Best consistent with the history, a custom comparison. Deterministic per seed.
/// </summary>
internal static class ScaleData
{
    public static Run Generate(int segments, int attempts, int seed = 1)
    {
        var run = Run.Create("Scale Test Game", $"{segments}x{attempts}", [.. Enumerable.Range(1, segments).Select(i => $"Segment {i}")]);
        run.CustomComparisons.Add("Goal");
        var rng = new Random(seed);
        var typical = Enumerable.Range(0, segments).Select(_ => 20_000 + rng.Next(0, 100_000)).ToArray(); // ms
        var best = new TimeSpan?[segments];
        var bestGame = new TimeSpan?[segments];
        TimeSpan? pb = null;
        TimePair[]? pbSplits = null;
        var started = new DateTimeOffset(2020, 1, 1, 18, 0, 0, TimeSpan.Zero);
        for (int id = 1; id <= attempts; id++)
        {
            // Where the attempt ends: many early resets, some in the middle, some finished.
            double roll = rng.NextDouble();
            int reached = roll < 0.35 ? rng.Next(0, Math.Max(1, segments / 10))
                : roll < 0.8 ? rng.Next(0, segments)
                : segments;
            bool gameTime = rng.Next(10) != 0;
            var real = TimeSpan.Zero;
            var game = TimeSpan.Zero;
            var splits = new TimePair[segments];
            bool skipping = false;
            for (int s = 0; s < reached; s++)
            {
                double skill = 1.0 - Math.Min(0.25, id / (double)attempts * 0.25);
                var r = TimeSpan.FromMilliseconds(typical[s] * skill * (0.9 + rng.NextDouble() * 0.4) + rng.Next(0, 999)) + TimeSpan.FromTicks(rng.Next(0, 10_000));
                var g = r - TimeSpan.FromMilliseconds(rng.Next(200, 3000));
                if (s < reached - 1 && rng.Next(60) == 0)
                {
                    // A skipped split: no time here, the next entry holds the combined segment.
                    run.Segments[s].SegmentHistory[id] = default;
                    real += r;
                    game += g;
                    skipping = true;
                    continue;
                }
                var entryReal = skipping ? r + r : r;
                var entryGame = skipping ? g + g : g;
                real += r;
                game += g;
                run.Segments[s].SegmentHistory[id] = new TimePair(entryReal, gameTime ? entryGame : null);
                if (!skipping)
                {
                    if (best[s] is not { } b || entryReal < b) best[s] = entryReal;
                    if (gameTime && (bestGame[s] is not { } bg || entryGame < bg)) bestGame[s] = entryGame;
                }
                skipping = false;
                splits[s] = new TimePair(real, gameTime ? game : null);
            }
            bool finished = reached == segments;
            var start = started.AddMinutes(id * 37 + rng.Next(0, 30));
            var time = finished ? new TimePair(real, gameTime ? game : null) : default;
            // Attempt dates have whole seconds in .lss files.
            run.AttemptHistory.Add(new Attempt(id, time, start, start + TimeSpan.FromSeconds(Math.Floor(real.TotalSeconds) + rng.Next(0, 20)),
                rng.Next(20) == 0 ? TimeSpan.FromSeconds(rng.Next(1, 60)) : null));
            if (finished && (pb is null || real < pb))
            {
                pb = real;
                pbSplits = splits;
            }
        }
        for (int s = 0; s < segments; s++)
        {
            run.Segments[s].BestSegmentTime = new TimePair(best[s], bestGame[s]);
            run.Segments[s].PersonalBestSplitTime = pbSplits is null ? default : pbSplits[s];
            run.Segments[s].Comparisons["Goal"] = pbSplits is null ? default : new TimePair(pbSplits[s].RealTime - TimeSpan.FromSeconds(1), null);
        }
        // The previous PB's imported history (LiveSplit keeps it below the smallest index).
        if (pbSplits is not null)
            for (int s = 0; s < segments; s++)
                if (run.Segments[s].SegmentHistory.TryGetValue(1, out var first) && first.RealTime is not null)
                    run.Segments[s].SegmentHistory[0] = new TimePair(first.RealTime + TimeSpan.FromSeconds(3), null);
        run.AttemptCount = attempts + rng.Next(0, 5);
        // The metadata and autosplitter elements as a saved file has them (the writer adds default elements when a run
        // has none, so a run without them would not read back identical).
        var header = LssFile.Parse(System.Xml.Linq.XDocument.Parse(LssFile.Serialize(Run.Create("x", "y", ["z"])), System.Xml.Linq.LoadOptions.PreserveWhitespace)).Run;
        run.MetadataXml = header.MetadataXml;
        run.AutoSplitterSettingsXml = header.AutoSplitterSettingsXml;
        return run;
    }
}
