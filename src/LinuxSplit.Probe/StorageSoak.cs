using System.Diagnostics;
using LinuxSplit.Configuration;
using LinuxSplit.Layout;
using LinuxSplit.Library;
using LinuxSplit.Timing;

/// <summary>
/// <c>storage-soak [MINUTES] [FOLDER]</c> (Stage DB-J.9): a long-running storage test on disposable files. One splits
/// file grows for the whole duration, as a runner's file does over many sessions: random timer sessions (splits, skips,
/// undo, pauses, game time, every kind of reset) run on two timers at once: one with the history in memory (the
/// <c>.lss</c> default) and one with the history in a library (read on demand, comparisons calculated in the
/// background). After every reset the library run is saved and both timers must agree.
/// <list type="bullet">
/// <item>Every reset: the Sum of Best and every generated comparison in both timing methods, after the background
/// calculation finished (no calculation error), and the displayed comparison values of the next frame.</item>
/// <item>Every 25 resets: the whole run (attempts, best segments, PB, every history entry) and a <c>.lss</c> save.</item>
/// <item>Every 40 resets: the library is closed and opened again with a quick integrity check, while the timer keeps its
/// run (as Settings does); every 1,000 resets the timer opens the run again (as after a restart).</item>
/// <item>Every 100 resets: an online backup (verified by the product), whose content hash must equal the live run's,
/// and an export whose text must equal the in-memory run's file.</item>
/// <item>Meanwhile a second connection lists the library every second, as the Game Library window does.</item>
/// <item>Memory: the resident size is sampled and reported (start, maximum, end).</item>
/// </list>
/// The folder (default: a new temporary folder) is removed at the end.
/// </summary>
internal static class StorageSoak
{
    public static int Run(double minutes, string? folder)
    {
        string root = folder ?? Path.Combine(Path.GetTempPath(), $"linuxsplit-soak-{Environment.ProcessId}");
        Directory.CreateDirectory(root);
        try { return Soak(TimeSpan.FromMinutes(minutes), root); }
        finally { try { Directory.Delete(root, true); } catch (IOException) { } }
    }

    private static int Soak(TimeSpan duration, string root)
    {
        string db = Path.Combine(root, "soak.db"), lss = Path.Combine(root, "soak.lss"), export = Path.Combine(root, "export.lss"), backup = Path.Combine(root, "backup.db");
        var failures = new List<string>();
        void Fail(string what) { lock (failures) { failures.Add(what); Console.Error.WriteLine("FAIL: storage soak: " + what); } }

        var start = ScaleData.Generate(30, 1500, seed: 7);
        LssFile.Save(start, lss);
        var lib = LibraryDatabase.Open(db, create: true);
        long id = lib.Import(lss).Id;
        lib.CheckMaintained(id);

        var clockA = new OnDemandStorageTests.Clock { Now = TimeSpan.FromDays(400) };
        var clockB = new OnDemandStorageTests.Clock { Now = clockA.Now };
        var a = new TimerEngine(LssFile.Load(lss).Run, clockA) { ManualRepeatGuard = TimeSpan.Zero };
        TimerEngine OpenStored()
        {
            var opened = lib.Open(id);
            var e = new TimerEngine(opened.Run, clockB) { ManualRepeatGuard = TimeSpan.Zero };
            e.AdoptStoredState(opened.Run, opened.Maintained, opened.Cache);
            return e;
        }
        var b = OpenStored();

        // The Game Library's view: a second connection reading while the timer saves.
        using var stop = new CancellationTokenSource();
        long listings = 0;
        var reader = Task.Run(() =>
        {
            while (!stop.IsCancellationRequested)
            {
                try
                {
                    using var view = LibraryDatabase.Open(db, readOnly: true);
                    if (view.ListRuns().Count != 1) Fail("the second connection lists one run");
                    _ = view.HistoryEntries(id);
                    _ = view.Usage();
                    Interlocked.Increment(ref listings);
                }
                catch (Exception ex) { Fail("the second connection reads while saving: " + ex.Message); }
                stop.Token.WaitHandle.WaitOne(1000);
            }
        });

        var rng = new Random(2026);
        var sw = Stopwatch.StartNew();
        long resets = 0, commands = 0, comparisons = 0, reopens = 0, restarts = 0, backups = 0, exports = 0, wholeRunChecks = 0, edits = 0;
        double maxCalcMs = 0, maxSaveMs = 0;
        var saveTimes = new List<double>();
        double rssStart = 0, rssMax = 0;
        long entriesStart = 0;
        int progressMinute = 0;
        while (sw.Elapsed < duration && failures.Count == 0)
        {
            // An occasional edit between sessions (best segment, offset, cleared history; rarely deleted attempts).
            if (rng.Next(60) == 0)
            {
                // Mostly a best segment or the offset; every 1,000 resets or so a destructive one (deleted attempts, a
                // cleared history), so the history keeps growing over the run, as a runner's does.
                var edit = rng.Next(16) == 0 ? OnDemandStorageTests.Edit(rng) : Gentle(rng);
                var ea = a.CloneRun();
                var eb = b.CloneRun();
                edit(ea);
                edit(eb);
                a.ReplaceRun(ea);
                b.ReplaceRun(eb);
                lib.Save(id, b.CopyRunForSaving());
                edits++;
            }

            // One session, until a reset.
            bool reset = false;
            for (int step = 0; !reset; step++)
            {
                var command = step >= 400 ? TimerCommand.Reset : OnDemandStorageTests.Pick(rng, a);
                var advance = TimeSpan.FromMilliseconds(rng.Next(0, 4000));
                clockA.Now += advance;
                clockB.Now += advance;
                TimeSpan? value = command == TimerCommand.SetGameTime ? TimeSpan.FromMilliseconds(rng.Next(0, 200000)) : null;
                a.Execute(command, value: value);
                b.Execute(command, value: value);
                commands++;
                reset = command is TimerCommand.Reset or TimerCommand.ResetWithoutSaving or TimerCommand.ResetAndSetAsPB;
            }
            resets++;
            var s0 = Stopwatch.StartNew();
            lib.Save(id, b.CopyRunForSaving());
            double saveMs = s0.Elapsed.TotalMilliseconds;
            saveTimes.Add(saveMs);
            maxSaveMs = Math.Max(maxSaveMs, saveMs);

            // The display: wait for the background calculation, then the frame and every comparison must equal memory's.
            var c0 = Stopwatch.StartNew();
            _ = b.Snapshot();
            while (b.ComparisonsCalculating && c0.Elapsed < TimeSpan.FromMinutes(2)) Thread.Sleep(2);
            maxCalcMs = Math.Max(maxCalcMs, c0.Elapsed.TotalMilliseconds);
            if (b.ComparisonsCalculating) Fail($"reset {resets}: the background calculation did not finish within 2 minutes");
            if (b.LastCalculationError is { } error) Fail($"reset {resets}: background calculation failed: {error}");
            var frameA = a.Snapshot();
            var frameB = b.Snapshot();
            if (frameB.ComparisonsCalculating || !frameA.Segments.Select(s => s.ComparisonMs).SequenceEqual(frameB.Segments.Select(s => s.ComparisonMs))
                || frameA.SumOfBestMs != frameB.SumOfBestMs || frameA.PbChance != frameB.PbChance)
                Fail($"reset {resets}: the frame after the calculation differs from the in-memory timer's");
            foreach (var m in new[] { TimingMethod.RealTime, TimingMethod.GameTime })
            {
                if (a.SumOfBest(m) != b.SumOfBest(m)) Fail($"reset {resets}: Sum of Best ({m})");
                foreach (string c in ComparisonNames.Generated)
                {
                    comparisons++;
                    if (!a.ComparisonTimes(c, m)!.SequenceEqual(b.ComparisonTimes(c, m)!)) Fail($"reset {resets}: {c} ({m})");
                }
            }

            if (resets % 25 == 0)
            {
                if (OnDemandStorageTests.Compare(a.CloneRun(), b.CloneRun()) is { } difference) Fail($"reset {resets}: whole run: {difference}");
                LssFile.Save(a.CopyRunForSaving(), lss);
                wholeRunChecks++;
            }
            if (resets % 40 == 0)
            {
                lib.Dispose();
                lib = LibraryDatabase.Open(db);
                var problems = lib.CheckIntegrity(quick: true);
                if (problems.Count > 0) Fail($"reset {resets}: integrity: {problems[0]}");
                // As in the app: the library is closed and opened again (Settings) while the timer keeps its run; every
                // 1,000 resets the timer opens the run again (as after a restart).
                if (resets % 1000 == 0) { b = OpenStored(); restarts++; }
                else _ = lib.Open(id);
                reopens++;
            }
            if (resets % 100 == 0)
            {
                lib.Backup(backup);
                using (var copy = LibraryDatabase.Open(backup, readOnly: true))
                {
                    string inBackup = copy.ComputeContentHash(id), live = lib.ComputeContentHash(id), memory = LibraryDatabase.ContentHash(a.CopyRunForSaving());
                    if (inBackup != live || live != memory)
                    {
                        string? d1 = OnDemandStorageTests.Compare(copy.LoadInMemory(id), a.CloneRun()), d2 = OnDemandStorageTests.Compare(lib.LoadInMemory(id), a.CloneRun());
                        Fail($"reset {resets}: content hashes: backup {inBackup}, library {live}, memory {memory}; backup vs memory: {d1 ?? "equal"}; library vs memory: {d2 ?? "equal"}");
                    }
                }
                File.Delete(backup);
                backups++;
                lib.Export(id, export);
                if (File.ReadAllText(export) != LssFile.Serialize(a.Run)) Fail($"reset {resets}: the export differs from the in-memory run's file");
                File.Delete(export);
                exports++;
            }

            if (resets == 50) { rssStart = RssMiB(); entriesStart = lib.HistoryEntries(id); }
            if (resets % 20 == 0) rssMax = Math.Max(rssMax, RssMiB());
            if ((int)sw.Elapsed.TotalMinutes > progressMinute)
            {
                progressMinute = (int)sw.Elapsed.TotalMinutes;
                Console.WriteLine($"  {progressMinute} min: {resets:N0} resets, {lib.HistoryEntries(id):N0} history rows, rss {RssMiB():0} MiB, " +
                                  $"managed heap after the last full GC {LastFullHeapMiB():0.0} MiB, " + // leak check without forcing a collection
                                  $"store log {lib.Store.SessionState}, overlay {b.Run.Segments.Sum(x => x.SegmentHistory.Changes().Count)}, attempts {a.Run.AttemptHistory.Count}/{b.Run.AttemptHistory.Count}, " +
                                  $"slowest save {maxSaveMs:0} ms, slowest background calculation {maxCalcMs:0} ms, {Interlocked.Read(ref listings)} listings");
            }
        }
        stop.Cancel();
        reader.Wait();

        // Final: the whole run, the files on disk, a full integrity check.
        if (OnDemandStorageTests.Compare(a.CloneRun(), b.CloneRun()) is { } last) Fail($"end: whole run: {last}");
        var finalProblems = lib.CheckIntegrity();
        if (finalProblems.Count > 0) Fail("end: integrity: " + finalProblems[0]);
        long entriesEnd = lib.HistoryEntries(id);
        lib.Dispose();
        double rssEnd = RssMiB();
        saveTimes.Sort();
        double P(double q) => saveTimes.Count == 0 ? 0 : saveTimes[Math.Min(saveTimes.Count - 1, (int)(q * saveTimes.Count))];
        Console.WriteLine($"  storage soak: {sw.Elapsed.TotalMinutes:0.0} min, {resets:N0} resets, {commands:N0} timer commands, {edits} edits, " +
                          $"{comparisons:N0} comparisons compared, {wholeRunChecks} whole-run checks, {reopens} reopenings ({restarts} with a new timer), {backups} backups, {exports} exports, " +
                          $"{Interlocked.Read(ref listings):N0} concurrent listings");
        Console.WriteLine($"  history rows {entriesStart:N0} → {entriesEnd:N0}; save median {P(0.5):0.0} ms, p99 {P(0.99):0.0} ms, max {maxSaveMs:0.0} ms; " +
                          $"slowest background calculation {maxCalcMs:0} ms; rss {rssStart:0} MiB (after 50 resets) → max {rssMax:0} MiB, end {rssEnd:0} MiB");
        if (failures.Count > 0) return 3;
        Console.WriteLine("PASS: storage soak (memory and library timers equal after every reset, saves, reopenings, backups, exports, concurrent reads, integrity).");
        return 0;
    }

    private static Action<Run> Gentle(Random rng)
    {
        int pick = rng.Next(1000), value = rng.Next(1, 3000), offset = rng.Next(-5000, 2000);
        bool best = rng.Next(2) == 0;
        return edited =>
        {
            if (best) edited.Segments[pick % edited.Segments.Count].BestSegmentTime = new TimePair(TimeSpan.FromMilliseconds(value), null);
            else edited.Offset = TimeSpan.FromMilliseconds(offset);
        };
    }

    private static double RssMiB()
    {
        try
        {
            foreach (string line in File.ReadLines("/proc/self/status"))
                if (line.StartsWith("VmRSS:", StringComparison.Ordinal))
                    return long.Parse(line.Split(' ', StringSplitOptions.RemoveEmptyEntries)[1]) / 1024.0;
        }
        catch (IOException) { }
        return -1;
    }

    /// <summary>
    /// The managed heap after the most recent full (gen 2) collection the runtime ran by itself, without the free space
    /// inside it; -1 before the first one. Never forces a collection, so the soak measures the process as it runs.
    /// </summary>
    internal static double LastFullHeapMiB()
    {
        var blocking = GC.GetGCMemoryInfo(GCKind.FullBlocking);
        var background = GC.GetGCMemoryInfo(GCKind.Background);
        var last = blocking.Index >= background.Index ? blocking : background;
        return last.Index == 0 ? -1 : (last.HeapSizeBytes - last.FragmentedBytes) / 1048576.0;
    }
}
