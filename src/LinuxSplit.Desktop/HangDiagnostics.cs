using System.Diagnostics;
using System.Runtime.InteropServices;

namespace LinuxSplit.Desktop;

/// <summary>
/// When a self-test stops making progress: writes what can explain the hang into <c>dir</c> before the process ends —
/// native stacks of every thread (gdb, when installed) and a .NET dump with heap (the runtime's createdump; managed
/// stacks can be read from it with dotnet-dump or ClrMD). Linux only. On systems that restrict debugging to parent
/// processes (Yama ptrace_scope 1), this process allows tracing just before starting the tools. Best effort: every
/// step has a time limit and failures are only reported.
/// </summary>
internal static class HangDiagnostics
{
    [DllImport("libc", SetLastError = true)]
    private static extern int prctl(int option, nint arg2, nint arg3, nint arg4, nint arg5);

    public static void Capture(string dir)
    {
        if (!OperatingSystem.IsLinux()) return;
        try
        {
            Directory.CreateDirectory(dir);
            prctl(0x59616d61 /* PR_SET_PTRACER */, -1 /* any process of this user */, 0, 0, 0);
            int pid = Environment.ProcessId;
            string? gdb = new[] { "/usr/bin/gdb", "/bin/gdb" }.FirstOrDefault(File.Exists);
            if (gdb is not null)
                RunTool(gdb, ["-p", pid.ToString(), "-batch", "-iex", "set debuginfod enabled off", "-ex", "set pagination off", "-ex", "info threads", "-ex", "thread apply all bt 40"], Path.Combine(dir, "native-stacks.txt"), 120);
            string createdump = Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "createdump");
            if (File.Exists(createdump))
                RunTool(createdump, ["--withheap", "-f", Path.Combine(dir, "core.%d"), pid.ToString()], Path.Combine(dir, "createdump.txt"), 300);
            Console.Error.WriteLine($"hang diagnostics: {dir}");
        }
        catch (Exception ex) { Console.Error.WriteLine("hang diagnostics failed: " + ex.Message); }
    }

    /// <summary>
    /// Runs a tool with its output going straight to a file (through /bin/sh). Never through a pipe read by this
    /// process: gdb and createdump stop every thread here, including one that would read the pipe, so a full pipe would
    /// block the tool for ever.
    /// </summary>
    private static void RunTool(string program, string[] args, string output, int seconds)
    {
        static string Quote(string s) => "'" + s.Replace("'", "'\\''") + "'";
        var start = new ProcessStartInfo("/bin/sh") { UseShellExecute = false };
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add($"exec {Quote(program)} {string.Join(' ', args.Select(Quote))} > {Quote(output)} 2>&1 < /dev/null");
        start.Environment["DEBUGINFOD_URLS"] = ""; // never download debug symbols (slow, and needs the network)
        using var p = Process.Start(start)!;
        if (!p.WaitForExit(seconds * 1000)) { try { p.Kill(true); } catch (InvalidOperationException) { } }
    }
}
