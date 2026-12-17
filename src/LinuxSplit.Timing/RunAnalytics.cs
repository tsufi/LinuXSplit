namespace LinuxSplit.Timing;

/// <summary>
/// Run Analytics: views derived from the recorded history only (<see cref="RunHistory"/> does the per-attempt and
/// per-segment work, so the numbers match Run History). Nothing is estimated or invented: attempts without dates are
/// counted separately, and improvements are finished attempts that beat every earlier finished attempt — not a record
/// of when a Personal Best was accepted, which splits files do not store.
/// </summary>
public static class RunAnalytics
{
    /// <summary>Per segment: attempts whose last recorded segment was before it and that were reset there ("where runs end").</summary>
    public sealed record SegmentReach(int Index, string Name, int Reached, int EndedHere, TimeSpan? Best, TimeSpan? Mean, TimeSpan? Median,
        TimeSpan? PersonalBestSegment, TimeSpan? Gold)
    {
        /// <summary>Share of the attempts that reached this segment and were reset in it.</summary>
        public double? ResetRate => Reached == 0 ? null : (double)EndedHere / Reached;
        /// <summary>Personal Best segment minus gold (time that could be saved here), when both exist.</summary>
        public TimeSpan? PossibleTimeSave => PersonalBestSegment is { } pb && Gold is { } g ? pb - g : null;
    }

    public sealed record Improvement(int AttemptId, TimeSpan Time, DateTimeOffset? Ended, TimeSpan? Gain);

    public sealed record Day(DateOnly Date, int Attempts, int Completed, TimeSpan Playtime);

    public static List<SegmentReach> Segments(Run run, TimingMethod method)
    {
        var attempts = RunHistory.Attempts(run);
        var list = new List<SegmentReach>();
        var pb = new TimeSpan?[run.Segments.Count];
        for (int i = 0; i < run.Segments.Count; i++)
        {
            var split = run.Segments[i].PersonalBestSplitTime[method];
            var previous = i == 0 ? TimeSpan.Zero : run.Segments[i - 1].PersonalBestSplitTime[method];
            pb[i] = split is { } s && previous is { } p ? s - p : null;
        }
        for (int i = 0; i < run.Segments.Count; i++)
        {
            // Reached: the attempt has a history entry at or after this segment, or ended (reset) in it.
            int reached = attempts.Count(a => a.LastSegment is { } last && (last >= i || (a.Status == AttemptStatus.Reset && last == i - 1)));
            if (i == 0) reached = attempts.Count(a => a.LastSegment is not null || a.Status == AttemptStatus.Reset);
            int ended = attempts.Count(a => a.Status == AttemptStatus.Reset && (a.LastSegment ?? -1) == i - 1);
            var (_, best, mean, median) = RunHistory.SegmentStatistics(run, i, method);
            list.Add(new SegmentReach(i, run.Segments[i].Name, reached, ended, best, mean, median, pb[i], run.Segments[i].BestSegmentTime[method]));
        }
        return list;
    }

    /// <summary>Finished attempts that beat every earlier finished attempt, in history order.</summary>
    public static List<Improvement> Improvements(Run run, TimingMethod method)
    {
        var list = new List<Improvement>();
        TimeSpan? best = null;
        foreach (var a in run.AttemptHistory)
        {
            if (a.Time[method] is not { } t) continue;
            if (best is null || t < best)
            {
                list.Add(new Improvement(a.Index, t, a.Ended, best is { } b ? b - t : null));
                best = t;
            }
        }
        return list;
    }

    /// <summary>Attempts per local day (by start date; attempts without a start date are not included and counted by <see cref="RunHistory.TotalPlaytime"/>).</summary>
    public static List<Day> Days(Run run, TimeZoneInfo zone)
    {
        var days = new SortedDictionary<DateOnly, (int Attempts, int Completed, TimeSpan Play)>();
        foreach (var a in RunHistory.AttemptsWithoutSegments(run)) // dates and status only: no pass over the segment histories
        {
            if (a.Started is not { } started) continue;
            var date = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(started, zone).DateTime);
            var d = days.GetValueOrDefault(date);
            days[date] = (d.Attempts + 1, d.Completed + (a.Status == AttemptStatus.Completed ? 1 : 0), d.Play + (a.Duration is { } x && x > TimeSpan.Zero ? x : TimeSpan.Zero));
        }
        return [.. days.Select(kv => new Day(kv.Key, kv.Value.Attempts, kv.Value.Completed, kv.Value.Play))];
    }

    // ------------------------------------------------------------------ reports (shared by both storage kinds)

    /// <summary>
    /// Attempts started in [<see cref="From"/>, <see cref="To"/>) (either end open). With a range, attempts without a
    /// start date cannot be placed and are left out (counted in <see cref="Report.UndatedLeftOut"/>).
    /// </summary>
    public sealed record Range(DateTimeOffset? From, DateTimeOffset? To)
    {
        public static readonly Range All = new(null, null);
        public bool IsAll => From is null && To is null;
        public bool Contains(DateTimeOffset? started) => IsAll || (started is { } s && (From is not { } f || s >= f) && (To is not { } t || s < t));
    }

    /// <summary>How consistent a segment is: quartiles (nearest rank) and standard deviation of its single recorded times.</summary>
    public sealed record SegmentSpread(int Index, string Name, int Count, TimeSpan? P25, TimeSpan? P75, TimeSpan? StdDev)
    {
        public TimeSpan? InterquartileRange => P25 is { } a && P75 is { } b ? b - a : null;
    }

    /// <summary>
    /// Everything Run Analytics shows, for one timing method and date range. <see cref="Summary"/>: the attempt counter,
    /// Personal Best and Sum of Best are the run's (not limited by the range); the other figures count the retained
    /// attempts in the range. <see cref="Retained"/> is the number of attempts the splits keep (the counter can be higher:
    /// LiveSplit keeps counting attempts whose records were removed).
    /// </summary>
    public sealed record Report(Range Range, TimingMethod Method, HistorySummary Summary, int Retained, int UndatedLeftOut,
        List<AttemptInfo> Attempts, List<SegmentReach> Segments, List<SegmentSpread> Spread, List<Improvement> Improvements, List<Day> Days)
    {
        /// <summary>Where the numbers came from (shown in the window): "history in memory" or "library queries".</summary>
        public string Source { get; init; } = "";
    }

    /// <summary>
    /// What a report needs from the segment histories, so the same report code runs over histories in memory
    /// (<see cref="MemorySource"/>) or over database queries (the library). Everything else comes from the run's attempt
    /// list and segment records, which both storage kinds hold in memory.
    /// </summary>
    public interface ISource
    {
        /// <summary>Per attempt id: the last segment with a history entry and the number of entries (all segments).</summary>
        IReadOnlyDictionary<int, (int Last, int Count)> Reach(CancellationToken cancel);
        /// <summary>
        /// One segment's single recorded times for <paramref name="method"/>, as (attempt id, ticks): entries with a time
        /// that do not follow a skipped split (not combined), of attempts with ids above 0 (not imported). Any order.
        /// </summary>
        IEnumerable<(int Id, long Ticks)> SingleTimes(int segment, TimingMethod method, CancellationToken cancel);
        /// <summary>Per attempt id in <paramref name="ids"/>: the sum of its segment entries' Real Time (for playtime of undated attempts).</summary>
        IReadOnlyDictionary<int, long> RealTimeSums(IReadOnlyCollection<int> ids, CancellationToken cancel);
    }

    /// <summary>Histories in memory or as on-demand views: the same passes <see cref="RunHistory"/> makes.</summary>
    public sealed class MemorySource(Run run) : ISource
    {
        public IReadOnlyDictionary<int, (int Last, int Count)> Reach(CancellationToken cancel)
        {
            var result = new Dictionary<int, (int Last, int Count)>();
            for (int i = 0; i < run.Segments.Count; i++)
            {
                cancel.ThrowIfCancellationRequested();
                foreach (var (id, _) in run.Segments[i].SegmentHistory) result[id] = (i, result.GetValueOrDefault(id).Count + 1);
            }
            return result;
        }

        public IEnumerable<(int Id, long Ticks)> SingleTimes(int segment, TimingMethod method, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            using var previous = segment == 0 ? null : new HistoryCursor(run.Segments[segment - 1].SegmentHistory);
            foreach (var (id, time) in run.Segments[segment].SegmentHistory)
            {
                if (id <= 0 || time[method] is not { } t) continue;
                if (previous is not null && previous.TryGetValue(id, out var before) && before[method] is null) continue; // combined
                yield return (id, t.Ticks);
            }
        }

        public IReadOnlyDictionary<int, long> RealTimeSums(IReadOnlyCollection<int> ids, CancellationToken cancel)
        {
            var result = new Dictionary<int, long>();
            var distinct = ids.Distinct().ToList(); // a duplicated attempt is added per occurrence by the caller, not here
            foreach (var seg in run.Segments)
                foreach (int id in distinct)
                    if (seg.SegmentHistory.TryGetValue(id, out var t) && t.RealTime is { } r) result[id] = result.GetValueOrDefault(id) + r.Ticks;
            return result;
        }
    }

    /// <summary>
    /// The report for <paramref name="run"/>'s attempt list and segment records, with segment histories from
    /// <paramref name="source"/>. With <see cref="Range.All"/> the figures are those of <see cref="RunHistory.Summary"/>,
    /// <see cref="Segments"/>, <see cref="Improvements"/> and <see cref="Days"/> (the self-test checks this).
    /// </summary>
    public static Report Build(Run run, ISource source, TimingMethod method, Range range, TimeZoneInfo zone, TimeSpan? sumOfBest, CancellationToken cancel = default)
    {
        var reach = source.Reach(cancel);
        var all = run.AttemptHistory;
        var kept = range.IsAll ? all : all.Where(a => range.Contains(a.Started)).ToList();
        int undated = range.IsAll ? 0 : all.Count(a => a.Started is null);
        var attempts = kept.Select(a => new AttemptInfo(a.Index,
            a.Time.RealTime is not null || a.Time.GameTime is not null ? AttemptStatus.Completed : AttemptStatus.Reset,
            a.Time, a.Started, a.Ended, a.PauseTime,
            reach.TryGetValue(a.Index, out var r) ? r.Last : null, reach.TryGetValue(a.Index, out var c) ? c.Count : 0)).ToList();

        // Summary (RunHistory.Summary's arithmetic, over the attempts in the range).
        var completed = kept.Where(a => a.Time[method] is not null).Select(a => a.Time[method]!.Value).OrderBy(t => t).ToList();
        int finished = attempts.Count(a => a.Status == AttemptStatus.Completed);
        TimeSpan playtime = TimeSpan.Zero;
        int withoutDates = 0;
        var undatedIds = new List<int>();
        foreach (var a in kept)
        {
            if (a.Started is { } st && a.Ended is { } en) playtime += en - st - (a.PauseTime ?? TimeSpan.Zero);
            else if (a.Time.RealTime is { } rt) playtime += rt - (a.PauseTime ?? TimeSpan.Zero);
            else { withoutDates++; undatedIds.Add(a.Index); }
        }
        if (undatedIds.Count > 0)
        {
            var sums = source.RealTimeSums(undatedIds, cancel);
            foreach (int id in undatedIds) playtime += TimeSpan.FromTicks(sums.GetValueOrDefault(id)); // per occurrence, as RunHistory.TotalPlaytime
        }
        var summary = new HistorySummary(run.AttemptCount, kept.Count, finished, kept.Count - finished,
            run.Segments.Count == 0 ? null : run.Segments[^1].PersonalBestSplitTime[method], sumOfBest,
            completed.Count == 0 ? null : TimeSpan.FromTicks((long)completed.Average(t => (double)t.Ticks)),
            completed.Count == 0 ? null : MedianOf(completed), playtime, withoutDates);

        // Segments: where attempts end, and statistics of single times (RunHistory.SegmentStatistics' arithmetic).
        HashSet<int>? allowed = range.IsAll ? null : [.. kept.Select(a => a.Index)];
        var segments = new List<SegmentReach>();
        var spread = new List<SegmentSpread>();
        for (int i = 0; i < run.Segments.Count; i++)
        {
            var split = run.Segments[i].PersonalBestSplitTime[method];
            var previous = i == 0 ? TimeSpan.Zero : run.Segments[i - 1].PersonalBestSplitTime[method];
            TimeSpan? pb = split is { } sp && previous is { } pv ? sp - pv : null;
            int reached = i == 0
                ? attempts.Count(a => a.LastSegment is not null || a.Status == AttemptStatus.Reset)
                : attempts.Count(a => a.LastSegment is { } last && (last >= i || (a.Status == AttemptStatus.Reset && last == i - 1)));
            int ended = attempts.Count(a => a.Status == AttemptStatus.Reset && (a.LastSegment ?? -1) == i - 1);
            var times = new List<TimeSpan>();
            foreach (var (id, ticks) in source.SingleTimes(i, method, cancel))
                if (allowed is null || allowed.Contains(id)) times.Add(TimeSpan.FromTicks(ticks));
            times.Sort();
            TimeSpan? best = null, mean = null, median = null, p25 = null, p75 = null, sd = null;
            if (times.Count > 0)
            {
                best = times[0];
                mean = TimeSpan.FromTicks((long)times.Average(t => (double)t.Ticks));
                median = MedianOf(times);
                p25 = times[NearestRank(times.Count, 0.25)];
                p75 = times[NearestRank(times.Count, 0.75)];
                double m = times.Average(t => (double)t.Ticks);
                sd = TimeSpan.FromTicks((long)Math.Round(Math.Sqrt(times.Sum(t => ((double)t.Ticks - m) * ((double)t.Ticks - m)) / times.Count)));
            }
            segments.Add(new SegmentReach(i, run.Segments[i].Name, reached, ended, best, mean, median, pb, run.Segments[i].BestSegmentTime[method]));
            spread.Add(new SegmentSpread(i, run.Segments[i].Name, times.Count, p25, p75, sd));
        }

        // Improvements (finished attempts faster than every earlier one) and days, over the attempts in the range.
        var improvements = new List<Improvement>();
        TimeSpan? record = null;
        foreach (var a in kept)
        {
            if (a.Time[method] is not { } t) continue;
            if (record is null || t < record)
            {
                improvements.Add(new Improvement(a.Index, t, a.Ended, record is { } b ? b - t : null));
                record = t;
            }
        }
        var days = new SortedDictionary<DateOnly, (int Attempts, int Completed, TimeSpan Play)>();
        foreach (var a in attempts)
        {
            if (a.Started is not { } started) continue;
            var date = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(started, zone).DateTime);
            var d = days.GetValueOrDefault(date);
            days[date] = (d.Attempts + 1, d.Completed + (a.Status == AttemptStatus.Completed ? 1 : 0), d.Play + (a.Duration is { } x && x > TimeSpan.Zero ? x : TimeSpan.Zero));
        }
        return new Report(range, method, summary, all.Count, undated, attempts, segments, spread, improvements,
            [.. days.Select(kv => new Day(kv.Key, kv.Value.Attempts, kv.Value.Completed, kv.Value.Play))]);
    }

    private static TimeSpan MedianOf(List<TimeSpan> sorted) =>
        sorted.Count % 2 == 1 ? sorted[sorted.Count / 2] : TimeSpan.FromTicks((sorted[sorted.Count / 2 - 1].Ticks + sorted[sorted.Count / 2].Ticks) / 2);

    private static int NearestRank(int n, double p) => Math.Clamp((int)Math.Ceiling(p * n) - 1, 0, n - 1);

    // ------------------------------------------------------------------ activity periods and chart series

    public enum Period { Day, Week, Month, Year }

    /// <summary>The days grouped by week (ISO weeks, starting Monday), month or year; each bucket is labelled by its first day.</summary>
    public static List<Day> Group(IEnumerable<Day> days, Period period)
    {
        if (period == Period.Day) return [.. days];
        var buckets = new SortedDictionary<DateOnly, (int A, int C, TimeSpan P)>();
        foreach (var d in days)
        {
            var key = period switch
            {
                Period.Week => d.Date.AddDays(-(((int)d.Date.DayOfWeek + 6) % 7)),
                Period.Month => new DateOnly(d.Date.Year, d.Date.Month, 1),
                _ => new DateOnly(d.Date.Year, 1, 1),
            };
            var b = buckets.GetValueOrDefault(key);
            buckets[key] = (b.A + d.Attempts, b.C + d.Completed, b.P + d.Playtime);
        }
        return [.. buckets.Select(kv => new Day(kv.Key, kv.Value.A, kv.Value.C, kv.Value.P))];
    }

    /// <summary>One point of a chart series: x (an attempt id or a date's day number), y in ticks, and how many values it stands for.</summary>
    public readonly record struct Point(double X, double Y, int Count);

    /// <summary>
    /// At most <paramref name="max"/> points for drawing. Longer series are cut into equal runs of consecutive points;
    /// each run becomes its minimum and its maximum (in their order), so peaks stay visible and nothing is averaged
    /// away. Each kept point records how many values its run had.
    /// </summary>
    public static List<Point> Downsample(IReadOnlyList<Point> series, int max)
    {
        if (series.Count <= max || max < 4) return [.. series];
        int buckets = max / 2;
        var result = new List<Point>(max);
        for (int b = 0; b < buckets; b++)
        {
            int from = (int)((long)series.Count * b / buckets), to = (int)((long)series.Count * (b + 1) / buckets);
            if (to <= from) continue;
            int lo = from, hi = from;
            for (int k = from + 1; k < to; k++)
            {
                if (series[k].Y < series[lo].Y) lo = k;
                if (series[k].Y > series[hi].Y) hi = k;
            }
            int n = to - from;
            if (lo == hi) result.Add(series[lo] with { Count = n });
            else
            {
                result.Add(series[Math.Min(lo, hi)] with { Count = n });
                result.Add(series[Math.Max(lo, hi)] with { Count = n });
            }
        }
        return result;
    }

    /// <summary>A segment's single times in attempt order (the segment timing chart): (attempt id, ticks), range applied.</summary>
    public static List<Point> SegmentSeries(ISource source, int segment, TimingMethod method, IReadOnlySet<int>? allowed, CancellationToken cancel = default)
    {
        var list = new List<Point>();
        foreach (var (id, ticks) in source.SingleTimes(segment, method, cancel))
            if (allowed is null || allowed.Contains(id)) list.Add(new Point(id, ticks, 1));
        list.Sort((a, b) => a.X.CompareTo(b.X));
        return list;
    }
}
