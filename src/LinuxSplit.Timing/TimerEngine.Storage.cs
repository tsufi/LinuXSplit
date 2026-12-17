namespace LinuxSplit.Timing;

/// <summary>
/// What the timer shares with a storage backend that keeps history on disk (the experimental library, Stage DB-J):
/// whether the run is in LiveSplit's upkeep state, and the generated comparisons it calculated, so opening the run
/// again needs neither a check of the whole history nor a recalculation. Plain values; the results are the same
/// ones the timer would calculate (they are only reused for exactly the same stored data).
/// </summary>
public sealed partial class TimerEngine
{
    /// <summary>
    /// Replaces the run (open splits; timer stopped). <paramref name="maintained"/>: the run is known to be in the state
    /// FixSplits leaves it, so the first reset only checks what it changes. <paramref name="cache"/>: comparisons saved
    /// for exactly this run data (<see cref="ComparisonCache"/>).
    /// </summary>
    public void ReplaceRun(Run run, bool maintained, IReadOnlyDictionary<string, long[]>? cache)
    {
        ReplaceRun(run);
        AdoptStoredState(run, maintained, cache);
    }

    /// <summary>
    /// The same for a run the timer was created with (startup): applied only while <paramref name="run"/> is still the
    /// timer's run, unchanged since then.
    /// </summary>
    public void AdoptStoredState(Run run, bool maintained, IReadOnlyDictionary<string, long[]>? cache)
    {
        lock (_lock)
        {
            if (!ReferenceEquals(Run, run) || Phase != RunPhase.NotRunning) return;
            if (maintained) _fixedState = (Run, _runDataVersion);
            if (cache is not null) SeedCacheLocked(cache);
        }
    }

    /// <summary>True when the current run data is in the state FixSplits leaves it (as far as the timer knows).</summary>
    public bool RunMaintained
    {
        get { lock (_lock) return RunMaintainedLocked; }
    }

    private bool RunMaintainedLocked => ReferenceEquals(_fixedState.Run, Run) && _fixedState.Version == _runDataVersion;

    /// <summary>The generated comparisons and Sum of Best branches calculated for the current run data, encoded.</summary>
    public IReadOnlyDictionary<string, long[]> ComparisonCache
    {
        get { lock (_lock) return CacheLocked(); }
    }

    private Dictionary<string, long[]> CacheLocked()
    {
        var result = new Dictionary<string, long[]>(StringComparer.Ordinal);
        if (_cacheVersion == _runDataVersion)
            foreach (var ((name, method), times) in _comparisonCache)
                result[$"C|{(_simpleSumOfBest ? 1 : 0)}|{(int)method}|{name}"] = Encode(times);
        if (_bestBranchesFor.Version == _runDataVersion && ReferenceEquals(_bestBranchesFor.Run, Run))
            for (int m = 0; m < _bestBranches.Length; m++)
                if (_bestBranches[m] is { } b) result[$"B|{m}"] = b.Encode();
        return result;
    }

    private void SeedCacheLocked(IReadOnlyDictionary<string, long[]> cache)
    {
        int n = Run.Segments.Count;
        _comparisonCache.Clear();
        _cacheVersion = _runDataVersion;
        Array.Clear(_bestBranches);
        _bestBranchesFor = (_runDataVersion, Run);
        string simple = _simpleSumOfBest ? "1" : "0";
        foreach (var (key, data) in cache)
        {
            var parts = key.Split('|', 4);
            if (parts is ["C", var s, var m, var name] && s == simple && int.TryParse(m, out int method) && method is 0 or 1 && data.Length == n)
                _comparisonCache[(name, (TimingMethod)method)] = Decode(data);
            else if (parts is ["B", var bm] && int.TryParse(bm, out int bmethod) && bmethod is 0 or 1 && SumOfSegments.Branches.Decode(data, n) is { } branches)
                _bestBranches[bmethod] = branches;
        }
    }

    private static long[] Encode(TimeSpan?[] times)
    {
        var data = new long[times.Length];
        for (int i = 0; i < times.Length; i++) data[i] = times[i]?.Ticks ?? long.MinValue;
        return data;
    }

    private static TimeSpan?[] Decode(long[] data)
    {
        var times = new TimeSpan?[data.Length];
        for (int i = 0; i < data.Length; i++) times[i] = data[i] == long.MinValue ? null : TimeSpan.FromTicks(data[i]);
        return times;
    }
}
