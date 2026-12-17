namespace LinuxSplit.Timing;

/// <summary>
/// Sum of Best and Sum of Worst over a run's segments, ported from LiveSplit 1.8's <c>SumOfBest</c>, <c>SumOfWorst</c> and
/// <c>SumOfSegmentsHelper</c> (MIT, Copyright (c) 2013 Christopher Serr and Sergey Papushin). The calculation is
/// LiveSplit's: a shortest (or longest) path over the split points where every segment can be crossed by its best
/// segment, by a combined segment recorded in the history (an attempt that skipped splits), by the Personal Best and
/// optionally by the current attempt. The "simple" calculation only uses best segments and the Personal Best.
/// <para>Predictions are indexed by split point: <c>predictions[0]</c> is the start, <c>predictions[i + 1]</c> the
/// split after segment <c>i</c>.</para>
/// </summary>
public static class SumOfSegments
{
    public static TimeSpan? SumOfBest(Run run, TimingMethod method, bool simple = false, bool useCurrentRun = true, Branches? branches = null)
    {
        var predictions = new TimeSpan?[run.Segments.Count + 1];
        return CalculateSumOfBest(run, predictions, simple, useCurrentRun, method, branches);
    }

    /// <summary>
    /// The combined-segment branches of the Sum of Best (Stage G.2): for each segment, where each recorded attempt that
    /// skipped it continues and the time it took, keeping only the shortest time per target segment. They depend only
    /// on the stored history, so a caller can keep them until the run data changes; the current attempt is added
    /// separately each time. Using them gives exactly LiveSplit's result: every candidate is a minimum, and the
    /// shortest branch to a segment is the only one that can win.
    /// </summary>
    public sealed class Branches
    {
        internal Branches((int Target, TimeSpan Time)[][] from) => From = from;
        internal (int Target, TimeSpan Time)[][] From { get; }

        /// <summary>As plain numbers (a cache of the storage backend): per segment the count, then target and ticks.</summary>
        public long[] Encode()
        {
            var data = new List<long> { From.Length };
            foreach (var list in From)
            {
                data.Add(list.Length);
                foreach (var (target, time) in list) { data.Add(target); data.Add(time.Ticks); }
            }
            return [.. data];
        }

        /// <summary>Branches from <see cref="Encode"/>, or null when the data does not fit <paramref name="segments"/> segments.</summary>
        public static Branches? Decode(long[] data, int segments)
        {
            if (data.Length == 0 || data[0] != segments) return null;
            var from = new (int, TimeSpan)[segments][];
            int p = 1;
            for (int i = 0; i < segments; i++)
            {
                if (p >= data.Length) return null;
                long count = data[p++];
                if (count < 0 || p + count * 2 > data.Length) return null;
                var list = new (int, TimeSpan)[count];
                for (int k = 0; k < count; k++)
                {
                    long target = data[p++];
                    if (target < 0 || target > segments) return null;
                    list[k] = ((int)target, TimeSpan.FromTicks(data[p++]));
                }
                from[i] = list;
            }
            return p == data.Length ? new Branches(from) : null;
        }
    }

    /// <summary>The history's Sum of Best branches for <paramref name="method"/> (see <see cref="Branches"/>).</summary>
    public static Branches BestBranches(Run run, TimingMethod method)
    {
        var from = new (int, TimeSpan)[run.Segments.Count][];
        var shortest = new Dictionary<int, TimeSpan>();
        for (int segmentIndex = 0; segmentIndex < run.Segments.Count; segmentIndex++)
        {
            shortest.Clear();
            // Only entries without a time start a branch (skipped splits; a stored history finds them by index).
            foreach (var (runIndex, time) in run.Segments[segmentIndex].SegmentHistory.WithoutTime(method))
            {
                if (segmentIndex == 0 || !run.Segments[segmentIndex - 1].SegmentHistory.TryGetValue(runIndex, out var previous) || previous[method] is not null)
                {
                    if (TrackBranch(run, TimeSpan.Zero, segmentIndex + 1, runIndex, method) is not ({ } t, int i)) continue;
                    if (!shortest.TryGetValue(i, out var known) || t < known) shortest[i] = t;
                }
            }
            from[segmentIndex] = [.. shortest.Select(x => (x.Key, x.Value))];
        }
        return new Branches(from);
    }

    /// <summary>LiveSplit's <c>CalculateSumOfBest(run, 0, run.Count - 1, …)</c>; fills <paramref name="predictions"/>.</summary>
    /// <param name="branches">The history's branches (<see cref="BestBranches"/>) when the caller keeps them; read from the history otherwise.</param>
    public static TimeSpan? CalculateSumOfBest(Run run, TimeSpan?[] predictions, bool simple, bool useCurrentRun, TimingMethod method, Branches? branches = null)
    {
        predictions[0] = TimeSpan.Zero;
        for (int segmentIndex = 0; segmentIndex < run.Segments.Count; segmentIndex++)
        {
            var currentTime = predictions[segmentIndex];
            if (currentTime is null) continue;
            Best(predictions, currentTime + run.Segments[segmentIndex].BestSegmentTime[method], segmentIndex + 1);
            if (!simple && branches is not null)
            {
                foreach (var (i, t) in branches.From[segmentIndex]) Best(predictions, currentTime + t, i);
            }
            else if (!simple)
            {
                foreach (var (runIndex, time) in run.Segments[segmentIndex].SegmentHistory.WithoutTime(method))
                {
                    if (segmentIndex == 0 || !run.Segments[segmentIndex - 1].SegmentHistory.TryGetValue(runIndex, out var previous) || previous[method] is not null)
                    {
                        var (t, i) = TrackBranch(run, currentTime, segmentIndex + 1, runIndex, method);
                        Best(predictions, t, i);
                    }
                }
            }
            if (useCurrentRun)
            {
                var (t, i) = TrackCurrentRun(run, currentTime, segmentIndex, method);
                Best(predictions, t, i);
            }
            var (pt, pi) = TrackPersonalBestRun(run, currentTime, segmentIndex, method);
            Best(predictions, pt, pi);
        }
        return predictions[run.Segments.Count];
    }

    /// <summary>LiveSplit's <c>SumOfWorst.CalculateSumOfWorst(run, 0, run.Count - 1, …)</c>.</summary>
    public static TimeSpan? CalculateSumOfWorst(Run run, TimeSpan?[] predictions, bool useCurrentRun, TimingMethod method)
    {
        predictions[0] = TimeSpan.Zero;
        for (int segmentIndex = 0; segmentIndex < run.Segments.Count; segmentIndex++)
        {
            var currentTime = predictions[segmentIndex];
            if (currentTime is null) continue;
            Worst(predictions, currentTime + run.Segments[segmentIndex].BestSegmentTime[method], segmentIndex + 1);
            // The previous segment's history is merged in key order (not looked up per entry); an entry with a time ends
            // its branch at once (TrackBranch's first step), others are followed into the next segments.
            using (var previousHistory = segmentIndex == 0 ? null : new HistoryCursor(run.Segments[segmentIndex - 1].SegmentHistory))
                foreach (var (runIndex, time) in run.Segments[segmentIndex].SegmentHistory)
                {
                    if (previousHistory is null || !previousHistory.TryGetValue(runIndex, out var previous) || previous[method] is not null)
                    {
                        var (t, i) = time[method] is { } own ? (own + currentTime, segmentIndex + 1) : TrackBranch(run, currentTime, segmentIndex + 1, runIndex, method);
                        Worst(predictions, t, i);
                    }
                }
            if (useCurrentRun)
            {
                var (t, i) = TrackCurrentRun(run, currentTime, segmentIndex, method);
                Worst(predictions, t, i);
            }
            var (pt, pi) = TrackPersonalBestRun(run, currentTime, segmentIndex, method);
            Worst(predictions, pt, pi);
        }
        return predictions[run.Segments.Count];
    }

    private static void Best(TimeSpan?[] predictions, TimeSpan? time, int index)
    {
        if (time.HasValue && (!predictions[index].HasValue || time < predictions[index])) predictions[index] = time;
    }

    private static void Worst(TimeSpan?[] predictions, TimeSpan? time, int index)
    {
        if (time.HasValue && (!predictions[index].HasValue || time > predictions[index])) predictions[index] = time;
    }

    internal static (TimeSpan? Time, int Index) TrackCurrentRun(Run run, TimeSpan? currentTime, int segmentIndex, TimingMethod method)
    {
        if (segmentIndex > 0 && !run.Segments[segmentIndex - 1].SplitTime[method].HasValue) return (null, 0);
        var first = segmentIndex < 1 ? TimeSpan.Zero : run.Segments[segmentIndex - 1].SplitTime[method];
        for (; segmentIndex < run.Segments.Count; segmentIndex++)
            if (run.Segments[segmentIndex].SplitTime[method] is { } second) return (second - first + currentTime, segmentIndex + 1);
        return (null, 0);
    }

    internal static (TimeSpan? Time, int Index) TrackPersonalBestRun(Run run, TimeSpan? currentTime, int segmentIndex, TimingMethod method)
    {
        if (segmentIndex > 0 && !run.Segments[segmentIndex - 1].PersonalBestSplitTime[method].HasValue) return (null, 0);
        var first = segmentIndex < 1 ? TimeSpan.Zero : run.Segments[segmentIndex - 1].PersonalBestSplitTime[method];
        for (; segmentIndex < run.Segments.Count; segmentIndex++)
            if (run.Segments[segmentIndex].PersonalBestSplitTime[method] is { } second) return (second - first + currentTime, segmentIndex + 1);
        return (null, 0);
    }

    /// <summary>Follows one attempt's history from <paramref name="segmentIndex"/> to its next recorded segment time.</summary>
    internal static (TimeSpan? Time, int Index) TrackBranch(Run run, TimeSpan? currentTime, int segmentIndex, int runIndex, TimingMethod method)
    {
        for (; segmentIndex < run.Segments.Count; segmentIndex++)
        {
            if (!run.Segments[segmentIndex].SegmentHistory.TryGetValue(runIndex, out var time)) break;
            if (time[method] is { } t) return (t + currentTime, segmentIndex + 1);
        }
        return (null, 0);
    }
}

/// <summary>
/// A segment history entry that may make the Sum of Best misleading: a combined segment time (recorded when splits were
/// skipped) that is faster than the best segments it spans. Found exactly as LiveSplit's "Clean Sum of Best" finds them.
/// </summary>
/// <param name="StartIndex">The segment before the combined stretch (-1: the start of the run).</param>
/// <param name="EndIndex">The segment whose history holds the combined time.</param>
/// <param name="AttemptId">The attempt (segment history index).</param>
/// <param name="TimeBetween">The recorded combined time.</param>
/// <param name="CombinedBest">The best segments of the same stretch combined (null when they are incomplete).</param>
public sealed record SumOfBestCleanup(TimingMethod Method, int StartIndex, int EndIndex, int AttemptId, TimeSpan TimeBetween,
    TimeSpan? CombinedBest, Attempt? Attempt)
{
    /// <summary>How many segments the combined time covers.</summary>
    public int SegmentCount => EndIndex - StartIndex;
}

public static class SumOfBestCleaner
{
    /// <summary>
    /// Finds the entries LiveSplit's "Clean Sum of Best" would ask about (both timing methods, Real Time first), in
    /// LiveSplit's order. Each history entry is listed once (the first question LiveSplit would ask about it). Legitimate
    /// single-segment golds are never listed: only combined times from skipped splits can be.
    /// </summary>
    public static List<SumOfBestCleanup> Find(Run run) => Pass(run, null);

    /// <summary>
    /// LiveSplit's pass: every question is decided as it is asked, and an accepted entry is removed at once (so later
    /// questions about the same attempt may no longer arise). Returns the questions asked.
    /// </summary>
    private static List<SumOfBestCleanup> Pass(Run run, Func<SumOfBestCleanup, bool>? remove)
    {
        var found = new List<SumOfBestCleanup>();
        var seen = new HashSet<(TimingMethod, int, int)>();
        foreach (var method in new[] { TimingMethod.RealTime, TimingMethod.GameTime })
        {
            var predictions = new TimeSpan?[run.Segments.Count + 1];
            SumOfSegments.CalculateSumOfBest(run, predictions, simple: true, useCurrentRun: false, method);
            for (int segmentIndex = 0; segmentIndex < run.Segments.Count; segmentIndex++)
            {
                var currentTime = predictions[segmentIndex];
                foreach (var (runIndex, time) in run.Segments[segmentIndex].SegmentHistory.ToList())
                {
                    if (time[method] is not null) continue;
                    var (predicted, index) = SumOfSegments.TrackBranch(run, currentTime, segmentIndex + 1, runIndex, method);
                    if (index <= 0 || predicted is not { } p) continue;
                    int ending = index - 1, starting = segmentIndex - 1;
                    if (predictions[ending + 1] is { } best && p >= best) continue;
                    if (!run.Segments[ending].SegmentHistory.TryGetValue(runIndex, out var element) || element[method] is not { } between) continue;
                    if (!seen.Add((method, ending, runIndex))) continue;
                    var combined = predictions[ending + 1] - predictions[starting + 1];
                    var cleanup = new SumOfBestCleanup(method, starting, ending, runIndex, between, combined,
                        run.AttemptHistory.FirstOrDefault(a => a.Index == runIndex));
                    found.Add(cleanup);
                    if (remove?.Invoke(cleanup) == true) run.Segments[ending].SegmentHistory.Remove(runIndex);
                }
            }
        }
        return found;
    }

    /// <summary>
    /// Removes the accepted entries in LiveSplit's order (LiveSplit removes the whole history element of the ending
    /// segment). Accepting one entry can make a later one moot (its path through that attempt is gone); such entries are
    /// not removed. Returns the entries removed.
    /// </summary>
    public static List<SumOfBestCleanup> Apply(Run run, IEnumerable<SumOfBestCleanup> accepted)
    {
        var keys = accepted.Select(Key).ToHashSet();
        var removed = new List<SumOfBestCleanup>();
        Pass(run, c =>
        {
            if (!keys.Contains(Key(c))) return false;
            removed.Add(c);
            return true;
        });
        return removed;
    }

    public static (TimingMethod, int, int) Key(SumOfBestCleanup c) => (c.Method, c.EndIndex, c.AttemptId);
}
