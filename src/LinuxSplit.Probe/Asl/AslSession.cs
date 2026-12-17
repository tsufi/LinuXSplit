using System.Diagnostics;
using System.Text.Json.Nodes;
using LinuxSplit.Timing;

namespace LinuxSplit.Asl;

/// <summary>The LiveSplit directory chosen for a script and the referenced files missing from it.</summary>
public sealed record BaseDirResolution(string BaseDir, IReadOnlyList<string> Referenced, IReadOnlyList<string> Missing, string Reason)
{
    public string? Problem => Missing.Count == 0 ? null
        : $"Missing in the LiveSplit directory {BaseDir}: {string.Join(", ", Missing)}. Set the LiveSplit directory to the folder that contains Components/.";
}

/// <summary>Result of one lifecycle tick: the host response plus how the timer engine handled the script's commands.</summary>
public sealed record AslTick(JsonObject Response, IReadOnlyList<(string Command, CommandResult Result)> Applied, IReadOnlyList<string> CallbackErrors)
{
    public bool Attached => (bool?)Response["attached"] == true;
    public int? Pid => (int?)Response["pid"];
    public string Version => (string?)Response["version"] ?? "";
    public IEnumerable<string> Events => Response["events"]?.AsArray().Select(e => (string)e!) ?? [];
    public IReadOnlyList<string> Errors => [.. Response["errors"]?.AsArray().Select(e => (string)e!) ?? [], .. CallbackErrors];
    public IEnumerable<(string Key, string? Value)> Changes =>
        Response["changes"]?.AsObject().Select(kv => (kv.Key, (string?)kv.Value)) ?? [];
    /// <summary>The attached process name (WebAssembly modules choose their process; ASL scripts report none).</summary>
    public string? Process => (string?)Response["process"];
    /// <summary>Timer variables a WebAssembly module set or changed in this tick.</summary>
    public IEnumerable<(string Key, string? Value)> Variables =>
        Response["variables"]?.AsObject().Select(kv => (kv.Key, (string?)kv.Value)) ?? [];
    /// <summary>A WebAssembly module trapped; it will not run again.</summary>
    public bool Trapped => (bool?)Response["trapped"] == true;
}

/// <summary>
/// One ASL autosplitter connected to the authoritative <see cref="TimerEngine"/> through the isolated host.
/// Shared by the console (<c>asl-run</c>) and the desktop application so both run the same loop:
/// forward external timer events → send the engine snapshot → tick → apply the script's commands.
/// </summary>
public sealed class AslSession : IDisposable
{
    private readonly TimerEngine _engine;
    private readonly AslTimerBridge _bridge;

    /// <param name="source"><see cref="CommandSource.Wasm"/> for a WebAssembly module (see <see cref="SourceFor"/>).</param>
    public AslSession(TimerEngine engine, Action<string> log, CommandSource source = CommandSource.Asl)
    {
        _engine = engine;
        Source = source;
        _bridge = new AslTimerBridge(engine, source);
        Client = new AslHostClient(log);
    }

    /// <summary>The command source for an autosplitter file: WebAssembly modules (.wasm) or ASL scripts.</summary>
    public static CommandSource SourceFor(string path) =>
        path.EndsWith(".wasm", StringComparison.OrdinalIgnoreCase) ? CommandSource.Wasm : CommandSource.Asl;

    public CommandSource Source { get; }
    public bool IsWasm => Source == CommandSource.Wasm;

    public AslHostClient Client { get; }
    public double RefreshRate { get; private set; } = 1000 / 15d;
    public bool Started { get; private set; }

    public static string DefaultBaseDir(string fullPath)
    {
        string dir = Path.GetDirectoryName(fullPath)!;
        return Path.GetFileName(dir).Equals("Components", StringComparison.OrdinalIgnoreCase) ? Path.GetDirectoryName(dir)! : dir;
    }

    /// <summary>Paths like "Components/uhara10" that the script names in string literals (relative to the LiveSplit directory).</summary>
    public static IReadOnlyList<string> ReferencedComponentFiles(string scriptText) =>
        // "Components/x", "Components\\x" (escaped) or @"Components\x" (verbatim).
        [.. System.Text.RegularExpressions.Regex.Matches(scriptText, @"""(Components(?:/|\\\\|\\)[^""\r\n]+)""")
            .Select(m => m.Groups[1].Value.Replace("\\\\", "/").Replace('\\', '/'))
            .Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <summary>
    /// Chooses the LiveSplit directory (the script's working directory; LiveSplit runs scripts from its own folder).
    /// An explicit directory wins. Otherwise the candidates are: the parent of a "Components" folder holding the
    /// script, the script's folder and its ancestors, then <paramref name="knownDirs"/> (e.g. directories that worked
    /// before). The first candidate containing every "Components/…" file the script references is used. If none does,
    /// the default is kept and the missing files are reported.
    /// </summary>
    public static BaseDirResolution ResolveBaseDir(string scriptPath, string? explicitDir, IEnumerable<string>? knownDirs = null)
    {
        string full = Path.GetFullPath(scriptPath);
        var referenced = File.Exists(full) ? ReferencedComponentFiles(File.ReadAllText(full)) : [];
        string scriptDir = Path.GetDirectoryName(full)!;
        // Uhara settings XML is also found next to the script (UharaScriptSettings.CreateFromXml fallback).
        bool Beside(string r) => r.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) && File.Exists(Path.Combine(scriptDir, Path.GetFileName(r)));
        List<string> Missing(string dir) => [.. referenced.Where(r => !File.Exists(Path.Combine(dir, r)) && !Beside(r))];
        if (!string.IsNullOrWhiteSpace(explicitDir))
        {
            string dir = Path.GetFullPath(explicitDir);
            return new BaseDirResolution(dir, referenced, Missing(dir), "set explicitly");
        }
        var candidates = new List<string> { DefaultBaseDir(full) };
        for (string? d = Path.GetDirectoryName(full); d is not null && candidates.Count < 6; d = Path.GetDirectoryName(d)) candidates.Add(d);
        candidates.AddRange((knownDirs ?? []).Where(d => !string.IsNullOrWhiteSpace(d) && Directory.Exists(d)).Select(Path.GetFullPath));
        if (referenced.Count > 0)
            foreach (string c in candidates.Distinct())
                if (Missing(c).Count == 0)
                    return new BaseDirResolution(c, referenced, [], $"contains {string.Join(", ", referenced)}");
        return new BaseDirResolution(candidates[0], referenced, Missing(candidates[0]),
            referenced.Count == 0 ? "script folder (no Components files referenced)" : "no candidate directory contains all referenced files");
    }

    /// <summary>
    /// Parses and compiles the script in the host. The response carries <c>ok</c>, <c>error</c>, <c>diagnostics</c>,
    /// plus <c>baseDir</c>, <c>baseDirReason</c> and <c>missingFiles</c> from <see cref="ResolveBaseDir"/>.
    /// </summary>
    public JsonObject Load(string path, string? baseDir = null, IEnumerable<string>? knownDirs = null)
    {
        string full = Path.GetFullPath(path);
        var resolution = ResolveBaseDir(full, baseDir, knownDirs);
        var response = Client.Request(new JsonObject { ["op"] = "load", ["path"] = full, ["baseDir"] = resolution.BaseDir },
            TimeSpan.FromSeconds(120));
        response["baseDir"] = resolution.BaseDir;
        response["baseDirReason"] = resolution.Reason;
        response["missingFiles"] = new JsonArray(resolution.Missing.Select(m => (JsonNode)m).ToArray());
        BaseDir = resolution;
        return response;
    }

    public BaseDirResolution? BaseDir { get; private set; }

    /// <summary>
    /// Loads a WebAssembly module in the host with its saved settings map. Without <paramref name="fileAccess"/> the
    /// module sees no files except the (read-only) <paramref name="readableDirs"/>.
    /// </summary>
    public JsonObject LoadWasm(string path, JsonObject? settings, bool fileAccess, IEnumerable<string>? readableDirs = null) =>
        Client.Request(new JsonObject
        {
            ["op"] = "load", ["path"] = Path.GetFullPath(path), ["settings"] = settings?.DeepClone() ?? new JsonObject(),
            ["fileAccess"] = fileAccess,
            ["readableDirs"] = new JsonArray([.. (readableDirs ?? []).Select(d => (JsonNode)d)]),
        }, TimeSpan.FromSeconds(120));

    /// <summary>Sets a WebAssembly setting: a bool, a choice option key, text, or a file path (<paramref name="nativePath"/>).</summary>
    public JsonObject SetWasmSetting(string key, JsonNode value, bool nativePath = false) =>
        Client.Request(new JsonObject { ["op"] = "set-setting", ["key"] = key, ["value"] = value.DeepClone(), ["native"] = nativePath },
            TimeSpan.FromSeconds(10));

    /// <summary>Runtime diagnostics (WebAssembly: handles, memory, limits, processes, variables).</summary>
    public JsonObject Status() => Client.Request(new JsonObject { ["op"] = "status" }, TimeSpan.FromSeconds(10));

    /// <summary>Runs startup. <paramref name="strictLiveSplit"/> turns the null-safe string watcher fix off.</summary>
    public JsonObject Start(bool strictLiveSplit = false)
    {
        var start = Client.Request(new JsonObject
        {
            ["op"] = "runtime-start", ["segments"] = _engine.Run.Segments.Count, ["nullSafeStringWatchers"] = !strictLiveSplit,
        }, TimeSpan.FromSeconds(60));
        if ((bool?)start["ok"] == true)
        {
            Started = true;
            RefreshRate = (double?)start["refreshRate"] ?? RefreshRate;
        }
        return start;
    }

    public JsonObject Settings() => Client.Request(new JsonObject { ["op"] = "settings" }, TimeSpan.FromSeconds(10));

    public JsonObject SetSetting(string id, bool value, bool withParents = true) =>
        Client.Request(new JsonObject
        {
            ["op"] = "set-setting", ["id"] = id, ["value"] = value, ["withParents"] = withParents && value,
            ["basic"] = id is "start" or "split" or "reset",
        }, TimeSpan.FromSeconds(10));

    /// <summary>One lifecycle tick. Throws <see cref="AslHostException"/> if the host fails.</summary>
    public AslTick Tick()
    {
        var callbackErrors = new List<string>();
        foreach (string ev in _bridge.TakeExternalEvents())
        {
            if (IsWasm) continue; // modules have no timer callbacks; they read the state each tick
            var r = Client.Request(new JsonObject { ["op"] = "timer-event", ["event"] = ev }, TimeSpan.FromSeconds(10));
            if ((bool?)r["ok"] != true) callbackErrors.Add($"on{ev}: {r["error"]}");
        }
        var tick = Client.Request(new JsonObject { ["op"] = "tick", ["timer"] = _bridge.Snapshot() }, TimeSpan.FromSeconds(10));
        if ((bool?)tick["ok"] != true) throw new AslHostException($"tick failed: {tick["error"]}");
        var applied = _bridge.Apply(tick);
        RefreshRate = Math.Clamp((double?)tick["refreshRate"] ?? RefreshRate, 0.5, 1000);
        return new AslTick(tick, applied, callbackErrors);
    }

    /// <summary>Ticks at the script's refresh rate until cancelled or the host fails; <paramref name="onTick"/> sees every tick.</summary>
    public void RunLoop(CancellationToken stop, Action<AslTick> onTick, Action<Exception>? onFailure = null)
    {
        var clock = Stopwatch.StartNew();
        while (!stop.IsCancellationRequested)
        {
            var started = clock.Elapsed;
            try
            {
                var tick = Tick();
                onTick(tick);
                if (tick.Trapped)
                {
                    // A trapped WebAssembly module never runs again (as upstream); stop so its resources are released.
                    onFailure?.Invoke(new AslHostException(tick.Errors.FirstOrDefault() ?? "The auto splitter stopped."));
                    return;
                }
            }
            catch (AslHostException ex)
            {
                onFailure?.Invoke(ex);
                return;
            }
            var remaining = TimeSpan.FromMilliseconds(1000 / RefreshRate) - (clock.Elapsed - started);
            if (remaining > TimeSpan.Zero) stop.WaitHandle.WaitOne(remaining);
        }
    }

    /// <summary>Runs exit/shutdown in the script; tolerates a host that has already stopped.</summary>
    public string? Stop()
    {
        if (!Started) return null;
        Started = false;
        try
        {
            var end = Client.Request(new JsonObject { ["op"] = "runtime-stop" }, TimeSpan.FromSeconds(30));
            return (bool?)end["ok"] == true ? null : (string?)end["error"];
        }
        catch (AslHostException ex)
        {
            return ex.Message;
        }
    }

    public void Dispose() => Client.Dispose();
}
