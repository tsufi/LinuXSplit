using System.Text.Json.Nodes;
using LinuxSplit.Compat;
using LiveSplit.ASL;
using LiveSplit.ComponentUtil;

namespace LinuxSplit.Asl;

// Probe has its own global MemoryWatcher<T> and ReadStringType; these aliases take precedence inside the namespace.
using MemoryWatcher = LiveSplit.ComponentUtil.MemoryWatcher;
using ReadStringType = LiveSplit.ComponentUtil.ReadStringType;
using StringWatcher = LiveSplit.ComponentUtil.StringWatcher;

/// <summary>
/// Phase 1.6 self-tests: the LiveSplit compatibility surface (against fake game memory), the compiler (template,
/// line mapping, LiveSplit's <c>return;</c> hack, helper redirection) and the isolated host (lifecycle state,
/// runtime errors, helper policy, timeout kill, sandbox). All fixtures are synthetic.
/// </summary>
internal static class AslCompilerTests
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
            CompatMemory();
            CompatSettings();
            CompilerDiagnostics();
            CompilerEnvironment();
            UharaNative();
            XmlSettings();
            Host();
        }
        catch (Exception ex)
        {
            Failures.Add($"unexpected {ex}");
        }
        if (Failures.Count > 0)
        {
            foreach (var failure in Failures) Console.Error.WriteLine($"FAIL: ASL compiler/host: {failure}");
            return 3;
        }
        Console.WriteLine("PASS: ASL compilation (LiveSplit template, line mapping, return hack, helper redirection), " +
            "ComponentUtil semantics, settings, isolated host (state, errors, timeout kill, seccomp/no_new_privs).");
        Console.WriteLine("PASS: native Uhara 10 (identification, vars.Uhara/Resolver, Watch/WatchString/Update old+current, " +
            "Read/ReadString bases and failures, watcher replacement and lookup, FailAction, ScanRel failure, Log).");
        Console.WriteLine("PASS: Uhara Settings.CreateFromXml (nesting, defaults, labels, tooltips, tolerant State, duplicates, " +
            "malformed XML, DTD/external entities refused, missing file, size limit, relative path in the host).");
        return 0;
    }

    internal sealed class FakeMemory(long baseAddress, byte[] bytes, string name = "fake") : IGameMemory
    {
        public byte[] Bytes { get; } = bytes;
        public int Id => 4242;
        public string ProcessName => name;
        public bool Is64Bit => true;
        public bool HasExited { get; set; }

        public IReadOnlyList<ProcessModuleWow64Safe> Modules { get; } =
        [
            new() { ModuleName = "fake.exe", FileName = "/games/fake.exe", BaseAddress = (IntPtr)baseAddress, ModuleMemorySize = bytes.Length },
        ];

        public bool TryRead(long address, Span<byte> buffer)
        {
            long offset = address - baseAddress;
            if (offset < 0 || offset + buffer.Length > Bytes.Length) return false;
            Bytes.AsSpan((int)offset, buffer.Length).CopyTo(buffer);
            return true;
        }
    }

    private static void CompatMemory()
    {
        const long Base = 0x10000;
        var mem = new FakeMemory(Base, new byte[4096]);
        BitConverter.TryWriteBytes(mem.Bytes.AsSpan(0x10), 42);
        BitConverter.TryWriteBytes(mem.Bytes.AsSpan(0x20), Base + 0x100);   // pointer
        BitConverter.TryWriteBytes(mem.Bytes.AsSpan(0x108), 7);
        System.Text.Encoding.Unicode.GetBytes("Hello\0junk").CopyTo(mem.Bytes, 0x200);
        new byte[] { 0x11, 0xAA, 0xBB, 0xCC, 0x22 }.CopyTo(mem.Bytes, 0x300);
        mem.Bytes[0x400] = 2;
        var game = new GameProcess(mem);
        System.Diagnostics.Process asProcess = game;

        Check(game.ProcessName == "fake" && game.Id == 4242 && game.MainModule.ModuleName == "fake.exe", "GameProcess members");
        Check(asProcess.ReadValue<int>((IntPtr)(Base + 0x10)) == 42, "ReadValue<int>");
        Check(!game.ReadValue((IntPtr)(Base + 4094), out int _) && game.ReadValue<int>((IntPtr)(Base + 4094), -1) == -1, "ReadValue out of range");
        Check(game.ReadValue<bool>((IntPtr)(Base + 0x400)) && game.ReadValue<DayOfWeek>((IntPtr)(Base + 0x400)) == DayOfWeek.Tuesday, "bool/enum reads");
        Check(game.ReadPointer((IntPtr)(Base + 0x20)) == (IntPtr)(Base + 0x100), "ReadPointer");
        Check(new DeepPointer((IntPtr)(Base + 0x20), 0x8).Deref<int>(game) == 7, "DeepPointer absolute");
        Check(new DeepPointer("FAKE.exe", 0x20, 0x8).Deref<int>(game) == 7, "DeepPointer module (case-insensitive)");
        Check(new DeepPointer(0x20, 0x8).Deref<int>(game) == 7, "DeepPointer main module");
        Check(!new DeepPointer(0x30, 0x8).Deref(game, out int _), "DeepPointer null pointer fails");
        Check(!new DeepPointer("missing.dll", 0x20).DerefOffsets(game, out _), "DeepPointer missing module fails");
        Check(game.ReadString((IntPtr)(Base + 0x200), ReadStringType.UTF16, 32) == "Hello", "ReadString UTF16 cut at NUL");
        Check(game.ReadString((IntPtr)(Base + 0x200), 32) == "Hello", "ReadString AutoDetect");
        Check(!game.ReadString((IntPtr)(Base + 4090), 32, out string failed) && failed == "", "failed ReadString(out) gives empty string");
        Check(!new DeepPointer((IntPtr)(Base + 4090)).DerefString(game, 32, out string failed2) && failed2 is null, "failed DerefString(out) gives null");

        var watcher = new LiveSplit.ComponentUtil.MemoryWatcher<int>((IntPtr)(Base + 0x10));
        bool first = watcher.Update(game);
        BitConverter.TryWriteBytes(mem.Bytes.AsSpan(0x10), 43);
        bool second = watcher.Update(game);
        Check(!first && second && watcher.Old == 42 && watcher.Current == 43 && watcher.Changed, "MemoryWatcher change detection");
        var failing = new LiveSplit.ComponentUtil.MemoryWatcher<int>(new DeepPointer(0x30, 0x8)) { Current = 5 };
        failing.Update(game);
        Check(failing.Current == 5, "ReadFailAction.DontUpdate keeps the value");
        failing.FailAction = MemoryWatcher.ReadFailAction.SetZeroOrNull;
        failing.Update(game);
        Check(failing.Current == 0, "ReadFailAction.SetZeroOrNull zeroes the value");
        var list = new MemoryWatcherList { new StringWatcher((IntPtr)(Base + 0x200), ReadStringType.UTF16, 16) { Name = "s" } };
        list.UpdateAll(game);
        Check((string)list["s"].Current == "Hello", "StringWatcher via MemoryWatcherList");

        var scanner = new SignatureScanner(game, (IntPtr)Base, 4096);
        Check(scanner.Scan(new SigScanTarget(2, "AA ?? CC")) == (IntPtr)(Base + 0x301 + 2), "SignatureScanner wildcard + offset");
        var target = new SigScanTarget("11AA") { OnFound = (p, s, ptr) => ptr + 1 };
        Check(scanner.Scan(target) == (IntPtr)(Base + 0x301), "SigScanTarget.OnFound");
        Check(scanner.Scan(new SigScanTarget("DE AD BE EF")) == IntPtr.Zero, "SignatureScanner no match");

        Check(Throws<NotSupportedException>(() => game.WriteBytes((IntPtr)Base, [1])), "WriteBytes is refused");
        Check(Throws<NotSupportedException>(() => game.AllocateMemory(16)), "AllocateMemory is refused");
        Check(Throws<NotSupportedException>(() => System.Diagnostics.Process.GetCurrentProcess().ReadValue<int>(IntPtr.Zero)),
            "memory extensions refuse non-game processes");
    }

    private static void CompatSettings()
    {
        var logs = new List<string>();
        var previous = ScriptEnvironment.LogSink;
        ScriptEnvironment.LogSink = logs.Add;
        try
        {
            var s = new ASLSettings();
            s.Builder.Add("parent", false);
            s.Builder.CurrentDefaultParent = "parent";
            s.Builder.Add("child");
            Check(s.Settings["child"].Parent == "parent" && s.Settings["child"].Label == "child", "CurrentDefaultParent and label default");
            Check(!(bool)s.Reader["child"], "a setting is off when its parent is off");
            s.Settings["parent"].Value = true;
            Check((bool)s.Reader["child"], "a setting is on when it and all parents are on");
            Check(!(bool)s.Reader["nope"] && logs.Any(l => l.Contains("Custom Setting Key doesn't exist: nope")), "unknown setting is false and logged");
            Check(Throws<ArgumentException>(() => s.Builder.Add("child")), "duplicate setting throws");
            Check(Throws<ArgumentException>(() => s.Builder.Add("x", true, null, "missing")), "unknown parent throws");
            Check(Throws<ArgumentException>(() => s.Builder.SetToolTip("missing", "t")), "tooltip for unknown setting throws");
        }
        finally
        {
            ScriptEnvironment.LogSink = previous;
        }
    }

    internal static AslCompileResult CompileText(string text, string name = "test.asl")
    {
        var parse = AslParser.Parse(text);
        if (parse.Script is null) throw new InvalidOperationException("fixture did not parse: " + string.Join("; ", parse.Diagnostics));
        return AslCompiler.Compile(parse.Script, name);
    }

    private static (int Line, int Column) Find(string text, string needle)
    {
        string[] lines = text.Split('\n');
        for (int i = 0; i < lines.Length; i++)
            if (lines[i].IndexOf(needle, StringComparison.Ordinal) is int c and >= 0) return (i + 1, c + 1);
        throw new InvalidOperationException(needle);
    }

    private static void CompilerDiagnostics()
    {
        const string multiLine = "state(\"x\") {}\nstartup\n{\n    vars.a = 1;\n    int y = undefinedThing;\n}\nsplit { return nope; }\n";
        var result = CompileText(multiLine);
        var e1 = result.Errors.FirstOrDefault(d => d.Message.Contains("undefinedThing"));
        var e2 = result.Errors.FirstOrDefault(d => d.Message.Contains("nope"));
        Check(!result.Success && e1 is { Code: "CS0103", Action: "startup" } && (e1.Line, e1.Column) == Find(multiLine, "undefinedThing"),
            $"error maps to script line:column (got {e1})");
        Check(e2 is { Action: "split" } && (e2.Line, e2.Column) == Find(multiLine, "nope"), $"first-line column mapping (got {e2})");

        // LiveSplit replaces "return;" with "return null;" textually, which breaks void lambdas (CS8030) there too.
        Check(CompileText("startup { if (vars == null) return; vars.x = 1; }").Success, "bare return; compiles (return null)");
        var hack = CompileText("startup { Action a = () => { return; }; }");
        Check(hack.Errors.Any(d => d.Code == "CS8030"), "return; inside a void lambda fails exactly as in LiveSplit");

        var helper = CompileText("startup { Assembly.Load(File.ReadAllBytes(\"Components/x\")); var t = Assembly.LoadFrom(\"y.dll\"); }");
        Check(helper.Success && helper.RedirectedHelperLoads == 2, $"helper loads redirected ({helper.RedirectedHelperLoads})");
        Check(CompileText("startup { System.Reflection.Assembly.Load(new byte[0]); }").RedirectedHelperLoads == 1, "qualified Assembly.Load redirected");
    }

    /// <summary>The API shapes RE9112.asl uses, written independently (the real script is not redistributable).</summary>
    private const string Re9Shapes = """
        state("game"){}
        startup
        {
            if (timer.CurrentTimingMethod == TimingMethod.RealTime)
            {
                var answer = MessageBox.Show("Use game time?", "Test", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (answer == DialogResult.Yes) timer.CurrentTimingMethod = TimingMethod.GameTime;
            }
            #region Text
            vars.lcCache = new Dictionary<string, LiveSplit.UI.Components.ILayoutComponent>();
            vars.SetText = (Action<string, object>)((text1, text2) =>
            {
                LiveSplit.UI.Components.ILayoutComponent lc;
                if (!vars.lcCache.TryGetValue(text1, out lc))
                {
                    lc = timer.Layout.LayoutComponents.Reverse().Cast<dynamic>()
                        .FirstOrDefault(llc => llc.Path.EndsWith("LiveSplit.Text.dll") && llc.Component.Settings.Text1 == text1)
                        ?? LiveSplit.UI.Components.ComponentManager.LoadLayoutComponent("LiveSplit.Text.dll", timer);
                    vars.lcCache.Add(text1, lc);
                }
                if (!timer.Layout.LayoutComponents.Contains(lc)) timer.Layout.LayoutComponents.Add(lc);
                dynamic tc = lc.Component;
                tc.Settings.Text1 = text1;
                tc.Settings.Text2 = text2.ToString();
            });
            #endregion
            vars.bitCheck = new Func<byte, int, bool>((byte val, int b) => (val & (1 << b)) != 0);
            vars.SetText("Label", 12);
            vars.answer = timer.CurrentTimingMethod.ToString();
            vars.texts = timer.Layout.LayoutComponents.Count;
            settings.Add("NoIntro", false, "Skip intro");
        }
        init
        {
            var pv = modules.First().FileVersionInfo.ProductVersion;
            switch (pv) { case "1.0.0.0": version = "1.0"; break; default: version = "Other"; break; }
            IntPtr manager = IntPtr.Zero;
            if (version == "Nope") return false;
            vars.FailAction = MemoryWatcher.ReadFailAction.SetZeroOrNull;
            current.Pos = 0f;
        }
        start { if (settings["NoIntro"]) return current.Pos == 1; }
        onStart { timer.IsGameTimePaused = true; }
        isLoading
        {
            return Math.Abs(current.Pos - (-3.25f)) <= 0.1 || vars.bitCheck((byte)3, 1);
        }
        update
        {
            IntPtr p = (IntPtr)0x1000;
            string s = memory.ReadString(p + 0x20, ReadStringType.UTF16, 64);
            if (!string.IsNullOrEmpty(s)) print("x: " + s);
        }
        exit { timer.IsGameTimePaused = true; }
        """;

    private static void CompilerEnvironment()
    {
        var result = CompileText(Re9Shapes, "re9-shapes.asl");
        Check(result.Success, "RE9-shaped fixture compiles: " + string.Join("; ", result.Errors));
    }

    /// <summary>A metadata-only stand-in for uhara10: an empty assembly named "Uhara" with the given version.</summary>
    internal static string FakeHelper(string version)
    {
        var compilation = Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create("Uhara",
            [Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText($"[assembly: System.Reflection.AssemblyVersion(\"{version}\")] public class Main {{ }}")],
            [Microsoft.CodeAnalysis.MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
            new Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions(Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary));
        using var stream = new MemoryStream();
        if (!compilation.Emit(stream).Success) throw new InvalidOperationException("fake helper did not compile");
        string path = WriteFixture("uhara" + version.Split('.')[0], "");
        File.WriteAllBytes(path, stream.ToArray());
        return path;
    }

    private const string UharaScript = """
        state("fake") {}
        startup
        {
            Assembly.Load(File.ReadAllBytes(vars.helperPath)).CreateInstance("Main");
        }
        init
        {
            IntPtr manager = (IntPtr)0x10020;
            vars.Resolver.Watch<int>("Value", manager, 0x8);
            vars.Resolver.Watch<int>("Value", manager, 0x8);
            vars.Resolver.WatchString("Name", (IntPtr)0x10040, 0x0);
            vars.Uhara["Name"].FailAction = MemoryWatcher.ReadFailAction.SetZeroOrNull;
            vars.initValue = current.Value;
            vars.initName = current.Name ?? "null";
        }
        update
        {
            vars.Uhara.Update();
            vars.abs = vars.Resolver.Read<int>((IntPtr)0x10010);
            vars.rel = vars.Resolver.Read<int>(0x20, 0x8);
            vars.bad = vars.Resolver.Read<int>((IntPtr)0x10030, 0x8);
            vars.str = vars.Resolver.ReadString(64, ReadStringType.UTF16, (IntPtr)0x10040, 0x0);
            vars.badStr = vars.Resolver.ReadString((IntPtr)0x10030, 0x0) ?? "null";
            vars.scan = vars.Uhara.ScanRel(3, "48 8b 05 ?? ?? ?? ??");
            vars.missing = vars.Uhara["Missing"] == null;
            vars.Uhara.Log("tick " + current.Value);
            vars.Uhara.Log(null);
        }
        """;

    private static void UharaNative()
    {
        const long Base = 0x10000;
        var mem = new FakeMemory(Base, new byte[4096]);
        BitConverter.TryWriteBytes(mem.Bytes.AsSpan(0x10), 42);
        BitConverter.TryWriteBytes(mem.Bytes.AsSpan(0x20), Base + 0x100);
        BitConverter.TryWriteBytes(mem.Bytes.AsSpan(0x108), 7);
        BitConverter.TryWriteBytes(mem.Bytes.AsSpan(0x40), Base + 0x200);
        System.Text.Encoding.Unicode.GetBytes("Hello\0junk").CopyTo(mem.Bytes, 0x200);

        var logs = new List<string>();
        var previousLog = ScriptEnvironment.LogSink;
        var previousResolver = HelperAssemblies.Resolver;
        ScriptEnvironment.LogSink = logs.Add;
        HelperAssemblies.Resolver = UharaHelper.Resolve;
        try
        {
            var compiled = CompileText(UharaScript, "uhara.asl");
            Check(compiled.Success && compiled.RedirectedHelperLoads == 1, "Uhara fixture compiles: " + string.Join("; ", compiled.Errors));
            if (compiled.Script is not { } script) return;
            var vars = (IDictionary<string, object?>)script.Vars;
            var current = (IDictionary<string, object?>)script.Current;
            var old = (IDictionary<string, object?>)script.Old;

            vars["helperPath"] = FakeHelper("9.0.0.0");
            Check(Throws<AslRuntimeException>(() => script.Run(AslActionKind.Startup)), "Uhara versions other than 10 are refused");
            vars["helperPath"] = FakeHelper("10.0.0.0");
            script.Run(AslActionKind.Startup);
            Check(vars.TryGetValue("Uhara", out var uhara) && uhara is UharaMain && vars["Resolver"] is UharaPtrResolver,
                "CreateInstance(\"Main\") sets vars.Uhara and vars.Resolver");

            script.Game = new GameProcess(mem);
            script.Run(AslActionKind.Init);
            var main = (UharaMain)vars["Uhara"]!;
            Check(main.MemoryWatchers.Count == 1, "Watch with an existing name replaces the watcher");
            Check(Equals(vars["initValue"], 0) && Equals(vars["initName"], "null"), "Watch publishes default(T)/null to current");

            script.Run(AslActionKind.Update);
            Check(Equals(current["Value"], 7) && Equals(old["Value"], 0) && Equals(current["Name"], "Hello"),
                $"Update fills current/old ({current["Value"]}, {old["Value"]}, {current["Name"]})");
            Check(Equals(vars["abs"], 42) && Equals(vars["rel"], 7) && Equals(vars["bad"], 0), "Read<T>: absolute, module-relative int base, failure = default");
            Check(Equals(vars["str"], "Hello") && Equals(vars["badStr"], "null"), "ReadString: length/type overload, failure = null");
            Check(Equals(vars["scan"], IntPtr.Zero) && logs.Any(l => l.StartsWith("[UHARA] ScanRel(3, ")), "ScanRel failure gives IntPtr.Zero and is logged");
            Check(Equals(vars["missing"], true), "Uhara[name] gives null for unknown watchers");
            Check(logs.Contains("[UHARA] tick 7") && logs.Contains("[UHARA] Trying to print null"), "Uhara.Log format");

            BitConverter.TryWriteBytes(mem.Bytes.AsSpan(0x108), 8);
            script.Run(AslActionKind.Update);
            Check(Equals(current["Value"], 8) && Equals(old["Value"], 7), "second Update moves the value to old");

            BitConverter.TryWriteBytes(mem.Bytes.AsSpan(0x40), 0L); // string pointer now null
            var ex = Catch(() => script.Run(AslActionKind.Update));
            Check(ex is AslRuntimeException { InnerException: UharaWatcherException { WatcherName: "Name", InnerException: NullReferenceException } w } &&
                w.Pointer.Contains("= null") && w.Message.Contains("SetZeroOrNull"),
                $"a failed SetZeroOrNull string read throws out of Update as in LiveSplit, naming the watcher and the null step ({ex?.InnerException?.Message})");
        }
        finally
        {
            ScriptEnvironment.LogSink = previousLog;
            HelperAssemblies.Resolver = previousResolver;
        }
    }

    private static void XmlSettings()
    {
        var logs = new List<string>();
        var previousLog = ScriptEnvironment.LogSink;
        ScriptEnvironment.LogSink = logs.Add;
        try
        {
            UharaScriptSettings NewSettings(out ASLSettings target)
            {
                var script = CompileText("startup { }").Script!;
                target = script.Settings;
                return new UharaMain(script).Settings;
            }

            var settings = NewSettings(out var s);
            settings.CreateFromXml(WriteFixture("good.xml", """
                <?xml version="1.0" encoding="utf-8"?>
                <Settings>
                  <!-- comment -->
                  <Setting Id="Main" Label="Main Game" State="true">
                    <Setting Id="A" Label="Child A" State="false " ToolTip="Tip A" />
                    <Setting Id="B" Label="" State=" TRUE">
                      <Setting Id="B1" Label="Grandchild" State="1" />
                    </Setting>
                    <Setting Id="C" Label="Yes" State="no" />
                    <Setting Id="A" Label="Duplicate" State="true" />
                    <Setting Id="D" Label="Bad state" State="maybe" />
                    <Setting Id="E" Label="Missing state" />
                  </Setting>
                  <Group><Setting Id="Loose" Label="Not under a Setting" State="true" /></Group>
                </Settings>
                """));
            string Order() => string.Join(",", s.OrderedSettings.Select(x => x.Id));
            Check(Order() == "Main,A,B,B1,C,D,E,Loose", $"document order, duplicate skipped ({Order()})");
            Check(s.Settings["A"] is { Parent: "Main", DefaultValue: false, Label: "Child A", ToolTip: "Tip A" }, "child with tooltip and trailing-space State");
            Check(s.Settings["B"] is { DefaultValue: true, Label: "" } && s.Settings["B1"] is { Parent: "B", DefaultValue: true },
                "case-insensitive/whitespace State, empty label kept, grandchild parent");
            Check(!s.Settings["C"].DefaultValue && !s.Settings["D"].DefaultValue && !s.Settings["E"].DefaultValue, "no/invalid/missing State is false");
            Check(s.Settings["Loose"].Parent is null && s.Settings["Main"].Parent is null, "only Setting elements are parents");
            Check(logs.Any(l => l.Contains("'A' was already added")) && logs.Any(l => l.Contains("\"D\" has State=\"maybe\"")),
                "duplicates and invalid states are logged");
            Check((bool)s.Reader["B1"] && !(bool)s.Reader["A"], "reader applies values through the parent chain");
            s.Settings["Main"].Value = false;
            Check(!(bool)s.Reader["B1"], "turning a parent off disables its children");

            string secret = WriteFixture("secret.txt", "TOPSECRET");
            NewSettings(out var x1).CreateFromXml(WriteFixture("xxe.xml",
                $"<?xml version=\"1.0\"?><!DOCTYPE Settings [<!ENTITY x SYSTEM \"file://{secret}\">]><Settings><Setting Id=\"&x;\" Label=\"&x;\" State=\"true\" /></Settings>"));
            Check(x1.OrderedSettings.Count == 0 && logs.Any(l => l.Contains("xxe.xml") && l.Contains("no settings")), "DTD/external entity is refused");
            NewSettings(out var x2).CreateFromXml(WriteFixture("broken.xml", "<Settings><Setting Id=\"A\" State=\"true\"></Settings>"));
            Check(x2.OrderedSettings.Count == 0 && logs.Any(l => l.Contains("broken.xml") && l.Contains("not valid")), "malformed XML adds nothing and is logged");
            NewSettings(out var x3).CreateFromXml(Path.Combine(Path.GetTempPath(), "linuxsplit-does-not-exist.xml"));
            Check(x3.OrderedSettings.Count == 0 && logs.Any(l => l.Contains("not found")), "missing file adds nothing");
            string big = WriteFixture("big.xml", "<Settings>" + new string(' ', UharaScriptSettings.MaxXmlBytes) + "</Settings>");
            NewSettings(out var x4).CreateFromXml(big);
            Check(x4.OrderedSettings.Count == 0 && logs.Any(l => l.Contains("larger than")), "oversized file is refused");
            File.Delete(big);
        }
        finally
        {
            ScriptEnvironment.LogSink = previousLog;
        }
    }

    private static Exception? Catch(Action action)
    {
        try { action(); return null; }
        catch (Exception ex) { return ex; }
    }

    internal static string WriteFixture(string name, string text)
    {
        string dir = Path.Combine(Path.GetTempPath(), $"linuxsplit-selftest-{Environment.ProcessId}");
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, name);
        File.WriteAllText(path, text);
        return path;
    }

    private static void Host()
    {
        const string lifecycle = """
            state("x") {}
            startup
            {
                settings.Add("a", true);
                settings.Add("b", false, "B", "a");
                settings.CurrentDefaultParent = "a";
                settings.Add("c");
                settings.SetToolTip("c", "tip");
                vars.count = 1;
                refreshRate = 30;
                version = "discarded";
                print("hello from startup");
                Console.WriteLine("stdout must not break the protocol");
                vars.answer = MessageBox.Show("Switch?", "Test", MessageBoxButtons.YesNo).ToString();
            }
            update
            {
                vars.count++;
                version = "v" + vars.count;
                return settings["c"] && !settings["b"];
            }
            split
            {
                int[] a = new int[1];
                return a[5] == 0;
            }
            """;
        var logs = new List<string>();
        var dir = Path.GetDirectoryName(WriteFixture("lifecycle.asl", lifecycle))!;
        try
        {
            using (var client = new AslHostClient(m => { lock (logs) logs.Add(m); }))
            {
                var timeout = TimeSpan.FromSeconds(60);
                var sandbox = client.Request(new JsonObject { ["op"] = "sandbox" }, timeout);
                string status = (string?)sandbox["status"] ?? "";
                Check(status.Contains("NoNewPrivs: 1") && status.Contains("Seccomp: 2"), $"host sandbox status ({status}; {sandbox["applied"]})");
                Check((int?)sandbox["processVmWritevErrno"] == 1, $"process_vm_writev fails with EPERM in the host ({sandbox["processVmWritevErrno"]})");

                var load = client.Request(new JsonObject { ["op"] = "load", ["path"] = Path.Combine(dir, "lifecycle.asl"), ["baseDir"] = dir }, timeout);
                Check((bool?)load["ok"] == true, $"host load ({load.ToJsonString()})");
                var startup = client.Request(new JsonObject { ["op"] = "run", ["action"] = "startup" }, timeout);
                Check((bool?)startup["ok"] == true && (double?)startup["refreshRate"] == 30 && (string?)startup["version"] == "",
                    $"startup: refreshRate kept, version discarded ({startup.ToJsonString()})");
                var update = client.Request(new JsonObject { ["op"] = "run", ["action"] = "update" }, timeout);
                Check((string?)update["result"] == "True" && (string?)update["version"] == "v2", $"update result and version ({update.ToJsonString()})");
                var vars = client.Request(new JsonObject { ["op"] = "vars" }, timeout)["vars"]!;
                Check((string?)vars["count"] == "2" && (string?)vars["answer"] == "No", $"vars persist, MessageBox answers No ({vars.ToJsonString()})");
                var settings = client.Request(new JsonObject { ["op"] = "settings" }, timeout);
                var c = settings["settings"]!.AsArray().FirstOrDefault(s => (string?)s!["id"] == "c");
                Check(c is not null && (string?)c["parent"] == "a" && (string?)c["toolTip"] == "tip", "settings builder in startup");
                Check(settings["basic"]!.AsArray().Select(b => (string?)b).SequenceEqual(["split"]), "basic settings only for non-empty start/split/reset");
                var split = client.Request(new JsonObject { ["op"] = "run", ["action"] = "split" }, timeout);
                Check((bool?)split["ok"] == false && (string?)split["exception"] == "System.IndexOutOfRangeException" &&
                    (int?)split["line"] == Find(lifecycle, "a[5]").Line, $"runtime exception with script line ({split.ToJsonString()})");
                lock (logs)
                {
                    Check(logs.Contains("hello from startup"), "print reaches the client log");
                    Check(logs.Any(l => l.Contains("[MessageBox] Test: Switch?")), "MessageBox is logged");
                    Check(logs.Any(l => l.Contains("stdout must not break the protocol")), "script stdout goes to stderr");
                }

                WriteFixture("re9-shapes.asl", Re9Shapes);
                load = client.Request(new JsonObject { ["op"] = "load", ["path"] = Path.Combine(dir, "re9-shapes.asl"), ["baseDir"] = dir }, timeout);
                var re9 = client.Request(new JsonObject { ["op"] = "run", ["action"] = "startup" }, timeout);
                vars = client.Request(new JsonObject { ["op"] = "vars" }, timeout)["vars"]!;
                Check((bool?)re9["ok"] == true && (string?)vars["answer"] == "RealTime" && (string?)vars["texts"] == "1",
                    $"RE9-shaped startup: dialog declined, text component created ({re9.ToJsonString()} {vars.ToJsonString()})");

                WriteFixture("helper.asl", "startup { Assembly.Load(File.ReadAllBytes(typeof(object).Assembly.Location)).CreateInstance(\"Main\"); }");
                client.Request(new JsonObject { ["op"] = "load", ["path"] = Path.Combine(dir, "helper.asl"), ["baseDir"] = dir }, timeout);
                var helper = client.Request(new JsonObject { ["op"] = "run", ["action"] = "startup" }, timeout);
                Check((string?)helper["exception"] == typeof(AslHelperNotSupportedException).FullName &&
                    ((string?)helper["error"] ?? "").Contains("System.Private.CoreLib"), $"helper assemblies are identified, not loaded ({helper.ToJsonString()})");

                Directory.CreateDirectory(Path.Combine(dir, "Components"));
                File.Copy(FakeHelper("10.0.0.0"), Path.Combine(dir, "Components", "uhara10"), overwrite: true);
                File.WriteAllText(Path.Combine(dir, "Components", "Test.Settings.xml"),
                    "<Settings><Setting Id=\"P\" Label=\"Parent\" State=\"true\"><Setting Id=\"Q\" Label=\"Child\" State=\"false\" ToolTip=\"t\" /></Setting></Settings>");
                WriteFixture("xml.asl", """
                    startup
                    {
                        Assembly.Load(File.ReadAllBytes("Components/uhara10")).CreateInstance("Main");
                        vars.Uhara.Settings.CreateFromXml("Components/Test.Settings.xml");
                    }
                    split { return settings["P"] && !settings["Q"]; }
                    """);
                client.Request(new JsonObject { ["op"] = "load", ["path"] = Path.Combine(dir, "xml.asl"), ["baseDir"] = dir }, timeout);
                var xmlStartup = client.Request(new JsonObject { ["op"] = "run", ["action"] = "startup" }, timeout);
                var xmlSettings = client.Request(new JsonObject { ["op"] = "settings" }, timeout)["settings"]!.AsArray();
                var xmlSplit = client.Request(new JsonObject { ["op"] = "run", ["action"] = "split" }, timeout);
                Check((bool?)xmlStartup["ok"] == true && xmlSettings.Count == 2 && (string?)xmlSettings[1]!["parent"] == "P" &&
                    (string?)xmlSettings[1]!["toolTip"] == "t" && (string?)xmlSplit["result"] == "True",
                    $"host: native Uhara + CreateFromXml with paths relative to the base dir ({xmlStartup.ToJsonString()} {xmlSettings.ToJsonString()})");
                client.Request(new JsonObject { ["op"] = "set-setting", ["id"] = "P", ["value"] = false }, timeout);
                var enableQ = client.Request(new JsonObject { ["op"] = "set-setting", ["id"] = "Q", ["value"] = true, ["withParents"] = true }, timeout);
                var missing = client.Request(new JsonObject { ["op"] = "set-setting", ["id"] = "nope" }, timeout);
                var afterSplit = client.Request(new JsonObject { ["op"] = "run", ["action"] = "split" }, timeout);
                Check(string.Join(",", enableQ["changed"]!.AsArray().Select(c => (string?)c)) == "Q,P" && (bool?)enableQ["effective"] == true &&
                    (bool?)missing["ok"] == false && (string?)afterSplit["result"] == "False",
                    $"set-setting: enabling a child enables its parents; unknown ids fail ({enableQ.ToJsonString()} {afterSplit.ToJsonString()})");

                WriteFixture("hang.asl", "startup { while (true) { } }");
                client.Request(new JsonObject { ["op"] = "load", ["path"] = Path.Combine(dir, "hang.asl"), ["baseDir"] = dir }, timeout);
                bool timedOut = Throws<AslHostException>(() => client.Request(new JsonObject { ["op"] = "run", ["action"] = "startup" }, TimeSpan.FromSeconds(3)));
                Check(timedOut && client.HasExited, "a hanging script is stopped by killing the host");
            }
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private static bool Throws<T>(Action action) where T : Exception
    {
        try { action(); return false; }
        catch (T) { return true; }
    }
}
