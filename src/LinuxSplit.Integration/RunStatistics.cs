using System.Text.Json;
using System.Text.Json.Serialization;
using LinuxSplit.Configuration;
using LinuxSplit.Timing;

namespace LinuxSplit.Integration;

/// <summary>Statistics of one game and category on one statistics day.</summary>
public sealed class DayStatistics
{
    public string Game { get; set; } = "";
    public string Category { get; set; } = "";
    /// <summary>Runs started.</summary>
    public int Attempts { get; set; }
    /// <summary>Runs reset before they finished.</summary>
    public int Resets { get; set; }
    /// <summary>Runs finished (the last split).</summary>
    public int Completed { get; set; }
    public int PersonalBests { get; set; }
    public int Golds { get; set; }
    /// <summary>The split the last unfinished run was reset on (index and name), or -1.</summary>
    public int LastResetSplitIndex { get; set; } = -1;
    public string LastResetSplitName { get; set; } = "";
    public DateTimeOffset? LastResetAt { get; set; }
    public DateTimeOffset? LastCompletedAt { get; set; }
    /// <summary>Recorded playtime of official attempts: each attempt's Real Time when it finished or was reset (pauses not counted).</summary>
    public long PlaytimeTicks { get; set; }
    /// <summary>Practice Mode attempts (never counted as official attempts, resets or completions).</summary>
    public int PracticeAttempts { get; set; }
    public int PracticeCompleted { get; set; }
    public long PracticeTicks { get; set; }

    public DayStatistics Clone() => (DayStatistics)MemberwiseClone();
}

/// <summary>What displays, themes and the integration API show: today's numbers for the current run and in total.</summary>
public sealed record StatisticsSnapshot(string Day, string RolloverTime, DayStatistics Run, DayStatistics AllGames);

/// <summary>
/// Persistent daily run statistics. Counted once in LinuXSplit from the timer's own events (never by displays), saved
/// after every change, and reloaded at start, so OBS refreshes, several displays and restarts all see the same
/// numbers. A statistics day starts at the rollover time (local time, default 06:00), so a session that runs past
/// midnight counts as one day. Files are kept for 400 days.
/// </summary>
public sealed class RunStatistics
{
    public const int FormatVersion = 1;
    private readonly object _lock = new();
    private readonly string _path;
    private readonly Func<RunStatisticsSettings> _settings;
    private readonly Func<DateTimeOffset> _now;
    private StatisticsFile _file;

    private sealed class StatisticsFile
    {
        public int Version { get; set; } = FormatVersion;
        /// <summary>Day ("yyyy-MM-dd") → "game\ncategory" → statistics.</summary>
        public SortedDictionary<string, Dictionary<string, DayStatistics>> Days { get; set; } = [];
    }

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, MaxDepth = 16,
    };

    public event Action? Changed;

    public RunStatistics(string path, Func<RunStatisticsSettings> settings, Func<DateTimeOffset>? now = null)
    {
        _path = path;
        _settings = settings;
        _now = now ?? (() => DateTimeOffset.Now);
        _file = Load(path);
    }

    private static StatisticsFile Load(string path)
    {
        try
        {
            if (File.Exists(path) && new FileInfo(path).Length < 16 << 20 &&
                JsonSerializer.Deserialize<StatisticsFile>(File.ReadAllText(path), Json) is { Version: <= FormatVersion } f)
                return f;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { }
        return new StatisticsFile(); // missing or damaged: start fresh (a damaged file is kept as .bad below on the next save)
    }

    /// <summary>The statistics day of a moment: its local date after subtracting the rollover time.</summary>
    public static string DayOf(DateTimeOffset localTime, string rollover)
    {
        var at = TimeOnly.TryParseExact(rollover, "HH:mm", out var t) ? t : new TimeOnly(6, 0);
        return DateOnly.FromDateTime(localTime.DateTime - at.ToTimeSpan()).ToString("yyyy-MM-dd");
    }

    public string Today => DayOf(_now(), _settings().RolloverTime);

    private static string Key(string game, string category) => game + "\n" + category;

    /// <summary>Counts a timer event for the run (called once per event by the application).</summary>
    public void Record(TimerEvent e, string game, string category, IReadOnlyList<string> segmentNames)
    {
        if (!_settings().Enabled) return;
        if (e.Kind is not (TimerEventKind.Start or TimerEventKind.Finish or TimerEventKind.Reset or TimerEventKind.PersonalBest or TimerEventKind.Gold)) return;
        lock (_lock)
        {
            var now = _now();
            string day = DayOf(now, _settings().RolloverTime);
            if (!_file.Days.TryGetValue(day, out var runs)) _file.Days[day] = runs = [];
            if (!runs.TryGetValue(Key(game, category), out var s)) runs[Key(game, category)] = s = new DayStatistics { Game = game, Category = category };
            switch (e.Kind)
            {
                case TimerEventKind.Start: s.Attempts++; break;
                case TimerEventKind.Finish:
                    s.Completed++;
                    s.LastCompletedAt = now;
                    if (e.Time.RealTime is { } finished && finished > TimeSpan.Zero) s.PlaytimeTicks += finished.Ticks;
                    break;
                case TimerEventKind.PersonalBest: s.PersonalBests++; break;
                case TimerEventKind.Gold: s.Golds++; break;
                case TimerEventKind.Reset when e.SegmentIndex >= 0 && e.SegmentIndex < segmentNames.Count: // finished runs are not resets
                    s.Resets++;
                    s.LastResetSplitIndex = e.SegmentIndex;
                    s.LastResetSplitName = segmentNames[e.SegmentIndex];
                    s.LastResetAt = now;
                    if (e.Time.RealTime is { } played && played > TimeSpan.Zero) s.PlaytimeTicks += played.Ticks;
                    break;
                default: return;
            }
            while (_file.Days.Count > 400) _file.Days.Remove(_file.Days.Keys.First());
            Save();
        }
        Changed?.Invoke();
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
            ConfigStore.WriteAtomic(_path, JsonSerializer.Serialize(_file, Json));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Today's statistics for a run and for all runs together.</summary>
    public StatisticsSnapshot Snapshot(string game, string category)
    {
        lock (_lock)
        {
            string rollover = _settings().RolloverTime;
            string day = DayOf(_now(), rollover);
            var runs = _file.Days.TryGetValue(day, out var r) ? r : [];
            var run = runs.TryGetValue(Key(game, category), out var s) ? Copy(s) : new DayStatistics { Game = game, Category = category };
            var all = new DayStatistics
            {
                Attempts = runs.Values.Sum(x => x.Attempts), Resets = runs.Values.Sum(x => x.Resets), Completed = runs.Values.Sum(x => x.Completed),
                PersonalBests = runs.Values.Sum(x => x.PersonalBests), Golds = runs.Values.Sum(x => x.Golds),
                PlaytimeTicks = runs.Values.Sum(x => x.PlaytimeTicks), PracticeAttempts = runs.Values.Sum(x => x.PracticeAttempts),
                PracticeCompleted = runs.Values.Sum(x => x.PracticeCompleted), PracticeTicks = runs.Values.Sum(x => x.PracticeTicks),
            };
            var lastReset = runs.Values.Where(x => x.LastResetAt is not null).MaxBy(x => x.LastResetAt);
            if (lastReset is not null) { all.LastResetSplitIndex = lastReset.LastResetSplitIndex; all.LastResetSplitName = lastReset.LastResetSplitName; all.LastResetAt = lastReset.LastResetAt; }
            return new StatisticsSnapshot(day, rollover, run, all);
        }
    }

    /// <summary>
    /// Counts a finished or abandoned Practice Mode attempt (Practice Mode calls this; timer events never do). Kept apart
    /// from the official numbers: attempts, resets, completions, Personal Bests and golds are not changed.
    /// </summary>
    public void RecordPractice(string game, string category, bool completed, TimeSpan duration)
    {
        if (!_settings().Enabled) return;
        lock (_lock)
        {
            string day = DayOf(_now(), _settings().RolloverTime);
            if (!_file.Days.TryGetValue(day, out var runs)) _file.Days[day] = runs = [];
            if (!runs.TryGetValue(Key(game, category), out var s)) runs[Key(game, category)] = s = new DayStatistics { Game = game, Category = category };
            s.PracticeAttempts++;
            if (completed) s.PracticeCompleted++;
            if (duration > TimeSpan.Zero) s.PracticeTicks += duration.Ticks;
            Save();
        }
        Changed?.Invoke();
    }

    /// <summary>Statistics of earlier days (newest first), for the settings page.</summary>
    public IReadOnlyList<(string Day, DayStatistics Stats)> History(int days)
    {
        lock (_lock)
            return [.. _file.Days.Reverse().Take(days).SelectMany(d => d.Value.Values.Select(v => (d.Key, Copy(v))))];
    }

    /// <summary>Clears today's statistics (all runs), e.g. after testing.</summary>
    public void ResetToday()
    {
        lock (_lock) { _file.Days.Remove(Today); Save(); }
        Changed?.Invoke();
    }

    private static DayStatistics Copy(DayStatistics s) => s.Clone();
}
