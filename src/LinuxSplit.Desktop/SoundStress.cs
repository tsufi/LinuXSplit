using System.Diagnostics;
using System.Runtime.InteropServices;

namespace LinuxSplit.Desktop;

/// <summary>
/// <c>linuxsplit --sound-stress [rounds]</c>: repeats the sound player's risky paths with stand-in player scripts (no
/// sound reaches any output): the desktop self-test's player sequence (default device, chosen device, unplugged device,
/// removed player), rapid replacement while a player runs, disposal during playback and a player that fails at start.
/// Each round must finish within 30 s; afterwards no stand-in player may still run. Prints one line per 50 rounds.
/// On Linux the process allows a debugger to attach (only in this test mode) so a hang can be inspected with gdb.
/// </summary>
internal static class SoundStress
{
    [DllImport("libc", SetLastError = true)]
    private static extern int prctl(int option, nint arg2, nint arg3, nint arg4, nint arg5);

    private const string PactlJson = """[{"name":"game_sink","description":"Game"}]""";

    public static int Run(string[] args)
    {
        int rounds = args.Length > 0 && int.TryParse(args[0], out int r) ? r : 500;
        if (OperatingSystem.IsLinux()) prctl(0x59616d61 /* PR_SET_PTRACER */, -1 /* any */, 0, 0, 0);
        string root = Path.Combine(Path.GetTempPath(), $"linuxsplit-sound-stress-{Environment.ProcessId}");
        Directory.CreateDirectory(root);
        Console.WriteLine($"sound-stress: pid {Environment.ProcessId}, {rounds} rounds, folder {root}");
        int failures = 0;
        long last = Environment.TickCount64;
        string step = "start";
        var watchdog = new Thread(() =>
        {
            while (true)
            {
                Thread.Sleep(1000);
                if (Environment.TickCount64 - Volatile.Read(ref last) > 30_000)
                {
                    Console.WriteLine($"HANG: no progress for 30 s at step: {Volatile.Read(ref step)} (pid {Environment.ProcessId}); waiting 10 min for a debugger");
                    Thread.Sleep(600_000);
                    Environment.Exit(5);
                }
            }
        }) { IsBackground = true };
        watchdog.Start();
        var sw = Stopwatch.StartNew();
        try
        {
            // Deterministic check of the lock-order case first: a player's Exited event is delayed while .NET holds the
            // Process object's lock, and the next sound starts during that delay (it inspects the previous player).
            for (int i = 1; i <= Math.Min(20, rounds); i++)
            {
                Volatile.Write(ref step, $"exit-race {i}");
                Volatile.Write(ref last, Environment.TickCount64);
                failures += ExitRace(Path.Combine(root, "race-" + i));
            }
            Console.WriteLine($"sound-stress: exit race x{Math.Min(20, rounds)} done, {failures} failures, {sw.Elapsed.TotalSeconds:0.0} s");
            // Brute force: players that end at once (/bin/true), started back to back, so each new sound inspects a
            // player that is exiting at that moment, while .NET raises its Exited event on a pool thread.
            if (File.Exists("/bin/true"))
            {
                int plays = int.TryParse(Environment.GetEnvironmentVariable("LXS_SOUND_STRESS_PLAYS"), out int n) ? n : 20 * rounds;
                using var output = new ProcessSoundOutput(null, "/bin/true", (_, _) => PactlJson);
                string none = Path.Combine(root, "none.wav");
                for (int i = 1; i <= plays; i++)
                {
                    if (i % 100 == 0) { Volatile.Write(ref step, $"rapid exits {i}"); Volatile.Write(ref last, Environment.TickCount64); }
                    output.Play(none, 0.5);
                    if (i % 5000 == 0) Console.WriteLine($"sound-stress: rapid exits {i}/{plays}, {sw.Elapsed.TotalSeconds:0.0} s");
                }
                Console.WriteLine($"sound-stress: rapid exits x{plays} done, {sw.Elapsed.TotalSeconds:0.0} s");
            }
            for (int round = 1; round <= rounds; round++)
            {
                void Step(string s) { Volatile.Write(ref step, $"round {round}: {s}"); Volatile.Write(ref last, Environment.TickCount64); }
                string dir = Path.Combine(root, round.ToString());
                foreach (string name in new[] { "pw-play", "paplay", "aplay" })
                {
                    failures += SelfTestSequence(Path.Combine(dir, name), name, Step);
                }
                failures += Replacement(Path.Combine(dir, "replace"), Step);
                Directory.Delete(dir, true);
                if (round % 50 == 0 || round == rounds)
                    Console.WriteLine($"sound-stress: {round}/{rounds} rounds, {failures} failures, {sw.Elapsed.TotalSeconds:0.0} s");
            }
        }
        finally
        {
            Thread.Sleep(300);
            var orphans = Process.GetProcesses().Where(p => { try { return File.ReadAllText($"/proc/{p.Id}/cmdline").Contains(root); } catch { return false; } }).ToList();
            if (orphans.Count > 0) { Console.WriteLine($"FAIL: {orphans.Count} stand-in players still running"); failures++; }
            try { Directory.Delete(root, true); } catch (IOException) { }
        }
        Console.WriteLine(failures == 0 ? "SOUND STRESS PASSED" : $"SOUND STRESS FAILED ({failures})");
        return failures == 0 ? 0 : 1;
    }

    private static void WriteScript(string path, string script)
    {
        File.WriteAllText(path, script);
        if (!OperatingSystem.IsWindows()) // stand-in players are shell scripts (Linux); Windows has no executable bit
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    /// <summary>
    /// The race behind the self-test hang (CI run 140): player 1 exits and its Exited event is raised (under the Process
    /// object's lock) but held for 300 ms; meanwhile the next Play inspects player 1. Must not deadlock.
    /// </summary>
    private static int ExitRace(string dir)
    {
        Directory.CreateDirectory(dir);
        string player = Path.Combine(dir, "pw-play"), wav = Path.Combine(dir, "a.wav"), marker = Path.Combine(dir, "ran");
        WriteScript(player, $"#!/bin/sh\necho x >> '{marker}'\n");
        File.WriteAllBytes(wav, [0]);
        using var entered = new ManualResetEventSlim();
        ProcessSoundOutput.BeforeExitedHandlerForTests = () => { entered.Set(); Thread.Sleep(300); };
        try
        {
            using var output = new ProcessSoundOutput(null, player, (_, _) => PactlJson);
            output.Play(wav, 0.5);
            if (!entered.Wait(5000)) { Console.WriteLine("FAIL exit race: the first player's Exited event was not raised"); return 1; }
            output.Play(wav, 0.5); // inspects the first player while its Exited event holds the Process lock
            for (int i = 0; i < 300 && (!File.Exists(marker) || File.ReadAllLines(marker).Length < 2); i++) Thread.Sleep(10);
            return File.ReadAllLines(marker).Length >= 2 ? 0 : 1;
        }
        finally { ProcessSoundOutput.BeforeExitedHandlerForTests = null; }
    }

    /// <summary>The same sequence as DesktopSelfTest.Audio's player checks.</summary>
    private static int SelfTestSequence(string dir, string name, Action<string> step)
    {
        int bad = 0;
        void Expect(bool ok, string what) { if (!ok) { Console.WriteLine($"FAIL {name}: {what}"); bad++; } }
        Directory.CreateDirectory(dir);
        string argsFile = Path.Combine(dir, "args.txt"), player = Path.Combine(dir, name), wav = Path.Combine(dir, "a.wav");
        WriteScript(player, $"#!/bin/sh\necho \"$@\" >> '{argsFile}'\n");
        File.WriteAllBytes(wav, [0]);
        var log = new List<string>();
        using var output = new ProcessSoundOutput(m => { lock (log) log.Add(m); }, player, (program, _) => program == "aplay" ? "game_sink\n    Game\n" : PactlJson);
        string[] Lines() => File.Exists(argsFile) ? File.ReadAllLines(argsFile) : [];
        bool WaitLines(int n) { for (int i = 0; i < 300 && Lines().Length < n; i++) Thread.Sleep(10); return Lines().Length >= n; }
        step($"{name}: play (default)");
        output.Play(wav, 0.5);
        Expect(WaitLines(1), "first play recorded");
        step($"{name}: set device");
        output.Device = "game_sink";
        step($"{name}: play (chosen device)");
        output.Play(wav, 0.5);
        Expect(WaitLines(2), "second play recorded");
        step($"{name}: play (unplugged)");
        output.Device = "unplugged_sink";
        output.Play(wav, 0.5);
        WaitLines(3);
        step($"{name}: play (unplugged, replacing)");
        output.Play(wav, 0.5);
        Expect(WaitLines(4), "fourth play recorded");
        step($"{name}: removed player");
        File.Delete(player);
        try { output.Play(wav, 1); } catch (Exception ex) { Expect(false, "removed player threw " + ex.GetType().Name); }
        step($"{name}: dispose");
        return bad;
    }

    /// <summary>A player that keeps running: replaced rapidly, then disposed while playing; a player that fails at start.</summary>
    private static int Replacement(string dir, Action<string> step)
    {
        int bad = 0;
        Directory.CreateDirectory(dir);
        string player = Path.Combine(dir, "pw-play"), wav = Path.Combine(dir, "a.wav");
        WriteScript(player, "#!/bin/sh\nexec sleep 5\n");
        File.WriteAllBytes(wav, [0]);
        var output = new ProcessSoundOutput(null, player, (_, _) => PactlJson);
        for (int i = 0; i < 20; i++)
        {
            step($"replace: play {i}");
            output.Play(wav, 0.5);
        }
        step("replace: dispose while playing");
        int? pid = output.CurrentProcessId;
        output.Dispose();
        if (pid is { } p)
        {
            Thread.Sleep(100);
            bool alive = false;
            try { alive = !Process.GetProcessById(p).HasExited; } catch (ArgumentException) { }
            if (alive) { Console.WriteLine("FAIL replace: the player still runs after Dispose"); bad++; }
        }
        step("replace: play after dispose");
        output.Play(wav, 0.5); // ignored
        if (output.CurrentProcessId is not null) { Console.WriteLine("FAIL replace: played after Dispose"); bad++; }

        string failing = Path.Combine(dir, "paplay");
        WriteScript(failing, "#!/bin/sh\nexit 3\n");
        using var quick = new ProcessSoundOutput(null, failing, (_, _) => PactlJson);
        for (int i = 0; i < 10; i++)
        {
            step($"failing player: play {i}");
            quick.Play(wav, 0.5);
        }
        return bad;
    }
}
