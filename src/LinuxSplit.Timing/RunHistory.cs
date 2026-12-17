namespace LinuxSplit.Timing;

public enum AttemptStatus { Completed, Reset }

/// <summary>
/// One attempt as recorded in the splits file. Only recorded facts: <see cref="LastSegment"/> is the last segment with a
/// history entry for this attempt (null when the attempt has no segment history, e.g. reset before the first split or
/// history removed); dates, pause time and times are null when the file does not have them.
/// </summary>
public sealed record AttemptInfo(int Id, AttemptStatus Status, TimePair Time, DateTimeOffset? Started, DateTimeOffset? Ended,
    TimeSpan? PauseTime, int? LastSegment, int RecordedSegments)
{
    /// <summary>Wall-clock duration minus pauses (livesplit-core's attempt duration); null without dates.</summary>
    public TimeSpan? Duration => Started is { } s && Ended is { } e ? e - s - (PauseTime ?? TimeSpan.Zero) : null;
}

public enum HistoryEntryKind { Segment, Skipped, Combined }

/// <summary>
/// One segment history entry. <see cref="HistoryEntryKind.Skipped"/>: the split was skipped (no time). <see
/// cref="HistoryEntryKind.Combined"/>: the time follows skipped splits and covers <see cref="Spans"/> segments.
/// Entries with indices of 0 or below are imported (previous Personal Bests and older history) and have no attempt.
/// </summary>
public sealed record SegmentHistoryEntry(int AttemptId, TimePair Time, HistoryEntryKind Kind, int Spans, Attempt? Attempt)
{
    public bool Imported => AttemptId <= 0;
}

/// <summary>Run statistics from the stored data (never estimated).</summary>
public sealed record HistorySummary(int AttemptCounter, int Records, int Completed, int Reset, TimeSpan? PersonalBest, TimeSpan? SumOfBest,
    TimeSpan? AverageCompleted, TimeSpan? MedianCompleted, TimeSpan TotalPlaytime, int AttemptsWithoutDates)
{
    public double? CompletionRate => Records == 0 ? null : (double)Completed / Records;
}

/// <summary>Read-only views of a run's attempt and segment history (platform-independent; used by the history window).</summary>
public static class RunHistory
{
    public static List<AttemptInfo> Attempts(Run run) => Attempts(run, [.. run.Segments.Select(s => s.SegmentHistory)]);

    /// <summary>
    /// The attempts with the segments each reached, from <paramref name="histories"/> (one per segment; snapshots when
    /// called off the UI thread). A pass over every history.
    /// </summary>
    public static List<AttemptInfo> Attempts(Run run, IReadOnlyList<HistoryMap> histories, CancellationToken cancel = default)
    {
        var last = new Dictionary<int, int>();
        var count = new Dictionary<int, int>();
        for (int i = 0; i < histories.Count; i++)
        {
            cancel.ThrowIfCancellationRequested();
            foreach (var (id, _) in histories[i])
            {
                last[id] = i;
                count[id] = count.GetValueOrDefault(id) + 1;
            }
        }
        return
        [
            .. run.AttemptHistory.Select(a => new AttemptInfo(a.Index,
                a.Time.RealTime is not null || a.Time.GameTime is not null ? AttemptStatus.Completed : AttemptStatus.Reset,
                a.Time, a.Started, a.Ended, a.PauseTime, last.TryGetValue(a.Index, out int l) ? l : null, count.GetValueOrDefault(a.Index))),
        ];
    }

    /// <summary>
    /// The attempts from the attempt list only (no pass over the segment histories): <see cref="AttemptInfo.LastSegment"/>
    /// is null and <see cref="AttemptInfo.RecordedSegments"/> is -1 (not known yet). For large stored histories, shown
    /// while <see cref="Attempts(Run, IReadOnlyList{HistoryMap}, CancellationToken)"/> runs in the background.
    /// </summary>
    public static List<AttemptInfo> AttemptsWithoutSegments(Run run) =>
    [
        .. run.AttemptHistory.Select(a => new AttemptInfo(a.Index,
            a.Time.RealTime is not null || a.Time.GameTime is not null ? AttemptStatus.Completed : AttemptStatus.Reset,
            a.Time, a.Started, a.Ended, a.PauseTime, null, -1)),
    ];

    /// <summary>The history of one segment (newest attempt first), with skipped and combined entries marked.</summary>
    public static List<SegmentHistoryEntry> Segment(Run run, int index, TimingMethod method)
    {
        var attempts = run.AttemptHistory.GroupBy(a => a.Index).ToDictionary(g => g.Key, g => g.First());
        var list = new List<SegmentHistoryEntry>();
        // In key order with the previous segment merged alongside (one pass over each, not a lookup per entry); only an
        // entry after a skipped split looks further back. Newest first at the end.
        using (var previous = index == 0 ? null : new HistoryCursor(run.Segments[index - 1].SegmentHistory))
            foreach (var (id, time) in run.Segments[index].SegmentHistory)
            {
                int spans = 1;
                if (previous is not null && previous.TryGetValue(id, out var before) && before[method] is null)
                {
                    spans++;
                    for (int k = index - 2; k >= 0 && run.Segments[k].SegmentHistory.TryGetValue(id, out var prev) && prev[method] is null; k--) spans++;
                }
                var kind = time[method] is null ? HistoryEntryKind.Skipped : spans > 1 ? HistoryEntryKind.Combined : HistoryEntryKind.Segment;
                list.Add(new SegmentHistoryEntry(id, time, kind, spans, attempts.TryGetValue(id, out var a) ? a : null));
            }
        list.Reverse();
        return list;
    }

    /// <summary>Cumulative split times of one attempt from its segment history (null after a missing entry), as LiveSplit's history view.</summary>
    public static TimeSpan?[] SplitTimes(Run run, int attemptId, TimingMethod method)
    {
        var result = new TimeSpan?[run.Segments.Count];
        TimeSpan? total = TimeSpan.Zero;
        for (int i = 0; i < run.Segments.Count; i++)
        {
            if (run.Segments[i].SegmentHistory.TryGetValue(attemptId, out var t))
            {
                if (t[method] is null) { result[i] = null; continue; } // skipped: the next time is combined
                total += t[method];
            }
            else total = null;
            result[i] = total;
        }
        return result;
    }

    /// <summary>Statistics of single (not combined) recorded times of one segment: count, best, mean and median.</summary>
    public static (int Count, TimeSpan? Best, TimeSpan? Mean, TimeSpan? Median) SegmentStatistics(Run run, int index, TimingMethod method)
    {
        var times = Segment(run, index, method).Where(e => e.Kind == HistoryEntryKind.Segment && !e.Imported).Select(e => e.Time[method]!.Value).ToList();
        if (times.Count == 0) return (0, null, null, null);
        times.Sort();
        return (times.Count, times[0], TimeSpan.FromTicks((long)times.Average(t => (double)t.Ticks)), Median(times));
    }

    private static TimeSpan Median(List<TimeSpan> sorted) =>
        sorted.Count % 2 == 1 ? sorted[sorted.Count / 2] : TimeSpan.FromTicks((sorted[sorted.Count / 2 - 1].Ticks + sorted[sorted.Count / 2].Ticks) / 2);

    /// <summary>
    /// livesplit-core's total playtime of the recorded attempts: each attempt's duration minus pauses, or (old files
    /// without dates) its final time or the sum of its segments. Also counts the attempts that had no dates.
    /// </summary>
    public static (TimeSpan Total, int WithoutDates) TotalPlaytime(Run run)
    {
        TimeSpan total = TimeSpan.Zero;
        int withoutDates = 0;
        foreach (var a in run.AttemptHistory)
        {
            if (a.Started is { } s && a.Ended is { } e) total += e - s - (a.PauseTime ?? TimeSpan.Zero);
            else if (a.Time.RealTime is { } rt) total += rt - (a.PauseTime ?? TimeSpan.Zero);
            else
            {
                withoutDates++;
                foreach (var seg in run.Segments)
                    if (seg.SegmentHistory.TryGetValue(a.Index, out var t) && t.RealTime is { } r) total += r;
            }
        }
        return (total, withoutDates);
    }

    public static HistorySummary Summary(Run run, TimingMethod method, bool simpleSumOfBest = false)
    {
        var completed = run.AttemptHistory.Where(a => a.Time[method] is not null).Select(a => a.Time[method]!.Value).OrderBy(t => t).ToList();
        int finished = run.AttemptHistory.Count(a => a.Time.RealTime is not null || a.Time.GameTime is not null);
        var (total, withoutDates) = TotalPlaytime(run);
        return new HistorySummary(run.AttemptCount, run.AttemptHistory.Count, finished, run.AttemptHistory.Count - finished,
            run.Segments[^1].PersonalBestSplitTime[method], SumOfSegments.SumOfBest(run, method, simpleSumOfBest, useCurrentRun: false),
            completed.Count == 0 ? null : TimeSpan.FromTicks((long)completed.Average(t => (double)t.Ticks)),
            completed.Count == 0 ? null : Median(completed), total, withoutDates);
    }

    /// <summary>What deleting attempts would affect (for the confirmation): golds and the PB that equal its times are kept.</summary>
    public static (List<int> GoldSegments, bool PersonalBest, int Entries) DeletionImpact(Run run, IReadOnlyCollection<int> attemptIds, TimingMethod method)
    {
        var golds = new List<int>();
        int entries = 0;
        bool pb = false;
        var ids = attemptIds.ToHashSet();
        for (int i = 0; i < run.Segments.Count; i++)
        {
            var s = run.Segments[i];
            foreach (int id in ids)
            {
                if (!s.SegmentHistory.TryGetValue(id, out var t)) continue;
                entries++;
                if (t[method] is { } v && v == s.BestSegmentTime[method] && !golds.Contains(i)) golds.Add(i);
            }
        }
        var final = run.Segments[^1].PersonalBestSplitTime[method];
        foreach (var a in run.AttemptHistory)
            if (ids.Contains(a.Index) && a.Time[method] is { } t && t == final) pb = true;
        return (golds, pb, entries);
    }
}
