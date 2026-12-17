using System.Runtime.InteropServices;

// A read-only watcher. A first read or recovery establishes a baseline,
// never a change event. A failed sample invalidates the previous baseline.
internal sealed class MemoryWatcher<T> where T : struct
{
    private readonly Func<T> read;
    internal T Current { get; private set; }
    internal T Old { get; private set; }
    internal bool IsValid { get; private set; }
    internal bool Changed { get; private set; }
    internal string? LastError { get; private set; }

    internal MemoryWatcher(Func<T> read) => this.read = read ?? throw new ArgumentNullException(nameof(read));

    internal static MemoryWatcher<T> AtAddress(int pid, ulong address, Func<int, ulong, T> reader)
        => new(() => reader(pid, address));

    internal static MemoryWatcher<T> AtPointerChain(int pid, ulong baseAddress, int pointerSize,
        Func<int, ulong, T> reader, params long[] offsets)
    {
        if (pointerSize is not (4 or 8)) throw new ArgumentOutOfRangeException(nameof(pointerSize));
        long[] path = (long[])offsets.Clone();
        return new(() => reader(pid, MemoryAccess.ResolvePointerChain(pid, baseAddress, pointerSize, path)));
    }

    internal bool Update()
    {
        Changed = false;
        try
        {
            T value = read();
            Old = IsValid ? Current : value;
            Current = value;
            Changed = IsValid && !EqualityComparer<T>.Default.Equals(Old, Current);
            IsValid = true;
            LastError = null;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            IsValid = false;
            LastError = ex.Message;
            return false;
        }
    }

    internal void Reset()
    {
        Current = default;
        Old = default;
        IsValid = false;
        Changed = false;
        LastError = null;
    }
}

internal static class MemoryWatcherTests
{
    internal static int SelfTest()
    {
        int pid = Environment.ProcessId;
        nint leaf = Marshal.AllocHGlobal(sizeof(int));
        nint root = Marshal.AllocHGlobal(IntPtr.Size);
        try
        {
            Marshal.WriteInt32(leaf, 10);
            Marshal.WriteIntPtr(root, leaf);
            var direct = MemoryWatcher<int>.AtAddress(pid, (ulong)(nuint)leaf, MemoryAccess.ReadInt32);
            var pointer = MemoryWatcher<int>.AtPointerChain(pid, (ulong)(nuint)root, IntPtr.Size,
                MemoryAccess.ReadInt32, 0);
            bool Sample(int old, int current, bool changed) =>
                direct.Update() && pointer.Update() &&
                direct.IsValid && pointer.IsValid &&
                direct.Old == old && pointer.Old == old &&
                direct.Current == current && pointer.Current == current &&
                direct.Changed == changed && pointer.Changed == changed;

            if (!Sample(10, 10, false) || !Sample(10, 10, false))
                return Fail("first and unchanged samples");
            Marshal.WriteInt32(leaf, 20);
            if (!Sample(10, 20, true) || !Sample(20, 20, false))
                return Fail("changed and repeated samples");
            Marshal.WriteIntPtr(root, IntPtr.Zero);
            if (pointer.Update() || pointer.IsValid || pointer.Changed || pointer.LastError is null)
                return Fail("null pointer invalidation");
            Marshal.WriteInt32(leaf, 30);
            Marshal.WriteIntPtr(root, leaf);
            if (!pointer.Update() || !pointer.IsValid || pointer.Changed ||
                pointer.Current != 30 || pointer.Old != 30 || pointer.LastError is not null)
                return Fail("recovery baseline");
            pointer.Reset();
            if (pointer.IsValid || pointer.Changed || pointer.Current != 0 || !pointer.Update() || pointer.Changed)
                return Fail("reset baseline");
            Marshal.WriteInt32(leaf, 40);
            if (!pointer.Update() || !pointer.Changed || pointer.Old != 30 || pointer.Current != 40)
                return Fail("post-recovery changes");
            var invalid = MemoryWatcher<int>.AtAddress(pid, 0, MemoryAccess.ReadInt32);
            if (invalid.Update() || invalid.IsValid || invalid.Changed || invalid.LastError is null)
                return Fail("unreadable memory");
            Console.WriteLine("PASS: memory watchers, change detection, pointer invalidation, recovery and reset.");
            return 0;
        }
        finally
        {
            Marshal.FreeHGlobal(root);
            Marshal.FreeHGlobal(leaf);
        }
    }

    private static int Fail(string detail)
    {
        Console.Error.WriteLine($"FAIL: memory watcher {detail}.");
        return 3;
    }
}
