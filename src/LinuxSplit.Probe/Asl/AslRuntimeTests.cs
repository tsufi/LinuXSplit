using System.Text.Json.Nodes;
using LinuxSplit.Compat;
using LiveSplit.Model;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace LinuxSplit.Asl;

/// <summary>
/// Phase 1.9 self-tests: the ASL lifecycle (controlled fake game), the PE version reader, /proc module discovery and
/// attaching to a real process from the isolated host.
/// </summary>
internal static class AslRuntimeTests
{
    private static readonly List<string> Failures = [];

    private static void Check(bool condition, string message)
    {
        if (!condition) Failures.Add(message);
    }

    internal static int SelfTest()
    {
        Failures.Clear();
        try
        {
            Lifecycle();
            RefusedCommandsRaiseNoEvents();
            UharaNullStringLifecycle();
            ErrorThrottle();
            PeVersion();
            ProcModules();
            HostAttach();
            SessionConcurrency();
            BusyHost();
            BaseDirResolution();
        }
        catch (Exception ex)
        {
            Failures.Add($"unexpected {ex}");
        }
        finally
        {
            string dir = Path.Combine(Path.GetTempPath(), $"linuxsplit-selftest-{Environment.ProcessId}");
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
        if (Failures.Count > 0)
        {
            foreach (var failure in Failures) Console.Error.WriteLine($"FAIL: ASL runtime: {failure}");
            return 3;
        }
        Console.WriteLine("PASS: ASL lifecycle (attach, init with old==current, version state switch, update/start/split/reset/" +
            "isLoading order, update false, on* events, errors continue, exit/re-attach, shutdown), PE version resource, " +
            "/proc PE modules, host attaching to a live process.");
        return 0;
    }

    private sealed class FakeConnector : IGameConnector
    {
        public IGameMemory? Next;
        public IGameMemory? Connect(string aslProcessName) => Next is { HasExited: false } m && m.ProcessName == aslProcessName ? m : null;
    }

    private const string LifecycleScript = """
        state("fake") { int value : 0x10; }
        state("fake", "v2") { int value : 0x14; }
        startup { vars.log = new List<string>(); vars.forceVersion = ""; vars.throwInUpdate = false; }
        init
        {
            vars.log.Add("init " + current.value);
            current.initMarker = 1;
            vars.sameObject = old.initMarker == 1;
            version = vars.forceVersion;
        }
        update
        {
            vars.log.Add("update " + old.value + "->" + current.value);
            if (vars.throwInUpdate) throw new Exception("boom");
            if (current.value == 99) return false;
        }
        start { return old.value == 0 && current.value == 1; }
        split { return current.value > old.value; }
        reset { return current.value == 0 && old.value > 0; }
        isLoading { return current.value == 5; }
        onStart { vars.log.Add("onStart"); }
        onSplit { vars.log.Add("onSplit"); }
        onReset { vars.log.Add("onReset"); }
        exit { vars.log.Add("exit"); }
        shutdown { vars.log.Add("shutdown"); }
        """;

    private static void Lifecycle()
    {
        var compiled = AslCompilerTests.CompileText(LifecycleScript, "lifecycle.asl");
        Check(compiled.Success, "lifecycle fixture compiles: " + string.Join("; ", compiled.Errors));
        if (compiled.Script is not { } script) return;
        var connector = new FakeConnector();
        var runtime = new AslRuntime(script, connector, segmentCount: 3);
        runtime.Startup();
        var vars = (IDictionary<string, object?>)script.Vars;
        var log = (List<string>)vars["log"]!;
        var mem = new AslCompilerTests.FakeMemory(0x10000, new byte[4096]);
        void Set(int value) => BitConverter.TryWriteBytes(mem.Bytes.AsSpan(0x10), value);
        string Cmds(AslTickResult r) => string.Join(",", r.Commands.Select(c => c.Command));

        var t = runtime.Tick();
        Check(!t.Attached && t.Events.Count == 0, "no process: nothing happens");
        connector.Next = mem;
        t = runtime.Tick();
        Check(t.Attached && t.Events.Any(e => e.StartsWith("attached to fake")) && t.Events.Any(e => e.StartsWith("init completed")),
            $"attach runs init in the same tick ({string.Join("; ", t.Events)})");
        Check(Equals(vars["sameObject"], true), "init sees old and current as the same object");
        t = runtime.Tick();
        Check(Cmds(t) == "" && log[^1] == "update 0->0", "update without timer commands");
        Set(1);
        t = runtime.Tick();
        Check(Cmds(t) == "start" && runtime.Timer.CurrentPhase == TimerPhase.Running && log[^1] == "onStart", $"start → onStart ({Cmds(t)})");
        Set(2);
        t = runtime.Tick();
        Check(Cmds(t) == "init-game-time,split" && runtime.Timer.CurrentSplitIndex == 1 && log[^1] == "onSplit", $"game time initialised, split ({Cmds(t)})");
        Set(5);
        t = runtime.Tick();
        Check(Cmds(t) == "pause-game-time,split" && runtime.Timer.IsGameTimePaused, $"isLoading before split ({Cmds(t)})");
        Set(99);
        t = runtime.Tick();
        Check(Cmds(t) == "", $"update returning false stops the tick ({Cmds(t)})");
        Set(0);
        t = runtime.Tick();
        Check(Cmds(t) == "resume-game-time,reset" && runtime.Timer.CurrentPhase == TimerPhase.NotRunning && !runtime.Timer.IsGameTimePaused &&
            log.Contains("onReset"), $"isLoading (resume) runs before reset → onReset ({Cmds(t)})");
        Set(1);
        script.Settings.BasicSettings["start"].Value = false;
        t = runtime.Tick();
        Check(Cmds(t) == "" && runtime.Timer.CurrentPhase == TimerPhase.NotRunning, "disabled start setting is respected");
        script.Settings.BasicSettings["start"].Value = true;

        vars["throwInUpdate"] = true;
        t = runtime.Tick();
        Check(t.Errors.Count == 1 && t.Errors[0].Contains("boom") && t.Errors[0].Contains("script line"), $"script errors are reported ({string.Join("; ", t.Errors)})");
        vars["throwInUpdate"] = false;
        t = runtime.Tick();
        Check(t.Errors.Count == 0 && t.Attached, "the next tick continues after an error");

        runtime.ExternalEvent("split");
        Check(log[^1] == "onSplit", "external timer events run the on* action");

        mem.HasExited = true;
        t = runtime.Tick();
        Check(!t.Attached && log[^1] == "exit" && t.Events.Any(e => e.Contains("exited")), "game exit runs exit and detaches");

        var mem2 = new AslCompilerTests.FakeMemory(0x10000, new byte[4096]);
        BitConverter.TryWriteBytes(mem2.Bytes.AsSpan(0x14), 7);
        vars["forceVersion"] = "v2";
        connector.Next = mem2;
        t = runtime.Tick();
        Check(t.Attached && script.Version == "v2" && Equals(((IDictionary<string, object?>)script.Current)["value"], 7) &&
            runtime.State?.Version == "v2", "re-attach; init's version selects the matching state descriptor");
        runtime.Shutdown();
        Check(log.TakeLast(2).SequenceEqual(["exit", "shutdown"]), "shutdown runs exit then shutdown");
    }

    /// <summary>
    /// Regression for the first live RE9 test: a Uhara string watcher with SetZeroOrNull whose pointer chain is null
    /// (RE9's SwitchGameSceneName on the title screen) makes every update throw at <c>vars.Uhara.Update()</c>, exactly
    /// like LiveSplit + Uhara 10. Watchers before it are still updated, the rest of update is skipped, the next ticks
    /// keep running, and once the chain is valid the ticks complete.
    /// </summary>
    private static void UharaNullStringLifecycle()
    {
        var previous = HelperAssemblies.Resolver;
        HelperAssemblies.Resolver = UharaHelper.Resolve;
        try
        {
            string helper = AslCompilerTests.FakeHelper("10.0.0.0");
            var compiled = AslCompilerTests.CompileText("""
                state("fake") {}
                startup { Assembly.Load(File.ReadAllBytes(vars.helperPath)).CreateInstance("Main"); vars.after = 0; }
                init
                {
                    vars.Resolver.Watch<int>("Value", (IntPtr)0x10010);
                    vars.Resolver.WatchString("Switch", (IntPtr)0x10020, 0x20, 0x14);
                    vars.Uhara["Switch"].FailAction = MemoryWatcher.ReadFailAction.SetZeroOrNull;
                }
                update
                {
                    vars.Uhara.Update();
                    vars.after = vars.after + 1;
                    current.Scene = string.IsNullOrEmpty(current.Switch) ? "none" : current.Switch;
                }
                """, "uhara-null.asl");
            if (compiled.Script is not { } script)
            {
                Check(false, "fixture compiles: " + string.Join("; ", compiled.Errors));
                return;
            }
            var vars = (IDictionary<string, object?>)script.Vars;
            vars["helperPath"] = helper;
            var mem = new AslCompilerTests.FakeMemory(0x10000, new byte[4096]);
            BitConverter.TryWriteBytes(mem.Bytes.AsSpan(0x10), 5);
            BitConverter.TryWriteBytes(mem.Bytes.AsSpan(0x20), 0x10100L);       // manager object; +0x20 is null
            var runtime = new AslRuntime(script, new FakeConnector { Next = mem });
            runtime.Startup();
            runtime.Tick();                        // attach + init
            var first = runtime.Tick();            // first failed read: initial update, no throw
            var second = runtime.Tick();           // null.Equals → throws, as in LiveSplit
            var third = runtime.Tick();
            var current = (IDictionary<string, object?>)script.Current;
            Check(first.Errors.Count == 0 && Equals(vars["after"], 1), "first failing read is the watcher's initial update");
            Check(second.Errors.Count == 1 && second.Errors[0].Contains("Uhara watcher \"Switch\"") && second.Errors[0].Contains("= null") &&
                third.Errors.SequenceEqual(second.Errors) && Equals(vars["after"], 1) && Equals(current["Value"], 5),
                $"each later tick aborts update at Uhara.Update with a diagnosis; earlier watchers still updated ({string.Join("; ", second.Errors)})");

            ScriptEnvironment.NullSafeStringWatchers = true;   // opt-in compatibility fix
            var nullSafe = runtime.Tick();
            Check(nullSafe.Errors.Count == 0 && Equals(vars["after"], 2) && Equals(current["Scene"], "none") && current["Switch"] is null,
                $"with null-safe string watchers the update completes and sees null ({string.Join("; ", nullSafe.Errors)})");
            ScriptEnvironment.NullSafeStringWatchers = false;

            BitConverter.TryWriteBytes(mem.Bytes.AsSpan(0x120), 0x10200L);    // the chain becomes valid
            System.Text.Encoding.Unicode.GetBytes("Chap1_00\0").CopyTo(mem.Bytes, 0x214);
            var recovered = runtime.Tick();
            Check(recovered.Errors.Count == 0 && Equals(current["Scene"], "Chap1_00") && Equals(vars["after"], 3),
                $"update completes again once the pointer is valid ({string.Join("; ", recovered.Errors)})");
        }
        finally
        {
            HelperAssemblies.Resolver = previous;
            ScriptEnvironment.NullSafeStringWatchers = false;
        }
    }

    private static void ErrorThrottle()
    {
        var t = new AslRunCommand.ErrorThrottle();
        var s = TimeSpan.FromSeconds(1);
        var lines = t.Report(["boom"], 0 * s);
        lines.AddRange(t.Report(["boom"], 1 * s));
        lines.AddRange(t.Report(["boom"], 2 * s));
        Check(lines.SequenceEqual(["SCRIPT ERROR: boom"]), $"repeats are not printed ({string.Join("|", lines)})");
        lines = t.Report(["boom"], 12 * s);
        Check(lines.Count == 1 && lines[0].StartsWith("SCRIPT ERROR repeated 3 more time(s) in the last 12s"), $"periodic summary ({string.Join("|", lines)})");
        lines = t.Report(["other"], 13 * s);
        Check(lines.SequenceEqual(["SCRIPT ERROR: other"]), $"a new error is printed ({string.Join("|", lines)})");
        t.Report(["other"], 14 * s);
        lines = t.Report([], 15 * s);
        Check(lines.Count == 2 && lines[0].Contains("repeated 1 more") && lines[1].StartsWith("script errors stopped"), $"recovery is reported ({string.Join("|", lines)})");
        Check(t.Report([], 16 * s).Count == 0, "no output without errors");
    }

    /// <summary>
    /// A script command the authoritative timer would refuse must not change the mirror or run on* actions (a refused
    /// TimerModel call raises no event in LiveSplit): split at real time 0, and anything automatic under manual override.
    /// </summary>
    private static void RefusedCommandsRaiseNoEvents()
    {
        var script = AslCompilerTests.CompileText(LifecycleScript, "refused.asl").Script!;
        var mem = new AslCompilerTests.FakeMemory(0x10000, new byte[4096]);
        var runtime = new AslRuntime(script, new FakeConnector { Next = mem }, 3);
        runtime.Startup();
        var log = (List<string>)((IDictionary<string, object?>)script.Vars)["log"]!;
        void Set(int v) => BitConverter.TryWriteBytes(mem.Bytes.AsSpan(0x10), v);
        runtime.Tick();                                             // attach + init (value 0)
        runtime.Sync(TimerPhase.Running, 0, 3, TimingMethod.RealTime, false, true, TimeSpan.Zero, TimeSpan.Zero);
        Set(2);
        var t = runtime.Tick();                                     // split wanted, real time 0
        Check(!t.Commands.Any(c => c.Command == "split") && !log.Contains("onSplit") && runtime.Timer.CurrentSplitIndex == 0,
            $"split at real time 0 is refused without onSplit ({string.Join(",", t.Commands.Select(c => c.Command))})");
        runtime.Sync(TimerPhase.Running, 0, 3, TimingMethod.RealTime, false, true, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
        Set(3);
        t = runtime.Tick();
        Check(t.Commands.Any(c => c.Command == "split") && log[^1] == "onSplit", "split with real time > 0 is accepted");
        runtime.Sync(TimerPhase.NotRunning, -1, 3, TimingMethod.RealTime, false, false, TimeSpan.Zero, null, automaticSplitting: false);
        Set(0); runtime.Tick();
        Set(1);
        t = runtime.Tick();                                         // start wanted, manual override on
        Check(t.Commands.Count == 0 && !log.Contains("onStart") && runtime.Timer.CurrentPhase == TimerPhase.NotRunning,
            "manual override: no start command, no onStart");
    }

    /// <summary>
    /// Regression for the desktop crash ("stream is currently in use"): the tick loop and settings requests from
    /// other threads share one host pipe. Requests must be serialised and every caller must get its own response.
    /// </summary>
    private static void SessionConcurrency()
    {
        string dir = Path.GetDirectoryName(AslCompilerTests.WriteFixture("busy.asl", """
            state("LinuxSplit.Probe") {}
            startup { settings.Add("a", true); settings.Add("b", false); refreshRate = 500; }
            update { }
            """))!;
        var engine = new LinuxSplit.Timing.TimerEngine(LinuxSplit.Timing.Run.Create("", "", "A"));
        using var session = new AslSession(engine, _ => { });
        session.Load(Path.Combine(dir, "busy.asl"), dir);
        session.Start();
        int ticks = 0;
        Exception? loopFailure = null;
        using var stop = new CancellationTokenSource();
        var loop = Task.Run(() => session.RunLoop(stop.Token, _ => Interlocked.Increment(ref ticks), ex => loopFailure = ex));
        var errors = new System.Collections.Concurrent.ConcurrentBag<string>();
        Parallel.For(0, 200, new ParallelOptions { MaxDegreeOfParallelism = 32 }, i => // more than the pool's initial threads
        {
            try
            {
                var r = i % 3 == 0 ? session.SetSetting("b", i % 2 == 0) : session.Settings();
                if ((bool?)r["ok"] != true || (i % 3 != 0 && r["settings"]?.AsArray().Count != 2))
                    errors.Add($"wrong response for request {i}: {r.ToJsonString()}");
            }
            catch (Exception ex)
            {
                errors.Add($"{ex.GetType().Name}: {ex.Message}");
            }
        });
        Thread.Sleep(100);
        int ticksBefore = ticks;
        Check(errors.IsEmpty && loopFailure is null && ticksBefore > 5,
            $"settings requests during an active tick loop are serialised ({ticksBefore} ticks; {string.Join("; ", errors.Take(3))})");

        session.Client.Kill();                                        // the host dies under the running loop
        Check(loop.Wait(TimeSpan.FromSeconds(10)) && loopFailure is AslHostException, $"a dead host ends the loop cleanly ({loopFailure?.GetType().Name})");
        bool clean = false;
        try { session.Settings(); } catch (AslHostException) { clean = true; }
        Check(clean, "requests to a dead host fail with AslHostException");
        stop.Cancel();
    }

    /// <summary>A request that cannot get the pipe in time fails without killing the busy host.</summary>
    private static void BusyHost()
    {
        string dir = Path.GetDirectoryName(AslCompilerTests.WriteFixture("slow.asl", """
            state("nothing-runs-with-this-name") {}
            startup { settings.Add("a"); }
            shutdown { System.Threading.Thread.Sleep(1500); }
            """))!;
        var engine = new LinuxSplit.Timing.TimerEngine(LinuxSplit.Timing.Run.Create("", "", "A"));
        using var session = new AslSession(engine, _ => { });
        session.Load(Path.Combine(dir, "slow.asl"), dir);
        session.Start();
        var slow = Task.Run(session.Stop);                            // shutdown sleeps 1.5 s inside the host
        Thread.Sleep(200);
        bool busy = false;
        try { session.Client.Request(new System.Text.Json.Nodes.JsonObject { ["op"] = "settings" }, TimeSpan.FromMilliseconds(300)); }
        catch (AslHostException ex) { busy = ex.Message.Contains("busy"); }
        Check(busy && slow.Wait(TimeSpan.FromSeconds(10)) && slow.Result is null && !session.Client.HasExited,
            "a request that cannot get the pipe in time reports 'busy' and leaves the host running");
    }

    private static void BaseDirResolution()
    {
        string root = Path.Combine(Path.GetTempPath(), $"linuxsplit-basedir-{Environment.ProcessId}");
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "LiveSplit", "Components"));
            Directory.CreateDirectory(Path.Combine(root, "LiveSplit", "scripts"));
            Directory.CreateDirectory(Path.Combine(root, "elsewhere"));
            File.WriteAllText(Path.Combine(root, "LiveSplit", "Components", "helper"), "x");
            const string text = "startup { Assembly.Load(File.ReadAllBytes(\"Components/helper\")); vars.x = @\"Components\\T.Settings.xml\"; }";
            Check(AslSession.ReferencedComponentFiles(text).SequenceEqual(["Components/helper", "Components/T.Settings.xml"]),
                $"referenced Components files ({string.Join(",", AslSession.ReferencedComponentFiles(text))})");

            string inScripts = Path.Combine(root, "LiveSplit", "scripts", "s.asl");
            File.WriteAllText(inScripts, "startup { File.ReadAllBytes(\"Components/helper\"); }");
            Check(AslSession.ResolveBaseDir(inScripts, null).BaseDir == Path.Combine(root, "LiveSplit"), "an ancestor containing Components/ is found");

            string inComponents = Path.Combine(root, "LiveSplit", "Components", "s.asl");
            File.WriteAllText(inComponents, "startup { File.ReadAllBytes(\"Components/helper\"); }");
            Check(AslSession.ResolveBaseDir(inComponents, null).BaseDir == Path.Combine(root, "LiveSplit"), "the parent of Components/ is the LiveSplit directory");

            string far = Path.Combine(root, "elsewhere", "s.asl");
            File.WriteAllText(far, "startup { File.ReadAllBytes(\"Components/helper\"); }");
            var missing = AslSession.ResolveBaseDir(far, null);
            Check(missing.Missing.SequenceEqual(["Components/helper"]) && missing.Problem!.Contains("Components/helper"), "missing files are reported");
            Check(AslSession.ResolveBaseDir(far, null, [Path.Combine(root, "LiveSplit")]).BaseDir == Path.Combine(root, "LiveSplit"),
                "known LiveSplit directories are tried");

            // The settings XML next to the script is used when Components/ lacks it.
            string withXml = Path.Combine(root, "elsewhere", "x.asl");
            File.WriteAllText(withXml, "startup { }");
            File.WriteAllText(Path.Combine(root, "elsewhere", "T.Settings.xml"), "<Settings><Setting Id=\"A\" Label=\"A\" State=\"true\" /></Settings>");
            Check(AslSession.ResolveBaseDir(withXml, null).Missing.Count == 0, "no warning for an XML beside the script");
            var parse = AslParser.Parse(File.ReadAllText(withXml));
            var compiled = AslCompiler.Compile(parse.Script!, withXml).Script!;
            var logs = new List<string>();
            var previous = ScriptEnvironment.LogSink;
            ScriptEnvironment.LogSink = logs.Add;
            try { new UharaMain(compiled).Settings.CreateFromXml("Components/T.Settings.xml"); }
            finally { ScriptEnvironment.LogSink = previous; }
            Check(compiled.Settings.Settings.ContainsKey("A") && logs.Any(l => l.Contains("next to the script")),
                "CreateFromXml falls back to the XML next to the script");
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    private static void PeVersion()
    {
        var compilation = CSharpCompilation.Create("VersionFixture",
            [CSharpSyntaxTree.ParseText("""
                [assembly: System.Reflection.AssemblyFileVersion("1.3.1.0")]
                [assembly: System.Reflection.AssemblyInformationalVersion("1.3.1.0-test")]
                [assembly: System.Reflection.AssemblyProduct("Fixture Product")]
                class C { }
                """)],
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var stream = new MemoryStream();
        var emitted = compilation.Emit(stream, win32Resources: compilation.CreateDefaultWin32Resources(true, true, null, null));
        string path = AslCompilerTests.WriteFixture("version.exe", "");
        File.WriteAllBytes(path, stream.ToArray());
        var v = PeVersionInfo.TryRead(path);
        Check(emitted.Success && v is { ProductVersion: "1.3.1.0-test", FileVersion: "1.3.1.0", ProductName: "Fixture Product",
            FileMajorPart: 1, FileMinorPart: 3, FileBuildPart: 1, FilePrivatePart: 0 }, $"PE version resource ({v})");

        string coreLib = typeof(object).Assembly.Location;
        Check(PeVersionInfo.TryRead(coreLib)?.FileVersion == System.Diagnostics.FileVersionInfo.GetVersionInfo(coreLib).FileVersion,
            "PE FileVersion matches .NET's for System.Private.CoreLib");
        Check(PeVersionInfo.TryRead(AslCompilerTests.WriteFixture("notpe.exe", "MZ but not really")) is null, "non-PE file gives null");
        File.WriteAllBytes(path, stream.ToArray()[..600]);
        Check(PeVersionInfo.TryRead(path) is null, "truncated PE gives null");
    }

    private static void ProcModules()
    {
        var self = new ProcGameMemory(Environment.ProcessId, "self", "System.Private.CoreLib.dll");
        var coreLib = self.Modules.FirstOrDefault();
        Span<byte> mz = stackalloc byte[2];
        Check(coreLib is { ModuleName: "System.Private.CoreLib.dll", ModuleMemorySize: > 0 } &&
            self.TryRead((long)coreLib.BaseAddress, mz) && mz[0] == 'M' && mz[1] == 'Z',
            $"/proc maps PE modules, main module first ({coreLib?.ModuleName})");
        Check(coreLib?.FileVersionInfo.FileVersion is { Length: > 0 }, "module FileVersionInfo comes from the PE file");
        Check(!self.HasExited && !self.TryRead(0, mz), "own process is alive; address 0 is unreadable");
        bool threw = false;
        try { _ = new ProcGameMemory(int.MaxValue, "none", "none"); } catch (IOException) { threw = true; }
        Check(threw, "attaching to a missing PID fails");
    }

    private static void HostAttach()
    {
        string dir = Path.GetDirectoryName(AslCompilerTests.WriteFixture("self.asl", """
            state("LinuxSplit.Probe") {}
            startup { vars.ticks = 0; refreshRate = 120; }
            init { vars.pid = game.Id; vars.modules = modules.Length; version = "self"; }
            update { vars.ticks = vars.ticks + 1; }
            """))!;
        using var client = new AslHostClient(_ => { });
        var timeout = TimeSpan.FromSeconds(60);
        client.Request(new JsonObject { ["op"] = "load", ["path"] = Path.Combine(dir, "self.asl"), ["baseDir"] = dir }, timeout);
        var start = client.Request(new JsonObject { ["op"] = "runtime-start", ["segments"] = 2 }, timeout);
        Check((bool?)start["nullSafeStringWatchers"] == true, "null-safe string watchers are the default");
        var first = client.Request(new JsonObject { ["op"] = "tick" }, timeout);
        var second = client.Request(new JsonObject { ["op"] = "tick" }, timeout);
        var vars = client.Request(new JsonObject { ["op"] = "vars" }, timeout)["vars"]!;
        // Other LinuxSplit.Probe processes (a parallel test, the user's asl-run) also match, so only require a live one.
        int pid = (int?)first["pid"] ?? 0;
        bool liveProbe = pid > 0 && Proc.ProcessNameOf(File.ReadAllText($"/proc/{pid}/cmdline").Split('\0')[0]) == "LinuxSplit.Probe";
        Check((double?)start["refreshRate"] == 120 && (bool?)first["attached"] == true && liveProbe &&
            (string?)second["version"] == "self" && (string?)vars["ticks"] == "1" && int.Parse((string?)vars["modules"] ?? "0") > 0,
            $"host attaches to a live matching process and reads its modules (host {client.ProcessId}; {first.ToJsonString()} " +
            $"{second.ToJsonString()} {vars.ToJsonString()})");
        var stop = client.Request(new JsonObject { ["op"] = "runtime-stop" }, timeout);
        Check((bool?)stop["ok"] == true, "runtime stops cleanly");
    }
}
