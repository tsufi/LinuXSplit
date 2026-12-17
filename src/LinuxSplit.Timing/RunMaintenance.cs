namespace LinuxSplit.Timing;

/// <summary>
/// Run upkeep done by LiveSplit after every reset and when a run becomes the Personal Best, ported from LiveSplit 1.8's
/// <c>RunExtensions</c> (<c>FixSplits</c>, <c>ImportSegmentHistory</c>, <c>GetMinSegmentHistoryIndex</c>) and
/// <c>AttemptDeletionHelper</c> (MIT, Copyright (c) 2013 Christopher Serr and Sergey Papushin).
/// </summary>
public static class RunMaintenance
{
    public static TimePair With(this TimePair pair, TimingMethod method, TimeSpan? value) =>
        method == TimingMethod.RealTime ? pair with { RealTime = value } : pair with { GameTime = value };

    /// <summary>The smallest segment history index (at most 1), as LiveSplit's <c>SegmentHistory.GetMinIndex</c>.</summary>
    public static int MinIndex(HistoryMap history) => history.FirstKey is { } first ? Math.Min(first, 1) : 1;

    public static int MinSegmentHistoryIndex(Run run) => run.Segments.Count == 0 ? 1 : run.Segments.Min(s => MinIndex(s.SegmentHistory));

    /// <summary>
    /// Keeps the previous Personal Best's segment times as history (Real Time and Game Time at new indices below the
    /// smallest one), as LiveSplit does before replacing the PB.
    /// </summary>
    /// <returns>The two history indices written (Real Time's, then Game Time's).</returns>
    public static (int RealTime, int GameTime) ImportSegmentHistory(Run run)
    {
        int minIndex = MinSegmentHistoryIndex(run);
        Import(run, TimingMethod.RealTime, minIndex - 1);
        Import(run, TimingMethod.GameTime, minIndex - 2);
        return (minIndex - 1, minIndex - 2);
    }

    private static void Import(Run run, TimingMethod method, int index)
    {
        TimeSpan prev = TimeSpan.Zero;
        foreach (var s in run.Segments)
        {
            s.SegmentHistory[index] = default(TimePair).With(method, s.PersonalBestSplitTime[method] - prev);
            if (s.PersonalBestSplitTime[method] is { } pb) prev = pb;
        }
    }

    /// <summary>
    /// LiveSplit's <c>FixSplits</c>: removes negative best segments; drops history where the best segment is missing;
    /// keeps comparison times from decreasing; lowers best segments the PB beats; raises history times below the best
    /// segment to it; removes duplicate imported history; removes skipped-split entries that no time follows; and moves
    /// history of unknown attempts below the smallest index.
    /// </summary>
    /// <returns>
    /// True when no history had to be reattached; the result is then a state FixSplits leaves unchanged, which
    /// <see cref="FixSplitsAfter"/> relies on.
    /// </returns>
    public static bool FixSplits(Run run)
    {
        foreach (var method in new[] { TimingMethod.RealTime, TimingMethod.GameTime })
        {
            FixComparisonTimesAndHistory(run, method);
            RemoveDuplicates(run, method);
        }
        RemoveNullValues(run);
        return !ReattachUnattachedSegmentHistoryElements(run);
    }

    /// <summary>
    /// The same result as <see cref="FixSplits"/>, for a run that FixSplits left unchanged before and that has since
    /// changed only as a timer reset changes it (Stage G.2): history entries written at <paramref name="changed"/>
    /// indices (the new attempt's, at most the largest attempt index; or the Personal Best's imported history, below the
    /// smallest index), an attempt added, best segments lowered or set where they were missing, and Personal Best split
    /// times replaced. Every check FixSplits makes over the whole history is then only needed for the changed entries,
    /// or for a segment whose best segment was removed or whose imported history may now be a duplicate; such segments
    /// get the full check. Returns false (and changes nothing) when the precondition cannot be confirmed cheaply; the
    /// caller then runs <see cref="FixSplits"/>. The probe compares both on random timer sessions.
    /// </summary>
    public static bool FixSplitsAfter(Run run, IReadOnlyCollection<int> changed)
    {
        int maxIndex = ComparisonGenerator.MaxAttemptIndex(run);
        foreach (int k in changed) if (k > maxIndex || (k > 0 && !run.AttemptHistory.Exists(a => a.Index == k))) return false;
        if (run.AttemptHistory.Exists(a => a.Index < 1)) return false; // RemoveDuplicates treats such attempts specially
        // Indices where entries were written or removed: removing one segment's entry can leave another segment's
        // skipped-split entry of the same attempt at the end, which RemoveNullValues then removes.
        var touched = new HashSet<int>(changed);
        foreach (var method in new[] { TimingMethod.RealTime, TimingMethod.GameTime })
        {
            FixComparisonTimesAndHistoryAfter(run, method, changed, maxIndex, touched);
            RemoveDuplicatesAfter(run, changed, touched);
        }
        RemoveNullValuesAfter(run, touched, maxIndex);
        // Nothing above the largest attempt index was added, so there is nothing to reattach.
        return true;
    }

    private static void FixComparisonTimesAndHistoryAfter(Run run, TimingMethod method, IReadOnlyCollection<int> changed, int maxIndex, HashSet<int> touched)
    {
        var removedBest = new bool[run.Segments.Count];
        for (int i = 0; i < run.Segments.Count; i++)
        {
            var s = run.Segments[i];
            if (s.BestSegmentTime[method] < TimeSpan.Zero) { s.BestSegmentTime = s.BestSegmentTime.With(method, null); removedBest[i] = true; }
        }

        // History is dropped where the best segment is missing. Unchanged entries were already dropped, unless the best
        // segment was only now removed (negative): that segment is checked in full.
        var pending = new List<int>();
        for (int i = 0; i < run.Segments.Count; i++)
        {
            var s = run.Segments[i];
            if (s.BestSegmentTime[method] is not null) continue;
            int min = MinIndex(s.SegmentHistory);
            pending.Clear();
            if (removedBest[i])
            {
                foreach (var (k, v) in s.SegmentHistory)
                    if (k >= min && k <= maxIndex && v[method] is not null) pending.Add(k);
            }
            else
                foreach (int k in changed)
                    if (k >= min && k <= maxIndex && s.SegmentHistory.TryGetValue(k, out var v) && v[method] is not null) pending.Add(k);
            foreach (int k in pending) { s.SegmentHistory.Remove(k); touched.Add(k); }
        }

        FixComparisonTimes(run, method);

        // History below the best segment is raised to it. Best segments only went down since the last check (or were set
        // where they, and so the segment's times for this method, were missing), so only changed entries can be below.
        foreach (var s in run.Segments)
        {
            if (s.BestSegmentTime[method] is not { } best) continue;
            int min = MinIndex(s.SegmentHistory);
            foreach (int k in changed)
                if (k >= min && k <= maxIndex && s.SegmentHistory.TryGetValue(k, out var v) && v[method] < best)
                    s.SegmentHistory[k] = v.With(method, best);
        }
    }

    /// <summary>
    /// <see cref="RemoveDuplicates"/> for the segments it could change: those with a changed entry at an index ≤ 0
    /// (imported history), or whose imported history shares a time with a changed attempt's entry. In every other
    /// segment the imported entries and the times they are compared with are as they were, so nothing changes.
    /// </summary>
    private static void RemoveDuplicatesAfter(Run run, IReadOnlyCollection<int> changed, HashSet<int> touched)
    {
        HashSet<int>? attempts = null;
        foreach (var s in run.Segments)
        {
            var history = s.SegmentHistory;
            if (history.FirstKey is not <= 0) continue; // no imported history
            bool affected = false;
            foreach (int k in changed)
            {
                if (!history.TryGetValue(k, out var e)) continue;
                if (k <= 0) { affected = true; break; }
                foreach (var (j, imported) in history)
                {
                    if (j > 0) break;
                    if ((e.RealTime is { } r && imported.RealTime == r) || (e.GameTime is { } g && imported.GameTime == g)) { affected = true; break; }
                }
                if (affected) break;
            }
            if (!affected) continue;
            attempts ??= run.AttemptHistory.Select(a => a.Index).ToHashSet();
            RemoveDuplicates(s, attempts, new HashSet<TimeSpan>(), new HashSet<TimeSpan>(), touched);
        }
    }

    /// <summary><see cref="RemoveNullValues"/> for the touched indices only: it treats every index on its own.</summary>
    private static void RemoveNullValuesAfter(Run run, IReadOnlyCollection<int> changed, int maxIndex)
    {
        int minIndex = MinSegmentHistoryIndex(run);
        foreach (int k in changed)
        {
            if (k < minIndex || k > maxIndex) continue;
            int skipped = 0; // consecutive entries without a time, ending at the previous segment
            for (int i = 0; i < run.Segments.Count; i++)
            {
                if (run.Segments[i].SegmentHistory.TryGetValue(k, out var e))
                {
                    if (e.RealTime is null && e.GameTime is null) skipped++;
                    else skipped = 0;
                }
                else
                {
                    if (skipped > 0) Remove(run, k, i - skipped, i);
                    skipped = 0;
                }
            }
            if (skipped > 0) Remove(run, k, run.Segments.Count - skipped, run.Segments.Count);
        }
    }

    private static void FixComparisonTimesAndHistory(Run run, TimingMethod method)
    {
        foreach (var s in run.Segments)
            if (s.BestSegmentTime[method] < TimeSpan.Zero) s.BestSegmentTime = s.BestSegmentTime.With(method, null);

        int maxIndex = ComparisonGenerator.MaxAttemptIndex(run);
        var pending = new List<int>();
        foreach (var s in run.Segments)
        {
            if (s.BestSegmentTime[method] is not null) continue;
            int min = MinIndex(s.SegmentHistory);
            pending.Clear();
            foreach (var (k, v) in s.SegmentHistory)
                if (k >= min && k <= maxIndex && v[method] is not null) pending.Add(k);
            foreach (int k in pending) s.SegmentHistory.Remove(k);
        }

        FixComparisonTimes(run, method);

        foreach (var s in run.Segments)
        {
            if (s.BestSegmentTime[method] is not { } best) continue;
            int min = MinIndex(s.SegmentHistory);
            pending.Clear();
            foreach (var (k, v) in s.SegmentHistory)
                if (k >= min && k <= maxIndex && v[method] < best) pending.Add(k);
            foreach (int k in pending) s.SegmentHistory[k] = s.SegmentHistory[k].With(method, best);
        }
    }

    /// <summary>Comparison split times never decrease; best segments are lowered where the Personal Best beats them.</summary>
    private static void FixComparisonTimes(Run run, TimingMethod method)
    {
        foreach (string comparison in run.CustomComparisons.Prepend(ComparisonNames.PersonalBest))
        {
            TimeSpan previous = TimeSpan.Zero;
            foreach (var s in run.Segments)
            {
                bool pb = comparison == ComparisonNames.PersonalBest;
                var time = pb ? s.PersonalBestSplitTime : s.Comparisons.GetValueOrDefault(comparison);
                if (time[method] is not { } t) continue;
                if (t < previous)
                {
                    time = time.With(method, previous);
                    if (pb) s.PersonalBestSplitTime = time;
                    else s.Comparisons[comparison] = time;
                    t = previous;
                }
                if (pb)
                {
                    var segment = t - previous;
                    if (s.BestSegmentTime[method] is not { } best || best > segment) s.BestSegmentTime = s.BestSegmentTime.With(method, segment);
                }
                previous = t;
            }
            }
    }

    private static void RemoveDuplicates(Run run, TimingMethod method)
    {
        var rta = new HashSet<TimeSpan>();
        var igt = new HashSet<TimeSpan>();
        // The attempts' times of each segment (the set does not depend on order, so each history is read once).
        var attempts = run.AttemptHistory.Select(a => a.Index).ToHashSet();
        foreach (var s in run.Segments) RemoveDuplicates(s, attempts, rta, igt);
    }

    /// <summary>One segment of LiveSplit's RemoveDuplicates (its timing method argument is not used, as upstream).</summary>
    private static void RemoveDuplicates(Segment s, HashSet<int> attempts, HashSet<TimeSpan> rta, HashSet<TimeSpan> igt, HashSet<int>? removed = null)
    {
        // Only imported history (indices ≤ 0) can be removed; a segment without it is left as it is.
        if (s.SegmentHistory.FirstKey is not <= 0) return;
        rta.Clear();
        igt.Clear();
        foreach (var (k, e) in s.SegmentHistory)
        {
            if (!attempts.Contains(k)) continue;
            if (e.RealTime is { } r) rta.Add(r);
            if (e.GameTime is { } g) igt.Add(g);
        }
        for (int k = MinIndex(s.SegmentHistory); k <= 0; k++)
        {
            if (!s.SegmentHistory.TryGetValue(k, out var e)) continue;
            bool isNull = true, isUnique = false;
            if (e.RealTime is { } r) { isUnique |= rta.Add(r); isNull = false; }
            if (e.GameTime is { } g) { isUnique |= igt.Add(g); isNull = false; }
            if (!isUnique && !isNull) { s.SegmentHistory.Remove(k); removed?.Add(k); }
        }
    }

    private static void RemoveNullValues(Run run)
    {
        // LiveSplit walks every attempt index over all segments: a run of skipped-split entries (no time in either
        // method) is removed when the attempt has no entry after it (a missing entry or the end of the run). Each index
        // only touches its own entries, so the walk is done for all indices at once, segment by segment, reading each
        // history once. Only indices between the smallest history index and the largest attempt index are considered.
        int maxIndex = ComparisonGenerator.MaxAttemptIndex(run);
        int minIndex = MinSegmentHistoryIndex(run);
        var pending = new Dictionary<int, int>(); // index → consecutive skipped entries ending at the previous segment
        var seen = new HashSet<int>();
        var flush = new List<int>();
        for (int index = 0; index < run.Segments.Count; index++)
        {
            var history = run.Segments[index].SegmentHistory;
            seen.Clear();
            foreach (var (k, e) in history)
            {
                if (k < minIndex || k > maxIndex) continue;
                seen.Add(k);
                if (e.RealTime is null && e.GameTime is null) pending[k] = pending.GetValueOrDefault(k) + 1;
                else pending.Remove(k);
            }
            flush.Clear();
            foreach (int k in pending.Keys) if (!seen.Contains(k)) flush.Add(k);
            foreach (int k in flush)
            {
                Remove(run, k, index - pending[k], index);
                pending.Remove(k);
            }
        }
        foreach (var (k, count) in pending) Remove(run, k, run.Segments.Count - count, run.Segments.Count);
    }

    private static void Remove(Run run, int attempt, int from, int to)
    {
        for (int i = from; i < to; i++) run.Segments[i].SegmentHistory.Remove(attempt);
    }

    /// <returns>Whether any history was reattached.</returns>
    private static bool ReattachUnattachedSegmentHistoryElements(Run run)
    {
        int maxId = run.AttemptHistory.Count == 0 ? 0 : run.AttemptHistory.Max(a => a.Index);
        int minId = MinSegmentHistoryIndex(run);
        bool any = false;
        while (true)
        {
            int unattached = run.Segments.Select(s => s.SegmentHistory.LastKey ?? 0).Where(i => i > maxId).DefaultIfEmpty().Max();
            if (unattached <= 0) break;
            any = true;
            int reassign = minId - 1;
            foreach (var s in run.Segments)
            {
                if (s.SegmentHistory.Remove(unattached, out var t)) s.SegmentHistory[reassign] = t;
            }
            minId = reassign;
        }
        return any;
    }

    /// <summary>
    /// Removes attempts and their segment history (LiveSplit's <c>AttemptDeletionHelper</c>). Best segments, the Personal
    /// Best and the attempt counter are kept: they are stored separately and may have been edited by hand.
    /// </summary>
    public static int DeleteAttempts(Run run, IEnumerable<int> attemptIds)
    {
        var ids = attemptIds.ToHashSet();
        int removed = run.AttemptHistory.RemoveAll(a => ids.Contains(a.Index));
        foreach (var s in run.Segments)
            foreach (int id in ids) s.SegmentHistory.Remove(id);
        return removed;
    }
}
