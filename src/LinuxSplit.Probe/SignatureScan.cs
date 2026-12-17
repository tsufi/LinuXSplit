using System.Globalization;

// Read-only signature scanning. Patterns use space-separated hex bytes and ?/?? wildcards.
internal sealed class SignaturePattern
{
    private readonly byte?[] _bytes;
    private readonly int _anchor;
    internal int Length => _bytes.Length;

    private SignaturePattern(byte?[] bytes)
    {
        _bytes = bytes;
        _anchor = Array.FindIndex(bytes, b => b.HasValue);
    }

    internal static SignaturePattern Parse(string text)
    {
        var tokens = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length is < 1 or > 4096)
            throw new FormatException("Signature must contain 1 to 4096 bytes.");
        var bytes = new byte?[tokens.Length];
        for (int i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            if (token is "?" or "??") continue;
            if (token.Length != 2 || !byte.TryParse(token, NumberStyles.AllowHexSpecifier,
                CultureInfo.InvariantCulture, out byte value))
                throw new FormatException($"Invalid signature token '{token}'; use hex bytes or ??.");
            bytes[i] = value;
        }
        if (!bytes.Any(b => b.HasValue))
            throw new FormatException("Signature must contain at least one fixed byte.");
        return new SignaturePattern(bytes);
    }

    internal int Find(ReadOnlySpan<byte> data)
    {
        int last = data.Length - Length;
        for (int start = 0; start <= last; start++)
        {
            // Find the next fixed anchor without comparing every pattern byte at every position.
            int skip = data.Slice(start + _anchor, last - start + 1).IndexOf(_bytes[_anchor]!.Value);
            if (skip < 0) break;
            start += skip;
            bool match = true;
            for (int i = 0; i < Length; i++)
                if (_bytes[i] is byte value && data[start + i] != value)
                {
                    match = false;
                    break;
                }
            if (match) return start;
        }
        return -1;
    }
}

internal static class SignatureScan
{
    private const int ChunkSize = 4096; // Existing Memory.Read limit.

    // Scan [start, end); carry the last pattern.Length - 1 bytes across read boundaries.
    // Fail on unreadable or short reads rather than reporting a misleading no-match.
    internal static ulong? ScanRange(int pid, ulong start, ulong end, SignaturePattern pattern)
    {
        if (end < start) throw new ArgumentOutOfRangeException(nameof(end));
        if (end - start < (ulong)pattern.Length) return null;
        byte[] buffer = new byte[ChunkSize + pattern.Length - 1];
        int carry = 0;
        for (ulong cursor = start; cursor < end;)
        {
            int size = (int)Math.Min((ulong)ChunkSize, end - cursor);
            byte[] chunk = MemoryAccess.ReadExact(pid, cursor, size);
            chunk.CopyTo(buffer, carry);
            int count = carry + size;
            int match = pattern.Find(buffer.AsSpan(0, count));
            if (match >= 0) return cursor - (ulong)carry + (ulong)match;
            carry = Math.Min(pattern.Length - 1, count);
            buffer.AsSpan(count - carry, carry).CopyTo(buffer);
            cursor += (ulong)size;
        }
        return null;
    }

    internal static int ScanModule(int pid, string module, SignaturePattern pattern)
    {
        var maps = Proc.Maps(pid).Where(m => m.Readable &&
            string.Equals(Path.GetFileName(m.Path), module, StringComparison.OrdinalIgnoreCase))
            .OrderBy(m => m.Start).ToArray();
        if (maps.Length == 0)
        {
            Console.Error.WriteLine($"No readable file-backed mappings for {module} in PID {pid}.");
            return 2;
        }
        Console.WriteLine($"PID: {pid}; module: {module}; readable mappings: {maps.Length}");
        foreach (var map in maps)
        {
            ulong? match = ScanRange(pid, map.Start, map.End, pattern);
            if (match is ulong address)
            {
                Console.WriteLine($"MATCH: 0x{address:X}");
                return 0;
            }
        }
        Console.Error.WriteLine("No match in scanned file-backed mappings (anonymous mappings and cross-mapping matches are not scanned).");
        return 2;
    }

    internal static unsafe int SelfTest()
    {
        static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("Signature scan self-test: " + message);
        }
        var pattern = SignaturePattern.Parse("4D ?? 5a 01");
        Check(pattern.Find([0x4D, 0xFF, 0x5A, 0x01]) == 0, "wildcard match");
        Check(pattern.Find([0x00, 0x4D, 0x00, 0x5A, 0x01]) == 1, "last possible match");
        Check(pattern.Find([0x4D, 0xFF, 0x5B, 0x01]) == -1, "mismatch");
        Check(pattern.Find([0x4D]) == -1, "short buffer");
        Check(SignaturePattern.Parse("?? 5A").Find([0x01, 0x5A]) == 0, "leading wildcard");
        foreach (string invalid in new[] { "", "?? ?", "GG", "A", "A?" })
        {
            bool rejected = false;
            try { SignaturePattern.Parse(invalid); }
            catch (FormatException) { rejected = true; }
            Check(rejected, "invalid pattern was accepted");
        }
        byte[] data = new byte[ChunkSize * 2 + 20];
        byte[] signature = [0x4D, 0xAA, 0x5A, 0x01];
        signature.CopyTo(data, ChunkSize - 2);
        fixed (byte* ptr = data)
        {
            ulong start = (ulong)ptr;
            int pid = Environment.ProcessId;
            Check(ScanRange(pid, start, start + (ulong)data.Length, pattern) == start + ChunkSize - 2, "cross-chunk live memory match");
            Check(ScanRange(pid, start, start + (ulong)data.Length, SignaturePattern.Parse("DE AD BE EF")) is null, "live memory no match");
            Check(ScanRange(pid, start, start + 2, pattern) is null, "short range");
        }
        Console.WriteLine("PASS: signature parsing, wildcards, invalid patterns, no-match and cross-chunk live memory scanning.");
        return 0;
    }
}
