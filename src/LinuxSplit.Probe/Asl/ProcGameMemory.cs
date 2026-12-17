using System.Buffers.Binary;
using System.Runtime.InteropServices;
using LinuxSplit.Compat;
using LiveSplit.ComponentUtil;

namespace LinuxSplit.Asl;

/// <summary>
/// <see cref="IGameMemory"/> for a Linux (or Wine/Proton) process: reads with process_vm_readv (read-only by
/// construction) and lists PE modules from /proc/pid/maps. Wine maps each PE image with a file-offset-0 mapping
/// whose first bytes are the MZ header; SizeOfImage and the entry point come from the in-memory PE header.
/// </summary>
public sealed class ProcGameMemory : IGameMemory
{
    private readonly ulong _startTime;
    private readonly string _imageName;
    private IReadOnlyList<ProcessModuleWow64Safe> _modules = [];
    private long? _modulesReadAt;
    private bool? _is64Bit;

    public ProcGameMemory(int pid, string processName, string imageName)
    {
        Id = pid;
        ProcessName = processName;
        _imageName = imageName;
        _startTime = StartTime(pid) ?? throw new IOException($"Process {pid} does not exist.");
    }

    public int Id { get; }
    public string ProcessName { get; }

    /// <summary>From the main module's PE optional-header magic (PE32+ = 64-bit); 64-bit if unknown.</summary>
    public bool Is64Bit => _is64Bit ??= Modules.Count == 0 || ReadPeMagic((long)Modules[0].BaseAddress) != 0x10B;

    /// <summary>True once the PID is gone or reused by a different process (start time changed).</summary>
    public bool HasExited => StartTime(Id) != _startTime;

    /// <summary>Process start time in clock ticks since boot (field 22 of /proc/pid/stat), or null.</summary>
    public static ulong? StartTime(int pid)
    {
        try
        {
            string stat = File.ReadAllText($"/proc/{pid}/stat");
            string[] fields = stat[(stat.LastIndexOf(')') + 2)..].Split(' ');
            return ulong.Parse(fields[19]); // field 22 overall; fields here start at field 3.
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException or IndexOutOfRangeException)
        {
            return null;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Iovec
    {
        public nint Base;
        public nuint Length;
    }

    [DllImport("libc", SetLastError = true)]
    private static extern nint process_vm_readv(int pid, ref Iovec local, nuint localCount, ref Iovec remote, nuint remoteCount, nuint flags);

    public unsafe bool TryRead(long address, Span<byte> buffer)
    {
        if (buffer.Length == 0) return true;
        if (address <= 0 || (ulong)address > ulong.MaxValue - (ulong)buffer.Length) return false;
        fixed (byte* ptr = buffer)
        {
            var local = new Iovec { Base = (nint)ptr, Length = (nuint)buffer.Length };
            var remote = new Iovec { Base = (nint)address, Length = (nuint)buffer.Length };
            return process_vm_readv(Id, ref local, 1, ref remote, 1, 0) == buffer.Length;
        }
    }

    /// <summary>PE modules, main module (argv[0] image) first; re-read at most once per second.</summary>
    public IReadOnlyList<ProcessModuleWow64Safe> Modules
    {
        get
        {
            long now = Environment.TickCount64;
            if (now - _modulesReadAt < 1000) return _modules; // null (never read) compares false
            _modulesReadAt = now;
            try { _modules = ReadModules(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            return _modules;
        }
    }

    private List<ProcessModuleWow64Safe> ReadModules()
    {
        var result = new List<ProcessModuleWow64Safe>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var map in Proc.Maps(Id))
        {
            if (map.Offset != 0 || !map.Readable || map.Path.Length == 0 || !seen.Add(map.Path)) continue;
            string ext = Path.GetExtension(map.Path).ToLowerInvariant();
            if (ext is not (".exe" or ".dll")) continue;
            if (ReadPeHeader((long)map.Start) is not var (sizeOfImage, entryPoint)) continue;
            string path = map.Path;
            result.Add(new ProcessModuleWow64Safe
            {
                BaseAddress = (IntPtr)(long)map.Start,
                ModuleMemorySize = sizeOfImage,
                EntryPointAddress = entryPoint == 0 ? IntPtr.Zero : (IntPtr)((long)map.Start + entryPoint),
                FileName = path,
                ModuleName = Path.GetFileName(path),
                VersionInfoProvider = () => PeVersionInfo.TryRead(path) ?? new ModuleVersionInfo { FileName = path },
            });
        }
        int main = result.FindIndex(m => string.Equals(m.ModuleName, _imageName, StringComparison.OrdinalIgnoreCase));
        if (main > 0) (result[0], result[main]) = (result[main], result[0]);
        return result;
    }

    /// <summary>SizeOfImage and AddressOfEntryPoint from an in-memory PE header, or null if not a PE image.</summary>
    private (int SizeOfImage, uint EntryPoint)? ReadPeHeader(long baseAddress)
    {
        Span<byte> dos = stackalloc byte[64];
        if (!TryRead(baseAddress, dos) || dos[0] != 'M' || dos[1] != 'Z') return null;
        int peOffset = BinaryPrimitives.ReadInt32LittleEndian(dos[0x3C..]);
        if (peOffset is < 64 or > 4096) return null;
        Span<byte> header = stackalloc byte[24 + 60];
        if (!TryRead(baseAddress + peOffset, header) || BinaryPrimitives.ReadUInt32LittleEndian(header) != 0x00004550) return null;
        var optional = header[24..];
        return (BinaryPrimitives.ReadInt32LittleEndian(optional[56..]), BinaryPrimitives.ReadUInt32LittleEndian(optional[16..]));
    }

    private ushort ReadPeMagic(long baseAddress)
    {
        Span<byte> buf = stackalloc byte[4];
        if (!TryRead(baseAddress + 0x3C, buf)) return 0;
        int peOffset = BinaryPrimitives.ReadInt32LittleEndian(buf);
        Span<byte> magic = stackalloc byte[2];
        return TryRead(baseAddress + peOffset + 24, magic) ? BinaryPrimitives.ReadUInt16LittleEndian(magic) : (ushort)0;
    }
}

/// <summary>Finds and attaches to ASL <c>state("name")</c> processes on Linux, newest first (as LiveSplit does).</summary>
public interface IGameConnector
{
    IGameMemory? Connect(string aslProcessName);
}

public sealed class LinuxGameConnector : IGameConnector
{
    public IGameMemory? Connect(string aslProcessName)
    {
        foreach (var match in Proc.FindByAslName(aslProcessName)
                     .Select(m => (Match: m, Start: ProcGameMemory.StartTime(m.Pid) ?? 0))
                     .OrderByDescending(m => m.Start)
                     .ThenByDescending(m => m.Match.Pid)) // start time has 10 ms resolution; break ties by PID
        {
            try { return new ProcGameMemory(match.Match.Pid, aslProcessName, match.Match.ImageName); }
            catch (IOException) { } // exited meanwhile
        }
        return null;
    }
}
