using System.Text.Json;
using System.Text.Json.Serialization;

namespace LinuxSplit.Timing;

/// <summary>
/// Versioned, serialisable display state: the one contract consumed by every display (native layouts, web layouts,
/// OBS overlays, remote displays). All times are milliseconds (double) or null.
/// <para>Clients do not need a frame stream: between snapshots they extrapolate from <see cref="Basis"/>:
/// <c>real = Basis.RealMs + (clientNow - offset - Basis.MonotonicMs)</c> while <c>RealRunning</c>, and likewise for
/// game time. The offset is estimated from <c>WallClockUnixMs</c> (or round-trip timing) and corrected by every new
/// snapshot. A new snapshot is published after every state change (<see cref="StateVersion"/>).</para>
/// Breaking changes increment <see cref="CurrentSchemaVersion"/>; added fields do not.
/// </summary>
public sealed record TimerDisplayState(
    int SchemaVersion,
    long StateVersion,
    string Phase,
    string TimingMethod,
    string Comparison,
    RunDisplay Run,
    int CurrentSplitIndex,
    IReadOnlyList<SegmentDisplay> Segments,
    TimingBasis Basis,
    double? SumOfBestMs,
    IReadOnlyList<EventDisplay> RecentEvents)
{
    public const int CurrentSchemaVersion = 1;

    /// <summary>Current custom variable values: the run's permanent ones and those set by an autosplitter (null = none).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public IReadOnlyDictionary<string, string>? CustomVariables { get; init; }

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        WriteIndented = false,
    };

    /// <summary>
    /// Chance to beat the Personal Best (0–1; livesplit-core's PB Chance: where the PB lies on the skill curve of the
    /// remaining segments' history). <see cref="PbChanceLive"/>: it changes as time passes (time is being lost).
    /// Calculated on first read (only layouts with a PB Chance component pay for it), at the snapshot's time.
    /// </summary>
    [JsonIgnore]
    public double PbChance => PbChanceSource?.Value.Chance ?? 1;
    [JsonIgnore]
    public bool PbChanceLive => PbChanceSource?.Value.Live ?? false;
    internal Lazy<(double Chance, bool Live)>? PbChanceSource { get; init; }

    /// <summary>Names of all selectable comparisons (menu order).</summary>
    public IReadOnlyList<string> Comparisons { get; init; } = [];

    /// <summary>
    /// Generated comparisons (and the Sum of Best) of library splits are being calculated in the background; until then
    /// they are shown as missing, never as values of older data.
    /// </summary>
    public bool ComparisonsCalculating { get; init; }

    /// <summary>
    /// Any comparison's cumulative time for the snapshot's timing method (layout components that name a comparison).
    /// In-process only; not serialised, so web displays receive just the selected comparison.
    /// </summary>
    [JsonIgnore]
    public ComparisonLookup? ComparisonLookup { get; init; }

    public string ToJson() => JsonSerializer.Serialize(this, Options);
    public static TimerDisplayState? FromJson(string json) => JsonSerializer.Deserialize<TimerDisplayState>(json, Options);
}

/// <summary>
/// The run. <c>FinishedRuns</c> counts finished attempts in the history (LiveSplit adds the current one while Ended).
/// <c>Platform</c>, <c>Region</c> and <c>Variables</c> ("name=value") come from the splits file's metadata.
/// <c>PlaytimeMs</c> is the total playtime of the recorded attempts plus an ended current attempt; while the timer runs,
/// displays add the current attempt themselves (real time minus the start offset, which already excludes pauses).
/// </summary>
public sealed record RunDisplay(string Game, string Category, int AttemptCount, double? OffsetMs,
    int FinishedRuns = 0, string Platform = "", string Region = "", IReadOnlyList<string>? Variables = null, double PlaytimeMs = 0);

/// <summary>Platform, region and variables from LiveSplit's Metadata XML (parsed once per distinct text).</summary>
public static class RunMetadata
{
    private static string? _lastCustomXml;
    private static IReadOnlyDictionary<string, string> _lastCustom = new Dictionary<string, string>();

    /// <summary>The run's permanent custom variables (LiveSplit's Metadata/CustomVariables), cached per XML string.</summary>
    public static IReadOnlyDictionary<string, string> CustomVariables(string? xml)
    {
        if (string.IsNullOrWhiteSpace(xml) || !xml.Contains("CustomVariables", StringComparison.Ordinal)) return new Dictionary<string, string>();
        lock (typeof(RunMetadata))
        {
            if (ReferenceEquals(xml, _lastCustomXml) || xml == _lastCustomXml) return _lastCustom;
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            try
            {
                var settings = new System.Xml.XmlReaderSettings { DtdProcessing = System.Xml.DtdProcessing.Prohibit, XmlResolver = null };
                using var reader = System.Xml.XmlReader.Create(new StringReader(xml), settings);
                foreach (var v in System.Xml.Linq.XElement.Load(reader).Element("CustomVariables")?.Elements("Variable") ?? [])
                    if (((string?)v.Attribute("name"))?.Trim() is { Length: > 0 } name) result[name] = v.Value;
            }
            catch (System.Xml.XmlException) { }
            _lastCustomXml = xml;
            return _lastCustom = result;
        }
    }

    private static string? _lastXml;
    private static (string Platform, string Region, IReadOnlyList<string> Variables) _last = ("", "", []);

    public static (string Platform, string Region, IReadOnlyList<string> Variables) Parse(string? xml)
    {
        if (string.IsNullOrWhiteSpace(xml)) return ("", "", []);
        lock (typeof(RunMetadata))
        {
            if (ReferenceEquals(xml, _lastXml) || xml == _lastXml) return _last;
            (string, string, IReadOnlyList<string>) result = ("", "", []);
            try
            {
                var settings = new System.Xml.XmlReaderSettings { DtdProcessing = System.Xml.DtdProcessing.Prohibit, XmlResolver = null };
                using var reader = System.Xml.XmlReader.Create(new StringReader(xml), settings);
                var root = System.Xml.Linq.XElement.Load(reader);
                string platform = ((string?)root.Element("Platform") ?? "").Trim();
                if (platform.Length > 0 && string.Equals((string?)root.Element("Platform")?.Attribute("usesEmulator"), "True", StringComparison.OrdinalIgnoreCase))
                    platform += " Emulator";
                var variables = (root.Element("Variables")?.Elements("Variable") ?? [])
                    .Select(v => ((string?)v.Attribute("name") ?? "").Trim() + "=" + v.Value.Trim())
                    .Where(v => v.Length > 1 && !v.EndsWith('=')).ToList();
                result = (platform, ((string?)root.Element("Region") ?? "").Trim(), variables);
            }
            catch (System.Xml.XmlException) { }
            _lastXml = xml;
            return _last = result;
        }
    }
}

/// <summary>
/// One segment. Split times are cumulative. <c>DeltaMs</c> compares with the selected comparison (live for the
/// current segment). <c>SegmentMs</c> is the segment's own duration once split. <c>Gold</c> marks a new best segment
/// in this attempt.
/// </summary>
public sealed record SegmentDisplay(
    int Index, string Name,
    double? SplitRealMs, double? SplitGameMs,
    double? PersonalBestMs, double? BestSegmentMs, double? ComparisonMs, double? DeltaMs,
    double? SegmentMs, bool Gold)
{
    /// <summary>Custom variables stored when this segment was split in the current attempt (livesplit-core's segment variables; null = none).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public IReadOnlyDictionary<string, string>? Variables { get; init; }
}

/// <summary>
/// Timing basis at the moment of the snapshot. <c>MonotonicMs</c> is the engine's monotonic clock. Real and game
/// time advance only while their Running flag is set. <c>GameTimePaused</c> is load removal; the whole timer is
/// paused when Phase is "Paused".
/// </summary>
public sealed record TimingBasis(
    double MonotonicMs, long WallClockUnixMs,
    double? RealMs, bool RealRunning,
    double? GameMs, bool GameRunning,
    bool GameTimePaused, bool GameTimeInitialized);

public sealed record EventDisplay(long Sequence, string Kind, string Source, int SegmentIndex, double? RealMs, double? GameMs, double MonotonicMs);

/// <summary>Reads comparison times from the timer (cached there until the run data changes).</summary>
public sealed class ComparisonLookup
{
    private readonly TimerEngine _engine;
    private readonly TimingMethod _method;

    internal ComparisonLookup(TimerEngine engine, TimingMethod method)
    {
        _engine = engine;
        _method = method;
    }

    /// <summary>Cumulative time in ms of <paramref name="comparison"/> at segment <paramref name="index"/>, or null.</summary>
    public double? Ms(string comparison, int index) => _engine.LookupComparison(comparison, _method, index)?.TotalMilliseconds;

    /// <summary>The same for a given timing method (columns with their own timing method).</summary>
    public double? Ms(string comparison, int index, TimingMethod method) => _engine.LookupComparison(comparison, method, index)?.TotalMilliseconds;

    /// <summary>Best segment time in ms of segment <paramref name="index"/> for a timing method, or null.</summary>
    public double? BestSegmentMs(int index, TimingMethod method) => _engine.LookupBestSegment(index, method)?.TotalMilliseconds;
}

/// <summary>A best segment the current attempt would set (<see cref="New"/> holds only the improved methods).</summary>
public sealed record GoldChange(int Index, string Name, TimePair Old, TimePair New);

/// <summary>What a reset would record now (see <see cref="TimerEngine.ReviewReset"/>).</summary>
/// <param name="Finished">The run reached the last split.</param>
/// <param name="PersonalBest">The run beats the Personal Best on <paramref name="Method"/>.</param>
/// <param name="SegmentHistoryEntries">Segment history entries the attempt adds (one per split reached).</param>
/// <param name="ShouldAsk">LiveSplit would ask "Update times?" (a best time was beaten).</param>
public sealed record ResetReview(bool Finished, bool PersonalBest, TimeSpan? OldPersonalBest, TimeSpan? FinalTime, IReadOnlyList<GoldChange> Golds,
    int SegmentHistoryEntries, bool ShouldAsk, TimingMethod Method);
