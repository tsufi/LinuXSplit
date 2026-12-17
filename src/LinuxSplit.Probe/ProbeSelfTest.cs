using LinuxSplit.Asl;

/// <summary>
/// <c>self-test [group…]</c>: runs every test group (or only the named ones) and reports each result. A failing group no
/// longer stops the groups after it, so one failure cannot hide others; the exit code is 3 when any group failed.
/// </summary>
internal static class ProbeSelfTest
{
    private static readonly (string Name, Func<int> Run)[] Groups =
    [
        ("memory", Memory.SelfTest), ("memory-access", MemoryAccess.SelfTest), ("signature-scan", SignatureScan.SelfTest),
        ("memory-watcher", MemoryWatcherTests.SelfTest), ("relative-scan", RelativeScan.SelfTest), ("memory-strings", MemoryStrings.SelfTest),
        ("processes", Proc.SelfTest), ("asl-parser", AslParserTests.SelfTest), ("asl-compiler", AslCompilerTests.SelfTest),
        ("asl-runtime", AslRuntimeTests.SelfTest), ("timer-engine", TimerEngineTests.SelfTest), ("layouts", LayoutTests.SelfTest),
        ("layout-compat", LayoutCompatTests.SelfTest), ("run-editor", RunEditorTests.SelfTest), ("layout-editor", LayoutEditorTests.SelfTest),
        ("components", ComponentTests.SelfTest), ("style", StyleTests.SelfTest), ("label-value", LabelValueTests.SelfTest),
        ("sound", SoundTests.SelfTest), ("comparisons", ComparisonTests.SelfTest), ("timer-formats", TimerFormatTests.SelfTest),
        ("phase13", Phase13Tests.SelfTest), ("modes", ModeTests.SelfTest), ("web-displays", WebDisplayTests.SelfTest),
        ("web-transparency", WebTransparencyTests.SelfTest), ("web-fps", WebFpsTests.SelfTest), ("community", CommunityTests.SelfTest),
        ("visual-profiles", VisualProfileTests.SelfTest), ("visual-recognition", VisualRecognitionTests.SelfTest),
        ("visual-advanced", VisualAdvancedTests.SelfTest), ("visual-packages", VisualPackageTests.SelfTest),
        ("wasm", LinuxSplit.Wasm.WasmRuntimeTests.SelfTest), ("storage", StorageTests.SelfTest), ("storage-ondemand", OnDemandStorageTests.SelfTest),
        ("analytics", AnalyticsTests.SelfTest), ("companions", CompanionTests.SelfTest), ("diagnostics", DiagnosticsTests.SelfTest),
        ("session-statistics", SessionStatisticsTests.SelfTest), ("practice", PracticeTests.SelfTest), ("hostile-files", HostileFileTests.SelfTest),
    ];

    public static int Run(string[] only)
    {
        var unknown = only.Where(o => Groups.All(g => g.Name != o)).ToList();
        if (unknown.Count > 0)
        {
            Console.Error.WriteLine($"unknown test group(s): {string.Join(", ", unknown)}; groups: {string.Join(", ", Groups.Select(g => g.Name))}");
            return 2;
        }
        var failed = new List<string>();
        foreach (var (name, run) in Groups.Where(g => only.Length == 0 || only.Contains(g.Name)))
        {
            int code;
            try { code = run(); }
            catch (Exception ex) { Console.WriteLine($"FAIL: {name}: {ex.GetType().Name}: {ex.Message}"); code = 1; }
            if (code != 0) failed.Add(name);
        }
        Console.WriteLine(failed.Count == 0 ? "PROBE SELF-TEST PASSED" : $"PROBE SELF-TEST FAILED: {string.Join(", ", failed)}");
        return failed.Count == 0 ? 0 : 3;
    }
}
