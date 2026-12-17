namespace LinuxSplit.Timing;

public enum RunPhase { NotRunning, Running, Paused, Ended }

public enum TimingMethod { RealTime, GameTime }

/// <summary>A real-time and a game-time value; either may be missing.</summary>
public readonly record struct TimePair(TimeSpan? RealTime, TimeSpan? GameTime)
{
    public static readonly TimePair Empty = default;
    public TimeSpan? this[TimingMethod method] => method == TimingMethod.RealTime ? RealTime : GameTime;
    public static TimePair operator +(TimePair a, TimePair b) => new(a.RealTime + b.RealTime, a.GameTime + b.GameTime);
    public static TimePair operator -(TimePair a, TimePair b) => new(a.RealTime - b.RealTime, a.GameTime - b.GameTime);
}

public sealed class Segment(string name)
{
    /// <summary>For deserialisation (lets JSON populate the history collection).</summary>
    [System.Text.Json.Serialization.JsonConstructor]
    public Segment() : this("") { }

    public string Name { get; set; } = name;
    /// <summary>Split time in the current attempt (cumulative), or empty.</summary>
    public TimePair SplitTime { get; internal set; }
    public TimePair PersonalBestSplitTime { get; set; }
    /// <summary>Best segment time ever ("gold").</summary>
    public TimePair BestSegmentTime { get; set; }
    private HistoryMap _history = new();

    /// <summary>Segment times by attempt index (in memory for .lss files; read from the database for library runs).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public HistoryMap SegmentHistory => _history;

    /// <summary>Replaces the history collection (editors share unchanged histories between undo steps and copy on write).</summary>
    public void ReplaceHistory(HistoryMap history) => _history = history;

    /// <summary>The history in the legacy run.json format (that file is only read for migration; small by nature).</summary>
    [System.Text.Json.Serialization.JsonInclude, System.Text.Json.Serialization.JsonPropertyName("SegmentHistory")]
    [System.Text.Json.Serialization.JsonObjectCreationHandling(System.Text.Json.Serialization.JsonObjectCreationHandling.Replace)]
    private SortedDictionary<int, TimePair> HistoryJson
    {
        get => new(_history.ToDictionary());
        set => _history = new HistoryMap(value);
    }

    /// <summary>Icon as stored in the splits file (opaque; preserved, not interpreted).</summary>
    public string? Icon { get; set; }
    /// <summary>Custom comparison split times by comparison name (besides Personal Best).</summary>
    public Dictionary<string, TimePair> Comparisons { get; } = [];

    /// <summary>A deep copy without the current attempt's split time (<paramref name="shareHistory"/>: the history collection is shared, not copied).</summary>
    public Segment Clone(bool shareHistory = false)
    {
        var copy = CloneWithoutHistory();
        copy._history = shareHistory ? _history : _history.Copy();
        return copy;
    }

    /// <summary>The same with an empty history (see <see cref="TimerEngine.CopyRunForSaving"/>).</summary>
    internal Segment CloneWithoutHistory()
    {
        var copy = new Segment(Name) { PersonalBestSplitTime = PersonalBestSplitTime, BestSegmentTime = BestSegmentTime, Icon = Icon };
        foreach (var (k, v) in Comparisons) copy.Comparisons[k] = v;
        return copy;
    }
}

/// <summary>
/// A run copied for writing it out: <see cref="Run"/> with empty segment histories, and each segment's history
/// (<see cref="Histories"/>[segment index]) as a read-only copy: for in-memory histories an array in attempt order
/// (arrays of plain values are cheap for the garbage collector, unlike millions of dictionary nodes); for library runs
/// a view of the database with the session's changes (<see cref="HistoryMap.Snapshot"/>), not a copy of the history.
/// </summary>
public sealed record RunCopy(Run Run, IReadOnlyList<HistoryMap> Histories)
{
    /// <summary>
    /// Whether the run was in the state LiveSplit's upkeep (FixSplits) leaves it, as the timer knows it (null: unknown).
    /// Stored with library saves so the first reset after opening only checks what it changes.
    /// </summary>
    public bool? Maintained { get; init; }
    /// <summary>The timer's generated comparisons for exactly this state, encoded (<see cref="TimerEngine.ComparisonCache"/>), or null.</summary>
    public IReadOnlyDictionary<string, long[]>? Comparisons { get; init; }
    /// <summary>The run this is a copy of (a save checks that it still writes the splits it was asked to save).</summary>
    public Run? Source { get; init; }
}

/// <summary>One finished or reset attempt (LiveSplit's attempt history entry).</summary>
public sealed record Attempt(int Index, TimePair Time, DateTimeOffset? Started, DateTimeOffset? Ended, TimeSpan? PauseTime,
    bool StartedSynced = true, bool EndedSynced = true);

public sealed class Run
{
    public string GameName { get; set; } = "";
    public string CategoryName { get; set; } = "";
    /// <summary>Start offset (negative = countdown).</summary>
    public TimeSpan Offset { get; set; }
    public int AttemptCount { get; set; }
    public List<Segment> Segments { get; } = [];
    public List<Attempt> AttemptHistory { get; } = [];

    // Splits-file data the timer does not use; kept so files round-trip without loss.
    public string? GameIcon { get; set; }
    public string LayoutPath { get; set; } = "";
    /// <summary>Raw XML of LiveSplit's Metadata element (platform, region, variables).</summary>
    public string? MetadataXml { get; set; }
    /// <summary>Raw XML of LiveSplit's AutoSplitterSettings element.</summary>
    public string? AutoSplitterSettingsXml { get; set; }
    /// <summary>Unrecognised top-level elements (raw XML), written back unchanged.</summary>
    public List<string> UnknownXml { get; } = [];
    /// <summary>Custom comparison names in first-seen order.</summary>
    public List<string> CustomComparisons { get; } = [];

    /// <summary>A deep copy (segments, histories, comparisons, attempts and preserved file data); the current attempt's split times are not copied.</summary>
    public Run Clone(bool shareHistory = false)
    {
        var copy = CloneWithoutSegments();
        foreach (var s in Segments) copy.Segments.Add(s.Clone(shareHistory));
        return copy;
    }

    /// <summary>A copy of everything but the segments (see <see cref="TimerEngine.CopyRunForSaving"/>).</summary>
    internal Run CloneWithoutSegments()
    {
        var copy = new Run
        {
            GameName = GameName, CategoryName = CategoryName, Offset = Offset, AttemptCount = AttemptCount, GameIcon = GameIcon,
            LayoutPath = LayoutPath, MetadataXml = MetadataXml, AutoSplitterSettingsXml = AutoSplitterSettingsXml,
        };
        copy.AttemptHistory.AddRange(AttemptHistory);
        copy.UnknownXml.AddRange(UnknownXml);
        copy.CustomComparisons.AddRange(CustomComparisons);
        return copy;
    }

    public static Run Create(string game, string category, params string[] segmentNames)
    {
        var run = new Run { GameName = game, CategoryName = category };
        foreach (string name in segmentNames) run.Segments.Add(new Segment(name));
        return run;
    }
}

/// <summary>Monotonic time source (ticks of <see cref="TimeSpan"/>), injectable for tests.</summary>
public interface ITimerClock
{
    TimeSpan Now { get; }
    DateTimeOffset WallClock { get; }
}

public sealed class SystemTimerClock : ITimerClock
{
    public static readonly SystemTimerClock Instance = new();
    public TimeSpan Now => System.Diagnostics.Stopwatch.GetElapsedTime(0);
    public DateTimeOffset WallClock => DateTimeOffset.UtcNow;
}

public sealed class ManualTimerClock : ITimerClock
{
    public TimeSpan Now { get; set; } = TimeSpan.FromSeconds(1000);
    public DateTimeOffset WallClock { get; set; } = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
    public void Advance(TimeSpan by)
    {
        Now += by;
        WallClock += by;
    }
}
