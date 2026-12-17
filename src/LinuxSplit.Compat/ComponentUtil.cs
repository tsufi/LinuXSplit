// LiveSplit.ComponentUtil (MIT, see THIRD_PARTY_NOTICES.md): the memory API ASL scripts use through
// game/memory/modules. Read semantics follow LiveSplit's ProcessExtensions, DeepPointer, MemoryWatcher and
// SignatureScanner. Every API that writes to, allocates in or controls the game process compiles but throws.
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using LinuxSplit.Compat;

[assembly: InternalsVisibleTo("LinuxSplit.Probe")]

namespace LiveSplit.ComponentUtil;

/// <summary>Version resource values of a module; empty until the host fills them in.</summary>
public class ModuleVersionInfo
{
    public string FileName { get; set; }
    public string FileVersion { get; set; }
    public string ProductVersion { get; set; }
    public string ProductName { get; set; }
    public string FileDescription { get; set; }
    public string CompanyName { get; set; }
    public int FileMajorPart { get; set; }
    public int FileMinorPart { get; set; }
    public int FileBuildPart { get; set; }
    public int FilePrivatePart { get; set; }
    public int ProductMajorPart { get; set; }
    public int ProductMinorPart { get; set; }
    public int ProductBuildPart { get; set; }
    public int ProductPrivatePart { get; set; }
    public override string ToString() => $"File: {FileName}\nFileVersion: {FileVersion}\nProductVersion: {ProductVersion}";
}

public class ProcessModuleWow64Safe
{
    private ModuleVersionInfo _versionInfo;

    public IntPtr BaseAddress { get; set; }
    public IntPtr EntryPointAddress { get; set; }
    public string FileName { get; set; }
    public int ModuleMemorySize { get; set; }
    public string ModuleName { get; set; }

    /// <summary>Supplies the version resource lazily (LiveSplit reads it from the file on every access).</summary>
    public Func<ModuleVersionInfo> VersionInfoProvider { get; set; }

    /// <summary>
    /// LiveSplit returns System.Diagnostics.FileVersionInfo, which .NET on Linux cannot fill from a Windows PE file;
    /// this type has the same property names.
    /// </summary>
    public ModuleVersionInfo FileVersionInfo => _versionInfo ??= VersionInfoProvider?.Invoke() ?? new ModuleVersionInfo { FileName = FileName };

    public override string ToString() => ModuleName ?? base.ToString();
}

public enum ReadStringType { AutoDetect = 0, ASCII = 1, UTF8 = 2, UTF16 = 3 }

[Flags]
public enum MemPageProtect : uint
{
    PAGE_NOACCESS = 0x01, PAGE_READONLY = 0x02, PAGE_READWRITE = 0x04, PAGE_WRITECOPY = 0x08, PAGE_EXECUTE = 0x10,
    PAGE_EXECUTE_READ = 0x20, PAGE_EXECUTE_READWRITE = 0x40, PAGE_EXECUTE_WRITECOPY = 0x80, PAGE_GUARD = 0x100,
    PAGE_NOCACHE = 0x200, PAGE_WRITECOMBINE = 0x400,
}

public static class ExtensionMethods
{
    public static ProcessModuleWow64Safe MainModuleWow64Safe(this Process p) => p.ModulesWow64Safe()[0];

    public static ProcessModuleWow64Safe[] ModulesWow64Safe(this Process p) => GameProcess.From(p).Memory.Modules.ToArray();

    public static bool Is64Bit(this Process process) => GameProcess.From(process).Memory.Is64Bit;

    public static bool ReadValue<T>(this Process process, IntPtr addr, out T val) where T : struct
    {
        val = default;
        Type type = typeof(T).IsEnum ? Enum.GetUnderlyingType(typeof(T)) : typeof(T);
        if (!ReadValue(process, addr, type, out object boxed)) return false;
        val = typeof(T).IsEnum ? (T)Enum.ToObject(typeof(T), boxed) : (T)boxed;
        return true;
    }

    public static bool ReadValue(Process process, IntPtr addr, Type type, out object val)
    {
        val = null;
        int size = type == typeof(bool) ? 1 : Marshal.SizeOf(type);
        if (!ReadBytes(process, addr, size, out byte[] bytes)) return false;
        val = ResolveToType(bytes, type);
        return true;
    }

    public static bool ReadBytes(this Process process, IntPtr addr, int count, out byte[] val)
    {
        val = null;
        if (count < 0) return false;
        byte[] bytes = new byte[count];
        if (!GameProcess.From(process).Memory.TryRead((long)addr, bytes)) return false;
        val = bytes;
        return true;
    }

    public static bool ReadPointer(this Process process, IntPtr addr, out IntPtr val) =>
        ReadPointer(process, addr, process.Is64Bit(), out val);

    public static bool ReadPointer(this Process process, IntPtr addr, bool is64Bit, out IntPtr val)
    {
        val = IntPtr.Zero;
        if (!ReadBytes(process, addr, is64Bit ? 8 : 4, out byte[] bytes)) return false;
        val = is64Bit ? (IntPtr)BitConverter.ToInt64(bytes, 0) : (IntPtr)BitConverter.ToUInt32(bytes, 0);
        return true;
    }

    public static bool ReadString(this Process process, IntPtr addr, int numBytes, out string str) =>
        ReadString(process, addr, ReadStringType.AutoDetect, numBytes, out str);

    public static bool ReadString(this Process process, IntPtr addr, ReadStringType type, int numBytes, out string str)
    {
        var sb = new StringBuilder(numBytes);
        if (!ReadString(process, addr, type, sb))
        {
            str = string.Empty;
            return false;
        }
        str = sb.ToString();
        return true;
    }

    public static bool ReadString(this Process process, IntPtr addr, StringBuilder sb) =>
        ReadString(process, addr, ReadStringType.AutoDetect, sb);

    /// <summary>Reads exactly <c>sb.Capacity</c> bytes, decodes all of them and cuts at the first NUL.</summary>
    public static bool ReadString(this Process process, IntPtr addr, ReadStringType type, StringBuilder sb)
    {
        if (!ReadBytes(process, addr, sb.Capacity, out byte[] bytes)) return false;
        sb.Append(DecodeString(bytes, type));
        return true;
    }

    public static string DecodeString(byte[] bytes, ReadStringType type)
    {
        string text = type switch
        {
            ReadStringType.AutoDetect => bytes.Length >= 2 && bytes[1] == 0 ? Encoding.Unicode.GetString(bytes) : Encoding.UTF8.GetString(bytes),
            ReadStringType.UTF8 => Encoding.UTF8.GetString(bytes),
            ReadStringType.UTF16 => Encoding.Unicode.GetString(bytes),
            _ => Encoding.ASCII.GetString(bytes),
        };
        int nul = text.IndexOf('\0');
        return nul < 0 ? text : text[..nul];
    }

    public static T ReadValue<T>(this Process process, IntPtr addr, T default_ = default) where T : struct =>
        process.ReadValue(addr, out T val) ? val : default_;

    public static byte[] ReadBytes(this Process process, IntPtr addr, int count) =>
        process.ReadBytes(addr, count, out byte[] bytes) ? bytes : null;

    public static IntPtr ReadPointer(this Process process, IntPtr addr, IntPtr default_ = default) =>
        process.ReadPointer(addr, out IntPtr ptr) ? ptr : default_;

    public static string ReadString(this Process process, IntPtr addr, int numBytes, string default_ = null) =>
        process.ReadString(addr, numBytes, out string str) ? str : default_;

    public static string ReadString(this Process process, IntPtr addr, ReadStringType type, int numBytes, string default_ = null) =>
        process.ReadString(addr, type, numBytes, out string str) ? str : default_;

    // Write and process-control APIs: present so scripts compile; LinuxSplit never modifies the game.
    public static bool WriteValue<T>(this Process process, IntPtr addr, T obj) where T : struct => throw ScriptEnvironment.ReadOnly("WriteValue");
    public static bool WriteBytes(this Process process, IntPtr addr, byte[] bytes) => throw ScriptEnvironment.ReadOnly("WriteBytes");
    public static bool WriteJumpInstruction(this Process process, IntPtr addr, IntPtr dest) => throw ScriptEnvironment.ReadOnly("WriteJumpInstruction");
    public static bool WriteCallInstruction(this Process process, IntPtr addr, IntPtr dest) => throw ScriptEnvironment.ReadOnly("WriteCallInstruction");
    public static IntPtr WriteDetour(this Process process, IntPtr src, int overwrittenBytes, IntPtr dest) => throw ScriptEnvironment.ReadOnly("WriteDetour");
    public static IntPtr AllocateMemory(this Process process, int size) => throw ScriptEnvironment.ReadOnly("AllocateMemory");
    public static bool FreeMemory(this Process process, IntPtr addr) => throw ScriptEnvironment.ReadOnly("FreeMemory");
    public static bool VirtualProtect(this Process process, IntPtr addr, int size, MemPageProtect protect, out MemPageProtect oldProtect) => throw ScriptEnvironment.ReadOnly("VirtualProtect");
    public static bool VirtualProtect(this Process process, IntPtr addr, int size, MemPageProtect protect) => throw ScriptEnvironment.ReadOnly("VirtualProtect");
    public static IntPtr CreateThread(this Process process, IntPtr startAddress, IntPtr parameter) => throw ScriptEnvironment.ReadOnly("CreateThread");
    public static IntPtr CreateThread(this Process process, IntPtr startAddress) => throw ScriptEnvironment.ReadOnly("CreateThread");
    public static void Suspend(this Process process) => throw ScriptEnvironment.ReadOnly("Suspend");
    public static void Resume(this Process process) => throw ScriptEnvironment.ReadOnly("Resume");

    public static float ToFloatBits(this uint i) => BitConverter.UInt32BitsToSingle(i);
    public static uint ToUInt32Bits(this float f) => BitConverter.SingleToUInt32Bits(f);
    public static bool BitEquals(this float f, float o) => f.ToUInt32Bits() == o.ToUInt32Bits();

    private static object ResolveToType(byte[] bytes, Type type)
    {
        if (type == typeof(bool)) return bytes[0] != 0;
        if (type == typeof(IntPtr)) return bytes.Length == 8 ? (IntPtr)BitConverter.ToInt64(bytes) : (IntPtr)BitConverter.ToInt32(bytes);
        if (type == typeof(UIntPtr)) return bytes.Length == 8 ? (UIntPtr)BitConverter.ToUInt64(bytes) : (UIntPtr)BitConverter.ToUInt32(bytes);
        var handle = GCHandle.Alloc(bytes, GCHandleType.Pinned);
        try { return Marshal.PtrToStructure(handle.AddrOfPinnedObject(), type); }
        finally { handle.Free(); }
    }
}

public class DeepPointer
{
    public enum DerefType { Auto, Bit32, Bit64 }

    private readonly IntPtr _absoluteBase;
    private readonly bool _usingAbsoluteBase;
    private readonly DerefType _derefType;
    private readonly int _base;
    private readonly List<int> _offsets;
    private readonly string _module;

    public DeepPointer(IntPtr absoluteBase, params int[] offsets) : this(absoluteBase, DerefType.Auto, offsets) { }

    public DeepPointer(IntPtr absoluteBase, DerefType derefType, params int[] offsets)
    {
        _absoluteBase = absoluteBase;
        _usingAbsoluteBase = true;
        _derefType = derefType;
        _offsets = [0, .. offsets];
    }

    public DeepPointer(string module, int base_, params int[] offsets) : this(module, base_, DerefType.Auto, offsets) { }

    public DeepPointer(string module, int base_, DerefType derefType, params int[] offsets) : this(base_, derefType, offsets) =>
        _module = module.ToLower();

    public DeepPointer(int base_, params int[] offsets) : this(base_, DerefType.Auto, offsets) { }

    public DeepPointer(int base_, DerefType derefType, params int[] offsets)
    {
        _base = base_;
        _derefType = derefType;
        _offsets = [0, .. offsets];
    }

    public T Deref<T>(Process process, T default_ = default) where T : struct => Deref(process, out T val) ? val : default_;

    public bool Deref<T>(Process process, out T value) where T : struct
    {
        if (!DerefOffsets(process, out IntPtr ptr) || !process.ReadValue(ptr, out value))
        {
            value = default;
            return false;
        }
        return true;
    }

    public byte[] DerefBytes(Process process, int count) => DerefBytes(process, count, out byte[] bytes) ? bytes : null;

    public bool DerefBytes(Process process, int count, out byte[] value)
    {
        if (!DerefOffsets(process, out IntPtr ptr) || !process.ReadBytes(ptr, count, out value))
        {
            value = null;
            return false;
        }
        return true;
    }

    public string DerefString(Process process, int numBytes, string default_ = null) =>
        DerefString(process, ReadStringType.AutoDetect, numBytes, out string str) ? str : default_;

    public string DerefString(Process process, ReadStringType type, int numBytes, string default_ = null) =>
        DerefString(process, type, numBytes, out string str) ? str : default_;

    public bool DerefString(Process process, int numBytes, out string str) =>
        DerefString(process, ReadStringType.AutoDetect, numBytes, out str);

    public bool DerefString(Process process, ReadStringType type, int numBytes, out string str)
    {
        var sb = new StringBuilder(numBytes);
        str = DerefString(process, type, sb) ? sb.ToString() : null;
        return str != null;
    }

    public bool DerefString(Process process, StringBuilder sb) => DerefString(process, ReadStringType.AutoDetect, sb);

    public bool DerefString(Process process, ReadStringType type, StringBuilder sb) =>
        DerefOffsets(process, out IntPtr ptr) && process.ReadString(ptr, type, sb);

    /// <summary>Diagnostics (LinuxSplit): walks the chain like DerefOffsets and describes where it stops.</summary>
    internal string Trace(Process process)
    {
        var steps = new List<string>();
        try
        {
            bool is64Bit = _derefType == DerefType.Auto ? process.Is64Bit() : _derefType == DerefType.Bit64;
            IntPtr ptr;
            if (!string.IsNullOrEmpty(_module))
            {
                var module = process.ModulesWow64Safe().FirstOrDefault(m => m.ModuleName.ToLower() == _module);
                if (module == null) return $"module \"{_module}\" is not loaded";
                ptr = module.BaseAddress + _base;
            }
            else ptr = _usingAbsoluteBase ? _absoluteBase : process.MainModuleWow64Safe().BaseAddress + _base;
            steps.Add($"base 0x{(long)ptr:X}");
            for (int i = 0; i < _offsets.Count - 1; i++)
            {
                IntPtr at = ptr + _offsets[i];
                if (!process.ReadPointer(at, is64Bit, out ptr)) return string.Join(" → ", steps.Append($"[0x{(long)at:X}] unreadable"));
                if (ptr == IntPtr.Zero) return string.Join(" → ", steps.Append($"[0x{(long)at:X}] = null"));
                steps.Add($"[+0x{_offsets[i]:X}] = 0x{(long)ptr:X}");
            }
            steps.Add($"value at 0x{(long)(ptr + _offsets[^1]):X}");
            return string.Join(" → ", steps);
        }
        catch (Exception ex)
        {
            return string.Join(" → ", steps.Append($"{ex.GetType().Name}: {ex.Message}"));
        }
    }

    public bool DerefOffsets(Process process, out IntPtr ptr)
    {
        bool is64Bit = _derefType == DerefType.Auto ? process.Is64Bit() : _derefType == DerefType.Bit64;
        if (!string.IsNullOrEmpty(_module))
        {
            var module = process.ModulesWow64Safe().FirstOrDefault(m => m.ModuleName.ToLower() == _module);
            if (module == null)
            {
                ptr = IntPtr.Zero;
                return false;
            }
            ptr = module.BaseAddress + _base;
        }
        else
        {
            ptr = _usingAbsoluteBase ? _absoluteBase : process.MainModuleWow64Safe().BaseAddress + _base;
        }
        for (int i = 0; i < _offsets.Count - 1; i++)
        {
            if (!process.ReadPointer(ptr + _offsets[i], is64Bit, out ptr) || ptr == IntPtr.Zero) return false;
        }
        ptr += _offsets[^1];
        return true;
    }
}

[StructLayout(LayoutKind.Sequential)]
public struct Vector3f
{
    public float X { get; set; }
    public float Y { get; set; }
    public float Z { get; set; }
    public readonly int IX => (int)X;
    public readonly int IY => (int)Y;
    public readonly int IZ => (int)Z;

    public Vector3f(float x, float y, float z) : this()
    {
        X = x;
        Y = y;
        Z = z;
    }

    public readonly float Distance(Vector3f other)
    {
        float x = X - other.X, y = Y - other.Y, z = Z - other.Z;
        return (float)Math.Sqrt((x * x) + (y * y) + (z * z));
    }

    public readonly float DistanceXY(Vector3f other)
    {
        float x = X - other.X, y = Y - other.Y;
        return (float)Math.Sqrt((x * x) + (y * y));
    }

    public readonly bool BitEquals(Vector3f other) => X.BitEquals(other.X) && Y.BitEquals(other.Y) && Z.BitEquals(other.Z);
    public readonly bool BitEqualsXY(Vector3f other) => X.BitEquals(other.X) && Y.BitEquals(other.Y);
    public override readonly string ToString() => X + " " + Y + " " + Z;
}

public class MemoryWatcherList : List<MemoryWatcher>
{
    public delegate void MemoryWatcherDataChangedEventHandler(MemoryWatcher watcher);
    public event MemoryWatcherDataChangedEventHandler OnWatcherDataChanged;

    public MemoryWatcher this[string name] => this.First(w => w.Name == name);

    public void UpdateAll(Process process)
    {
        var changed = new List<MemoryWatcher>();
        foreach (var watcher in this)
            if (watcher.Update(process)) changed.Add(watcher);
        // Like LiveSplit, changes are reported only after every watcher has been updated.
        if (OnWatcherDataChanged != null)
            foreach (var watcher in changed) OnWatcherDataChanged(watcher);
    }

    public void ResetAll()
    {
        foreach (var watcher in this) watcher.Reset();
    }
}

public abstract class MemoryWatcher
{
    public enum ReadFailAction { DontUpdate, SetZeroOrNull }

    protected enum AddressType { DeepPointer, Absolute }

    protected MemoryWatcher(DeepPointer pointer)
    {
        DeepPtr = pointer;
        AddrType = AddressType.DeepPointer;
        Enabled = true;
    }

    protected MemoryWatcher(IntPtr address)
    {
        Address = address;
        AddrType = AddressType.Absolute;
        Enabled = true;
    }

    public string Name { get; set; }
    public bool Enabled { get; set; }
    public object Current { get; set; }
    public object Old { get; set; }
    public bool Changed { get; protected set; }
    public TimeSpan? UpdateInterval { get; set; }
    public ReadFailAction FailAction { get; set; }
    protected bool InitialUpdate { get; set; }
    protected DateTime? LastUpdateTime { get; set; }
    protected DeepPointer DeepPtr { get; set; }
    protected IntPtr Address { get; set; }
    protected AddressType AddrType { get; }

    public abstract bool Update(Process process);
    public abstract void Reset();

    /// <summary>Diagnostics (LinuxSplit): where this watcher reads from.</summary>
    internal string DescribeSource(Process process) =>
        AddrType == AddressType.DeepPointer ? DeepPtr.Trace(process) : $"absolute 0x{(long)Address:X}";

    protected bool CheckInterval()
    {
        if (UpdateInterval.HasValue)
        {
            if (LastUpdateTime.HasValue && DateTime.Now - LastUpdateTime.Value < UpdateInterval.Value) return false;
            LastUpdateTime = DateTime.Now;
        }
        return true;
    }
}

public class StringWatcher : MemoryWatcher
{
    private readonly ReadStringType _stringType;
    private readonly int _numBytes;

    public StringWatcher(DeepPointer pointer, ReadStringType type, int numBytes) : base(pointer)
    {
        _stringType = type;
        _numBytes = numBytes;
    }

    public StringWatcher(DeepPointer pointer, int numBytes) : this(pointer, ReadStringType.AutoDetect, numBytes) { }

    public StringWatcher(IntPtr address, ReadStringType type, int numBytes) : base(address)
    {
        _stringType = type;
        _numBytes = numBytes;
    }

    public StringWatcher(IntPtr address, int numBytes) : this(address, ReadStringType.AutoDetect, numBytes) { }

    public new string Current
    {
        get => (string)base.Current;
        set => base.Current = value;
    }

    public new string Old
    {
        get => (string)base.Old;
        set => base.Old = value;
    }

    public delegate void StringChangedEventHandler(string old, string current);
    public event StringChangedEventHandler OnChanged;

    public override bool Update(Process process)
    {
        Changed = false;
        if (!Enabled || !CheckInterval()) return false;
        bool success = AddrType == AddressType.DeepPointer
            ? DeepPtr.DerefString(process, _stringType, _numBytes, out string str)
            : process.ReadString(Address, _stringType, _numBytes, out str);
        if (!success && FailAction == ReadFailAction.DontUpdate) return false;
        base.Old = base.Current;
        base.Current = str;
        if (!InitialUpdate)
        {
            InitialUpdate = true;
            return false;
        }
        // Like LiveSplit, a null Current here (failed DeepPointer read with SetZeroOrNull) throws, unless the
        // NullSafeStringWatchers compatibility fix is enabled.
        if (ScriptEnvironment.NullSafeStringWatchers ? !string.Equals(Current, Old, StringComparison.Ordinal) : !Current.Equals(Old))
        {
            OnChanged?.Invoke(Old, Current);
            Changed = true;
            return true;
        }
        return false;
    }

    public override void Reset()
    {
        base.Current = null;
        base.Old = null;
        InitialUpdate = false;
    }
}

public class MemoryWatcher<T> : MemoryWatcher where T : struct
{
    public MemoryWatcher(DeepPointer pointer) : base(pointer) { }
    public MemoryWatcher(IntPtr address) : base(address) { }

    public new T Current
    {
        get => (T)(base.Current ?? default(T));
        set => base.Current = value;
    }

    public new T Old
    {
        get => (T)(base.Old ?? default(T));
        set => base.Old = value;
    }

    public delegate void DataChangedEventHandler(T old, T current);
    public event DataChangedEventHandler OnChanged;

    public override bool Update(Process process)
    {
        Changed = false;
        if (!Enabled || !CheckInterval()) return false;
        base.Old = Current;
        bool success = AddrType == AddressType.DeepPointer
            ? DeepPtr.Deref(process, out T val)
            : process.ReadValue(Address, out val);
        if (!success && FailAction == ReadFailAction.DontUpdate) return false;
        base.Old = base.Current;
        base.Current = val;
        if (!InitialUpdate)
        {
            InitialUpdate = true;
            return false;
        }
        if (!Current.Equals(Old))
        {
            OnChanged?.Invoke(Old, Current);
            Changed = true;
            return true;
        }
        return false;
    }

    public override void Reset()
    {
        base.Current = default(T);
        base.Old = default(T);
        InitialUpdate = false;
    }
}

public class SignatureScanner
{
    private byte[] _memory;
    private Process _process;
    private IntPtr _address;
    private int _size;

    public SignatureScanner(Process proc, IntPtr addr, int size)
    {
        ArgumentNullException.ThrowIfNull(proc);
        if (addr == IntPtr.Zero) throw new ArgumentException("addr cannot be 0.", nameof(addr));
        if (size <= 0) throw new ArgumentException("size cannot be less than zero.", nameof(size));
        _process = proc;
        _address = addr;
        _size = size;
        _memory = new byte[1];
    }

    public SignatureScanner(byte[] mem)
    {
        _memory = mem ?? throw new ArgumentNullException(nameof(mem));
        _size = mem.Length;
    }

    public IntPtr Address { get => _address; set { _memory = null; _address = value; } }
    public int Size { get => _size; set { _memory = null; _size = value; } }
    public Process Process { get => _process; set { _memory = null; _process = value; } }
    public byte[] Memory { get => _memory; set { _memory = value; _size = value.Length; } }

    public IntPtr Scan(SigScanTarget target) => Scan(target, 1);

    public IntPtr Scan(SigScanTarget target, int align)
    {
        if ((long)_address % align != 0) throw new ArgumentOutOfRangeException(nameof(align), "start address must be aligned");
        return ScanAll(target, align).FirstOrDefault();
    }

    public IEnumerable<IntPtr> ScanAll(SigScanTarget target, int align = 1)
    {
        if ((long)_address % align != 0) throw new ArgumentOutOfRangeException(nameof(align), "start address must be aligned");
        return ScanInternal(target, align);
    }

    private IEnumerable<IntPtr> ScanInternal(SigScanTarget target, int align)
    {
        if (_memory == null || _memory.Length != _size)
        {
            if (!_process.ReadBytes(_address, _size, out byte[] bytes))
            {
                _memory = null;
                yield break;
            }
            _memory = bytes;
        }
        foreach (var sig in target.Signatures)
        {
            int end = _memory.Length - sig.Pattern.Length;
            for (int index = 0; index <= end; index += align)
            {
                if (!Matches(sig, index)) continue;
                IntPtr ptr = _address + index + sig.Offset;
                if (target.OnFound != null) ptr = target.OnFound(_process, this, ptr);
                yield return ptr;
            }
        }
    }

    private bool Matches(SigScanTarget.Signature sig, int index)
    {
        for (int i = 0; i < sig.Pattern.Length; i++)
            if ((sig.Mask == null || !sig.Mask[i]) && sig.Pattern[i] != _memory[index + i]) return false;
        return true;
    }
}

public class SigScanTarget
{
    public struct Signature
    {
        public byte[] Pattern;
        public bool[] Mask;
        public int Offset;
    }

    public delegate IntPtr OnFoundCallback(Process proc, SignatureScanner scanner, IntPtr ptr);

    private readonly List<Signature> _sigs = [];

    public SigScanTarget() { }
    public SigScanTarget(int offset, params string[] signature) => AddSignature(offset, signature);
    public SigScanTarget(int offset, params byte[] signature) => AddSignature(offset, signature);
    public SigScanTarget(params string[] signature) : this(0, signature) { }
    public SigScanTarget(params byte[] binary) : this(0, binary) { }

    public OnFoundCallback OnFound { get; set; }
    public ReadOnlyCollection<Signature> Signatures => _sigs.AsReadOnly();

    /// <summary>Hex byte pairs; any pair that is not hex (e.g. "??") is a wildcard. Spaces are ignored.</summary>
    public void AddSignature(int offset, params string[] signature)
    {
        string sigStr = string.Join(string.Empty, signature).Replace(" ", string.Empty);
        if (sigStr.Length % 2 != 0) throw new ArgumentException(nameof(signature));
        var bytes = new List<byte>();
        var mask = new List<bool>();
        bool hasMask = false;
        for (int i = 0; i < sigStr.Length; i += 2)
        {
            bool isByte = byte.TryParse(sigStr.AsSpan(i, 2), NumberStyles.HexNumber, null, out byte b);
            bytes.Add(isByte ? b : (byte)0);
            mask.Add(!isByte);
            hasMask |= !isByte;
        }
        _sigs.Add(new Signature { Pattern = [.. bytes], Mask = hasMask ? [.. mask] : null, Offset = offset });
    }

    public void AddSignature(int offset, params byte[] binary) =>
        _sigs.Add(new Signature { Pattern = binary, Mask = null, Offset = offset });

    public void AddSignature(params string[] signature) => AddSignature(0, signature);
    public void AddSignature(params byte[] binary) => AddSignature(0, binary);
}
