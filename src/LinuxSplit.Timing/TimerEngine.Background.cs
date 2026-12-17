namespace LinuxSplit.Timing;

/// <summary>
/// Generated comparisons for splits whose history stays in the library (Stage DB-J.4). Calculating them reads the whole
/// stored history, which takes long enough on large histories to stall the display after every reset. For such runs
/// the display does not calculate: it starts one calculation in the background on a copy of the run (stored histories
/// are copied as views, without reading them) and shows no comparison values until it is done
/// (<see cref="TimerDisplayState.ComparisonsCalculating"/>) — never values of older run data. The results are the same
/// calculation the timer does itself (the same code), and they are used only if the run data, the run and the Sum of
/// Best setting are still the ones they were calculated for. Splits in .lss files (in memory) are calculated as before.
/// Command timestamps are never affected: they are taken before the timer's lock.
/// </summary>
public sealed partial class TimerEngine
{
    private bool _backgroundRunning;
    private long _backgroundFailed = -1;

    /// <summary>Raised (on a worker thread) when a background calculation finished and displays should redraw.</summary>
    public event Action? CalculationsReady;

    /// <summary>Why the last background calculation failed (diagnostics), or null.</summary>
    public string? LastCalculationError { get; private set; }

    /// <summary>True while generated comparisons for the current run data are being calculated in the background.</summary>
    public bool ComparisonsCalculating
    {
        get { lock (_lock) return _backgroundRunning; }
    }

    private bool StoredRunLocked()
    {
        foreach (var s in Run.Segments) if (s.SegmentHistory.IsStoredView) return true;
        return false;
    }

    /// <summary>
    /// A generated comparison for displays: cached, or calculated here for runs held in memory; for library runs,
    /// null with <paramref name="pending"/> set while the background calculation runs.
    /// </summary>
    private TimeSpan?[]? DisplayComparisonLocked(string comparison, TimingMethod method, ref bool pending)
    {
        if (comparison == PersonalBestComparison || !ComparisonNames.Generated.Contains(comparison)) return ComparisonTimesLocked(comparison, method);
        if (_cacheVersion == _runDataVersion && _comparisonCache.TryGetValue((comparison, method), out var cached)) return cached;
        if (_backgroundFailed == _runDataVersion || !StoredRunLocked()) return ComparisonTimesLocked(comparison, method);
        StartBackgroundLocked();
        pending = true;
        return null;
    }

    /// <summary>The Sum of Best for displays: as <see cref="SumOfBestLocked"/>, but for library runs only once the history's branches are known.</summary>
    private TimeSpan? DisplaySumOfBestLocked(TimingMethod method, ref bool pending)
    {
        bool branchesKnown = _simpleSumOfBest
            || (_bestBranchesFor.Version == _runDataVersion && ReferenceEquals(_bestBranchesFor.Run, Run) && _bestBranches[(int)method] is not null);
        if (branchesKnown || _backgroundFailed == _runDataVersion || !StoredRunLocked()) return SumOfBestLocked(method);
        StartBackgroundLocked();
        pending = true;
        return null;
    }

    private void StartBackgroundLocked()
    {
        if (_backgroundRunning) return; // the running calculation starts the next one if the data changed meanwhile
        _backgroundRunning = true;
        long version = _runDataVersion;
        var run = Run;
        bool simple = _simpleSumOfBest;
        var method = TimingMethod;
        var copy = Run.Clone(); // stored histories: views with their own copy of this session's changes (no reading)
        Task.Run(() => Calculate(copy, run, version, simple, method));
    }

    /// <summary>
    /// Stored histories up to this many entries in total are read once into memory for one background calculation
    /// (about 40 bytes per entry, so at most about 60 MB, released when the calculation ends).
    /// </summary>
    public const long MaterializeLimit = 1_500_000;

    /// <summary>
    /// The calculation below makes about fourteen passes over every segment history (each generated comparison in both
    /// timing methods, the Sum of Best branches, the PB chance curves). For a stored history each pass reads the
    /// database again. Up to <see cref="MaterializeLimit"/> entries, the copy's histories are read once instead, into
    /// read-only in-memory maps with exactly the entries the stored views show (this session's changes included), so
    /// every generator sees the same entries in the same order and computes the same values. Larger histories are
    /// streamed as before (bounded memory, slower).
    /// </summary>
    internal static bool Materialize(Run copy)
    {
        long total = 0;
        foreach (var s in copy.Segments) if (s.SegmentHistory.IsStoredView) total += s.SegmentHistory.Count;
        if (total == 0 || total > MaterializeLimit) return false;
        foreach (var s in copy.Segments)
            if (s.SegmentHistory.IsStoredView) s.ReplaceHistory(HistoryMap.Frozen([.. s.SegmentHistory]));
        return true;
    }

    private void Calculate(Run copy, Run run, long version, bool simple, TimingMethod displayMethod)
    {
        var times = new Dictionary<(string, TimingMethod), TimeSpan?[]>();
        var branches = new SumOfSegments.Branches?[2];
        Dictionary<(int, bool), List<(double W, TimeSpan T)>?>? curves = null;
        bool failed = false;
        try
        {
            Materialize(copy);
            foreach (var method in new[] { TimingMethod.RealTime, TimingMethod.GameTime })
            {
                if (!simple) branches[(int)method] = SumOfSegments.BestBranches(copy, method);
                foreach (string name in ComparisonNames.Generated)
                    if (ComparisonGenerator.Generate(copy, name, method, simple, name == ComparisonNames.BestSegments && !simple ? branches[(int)method] : null) is { } t)
                        times[(name, method)] = t;
            }
            if (copy.Segments[^1].PersonalBestSplitTime[displayMethod] is not null)
            {
                curves = [];
                // The keys PB chance asks for: (start, false) for any start, (i, true) for the segments after it.
                for (int i = 0; i < copy.Segments.Count; i++)
                {
                    curves[(i, false)] = GoalComparison.SegmentCurve(copy, displayMethod, i, false);
                    if (i > 0) curves[(i, true)] = GoalComparison.SegmentCurve(copy, displayMethod, i, true);
                }
            }
        }
        catch (Exception ex) { failed = true; LastCalculationError = ex.GetType().Name + ": " + ex.Message; } // e.g. the library became unreadable: the display then calculates as before
        lock (_lock)
        {
            _backgroundRunning = false;
            bool current = _runDataVersion == version && ReferenceEquals(Run, run) && _simpleSumOfBest == simple;
            if (current && failed) _backgroundFailed = version;
            else if (current)
            {
                if (_cacheVersion != _runDataVersion)
                {
                    _comparisonCache.Clear();
                    _cacheVersion = _runDataVersion;
                }
                foreach (var (key, value) in times) _comparisonCache.TryAdd(key, value);
                if (!simple)
                {
                    if (_bestBranchesFor.Version != _runDataVersion || !ReferenceEquals(_bestBranchesFor.Run, Run))
                    {
                        Array.Clear(_bestBranches);
                        _bestBranchesFor = (_runDataVersion, Run);
                    }
                    for (int m = 0; m < 2; m++) _bestBranches[m] ??= branches[m];
                }
                if (curves is not null && (_pbChanceCurves is not { } known || known.Version != _runDataVersion || known.Method != displayMethod))
                    _pbChanceCurves = (_runDataVersion, displayMethod, curves);
            }
            else if (StoredRunLocked())
                StartBackgroundLocked(); // the data changed during the calculation: calculate for the current data
            _stateVersion++;
        }
        CalculationsReady?.Invoke();
    }
}
