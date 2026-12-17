using LinuxSplit.Library;
using LinuxSplit.Timing;

/// <summary>
/// Run Analytics (final roadmap, phase 1): the report built from library queries equals the report built from the
/// histories in memory, and that report equals the earlier per-view functions (<see cref="RunHistory.Summary"/>,
/// <see cref="RunAnalytics.Segments"/>, <see cref="RunAnalytics.Improvements"/>, <see cref="RunAnalytics.Days"/>), for
/// random irregular runs (skipped and combined entries, imported and duplicate ids, missing golds, undated attempts),
/// random date ranges and both timing methods. A save while a report reads does not change what it reads.
/// Disposable files in a temporary folder only.
/// </summary>
internal static class AnalyticsTests
{
    private static readonly List<string> Failures = [];
    private static void Check(bool ok, string what) { if (!ok) Failures.Add(what); }

    internal static int SelfTest() => Run(200, 1);

    /// <summary><c>analytics-fuzz [runs] [seed]</c>.</summary>
    internal static int Run(int runs, int seed0)
    {
        Failures.Clear();
        string root = Path.Combine(Path.GetTempPath(), $"linuxsplit-analytics-test-{Environment.ProcessId}");
        Directory.CreateDirectory(root);
        int compared = 0, ranged = 0;
        try
        {
            using var lib = LibraryDatabase.Open(Path.Combine(root, "analytics.db"), create: true);
            for (int k = 0; k < runs && Failures.Count < 10; k++)
            {
                int seed = seed0 * 100_000 + k;
                var rng = new Random(seed);
                var run = Dated(IncrementalMaintenanceTests.RandomRun(rng), rng);
                var zone = rng.Next(2) == 0 ? TimeZoneInfo.Utc : Zone();
                long id = lib.Add(run);
                foreach (var m in new[] { TimingMethod.RealTime, TimingMethod.GameTime })
                {
                    var sob = SumOfSegments.SumOfBest(run, m, false, useCurrentRun: false);
                    var mem = RunAnalytics.Build(run, new RunAnalytics.MemorySource(run), m, RunAnalytics.Range.All, zone, sob);
                    string? d = Legacy(run, m, zone, mem);
                    if (d is not null) Failures.Add($"seed {seed} {m}: report vs earlier functions: {d}");
                    using var snap = lib.BeginAnalytics(id);
                    foreach (var range in Ranges(run, rng))
                    {
                        var a = RunAnalytics.Build(run, new RunAnalytics.MemorySource(run), m, range, zone, sob);
                        var b = RunAnalytics.Build(snap.Run, snap.Source, m, range, zone, sob);
                        d = Difference(a, b);
                        if (d is not null) Failures.Add($"seed {seed} {m} range {range}: memory vs library: {d}");
                        compared++;
                        if (!range.IsAll) ranged++;
                    }
                }
                lib.Remove(id);
            }
            SnapshotIsolation(lib);
            Downsampling();
        }
        catch (Exception ex) { Failures.Add("unexpected " + ex); }
        finally { try { Directory.Delete(root, true); } catch (IOException) { } }
        if (Failures.Count > 0)
        {
            foreach (var f in Failures.Take(20)) Console.Error.WriteLine("FAIL: analytics: " + f);
            return 1;
        }
        Console.WriteLine($"  analytics: {runs} random runs, {compared:N0} reports compared memory vs library ({ranged:N0} with a date range), 0 different");
        Console.WriteLine("PASS: analytics (report equals the earlier functions; library queries equal the memory passes for random runs, ranges and both timing methods; snapshot isolation; downsampling keeps extremes).");
        return 0;
    }

    private static TimeZoneInfo Zone()
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById("Europe/Helsinki"); } // daylight saving time
        catch (TimeZoneNotFoundException) { return TimeZoneInfo.Local; }
    }

    /// <summary>Dates (some missing), pauses, finished times and duplicate attempt ids, around a daylight-saving change.</summary>
    private static Run Dated(Run run, Random rng)
    {
        var start = new DateTimeOffset(2026, 3, 27, 20, 0, 0, TimeSpan.Zero).AddMinutes(rng.Next(-5000, 5000));
        for (int i = 0; i < run.AttemptHistory.Count; i++)
        {
            var a = run.AttemptHistory[i];
            start = start.AddMinutes(rng.Next(1, 600));
            bool dated = rng.Next(8) != 0;
            var ended = start.AddMinutes(rng.Next(1, 90));
            bool finished = rng.Next(3) == 0;
            var time = finished ? new TimePair(TimeSpan.FromSeconds(rng.Next(100, 400)), rng.Next(3) == 0 ? null : TimeSpan.FromSeconds(rng.Next(100, 400))) : default;
            if (finished && rng.Next(10) == 0) time = new TimePair(null, TimeSpan.FromSeconds(rng.Next(100, 400)));
            run.AttemptHistory[i] = a with
            {
                Time = time,
                Started = dated ? start : null,
                Ended = dated && rng.Next(10) != 0 ? ended : null,
                PauseTime = rng.Next(4) == 0 ? TimeSpan.FromSeconds(rng.Next(0, 30)) : null,
            };
        }
        if (run.AttemptHistory.Count > 2 && rng.Next(10) == 0) run.AttemptHistory.Add(run.AttemptHistory[rng.Next(run.AttemptHistory.Count)]);
        return run;
    }

    private static IEnumerable<RunAnalytics.Range> Ranges(Run run, Random rng)
    {
        yield return RunAnalytics.Range.All;
        var dates = run.AttemptHistory.Where(a => a.Started is not null).Select(a => a.Started!.Value).ToList();
        if (dates.Count == 0) { yield return new RunAnalytics.Range(DateTimeOffset.UnixEpoch, null); yield break; }
        var pick = dates[rng.Next(dates.Count)];
        yield return new RunAnalytics.Range(pick, null);
        yield return new RunAnalytics.Range(null, pick);
        yield return new RunAnalytics.Range(pick.AddHours(-rng.Next(1, 48)), pick.AddHours(rng.Next(1, 48)));
    }

    /// <summary>The report for the whole history against the earlier per-view functions.</summary>
    private static string? Legacy(Run run, TimingMethod m, TimeZoneInfo zone, RunAnalytics.Report r)
    {
        var summary = RunHistory.Summary(run, m);
        if (summary != r.Summary) return $"summary {summary} vs {r.Summary}";
        if (!RunAnalytics.Segments(run, m).SequenceEqual(r.Segments)) return "segments";
        if (!RunAnalytics.Improvements(run, m).SequenceEqual(r.Improvements)) return "improvements";
        if (!RunAnalytics.Days(run, zone).SequenceEqual(r.Days)) return "days";
        var attempts = RunHistory.Attempts(run);
        if (!attempts.SequenceEqual(r.Attempts)) return "attempts";
        for (int i = 0; i < run.Segments.Count; i++)
        {
            var (count, best, mean, median) = RunHistory.SegmentStatistics(run, i, m);
            if (count != r.Spread[i].Count || best != r.Segments[i].Best || mean != r.Segments[i].Mean || median != r.Segments[i].Median) return $"segment statistics {i}";
        }
        return null;
    }

    private static string? Difference(RunAnalytics.Report a, RunAnalytics.Report b)
    {
        if (a.Summary != b.Summary) return $"summary {a.Summary} vs {b.Summary}";
        if (a.Retained != b.Retained || a.UndatedLeftOut != b.UndatedLeftOut) return "counts";
        if (!a.Attempts.SequenceEqual(b.Attempts)) return "attempts";
        if (!a.Segments.SequenceEqual(b.Segments)) return "segments";
        if (!a.Spread.SequenceEqual(b.Spread)) return "spread";
        if (!a.Improvements.SequenceEqual(b.Improvements)) return "improvements";
        if (!a.Days.SequenceEqual(b.Days)) return "days";
        return null;
    }

    /// <summary>A report reads one snapshot: a save committed while it is open is not seen by it, and a new snapshot sees it.</summary>
    private static void SnapshotIsolation(LibraryDatabase lib)
    {
        var rng = new Random(7);
        var run = Dated(IncrementalMaintenanceTests.RandomRun(rng), rng);
        while (run.AttemptHistory.Count < 5) run = Dated(IncrementalMaintenanceTests.RandomRun(rng), rng);
        long id = lib.Add(run);
        using (var snap = lib.BeginAnalytics(id))
        {
            var before = RunAnalytics.Build(snap.Run, snap.Source, TimingMethod.RealTime, RunAnalytics.Range.All, TimeZoneInfo.Utc, null);
            var opened = lib.Open(id).Run;
            int next = opened.AttemptHistory.Max(a => a.Index) + 1;
            opened.Segments[0].SegmentHistory[next] = new TimePair(TimeSpan.FromSeconds(9), TimeSpan.FromSeconds(9));
            opened.AttemptHistory.Add(new Attempt(next, default, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, null));
            opened.AttemptCount++;
            lib.Save(id, new RunCopy(opened, [.. opened.Segments.Select(s => s.SegmentHistory.Snapshot())]));
            var during = RunAnalytics.Build(snap.Run, snap.Source, TimingMethod.RealTime, RunAnalytics.Range.All, TimeZoneInfo.Utc, null);
            Check(Difference(before, during) is null, "a save during a report does not change what the report reads");
        }
        using (var snap = lib.BeginAnalytics(id))
            Check(snap.Run.AttemptHistory.Count == run.AttemptHistory.Count + 1 &&
                  RunAnalytics.Build(snap.Run, snap.Source, TimingMethod.RealTime, RunAnalytics.Range.All, TimeZoneInfo.Utc, null).Segments[0].Reached >= 1,
                  "a new report sees the save");
        lib.Remove(id);
    }

    private static void Downsampling()
    {
        var rng = new Random(3);
        var series = Enumerable.Range(0, 100_000).Select(i => new RunAnalytics.Point(i, rng.Next(1000, 2000), 1)).ToList();
        series[51_234] = new RunAnalytics.Point(51_234, 5, 1);
        series[77_777] = new RunAnalytics.Point(77_777, 99_999, 1);
        var down = RunAnalytics.Downsample(series, 600);
        Check(down.Count <= 600, $"downsampled to at most 600 points ({down.Count})");
        Check(down.Any(p => p.Y == 5) && down.Any(p => p.Y == 99_999), "downsampling keeps the minimum and the maximum");
        Check(down.Sum(p => p.Count) >= 100_000 && down.Zip(down.Skip(1)).All(x => x.First.X <= x.Second.X), "downsampled points stay in order and account for every value");
        Check(RunAnalytics.Downsample(series.Take(10).ToList(), 600).Count == 10, "short series are not changed");
        var days = new List<RunAnalytics.Day> { new(new DateOnly(2026, 12, 14), 2, 1, TimeSpan.FromMinutes(5)), new(new DateOnly(2026, 12, 20), 3, 0, TimeSpan.FromMinutes(1)), new(new DateOnly(2026, 12, 21), 1, 1, TimeSpan.Zero) };
        var weeks = RunAnalytics.Group(days, RunAnalytics.Period.Week);
        Check(weeks.Count == 2 && weeks[0].Date == new DateOnly(2026, 12, 14) && weeks[0].Attempts == 5 && weeks[1].Date == new DateOnly(2026, 12, 21), "weeks start on Monday and add up");
        Check(RunAnalytics.Group(days, RunAnalytics.Period.Year) is [{ Attempts: 6, Completed: 2 }], "years add up");
    }
}
