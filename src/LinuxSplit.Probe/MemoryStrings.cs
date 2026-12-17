using System.Buffers.Binary;
using System.Text;

/// <summary>Same names and ordinal values as LiveSplit.ComponentUtil.ReadStringType.</summary>
internal enum ReadStringType { AutoDetect = 0, ASCII = 1, UTF8 = 2, UTF16 = 3 }

/// <summary>
/// Bounded string reads with the semantics of LiveSplit's <c>ProcessExtensions.ReadString</c>, which Uhara's
/// <c>ReadString</c>/<c>WatchString</c> use via <c>DeepPointer.DerefString</c> (verified from both sources):
/// <list type="bullet">
/// <item>Exactly <c>numBytes</c> bytes are read; a failed or short read fails the whole string, even if a
/// terminator would have appeared earlier.</item>
/// <item>All bytes are decoded: UTF-8, UTF-16LE, ASCII (bytes above 0x7F become '?'), or AutoDetect, which picks
/// UTF-16LE when <c>numBytes &gt;= 2</c> and the second byte is zero, otherwise UTF-8. Invalid sequences decode to
/// U+FFFD.</item>
/// <item>The result is cut at the first U+0000.</item>
/// </list>
/// Uhara's default length is 128 bytes. Lengths must be 1..<see cref="MaxBytes"/> (LiveSplit has no upper bound;
/// a length of 0 there silently reads 16 bytes because of StringBuilder's default capacity; here it is an error).
/// </summary>
internal static class MemoryStrings
{
    internal const int MaxBytes = 1 << 20;
    private const int Chunk = 4096; // Memory.Read limit.

    internal sealed record Result(string? Value, string? Error)
    {
        internal bool Success => Error is null;
    }

    internal static string Decode(ReadOnlySpan<byte> bytes, ReadStringType type)
    {
        string text = type switch
        {
            ReadStringType.AutoDetect => bytes.Length >= 2 && bytes[1] == 0
                ? Encoding.Unicode.GetString(bytes)
                : Encoding.UTF8.GetString(bytes),
            ReadStringType.UTF8 => Encoding.UTF8.GetString(bytes),
            ReadStringType.UTF16 => Encoding.Unicode.GetString(bytes),
            ReadStringType.ASCII => Encoding.ASCII.GetString(bytes),
            _ => throw new ArgumentOutOfRangeException(nameof(type)),
        };
        int terminator = text.IndexOf('\0');
        return terminator < 0 ? text : text[..terminator];
    }

    internal static Result Read(int pid, ulong address, int numBytes, ReadStringType type)
    {
        if (numBytes is < 1 or > MaxBytes)
            return new Result(null, $"String length {numBytes} is outside 1..{MaxBytes} bytes.");
        if (!Enum.IsDefined(type))
            return new Result(null, $"Unknown string type {(int)type}.");
        if (address > ulong.MaxValue - (ulong)numBytes)
            return new Result(null, $"String at 0x{address:X} with {numBytes} bytes exceeds the address space.");

        byte[] bytes = new byte[numBytes];
        try
        {
            for (int done = 0; done < numBytes; done += Chunk)
            {
                int size = Math.Min(Chunk, numBytes - done);
                MemoryAccess.ReadExact(pid, address + (ulong)done, size).CopyTo(bytes, done);
            }
        }
        catch (IOException ex)
        {
            return new Result(null, ex.Message);
        }
        return new Result(Decode(bytes, type), null);
    }

    /// <summary>
    /// DeepPointer-style read: the existing pointer-chain resolver gives LiveSplit's semantics
    /// (*base + o1, then *p + o2, ...; no offsets reads at <paramref name="baseAddress"/>; null pointers fail).
    /// </summary>
    internal static Result ReadAt(int pid, ulong baseAddress, int pointerSize, int numBytes, ReadStringType type,
        params long[] offsets)
    {
        ulong address;
        try
        {
            address = MemoryAccess.ResolvePointerChain(pid, baseAddress, pointerSize, offsets);
        }
        catch (IOException ex)
        {
            return new Result(null, $"Pointer chain failed: {ex.Message}");
        }
        return Read(pid, address, numBytes, type);
    }

    // ---------------------------------------------------------------- tests

    internal static int SelfTest()
    {
        var failures = new List<string>();
        void Check(bool ok, string name) { if (!ok) failures.Add(name); }
        static byte[] U16(string s) => Encoding.Unicode.GetBytes(s);
        static byte[] U8(string s) => Encoding.UTF8.GetBytes(s);

        // Pure decoding semantics.
        Check(Decode(U8("Hello\0junk"), ReadStringType.UTF8) == "Hello", "UTF-8 truncates at NUL");
        Check(Decode(U16("st30_076\0zz"), ReadStringType.UTF16) == "st30_076", "UTF-16 truncates at NUL");
        Check(Decode(U16("st30\0"), ReadStringType.AutoDetect) == "st30", "AutoDetect picks UTF-16 when byte 1 is 0");
        Check(Decode(U8("ab\0"), ReadStringType.AutoDetect) == "ab", "AutoDetect picks UTF-8 otherwise");
        Check(Decode([0x41], ReadStringType.AutoDetect) == "A", "AutoDetect with one byte is UTF-8");
        Check(Decode(U8("Über"), ReadStringType.AutoDetect) == "Über", "UTF-8 multibyte");
        Check(Decode(U16("😀x"), ReadStringType.UTF16) == "😀x", "UTF-16 surrogate pair");
        Check(Decode([0x48, 0xE9, 0x00], ReadStringType.ASCII) == "H?", "ASCII maps bytes above 0x7F to '?'");
        Check(Decode([0x48, 0xFF, 0x49], ReadStringType.UTF8) == "H\uFFFDI", "invalid UTF-8 becomes U+FFFD");
        Check(Decode([0x41, 0x00, 0x42], ReadStringType.UTF16) == "A\uFFFD", "odd UTF-16 byte count");
        Check(Decode(U16("\uD800"), ReadStringType.UTF16) == "\uFFFD", "lone UTF-16 surrogate becomes U+FFFD");
        Check(Decode(U8("no terminator"), ReadStringType.UTF8) == "no terminator", "no terminator keeps all bytes");
        Check(Decode([0, 0x41], ReadStringType.UTF8) == "", "leading NUL gives an empty string");

        int pid = Environment.ProcessId;
        using (var buffer = new GuardedBuffer(10000))
        {
            var span = buffer.Span;
            span.Clear();
            ulong end = buffer.Address + (ulong)buffer.Size;

            // String occupying the very last bytes before the guard page.
            U16("Chapter1").CopyTo(span[^16..]);
            var r = Read(pid, end - 16, 16, ReadStringType.UTF16);
            Check(r is { Success: true, Value: "Chapter1" }, "exact-fit read ending at an unreadable page");
            r = Read(pid, end - 16, 17, ReadStringType.UTF16);
            Check(!r.Success && r.Value is null, "read crossing into an unreadable page fails (LiveSplit semantics)");
            U16("ab\0").CopyTo(span[^6..]);
            r = Read(pid, end - 6, 64, ReadStringType.UTF16);
            Check(!r.Success, "early terminator does not rescue an over-long read");

            // Larger than one 4 KiB chunk, with the chunk boundary inside a character.
            string longText = new string('é', 3000) + "END";
            byte[] longBytes = U8(longText + "\0");
            longBytes.CopyTo(span[1..]);
            r = Read(pid, buffer.Address + 1, 8000, ReadStringType.UTF8);
            Check(r.Value == longText, "multi-chunk read reassembles split characters");

            Check(Read(pid, buffer.Address, 0, ReadStringType.UTF8).Error is not null, "zero length rejected");
            Check(Read(pid, buffer.Address, -1, ReadStringType.UTF8).Error is not null, "negative length rejected");
            Check(Read(pid, buffer.Address, MaxBytes + 1, ReadStringType.UTF8).Error is not null, "oversized length rejected");
            Check(Read(pid, buffer.Address, 4, (ReadStringType)9).Error is not null, "unknown type rejected");
            Check(Read(pid, ulong.MaxValue - 2, 8, ReadStringType.UTF8).Error is not null, "address-space overflow rejected");
            Check(!Read(pid, 0, 8, ReadStringType.UTF8).Success, "null address fails");

            // Pointer chain shaped like RE9's ReadString(64, UTF16, base, 0x10, 0x14):
            // root -> objectA; *(objectA + 0x10) -> objectB; string at objectB + 0x14.
            span[..0x200].Clear();
            ulong root = buffer.Address, objectA = root + 0x40, objectB = root + 0x100;
            BinaryPrimitives.WriteUInt64LittleEndian(span[0..], objectA);
            BinaryPrimitives.WriteUInt64LittleEndian(span[0x50..], objectB);
            U16("st50_010\0").CopyTo(span[0x114..]);
            r = ReadAt(pid, root, 8, 64, ReadStringType.UTF16, 0x10, 0x14);
            Check(r.Value == "st50_010", $"pointer chain string ({r.Error})");
            r = ReadAt(pid, objectB + 0x14, 8, 64, ReadStringType.AutoDetect);
            Check(r.Value == "st50_010", "no offsets reads at the base address");
            BinaryPrimitives.WriteUInt64LittleEndian(span[0x50..], 0);
            r = ReadAt(pid, root, 8, 64, ReadStringType.UTF16, 0x10, 0x14);
            Check(!r.Success && r.Error!.Contains("Null pointer"), "null intermediate pointer fails");
            BinaryPrimitives.WriteUInt64LittleEndian(span[0x50..], end + 8);
            r = ReadAt(pid, root, 8, 64, ReadStringType.UTF16, 0x10, 0x14);
            Check(!r.Success, "pointer into unreadable memory fails");
            BinaryPrimitives.WriteUInt64LittleEndian(span[0x50..], objectB);
            r = ReadAt(pid, root, 8, 64, ReadStringType.UTF16, 0x10, -0x8);
            Check(r.Success && r.Value != "st50_010", "negative final offset applied");
        }

        if (failures.Count > 0)
        {
            foreach (var f in failures) Console.Error.WriteLine($"FAIL: memory strings: {f}.");
            return 3;
        }
        Console.WriteLine("PASS: string decoding (UTF-8/UTF-16/ASCII/AutoDetect, NUL, malformed input), bounded " +
            "multi-chunk reads, unreadable boundaries, pointer-chain strings and invalid arguments.");
        return 0;
    }
}
