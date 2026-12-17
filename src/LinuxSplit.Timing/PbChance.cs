namespace LinuxSplit.Timing;

// PB Chance, ported from livesplit-core's analysis::pb_chance (MIT, Copyright (c) 2017 Christopher Serr, Sergey
// Papushin, Cris Hall-Ramos; THIRD_PARTY_NOTICES.md). The chance is the percentile at which the Personal Best lies on
// the skill curve of the remaining segments' recorded history (recent attempts weigh more): no simulation, no other
// assumptions. During an attempt the remaining segments start after the last split (or, while time is being lost on
// the current segment, after the current one, from the current time).
public sealed partial class TimerEngine
{
    // Segment curves of the current run data and method, by (segment, skip check): a split only adds one new curve.
    private (long Version, TimingMethod Method, Dictionary<(int, bool), List<(double W, TimeSpan T)>?> Segments)? _pbChanceCurves;

    /// <summary>
    /// livesplit-core's <c>pb_chance::for_timer</c> (0–1), and whether it changes while time passes (a live delta).
    /// </summary>
    private (double Chance, bool Live) PbChanceLocked(TimePair time, TimingMethod method)
    {
        var segments = Run.Segments;
        bool live = Phase is RunPhase.Running or RunPhase.Paused && LiveSegmentDeltaShown(time, method);
        int start;
        TimeSpan current;
        if (live) (start, current) = (CurrentSplitIndex + 1, time[method] ?? TimeSpan.Zero);
        else
        {
            int last = -1;
            for (int i = segments.Count - 1; i >= 0; i--)
                if (segments[i].SplitTime[method] is not null) { last = i; break; }
            (start, current) = last >= 0 ? (last + 1, segments[last].SplitTime[method]!.Value) : (0, TimeSpan.Zero);
        }
        double chance;
        if (start >= segments.Count)
        {
            var pb = segments[^1].PersonalBestSplitTime[method];
            chance = pb is null || current < pb ? 1 : 0;
        }
        else chance = PbChanceFrom(start, method, current);
        // livesplit-core's updates_frequently: running, and for game time only while game time runs.
        bool running = Phase == RunPhase.Running && (method == TimingMethod.RealTime || (_gameTimeInitialized && !_gameTimePaused));
        return (chance, live && running);
    }

    /// <summary>livesplit-core's <c>pb_chance::calculate</c> over the segments from <paramref name="start"/>.</summary>
    private double PbChanceFrom(int start, TimingMethod method, TimeSpan offset)
    {
        var segments = Run.Segments;
        if (segments[^1].PersonalBestSplitTime[method] is null) return 1; // no PB: always a 100 % chance
        if (_pbChanceCurves is not { } cache || cache.Version != _runDataVersion || cache.Method != method)
        {
            cache = (_runDataVersion, method, []);
            _pbChanceCurves = cache;
        }
        var curve = new List<List<(double W, TimeSpan T)>>();
        for (int i = start; i < segments.Count; i++)
        {
            var key = (i, i > start);
            if (!cache.Segments.TryGetValue(key, out var list))
                cache.Segments[key] = list = GoalComparison.SegmentCurve(Run, method, i, i > start);
            if (list is null) break;
            curve.Add(list);
        }
        // The goal is the last PB split time among the segments that have history (livesplit-core's determine_percentile).
        int length = 0;
        TimeSpan goal = TimeSpan.Zero;
        for (int i = start + curve.Count - 1; i >= start; i--)
            if (segments[i].PersonalBestSplitTime[method] is { } pb) { length = i - start + 1; goal = pb; break; }
        return GoalComparison.FindPercentile(curve.GetRange(0, length), goal, offset);
    }

    /// <summary>livesplit-core's <c>check_live_delta</c> without split deltas, against the Personal Best: time is being lost on the current segment.</summary>
    private bool LiveSegmentDeltaShown(TimePair time, TimingMethod method)
    {
        int index = CurrentSplitIndex;
        if (index < 0 || index >= Run.Segments.Count || time[method] is not { } now) return false;
        TimeSpan? last = null;
        for (int x = index - 1; x >= 0; x--)
            if (Run.Segments[x].SplitTime[method] is { } s) { last = s; break; }
        TimeSpan segment = now - (last ?? TimeSpan.Zero);
        var best = Run.Segments[index].BestSegmentTime[method];
        var bestCumulative = ComparisonTimesLocked(ComparisonNames.BestSegments, method);
        TimeSpan? bestDelta = LiveSegmentDelta(now, index, method, i => bestCumulative?[i]);
        TimeSpan? pbDelta = LiveSegmentDelta(now, index, method, i => Run.Segments[i].PersonalBestSplitTime[method]);
        return (best is { } b && segment > b && bestDelta > TimeSpan.Zero) || pbDelta > TimeSpan.Zero;
    }

    /// <summary>LiveSplit's GetLiveSegmentDelta: time lost on the current segment against a comparison.</summary>
    private TimeSpan? LiveSegmentDelta(TimeSpan now, int index, TimingMethod method, Func<int, TimeSpan?> comparison)
    {
        for (int x = index - 1; x >= 0; x--)
        {
            if (Run.Segments[x].SplitTime[method] is not { } split) continue;
            if (comparison(x) is { } cmp) return now - comparison(index) - (split - cmp);
        }
        return now - comparison(index);
    }
}
