using System.Diagnostics;
using System.Text.Json.Nodes;
using LinuxSplit.Compat;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("linuxsplit")]

namespace LinuxSplit.Asl;

/// <summary>
/// The isolated ASL script host: a child process (<c>LinuxSplit.Probe asl-host</c>) that parses, compiles and runs
/// one script. It talks JSON lines over stdin/stdout. Script output written to Console goes to stderr so it cannot
/// corrupt the protocol. A crash, hang or exception in script code only affects this process; the client enforces
/// timeouts and kills it.
/// Requests: <c>{"op":"load","path":..,"baseDir":..,"emit":true}</c>, <c>{"op":"run","action":"startup"}</c>,
/// <c>{"op":"settings"}</c>, <c>{"op":"vars"}</c>, <c>{"op":"sandbox"}</c>, <c>{"op":"exit"}</c>.
/// Responses: one object with <c>"ok"</c>; <c>{"event":"log",..}</c> lines may come first.
/// </summary>
internal static class AslHostServer
{
    internal static int Run()
    {
        // Ctrl+C in a terminal signals the whole process group. The client decides when to stop (it runs exit and
        // shutdown first), so the host ignores SIGINT and ends on the exit op or when its stdin closes.
        using var sigint = System.Runtime.InteropServices.PosixSignalRegistration.Create(
            System.Runtime.InteropServices.PosixSignal.SIGINT, context => context.Cancel = true);
        var protocol = new StreamWriter(Console.OpenStandardOutput()) { AutoFlush = true, NewLine = "\n" };
        Console.SetOut(Console.Error);
        string sandbox = AslSandbox.Apply();
        void Send(JsonObject message) => protocol.WriteLine(message.ToJsonString());
        HelperAssemblies.Resolver = UharaHelper.Resolve; // Native Uhara 10 (Phase 1.7); other helpers are refused.
        ScriptEnvironment.LogSink = message => Send(new JsonObject { ["event"] = "log", ["message"] = message });

        AslCompiledScript? script = null;
        AslRuntime? runtime = null;
        LinuxSplit.Wasm.WasmRuntime? wasm = null; // a WebAssembly autosplitter instead of a script (Phase 5)
        void Log(string message) => Send(new JsonObject { ["event"] = "log", ["message"] = message });
        string? line;
        while ((line = Console.In.ReadLine()) is not null)
        {
            JsonObject response;
            try
            {
                var request = JsonNode.Parse(line)!.AsObject();
                string op = (string?)request["op"] ?? "";
                if (op == "exit") break;
                if (op == "load")
                {
                    wasm?.Dispose();
                    wasm = null;
                }
                if (op == "load" && LinuxSplit.Wasm.WasmHost.IsWasm((string?)request["path"]))
                {
                    script = null;
                    runtime = null;
                    response = LinuxSplit.Wasm.WasmHost.Load(request, Log, out wasm);
                }
                else if (wasm is not null && op is "runtime-start" or "tick" or "timer-event" or "runtime-stop" or "settings" or "set-setting" or "status")
                {
                    response = op switch
                    {
                        "runtime-start" => LinuxSplit.Wasm.WasmHost.Start(request, wasm),
                        "tick" => LinuxSplit.Wasm.WasmHost.Tick(request, wasm),
                        "settings" => LinuxSplit.Wasm.WasmHost.Settings(wasm),
                        "set-setting" => LinuxSplit.Wasm.WasmHost.SetSetting(request, wasm),
                        "status" => LinuxSplit.Wasm.WasmHost.Status(wasm),
                        _ => new JsonObject { ["ok"] = true }, // timer-event: modules read the timer state instead
                    };
                    if (op == "runtime-stop")
                    {
                        wasm.Dispose(); // releases the engine, memory, handles and attached processes
                        wasm = null;
                    }
                }
                else response = op switch
                {
                    "load" => Load(request, ref script, ref runtime),
                    "runtime-start" => StartRuntime(request, script, ref runtime),
                    "tick" => Tick(request, runtime),
                    "timer-event" => TimerEvent(request, runtime),
                    "runtime-stop" => StopRuntime(ref runtime),
                    "run" => RunAction(script, (string?)request["action"] ?? ""),
                    "settings" => Settings(script),
                    "set-setting" => SetSetting(request, script),
                    "vars" => Vars(script),
                    "sandbox" => new JsonObject
                    {
                        ["ok"] = true, ["applied"] = sandbox, ["status"] = AslSandbox.Status(),
                        ["processVmWritevErrno"] = AslSandbox.ProbeProcessVmWritev(),
                    },
                    _ => Fail($"Unknown op '{op}'."),
                };
            }
            catch (Exception ex)
            {
                response = Fail($"{ex.GetType().Name}: {ex.Message}");
            }
            Send(response);
        }
        wasm?.Dispose();
        return 0;
    }

    private static JsonObject Fail(string error) => new() { ["ok"] = false, ["error"] = error };

    private static JsonObject Load(JsonObject request, ref AslCompiledScript? script, ref AslRuntime? runtime)
    {
        script = null;
        runtime = null;
        string path = (string)request["path"]!;
        string text = File.ReadAllText(path);
        var parse = AslParser.Parse(text);
        var response = new JsonObject
        {
            ["parse"] = new JsonArray(parse.Diagnostics.Select(d => (JsonNode)d.ToString()).ToArray()),
        };
        if (parse.Script is null)
        {
            response["ok"] = false;
            response["error"] = "parse failed";
            return response;
        }
        if ((string?)request["baseDir"] is { Length: > 0 } baseDir) Directory.SetCurrentDirectory(baseDir);
        bool emit = (bool?)request["emit"] ?? true;
        var sw = Stopwatch.StartNew();
        var result = AslCompiler.Compile(parse.Script, path, emit);
        response["ok"] = result.Success || (!emit && !result.Errors.Any());
        response["milliseconds"] = sw.ElapsedMilliseconds;
        response["redirectedHelperLoads"] = result.RedirectedHelperLoads;
        response["diagnostics"] = new JsonArray(result.Diagnostics.Select(d => (JsonNode)new JsonObject
        {
            ["error"] = d.IsError, ["code"] = d.Code, ["message"] = d.Message, ["action"] = d.Action,
            ["line"] = d.Line, ["column"] = d.Column,
        }).ToArray());
        response["actions"] = new JsonArray(parse.Script.Actions.Values.Where(a => !a.IsEmpty)
            .Select(a => (JsonNode)AslCompiler.Name(a.Kind)).ToArray());
        script = result.Script;
        return response;
    }

    private static JsonObject StartRuntime(JsonObject request, AslCompiledScript? script, ref AslRuntime? runtime)
    {
        if (script is null) return Fail("No script is loaded.");
        ScriptEnvironment.NullSafeStringWatchers = (bool?)request["nullSafeStringWatchers"] ?? true; // default since live test #4
        runtime = new AslRuntime(script, new LinuxGameConnector(), (int?)request["segments"] ?? 1);
        try
        {
            runtime.Startup();
        }
        catch (AslRuntimeException ex)
        {
            runtime = null;
            var fail = Fail(ex.Message);
            fail["line"] = ex.ScriptLine;
            return fail;
        }
        return new JsonObject
        {
            ["ok"] = true, ["refreshRate"] = script.RefreshRate, ["usesGameTime"] = runtime.UsesGameTime,
            ["nullSafeStringWatchers"] = ScriptEnvironment.NullSafeStringWatchers,
        };
    }

    /// <summary>
    /// One lifecycle tick. An optional <c>timer</c> object is the authoritative timer state:
    /// phase, splitIndex, segments, timingMethod, gameTimePaused, gameTimeInitialized, realMs, gameMs.
    /// </summary>
    private static JsonObject Tick(JsonObject request, AslRuntime? runtime)
    {
        if (runtime is null) return Fail("The runtime has not been started.");
        if (request["timer"] is JsonObject t)
        {
            runtime.Sync(Enum.Parse<LiveSplit.Model.TimerPhase>((string)t["phase"]!), (int)t["splitIndex"]!, (int)t["segments"]!,
                Enum.Parse<LiveSplit.Model.TimingMethod>((string)t["timingMethod"]!), (bool)t["gameTimePaused"]!,
                (bool)t["gameTimeInitialized"]!,
                (double?)t["realMs"] is { } real ? TimeSpan.FromMilliseconds(real) : null,
                (double?)t["gameMs"] is { } game ? TimeSpan.FromMilliseconds(game) : null,
                (bool?)t["automaticSplitting"] ?? true);
        }
        var result = runtime.Tick();
        var timer = runtime.Timer;
        var changes = new JsonObject();
        foreach (var (key, value) in result.Changes) changes[key] = value;
        return new JsonObject
        {
            ["ok"] = true,
            ["attached"] = result.Attached,
            ["pid"] = runtime.Pid,
            ["version"] = runtime.Version,
            ["refreshRate"] = runtime.RefreshRate,
            ["phase"] = timer.CurrentPhase.ToString(),
            ["splitIndex"] = timer.CurrentSplitIndex,
            ["gameTimePaused"] = timer.IsGameTimePaused,
            ["events"] = new JsonArray(result.Events.Select(e => (JsonNode)e).ToArray()),
            ["commands"] = new JsonArray(result.Commands.Select(c => (JsonNode)new JsonObject { ["cmd"] = c.Command, ["value"] = c.Value }).ToArray()),
            ["errors"] = new JsonArray(result.Errors.Select(e => (JsonNode)e).ToArray()),
            ["changes"] = changes,
        };
    }

    private static JsonObject TimerEvent(JsonObject request, AslRuntime? runtime)
    {
        if (runtime is null) return Fail("The runtime has not been started.");
        try
        {
            runtime.ExternalEvent((string?)request["event"] ?? "");
            return new JsonObject { ["ok"] = true };
        }
        catch (AslRuntimeException ex)
        {
            return Fail(ex.Message);
        }
    }

    private static JsonObject StopRuntime(ref AslRuntime? runtime)
    {
        if (runtime is null) return new JsonObject { ["ok"] = true };
        var r = runtime;
        runtime = null;
        try
        {
            r.Shutdown();
            return new JsonObject { ["ok"] = true };
        }
        catch (AslRuntimeException ex)
        {
            return Fail(ex.Message);
        }
    }

    private static JsonObject RunAction(AslCompiledScript? script, string actionName)
    {
        if (script is null) return Fail("No script is loaded.");
        var found = Enum.GetValues<AslActionKind>().Cast<AslActionKind?>().FirstOrDefault(k => AslCompiler.Name(k!.Value) == actionName);
        if (found is not AslActionKind kind) return Fail($"Unknown action '{actionName}'.");
        try
        {
            object? result = script.Run(kind);
            return new JsonObject
            {
                ["ok"] = true,
                ["result"] = result?.ToString(),
                ["resultType"] = result?.GetType().FullName,
                ["version"] = script.Version,
                ["refreshRate"] = script.RefreshRate,
            };
        }
        catch (AslRuntimeException ex)
        {
            var fail = Fail(ex.Message);
            fail["exception"] = ex.InnerException!.GetType().FullName;
            fail["line"] = ex.ScriptLine;
            return fail;
        }
    }

    private static JsonObject Settings(AslCompiledScript? script)
    {
        if (script is null) return Fail("No script is loaded.");
        return new JsonObject
        {
            ["ok"] = true,
            ["basic"] = new JsonArray(script.Settings.BasicSettings.Keys.Select(k => (JsonNode)k).ToArray()),
            ["settings"] = new JsonArray(script.Settings.OrderedSettings.Select(s => (JsonNode)new JsonObject
            {
                ["id"] = s.Id, ["label"] = s.Label, ["default"] = s.DefaultValue, ["value"] = s.Value,
                ["parent"] = s.Parent, ["toolTip"] = s.ToolTip,
            }).ToArray()),
        };
    }

    /// <summary>
    /// Changes one setting (what LiveSplit's settings tree does). With <c>withParents</c>, enabling also enables
    /// every ancestor, because a setting only reads as true when all its parents are on. Basic settings
    /// ("start", "split", "reset") are addressed with <c>basic: true</c>.
    /// </summary>
    private static JsonObject SetSetting(JsonObject request, AslCompiledScript? script)
    {
        if (script is null) return Fail("No script is loaded.");
        string id = (string?)request["id"] ?? "";
        bool value = (bool?)request["value"] ?? true;
        var all = (bool?)request["basic"] == true ? script.Settings.BasicSettings : script.Settings.Settings;
        if (!all.TryGetValue(id, out var setting)) return Fail($"No setting \"{id}\".");
        var changed = new JsonArray();
        for (var s = setting; s is not null; s = value && (bool?)request["withParents"] == true && s.Parent is { } p ? all[p] : null)
        {
            if (s.Value != value) changed.Add(s.Id);
            s.Value = value;
        }
        return new JsonObject { ["ok"] = true, ["changed"] = changed, ["effective"] = (bool?)request["basic"] == true ? value : script.Settings.GetSettingValue(id) };
    }

    private static JsonObject Vars(AslCompiledScript? script)
    {
        if (script is null) return Fail("No script is loaded.");
        var vars = new JsonObject();
        foreach (var (key, value) in script.Vars) vars[key] = value?.ToString();
        return new JsonObject { ["ok"] = true, ["vars"] = vars };
    }
}

public sealed class AslHostException(string message) : Exception(message);

/// <summary>Starts and talks to an <see cref="AslHostServer"/> child process.</summary>
public sealed class AslHostClient : IDisposable
{
    private readonly Process _process;
    private readonly Action<string> _log;
    private readonly SemaphoreSlim _gate = new(1, 1); // one request/response exchange at a time
    private readonly System.Collections.Concurrent.BlockingCollection<string?> _responses = new();
    private static readonly bool Trace = Environment.GetEnvironmentVariable("LINUXSPLIT_TRACE_IPC") == "1";
    private volatile bool _disposed;

    public AslHostClient(Action<string>? log = null)
    {
        _log = log ?? (m => Console.Error.WriteLine("[asl] " + m));
        string self = Environment.ProcessPath ?? throw new AslHostException("Cannot locate the LinuxSplit executable.");
        var start = new ProcessStartInfo(self)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        if (Path.GetFileNameWithoutExtension(self) == "dotnet")
            start.ArgumentList.Add(typeof(AslHostClient).Assembly.Location);
        start.ArgumentList.Add("asl-host");
        start.Environment["DOTNET_EnableDiagnostics"] = "0"; // No debugger/profiler IPC or perf maps in the host.
        _process = Process.Start(start) ?? throw new AslHostException("Could not start the ASL host.");
        _process.ErrorDataReceived += (_, e) => { if (e.Data is not null) _log("host stderr: " + e.Data); };
        _process.BeginErrorReadLine();
        new Thread(ReadResponses) { IsBackground = true, Name = "asl-host-reader" }.Start();
    }

    /// <summary>
    /// Reads the host's stdout on a dedicated thread: log events go to the log callback (in order, as they arrive),
    /// every other line is a response and is queued for the request that waits for it. A null marks end of stream.
    /// </summary>
    private void ReadResponses()
    {
        try
        {
            string? line;
            while ((line = _process.StandardOutput.ReadLine()) is not null)
            {
                if (line.StartsWith("{\"event\":\"log\"", StringComparison.Ordinal))
                {
                    try { _log((string?)JsonNode.Parse(line)!["message"] ?? ""); }
                    catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException) { }
                    continue;
                }
                _responses.Add(line);
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
        _responses.Add(null);
    }

    public int ProcessId => _process.Id;
    public bool HasExited => _process.HasExited;

    /// <summary>Sends one request and waits for its response. On timeout the host is killed.</summary>
    /// <summary>
    /// Sends one request and waits for its response. Thread-safe: requests from several threads (the tick loop and
    /// the UI) are serialised, because the protocol is one request, then one response, on a single pipe. Waiting for
    /// the pipe counts against <paramref name="timeout"/>. If the host does not answer in time it is killed (so a late
    /// answer can never be taken as the response to a later request); a dead host gives <see cref="AslHostException"/>.
    /// </summary>
    public JsonObject Request(JsonObject request, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        if (!_gate.Wait(timeout))
            throw new AslHostException($"The ASL host is busy: '{request["op"]}' could not be sent within {timeout.TotalSeconds:0.#} s.");
        try
        {
            if (_disposed) throw new AslHostException("The ASL host has been shut down.");
            if (_process.HasExited) throw new AslHostException($"The ASL host has exited (code {_process.ExitCode}).");
            try
            {
                if (Trace) Console.Error.WriteLine($"[ipc {Environment.CurrentManagedThreadId}] -> {request.ToJsonString()[..Math.Min(80, request.ToJsonString().Length)]}");
                _process.StandardInput.WriteLine(request.ToJsonString());
                _process.StandardInput.Flush();
            }
            catch (IOException ex)
            {
                throw new AslHostException($"The ASL host is not accepting requests ({ex.Message}).");
            }
            // The response comes from the reader thread; waiting here needs no thread-pool thread, so heavy pool use
            // elsewhere (UI tasks waiting for this pipe) cannot starve the exchange.
            var remaining = deadline - DateTime.UtcNow;
            if (remaining <= TimeSpan.Zero || !_responses.TryTake(out string? line, remaining))
            {
                Kill();
                throw new AslHostException($"The ASL host did not answer '{request["op"]}' within {timeout.TotalSeconds:0.#} s and was stopped.");
            }
            if (line is null)
            {
                _responses.Add(null); // keep the end-of-stream marker for later callers
                _process.WaitForExit(2000);
                throw new AslHostException($"The ASL host exited unexpectedly (code {(_process.HasExited ? _process.ExitCode : -1)}).");
            }
            if (Trace) Console.Error.WriteLine($"[ipc {Environment.CurrentManagedThreadId}] <- {line[..Math.Min(80, line.Length)]}");
            return JsonNode.Parse(line)!.AsObject();
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Kill()
    {
        try { if (!_process.HasExited) _process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
        _process.WaitForExit(5000);
    }

    public void Dispose()
    {
        // Wait briefly for an in-flight request; the exit message must not interleave with it.
        bool gated = _gate.Wait(TimeSpan.FromSeconds(5));
        _disposed = true;
        try
        {
            if (!gated) Kill();
            else if (!_process.HasExited)
            {
                _process.StandardInput.WriteLine("{\"op\":\"exit\"}");
                _process.StandardInput.Flush();
                if (!_process.WaitForExit(3000)) Kill();
            }
        }
        catch (IOException) { Kill(); }
        finally
        {
            if (gated) _gate.Release();
        }
        _process.Dispose();
    }
}
