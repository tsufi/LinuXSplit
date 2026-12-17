using System.Diagnostics;
using LinuxSplit.Configuration;
using LinuxSplit.Library;
using LinuxSplit.Timing;

/// <summary>
/// The experimental SQLite library: lossless round trips (XML → SQLite → XML), the same comparisons and history from
/// both backends, incremental saving, conflict and cancellation handling, refusal of untrusted or newer files,
/// corruption detection, backups and maintenance. Disposable databases in a temporary folder only.
/// </summary>
internal static class StorageTests
{
    private static readonly List<string> Failures = [];
    private static readonly List<string> Measurements = [];
    private static void Check(bool ok, string what) { if (!ok) Failures.Add(what); }

    internal static int SelfTest()
    {
        Failures.Clear();
        Measurements.Clear();
        string root = Path.Combine(Path.GetTempPath(), $"linuxsplit-storage-test-{Environment.ProcessId}");
        Directory.CreateDirectory(root);
        try
        {
            RoundTrip(root);
            EngineEquivalence(root);
            IncrementalSave(root);
            Conflicts(root);
            Cancellation(root);
            Untrusted(root);
            Corruption(root);
            BackupAndMaintenance(root);
            Duplicates(root);
            Analytics();
        }
        catch (Exception ex) { Failures.Add("unexpected " + ex); }
        finally { try { Directory.Delete(root, true); } catch (IOException) { } }
        foreach (var m in Measurements) Console.WriteLine("  storage: " + m);
        if (Failures.Count > 0)
        {
            foreach (var f in Failures) Console.Error.WriteLine($"FAIL: storage: {f}");
            return 3;
        }
        Console.WriteLine($"PASS: storage (SQLite {LibraryDatabase.SqliteVersion}: lossless XML/SQLite round trips, same comparisons from both backends, " +
            "incremental saving, conflicts, cancellation, untrusted and newer files refused, corruption detected, backups).");
        return 0;
    }

    /// <summary>A run with everything a splits file can hold, including the awkward cases.</summary>
    internal static Run Rich()
    {
        var run = Run.Create("Gäme 'quoted'; DROP TABLE runs;--", "Any% \"NMG\"", "Intro", "Mid", "End");
        run.Offset = TimeSpan.FromTicks(-12_345_678); // negative offset, sub-millisecond ticks
        run.AttemptCount = 7;
        run.LayoutPath = "../layouts/main.lsl";
        run.GameIcon = Convert.ToBase64String(Enumerable.Range(0, 3000).Select(i => (byte)i).ToArray());
        run.Segments[1].Icon = run.GameIcon; // the same icon twice: stored once
        run.MetadataXml = "<Metadata><Run id=\"abc\" /><Platform usesEmulator=\"True\">PC</Platform><Region>EU</Region><Variables><Variable name=\"v\">x &amp; y</Variable></Variables></Metadata>";
        run.AutoSplitterSettingsXml = "<AutoSplitterSettings><Version>1.5</Version><ScriptPath>game.asl</ScriptPath><CustomSettings><Setting id=\"a\" type=\"bool\">True</Setting></CustomSettings></AutoSplitterSettings>";
        run.UnknownXml.Add("<FutureElement attr=\"1\">text <b>bold</b></FutureElement>");
        run.CustomComparisons.Add("Race");
        run.CustomComparisons.Add("Empty comparison");
        var t0 = new DateTimeOffset(2026, 3, 4, 5, 6, 7, TimeSpan.Zero);
        // Zero is a time; null is "no time": both must survive.
        run.Segments[0].PersonalBestSplitTime = new TimePair(TimeSpan.FromTicks(600_000_001), TimeSpan.Zero);
        run.Segments[0].BestSegmentTime = new TimePair(TimeSpan.FromTicks(590_000_009), null);
        run.Segments[0].Comparisons["Race"] = new TimePair(TimeSpan.FromSeconds(61), null);
        run.Segments[2].Comparisons["Race"] = new TimePair(null, TimeSpan.FromSeconds(200));
        for (int id = 1; id <= 6; id++)
        {
            for (int s = 0; s < 3 && s < id; s++)
                run.Segments[s].SegmentHistory[id] = new TimePair(TimeSpan.FromTicks(100_000_000L * (s + 1) + id), id % 2 == 0 ? null : TimeSpan.FromTicks(90_000_000L * (s + 1)));
            run.AttemptHistory.Add(new Attempt(id, id >= 3 ? new TimePair(TimeSpan.FromTicks(600_000_000 + id), null) : default,
                t0.AddHours(id), id == 4 ? null : t0.AddHours(id).AddMinutes(10), id == 5 ? TimeSpan.FromSeconds(3) : null, id != 2, id != 3));
        }
        run.Segments[2].SegmentHistory[-3] = new TimePair(TimeSpan.Zero, null); // negative ids (imported from LiveSplit)
        run.AttemptHistory.Add(new Attempt(3, default, null, null, null)); // a duplicate id (legacy RunHistory): kept in order
        return run;
    }

    /// <summary>A synthetic run of the given size (resets and finishes, both timing methods).</summary>
    internal static Run Synthetic(int segments, int attempts, int seed = 7)
    {
        var run = Run.Create("Benchmark Game", "Any%", [.. Enumerable.Range(1, segments).Select(i => $"Segment {i}")]);
        var rng = new Random(seed);
        for (int id = 1; id <= attempts; id++)
        {
            int reached = rng.NextDouble() < 0.15 ? segments : rng.Next(0, segments);
            var total = TimeSpan.Zero;
            for (int s = 0; s < reached; s++)
            {
                var r = TimeSpan.FromTicks(300_000_000 + rng.Next(0, 200_000_000));
                total += r;
                run.Segments[s].SegmentHistory[id] = new TimePair(r, r - TimeSpan.FromSeconds(1));
                if (run.Segments[s].BestSegmentTime.RealTime is not { } b || r < b) run.Segments[s].BestSegmentTime = new TimePair(r, r - TimeSpan.FromSeconds(1));
            }
            run.AttemptHistory.Add(new Attempt(id, reached == segments ? new TimePair(total, total - TimeSpan.FromSeconds(segments)) : default,
                DateTimeOffset.UnixEpoch.AddHours(id), DateTimeOffset.UnixEpoch.AddHours(id) + total, null));
        }
        run.AttemptCount = attempts;
        return run;
    }

    private static string Text(Run run) => LssFile.Serialize(run);

    private static void RoundTrip(string root)
    {
        var rich = Rich();
        string db = Path.Combine(root, "roundtrip.db");
        long id;
        using (var lib = LibraryDatabase.Open(db, create: true))
        {
            id = lib.Add(rich, new LibraryDatabase.Source("/somewhere/original.lss", "00ff"));
            var back = lib.Load(id);
            Check(LssFile.Hash(back) == LssFile.Hash(rich), "a run added and loaded again is identical (hash)");
            Check(Text(back) == Text(rich), "a run added and loaded again writes the same .lss text");
            Check(back.Offset.Ticks == -12_345_678 && back.Segments[0].PersonalBestSplitTime.GameTime == TimeSpan.Zero
                && back.Segments[0].BestSegmentTime.GameTime is null, "exact ticks; zero and missing times stay distinct");
            Check(back.AttemptHistory.Count == 7 && back.AttemptHistory[6].Index == 3 && back.AttemptHistory[3].Ended is null
                && !back.AttemptHistory[1].StartedSynced && back.AttemptHistory[4].PauseTime == TimeSpan.FromSeconds(3), "attempt details (duplicate ids, dates, pauses, sync flags)");
            Check(back.Segments[2].SegmentHistory.ContainsKey(-3), "negative history ids survive");
            Check(back.GameName == rich.GameName && back.CategoryName == rich.CategoryName, "names with quotes and SQL text are stored as text (parameterised)");
            Check(lib.TableRows().First(t => t.Table == "assets").Rows == 1, "an icon used twice is stored once");
            var summary = lib.ListRuns().Single();
            Check(summary.Segments == 3 && summary.AttemptCount == 7 && summary.HistoryAttempts == 7 && summary.SourcePath == "/somewhere/original.lss", "library listing");
        }
        using (var again = LibraryDatabase.Open(db))
            Check(Text(again.Load(id)) == Text(rich), "the run is the same after closing and reopening the database");

        // XML → SQLite → XML: the exported file equals what LinuXSplit itself writes for the source (semantic), and is
        // byte-identical when the source was written by LinuXSplit.
        string original = Path.Combine(root, "original.lss");
        LssFile.Save(rich, original);
        byte[] before = File.ReadAllBytes(original);
        using (var lib = LibraryDatabase.Open(Path.Combine(root, "xml.db"), create: true))
        {
            var (loaded, _) = LssFile.Load(original);
            long x = lib.Add(loaded);
            string exported = Path.Combine(root, "exported.lss");
            LssFile.Save(lib.Load(x), exported);
            Check(File.ReadAllBytes(exported).AsSpan().SequenceEqual(File.ReadAllBytes(original)), "XML → SQLite → XML is byte-identical for a file LinuXSplit wrote");
            Check(LssFile.Hash(LssFile.Load(exported).Run) == LssFile.Hash(loaded), "XML → SQLite → XML is semantically equal");
        }
        Check(File.ReadAllBytes(original).AsSpan().SequenceEqual(before), "the source file is not changed by importing it");
    }

    private static void EngineEquivalence(string root)
    {
        var run = Synthetic(20, 300, seed: 11);
        using var lib = LibraryDatabase.Open(Path.Combine(root, "engine.db"), create: true);
        long id = lib.Add(run);
        string file = Path.Combine(root, "engine.lss");
        LssFile.Save(run, file);
        var fromXml = new TimerEngine(LssFile.Load(file).Run);
        var fromDb = new TimerEngine(lib.Load(id));
        bool same = true;
        foreach (var method in new[] { TimingMethod.RealTime, TimingMethod.GameTime })
        {
            same &= fromXml.SumOfBest(method) == fromDb.SumOfBest(method);
            foreach (string c in fromXml.Comparisons)
            {
                var a = fromXml.ComparisonTimes(c, method);
                var b = fromDb.ComparisonTimes(c, method);
                same &= a is null == b is null && (a is null || a.SequenceEqual(b!));
            }
        }
        Check(same && fromXml.Comparisons.SequenceEqual(fromDb.Comparisons), "every comparison and the sum of best are the same from .lss and from the library");
    }

    private static void IncrementalSave(string root)
    {
        var clock = new ManualTimerClock();
        string db = Path.Combine(root, "incremental.db");
        using var lib = LibraryDatabase.Open(db, create: true);
        long id = lib.Add(Synthetic(30, 1500));
        var engine = new TimerEngine(lib.Load(id), clock);
        engine.ManualRepeatGuard = TimeSpan.Zero;

        // One more attempt: only its rows are written.
        engine.Execute(TimerCommand.Start);
        for (int s = 0; s < 10; s++) { clock.Advance(TimeSpan.FromSeconds(31)); engine.Execute(TimerCommand.Split); }
        clock.Advance(TimeSpan.FromSeconds(1));
        engine.Execute(TimerCommand.Reset);
        var sw = Stopwatch.StartNew();
        lib.Save(id, engine.CopyRunForSaving());
        sw.Stop();
        Check(lib.LastSaveRows <= 1 + 1 + 10 + 30, $"a save after one attempt writes only that attempt (wrote {lib.LastSaveRows} rows)");
        Measurements.Add($"30x1500 save after one attempt: {lib.LastSaveRows} rows, {sw.Elapsed.TotalMilliseconds:0.0} ms");
        Check(LssFile.Hash(lib.Load(id)) == LssFile.Hash(engine.CloneRun()), "the incrementally saved run loads back identical");

        // Nothing changed: no history rows.
        lib.Save(id, engine.CopyRunForSaving());
        Check(lib.LastSaveRows == 1, $"saving an unchanged run writes only the run row (wrote {lib.LastSaveRows})");

        // History edited (an attempt removed everywhere): rewritten, still identical.
        var edited = engine.CloneRun();
        int victim = edited.AttemptHistory[5].Index;
        edited.AttemptHistory.RemoveAt(5);
        foreach (var s in edited.Segments) s.SegmentHistory.Remove(victim);
        edited.Segments[3].Name = "Renamed";
        edited.Segments[3].Comparisons["New"] = new TimePair(TimeSpan.FromSeconds(9), null);
        edited.CustomComparisons.Add("New");
        engine.ReplaceRun(edited);
        lib.Save(id, engine.CopyRunForSaving());
        Check(LssFile.Hash(lib.Load(id)) == LssFile.Hash(edited), "a run with removed attempts, renamed segments and a new comparison saves identically");

        // Segments added and removed.
        var shorter = edited.Clone();
        shorter.Segments.RemoveRange(25, 5);
        engine.ReplaceRun(shorter);
        lib.Save(id, engine.CopyRunForSaving());
        Check(LssFile.Hash(lib.Load(id)) == LssFile.Hash(shorter), "removing segments saves identically");
        var longer = shorter.Clone();
        longer.Segments.Insert(2, new Segment("Inserted"));
        longer.Segments.Add(new Segment("Last"));
        engine.ReplaceRun(longer);
        lib.Save(id, engine.CopyRunForSaving());
        Check(LssFile.Hash(lib.Load(id)) == LssFile.Hash(longer), "inserting segments saves identically");
        Check(lib.CheckIntegrity().Count == 0, "the database passes the integrity and foreign key checks after the edits");
    }

    private static void Conflicts(string root)
    {
        string db = Path.Combine(root, "conflict.db");
        long id;
        using (var lib = LibraryDatabase.Open(db, create: true)) id = lib.Add(Synthetic(5, 20));
        using var a = LibraryDatabase.Open(db);
        using var b = LibraryDatabase.Open(db);
        var runA = a.Load(id);
        var runB = b.Load(id);
        runB.Segments[0].Name = "Changed by B";
        b.Save(id, Copy(runB));
        runA.Segments[0].Name = "Changed by A";
        bool refused = false;
        try { a.Save(id, Copy(runA)); }
        catch (LibraryConflictException) { refused = true; }
        Check(refused, "saving over a change made by another instance is refused");
        Check(b.Load(id).Segments[0].Name == "Changed by B", "the other instance's change is kept");
    }

    private static RunCopy Copy(Run run) => new(run, [.. run.Segments.Select(s => s.SegmentHistory.Snapshot())]);

    private static void Cancellation(string root)
    {
        using var lib = LibraryDatabase.Open(Path.Combine(root, "cancel.db"), create: true);
        using var cts = new CancellationTokenSource();
        bool cancelled = false;
        try { lib.Add(Synthetic(50, 400), progress: new SyncProgress(p => { if (p > 0.3) cts.Cancel(); }), cancel: cts.Token); }
        catch (OperationCanceledException) { cancelled = true; }
        Check(cancelled && lib.ListRuns().Count == 0 && lib.TableRows().All(t => t.Rows == 0), "a cancelled import leaves nothing behind");
    }

    private sealed class SyncProgress(Action<double> report) : IProgress<double> { public void Report(double value) => report(value); }

    private static void Untrusted(string root)
    {
        bool Refused(string path, out string message)
        {
            message = "";
            try { using var _ = LibraryDatabase.Open(path); return false; }
            catch (LibraryException ex) { message = ex.Message; return true; }
        }
        string text = Path.Combine(root, "not-a-db.db");
        File.WriteAllText(text, "hello");
        Check(Refused(text, out _), "a text file is refused");
        string empty = Path.Combine(root, "empty.db");
        File.WriteAllBytes(empty, []);
        Check(Refused(empty, out _) && new FileInfo(empty).Length == 0, "an empty file is refused and stays empty");

        // Another program's SQLite database: refused and not modified.
        string other = Path.Combine(root, "other.db");
        using (var c = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={other};Pooling=False"))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "CREATE TABLE t(x); INSERT INTO t VALUES (1)";
            cmd.ExecuteNonQuery();
        }
        byte[] otherBytes = File.ReadAllBytes(other);
        Check(Refused(other, out _) && File.ReadAllBytes(other).AsSpan().SequenceEqual(otherBytes), "another program's database is refused and left unchanged");

        // A library written by a newer LinuXSplit: refused, not "upgraded" or rewritten.
        string newer = Path.Combine(root, "newer.db");
        using (var lib = LibraryDatabase.Open(newer, create: true)) lib.Add(Synthetic(3, 3));
        using (var c = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={newer};Pooling=False"))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "PRAGMA journal_mode = DELETE; PRAGMA user_version = 99";
            cmd.ExecuteNonQuery();
        }
        byte[] newerBytes = File.ReadAllBytes(newer);
        Check(Refused(newer, out string msg) && msg.Contains("newer", StringComparison.Ordinal) && File.ReadAllBytes(newer).AsSpan().SequenceEqual(newerBytes),
            "a library from a newer version is refused with a clear message and left unchanged");
        Check(Refused(Path.Combine(root, "missing.db"), out _) && !File.Exists(Path.Combine(root, "missing.db")), "a missing library is not created unless asked");
    }

    private static void Corruption(string root)
    {
        string db = Path.Combine(root, "corrupt.db");
        long id;
        using (var lib = LibraryDatabase.Open(db, create: true))
        {
            id = lib.Add(Synthetic(20, 500));
            lib.Checkpoint();
        }
        // Damage a copy in the middle (index and table pages), never the header.
        byte[] bytes = File.ReadAllBytes(db);
        var rng = new Random(3);
        for (int i = 0; i < 200; i++) bytes[4096 + rng.Next(bytes.Length - 4096)] ^= 0x5A;
        string damaged = Path.Combine(root, "damaged.db");
        File.WriteAllBytes(damaged, bytes);
        long size = new FileInfo(damaged).Length;
        bool detected;
        try
        {
            using var lib = LibraryDatabase.Open(damaged);
            detected = lib.CheckIntegrity().Count > 0;
            if (!detected) { lib.Load(id); detected = false; }
        }
        catch (Exception ex) when (ex is LibraryException or Microsoft.Data.Sqlite.SqliteException) { detected = true; }
        Check(detected, "a damaged database is reported (integrity check or an error), not silently used");
        Check(File.Exists(damaged) && new FileInfo(damaged).Length >= size, "the damaged file is left in place (not replaced by an empty library)");
    }

    private static void BackupAndMaintenance(string root)
    {
        string db = Path.Combine(root, "main.db");
        using var lib = LibraryDatabase.Open(db, create: true);
        long id = lib.Add(Rich());
        lib.Add(Synthetic(10, 100));
        string backup = Path.Combine(root, "backups", "main-backup.db");
        Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
        lib.Backup(backup);
        Check(!File.Exists(backup + ".partial") && File.Exists(backup), "the backup is complete under its final name");
        using (var copy = LibraryDatabase.Open(backup, readOnly: true))
        {
            Check(copy.CheckIntegrity().Count == 0, "the backup passes the integrity check");
            Check(Text(copy.Load(id)) == Text(Rich()), "the backup holds the same splits");
        }
        lib.Remove(id);
        Check(lib.ListRuns().Count == 1 && lib.TableRows().First(t => t.Table == "assets").Rows == 0, "removing an entry removes its rows and unused icons");
        var (fileBytes, free, _) = lib.Usage();
        Check(fileBytes > 0 && free >= 0, "storage usage");
        lib.Compact();
        Check(lib.Usage().FreeBytes == 0 && lib.CheckIntegrity().Count == 0, "compacting (on request) frees the unused pages");
    }

    /// <summary>Run Analytics from recorded history only: where attempts end, improvements, days.</summary>
    private static void Analytics()
    {
        var run = Run.Create("A", "B", "S1", "S2", "S3");
        var day = new DateTimeOffset(2026, 5, 1, 12, 0, 0, TimeSpan.Zero);
        TimeSpan Sec(int s) => TimeSpan.FromSeconds(s);
        // 1: reset in S1 (no history); 2: reset in S2; 3: finished 30 s; 4: finished 27 s; 5: finished 29 s; 6: no dates, reset in S3.
        run.AttemptHistory.Add(new Attempt(1, default, day, day.AddSeconds(5), null));
        run.Segments[0].SegmentHistory[2] = new TimePair(Sec(10), null);
        run.AttemptHistory.Add(new Attempt(2, default, day.AddHours(1), day.AddHours(1).AddSeconds(15), null));
        foreach (var (id, t) in new[] { (3, 30), (4, 27), (5, 29) })
        {
            for (int s = 0; s < 3; s++) run.Segments[s].SegmentHistory[id] = new TimePair(Sec(t / 3), null);
            run.AttemptHistory.Add(new Attempt(id, new TimePair(Sec(t / 3 * 3), null), day.AddDays(1), day.AddDays(1).AddSeconds(t), null));
        }
        run.Segments[0].SegmentHistory[6] = new TimePair(Sec(9), null);
        run.Segments[1].SegmentHistory[6] = new TimePair(Sec(9), null);
        run.AttemptHistory.Add(new Attempt(6, default, null, null, null));
        var seg = RunAnalytics.Segments(run, TimingMethod.RealTime);
        Check(seg[0].Reached == 6 && seg[0].EndedHere == 1 && seg[1].Reached == 5 && seg[1].EndedHere == 1 && seg[2].Reached == 4 && seg[2].EndedHere == 1,
            $"analytics: where attempts end ({string.Join(", ", seg.Select(x => $"{x.Reached}/{x.EndedHere}"))})");
        var imp = RunAnalytics.Improvements(run, TimingMethod.RealTime);
        Check(imp.Select(i => i.AttemptId).SequenceEqual([3, 4]) && imp[1].Gain == Sec(3), "analytics: improvements are finished attempts faster than all earlier ones");
        var days = RunAnalytics.Days(run, TimeZoneInfo.Utc);
        Check(days.Count == 2 && days[0].Attempts == 2 && days[1].Attempts == 3 && days[1].Completed == 3, "analytics: attempts per day (attempts without dates are not guessed)");
    }

    private static void Duplicates(string root)
    {
        using var lib = LibraryDatabase.Open(Path.Combine(root, "dups.db"), create: true);
        var run = Synthetic(5, 30);
        var copy = Copy(run);
        lib.Add(run, new LibraryDatabase.Source("a.lss", "aaaa"));
        Check(lib.FindDuplicates("aaaa", "x").Count == 1, "the same file bytes are found again");
        Check(lib.FindDuplicates("bbbb", LibraryDatabase.ContentHash(copy)).Count == 1, "the same splits from different bytes are found again");
        Check(lib.FindDuplicates("cccc", LibraryDatabase.ContentHash(Copy(Synthetic(5, 31)))).Count == 0, "different splits are not duplicates");
    }
}
