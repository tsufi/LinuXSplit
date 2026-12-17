using System.Runtime.InteropServices;

namespace LinuxSplit.Asl;

/// <summary>
/// Hardening applied by the ASL host process to itself before any script code runs:
/// <list type="bullet">
/// <item><c>PR_SET_NO_NEW_PRIVS</c>: no privilege gain through setuid/file capabilities.</item>
/// <item>Core dumps off (<c>RLIMIT_CORE = 0</c>).</item>
/// <item>seccomp filter on all threads (TSYNC) that makes <c>ptrace</c> and <c>process_vm_writev</c> fail with
/// EPERM, so script code cannot write to or take control of the game through those calls. Only x86_64 native
/// syscalls are allowed; the x32 ABI and other architectures' syscall tables fail with EPERM.</item>
/// </list>
/// Not covered (known limitation): opening <c>/proc/&lt;pid&gt;/mem</c> for writing. Landlock cannot be used
/// because it also blocks process_vm_readv to processes outside the sandbox (the game).
/// </summary>
internal static class AslSandbox
{
    private const int PR_SET_NO_NEW_PRIVS = 38;
    private const int RLIMIT_CORE = 4;
    private const long SYS_SECCOMP = 317;
    private const long SECCOMP_SET_MODE_FILTER = 1;
    private const long SECCOMP_FILTER_FLAG_TSYNC = 1;
    private const uint AUDIT_ARCH_X86_64 = 0xC000003E;
    private const uint SECCOMP_RET_ALLOW = 0x7FFF0000;
    private const uint SECCOMP_RET_ERRNO_EPERM = 0x00050000 | 1;
    internal const long SYS_PTRACE = 101;
    internal const long SYS_PROCESS_VM_WRITEV = 311;

    [StructLayout(LayoutKind.Sequential)]
    private struct SockFilter(ushort code, byte jt, byte jf, uint k)
    {
        public ushort Code = code;
        public byte Jt = jt;
        public byte Jf = jf;
        public uint K = k;
    }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct SockFprog
    {
        public ushort Len;
        public SockFilter* Filter;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RLimit
    {
        public ulong Cur;
        public ulong Max;
    }

    [DllImport("libc", SetLastError = true)]
    private static extern int prctl(int option, ulong arg2, ulong arg3, ulong arg4, ulong arg5);

    [DllImport("libc", SetLastError = true)]
    private static extern int setrlimit(int resource, ref RLimit limit);

    [DllImport("libc", SetLastError = true)]
    private static extern unsafe long syscall(long number, long arg1, long arg2, void* arg3);

    /// <summary>Applies all restrictions; returns a description of what was applied or why not.</summary>
    internal static unsafe string Apply()
    {
        var notes = new List<string>();
        var core = new RLimit();
        notes.Add(setrlimit(RLIMIT_CORE, ref core) == 0 ? "core dumps off" : $"RLIMIT_CORE failed ({Marshal.GetLastPInvokeError()})");
        if (prctl(PR_SET_NO_NEW_PRIVS, 1, 0, 0, 0) != 0)
            return string.Join(", ", notes.Append($"no_new_privs failed ({Marshal.GetLastPInvokeError()}); seccomp not applied"));
        notes.Add("no_new_privs");
        if (RuntimeInformation.ProcessArchitecture != Architecture.X64)
            return string.Join(", ", notes.Append($"seccomp not applied on {RuntimeInformation.ProcessArchitecture}"));

        // BPF jumps are relative to the next instruction; index 7 is the EPERM return.
        SockFilter[] program =
        [
            new(0x20, 0, 0, 4),                          // 0: A = arch
            new(0x15, 0, 5, AUDIT_ARCH_X86_64),          // 1: arch != x86_64 -> 7
            new(0x20, 0, 0, 0),                          // 2: A = syscall number
            new(0x35, 3, 0, 0x40000000),                 // 3: x32 ABI -> 7
            new(0x15, 2, 0, (uint)SYS_PTRACE),           // 4: ptrace -> 7
            new(0x15, 1, 0, (uint)SYS_PROCESS_VM_WRITEV),// 5: process_vm_writev -> 7
            new(0x06, 0, 0, SECCOMP_RET_ALLOW),          // 6: allow
            new(0x06, 0, 0, SECCOMP_RET_ERRNO_EPERM),    // 7: fail with EPERM
        ];
        fixed (SockFilter* filter = program)
        {
            var prog = new SockFprog { Len = (ushort)program.Length, Filter = filter };
            if (syscall(SYS_SECCOMP, SECCOMP_SET_MODE_FILTER, SECCOMP_FILTER_FLAG_TSYNC, &prog) != 0)
                return string.Join(", ", notes.Append($"seccomp failed ({Marshal.GetLastPInvokeError()})"));
        }
        notes.Add("seccomp: ptrace and process_vm_writev denied");
        return string.Join(", ", notes);
    }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct Iovec
    {
        public void* Base;
        public nuint Length;
    }

    /// <summary>Tries a harmless process_vm_writev to this process (same bytes back); returns errno or 0.</summary>
    internal static unsafe int ProbeProcessVmWritev()
    {
        long value = 0x1234;
        var local = new Iovec { Base = &value, Length = sizeof(long) };
        var remote = new Iovec { Base = &value, Length = sizeof(long) };
        long result = syscall6(SYS_PROCESS_VM_WRITEV, Environment.ProcessId, &local, 1, &remote, 1, 0);
        return result < 0 ? Marshal.GetLastPInvokeError() : 0;
    }

    [DllImport("libc", EntryPoint = "syscall", SetLastError = true)]
    private static extern unsafe long syscall6(long number, long pid, Iovec* local, ulong localCount, Iovec* remote, ulong remoteCount, ulong flags);

    /// <summary>NoNewPrivs and Seccomp lines of /proc/self/status.</summary>
    internal static string Status() => string.Join(", ", File.ReadLines("/proc/self/status")
        .Where(l => l.StartsWith("NoNewPrivs:") || l.StartsWith("Seccomp:"))
        .Select(l => l.Replace("\t", " ")));
}
