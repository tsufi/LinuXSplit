using System.Globalization;
using System.Runtime.InteropServices;

namespace LinuxSplit.Wasm;

/// <summary>One line of /proc/pid/maps.</summary>
public sealed record WasmMapRange(ulong Start, ulong End, bool Read, bool Write, bool Execute, string Path)
{
    public ulong Size => End - Start;
}

/// <summary>
/// A process attached by an auto splitter (livesplit-auto-splitting <c>process::Process</c>), Linux implementation.
/// Memory is only ever read (process_vm_readv). Memory ranges are re-read at most once per second and liveness is
/// checked at most once per second, as upstream.
/// </summary>
public sealed class WasmProcess
{
    private readonly Func<DateTime> _now;
    private List<WasmMapRange> _ranges = [];
    private DateTime _nextRangeCheck;
    private DateTime _nextOpenCheck;
    private bool _open = true;

    private WasmProcess(int pid, ulong startTime, string? exe, Func<DateTime> now)
    {
        Pid = pid;
        StartTime = startTime;
        Path = exe;
        _now = now;
        _nextRangeCheck = now();
        _nextOpenCheck = now() + TimeSpan.FromSeconds(1);
    }

    public int Pid { get; }
    public ulong StartTime { get; }

    /// <summary>The executable's native path (/proc/pid/exe), if readable.</summary>
    public string? Path { get; }

    public string Name => Path is null ? "<Unnamed Process>" : System.IO.Path.GetFileName(Path);

    // ---- Finding processes ----

    public sealed record Entry(int Pid, string Comm, string Argv0, ulong StartTime);

    /// <summary>All processes (pid, comm, argv[0], start time in clock ticks).</summary>
    public static List<Entry> List()
    {
        var list = new List<Entry>();
        foreach (var dir in Directory.EnumerateDirectories("/proc"))
        {
            if (!int.TryParse(System.IO.Path.GetFileName(dir), NumberStyles.None, CultureInfo.InvariantCulture, out int pid)) continue;
            if (ReadStat(pid) is not { } stat) continue;
            string argv0 = "";
            try { argv0 = File.ReadAllText($"/proc/{pid}/cmdline").Split('\0', 2)[0]; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            list.Add(new Entry(pid, stat.Comm, argv0, stat.StartTime));
        }
        return list;
    }

    /// <summary>
    /// Upstream compares the name sysinfo reports, which on Linux is the 15-byte comm, with the requested name
    /// truncated to 15 bytes. Wine/Proton processes are also matched by the file name in argv[0] (which may be a
    /// Windows path), so names longer than 15 characters are matched exactly.
    /// </summary>
    public static bool Matches(Entry e, string name)
    {
        if (name.Length == 0) return false;
        byte[] bytes = System.Text.Encoding.UTF8.GetBytes(name);
        string truncated = System.Text.Encoding.UTF8.GetString(bytes, 0, Math.Min(15, bytes.Length));
        if (e.Comm == truncated) return true;
        string image = System.IO.Path.GetFileName(e.Argv0.Replace('\\', '/'));
        return image.Length > 0 && image == name;
    }

    /// <summary>The most recently started matching process (higher PID on a tie), or null.</summary>
    public static WasmProcess? AttachByName(string name, IReadOnlyList<Entry> processes, Func<DateTime>? now = null)
    {
        var best = processes.Where(e => Matches(e, name)).OrderBy(e => e.StartTime).ThenBy(e => e.Pid).LastOrDefault();
        return best is null ? null : Open(best.Pid, now);
    }

    /// <summary>Opens a process by PID, or null if it does not exist.</summary>
    public static WasmProcess? Open(int pid, Func<DateTime>? now = null)
    {
        if (pid <= 0 || ReadStat(pid) is not { } stat) return null;
        string? exe = null;
        try { exe = new FileInfo($"/proc/{pid}/exe").LinkTarget; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return new WasmProcess(pid, stat.StartTime, exe, now ?? (() => DateTime.UtcNow));
    }

    private static (string Comm, ulong StartTime)? ReadStat(int pid)
    {
        try
        {
            string stat = File.ReadAllText($"/proc/{pid}/stat");
            int open = stat.IndexOf('('), close = stat.LastIndexOf(')');
            if (open < 0 || close < open) return null;
            var fields = stat[(close + 2)..].Split(' ');
            // Field 22 (starttime) is index 19 after "pid (comm)".
            return fields.Length > 19 && ulong.TryParse(fields[19], CultureInfo.InvariantCulture, out ulong start)
                ? (stat[(open + 1)..close], start) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    // ---- State ----

    /// <summary>False once the process has exited (or its PID was reused); checked at most once per second.</summary>
    public bool IsOpen()
    {
        var now = _now();
        if (now >= _nextOpenCheck)
        {
            _open = ReadStat(Pid) is { } stat && stat.StartTime == StartTime;
            _nextOpenCheck = now + TimeSpan.FromSeconds(1);
        }
        return _open;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Iovec { public nint Base; public nuint Length; }

    [DllImport("libc", SetLastError = true)]
    private static extern nint process_vm_readv(int pid, ref Iovec local, nuint localCount, ref Iovec remote, nuint remoteCount, nuint flags);

    /// <summary>Reads exactly <paramref name="buffer"/>.Length bytes; false on any failure or partial read.</summary>
    public unsafe bool Read(ulong address, Span<byte> buffer)
    {
        if (buffer.Length == 0) return true;
        fixed (byte* p = buffer)
        {
            var local = new Iovec { Base = (nint)p, Length = (nuint)buffer.Length };
            var remote = new Iovec { Base = unchecked((nint)address), Length = (nuint)buffer.Length };
            return process_vm_readv(Pid, ref local, 1, ref remote, 1, 0) == buffer.Length;
        }
    }

    // ---- Memory ranges and modules ----

    public static List<WasmMapRange> ParseMaps(IEnumerable<string> lines)
    {
        var list = new List<WasmMapRange>();
        foreach (string line in lines)
        {
            var f = line.Split(' ', 6, StringSplitOptions.RemoveEmptyEntries);
            if (f.Length < 5) continue;
            var range = f[0].Split('-', 2);
            if (range.Length != 2 || f[1].Length < 3 ||
                !ulong.TryParse(range[0], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong start) ||
                !ulong.TryParse(range[1], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong end) || end <= start) continue;
            string path = f.Length == 6 ? f[5].TrimStart() : "";
            if (path.EndsWith(" (deleted)", StringComparison.Ordinal)) path = path[..^10];
            list.Add(new WasmMapRange(start, end, f[1][0] == 'r', f[1][1] == 'w', f[1][2] == 'x', path));
        }
        return list;
    }

    /// <summary>Refreshes the memory ranges if a second has passed; false if they cannot be read.</summary>
    private bool RefreshRanges()
    {
        var now = _now();
        if (now < _nextRangeCheck) return true;
        _nextRangeCheck = now + TimeSpan.FromSeconds(1);
        try
        {
            _ranges = ParseMaps(File.ReadLines($"/proc/{Pid}/maps"));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _ranges = [];
            return false;
        }
    }

    /// <summary>Rust's Path::ends_with: the trailing path components are equal (so "re9.exe" matches ".../re9.exe" but "9.exe" does not).</summary>
    public static bool PathEndsWith(string path, string suffix)
    {
        if (path.Length == 0) return false;
        var p = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var s = suffix.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (s.Length == 0) return suffix.Length == 0 || (suffix.StartsWith('/') && path.StartsWith('/') && p.Length == 0);
        if (suffix.StartsWith('/')) return path.StartsWith('/') && p.SequenceEqual(s);
        return s.Length <= p.Length && p[^s.Length..].SequenceEqual(s);
    }

    public ulong? ModuleAddress(string module)
    {
        if (!RefreshRanges()) return null;
        return _ranges.FirstOrDefault(r => PathEndsWith(r.Path, module))?.Start;
    }

    /// <summary>The PE SizeOfImage if the module starts with a valid PE header, else the size of all its mappings.</summary>
    public ulong? ModuleSize(string module)
    {
        if (!RefreshRanges()) return null;
        var ranges = _ranges.Where(r => PathEndsWith(r.Path, module)).ToList();
        if (ranges.Count == 0) return null;
        ulong mapped = 0;
        foreach (var r in ranges) mapped += r.Size;
        return PeSizeOfImage(ranges[0].Start, Read) ?? mapped;
    }

    public string? ModulePath(string module)
    {
        if (!RefreshRanges()) return null;
        return _ranges.FirstOrDefault(r => PathEndsWith(r.Path, module)) is { } r ? WasiPath.FromNative(r.Path) ?? "" : null;
    }

    public int? RangeCount() => RefreshRanges() ? _ranges.Count : null;
    public WasmMapRange? Range(ulong index) => index < (ulong)_ranges.Count ? _ranges[(int)index] : null;

    /// <summary>MemoryRangeFlags: 1 (valid) | READ 2 | WRITE 4 | EXECUTE 8 | PATH 16.</summary>
    public static ulong Flags(WasmMapRange r) =>
        1UL | (r.Read ? 2UL : 0) | (r.Write ? 4UL : 0) | (r.Execute ? 8UL : 0) | (r.Path.Length > 0 ? 16UL : 0);

    public delegate bool ReadMemory(ulong address, Span<byte> buffer);

    /// <summary>process/linux.rs read_pe_size_of_image: validated SizeOfImage from the DOS/PE/optional headers.</summary>
    public static ulong? PeSizeOfImage(ulong module, ReadMemory read)
    {
        Span<byte> dos = stackalloc byte[0x40];
        if (!read(module, dos) || dos[0] != 'M' || dos[1] != 'Z') return null;
        uint peOffset = BitConverter.ToUInt32(dos[0x3C..]);
        if (peOffset < 0x40) return null;
        ulong pe = module + peOffset;
        if (pe < module) return null;
        Span<byte> coff = stackalloc byte[0x18];
        if (!read(pe, coff) || coff[0] != 'P' || coff[1] != 'E' || coff[2] != 0 || coff[3] != 0) return null;
        ushort sections = BitConverter.ToUInt16(coff[6..]);
        if (sections is < 1 or > 96) return null;
        ushort optionalSize = BitConverter.ToUInt16(coff[20..]);
        Span<byte> opt = stackalloc byte[0x40];
        if (!read(pe + 0x18, opt)) return null;
        ushort magic = BitConverter.ToUInt16(opt);
        int minimum = magic switch { 0x10B => 0x60, 0x20B => 0x70, _ => -1 };
        if (minimum < 0 || optionalSize < minimum) return null;
        uint alignment = BitConverter.ToUInt32(opt[0x20..]);
        uint sizeOfImage = BitConverter.ToUInt32(opt[0x38..]);
        uint sizeOfHeaders = BitConverter.ToUInt32(opt[0x3C..]);
        ulong headerEnd = (ulong)peOffset + 0x18 + optionalSize;
        if (alignment == 0 || sizeOfImage == 0 || sizeOfImage % alignment != 0 || sizeOfHeaders == 0 ||
            sizeOfHeaders > sizeOfImage || headerEnd > sizeOfHeaders) return null;
        return sizeOfImage;
    }
}
