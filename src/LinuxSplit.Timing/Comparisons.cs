namespace LinuxSplit.Timing;

/// <summary>The comparisons LinuXSplit offers, with LiveSplit's names (also used in layouts and the LiveSplit Server).</summary>
public static class ComparisonNames
{
    public const string PersonalBest = "Personal Best";
    public const string BestSegments = "Best Segments";
    public const string BestSplitTimes = "Best Split Times";
    public const string AverageSegments = "Average Segments";
    public const string MedianSegments = "Median Segments";
    public const string WorstSegments = "Worst Segments";
    public const string BalancedPB = "Balanced PB";
    public const string LatestRun = "Latest Run";
    public const string None = "None";
    public const string CurrentComparison = "Current Comparison";

    /// <summary>Generated comparisons in LiveSplit's order (after the Personal Best and custom comparisons).</summary>
    public static readonly IReadOnlyList<string> Generated =
        [BestSegments, BestSplitTimes, AverageSegments, MedianSegments, WorstSegments, BalancedPB, LatestRun, None];

    /// <summary>LiveSplit enables only these generators by default; the others are off for quick switching.</summary>
    public static readonly IReadOnlyList<string> DefaultQuickSwitch = [PersonalBest, BestSegments, AverageSegments];

    public static bool IsGenerated(string name) => Generated.Contains(name);

    /// <summary>LiveSplit's short names (for narrow labels).</summary>
    public static string Short(string name) => name switch
    {
        PersonalBest => "PB", BestSegments => "Best", AverageSegments => "Average", MedianSegments => "Median",
        WorstSegments => "Worst", BalancedPB => "Balanced", LatestRun => "Latest", _ => name,
    };

    /// <summary>What a comparison is, for menus and tooltips.</summary>
    public static string Describe(string name) => name switch
    {
        PersonalBest => "The split times of your Personal Best.",
        BestSegments => "Your best possible time at every split: the Sum of Best up to that split.",
        BestSplitTimes => "The fastest split time you ever reached at every split, across all attempts.",
        AverageSegments => "A weighted average of your segment times; recent attempts count more.",
        MedianSegments => "A weighted median of your segment times; recent attempts count more.",
        WorstSegments => "Your slowest recorded segment times.",
        BalancedPB => "Your Personal Best's final time, with the splits balanced by your history.",
        LatestRun => "The splits of your most recent attempt that got furthest.",
        None => "No comparison: deltas are not shown.",
        _ => "A custom comparison stored in the splits file.",
    };
}

/// <summary>
/// The generated comparisons, ported from LiveSplit 1.8's comparison generators (MIT, Copyright (c) 2013 Christopher Serr
/// and Sergey Papushin): <c>BestSegments</c>, <c>BestSplitTimes</c>, <c>AverageSegments</c>, <c>MedianSegments</c>
/// (<c>SegmentPercentile</c> at 50), <c>WorstSegments</c>, <c>Percentile</c> ("Balanced PB"), <c>LatestRun</c> and
/// <c>None</c>. Each returns cumulative split times per segment for one timing method. Nothing is written into the run:
/// generated comparisons are never saved to splits files (as in LiveSplit).
/// </summary>
public static class ComparisonGenerator
{
    public const double AverageWeight = 0.75, PercentileWeight = 0.75, BalancedWeight = 0.9375;

    /// <summary>Cumulative times of a comparison (PB, custom or generated) per segment; null for an unknown name.</summary>
    /// <param name="branches">The history's Sum of Best branches (<see cref="SumOfSegments.BestBranches"/>), if the caller keeps them.</param>
    public static TimeSpan?[]? Generate(Run run, string name, TimingMethod method, bool simpleSumOfBest = false, SumOfSegments.Branches? branches = null)
    {
        int n = run.Segments.Count;
        switch (name)
        {
            case ComparisonNames.PersonalBest:
                return [.. run.Segments.Select(s => s.PersonalBestSplitTime[method])];
            case ComparisonNames.BestSegments:
            {
                var predictions = new TimeSpan?[n + 1];
                SumOfSegments.CalculateSumOfBest(run, predictions, simpleSumOfBest, useCurrentRun: false, method, branches);
                return predictions[1..];
            }
            case ComparisonNames.WorstSegments:
            {
                var predictions = new TimeSpan?[n + 1];
                SumOfSegments.CalculateSumOfWorst(run, predictions, useCurrentRun: false, method);
                return predictions[1..];
            }
            case ComparisonNames.BestSplitTimes: return BestSplitTimes(run, method);
            case ComparisonNames.AverageSegments: return AverageSegments(run, method);
            case ComparisonNames.MedianSegments: return PercentileSegments(run, method, 50);
            case ComparisonNames.BalancedPB: return BalancedPB(run, method);
            case ComparisonNames.LatestRun: return LatestRun(run, method);
            case ComparisonNames.None: return new TimeSpan?[n];
        }
        if (run.CustomComparisons.Contains(name))
            return [.. run.Segments.Select(s => s.Comparisons.TryGetValue(name, out var t) ? t[method] : null)];
        return null;
    }

    private static TimeSpan?[] BestSplitTimes(Run run, TimingMethod method)
    {
        int n = run.Segments.Count;
        var result = new TimeSpan?[n];
        for (int i = 0; i < n; i++)
            result[i] = i > 0 ? run.Segments[i].PersonalBestSplitTime[method] : run.Segments[i].BestSegmentTime[method];
        int maxIndex = MaxAttemptIndex(run), minIndex = RunMaintenance.MinSegmentHistoryIndex(run);
        if (maxIndex < minIndex) return result;
        // LiveSplit walks every index y from the smallest to the largest, adding up its segment times until a segment
        // has no entry for y. The same walk, segment by segment (each history read once in key order instead of one
        // lookup per index and segment): per index its running time and whether it has stopped. A segment's best
        // split time is the minimum over the indices, which does not depend on the order they are visited in.
        int span = maxIndex - minIndex + 1;
        var time = new TimeSpan[span];
        var stopped = new bool[span];
        var seen = new int[span];
        for (int i = 0; i < n; i++)
        {
            foreach (var (y, element) in run.Segments[i].SegmentHistory)
            {
                if (y < minIndex) continue;
                if (y > maxIndex) break;
                int a = y - minIndex;
                if (stopped[a]) continue;
                seen[a] = i + 1;
                if (element[method] is not { } segmentTime) continue;
                time[a] += segmentTime;
                if (result[i] is null || time[a] < result[i]) result[i] = time[a];
            }
            for (int a = 0; a < span; a++)
                if (seen[a] != i + 1) stopped[a] = true;
        }
        return result;
    }

    /// <summary>
    /// Recorded segment times per segment in attempt-history order (LiveSplit's collection for Average Segments), handed
    /// to <paramref name="segment"/> one segment at a time (Stage DB-J): each history is read once in index order, and only
    /// the current segment's times are held. Per attempt: whether the next time follows a skipped split, and whether a
    /// missing entry ended it.
    /// </summary>
    private static void SegmentTimes(Run run, TimingMethod method, bool stopAtMissing, Action<int, List<TimeSpan>> segment)
    {
        var times = new List<TimeSpan>();
        var positions = AttemptPositions(run);
        int count = run.AttemptHistory.Count;
        var ignoreNext = new bool[count];
        var stopped = new bool[count];
        var seen = new int[count];
        for (int i = 0; i < run.Segments.Count; i++)
        {
            times.Clear();
            var history = run.Segments[i].SegmentHistory;
            if (positions is not null)
            {
                foreach (var (id, entry) in history)
                {
                    if (!positions.TryGetValue(id, out int a) || stopped[a]) continue;
                    seen[a] = i + 1;
                    if (entry[method] is not { } t) ignoreNext[a] = true;
                    else if (!ignoreNext[a]) times.Add(t);
                    else ignoreNext[a] = false;
                }
                for (int a = 0; a < count; a++)
                    if (seen[a] != i + 1 && !stopped[a])
                    {
                        if (stopAtMissing) stopped[a] = true;
                        else ignoreNext[a] = false;
                    }
            }
            else
            {
                // Attempt ids not in increasing order (or repeated): one lookup per attempt, in attempt-history order.
                for (int a = 0; a < count; a++)
                {
                    if (stopped[a]) continue;
                    if (history.TryGetValue(run.AttemptHistory[a].Index, out var entry))
                    {
                        if (entry[method] is not { } t) ignoreNext[a] = true;
                        else if (!ignoreNext[a]) times.Add(t);
                        else ignoreNext[a] = false;
                    }
                    else if (stopAtMissing) stopped[a] = true;
                    else ignoreNext[a] = false;
                }
            }
            segment(i, times);
        }
    }

    /// <summary>
    /// Attempt index → position in the attempt history, when the history is in strictly increasing index order (as
    /// LiveSplit writes it); then reading each segment history in key order visits attempts in history order. Null otherwise.
    /// </summary>
    private static Dictionary<int, int>? AttemptPositions(Run run)
    {
        var positions = new Dictionary<int, int>(run.AttemptHistory.Count);
        for (int a = 0; a < run.AttemptHistory.Count; a++)
        {
            if (a > 0 && run.AttemptHistory[a].Index <= run.AttemptHistory[a - 1].Index) return null;
            positions[run.AttemptHistory[a].Index] = a;
        }
        return positions;
    }

    /// <summary>Cumulative comparison times from one value per segment; from the first segment without times on, none.</summary>
    private static TimeSpan?[] Accumulate(Run run, TimingMethod method, bool stopAtMissing, Func<List<TimeSpan>, TimeSpan> value)
    {
        var result = new TimeSpan?[run.Segments.Count];
        TimeSpan? total = TimeSpan.Zero;
        SegmentTimes(run, method, stopAtMissing, (i, times) =>
        {
            if (times.Count == 0) total = null;
            if (total is not null) total += value(times);
            result[i] = total;
        });
        return result;
    }

    private static double Weight(double weight, int index, int count) => Math.Pow(weight, count - index - 1);

    /// <summary>
    /// The items of <paramref name="list"/> that carry weight, with their weights, in LiveSplit's order (sorted by time; a
    /// stable sort, so equal times keep their history order). A weight is <c>Math.Pow(weight, age)</c>; for old items it
    /// underflows to exactly 0.0, and such an item adds exactly nothing to LiveSplit's sums (x + 0.0 * t == x), so it is
    /// left out before sorting. The newest item always has weight 1. With 20,000 attempts this sorts about 2,600 items per
    /// segment instead of 20,000; the result is bit-for-bit the same.
    /// </summary>
    private static (double Weight, TimeSpan Time)[] WeightedSorted(List<TimeSpan> list, double weight)
    {
        int count = list.Count, first = count;
        var weights = new double[count];
        for (int i = count - 1; i >= 0; i--)
        {
            double w = Weight(weight, i, count);
            if (w == 0) break; // older items are smaller still: all 0
            weights[i] = w;
            first = i;
        }
        var items = new (double Weight, TimeSpan Time, int Order)[count - first];
        for (int i = first; i < count; i++) items[i - first] = (weights[i], list[i], i);
        Array.Sort(items, static (a, b) => a.Time != b.Time ? a.Time.CompareTo(b.Time) : a.Order.CompareTo(b.Order));
        var result = new (double Weight, TimeSpan Time)[items.Length];
        for (int i = 0; i < items.Length; i++) result[i] = (items[i].Weight, items[i].Time);
        return result;
    }

    private static TimeSpan?[] AverageSegments(Run run, TimingMethod method) =>
        Accumulate(run, method, stopAtMissing: false, list =>
        {
            var weighted = WeightedSorted(list, AverageWeight);
            double totalWeights = 0, sum = 0;
            foreach (var (w, _) in weighted) totalWeights += w; // Enumerable.Sum adds in the same order
            foreach (var (w, t) in weighted) sum += w * t.TotalSeconds;
            double average = sum / totalWeights;
            return TimeSpan.FromTicks((long)(average * TimeSpan.TicksPerSecond));
        });

    /// <summary>LiveSplit's Segment Percentile generator (Median Segments uses 50).</summary>
    public static TimeSpan?[] PercentileSegments(Run run, TimingMethod method, double percentile) =>
        Accumulate(run, method, stopAtMissing: true, list =>
        {
            double p = Math.Max(0, Math.Min(100, percentile));
            // At 0 % the first sorted item is returned even with weight 0, and at 100 % the last one: keep all items.
            var weighted = p is > 0 and < 100 ? WeightedSorted(list, PercentileWeight)
                : [.. list.Select((x, i) => (Weight: Weight(PercentileWeight, i, list.Count), Time: x)).OrderBy(x => x.Time)];
            double totalWeights = 0;
            foreach (var (w, _) in weighted) totalWeights += w;
            if (p == 100) return weighted[^1].Time;
            double target = totalWeights * (p / 100), current = 0.0;
            foreach (var (w, t) in weighted)
            {
                current += w;
                if (current >= target) return t;
            }
            return weighted[^1].Time;
        });

    private static TimeSpan?[] LatestRun(Run run, TimingMethod method)
    {
        int n = run.Segments.Count;
        var result = new TimeSpan?[n];
        int maxIndex = run.AttemptHistory.Count > 0 ? run.AttemptHistory[^1].Index : 0;
        // LiveSplit: from the last segment backwards, the highest attempt index (1…max) with an entry in that segment.
        int attemptIndex = 0;
        for (int s = n - 1; s >= 0 && attemptIndex == 0; s--)
            foreach (int k in run.Segments[s].SegmentHistory.Keys)
                if (k >= 1 && k <= maxIndex && k > attemptIndex) attemptIndex = k;
        if (attemptIndex <= 0) return result;
        TimeSpan? total = TimeSpan.Zero;
        for (int i = 0; i < n; i++)
        {
            TimeSpan? segmentTime = null;
            if (run.Segments[i].SegmentHistory.TryGetValue(attemptIndex, out var h)) segmentTime = h[method];
            else total = null;
            if (total is not null && segmentTime is not null)
            {
                total += segmentTime;
                result[i] = total;
            }
        }
        return result;
    }

    /// <summary>LiveSplit 1.8's Balanced PB (<c>PercentileComparisonGenerator</c>), with the Personal Best as the goal.</summary>
    private static TimeSpan?[] BalancedPB(Run run, TimingMethod method)
    {
        // LiveSplit's Percentile generator. Each segment's list holds its times from attempts whose previous time was at
        // the comparison's previous segment (the "overall start"). Read segment by segment (Stage DB-J): only the current
        // segment's matching times are collected, so a stored history is never held as a whole, only the weighted lists
        // the search below needs (one key and one time per matching entry).
        int n = run.Segments.Count;
        var positions = AttemptPositions(run);
        int count = run.AttemptHistory.Count;
        var starts = new int[count]; // per attempt: the segment of its previous time, or of a missing entry (-1: none yet)
        Array.Fill(starts, -1);
        var seen = new int[count];
        var matching = new List<TimeSpan>();
        var weightedLists = new List<List<(double Key, TimeSpan Value)>?>(n);
        int overallStart = -1;
        for (int cur = 0; cur < n; cur++)
        {
            matching.Clear();
            var history = run.Segments[cur].SegmentHistory;
            if (positions is not null)
            {
                foreach (var (id, entry) in history)
                {
                    if (!positions.TryGetValue(id, out int a)) continue;
                    seen[a] = cur + 1;
                    if (entry[method] is { } t)
                    {
                        if (starts[a] == overallStart) matching.Add(t);
                        starts[a] = cur;
                    }
                }
                for (int a = 0; a < count; a++) if (seen[a] != cur + 1) starts[a] = cur;
            }
            else
            {
                for (int a = 0; a < count; a++)
                {
                    if (history.TryGetValue(run.AttemptHistory[a].Index, out var entry))
                    {
                        if (entry[method] is { } t)
                        {
                            if (starts[a] == overallStart) matching.Add(t);
                            starts[a] = cur;
                        }
                    }
                    else starts[a] = cur;
                }
            }

            var curPB = run.Segments[cur].PersonalBestSplitTime[method];
            var previousPB = overallStart >= 0 ? run.Segments[overallStart].PersonalBestSplitTime[method] : null;
            if (matching.Count > 0) overallStart = cur;
            else if (curPB is not null && previousPB is not null)
            {
                matching.Add(curPB.Value - previousPB.Value);
                overallStart = cur;
            }
            else
            {
                weightedLists.Add(null);
                continue;
            }
            weightedLists.Add(BalancedWeights(matching));
        }

        // Lists whose keys are all numbers (then they never decrease) can be binary searched.
        var monotonic = new bool[weightedLists.Count];
        for (int i = 0; i < weightedLists.Count; i++)
            monotonic[i] = weightedLists[i] is { } list && list.TrueForAll(x => !double.IsNaN(x.Key));
        TimeSpan? goal = run.Segments[^1].PersonalBestSplitTime[method];
        var output = new List<TimeSpan>();
        TimeSpan runSum;
        double percMax = 1.0, percMin = 0.0;
        int loopProtection = 0;
        do
        {
            runSum = TimeSpan.Zero;
            output.Clear();
            double percentile = 0.5 * (percMax - percMin) + percMin;
            for (int listIndex = 0; listIndex < weightedLists.Count; listIndex++)
            {
                var weighted = weightedLists[listIndex];
                if (weighted is null)
                {
                    output.Add(TimeSpan.Zero);
                    continue;
                }
                TimeSpan value = TimeSpan.Zero;
                if (weighted.Count > 1)
                {
                    // LiveSplit walks the list to the first key at or above the percentile. The keys never decrease
                    // (cumulative weights over the list's order), so a binary search finds the same one; lists with
                    // a NaN key (all weights but one zero) keep the walk.
                    int k = monotonic[listIndex] ? FirstKeyAtLeast(weighted, percentile) : -1;
                    if (k < 0)
                    {
                        for (k = 0; k < weighted.Count; k++)
                            if (weighted[k].Key > percentile || weighted[k].Key == percentile) break;
                    }
                    if (k < weighted.Count)
                    {
                        if (weighted[k].Key > percentile)
                            value = Interpolate(percentile, weighted[k].Value, weighted[k].Key, weighted[k - 1].Value, weighted[k - 1].Key);
                        else if (weighted[k].Key == percentile)
                            value = weighted[k].Value;
                    }
                }
                else value = weighted[0].Value;
                output.Add(value);
                runSum += value;
            }
            if (runSum > goal) percMax = percentile;
            else percMin = percentile;
            loopProtection++;
        }
        while (!(runSum - goal).Equals(TimeSpan.Zero) && loopProtection < 50 && goal is not null);

        var result = new TimeSpan?[n];
        TimeSpan totalTime = TimeSpan.Zero;
        for (int i = 0; i < n; i++)
        {
            totalTime += output[i];
            result[i] = output[i] == TimeSpan.Zero ? null : totalTime;
        }
        return result;
    }

    /// <summary>
    /// A segment's times in order of value with their cumulative weights (newest weighs most), scaled from 0 to 1, as
    /// LiveSplit's Percentile generator computes them: times sorted stably (equal times keep their history order), the
    /// weights summed in that order.
    /// </summary>
    private static List<(double Key, TimeSpan Value)> BalancedWeights(List<TimeSpan> times)
    {
        int m = times.Count;
        if (m == 1) return [(1.0, times[0])];
        var order = new (TimeSpan Value, int Index)[m];
        for (int i = 0; i < m; i++) order[i] = (times[i], i);
        Array.Sort(order); // by time, then by position: the order of a stable sort by time
        double totalWeight = 0.0;
        for (int i = 0; i < m; i++) totalWeight += Weight(BalancedWeight, order[i].Index, m);
        double smallest = Weight(BalancedWeight, order[0].Index, m), range = totalWeight - smallest, agg = 0.0;
        var weighted = new List<(double Key, TimeSpan Value)>(m);
        for (int i = 0; i < m; i++)
        {
            agg += Weight(BalancedWeight, order[i].Index, m);
            weighted.Add(((agg - smallest) / range, order[i].Value));
        }
        return weighted;
    }


    /// <summary>The first index whose key is at least <paramref name="value"/> (keys never decrease); Count when none.</summary>
    private static int FirstKeyAtLeast(List<(double Key, TimeSpan Value)> list, double value)
    {
        int lo = 0, hi = list.Count;
        while (lo < hi)
        {
            int mid = (lo + hi) >>> 1;
            if (list[mid].Key >= value) hi = mid;
            else lo = mid + 1;
        }
        return lo;
    }

        private static TimeSpan Interpolate(double perc, TimeSpan value1, double key1, TimeSpan value2, double key2)
    {
        double down = (key1 - perc) * value2.Ticks / (key1 - key2);
        double up = (perc - key2) * value1.Ticks / (key1 - key2);
        return TimeSpan.FromTicks(Convert.ToInt64(up + down));
    }

    internal static int MaxAttemptIndex(Run run) => run.AttemptHistory.Count == 0 ? 0 : run.AttemptHistory.Max(a => a.Index);
}

/// <summary>The result of <see cref="GoalComparison.Generate"/>: the split times and what limited them.</summary>
/// <param name="SplitTimes">Cumulative goal split times (null where history is missing).</param>
/// <param name="SegmentTimes">The goal's segment times.</param>
/// <param name="CoveredSegments">Segments with recorded history; later segments get no goal time.</param>
/// <param name="Fastest">The fastest reachable final time (the history's best segments).</param>
/// <param name="Slowest">The slowest reachable final time (the history's worst segments).</param>
/// <param name="Final">The generated final time (the target, unless it was outside the reachable range).</param>
public sealed record GoalResult(TimeSpan?[] SplitTimes, TimeSpan?[] SegmentTimes, int CoveredSegments, TimeSpan? Fastest, TimeSpan? Slowest,
    TimeSpan? Final, double Percentile)
{
    public bool Capped(TimeSpan target) => Final is { } f && (target < Fastest || target > Slowest) && f != target;
}

/// <summary>
/// Goal comparisons, ported from livesplit-core's <c>comparison::goal</c> and <c>analysis::SkillCurve</c> (MIT,
/// Copyright (c) 2017 Christopher Serr, Sergey Papushin, Cris Hall-Ramos); LiveSplit 1.8 has no goal generator, LiveSplit
/// One's "Generate Goal Comparison" is this. Every segment's recorded times (recent attempts weigh more; times after a
/// skipped split are left out) form a curve from its fastest to its slowest time; the generator finds the one point on
/// all curves whose segment times add up to the target. Only targets between the history's best and worst segments are
/// reachable; others are capped to that range. Segments from the first one without history onwards get no goal time.
/// </summary>
public static class GoalComparison
{
    private const double Weight = 0.75;
    private const int Tries = 50;

    public static GoalResult Generate(Run run, TimingMethod method, TimeSpan target)
    {
        var curve = SkillCurve(run, method);
        int covered = curve.Count;
        var result = new TimeSpan?[run.Segments.Count];
        var segments = new TimeSpan?[run.Segments.Count];
        if (covered == 0) return new GoalResult(result, segments, 0, null, null, null, 0);
        double percentile = FindPercentile(curve, target);
        TimeSpan sum = TimeSpan.Zero;
        for (int i = 0; i < covered; i++)
        {
            var t = At(curve[i], percentile);
            segments[i] = t;
            sum += t;
            result[i] = sum;
        }
        return new GoalResult(result, segments, covered, Sum(curve, 0), Sum(curve, 1), sum, percentile);
    }

    private static TimeSpan Sum(List<List<(double W, TimeSpan T)>> curve, double p)
    {
        TimeSpan sum = TimeSpan.Zero;
        foreach (var c in curve) sum += At(c, p);
        return sum;
    }

    /// <summary>The skill curve of the segments from <paramref name="start"/> on (livesplit-core's <c>SkillCurve::for_segments</c> on that slice).</summary>
    internal static List<List<(double W, TimeSpan T)>> SkillCurve(Run run, TimingMethod method, int start = 0)
    {
        var all = new List<List<(double W, TimeSpan T)>>();
        for (int i = start; i < run.Segments.Count; i++)
        {
            if (SegmentCurve(run, method, i, skipCheck: i > start) is not { } list) break;
            all.Add(list);
        }
        return all;
    }

    /// <summary>
    /// One segment's part of the skill curve, or null without history. It depends only on this segment's history and,
    /// with <paramref name="skipCheck"/> (not the first segment of the slice), the previous segment's skips.
    /// </summary>
    internal static List<(double W, TimeSpan T)>? SegmentCurve(Run run, TimingMethod method, int i, bool skipCheck)
    {
        double weight = 1.0;
        // Newest first. The previous segment's history is walked alongside (both are in index order) instead of looked
        // up for every entry.
        var history = run.Segments[i].SegmentHistory.ToArray();
        var list = new List<(double W, TimeSpan T)>(history.Length); // kept by the PB chance cache: no spare capacity
        var before = skipCheck ? run.Segments[i - 1].SegmentHistory.ToArray() : [];
        int p = before.Length - 1;
        for (int h = history.Length - 1; h >= 0; h--)
        {
            var (id, time) = history[h];
            if (id < 1) break; // actual runs only (imported history has indices ≤ 0)
            if (time[method] is not { } t) continue;
            while (p >= 0 && before[p].Key > id) p--;
            bool skip = skipCheck && p >= 0 && before[p].Key == id && before[p].Value[method] is null;
            if (skip) continue;
            list.Add((weight, t));
            weight *= Weight;
        }
        if (list.Count == 0) return null;
        list.TrimExcess();
        list.Sort((a, b) => a.T.CompareTo(b.T));
        double acc = 0;
        for (int k = 0; k < list.Count; k++)
        {
            acc += list[k].W;
            list[k] = (acc, list[k].T);
        }
        double min = list[0].W, diff = list[^1].W - min;
        if (diff != 0)
            for (int k = 0; k < list.Count; k++) list[k] = ((list[k].W - min) / diff, list[k].T);
        return list;
    }

    private static TimeSpan At(List<(double W, TimeSpan T)> list, double percentile)
    {
        int lo = 0, hi = list.Count - 1, found = -1;
        while (lo <= hi)
        {
            int mid = (lo + hi) / 2;
            if (list[mid].W < percentile) lo = mid + 1;
            else if (list[mid].W > percentile) hi = mid - 1;
            else { found = mid; break; }
        }
        if (found >= 0) return list[found].T;
        int right = lo, left = Math.Max(0, right - 1);
        right = Math.Min(right, list.Count - 1);
        if (left == right) return list[left].T;
        var (wl, tl) = list[left];
        var (wr, tr) = list[right];
        double r = 1.0 / (wr - wl);
        double seconds = (wr - percentile) * tl.TotalSeconds * r + (percentile - wl) * tr.TotalSeconds * r;
        return TimeSpan.FromTicks((long)Math.Round(seconds * TimeSpan.TicksPerSecond));
    }

    /// <summary>livesplit-core's <c>find_percentile_for_time</c>: the percentile whose segment times (after <paramref name="offset"/>) add up to <paramref name="target"/>.</summary>
    internal static double FindPercentile(IReadOnlyList<List<(double W, TimeSpan T)>> curve, TimeSpan target, TimeSpan offset = default)
    {
        double min = 0.0, max = 1.0;
        for (int i = 0; i < Tries; i++)
        {
            double p = 0.5 * (max + min);
            var sum = offset;
            foreach (var segment in curve) sum += At(segment, p);
            int c = sum.CompareTo(target);
            if (c == 0) return p;
            if (c < 0) min = p;
            else max = p;
        }
        return 0.5 * (max + min);
    }
}
