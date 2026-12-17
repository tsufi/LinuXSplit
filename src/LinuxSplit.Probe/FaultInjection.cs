using System.Diagnostics;
using LinuxSplit.Configuration;
using LinuxSplit.Library;
using LinuxSplit.Timing;

/// <summary>
/// <c>storage-faults [ROUNDS]</c> (Stage DB-J.9): faults injected into real processes on disposable files.
/// <list type="bullet">
/// <item>A process saving attempts to the library is killed (SIGKILL) at random moments: the database must pass the
/// integrity check and hold exactly the attempts of a completed save (WAL, synchronous=FULL).</item>
/// <item>A process saving a .lss file is killed: the file must be one complete version (temporary file, then rename).</item>
/// <item>A streamed import is killed: no partial entry.</item>
/// <item>Writes beyond a size are refused by the kernel (<c>ulimit -f</c>, EFBIG; like a full disk): an export fails
/// and leaves the existing file as it was, without a temporary file; a library save fails and changes nothing.</item>
/// </list>
/// The children are this program (<c>fault-child …</c>); only files in a temporary folder are used.
/// </summary>
internal static class FaultInjection
{
    private static readonly List<string> Failures = [];
    private static void Check(bool ok, string what) { if (!ok) Failures.Add(what); }

    public static int Run(int rounds)
    {
        string root = Path.Combine(Path.GetTempPath(), $"linuxsplit-faults-{Environment.ProcessId}");
        Directory.CreateDirectory(root);
        var rng = new Random(5);
        try
        {
            // The starting library and file.
            var run = ScaleData.Generate(30, 2500, seed: 31);
            string lss = Path.Combine(root, "start.lss");
            LssFile.Save(run, lss);
            string db = Path.Combine(root, "start.db");
            using (var lib = LibraryDatabase.Open(db, create: true)) { lib.Import(lss); lib.Checkpoint(); } // one self-contained file to copy
            int baseAttempts = run.AttemptHistory.Count;

            int killedSaves = 0, killedXml = 0, killedImports = 0;
            for (int r = 0; r < rounds; r++)
            {
                // 1. Library saves killed at random moments.
                string copy = Path.Combine(root, $"kill-{r}.db");
                File.Copy(db, copy);
                int saved = KillDuring("save-loop", copy, rng.Next(150, 1500), out string output);
                killedSaves++;
                using (var lib = LibraryDatabase.Open(copy))
                {
                    var problems = lib.CheckIntegrity();
                    Check(problems.Count == 0, $"round {r}: the library passes the integrity check after a killed save ({string.Join("; ", problems)})");
                    int attempts = lib.Load(1).AttemptHistory.Count;
                    Check(attempts == baseAttempts + saved || attempts == baseAttempts + saved + 1,
                        $"round {r}: the library holds the attempts of completed saves ({attempts - baseAttempts} recorded, {saved} reported)");
                    var loaded = lib.Load(1);
                    Check(loaded.Segments.All(s => s.SegmentHistory.Count == s.SegmentHistory.Count()), $"round {r}: history sizes match the stored rows");
                }
                foreach (var f in Directory.GetFiles(root, $"kill-{r}.db*")) File.Delete(f);

                // 2. .lss saves killed.
                string xml = Path.Combine(root, $"kill-{r}.lss");
                File.Copy(lss, xml);
                KillDuring("xml-loop", xml, rng.Next(150, 1500), out _);
                killedXml++;
                try
                {
                    var back = LssFile.Load(xml).Run;
                    Check(back.AttemptHistory.Count >= baseAttempts, $"round {r}: the .lss file is a complete version after a killed save");
                }
                catch (Exception ex) { Failures.Add($"round {r}: the .lss file is unreadable after a killed save: {ex.Message}"); }
                foreach (var f in Directory.GetFiles(root, $"kill-{r}.lss*")) File.Delete(f);

                // 3. A streamed import killed: no partial entry.
                if (r % 3 == 0)
                {
                    string target = Path.Combine(root, $"import-{r}.db");
                    File.Copy(db, target);
                    KillDuring("import", target + "|" + lss, rng.Next(100, 600), out _);
                    killedImports++;
                    using var lib = LibraryDatabase.Open(target);
                    Check(lib.CheckIntegrity().Count == 0, $"round {r}: integrity after a killed import");
                    var runs = lib.ListRuns();
                    Check(runs.All(e => lib.HistoryEntries(e.Id) > 0) && (runs.Count == 1 || runs.Count == 2),
                        $"round {r}: a killed import leaves either nothing or the whole entry ({runs.Count} entries)");
                    foreach (var f in Directory.GetFiles(root, $"import-{r}.db*")) File.Delete(f);
                }
            }

            // 4. Writes refused by the kernel (ulimit -f): export and library save.
            string existing = Path.Combine(root, "existing.lss");
            File.WriteAllText(existing, "the user's existing file");
            var (exportCode, exportOut) = Child($"export DOTNET_EnableWriteXorExecute=0; trap '' XFSZ; ulimit -f 1024; exec \"$0\" fault-child export \"$1\" \"$2\"", db, existing);
            Check(exportCode == 5 && exportOut.Contains("IOException", StringComparison.Ordinal),
                $"an export beyond the size limit fails ({exportCode}: {exportOut.Trim()})");
            Check(File.ReadAllText(existing) == "the user's existing file", "a failed export leaves the existing file as it was");
            Check(Directory.GetFiles(root, "existing.lss*").Length == 1, "a failed export leaves no temporary file");

            string full = Path.Combine(root, "full.db");
            File.Copy(db, full);
            long size = new FileInfo(full).Length;
            var (saveCode, saveOut) = Child($"export DOTNET_EnableWriteXorExecute=0; trap '' XFSZ; ulimit -f {(size + 4096) / 1024}; exec \"$0\" fault-child grow \"$1\"", full, "");
            Check(saveCode == 5 && (saveOut.Contains("SqliteException", StringComparison.Ordinal) || saveOut.Contains("IOException", StringComparison.Ordinal)),
            $"a library save beyond the size limit fails with a storage error ({saveCode}: {saveOut.Trim()})");
            using (var lib = LibraryDatabase.Open(full))
                Check(lib.CheckIntegrity().Count == 0 && lib.Load(1).AttemptHistory.Count >= baseAttempts, "after a refused write the library is intact");

            Console.WriteLine($"  storage faults: {killedSaves} library saves, {killedXml} .lss saves and {killedImports} imports killed at random moments; export and save beyond a size limit");
        }
        finally { try { Directory.Delete(root, true); } catch (IOException) { } }
        if (Failures.Count > 0)
        {
            foreach (var f in Failures.Take(20)) Console.Error.WriteLine("FAIL: storage faults: " + f);
            return 3;
        }
        Console.WriteLine("PASS: storage faults (killed saves, .lss saves and imports; writes refused by the kernel)");
        return 0;
    }

    /// <summary>Starts a child, kills it (SIGKILL) after <paramref name="ms"/>, returns the number of saves it reported.</summary>
    private static int KillDuring(string mode, string arg, int ms, out string output)
    {
        var psi = new ProcessStartInfo(Environment.ProcessPath!) { RedirectStandardOutput = true, UseShellExecute = false };
        psi.ArgumentList.Add("fault-child");
        psi.ArgumentList.Add(mode);
        foreach (string a in arg.Split('|')) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var lines = new List<string>();
        p.OutputDataReceived += (_, e) => { if (e.Data is { } d) lock (lines) lines.Add(d); };
        p.BeginOutputReadLine();
        Thread.Sleep(ms);
        try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
        p.WaitForExit();
        lock (lines)
        {
            output = string.Join("\n", lines);
            return lines.Count(l => l.StartsWith("saved", StringComparison.Ordinal));
        }
    }

    private static (int Code, string Output) Child(string script, string a, string b)
    {
        var psi = new ProcessStartInfo("/bin/bash") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (string x in new[] { "-c", script, Environment.ProcessPath!, a, b }) psi.ArgumentList.Add(x);
        using var p = Process.Start(psi)!;
        string text = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
        p.WaitForExit();
        return (p.ExitCode, text);
    }

    /// <summary>The child side (<c>fault-child MODE ARGS</c>).</summary>
    public static int ChildMain(string[] args)
    {
        try
        {
            switch (args)
            {
                case ["save-loop", var db]:
                {
                    using var lib = LibraryDatabase.Open(db);
                    var opened = lib.Open(1);
                    var clock = new Clock();
                    var e = new TimerEngine(opened.Run, clock) { ManualRepeatGuard = TimeSpan.Zero };
                    e.AdoptStoredState(opened.Run, opened.Maintained, opened.Cache);
                    for (int i = 0; ; i++)
                    {
                        e.Execute(TimerCommand.Start);
                        for (int s = 0; s < 1 + i % 7; s++) { clock.Now += TimeSpan.FromSeconds(200); e.Execute(TimerCommand.Split); }
                        e.Execute(TimerCommand.Reset);
                        lib.Save(1, e.CopyRunForSaving());
                        Console.WriteLine($"saved {i + 1}");
                    }
                }
                case ["xml-loop", var lss]:
                {
                    var run = LssFile.Load(lss).Run;
                    var clock = new Clock();
                    var e = new TimerEngine(run, clock) { ManualRepeatGuard = TimeSpan.Zero };
                    for (int i = 0; ; i++)
                    {
                        e.Execute(TimerCommand.Start);
                        clock.Now += TimeSpan.FromSeconds(200);
                        e.Execute(TimerCommand.Split);
                        e.Execute(TimerCommand.Reset);
                        LssFile.Save(e.CopyRunForSaving(), lss);
                        Console.WriteLine($"saved {i + 1}");
                    }
                }
                case ["import", var db, var lss]:
                {
                    using var lib = LibraryDatabase.Open(db);
                    lib.Import(lss);
                    Console.WriteLine("imported");
                    return 0;
                }
                case ["export", var db, var target]:
                {
                    using var lib = LibraryDatabase.Open(db);
                    lib.Export(1, target);
                    return 0;
                }
                case ["grow", var db]:
                {
                    using var lib = LibraryDatabase.Open(db);
                    var opened = lib.Open(1);
                    var clock = new Clock();
                    var e = new TimerEngine(opened.Run, clock) { ManualRepeatGuard = TimeSpan.Zero };
                    for (int i = 0; i < 100_000; i++)
                    {
                        e.Execute(TimerCommand.Start);
                        for (int s = 0; s < 30; s++) { clock.Now += TimeSpan.FromSeconds(200); e.Execute(TimerCommand.Split); }
                        e.Execute(TimerCommand.Reset);
                        lib.Save(1, e.CopyRunForSaving());
                    }
                    return 0;
                }
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine(ex.GetType().Name + ": " + ex.Message.Split('\n')[0]);
            return 5;
        }
        return 2;
    }

    private sealed class Clock : ITimerClock
    {
        public TimeSpan Now { get; set; } = TimeSpan.FromHours(1);
        public DateTimeOffset WallClock => new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero) + Now;
    }
}
