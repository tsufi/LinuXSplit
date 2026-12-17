using System.Text.Json.Nodes;

namespace LinuxSplit.Wasm;

/// <summary>
/// The WebAssembly side of the isolated host protocol (same ops as ASL, chosen by the ".wasm" extension on load):
/// <list type="bullet">
/// <item><c>load</c>: path, <c>settings</c> (initial settings map), <c>fileAccess</c>, <c>readableDirs</c>.</item>
/// <item><c>runtime-start</c>: segments → refreshRate (the module's tick rate).</item>
/// <item><c>tick</c>: timer snapshot → attached, pid, process, events, commands, errors, variables, trapped.</item>
/// <item><c>settings</c> → widgets with current values; <c>set-setting</c>: key + value (bool or string;
/// <c>native: true</c> converts a file path to its WASI form).</item>
/// <item><c>status</c> → diagnostics (handles, memory, limits, processes).</item>
/// </list>
/// </summary>
internal static class WasmHost
{
    private static JsonObject Fail(string error) => new() { ["ok"] = false, ["error"] = error };

    public static bool IsWasm(string? path) => path is not null && path.EndsWith(".wasm", StringComparison.OrdinalIgnoreCase);

    public static JsonObject Load(JsonObject request, Action<string> log, out WasmRuntime? runtime)
    {
        runtime = null;
        string path = (string)request["path"]!;
        var info = new FileInfo(path);
        if (!info.Exists) return Fail($"File not found: {path}");
        if (info.Length > 64L * 1024 * 1024) return Fail("The module is larger than 64 MiB.");
        var limits = new WasmLimits
        {
            FileAccess = (bool?)request["fileAccess"] == true,
            ReadableDirectories = [.. request["readableDirs"]?.AsArray().Select(n => (string?)n).OfType<string>() ?? []],
        };
        try
        {
            runtime = new WasmRuntime(File.ReadAllBytes(path), Path.GetFileName(path),
                WasmSettingsMap.FromJson(request["settings"] as JsonObject), limits, log);
        }
        catch (WasmLoadException ex)
        {
            return Fail(ex.Message);
        }
        return new JsonObject
        {
            ["ok"] = true, ["kind"] = "wasm", ["usesWasi"] = runtime.UsesWasi, ["opensFiles"] = runtime.OpensFiles,
            ["fileAccess"] = limits.FileAccess,
        };
    }

    public static JsonObject Start(JsonObject request, WasmRuntime runtime)
    {
        runtime.Timer.SetSegments((int?)request["segments"] ?? 1);
        return new JsonObject { ["ok"] = true, ["refreshRate"] = runtime.TickRate, ["usesGameTime"] = true };
    }

    public static JsonObject Tick(JsonObject request, WasmRuntime runtime)
    {
        if (request["timer"] is JsonObject t) runtime.Timer.Sync(t);
        var r = runtime.Tick();
        var variables = new JsonObject();
        foreach (var (k, v) in r.Variables) variables[k] = v;
        return new JsonObject
        {
            ["ok"] = true,
            ["attached"] = r.Attached,
            ["pid"] = r.Pid,
            ["process"] = r.ProcessName,
            ["version"] = "",
            ["refreshRate"] = runtime.TickRate,
            ["phase"] = runtime.Timer.State.ToString(),
            ["splitIndex"] = runtime.Timer.SplitIndex,
            ["gameTimePaused"] = runtime.Timer.GameTimePaused,
            ["events"] = new JsonArray([.. r.Events.Select(e => (JsonNode)e)]),
            ["commands"] = new JsonArray([.. r.Commands.Select(c => (JsonNode)new JsonObject { ["cmd"] = c.Command, ["value"] = c.Value })]),
            ["errors"] = new JsonArray([.. r.Errors.Select(e => (JsonNode)e)]),
            ["changes"] = new JsonObject(),
            ["variables"] = variables,
            ["trapped"] = r.Trapped,
        };
    }

    public static JsonObject Settings(WasmRuntime runtime) => new()
    {
        ["ok"] = true,
        ["kind"] = "wasm",
        ["widgets"] = new JsonArray([.. runtime.Widgets.Select(w => (JsonNode)w.ToJson(runtime.Settings))]),
        ["values"] = runtime.Settings.ToJson(),
    };

    public static JsonObject SetSetting(JsonObject request, WasmRuntime runtime)
    {
        string key = (string?)request["key"] ?? (string?)request["id"] ?? "";
        var widget = runtime.Widgets.LastOrDefault(w => w.Key == key);
        if (widget is null) return Fail($"No setting \"{key}\".");
        var node = request["value"];
        WasmSettingValue value;
        switch (widget.Kind)
        {
            case WasmWidgetKind.Bool when node is JsonValue b && b.TryGetValue(out bool flag):
                value = new WasmSettingValue.Bool(flag);
                break;
            case WasmWidgetKind.Choice when node is JsonValue v && v.TryGetValue(out string? option):
                if (!widget.Options.Any(o => o.Key == option)) return Fail($"\"{option}\" is not an option of \"{key}\".");
                value = new WasmSettingValue.String(option);
                break;
            case WasmWidgetKind.TextInput when node is JsonValue v && v.TryGetValue(out string? text):
                value = new WasmSettingValue.String(text);
                break;
            case WasmWidgetKind.FileSelect when node is JsonValue v && v.TryGetValue(out string? file):
                string? wasi = (bool?)request["native"] == true ? (file.Length == 0 ? "" : WasiPath.FromNative(file)) : file;
                if (wasi is null) return Fail("File paths must be absolute.");
                value = new WasmSettingValue.String(wasi);
                break;
            case WasmWidgetKind.Title:
                return Fail($"\"{key}\" is a title, not a setting.");
            default:
                return Fail($"Wrong value type for \"{key}\".");
        }
        runtime.SetSetting(key, value);
        return new JsonObject { ["ok"] = true, ["key"] = key, ["value"] = value.ToJson() };
    }

    public static JsonObject Status(WasmRuntime runtime) => new()
    {
        ["ok"] = true,
        ["kind"] = "wasm",
        ["tickRate"] = runtime.TickRate,
        ["trapped"] = runtime.Trapped,
        ["trap"] = runtime.TrapMessage,
        ["handles"] = runtime.HandleCount,
        ["memoryBytes"] = runtime.MemoryBytes,
        ["memoryLimit"] = runtime.Limits.MemoryBytes,
        ["callLimitMs"] = runtime.Limits.CallTime.TotalMilliseconds,
        ["usesWasi"] = runtime.UsesWasi,
        ["opensFiles"] = runtime.OpensFiles,
        ["fileAccess"] = runtime.Limits.FileAccess,
        ["readableDirs"] = new JsonArray([.. runtime.Limits.ReadableDirectories.Select(d => (JsonNode)d)]),
        ["processes"] = new JsonArray([.. runtime.AttachedProcesses.Select(p => (JsonNode)new JsonObject { ["pid"] = p.Pid, ["name"] = p.Name })]),
        ["variables"] = new JsonObject([.. runtime.Variables.Select(kv => KeyValuePair.Create(kv.Key, (JsonNode?)kv.Value))]),
    };
}
