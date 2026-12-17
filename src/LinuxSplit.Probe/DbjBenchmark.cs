using System.Diagnostics;
using LinuxSplit.Configuration;
using LinuxSplit.Layout;
using LinuxSplit.Library;
using LinuxSplit.Timing;

/// <summary>
/// <c>dbj-bench OP ARGS…</c> (Stage DB-J.8): one storage operation per process, so each reports its own time and peak
/// memory (VmHWM: the process's peak resident memory, including the runtime). A driver script runs each operation
/// several times on disposable files and takes medians. Nothing is tuned for the benchmark: the library uses the
/// product's settings (WAL, synchronous=FULL), and no garbage collection or memory trimming is forced.
/// <list type="bullet">
/// <item><c>gen SEGMENTS ATTEMPTS OUT.lss [SEED]</c>: realistic synthetic splits (<see cref="ScaleData"/>).</item>
/// <item><c>import LSS DB</c>: streamed import into a new library (then the upkeep check).</item>
/// <item><c>open DB</c>: open the entry, create the timer, draw a frame.</item>
/// <item><c>attempt DB</c>: open, run one attempt, reset (with upkeep), save to the library.</item>
/// <item><c>comparisons DB</c>: open, then calculate every generated comparison in both timing methods (no cache).</item>
/// <item><c>history DB</c>: Run History: open, attempt list, the last segment's history, the full attempt pass.</item>
/// <item><c>export DB OUT.lss</c>: streamed export.</item>
/// <item><c>xml-open LSS</c>, <c>xml-attempt LSS</c>: the same for a .lss file (the XML default: whole run in memory, whole file saved).</item>
/// </list>
/// </summary>
internal static class DbjBenchmark
{
    public static int Run(string[] args)
    {
        var sw = Stopwatch.StartNew();
        // Peak managed heap: sampled every 10 ms without forcing a collection, so it includes garbage not yet collected.
        long peakManaged = 0;
        using var sampler = new Timer(_ => { long m = GC.GetTotalMemory(false); if (m > Interlocked.Read(ref peakManaged)) Interlocked.Exchange(ref peakManaged, m); }, null, 0, 10);
        string result;
        switch (args)
        {
            case ["gen", var segments, var attempts, var output, .. var rest]:
            {
                var run = ScaleData.Generate(int.Parse(segments), int.Parse(attempts), rest.Length > 0 ? int.Parse(rest[0]) : 1);
                LssFile.Save(run, output);
                result = $"entries={run.Segments.Sum(s => (long)s.SegmentHistory.Count)} bytes={new FileInfo(output).Length}";
                break;
            }
            case ["import", var lss, var db]:
            {
                using var lib = LibraryDatabase.Open(db, create: true);
                var imported = lib.Import(lss);
                double importMs = sw.Elapsed.TotalMilliseconds;
                lib.Checkpoint();
                result = $"import_ms={importMs:0} entries={imported.HistoryEntries} db_bytes={new FileInfo(db).Length}";
                break;
            }
            case ["open", var db]:
            {
                using var lib = LibraryDatabase.Open(db);
                var opened = lib.Open(1);
                double openMs = sw.Elapsed.TotalMilliseconds;
                var engine = new TimerEngine(opened.Run);
                engine.AdoptStoredState(opened.Run, opened.Maintained, opened.Cache);
                _ = engine.Snapshot();
                result = $"open_ms={openMs:0} first_frame_ms={sw.Elapsed.TotalMilliseconds - openMs:0} history_queries={lib.Store.Queries} cached={opened.Cache.Count}";
                break;
            }
            case ["attempt", var db]:
            {
                using var lib = LibraryDatabase.Open(db);
                var opened = lib.Open(1);
                var clock = new ManualClock();
                var engine = new TimerEngine(opened.Run, clock) { ManualRepeatGuard = TimeSpan.Zero };
                engine.AdoptStoredState(opened.Run, opened.Maintained, opened.Cache);
                double openMs = sw.Elapsed.TotalMilliseconds;
                engine.Execute(TimerCommand.Start);
                int splits = Math.Max(1, opened.Run.Segments.Count / 3); // a reset a third of the way in
                for (int i = 0; i < splits; i++) { clock.Advance(TimeSpan.FromSeconds(500)); engine.Execute(TimerCommand.Split); }
                var r0 = Stopwatch.StartNew();
                engine.Execute(TimerCommand.Reset);
                double resetMs = r0.Elapsed.TotalMilliseconds;
                var s0 = Stopwatch.StartNew();
                var copy = engine.CopyRunForSaving();
                lib.Save(1, copy);
                double saveMs = s0.Elapsed.TotalMilliseconds;
                result = $"open_ms={openMs:0} reset_ms={resetMs:0.0} save_ms={saveMs:0.0} save_rows={lib.LastSaveRows} history_queries={lib.Store.Queries}";
                break;
            }
            case ["comparisons", var db]:
            {
                using var lib = LibraryDatabase.Open(db);
                var opened = lib.Open(1);
                var engine = new TimerEngine(opened.Run); // no cache: the full calculation
                double openMs = sw.Elapsed.TotalMilliseconds;
                var c0 = Stopwatch.StartNew();
                foreach (var m in new[] { TimingMethod.RealTime, TimingMethod.GameTime })
                    foreach (string c in ComparisonNames.Generated) _ = engine.ComparisonTimes(c, m);
                result = $"open_ms={openMs:0} comparisons_ms={c0.Elapsed.TotalMilliseconds:0} history_queries={lib.Store.Queries}";
                break;
            }
            case ["comparisons-profile", var db, ..]:
            {
                // The background calculation after a reset (TimerEngine.Calculate), timed part by part: where the time goes.
                using var lib = LibraryDatabase.Open(db);
                var run = lib.Open(1).Run;
                var parts = new List<string>();
                long q0 = lib.Store.Queries;
                if (args.Length > 2 && args[2] == "materialize")
                {
                    var m0 = Stopwatch.StartNew();
                    var materialize = typeof(TimerEngine).GetMethod("Materialize", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
                    parts.Add($"materialized={materialize.Invoke(null, [run])} materialize_ms={m0.Elapsed.TotalMilliseconds:0}");
                }
                foreach (var m in new[] { TimingMethod.RealTime, TimingMethod.GameTime })
                {
                    var p = Stopwatch.StartNew();
                    var branches = SumOfSegments.BestBranches(run, m);
                    parts.Add($"{(m == TimingMethod.RealTime ? "rt" : "gt")}_branches_ms={p.Elapsed.TotalMilliseconds:0}");
                    foreach (string c in ComparisonNames.Generated)
                    {
                        p.Restart();
                        _ = ComparisonGenerator.Generate(run, c, m, false, c == ComparisonNames.BestSegments ? branches : null);
                        parts.Add($"{(m == TimingMethod.RealTime ? "rt" : "gt")}_{c.Replace(" ", "")}_ms={p.Elapsed.TotalMilliseconds:0}");
                    }
                }
                var curve = typeof(GoalComparison).GetMethod("SegmentCurve", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
                var c1 = Stopwatch.StartNew();
                for (int i = 0; i < run.Segments.Count; i++)
                {
                    _ = curve.Invoke(null, [run, TimingMethod.RealTime, i, false]);
                    if (i > 0) _ = curve.Invoke(null, [run, TimingMethod.RealTime, i, true]);
                }
                parts.Add($"curves_ms={c1.Elapsed.TotalMilliseconds:0}");
                result = string.Join(' ', parts) + $" history_queries={lib.Store.Queries - q0}";
                break;
            }
            case ["analytics", var db, .. var how]:
            {
                // Run Analytics for one entry, Real Time, whole history: "legacy" = the window's earlier path (open, then the
                // per-view functions over the history views); default = the library queries (BeginAnalytics + Build).
                using var lib = LibraryDatabase.Open(db);
                var a0 = Stopwatch.StartNew();
                int segments;
                if (how is ["legacy"])
                {
                    var run = lib.Open(1).Run;
                    _ = RunHistory.Summary(run, TimingMethod.RealTime, simpleSumOfBest: true);
                    segments = RunAnalytics.Segments(run, TimingMethod.RealTime).Count;
                    _ = RunAnalytics.Improvements(run, TimingMethod.RealTime);
                    _ = RunAnalytics.Days(run, TimeZoneInfo.Local);
                }
                else
                {
                    using var snap = lib.BeginAnalytics(1);
                    var report = RunAnalytics.Build(snap.Run, snap.Source, TimingMethod.RealTime, RunAnalytics.Range.All, TimeZoneInfo.Local,
                        SumOfSegments.SumOfBest(snap.Run, TimingMethod.RealTime, true, useCurrentRun: false));
                    segments = report.Segments.Count;
                }
                result = $"analytics_ms={a0.Elapsed.TotalMilliseconds:0} mode={(how is ["legacy"] ? "legacy" : "queries")} segments={segments} history_queries={lib.Store.Queries}";
                break;
            }
            case ["history", var db]:
            {
                using var lib = LibraryDatabase.Open(db);
                var run = lib.Open(1).Run;
                var h0 = Stopwatch.StartNew();
                var quick = RunHistory.AttemptsWithoutSegments(run);
                var last = RunHistory.Segment(run, run.Segments.Count - 1, TimingMethod.RealTime);
                double shownMs = h0.Elapsed.TotalMilliseconds;
                var full = RunHistory.Attempts(run, [.. run.Segments.Select(s => s.SegmentHistory.Snapshot())]);
                result = $"history_shown_ms={shownMs:0} attempts={quick.Count} last_segment_entries={last.Count} full_attempt_pass_ms={h0.Elapsed.TotalMilliseconds - shownMs:0}";
                break;
            }
            case ["export", var db, var output]:
            {
                using var lib = LibraryDatabase.Open(db);
                lib.Export(1, output);
                result = $"export_ms={sw.Elapsed.TotalMilliseconds:0} bytes={new FileInfo(output).Length}";
                break;
            }
            case ["backup", var db, var output]:
            {
                // The product's backup (SQLite online backup, verified), then the same file compressed two ways, to decide
                // whether compressed backups are worth it (Stage DB-J.7). The compressed copies are measured, then removed.
                using (var lib = LibraryDatabase.Open(db)) lib.Backup(output);
                double backupMs = sw.Elapsed.TotalMilliseconds;
                long raw = new FileInfo(output).Length;
                string Compress(string ext, Func<Stream, Stream> wrap)
                {
                    var c0 = Stopwatch.StartNew();
                    using (var input = File.OpenRead(output))
                    using (var file = File.Create(output + ext))
                    using (var z = wrap(file)) input.CopyTo(z);
                    double ms = c0.Elapsed.TotalMilliseconds;
                    long size = new FileInfo(output + ext).Length;
                    File.Delete(output + ext);
                    return $"{ext.TrimStart('.')}_bytes={size} {ext.TrimStart('.')}_ratio={(double)size / raw:0.000} {ext.TrimStart('.')}_ms={ms:0}";
                }
                string gz = Compress(".gz", f => new System.IO.Compression.GZipStream(f, System.IO.Compression.CompressionLevel.Optimal));
                string br = Compress(".br", f => new System.IO.Compression.BrotliStream(f, System.IO.Compression.CompressionLevel.Optimal));
                File.Delete(output);
                result = $"backup_ms={backupMs:0} backup_bytes={raw} {gz} {br}";
                break;
            }
            case ["xml-inspect", var lss]:
            {
                var inspection = LssReader.Inspect(lss); // streamed: the history is hashed, not kept
                result = $"inspect_ms={sw.Elapsed.TotalMilliseconds:0} entries={inspection.HistoryEntries} bytes={new FileInfo(lss).Length}";
                break;
            }
            case ["xml-open", var lss]:
            {
                var (run, _) = LssFile.Load(lss);
                double loadMs = sw.Elapsed.TotalMilliseconds;
                var engine = new TimerEngine(run);
                _ = engine.Snapshot();
                result = $"open_ms={loadMs:0} first_frame_ms={sw.Elapsed.TotalMilliseconds - loadMs:0}";
                break;
            }
            case ["xml-attempt", var lss]:
            {
                var (run, _) = LssFile.Load(lss);
                var clock = new ManualClock();
                var engine = new TimerEngine(run, clock) { ManualRepeatGuard = TimeSpan.Zero };
                double openMs = sw.Elapsed.TotalMilliseconds;
                engine.Execute(TimerCommand.Start);
                int splits = Math.Max(1, run.Segments.Count / 3);
                for (int i = 0; i < splits; i++) { clock.Advance(TimeSpan.FromSeconds(500)); engine.Execute(TimerCommand.Split); }
                var r0 = Stopwatch.StartNew();
                engine.Execute(TimerCommand.Reset);
                double resetMs = r0.Elapsed.TotalMilliseconds;
                var s0 = Stopwatch.StartNew();
                LssFile.Save(engine.CopyRunForSaving(), lss + ".saved");
                double saveMs = s0.Elapsed.TotalMilliseconds;
                File.Delete(lss + ".saved");
                result = $"open_ms={openMs:0} reset_ms={resetMs:0.0} save_ms={saveMs:0.0}";
                break;
            }
            default:
                Console.Error.WriteLine("usage: dbj-bench gen|import|open|attempt|comparisons|history|export|xml-open|xml-attempt …");
                return 2;
        }
        Console.WriteLine($"{args[0]} {result} total_ms={sw.Elapsed.TotalMilliseconds:0} peak_rss_mib={PeakRssMiB():0} peak_managed_mib={Math.Max(Interlocked.Read(ref peakManaged), GC.GetTotalMemory(false)) / 1048576.0:0}");
        return 0;
    }

    /// <summary>VmHWM of this process (Linux); -1 elsewhere.</summary>
    private static double PeakRssMiB()
    {
        try
        {
            foreach (string line in File.ReadLines("/proc/self/status"))
                if (line.StartsWith("VmHWM:", StringComparison.Ordinal))
                    return long.Parse(line.Split(' ', StringSplitOptions.RemoveEmptyEntries)[1]) / 1024.0;
        }
        catch (IOException) { }
        return -1;
    }

    private sealed class ManualClock : ITimerClock
    {
        private TimeSpan _now = TimeSpan.FromHours(1);
        public TimeSpan Now => _now;
        public DateTimeOffset WallClock => new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero) + _now;
        public void Advance(TimeSpan by) => _now += by;
    }
}
