using System.Diagnostics;
using LinuxSplit.Configuration;
using LinuxSplit.Library;
using LinuxSplit.Timing;

/// <summary>
/// <c>storage-benchmark [SEGMENTSxATTEMPTS…]</c>: .lss (XML) and the SQLite library side by side on synthetic runs —
/// file size, full save, load, import, and the save after one more attempt (incremental in the library, a full rewrite
/// for .lss). Disposable files in a temporary folder, removed afterwards. Durability settings are the product's
/// (WAL, synchronous=FULL), not tuned for the benchmark.
/// <para><c>library-check FILE…</c>: each .lss through a disposable library and back (lossless check), for real files.
/// The files are only read.</para>
/// </summary>
internal static class StorageBenchmark
{
    public static int Run(string[] sizes)
    {
        var list = sizes.Length > 0 ? sizes : ["30x1500", "80x1500", "200x20000"];
        string root = Path.Combine(Path.GetTempPath(), $"linuxsplit-storage-bench-{Environment.ProcessId}");
        Directory.CreateDirectory(root);
        Console.WriteLine($"storage benchmark: SQLite {LibraryDatabase.SqliteVersion}, {Environment.ProcessorCount} CPUs, .NET {Environment.Version}; times in ms (median of 3 where repeated)");
        Console.WriteLine("| size | history rows | .lss size | .lss save | .lss load | library size | import | library load | next attempt: .lss save | next attempt: library save (rows) |");
        Console.WriteLine("|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|");
        try
        {
            foreach (string size in list)
            {
                var parts = size.Split('x');
                int segments = int.Parse(parts[0]), attempts = int.Parse(parts[1]);
                Bench(root, segments, attempts);
            }
        }
        finally { Directory.Delete(root, true); }
        return 0;
    }

    private static void Bench(string root, int segments, int attempts)
    {
        var run = StorageTests.Synthetic(segments, attempts);
        long rows = run.Segments.Sum(s => (long)s.SegmentHistory.Count);
        string lss = Path.Combine(root, $"{segments}x{attempts}.lss");
        string db = Path.Combine(root, $"{segments}x{attempts}.db");
        var copy = new RunCopy(run, [.. run.Segments.Select(s => s.SegmentHistory.Snapshot())]);

        double xmlSave = Median(3, () => LssFile.Save(copy, lss));
        long xmlBytes = new FileInfo(lss).Length;
        string xmlLoad;
        if (xmlBytes > LssFile.MaxChars) xmlLoad = "over the 64 MB .lss limit";
        else
        {
            GC.Collect();
            xmlLoad = Ms(Median(xmlBytes > 200_000_000 ? 1 : 3, () => LssFile.Load(lss)));
        }

        long id = 0;
        double import = Time(() =>
        {
            using var lib = LibraryDatabase.Open(db, create: true);
            id = lib.Add(copy);
            lib.Checkpoint();
        });
        long dbBytes = new FileInfo(db).Length;
        double load;
        string nextLibrary;
        using (var lib = LibraryDatabase.Open(db))
        {
            GC.Collect();
            load = Median(rows > 2_000_000 ? 1 : 3, () => lib.Load(id));
            // One more attempt (every segment reached), then save.
            int next = attempts + 1;
            var t = TimeSpan.FromSeconds(31);
            for (int s = 0; s < segments; s++) run.Segments[s].SegmentHistory[next] = new TimePair(t, t);
            run.AttemptHistory.Add(new Attempt(next, new TimePair(t * segments, t * segments), DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, null));
            run.AttemptCount = next;
            copy = new RunCopy(run, [.. run.Segments.Select(s => s.SegmentHistory.Snapshot())]);
            double save = Median(1, () => lib.Save(id, copy));
            nextLibrary = $"{Ms(save)} ({lib.LastSaveRows})";
            if (LssFile.Hash(lib.Load(id)) != LssFile.Hash(run)) nextLibrary += " MISMATCH";
        }
        double nextXml = Median(1, () => LssFile.Save(copy, lss));
        Console.WriteLine($"| {segments}×{attempts} | {rows:N0} | {Mb(xmlBytes)} | {Ms(xmlSave)} | {xmlLoad} | {Mb(dbBytes)} | {Ms(import)} | {Ms(load)} | {Ms(nextXml)} | {nextLibrary} |");
        File.Delete(lss);
        foreach (string f in new[] { db, db + "-wal", db + "-shm" }) File.Delete(f);
    }

    private static string Ms(double ms) => ms < 10 ? $"{ms:0.0}" : $"{ms:N0}";
    private static string Mb(long bytes) => $"{bytes / 1048576.0:0.0} MB";

    private static double Time(Action a)
    {
        var sw = Stopwatch.StartNew();
        a();
        return sw.Elapsed.TotalMilliseconds;
    }

    private static double Median(int n, Action a)
    {
        var times = Enumerable.Range(0, n).Select(_ => Time(a)).Order().ToList();
        return times[times.Count / 2];
    }

    /// <summary>Each file through a disposable library: import, load, compare; export and compare with what LinuXSplit writes.</summary>
    public static int Check(string[] files)
    {
        string root = Path.Combine(Path.GetTempPath(), $"linuxsplit-library-check-{Environment.ProcessId}");
        Directory.CreateDirectory(root);
        int bad = 0;
        try
        {
            using var lib = LibraryDatabase.Open(Path.Combine(root, "check.db"), create: true);
            foreach (string file in files)
            {
                byte[] before = File.ReadAllBytes(file);
                var (run, _) = LssFile.Load(file);
                var sw = Stopwatch.StartNew();
                long id = lib.Add(run, new LibraryDatabase.Source(Path.GetFileName(file), null));
                double add = sw.Elapsed.TotalMilliseconds;
                sw.Restart();
                var back = lib.Load(id);
                double load = sw.Elapsed.TotalMilliseconds;
                bool same = LssFile.Hash(back) == LssFile.Hash(run) && LssFile.Fingerprint(back) == LssFile.Fingerprint(run);
                bool text = LssFile.Serialize(back) == LssFile.Serialize(run);
                bool bytes = LssFile.Serialize(back) == File.ReadAllText(file);
                // DB-J paths: streamed preview and import, streamed export, comparisons from on-demand history.
                string expectedHash = LibraryDatabase.FormatHash(LssFile.Hash(run));
                bool inspected = LibraryDatabase.FormatHash(LssReader.Inspect(file).ContentHash) == expectedHash;
                var imported = lib.Import(file);
                bool streamed = imported.ContentHash == expectedHash && lib.ComputeContentHash(imported.Id) == expectedHash;
                string exportPath = Path.Combine(root, "export.lss");
                lib.Export(imported.Id, exportPath);
                bool exported = File.ReadAllText(exportPath) == LssFile.Serialize(run);
                File.Delete(exportPath);
                var opened = lib.Open(imported.Id);
                var stored = new TimerEngine(opened.Run);
                stored.AdoptStoredState(opened.Run, opened.Maintained, opened.Cache);
                var memory = new TimerEngine(LssFile.Load(file).Run);
                bool comparisons = true;
                foreach (var m in new[] { TimingMethod.RealTime, TimingMethod.GameTime })
                {
                    comparisons &= stored.SumOfBest(m) == memory.SumOfBest(m);
                    foreach (string c in ComparisonNames.Generated) comparisons &= stored.ComparisonTimes(c, m)!.SequenceEqual(memory.ComparisonTimes(c, m)!);
                }
                bool untouched = File.ReadAllBytes(file).AsSpan().SequenceEqual(before);
                Console.WriteLine($"  streamed preview {(inspected ? "equal" : "DIFFERENT")}, streamed import {(streamed ? "equal" : "DIFFERENT")}, " +
                    $"streamed export {(exported ? "identical" : "DIFFERENT")}, comparisons from the library {(comparisons ? "equal" : "DIFFERENT")} (cached: {opened.Cache.Count})");
                if (!inspected || !streamed || !exported || !comparisons) bad++;
                Console.WriteLine($"{Path.GetFileName(file)}: {run.Segments.Count} segments, {run.AttemptHistory.Count} attempts, " +
                    $"{run.Segments.Sum(s => s.SegmentHistory.Count)} history entries; library add {add:0} ms, load {load:0} ms; " +
                    $"semantic {(same ? "equal" : "DIFFERENT")}, LinuXSplit text {(text ? "identical" : "DIFFERENT")}, " +
                    $"original bytes {(bytes ? "identical" : "differ (formatting of the original writer)")}, file {(untouched ? "unchanged" : "CHANGED")}");
                if (!same || !text || !untouched) bad++;
            }
        }
        finally { Directory.Delete(root, true); }
        Console.WriteLine(bad == 0 ? "LIBRARY CHECK PASSED" : $"LIBRARY CHECK FAILED ({bad})");
        return bad == 0 ? 0 : 3;
    }
}
