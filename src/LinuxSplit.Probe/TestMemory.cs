using System.Runtime.InteropServices;

/// <summary>
/// Test-only memory: <see cref="Size"/> writable bytes that end exactly at an inaccessible (PROT_NONE) guard page,
/// so reads past the end deterministically fail. Only this process's own memory is ever modified.
/// </summary>
internal sealed unsafe class GuardedBuffer : IDisposable
{
    private const int PROT_NONE = 0, PROT_READ = 1, PROT_WRITE = 2, MAP_PRIVATE = 0x02, MAP_ANONYMOUS = 0x20;
    private static readonly nint MapFailed = -1;

    [DllImport("libc.so.6", SetLastError = true)]
    private static extern nint mmap(nint addr, nuint length, int prot, int flags, int fd, nint offset);
    [DllImport("libc.so.6", SetLastError = true)]
    private static extern int mprotect(nint addr, nuint length, int prot);
    [DllImport("libc.so.6", SetLastError = true)]
    private static extern int munmap(nint addr, nuint length);

    private readonly nint _mapping;
    private readonly nuint _mappingLength;

    internal GuardedBuffer(int size)
    {
        if (size <= 0) throw new ArgumentOutOfRangeException(nameof(size));
        int page = Environment.SystemPageSize;
        int dataPages = (size + page - 1) / page;
        _mappingLength = (nuint)((dataPages + 1) * page);
        _mapping = mmap(0, _mappingLength, PROT_READ | PROT_WRITE, MAP_PRIVATE | MAP_ANONYMOUS, -1, 0);
        if (_mapping == MapFailed) throw new IOException($"mmap failed (errno {Marshal.GetLastPInvokeError()}).");
        nint guard = _mapping + dataPages * page;
        if (mprotect(guard, (nuint)page, PROT_NONE) != 0)
        {
            munmap(_mapping, _mappingLength);
            throw new IOException($"mprotect failed (errno {Marshal.GetLastPInvokeError()}).");
        }
        Size = size;
        Address = (ulong)(guard - size);
    }

    internal int Size { get; }
    /// <summary>First data byte; <c>Address + Size</c> is the first guard byte.</summary>
    internal ulong Address { get; }
    internal Span<byte> Span => new((void*)(nint)Address, Size);

    public void Dispose() => munmap(_mapping, _mappingLength);
}
