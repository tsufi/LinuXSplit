using System.Net;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using LinuxSplit.Configuration;
using LinuxSplit.Layout;
using LinuxSplit.Timing;

namespace LinuxSplit.Integration;

/// <summary>
/// What external integrations may use. Implemented by the application around its one timer engine: commands run
/// through the engine's normal pipeline as <see cref="CommandSource.Remote"/>; there is no second timer.
/// </summary>
public interface ITimerHost
{
    TimerDisplayState State();
    /// <summary>The engine's monotonic clock (same clock as the snapshot's timing basis).</summary>
    double NowMs { get; }
    CommandResult Execute(TimerCommand command, TimeSpan? value = null, TimingMethod? method = null);
    /// <summary>Selects a comparison by name (remembered like a menu choice); unknown names are rejected.</summary>
    CommandResult SelectComparison(string comparison);
    StatisticsSnapshot? Statistics();
    /// <summary>Raised after every timer event (from the engine's event delivery, outside its lock).</summary>
    event Action<TimerEvent>? TimerEvent;
}

/// <summary>Who a client is and what it may do.</summary>
public static class Access
{
    /// <summary>A random token (URL-safe, 32 characters).</summary>
    public static string NewToken() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(24)).Replace('+', '-').Replace('/', '_');

    public static bool IsLocal(IPAddress? address) =>
        address is not null && (IPAddress.IsLoopback(address) || (address.IsIPv4MappedToIPv6 && IPAddress.IsLoopback(address.MapToIPv4())));

    /// <summary>Constant-time comparison; an empty expected token never matches.</summary>
    public static bool TokenMatches(string? given, string expected) =>
        expected.Length > 0 && given is not null &&
        CryptographicOperations.FixedTimeEquals(System.Text.Encoding.UTF8.GetBytes(given), System.Text.Encoding.UTF8.GetBytes(expected));

    public static bool Allows(ClientPermission have, ClientPermission need) => have >= need;
}

/// <summary>Turns engine snapshots and events into the integration API's JSON (version 1).</summary>
public static class IntegrationModel
{
    public const int Version = 1;

    /// <summary>The time on the run's timing method, extrapolated to <paramref name="nowMs"/>.</summary>
    public static (double? Real, double? Game) Times(TimerDisplayState s, double nowMs)
    {
        var b = s.Basis;
        double elapsed = Math.Max(0, nowMs - b.MonotonicMs);
        return (b.RealMs + (b.RealRunning ? elapsed : 0), b.GameMs + (b.GameRunning ? elapsed : 0));
    }

    public static double? Current(TimerDisplayState s, double nowMs)
    {
        var (real, game) = Times(s, nowMs);
        return s.TimingMethod == nameof(TimingMethod.GameTime) ? game : real;
    }

    /// <summary>The delta to the comparison, as the Delta component shows it: live once behind, else the last split's.</summary>
    public static double? Delta(TimerDisplayState s, double nowMs)
    {
        int current = s.CurrentSplitIndex;
        if (s.Phase is "Running" or "Paused" && current >= 0 && current < s.Segments.Count && s.Segments[current].ComparisonMs is { } cmp &&
            Current(s, nowMs) is { } now && now > cmp)
            return now - cmp;
        int last = s.Phase == "Ended" ? s.Segments.Count - 1 : current - 1;
        for (int i = last; i >= 0; i--)
            if (s.Segments[i].DeltaMs is { } d) return d;
        return null;
    }

    /// <summary>The split time of segment i on the run's timing method.</summary>
    public static double? Split(TimerDisplayState s, int i) =>
        i < 0 || i >= s.Segments.Count ? null : s.TimingMethod == nameof(TimingMethod.GameTime) ? s.Segments[i].SplitGameMs : s.Segments[i].SplitRealMs;

    public static JsonObject State(TimerDisplayState s, double nowMs, StatisticsSnapshot? stats, bool includeSplits = false)
    {
        var (real, game) = Times(s, nowMs);
        int count = s.Segments.Count;
        int index = s.CurrentSplitIndex;
        var o = new JsonObject
        {
            ["v"] = Version,
            ["game"] = s.Run.Game, ["category"] = s.Run.Category,
            ["phase"] = s.Phase, ["timingMethod"] = s.TimingMethod, ["comparison"] = s.Comparison,
            ["realMs"] = real, ["gameMs"] = game, ["timeMs"] = Current(s, nowMs),
            ["splitIndex"] = index, ["splitCount"] = count,
            ["splitName"] = index >= 0 && index < count ? Subsplits.DisplayName(s.Segments[index].Name) : null,
            ["progress"] = s.Phase == "Ended" ? 1.0 : count == 0 || index < 0 ? 0.0 : Math.Round((double)index / count, 4),
            ["deltaMs"] = Delta(s, nowMs),
            ["comparisonFinalMs"] = count > 0 ? s.Segments[^1].ComparisonMs : null,
            ["personalBestMs"] = count > 0 ? s.Segments[^1].PersonalBestMs : null,
            ["sumOfBestMs"] = s.SumOfBestMs,
            ["attemptCount"] = s.Run.AttemptCount,
            ["finishedRuns"] = s.Run.FinishedRuns + (s.Phase == "Ended" ? 1 : 0),
            // Clients that animate the time: time = realMs + (now − basis.monotonicMs) while running.
            ["basis"] = new JsonObject
            {
                ["monotonicMs"] = nowMs, ["wallClockUnixMs"] = s.Basis.WallClockUnixMs + (long)(nowMs - s.Basis.MonotonicMs),
                ["realRunning"] = s.Basis.RealRunning, ["gameRunning"] = s.Basis.GameRunning,
            },
        };
        if (stats is not null) o["stats"] = Stats(stats);
        if (includeSplits)
            o["splits"] = new JsonArray([.. s.Segments.Select((seg, i) => (JsonNode)new JsonObject
            {
                ["index"] = i, ["name"] = Subsplits.DisplayName(seg.Name), ["splitMs"] = Split(s, i), ["personalBestMs"] = seg.PersonalBestMs,
                ["comparisonMs"] = seg.ComparisonMs, ["deltaMs"] = seg.DeltaMs, ["segmentMs"] = seg.SegmentMs, ["bestSegmentMs"] = seg.BestSegmentMs, ["gold"] = seg.Gold,
            })]);
        return o;
    }

    public static JsonObject Stats(StatisticsSnapshot s)
    {
        JsonObject Day(DayStatistics d) => new()
        {
            ["attempts"] = d.Attempts, ["resets"] = d.Resets, ["completed"] = d.Completed, ["personalBests"] = d.PersonalBests, ["golds"] = d.Golds,
            ["lastResetSplitIndex"] = d.LastResetSplitIndex, ["lastResetSplitName"] = d.LastResetSplitName.Length > 0 ? Subsplits.DisplayName(d.LastResetSplitName) : null,
            ["lastResetAt"] = d.LastResetAt?.ToString("O"),
            ["playtimeMs"] = d.PlaytimeTicks / TimeSpan.TicksPerMillisecond,
            ["practiceAttempts"] = d.PracticeAttempts, ["practiceCompleted"] = d.PracticeCompleted,
            ["practiceMs"] = d.PracticeTicks / TimeSpan.TicksPerMillisecond,
        };
        return new JsonObject { ["day"] = s.Day, ["rollover"] = s.RolloverTime, ["run"] = Day(s.Run), ["allGames"] = Day(s.AllGames) };
    }
}

/// <summary>
/// Recent timer events with stable identifiers ("&lt;instance&gt;-&lt;sequence&gt;"): unique across restarts, the same for
/// every client, so bots can de-duplicate and resume after reconnecting (<see cref="Since"/>).
/// </summary>
public sealed class EventLog(int capacity = 256)
{
    private readonly object _lock = new();
    private readonly LinkedList<JsonObject> _events = new();

    /// <summary>Random per application start.</summary>
    public string Instance { get; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(4)).ToLowerInvariant();

    public static readonly HashSet<TimerEventKind> Published =
    [
        TimerEventKind.Start, TimerEventKind.Split, TimerEventKind.Finish, TimerEventKind.Reset, TimerEventKind.Gold, TimerEventKind.PersonalBest,
        TimerEventKind.UndoSplit, TimerEventKind.SkipSplit, TimerEventKind.Pause, TimerEventKind.Resume,
    ];

    /// <summary>Adds an event (if it is one of the published kinds) and returns its JSON.</summary>
    public JsonObject? Add(TimerEvent e, TimerDisplayState state, DateTimeOffset at)
    {
        if (!Published.Contains(e.Kind)) return null;
        // The segment the event is about: the completed (or skipped) one for Split, SkipSplit, Finish and PersonalBest
        // (the engine reports the next index there); the reopened one for UndoSplit; the one reset on for Reset.
        int i = e.Kind is TimerEventKind.Split or TimerEventKind.SkipSplit or TimerEventKind.Finish or TimerEventKind.PersonalBest ? e.SegmentIndex - 1 : e.SegmentIndex;
        var o = new JsonObject
        {
            ["type"] = "event", ["id"] = $"{Instance}-{e.Sequence}", ["seq"] = e.Sequence, ["kind"] = e.Kind.ToString(), ["at"] = at.ToString("O"),
            ["source"] = e.Source.ToString(), ["splitIndex"] = i,
            ["splitName"] = i >= 0 && i < state.Segments.Count ? Subsplits.DisplayName(state.Segments[i].Name) : null,
            ["realMs"] = e.Time.RealTime?.TotalMilliseconds, ["gameMs"] = e.Time.GameTime?.TotalMilliseconds,
            ["game"] = state.Run.Game, ["category"] = state.Run.Category,
        };
        lock (_lock)
        {
            _events.AddLast(o);
            if (_events.Count > capacity) _events.RemoveFirst();
        }
        return o;
    }

    /// <summary>Events after the given id (all kept events if the id is unknown or from an earlier start).</summary>
    public IReadOnlyList<JsonObject> Since(string? id)
    {
        lock (_lock)
        {
            var list = _events.ToList();
            int at = id is null ? -1 : list.FindIndex(e => (string?)e["id"] == id);
            return list.Skip(at + 1).Select(e => (JsonObject)e.DeepClone()).ToList(); // unknown id: everything kept
        }
    }
}
