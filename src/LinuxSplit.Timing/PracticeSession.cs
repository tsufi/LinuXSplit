namespace LinuxSplit.Timing;

/// <summary>What a practice attempt is compared with.</summary>
public enum PracticeTarget { PersonalBest, BestSegments, Goals, None }

public enum PracticeState { Ready, Running, Paused, Finished }

/// <summary>
/// What to practise: a range of segments and the times to compare with, copied from the splits when practice starts.
/// It holds no reference to the official run, so nothing done in practice can reach the official records. Times are
/// Real Time: practice has no autosplitter and so no load removal.
/// </summary>
public sealed record PracticePlan(
    string Game, string Category, IReadOnlyList<string> Names, int First, int Last, PracticeTarget Target,
    IReadOnlyList<TimeSpan?> TargetTimes, IReadOnlyList<TimeSpan?> Golds)
{
    public int Count => Last - First + 1;

    /// <summary>Copies what practice needs from <paramref name="run"/> (Real Time). Goals: segment index → time.</summary>
    public static PracticePlan From(Run run, int first, int last, PracticeTarget target, IReadOnlyDictionary<int, TimeSpan>? goals = null)
    {
        int n = run.Segments.Count;
        if (n == 0) throw new ArgumentException("the splits have no segments");
        if (first < 0 || last >= n || first > last) throw new ArgumentOutOfRangeException(nameof(first), $"segments {first + 1}–{last + 1} are not in 1–{n}");
        var names = run.Segments.Select(s => s.Name).ToArray();
        var golds = run.Segments.Select(s => s.BestSegmentTime.RealTime).ToArray();
        var pb = new TimeSpan?[n];
        for (int i = 0; i < n; i++)
        {
            var split = run.Segments[i].PersonalBestSplitTime.RealTime;
            var previous = i == 0 ? TimeSpan.Zero : run.Segments[i - 1].PersonalBestSplitTime.RealTime;
            pb[i] = split is { } s && previous is { } p ? s - p : null;
        }
        TimeSpan?[] targets = target switch
        {
            PracticeTarget.PersonalBest => pb,
            PracticeTarget.BestSegments => [.. golds],
            PracticeTarget.Goals => [.. Enumerable.Range(0, n).Select(i => goals is not null && goals.TryGetValue(i, out var g) ? g : (TimeSpan?)null)],
            _ => new TimeSpan?[n],
        };
        return new PracticePlan(run.GameName, run.CategoryName, names, first, last, target, targets, golds);
    }

    /// <summary>The same plan for another range of the same splits.</summary>
    public PracticePlan WithRange(int first, int last)
    {
        if (first < 0 || last >= Names.Count || first > last) throw new ArgumentOutOfRangeException(nameof(first));
        return this with { First = first, Last = last };
    }

    /// <summary>Sum of the target times of the range, or null when one is missing.</summary>
    public TimeSpan? TargetTotal
    {
        get
        {
            var total = TimeSpan.Zero;
            for (int i = First; i <= Last; i++)
            {
                if (TargetTimes[i] is not { } t) return null;
                total += t;
            }
            return total;
        }
    }
}

/// <summary>One finished or abandoned practice attempt, as stored in the practice history.</summary>
public sealed record PracticeAttempt(
    DateTimeOffset Started, DateTimeOffset Ended, int First, int Last, string[] Names, long?[] SegmentTicks,
    bool Completed, long? TotalTicks, long PauseTicks, string Target, long ElapsedTicks)
{
    /// <summary>Segment k's time, or null when it was not reached, was skipped, or contains a skipped segment.</summary>
    public TimeSpan? SegmentTime(int k) =>
        k < SegmentTicks.Length && SegmentTicks[k] is { } t && (k == 0 || SegmentTicks[k - 1] is not null) ? TimeSpan.FromTicks(t) : null;

    public TimeSpan? Total => TotalTicks is { } t ? TimeSpan.FromTicks(t) : null;
}

/// <summary>A row of the practice display.</summary>
public readonly record struct PracticeRow(int Index, string Name, TimeSpan? Segment, TimeSpan? Split, TimeSpan? Target, TimeSpan? Delta, bool Gold, bool Skipped, bool Current);

/// <summary>
/// A practice attempt over a range of segments, timed with the same clock as the timer but kept entirely apart from
/// it: it never touches a <see cref="Run"/>, the attempt counter, the history or the comparisons. Results are given to
/// <see cref="AttemptEnded"/> for the separate practice history. Thread-safe.
/// </summary>
public sealed class PracticeSession(ITimerClock clock, PracticePlan plan)
{
    private readonly object _lock = new();
    private readonly List<TimeSpan?> _splits = []; // time at each split since the start; null: skipped
    private TimeSpan _start, _paused;
    private TimeSpan? _pausedAt;
    private DateTimeOffset _startedWall;

    public PracticePlan Plan { get { lock (_lock) return plan; } }
    public PracticeState State { get; private set; } = PracticeState.Ready;

    /// <summary>Raised after an attempt ends (finished or reset after it started), outside the lock.</summary>
    public event Action<PracticeAttempt>? AttemptEnded;

    /// <summary>Raised after every change of state.</summary>
    public event Action? Changed;

    /// <summary>The segment being run (absolute index), or -1 when not running.</summary>
    public int Current
    {
        get { lock (_lock) return State is PracticeState.Running or PracticeState.Paused ? plan.First + _splits.Count : -1; }
    }

    /// <summary>Time of the attempt so far, without pauses.</summary>
    public TimeSpan Elapsed
    {
        get { lock (_lock) return ElapsedLocked(clock.Now); }
    }

    private TimeSpan ElapsedLocked(TimeSpan now) => State switch
    {
        PracticeState.Ready => TimeSpan.Zero,
        PracticeState.Finished => _splits[^1] ?? TimeSpan.Zero,
        PracticeState.Paused => _pausedAt!.Value - _start - _paused,
        _ => now - _start - _paused,
    };

    public bool Start()
    {
        lock (_lock)
        {
            if (State is PracticeState.Running or PracticeState.Paused) return false;
            _splits.Clear();
            _start = clock.Now;
            _startedWall = clock.WallClock;
            _paused = TimeSpan.Zero;
            _pausedAt = null;
            State = PracticeState.Running;
        }
        Changed?.Invoke();
        return true;
    }

    /// <summary>Starts when ready or finished; otherwise splits. The last split of the range finishes the attempt.</summary>
    public bool Split()
    {
        PracticeAttempt? ended = null;
        bool start = false;
        lock (_lock)
        {
            if (State is PracticeState.Ready or PracticeState.Finished) start = true;
            else if (State != PracticeState.Running) return false;
            else
            {
                _splits.Add(ElapsedLocked(clock.Now));
                if (_splits.Count == plan.Count)
                {
                    State = PracticeState.Finished;
                    ended = Record(completed: true);
                }
            }
        }
        if (start) return Start();
        if (ended is not null) AttemptEnded?.Invoke(ended);
        Changed?.Invoke();
        return true;
    }

    /// <summary>Skips the current segment (not the last one of the range): its time goes into the next one.</summary>
    public bool Skip()
    {
        lock (_lock)
        {
            if (State != PracticeState.Running || _splits.Count >= plan.Count - 1) return false;
            _splits.Add(null);
        }
        Changed?.Invoke();
        return true;
    }

    /// <summary>Undoes the last split of a running attempt. A finished attempt is already recorded and stays finished.</summary>
    public bool Undo()
    {
        lock (_lock)
        {
            if (State is not (PracticeState.Running or PracticeState.Paused) || _splits.Count == 0) return false;
            _splits.RemoveAt(_splits.Count - 1);
        }
        Changed?.Invoke();
        return true;
    }

    public bool TogglePause()
    {
        lock (_lock)
        {
            var now = clock.Now;
            if (State == PracticeState.Running) { _pausedAt = now; State = PracticeState.Paused; }
            else if (State == PracticeState.Paused) { _paused += now - _pausedAt!.Value; _pausedAt = null; State = PracticeState.Running; }
            else return false;
        }
        Changed?.Invoke();
        return true;
    }

    /// <summary>Ends a running attempt (recorded as not finished) or clears a finished one.</summary>
    public bool Reset()
    {
        PracticeAttempt? ended = null;
        lock (_lock)
        {
            if (State == PracticeState.Ready) return false;
            if (State is PracticeState.Running or PracticeState.Paused) ended = Record(completed: false);
            _splits.Clear();
            State = PracticeState.Ready;
        }
        if (ended is not null) AttemptEnded?.Invoke(ended);
        Changed?.Invoke();
        return true;
    }

    /// <summary>Reset, then start again at once.</summary>
    public void Restart()
    {
        Reset();
        Start();
    }

    /// <summary>Practise another range of the same splits (not during an attempt).</summary>
    public bool SetRange(int first, int last)
    {
        lock (_lock)
        {
            if (State is PracticeState.Running or PracticeState.Paused) return false;
            plan = plan.WithRange(first, last);
            _splits.Clear();
            State = PracticeState.Ready;
        }
        Changed?.Invoke();
        return true;
    }

    /// <summary>Moves the range by its own length (next or previous section), within the splits.</summary>
    public bool MoveSection(int direction)
    {
        int first, last;
        lock (_lock)
        {
            int length = plan.Count;
            first = direction > 0 ? plan.Last + 1 : plan.First - length;
            if (first < 0) first = 0;
            last = Math.Min(first + length - 1, plan.Names.Count - 1);
            if (first > last || first == plan.First) return false;
        }
        return SetRange(first, last);
    }

    /// <summary>The rows to show: every segment of the range with its time, target and difference.</summary>
    public IReadOnlyList<PracticeRow> Rows()
    {
        lock (_lock)
        {
            var rows = new List<PracticeRow>(plan.Count);
            TimeSpan previous = TimeSpan.Zero;
            TimeSpan? targetSum = TimeSpan.Zero;
            bool combined = false; // a skip before this segment: its time contains the skipped ones
            int current = State is PracticeState.Running or PracticeState.Paused ? _splits.Count : -1;
            for (int k = 0; k < plan.Count; k++)
            {
                int i = plan.First + k;
                var target = plan.TargetTimes[i];
                targetSum = targetSum is { } ts && target is { } tt ? ts + tt : null;
                TimeSpan? split = k < _splits.Count ? _splits[k] : null;
                bool skipped = k < _splits.Count && split is null;
                TimeSpan? segment = split is { } sp ? sp - previous : null;
                TimeSpan? delta = split is { } sp2 && targetSum is { } sum ? sp2 - sum : null;
                bool gold = segment is { } seg && !combined && plan.Golds[i] is { } g && seg < g;
                rows.Add(new PracticeRow(i, plan.Names[i], segment, split, target, delta, gold, skipped, k == current));
                if (split is { } done) { previous = done; combined = false; }
                else if (skipped) combined = true;
            }
            return rows;
        }
    }

    private PracticeAttempt Record(bool completed)
    {
        var ticks = new long?[plan.Count];
        TimeSpan previous = TimeSpan.Zero;
        for (int k = 0; k < _splits.Count; k++)
        {
            if (_splits[k] is not { } s) continue;
            ticks[k] = (s - previous).Ticks;
            previous = s;
        }
        var pauses = _paused + (_pausedAt is { } at ? clock.Now - at : TimeSpan.Zero);
        long? total = completed ? _splits[^1]!.Value.Ticks : null;
        return new PracticeAttempt(_startedWall, clock.WallClock, plan.First, plan.Last,
            [.. plan.Names.Skip(plan.First).Take(plan.Count)], ticks, completed, total, pauses.Ticks, plan.Target.ToString(),
            ElapsedLocked(clock.Now).Ticks);
    }
}
