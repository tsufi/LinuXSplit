using System.Globalization;
using System.Runtime.InteropServices;
using LinuxSplit.Asl;

if (!OperatingSystem.IsLinux() || !Environment.Is64BitProcess)
{
    Console.Error.WriteLine("LinuxSplit Probe requires 64-bit Linux.");
    return 1;
}
try
{
    switch (args)
    {
        case ["self-test", .. var only]:
            return ProbeSelfTest.Run(only);
        case ["web-demo", var demoSeconds, var demoPort, .. var demoTheme] when int.TryParse(demoSeconds, out int seconds) && int.TryParse(demoPort, out int port) && demoTheme.Length <= 1:
        {
            // Serves a demo run on every built-in web layout (no user data); prints the display URLs.
            var run = LinuxSplit.Timing.Run.Create("Demo Game", "Any%", "-Intro", "-Keycard", "{Facility}Escape", "Boss", "Final");
            for (int i = 0; i < run.Segments.Count; i++)
                run.Segments[i].PersonalBestSplitTime = new LinuxSplit.Timing.TimePair(TimeSpan.FromSeconds(60 * (i + 1)), null);
            var engine = new LinuxSplit.Timing.TimerEngine(run);
            var settings = new LinuxSplit.Configuration.WebServerSettings { Port = port };
            foreach (var (id, name, _) in LinuxSplit.Web.BuiltinWebLayouts.All)
                settings.Displays.Add(new LinuxSplit.Configuration.WebDisplay { Name = name, Layout = "builtin:" + id, Transparent = id == "obs-timer", Fps = 30 });
            var source = new DemoSource(engine);
            var demoThemes = new LinuxSplit.Web.ThemeStore(Path.Combine(Path.GetTempPath(), $"lxs-demo-themes-{Environment.ProcessId}"));
            if (demoTheme is [var zip])
            {
                string themeId = demoThemes.Import(zip).Id;
                settings.Displays.Add(new LinuxSplit.Configuration.WebDisplay { Name = "Theme", Layout = "theme:" + themeId, Transparent = true });
                settings.Displays.Add(new LinuxSplit.Configuration.WebDisplay { Name = "Theme opaque", Layout = "theme:" + themeId, Transparent = false });
            }
            using var server = new LinuxSplit.Web.DisplayServer(source, () => settings, demoThemes);
            server.Start();
            engine.Execute(LinuxSplit.Timing.TimerCommand.Start);
            Thread.Sleep(1200);
            engine.Execute(LinuxSplit.Timing.TimerCommand.Split, LinuxSplit.Timing.CommandSource.Asl);
            server.NotifyChanged();
            foreach (var d in settings.Displays) Console.WriteLine($"{d.Layout}{(d.Transparent ? "+transparent" : "")} {server.DisplayUrl(d)}");
            Console.Out.Flush();
            Thread.Sleep(TimeSpan.FromSeconds(seconds));
            server.Stop();
            try { Directory.Delete(Path.Combine(Path.GetTempPath(), $"lxs-demo-themes-{Environment.ProcessId}"), true); } catch (DirectoryNotFoundException) { }
            return 0;
        }
        case ["browser-shot", var shotUrl, var shotOut]:
        {
            // Developer tool: local URL → PNG with real alpha (headless Chromium-based browser).
            var shots = BrowserShot.Capture(shotUrl, 640, 300, [2500]).GetAwaiter().GetResult();
            File.WriteAllBytes(shotOut, shots[0]);
            return 0;
        }
        case ["community-self-test"]:
            return CommunityTests.SelfTest();
        case ["community-example", var exampleDir]:
            return CommunityTests.BuildExample(Path.GetFullPath(exampleDir), Environment.CurrentDirectory);
        case ["community-validate", var indexLocation]:
        {
            // For index maintainers and contributors: download and validate every entry like LinuXSplit would (temporary stores only).
            string scratch = Path.Combine(Path.GetTempPath(), $"lxs-community-validate-{Guid.NewGuid():N}");
            try
            {
                if (Directory.Exists(indexLocation) || File.Exists(indexLocation)) indexLocation = Path.GetFullPath(indexLocation);
            var (valid, problems) = LinuxSplit.Community.CommunityValidator.ValidateAsync(LinuxSplit.Community.CommunitySource.Parse(indexLocation),
                    new LinuxSplit.Community.CommunityClient(Path.Combine(scratch, "cache")), Path.Combine(scratch, "stores")).GetAwaiter().GetResult();
                foreach (var problem in problems) Console.WriteLine("PROBLEM: " + problem);
                Console.WriteLine($"{valid} valid entr{(valid == 1 ? "y" : "ies")}, {problems.Count} problem(s).");
                return problems.Count == 0 && valid > 0 ? 0 : 1;
            }
            catch (LinuxSplit.Community.CommunityException ex) { Console.Error.WriteLine(ex.Message); return 1; }
            finally { try { Directory.Delete(scratch, true); } catch (IOException) { } }
        }
        case ["community-hash", var hashFile]:
        {
            byte[] bytes = File.ReadAllBytes(hashFile);
            Console.WriteLine($"{{ \"sha256\": \"{LinuxSplit.Community.CommunityIndex.Sha256Hex(bytes)}\", \"size\": {bytes.Length} }}");
            return 0;
        }
        case ["web-self-test"]:
            return WebDisplayTests.SelfTest() == 0 && WebTransparencyTests.SelfTest() == 0 ? WebFpsTests.SelfTest() : 3;
        case ["visual-self-test"]:
            return VisualProfileTests.SelfTest() == 0 && VisualRecognitionTests.SelfTest() == 0 && VisualAdvancedTests.SelfTest() == 0 ? VisualPackageTests.SelfTest() : 1;
        case ["wasm-self-test"]:
            return LinuxSplit.Wasm.WasmRuntimeTests.SelfTest();
        case ["find-asl", var aslName]:
        {
            var matches = Proc.FindByAslName(aslName).ToArray();
            foreach (var p in matches) Console.WriteLine($"PID {p.Pid}: {p.Name}");
            if (matches.Length == 0) Console.Error.WriteLine($"No process matches ASL state(\"{aslName}\").");
            return matches.Length == 0 ? 2 : 0;
        }
        case ["scan-rel", var relProcess, var relOffsetText, var relSignature]
            when int.TryParse(relOffsetText, out int relOffset):
        {
            var matches = Proc.FindByAslName(relProcess).ToArray();
            if (matches.Length != 1)
            {
                Console.Error.WriteLine($"Found {matches.Length} processes for state(\"{relProcess}\"); need exactly one.");
                return 2;
            }
            string module = matches[0].ImageName;
            if (RelativeScan.FindModuleBase(matches[0].Pid, module) is not ulong moduleBase)
            {
                Console.Error.WriteLine($"No offset-zero mapping of {module} in PID {matches[0].Pid}.");
                return 2;
            }
            var rel = RelativeScan.ScanRel(matches[0].Pid, moduleBase, relOffset, SignaturePattern.Parse(relSignature));
            if (!rel.Success)
            {
                Console.Error.WriteLine($"PID {matches[0].Pid} {module} @ 0x{moduleBase:X}: {rel.Error}");
                return 2;
            }
            Console.WriteLine($"PID {matches[0].Pid} {module} @ 0x{moduleBase:X}: match 0x{rel.Match:X}, " +
                $"displacement {rel.Displacement}, address 0x{rel.Address:X}");
            return 0;
        }
        case ["read-string", var strPid, var strAddress, var strLength, var strType, .. var strOffsets]
            when int.TryParse(strPid, out int stringPid) && stringPid > 0 && TryHex(strAddress, out ulong stringBase) &&
                 int.TryParse(strLength, out int stringLength) &&
                 Enum.TryParse(strType, ignoreCase: true, out ReadStringType stringType) &&
                 strOffsets.All(o => TryHexSigned(o, out _)):
        {
            long[] offsets = strOffsets.Select(o => { TryHexSigned(o, out long v); return v; }).ToArray();
            var str = MemoryStrings.ReadAt(stringPid, stringBase, 8, stringLength, stringType, offsets);
            if (!str.Success)
            {
                Console.Error.WriteLine(str.Error);
                return 2;
            }
            Console.WriteLine($"\"{str.Value}\" ({str.Value!.Length} chars)");
            return 0;
        }
        case ["wasm-check", .. var wasmFiles] when wasmFiles.Length > 0:
        {
            // Each module runs in its own isolated host (no files, no game needed) for a few updates; prints the
            // settings it declares, its messages and whether it trapped. Nothing is written.
            int bad = 0;
            foreach (string f in wasmFiles)
            {
                var engine = new LinuxSplit.Timing.TimerEngine(LinuxSplit.Timing.Run.Create("check", "any%", "1", "2", "3")) { ActiveAutoSplitter = LinuxSplit.Timing.CommandSource.Wasm };
                var messages = new List<string>();
                using var session = new AslSession(engine, m => { lock (messages) messages.Add(m); }, LinuxSplit.Timing.CommandSource.Wasm);
                var load = session.LoadWasm(f, null, fileAccess: false);
                string result;
                int widgets = 0;
                if ((bool?)load["ok"] != true) result = "LOAD FAILED: " + load["error"];
                else
                {
                    session.Start();
                    AslTick? last = null;
                    for (int i = 0; i < 20 && last?.Trapped != true; i++) last = session.Tick();
                    widgets = session.Settings()["widgets"]?.AsArray().Count ?? 0;
                    var status = session.Status();
                    result = last!.Trapped ? "TRAPPED: " + last.Errors.FirstOrDefault()
                        : $"ok (tick rate {status["tickRate"]}, {status["handles"]} handles, memory {(long?)status["memoryBytes"] / 1024} KiB)";
                    session.Stop();
                }
                if (!result.StartsWith("ok", StringComparison.Ordinal)) bad++;
                Console.WriteLine($"{Path.GetFileName(f)}: {result}; {widgets} settings" +
                                  (load["usesWasi"] is { } w && (bool)w ? (load["opensFiles"] is { } o && (bool)o ? "; WASI (opens files)" : "; WASI") : "") +
                                  (messages.Count > 0 ? $"; {messages.Count} messages, first: {messages[0][..Math.Min(100, messages[0].Length)]}" : ""));
            }
            Console.WriteLine($"{wasmFiles.Length - bad}/{wasmFiles.Length} ran without errors");
            return bad == 0 ? 0 : 2;
        }
        case ["storage-fuzz", .. var storageFuzz]:
            return OnDemandStorageTests.Run(storageFuzz.Length > 0 ? int.Parse(storageFuzz[0]) : 5000, storageFuzz.Length > 1 ? int.Parse(storageFuzz[1]) : 1);
        case ["analytics-fuzz", .. var analyticsArgs]:
            return AnalyticsTests.Run(analyticsArgs.Length > 0 ? int.Parse(analyticsArgs[0]) : 2000, analyticsArgs.Length > 1 ? int.Parse(analyticsArgs[1]) : 1);
        case ["storage-faults", .. var faultArgs]:
            return FaultInjection.Run(faultArgs.Length > 0 ? int.Parse(faultArgs[0]) : 12);
        case ["fault-child", .. var childArgs]:
            return FaultInjection.ChildMain(childArgs);
        case ["storage-soak", .. var soakArgs]:
            return StorageSoak.Run(soakArgs.Length > 0 ? double.Parse(soakArgs[0], System.Globalization.CultureInfo.InvariantCulture) : 60, soakArgs.Length > 1 ? soakArgs[1] : null);
        case ["dbj-bench", .. var dbjArgs]:
            return DbjBenchmark.Run(dbjArgs);
        case ["storage-benchmark", .. var benchSizes]:
            return StorageBenchmark.Run(benchSizes);
        case ["library-check", .. var libraryFiles] when libraryFiles.Length > 0:
            return StorageBenchmark.Check(libraryFiles);
        case ["lss-check", .. var lssFiles] when lssFiles.Length > 0:
        {
            // Read-only: loads each file, writes a copy to a temporary file, reloads it and compares everything.
            int bad = 0;
            foreach (string f in lssFiles)
            {
                var (run, report) = LinuxSplit.Configuration.LssFile.Load(f);
                string temp = Path.Combine(Path.GetTempPath(), $"lss-check-{Environment.ProcessId}.lss");
                LinuxSplit.Configuration.LssFile.Save(run, temp);
                var (again, _) = LinuxSplit.Configuration.LssFile.Load(temp);
                File.Delete(temp);
                bool same = LinuxSplit.Configuration.LssFile.Fingerprint(run) == LinuxSplit.Configuration.LssFile.Fingerprint(again);
                if (!same)
                {
                    bad++;
                    var x = LinuxSplit.Configuration.LssFile.Fingerprint(run).Split('\n');
                    var y = LinuxSplit.Configuration.LssFile.Fingerprint(again).Split('\n');
                    int i = Enumerable.Range(0, Math.Min(x.Length, y.Length)).FirstOrDefault(k => x[k] != y[k]);
                    Console.WriteLine($"  first difference (line {i}):\n    {x[i][..Math.Min(300, x[i].Length)]}\n    {y[i][..Math.Min(300, y[i].Length)]}");
                }
                Console.WriteLine($"{f}\n  round trip: {(same ? "identical" : "DIFFERENT")}\n  " + report.Describe().Replace("\n", "\n  "));
            }
            return bad == 0 ? 0 : 2;
        }
        case ["integration-demo", var lsPortText, var apiPortText, var secondsText]:
        {
            // A demo timer with the LiveSplit Server and the integration API on localhost (for trying clients).
            string dir = Path.Combine(Path.GetTempPath(), $"lxs-integration-demo-{Environment.ProcessId}");
            Directory.CreateDirectory(dir);
            try { return Phase13Tests.Demo(int.Parse(lsPortText), int.Parse(apiPortText), int.Parse(secondsText), dir); }
            finally { Directory.Delete(dir, true); }
        }
        case ["components-self-test"]:
            return ComponentTests.SelfTest();
        case ["style-self-test"]:
            return StyleTests.SelfTest();
        case ["style-bench"]:
            return StyleTests.Bench();
        case ["label-value-self-test"]:
            return LabelValueTests.SelfTest();
        case ["sound-self-test"]:
            return SoundTests.SelfTest();
        case ["layout-editor-self-test"]:
            return LayoutEditorTests.SelfTest();
        case ["run-editor-self-test"]:
            return RunEditorTests.SelfTest();
        case ["maintenance-fuzz", .. var fuzzArgs]:
        {
            // Stage G.2 verification: incremental against full FixSplits on many random timer sessions.
            var failed = new List<string>();
            IncrementalMaintenanceTests.Fuzz(fuzzArgs.Length > 0 ? int.Parse(fuzzArgs[0]) : 5000, fuzzArgs.Length > 1 ? int.Parse(fuzzArgs[1]) : 1,
                (ok, what) => { if (!ok) failed.Add(what); else Console.WriteLine("PASS: " + what); });
            foreach (var f in failed) Console.WriteLine("FAIL: " + f);
            return failed.Count == 0 ? 0 : 3;
        }
        case ["large-history-profile", .. var sizes]:
            return LargeHistoryProfile.Run(sizes.Length > 0 ? int.Parse(sizes[0]) : 200, sizes.Length > 1 ? int.Parse(sizes[1]) : 20000);
        case ["comparisons-self-test"]:
            return ComparisonTests.SelfTest();
        case ["phase13-self-test"]:
            return Phase13Tests.SelfTest();
        case ["layout-compat-self-test"]:
            return LayoutTests.SelfTest() == 0 && LayoutCompatTests.SelfTest() == 0 && RunEditorTests.SelfTest() == 0 ? TimerFormatTests.SelfTest() : 3;
        case ["lsl-check", .. var lslFiles] when lslFiles.Length > 0:
        {
            // Read-only: converts each LiveSplit layout (assets go to a temporary folder) and prints the import report.
            string assets = Path.Combine(Path.GetTempPath(), $"lsl-check-{Environment.ProcessId}");
            foreach (string f in lslFiles)
            {
                var (layout, report) = LinuxSplit.Layout.LslFile.Import(f, assets);
                Console.WriteLine($"{f}\n  components: {string.Join(", ", layout.Components.Select(c => c.DisplayName))}\n  " +
                    report.Describe().Replace("\n", "\n  "));
                // Export without changes must reproduce the file (only the version attribute may differ).
                var original = System.Xml.Linq.XElement.Parse(File.ReadAllText(f).TrimStart('\uFEFF'));
                var exported = System.Xml.Linq.XElement.Parse(LinuxSplit.Layout.LslFile.Export(layout).Xml[LinuxSplit.Layout.LslFile.Export(layout).Xml.IndexOf('<', 1)..]);
                original.SetAttributeValue("version", "1.6.1");
                var differences = LayoutTests.XmlDifferences(original, exported);
                Console.WriteLine(differences.Count == 0 ? "  unchanged export: identical" : "  unchanged export: DIFFERENT\n    " + string.Join("\n    ", differences.Take(20)));
            }
            if (Directory.Exists(assets)) Directory.Delete(assets, recursive: true);
            return 0;
        }
        case ["timer", .. var timerArgs]:
            return TimerConsoleCommand.Run(timerArgs);
        case ["asl-run", .. var runArgs]:
            return AslRunCommand.Run(runArgs);
        case ["pe-version", var peFile]:
        {
            var v = PeVersionInfo.TryRead(peFile);
            if (v is null) { Console.Error.WriteLine("No version resource found."); return 2; }
            Console.WriteLine($"ProductVersion: {v.ProductVersion}\nFileVersion: {v.FileVersion}\nProductName: {v.ProductName}\n" +
                $"Fixed file version: {v.FileMajorPart}.{v.FileMinorPart}.{v.FileBuildPart}.{v.FilePrivatePart}");
            return 0;
        }
        case ["asl-host"]:
            return AslHostServer.Run();
        case ["compile-asl", .. var compileArgs] when compileArgs.Length > 0:
            return AslCompileCommand.Run(compileArgs);
        case ["parse-asl", .. var aslFiles] when aslFiles.Length > 0:
            return AslReport.ParseFiles(aslFiles);
        case ["scan", var processName, var signature]:
        {
            var matches = Proc.Find(processName).ToArray();
            if (matches.Length != 1)
            {
                Console.Error.WriteLine($"Found {matches.Length} matches; use find and scan-pid to choose a PID.");
                return 2;
            }
            return SignatureScan.ScanModule(matches[0].Pid, processName, SignaturePattern.Parse(signature));
        }
        case ["scan-pid", var scanPid, var scanModule, var scanSignature]
            when int.TryParse(scanPid, out int scanTarget) && scanTarget > 0:
            return SignatureScan.ScanModule(scanTarget, scanModule, SignaturePattern.Parse(scanSignature));
        case ["read-u32", var readPid, var addressText]
            when int.TryParse(readPid, out int targetPid) && targetPid > 0 &&
                 ulong.TryParse(addressText.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                     ? addressText[2..] : addressText, NumberStyles.HexNumber,
                     CultureInfo.InvariantCulture, out ulong address):
        {
            uint value = MemoryAccess.ReadUInt32(targetPid, address);
            Console.WriteLine($"0x{address:X}: 0x{value:X8} ({value})");
            return 0;
        }
        case ["find", var name]:
        {
            var matches = Proc.Find(name).ToArray();
            foreach (var p in matches) Console.WriteLine($"PID {p.Pid}: {p.Name}");
            if (matches.Length == 0) Console.Error.WriteLine("No exact process matches. Start the game first.");
            return matches.Length == 0 ? 2 : 0;
        }
        case ["probe", var name]:
        {
            var matches = Proc.Find(name).ToArray();
            if (matches.Length != 1)
            {
                Console.Error.WriteLine($"Found {matches.Length} matches; use find and probe-pid to choose a PID.");
                return 2;
            }
            return Probe(matches[0].Pid, name);
        }
        case ["probe-pid", var pidText, var module] when int.TryParse(pidText, out int pid) && pid > 0:
            return Probe(pid, module);
        default:
            Console.WriteLine("LinuxSplit Phase 0 | Read-only process probe\n  self-test\n  find re9.exe\n  probe re9.exe\n  probe-pid <PID> <module-name>\n  read-u32 <PID> <hex-address>\n  scan <process-name> <pattern>\n  scan-pid <PID> <module-name> <pattern>\n  parse-asl <file.asl>...  (parse only; never executes the script)\n  pe-version <file.exe>  (Windows version resource)\n  timer [--segments a,b,c]  (console timer; keys or commands on stdin)\n  asl-run <file.asl> [--base-dir <dir>] [--segments <n>] [--seconds <s>] [--watch a,b] [--all] [--quiet]  (console ASL test mode)\n  compile-asl [--base-dir <dir>] [--run <action>]... [--summary] <file.asl>...  (isolated host process)\n  find-asl <state-process-name>\n  scan-rel <state-process-name> <operand-offset> <pattern>\n  read-string <PID> <hex-base> <bytes> <autodetect|ascii|utf8|utf16> [hex-offsets...]  (64-bit pointers)");
            return 1;
    }
}
catch (FormatException ex)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
{
    Console.Error.WriteLine(ex.Message);
    Console.Error.WriteLine("The process may have exited or Linux may deny access. Do not run the timer as root.");
    return 3;
}

static bool TryHex(string text, out ulong value) =>
    ulong.TryParse(text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? text[2..] : text,
        NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);

static bool TryHexSigned(string text, out long value)
{
    bool negative = text.StartsWith('-');
    bool ok = TryHex(negative ? text[1..] : text, out ulong magnitude) && magnitude <= long.MaxValue;
    value = ok ? (negative ? -(long)magnitude : (long)magnitude) : 0;
    return ok;
}

static int Probe(int pid, string module)
{
    Console.WriteLine($"PID: {pid}; module: {module}");
    var maps = Proc.Maps(pid).Where(m => m.Offset == 0 && m.Readable &&
        string.Equals(Path.GetFileName(m.Path), module, StringComparison.OrdinalIgnoreCase)).ToArray();
    if (maps.Length == 0)
    {
        Console.Error.WriteLine("No readable offset-zero module mapping found. Wine module discovery needs further investigation for this process.");
        return 2;
    }
    foreach (var map in maps)
    {
        Console.WriteLine($"Candidate: 0x{map.Start:X} {map.Path}");
        var result = Memory.Read(pid, map.Start, 2);
        if (result.Error != 0)
        {
            Console.Error.WriteLine($"Read failed (errno {result.Error}): {Marshal.GetPInvokeErrorMessage(result.Error)}");
            if (result.Error == 1 || result.Error == 13)
                Console.Error.WriteLine("Check cat /proc/sys/kernel/yama/ptrace_scope. Permission denial is not a game crash; no security settings were changed.");
            continue;
        }
        if (result.Bytes.Length != 2)
        {
            Console.Error.WriteLine("Short read; no signature verified.");
            continue;
        }
        Console.WriteLine($"Signature: {Convert.ToHexString(result.Bytes)}");
        if (result.Bytes[0] == 0x4D && result.Bytes[1] == 0x5A)
        {
            Console.WriteLine("PASS: read the Windows executable MZ signature from live process memory.");
            return 0;
        }
    }
    Console.Error.WriteLine("No verified MZ signature. This probe does not yet support every Wine mapping arrangement.");
    return 3;
}

internal static class Proc
{
    internal record Match(int Pid, string Name);
    internal record Mapping(ulong Start, ulong End, ulong Offset, bool Readable, string Path);

    internal static IEnumerable<Match> Find(string name)
    {
        foreach (var directory in Directory.EnumerateDirectories("/proc"))
        {
            if (!int.TryParse(Path.GetFileName(directory), out var pid)) continue;
            string comm, firstArg;
            try
            {
                comm = File.ReadAllText(Path.Combine(directory, "comm")).Trim();
                firstArg = File.ReadAllText(Path.Combine(directory, "cmdline")).Split('\0', 2)[0];
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            // Wine may expose a Windows-style executable path in argv[0].
            string exe = Path.GetFileName(firstArg.Replace('\\', '/'));
            if (string.Equals(comm, name, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(exe, name, StringComparison.OrdinalIgnoreCase))
                yield return new Match(pid, comm);
        }
    }

    internal record AslMatch(int Pid, string Name, string ImageName);

    /// <summary>
    /// LiveSplit (Windows) finds <c>state("name")</c> processes with Process.GetProcessesByName: the image file
    /// name without a trailing ".exe", compared case-insensitively. Under Proton, argv[0] holds the Windows path
    /// (e.g. Z:\...\re9.exe) and /proc/pid/comm is limited to 15 characters, so argv[0] is the primary source.
    /// The ASL name itself is not normalised: like LiveSplit, state("re9.exe") does not match (see ASL103).
    /// </summary>
    internal static string ProcessNameOf(string imagePath)
    {
        string name = Path.GetFileName(imagePath.Replace('\\', '/'));
        return name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
    }

    internal static bool MatchesAslName(string aslName, string comm, string argv0)
    {
        if (aslName.Length == 0) return false;
        if (argv0.Length > 0 && string.Equals(ProcessNameOf(argv0), aslName, StringComparison.OrdinalIgnoreCase))
            return true;
        // comm is the fallback when argv[0] is empty or rewritten; it is only trusted when not truncated.
        return comm.Length is > 0 and < 15 &&
            string.Equals(ProcessNameOf(comm), aslName, StringComparison.OrdinalIgnoreCase);
    }

    internal static IEnumerable<AslMatch> FindByAslName(string aslName)
    {
        foreach (var directory in Directory.EnumerateDirectories("/proc"))
        {
            if (!int.TryParse(Path.GetFileName(directory), out var pid)) continue;
            string comm, firstArg;
            try
            {
                comm = File.ReadAllText(Path.Combine(directory, "comm")).Trim();
                firstArg = File.ReadAllText(Path.Combine(directory, "cmdline")).Split('\0', 2)[0];
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            if (!MatchesAslName(aslName, comm, firstArg)) continue;
            string image = Path.GetFileName(firstArg.Replace('\\', '/'));
            yield return new AslMatch(pid, comm, image.Length > 0 ? image : comm);
        }
    }

    internal static int SelfTest()
    {
        (string Asl, string Comm, string Argv0, bool Expected)[] cases =
        [
            ("re9", "re9.exe", @"Z:\home\u\.steam\steamapps\common\RE9\re9.exe", true),
            ("RE9", "re9.exe", @"C:\Games\re9.EXE", true),                     // case-insensitive
            ("re9", "re9.exe", "", true),                                       // comm fallback
            ("re9.exe", "re9.exe", @"Z:\re9.exe", false),                     // like LiveSplit
            ("re9", "re9launcher.exe", @"Z:\re9launcher.exe", false),         // no prefix matching
            ("SomeLongGameName", "SomeLongGameNam", @"C:\x\SomeLongGameName.exe", true), // comm truncated to 15
            ("SomeLongGameNam", "SomeLongGameNam", @"C:\x\SomeLongGameName.exe", false), // truncated comm not trusted
            ("game.x86_64", "game.x86_64", "./game.x86_64", true),             // native Linux, other extension kept
            ("Celeste", "Celeste", "/opt/celeste/Celeste", true),
            ("game", "game.dll", "game.dll", false),                           // only .exe is stripped
            ("", "x", "x", false),
        ];
        var bad = cases.Where(c => MatchesAslName(c.Asl, c.Comm, c.Argv0) != c.Expected).ToArray();
        foreach (var c in bad) Console.Error.WriteLine($"FAIL: ASL process name: state(\"{c.Asl}\") vs comm={c.Comm} argv0={c.Argv0}.");
        if (bad.Length > 0) return 3;
        Console.WriteLine("PASS: ASL process-name matching (Proton argv[0], .exe stripping, case, truncated comm).");
        return 0;
    }

    internal static IEnumerable<Mapping> Maps(int pid)
    {
        foreach (var line in File.ReadLines($"/proc/{pid}/maps"))
        {
            // Limit splitting so paths containing spaces remain intact.
            var fields = line.Split(' ', 6, StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length != 6) continue;
            var range = fields[0].Split('-', 2);
            if (range.Length != 2 || !ulong.TryParse(range[1], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var end) ||
                !ulong.TryParse(range[0], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var start) ||
                !ulong.TryParse(fields[2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var offset)) continue;
            string path = fields[5].TrimStart();
            if (path.EndsWith(" (deleted)", StringComparison.Ordinal)) path = path[..^10];
            if (end <= start) continue;
            yield return new Mapping(start, end, offset, fields[1].StartsWith('r'), path);
        }
    }
}

internal static class Memory
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Iovec { public nint Base; public nuint Length; }

    [DllImport("libc.so.6", SetLastError = true)]
    private static extern nint process_vm_readv(int pid, ref Iovec local, nuint localCount,
        ref Iovec remote, nuint remoteCount, nuint flags);

    internal record Result(byte[] Bytes, int Error);

    internal static unsafe Result Read(int pid, ulong address, int length)
    {
        if (length is < 1 or > 4096) throw new ArgumentOutOfRangeException(nameof(length));
        byte[] buffer = new byte[length];
        fixed (byte* ptr = buffer)
        {
            var local = new Iovec { Base = (nint)ptr, Length = (nuint)length };
            var remote = new Iovec { Base = unchecked((nint)address), Length = (nuint)length };
            nint count = process_vm_readv(pid, ref local, 1, ref remote, 1, 0);
            if (count < 0) return new Result([], Marshal.GetLastPInvokeError());
            return new Result(buffer[..(int)count], 0);
        }
    }

    internal static unsafe int SelfTest()
    {
        byte[] expected = [0x4C, 0x53, 0x50, 0x01];
        fixed (byte* ptr = expected)
        {
            var result = Read(Environment.ProcessId, (ulong)ptr, expected.Length);
            if (result.Error != 0 || !result.Bytes.SequenceEqual(expected))
            {
                Console.Error.WriteLine($"FAIL: self memory read (errno {result.Error}).");
                return 3;
            }
        }
        Console.WriteLine("PASS: process_vm_readv returned expected bytes from this process.");
        return 0;
    }
}

sealed class DemoSource(LinuxSplit.Timing.TimerEngine engine) : LinuxSplit.Web.IDisplaySource
{
    public LinuxSplit.Timing.TimerDisplayState State() => engine.Snapshot();
    public double NowMs => engine.Clock.Now.TotalMilliseconds;
    public LinuxSplit.Layout.LayoutDocument? Layout(string spec) => LinuxSplit.Layout.LayoutDocument.CreateDefault();
    public LinuxSplit.Layout.AutosplitterInfo? Autosplitter => null;
    public IReadOnlySet<int>? ToggledSections => null;
}
