using System.Text.Json.Nodes;
using LinuxSplit.Timing;

namespace LinuxSplit.Asl;

/// <summary>
/// Connects the ASL host to the authoritative <see cref="TimerEngine"/>:
/// <list type="bullet">
/// <item>Commands from a tick are applied as <see cref="CommandSource.Asl"/> with increasing sequence numbers.</item>
/// <item>Timer events caused by others (manual start/split/reset) are forwarded so the script's
/// onStart/onSplit/onReset run, as in LiveSplit where every timer event reaches the script.</item>
/// <item>Before every tick the engine state is sent to the host, so the script's <c>timer</c> sees the
/// authoritative phase, split index and times.</item>
/// </list>
/// </summary>
public sealed class AslTimerBridge
{
    private readonly TimerEngine _engine;
    private readonly CommandSource _source;
    private readonly List<string> _pendingExternal = [];
    private long _sequence;

    /// <param name="source"><see cref="CommandSource.Asl"/> for scripts, <see cref="CommandSource.Wasm"/> for WebAssembly modules.</param>
    public AslTimerBridge(TimerEngine engine, CommandSource source = CommandSource.Asl)
    {
        _engine = engine;
        _source = source;
        engine.EventRaised += e =>
        {
            if (e.Source == _source) return;
            string? name = e.Kind switch
            {
                TimerEventKind.Start => "start",
                TimerEventKind.Split => "split",
                TimerEventKind.Reset => "reset",
                _ => null,
            };
            if (name is not null) lock (_pendingExternal) _pendingExternal.Add(name);
        };
    }

    public List<(string Command, CommandResult Result)> Apply(JsonObject tick)
    {
        var results = new List<(string, CommandResult)>();
        foreach (var node in tick["commands"]?.AsArray() ?? [])
        {
            string cmd = (string)node!["cmd"]!;
            double? value = (double?)node["value"];
            TimerCommand? command = cmd switch
            {
                "start" => TimerCommand.Start,
                "split" => TimerCommand.Split,
                "reset" => TimerCommand.Reset,
                "reset-discard" => TimerCommand.ResetWithoutSaving,
                "reset-set-pb" => TimerCommand.ResetAndSetAsPB,
                "skip-split" => TimerCommand.SkipSplit,
                "undo-split" => TimerCommand.UndoSplit,
                "pause" => TimerCommand.TogglePause,
                "undo-all-pauses" => TimerCommand.UndoAllPauses,
                "init-game-time" => TimerCommand.InitializeGameTime,
                "pause-game-time" => TimerCommand.PauseGameTime,
                "resume-game-time" => TimerCommand.ResumeGameTime,
                "set-game-time" => TimerCommand.SetGameTime,
                _ => null,
            };
            if (command is null) continue;
            results.Add((cmd, _engine.Execute(command.Value, _source, ++_sequence,
                value is { } ms ? TimeSpan.FromMilliseconds(ms) : null)));
        }
        return results;
    }

    /// <summary>Events from other sources since the last call (to send as <c>timer-event</c>).</summary>
    public List<string> TakeExternalEvents()
    {
        lock (_pendingExternal)
        {
            var list = _pendingExternal.ToList();
            _pendingExternal.Clear();
            return list;
        }
    }

    /// <summary>The <c>timer</c> object of a tick request.</summary>
    public JsonObject Snapshot()
    {
        var time = _engine.CurrentTime;
        return new JsonObject
        {
            ["phase"] = _engine.Phase switch
            {
                RunPhase.Running => "Running", RunPhase.Paused => "Paused", RunPhase.Ended => "Ended", _ => "NotRunning",
            },
            ["splitIndex"] = _engine.CurrentSplitIndex,
            ["segments"] = _engine.Run.Segments.Count,
            ["timingMethod"] = _engine.TimingMethod.ToString(),
            ["gameTimePaused"] = _engine.IsGameTimePaused,
            ["gameTimeInitialized"] = _engine.IsGameTimeInitialized,
            ["realMs"] = time.RealTime?.TotalMilliseconds,
            ["gameMs"] = time.GameTime?.TotalMilliseconds,
            ["automaticSplitting"] = _engine.AutomaticSplittingEnabled && _engine.ActiveAutoSplitter == _source,
            // Segments of the current attempt with a split time (false = skipped); WebAssembly timer_segment_splitted.
            ["splitted"] = new JsonArray([.. _engine.Run.Segments.Take(Math.Max(0, _engine.CurrentSplitIndex))
                .Select(s => (JsonNode)(s.SplitTime.RealTime is not null))]),
        };
    }
}
