using System.Diagnostics;
using System.Text.Json.Nodes;
using LinuxSplit.Timing;

namespace LinuxSplit.Asl;

/// <summary>
/// <c>asl-run</c>: console test mode. Loads a script in the isolated host, runs startup, then ticks the ASL
/// lifecycle at the script's refresh rate and prints attach/init/exit events, timer commands (start, split, reset,
/// load-removal pauses), script errors and changes of watched values. Ctrl+C runs exit/shutdown and stops cleanly.
/// </summary>
internal static class AslRunCommand
{
    internal sealed class Options
    {
        public string File = "";
        public string? BaseDir;
        public int Segments = 1;
        public double Seconds;
        public HashSet<string>? Watch;
        public bool All;
        public bool Quiet;
        public bool GameTime;
        public bool StrictLiveSplit;
        public bool ListSettings;
        public List<string> Enable = [];
        public List<string> Disable = [];
        /// <summary>WebAssembly: key=value settings (strings: choice option keys, text, WASI file paths).</summary>
        public List<string> Set = [];
        /// <summary>WebAssembly: read-only access to all files.</summary>
        public bool FileAccess;
    }

    internal static Options? Parse(string[] args)
    {
        var o = new Options();
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--base-dir" when i + 1 < args.Length: o.BaseDir = args[++i]; break;
                case "--segments" when i + 1 < args.Length && int.TryParse(args[i + 1], out int n) && n > 0: o.Segments = n; i++; break;
                case "--seconds" when i + 1 < args.Length && double.TryParse(args[i + 1], out double s) && s > 0: o.Seconds = s; i++; break;
                case "--watch" when i + 1 < args.Length: o.Watch = [.. args[++i].Split(',', StringSplitOptions.RemoveEmptyEntries)]; break;
                case "--all": o.All = true; break;
                case "--quiet": o.Quiet = true; break;
                case "--game-time": o.GameTime = true; break;
                case "--null-safe-strings": break; // default since live test #4; kept for old command lines
                case "--strict-livesplit": o.StrictLiveSplit = true; break;
                case "--list-settings": o.ListSettings = true; break;
                case "--enable" when i + 1 < args.Length: o.Enable.AddRange(args[++i].Split(',', StringSplitOptions.RemoveEmptyEntries)); break;
                case "--disable" when i + 1 < args.Length: o.Disable.AddRange(args[++i].Split(',', StringSplitOptions.RemoveEmptyEntries)); break;
                case "--set" when i + 1 < args.Length && args[i + 1].Contains('='): o.Set.Add(args[++i]); break;
                case "--file-access": o.FileAccess = true; break;
                default:
                    if (args[i].StartsWith("--", StringComparison.Ordinal) || o.File.Length > 0) return null;
                    o.File = args[i];
                    break;
            }
        }
        return o.File.Length > 0 ? o : null;
    }

    private static bool ApplySettings(AslHostClient client, Options o, Action<string> print)
    {
        foreach (var (ids, value) in new[] { (o.Enable, true), (o.Disable, false) })
        {
            foreach (string id in ids)
            {
                bool basic = id is "start" or "split" or "reset";
                var r = client.Request(new JsonObject { ["op"] = "set-setting", ["id"] = id, ["value"] = value, ["withParents"] = value, ["basic"] = basic },
                    TimeSpan.FromSeconds(10));
                if ((bool?)r["ok"] != true)
                {
                    Console.Error.WriteLine($"{(value ? "--enable" : "--disable")} {id}: {r["error"]} (see --list-settings)");
                    return false;
                }
                var changed = r["changed"]!.AsArray().Select(c => (string?)c).ToList();
                print($"setting {id} {(value ? "enabled" : "disabled")}{(changed.Count > 1 ? $" (also enabled parents: {string.Join(", ", changed.Skip(1))})" : "")}" +
                      $"; effective value {r["effective"]}");
            }
        }
        return true;
    }

    /// <summary>Prints the settings tree: [x] value, (off: parent) when an ancestor disables it.</summary>
    private static void PrintSettings(AslHostClient client)
    {
        var r = client.Request(new JsonObject { ["op"] = "settings" }, TimeSpan.FromSeconds(10));
        var list = r["settings"]!.AsArray().Select(x => x!.AsObject()).ToList();
        var byId = list.GroupBy(x => (string)x["id"]!).ToDictionary(g => g.Key, g => g.First());
        Console.WriteLine("basic settings (automatic actions): " + string.Join(", ", r["basic"]!.AsArray().Select(b => $"{b} on")));
        int Depth(JsonObject x) => (string?)x["parent"] is { } p && byId.TryGetValue(p, out var parent) ? 1 + Depth(parent) : 0;
        bool Effective(JsonObject x) => (bool)x["value"]! && ((string?)x["parent"] is not { } p || !byId.TryGetValue(p, out var parent) || Effective(parent));
        foreach (var x in list)
        {
            bool on = (bool)x["value"]!;
            string note = on && !Effective(x) ? "  (off: a parent is off)" : "";
            Console.WriteLine($"{new string(' ', 2 * Depth(x))}[{(on ? 'x' : ' ')}] {x["id"]}  {x["label"]}{note}" +
                              ((string?)x["toolTip"] is { Length: > 0 } tip ? $"  — {tip}" : ""));
        }
        Console.WriteLine($"{list.Count} settings. Enable with: asl-run ... --enable <id>[,<id>...] (parents are enabled too)");
    }

    /// <summary>
    /// Loads and starts a WebAssembly module. Settings from --enable/--disable/--set form its initial settings map
    /// (modules read values when they declare settings). --list-settings runs one update and prints the widgets.
    /// Returns the tick rate, or null on failure.
    /// </summary>
    private static double? WasmStartup(AslSession session, Options o, string full, Action<string> print)
    {
        var initial = new JsonObject();
        foreach (string id in o.Enable) initial[id] = true;
        foreach (string id in o.Disable) initial[id] = false;
        foreach (string kv in o.Set) initial[kv[..kv.IndexOf('=')]] = kv[(kv.IndexOf('=') + 1)..];
        var load = session.LoadWasm(full, initial, o.FileAccess);
        if ((bool?)load["ok"] != true)
        {
            Console.Error.WriteLine($"Could not load {o.File}: {load["error"]}");
            return null;
        }
        print($"WebAssembly autosplitter (sandboxed; files: {(o.FileAccess ? "read-only, all" : "none")}{((bool?)load["usesWasi"] == true ? "; uses WASI" : "")})" +
              (initial.Count > 0 ? $"; settings {initial.ToJsonString()}" : ""));
        var start = session.Start();
        if ((bool?)start["ok"] != true)
        {
            Console.Error.WriteLine($"startup failed: {start["error"]}");
            return null;
        }
        if (o.ListSettings)
        {
            var tick = session.Tick(); // modules declare their settings in the first update
            foreach (string e in tick.Events) print(e);
            foreach (var w in session.Settings()["widgets"]?.AsArray().Select(x => x!.AsObject()) ?? [])
            {
                string kind = (string)w["kind"]!;
                string value = kind switch
                {
                    "title" => "",
                    "bool" => (bool?)w["value"] == true ? "[x] " : "[ ] ",
                    _ => $"= \"{w["value"]}\" ",
                };
                string options = w["options"] is JsonArray opts ? " options: " + string.Join(", ", opts.Select(x => $"{x!["key"]} ({x["description"]})")) : "";
                Console.WriteLine(kind == "title" ? $"## {w["description"]}" :
                    $"{value}{w["key"]}  {w["description"]} ({kind}){options}{((string?)w["tooltip"] is { Length: > 0 } tip ? "  — " + tip : "")}");
            }
            Console.WriteLine("Change with: asl-run <file.wasm> --enable key / --disable key / --set key=value");
            return 0;
        }
        return (double?)start["refreshRate"] ?? 120;
    }

    internal static string Format(TimeSpan? t) => t is { } v ? v.ToString(@"h\:mm\:ss\.fff") : "-";

    internal static string DefaultBaseDir(string fullPath) => AslSession.DefaultBaseDir(fullPath);

    internal static int Run(string[] args)
    {
        if (Parse(args) is not { } o)
        {
            Console.Error.WriteLine("usage: asl-run <file.asl|file.wasm> [--base-dir <dir>] [--segments <n>] [--seconds <s>] [--watch a,b] [--all] [--quiet] [--game-time]\n" +
                "  [--list-settings] [--enable id,...] [--disable id,...] [--strict-livesplit]\n" +
                "  WebAssembly only: [--set key=value] [--file-access] (read-only access to all files)\n" +
                "keys while running: space/s split or start, r reset, u undo, k skip, p pause, t timing method, q quit");
            return 1;
        }
        string full = Path.GetFullPath(o.File);
        var stop = new CancellationTokenSource();
        ConsoleCancelEventHandler onCancel = (_, e) => { e.Cancel = true; stop.Cancel(); };
        Console.CancelKeyPress += onCancel;
        var clock = Stopwatch.StartNew();
        void Print(string text) => Console.WriteLine($"[{clock.Elapsed:hh\\:mm\\:ss\\.fff}] {text}");
        var logThrottle = new Dictionary<string, (TimeSpan At, int Suppressed)>();
        void Log(string m)
        {
            if (o.Quiet) return;
            lock (logThrottle)
            {
                // Identical log lines (e.g. a script reading a missing setting every tick) print at most every 10 s.
                if (logThrottle.TryGetValue(m, out var seen) && clock.Elapsed - seen.At < ErrorThrottle.Interval)
                {
                    logThrottle[m] = (seen.At, seen.Suppressed + 1);
                    return;
                }
                Print(seen.Suppressed > 0 ? $"log: {m} (repeated {seen.Suppressed} more time(s))" : "log: " + m);
                logThrottle[m] = (clock.Elapsed, 0);
            }
        }
        var engine = new TimerEngine(LinuxSplit.Timing.Run.Create("", Path.GetFileNameWithoutExtension(full),
            Enumerable.Range(1, o.Segments).Select(i => $"Split {i}").ToArray()));
        if (o.GameTime) engine.Execute(TimerCommand.SetTimingMethod, method: LinuxSplit.Timing.TimingMethod.GameTime);
        using var session = new AslSession(engine, Log, AslSession.SourceFor(full));
        engine.ActiveAutoSplitter = session.Source;
        var client = session.Client;
        try
        {
            double refreshRate;
            if (session.IsWasm)
            {
                if (WasmStartup(session, o, full, Print) is not { } rate) return 2;
                if (o.ListSettings) return 0;
                refreshRate = rate;
            }
            else
            {
            var load = session.Load(full, o.BaseDir);
            if (!o.Quiet || session.BaseDir?.Problem is not null) Print($"LiveSplit directory: {load["baseDir"]} ({load["baseDirReason"]})");
            if (session.BaseDir?.Problem is { } missing) Print("WARNING: " + missing);
            if ((bool?)load["ok"] != true)
            {
                Console.Error.WriteLine($"Could not load {o.File}: {load["error"]}");
                foreach (var d in load["diagnostics"]?.AsArray().Where(d => (bool?)d!["error"] == true) ?? [])
                    Console.Error.WriteLine($"  {d!["line"]}:{d["column"]}: {d["code"]}: {d["message"]}");
                return 2;
            }
            var start = session.Start(o.StrictLiveSplit);
            if ((bool?)start["ok"] != true)
            {
                Console.Error.WriteLine($"startup failed: {start["error"]}" + (session.BaseDir?.Problem is { } why ? "\n" + why : ""));
                return 2;
            }
            if (o.StrictLiveSplit) Print("strict LiveSplit mode: string watchers throw on null like LiveSplit (null-safe fix off)");
            if (!ApplySettings(client, o, Print)) return 2;
            if (o.ListSettings)
            {
                PrintSettings(client);
                return 0;
            }
            refreshRate = (double)start["refreshRate"]!;
            }
            Print($"startup completed; refresh rate {refreshRate:0.##} Hz; waiting for the game (Ctrl+C to stop)");

            long shownVersion = -1;
            bool interactive = !Console.IsInputRedirected;
            var throttle = new ErrorThrottle();
            double loopStart = clock.Elapsed.TotalSeconds; // --seconds counts from the end of startup
            while (!stop.IsCancellationRequested && (o.Seconds == 0 || clock.Elapsed.TotalSeconds - loopStart < o.Seconds))
            {
                long tickStart = clock.ElapsedTicks;
                while (interactive && Console.KeyAvailable)
                {
                    var key = Console.ReadKey(intercept: true).KeyChar;
                    if (key == 'q') stop.Cancel();
                    TimerCommand? manual = key switch
                    {
                        ' ' or 's' => TimerCommand.SplitOrStart, 'r' => TimerCommand.Reset, 'u' => TimerCommand.UndoSplit,
                        'k' => TimerCommand.SkipSplit, 'p' => TimerCommand.TogglePause, _ => null,
                    };
                    if (key == 't')
                        engine.Execute(TimerCommand.SetTimingMethod, method: engine.TimingMethod == LinuxSplit.Timing.TimingMethod.RealTime
                            ? LinuxSplit.Timing.TimingMethod.GameTime : LinuxSplit.Timing.TimingMethod.RealTime);
                    if (manual is { } m) Print($"manual {m}: {engine.Execute(m).Outcome}");
                }
                AslTick result;
                try
                {
                    result = session.Tick();
                }
                catch (AslHostException ex) when (!ex.Message.StartsWith("tick failed", StringComparison.Ordinal))
                {
                    throw;
                }
                catch (AslHostException ex)
                {
                    Console.Error.WriteLine(ex.Message);
                    return 2;
                }
                var tick = result.Response;
                foreach (var e in tick["events"]!.AsArray()) Print((string)e!);
                foreach (string line in throttle.Report(result.Errors, clock.Elapsed))
                    Print(line);
                foreach (var c in tick["commands"]!.AsArray())
                    Print($"TIMER {((string)c!["cmd"]!).ToUpperInvariant()}{(c["value"] is { } v ? $" {v}" : "")} " +
                          $"(phase {tick["phase"]}, split index {tick["splitIndex"]})");
                foreach (var (key, value) in tick["changes"]!.AsObject())
                {
                    if (o.Watch is not null ? !o.Watch.Contains(key) : !o.All && double.TryParse((string?)value, out double d) && d % 1 != 0) continue;
                    Print($"{key} = {value ?? "null"}");
                }
                foreach (var (cmd, applied) in result.Applied)
                    if (!applied.WasApplied) Print($"timer ignored {cmd}: {applied.Reason}");
                if (engine.StateVersion != shownVersion)
                {
                    shownVersion = engine.StateVersion;
                    var t = engine.CurrentTime;
                    Print($"timer: {engine.Phase}, split {engine.CurrentSplitIndex + 1}/{engine.Run.Segments.Count}, " +
                          $"real {Format(t.RealTime)}, game {Format(t.GameTime)}{(engine.IsGameTimePaused ? " (loading)" : "")}");
                }
                double remaining = 1000 / session.RefreshRate - (clock.ElapsedTicks - tickStart) * 1000.0 / Stopwatch.Frequency;
                if (remaining > 0) stop.Token.WaitHandle.WaitOne(TimeSpan.FromMilliseconds(remaining));
            }
            foreach (string line in throttle.Flush(stopped: false)) Print(line);
            Print(stop.IsCancellationRequested ? "stopping (Ctrl+C): running exit/shutdown" : "stopping: running exit/shutdown");
            if (session.Stop() is { } stopError)
                Print(stop.IsCancellationRequested ? "the script host had already stopped; exit/shutdown were not run" : "shutdown error: " + stopError);
            Print("stopped");
            return 0;
        }
        catch (AslHostException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 3;
        }
        finally
        {
            Console.CancelKeyPress -= onCancel;
        }
    }

    /// <summary>
    /// Prints each distinct script error once; identical repeats are counted and summarised every
    /// <see cref="Interval"/>, when the error changes, and when errors stop.
    /// </summary>
    internal sealed class ErrorThrottle
    {
        public static readonly TimeSpan Interval = TimeSpan.FromSeconds(10);
        private string? _last;
        private int _repeats;
        private TimeSpan _since;

        public List<string> Report(IReadOnlyList<string> errors, TimeSpan now)
        {
            var lines = new List<string>();
            if (errors.Count == 0)
            {
                lines.AddRange(Flush(stopped: true));
                return lines;
            }
            foreach (string error in errors)
            {
                if (error == _last)
                {
                    _repeats++;
                    if (now - _since >= Interval)
                    {
                        lines.Add($"SCRIPT ERROR repeated {_repeats} more time(s) in the last {(now - _since).TotalSeconds:0}s: {Short(error)}");
                        _repeats = 0;
                        _since = now;
                    }
                    continue;
                }
                lines.AddRange(Flush(stopped: false));
                lines.Add("SCRIPT ERROR: " + error);
                _last = error;
                _since = now;
            }
            return lines;
        }

        public List<string> Flush(bool stopped = true)
        {
            var lines = new List<string>();
            if (_last is not null && _repeats > 0) lines.Add($"SCRIPT ERROR repeated {_repeats} more time(s): {Short(_last)}");
            if (_last is not null && stopped) lines.Add("script errors stopped; ticks are completing normally");
            if (stopped) _last = null;
            _repeats = 0;
            return lines;
        }

        private static string Short(string error) => error.Length > 120 ? error[..120] + "…" : error;
    }
}
