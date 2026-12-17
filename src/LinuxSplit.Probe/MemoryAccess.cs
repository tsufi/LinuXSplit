using System.Buffers.Binary;
using System.Runtime.InteropServices;

// Read-only, little-endian primitives for Windows/Linux game memory.
internal static class MemoryAccess
{
    internal static byte[] ReadExact(int pid, ulong address, int length)
    {
        var result = Memory.Read(pid, address, length);
        if (result.Error != 0)
            throw new IOException($"Read at 0x{address:X} failed (errno {result.Error}): {Marshal.GetPInvokeErrorMessage(result.Error)}");
        if (result.Bytes.Length != length)
            throw new IOException($"Short read at 0x{address:X}: expected {length}, got {result.Bytes.Length}.");
        return result.Bytes;
    }

    internal static byte ReadByte(int pid, ulong address) => ReadExact(pid, address, 1)[0];
    internal static short ReadInt16(int pid, ulong address) => BinaryPrimitives.ReadInt16LittleEndian(ReadExact(pid, address, 2));
    internal static ushort ReadUInt16(int pid, ulong address) => BinaryPrimitives.ReadUInt16LittleEndian(ReadExact(pid, address, 2));
    internal static int ReadInt32(int pid, ulong address) => BinaryPrimitives.ReadInt32LittleEndian(ReadExact(pid, address, 4));
    internal static uint ReadUInt32(int pid, ulong address) => BinaryPrimitives.ReadUInt32LittleEndian(ReadExact(pid, address, 4));
    internal static long ReadInt64(int pid, ulong address) => BinaryPrimitives.ReadInt64LittleEndian(ReadExact(pid, address, 8));
    internal static ulong ReadUInt64(int pid, ulong address) => BinaryPrimitives.ReadUInt64LittleEndian(ReadExact(pid, address, 8));
    internal static float ReadSingle(int pid, ulong address) => BitConverter.Int32BitsToSingle(ReadInt32(pid, address));
    internal static double ReadDouble(int pid, ulong address) => BitConverter.Int64BitsToDouble(ReadInt64(pid, address));

    internal static ulong ReadPointer(int pid, ulong address, int pointerSize) => pointerSize switch
    {
        4 => ReadUInt32(pid, address),
        8 => ReadUInt64(pid, address),
        _ => throw new ArgumentOutOfRangeException(nameof(pointerSize))
    };

    // Each offset follows a dereference: address = *address + offset.
    // The returned address is the location of the value, not the value itself.
    internal static ulong ResolvePointerChain(int pid, ulong baseAddress, int pointerSize, params long[] offsets)
    {
        if (pointerSize is not (4 or 8)) throw new ArgumentOutOfRangeException(nameof(pointerSize));
        ulong address = baseAddress;
        foreach (long offset in offsets)
        {
            ulong pointer = ReadPointer(pid, address, pointerSize);
            if (pointer == 0) throw new IOException($"Null pointer at 0x{address:X}.");
            try
            {
                address = offset >= 0
                    ? checked(pointer + (ulong)offset)
                    : checked(pointer - ((ulong)(-(offset + 1)) + 1));
                if (pointerSize == 4 && address > uint.MaxValue)
                    throw new OverflowException();
            }
            catch (OverflowException ex)
            {
                throw new IOException($"Pointer offset overflow at 0x{address:X}.", ex);
            }
        }
        return address;
    }

    internal static unsafe int SelfTest()
    {
        int pid = Environment.ProcessId;
        int leaf = -123456;
        float single = 3.25f;
        double dbl = -12.5;
        ulong* node = stackalloc ulong[2];
        node[0] = 0;
        node[1] = (ulong)&leaf;
        ulong root = (ulong)node;
        ulong rootAddress = (ulong)&root;
        ulong resolved = ResolvePointerChain(pid, rootAddress, 8, 8, 0);
        uint smallPointer = 0x12345678;
        byte* bytes = stackalloc byte[8] { 0x78, 0x56, 0x34, 0x12, 0xEF, 0xCD, 0xAB, 0x90 };
        if (ReadInt32(pid, resolved) != leaf || resolved != (ulong)&leaf ||
            ReadSingle(pid, (ulong)&single) != single || ReadDouble(pid, (ulong)&dbl) != dbl ||
            ReadPointer(pid, (ulong)&smallPointer, 4) != smallPointer ||
            ReadByte(pid, (ulong)bytes) != 0x78 || ReadUInt16(pid, (ulong)bytes) != 0x5678 ||
            ReadInt16(pid, (ulong)(bytes + 4)) != unchecked((short)0xCDEF) ||
            ReadUInt32(pid, (ulong)bytes) != 0x12345678 ||
            ReadUInt64(pid, (ulong)bytes) != 0x90ABCDEF12345678UL ||
            ReadInt64(pid, (ulong)bytes) != unchecked((long)0x90ABCDEF12345678UL))
        {
            Console.Error.WriteLine("FAIL: typed memory reads or pointer chain.");
            return 3;
        }
        ulong reverseRoot = (ulong)(node + 1);
        if (ResolvePointerChain(pid, (ulong)&reverseRoot, 8, -8) != (ulong)node)
        {
            Console.Error.WriteLine("FAIL: signed pointer offset.");
            return 3;
        }
        try
        {
            ResolvePointerChain(pid, (ulong)node, 8, 0);
            Console.Error.WriteLine("FAIL: null pointer was accepted.");
            return 3;
        }
        catch (IOException ex) when (ex.Message.StartsWith("Null pointer", StringComparison.Ordinal)) { }
        Console.WriteLine("PASS: typed reads, 32/64-bit pointer values, pointer chains, signed offsets and null-pointer rejection.");
        return 0;
    }
}
