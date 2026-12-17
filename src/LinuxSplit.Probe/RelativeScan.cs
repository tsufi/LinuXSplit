using System.Buffers.Binary;

/// <summary>
/// Signature scanning that resolves RIP-relative (rel32) operands, compatible with Uhara's <c>ScanRel(int offset,
/// string signature)</c> (verified by static IL inspection of uhara10):
/// <list type="bullet">
/// <item>The PE section table of the module is read from process memory; every section with a non-zero
/// VirtualSize is scanned as [base + VirtualAddress, + VirtualSize), in address order.</item>
/// <item>The first match wins: <c>result = match + offset + 4 + (sign-extended int32 at match + offset)</c>.</item>
/// </list>
/// Deliberate differences, all of which report failures instead of returning plausible but wrong addresses:
/// Uhara returns <c>match + offset + 4</c> when the displacement read fails (its ReadMemory yields default(T)),
/// silently skips sections it cannot read in one call, and does not validate the PE header. This implementation
/// returns an error in all three cases (skipped sections are named if nothing matched). All access is read-only.
/// </summary>
internal static class RelativeScan
{
    internal readonly record struct Section(string Name, ulong Start, ulong Size);

    internal sealed record Result(ulong Address, ulong Match, int Displacement, string? Error)
    {
        internal bool Success => Error is null;
        internal static Result Fail(string error) => new(0, 0, 0, error);
    }

    private const int HeaderBytes = 4096;
    private const int MaxSections = 96; // PE/COFF limit.

    /// <summary>
    /// rel32 target for a displacement stored at <c>match + operandOffset</c> and assumed to be the last four bytes
    /// of the instruction (true for mov/lea/cmp [rip+disp32] with no immediate). Null on 64-bit wrap-around.
    /// </summary>
    internal static ulong? ResolveRel32(ulong match, int operandOffset, int displacement)
    {
        // Same arithmetic as Uhara (match + disp + offset + 4), but wrap-around is rejected instead of wrapping.
        var target = (Int128)match + operandOffset + 4 + displacement;
        return target < 0 || target > ulong.MaxValue ? null : (ulong)target;
    }

    /// <summary>Reads the PE section table of the module image mapped at <paramref name="moduleBase"/>.</summary>
    internal static IReadOnlyList<Section> ReadSections(int pid, ulong moduleBase)
    {
        byte[] header = MemoryAccess.ReadExact(pid, moduleBase, HeaderBytes);
        if (header[0] != 'M' || header[1] != 'Z')
            throw new InvalidDataException($"No MZ signature at 0x{moduleBase:X}.");
        int peOffset = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(0x3C));
        if (peOffset < 0x40 || peOffset > HeaderBytes - 24 ||
            BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(peOffset)) != 0x00004550) // "PE\0\0"
            throw new InvalidDataException($"Invalid PE header offset 0x{peOffset:X} at 0x{moduleBase:X}.");
        int count = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(peOffset + 6));
        int optionalSize = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(peOffset + 20));
        int table = peOffset + 24 + optionalSize;
        if (count is 0 or > MaxSections || table + count * 40 > HeaderBytes)
            throw new InvalidDataException($"Invalid PE section table ({count} sections at +0x{table:X}).");

        var sections = new List<Section>(count);
        for (int i = 0; i < count; i++)
        {
            var entry = header.AsSpan(table + i * 40, 40);
            string name = System.Text.Encoding.ASCII.GetString(entry[..8]).TrimEnd('\0');
            uint virtualSize = BinaryPrimitives.ReadUInt32LittleEndian(entry[8..]);
            uint virtualAddress = BinaryPrimitives.ReadUInt32LittleEndian(entry[12..]);
            if (virtualSize == 0) continue;
            sections.Add(new Section(name, moduleBase + virtualAddress, virtualSize));
        }
        sections.Sort((a, b) => a.Start.CompareTo(b.Start));
        return sections;
    }

    internal static Result ScanRel(int pid, ulong moduleBase, int operandOffset, SignaturePattern pattern)
    {
        IReadOnlyList<Section> sections;
        try
        {
            sections = ReadSections(pid, moduleBase);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException)
        {
            return Result.Fail($"Cannot read module sections: {ex.Message}");
        }

        var unreadable = new List<string>();
        foreach (var section in sections)
        {
            ulong? match;
            try
            {
                match = SignatureScan.ScanRange(pid, section.Start, section.Start + section.Size, pattern);
            }
            catch (IOException)
            {
                unreadable.Add(section.Name.Length > 0 ? section.Name : $"0x{section.Start:X}");
                continue;
            }
            if (match is not ulong found) continue;

            ulong? operand = ResolveRel32(found, operandOffset, -4); // operand address = match + offset
            if (operand is not ulong operandAddress)
                return Result.Fail($"Operand offset {operandOffset} from match 0x{found:X} is outside the address space.");
            int displacement;
            try
            {
                displacement = MemoryAccess.ReadInt32(pid, operandAddress);
            }
            catch (IOException ex)
            {
                return Result.Fail($"Match at 0x{found:X}, but the displacement at 0x{operandAddress:X} is unreadable: {ex.Message}");
            }
            ulong? target = ResolveRel32(found, operandOffset, displacement);
            return target is ulong address && address != 0
                ? new Result(address, found, displacement, null)
                : Result.Fail($"Match at 0x{found:X} with displacement {displacement} gives an invalid address.");
        }
        return Result.Fail(unreadable.Count == 0
            ? "Signature not found in any module section."
            : $"Signature not found; unreadable sections were skipped: {string.Join(", ", unreadable)}.");
    }

    /// <summary>Base of the module image: the lowest readable offset-zero mapping of the named file.</summary>
    internal static ulong? FindModuleBase(int pid, string moduleFileName) =>
        Proc.Maps(pid).Where(m => m.Offset == 0 && m.Readable &&
                string.Equals(Path.GetFileName(m.Path), moduleFileName, StringComparison.OrdinalIgnoreCase))
            .Select(m => (ulong?)m.Start).Min();

    // ---------------------------------------------------------------- tests

    internal static int SelfTest()
    {
        var failures = new List<string>();
        void Check(bool ok, string name) { if (!ok) failures.Add(name); }

        // Pure arithmetic, including sign extension and boundaries.
        Check(ResolveRel32(0x140001000, 3, 0x10) == 0x140001017, "positive displacement");
        Check(ResolveRel32(0x140001000, 3, -0x20) == 0x140000FE7, "negative displacement");
        Check(ResolveRel32(0x140001000, -2, 0) == 0x140001002, "negative operand offset");
        Check(ResolveRel32(0x180000000, 3, int.MinValue) == 0x100000007, "int.MinValue displacement");
        Check(ResolveRel32(0x100000000, 3, int.MaxValue) == 0x180000006, "int.MaxValue displacement");
        Check(ResolveRel32(0, 3, -8) is null, "wrap below zero rejected");
        Check(ResolveRel32(ulong.MaxValue - 2, 3, 0) is null, "wrap above 2^64 rejected");

        // A synthetic PE image in this process: headers + .text (pattern) + .data (duplicate pattern).
        const int imageSize = 0x3000;
        using (var image = new GuardedBuffer(imageSize)) // image end is followed by an inaccessible page
        {
            ulong baseAddress = image.Address;
            var span = image.Span;
            static void WriteHeader(Span<byte> span, int sectionCount)
            {
                const int peOffset = 0x80;
                span[..0x1000].Clear();
                span[0] = (byte)'M'; span[1] = (byte)'Z';
                BinaryPrimitives.WriteInt32LittleEndian(span[0x3C..], peOffset);
                BinaryPrimitives.WriteUInt32LittleEndian(span[peOffset..], 0x00004550);
                BinaryPrimitives.WriteUInt16LittleEndian(span[(peOffset + 6)..], (ushort)sectionCount);
                BinaryPrimitives.WriteUInt16LittleEndian(span[(peOffset + 20)..], 0xF0);
                int table = peOffset + 24 + 0xF0;
                (string Name, uint Va, uint Size)[] defs = [(".data", 0x2000, 0x1000), (".text", 0x1000, 0x1000)];
                for (int i = 0; i < sectionCount; i++)
                {
                    var entry = span.Slice(table + i * 40, 40);
                    System.Text.Encoding.ASCII.GetBytes(defs[i % 2].Name, entry);
                    BinaryPrimitives.WriteUInt32LittleEndian(entry[8..], defs[i % 2].Size);
                    BinaryPrimitives.WriteUInt32LittleEndian(entry[12..], defs[i % 2].Va);
                }
            }

            // mov rax,[rip+disp32]; test rax,rax  ->  48 8B 05 <disp32> 48 85 C0
            byte[] code(int disp) { var b = new byte[] { 0x48, 0x8B, 0x05, 0, 0, 0, 0, 0x48, 0x85, 0xC0 }; BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(3), disp); return b; }
            code(-0x100).CopyTo(span[0x1200..]);  // .text match (first by address even though listed second)
            code(0x40).CopyTo(span[0x2400..]);    // .data duplicate
            var pattern = SignaturePattern.Parse("48 8B 05 ?? ?? ?? ?? 48 85 C0");
            int pid = Environment.ProcessId;

            WriteHeader(span, 2);
            var sections = ReadSections(pid, baseAddress);
            Check(sections.Count == 2 && sections[0].Name == ".text" && sections[0].Start == baseAddress + 0x1000,
                "sections parsed and ordered by address");
            var r = ScanRel(pid, baseAddress, 3, pattern);
            Check(r.Success && r.Match == baseAddress + 0x1200 && r.Displacement == -0x100 &&
                  r.Address == baseAddress + 0x1200 + 7 - 0x100, $"ScanRel first match, negative displacement ({r.Error})");

            span[0x1200] = 0x90; // remove the .text match: the .data one is found next
            r = ScanRel(pid, baseAddress, 3, pattern);
            Check(r.Success && r.Address == baseAddress + 0x2400 + 7 + 0x40, "ScanRel match in a later section");

            span[0x2400] = 0x90;
            r = ScanRel(pid, baseAddress, 3, pattern);
            Check(!r.Success && r.Error!.Contains("not found"), "no match reported as failure");

            code(0).CopyTo(span[0x1FF6..]); // pattern ends exactly at the section end (boundary)
            r = ScanRel(pid, baseAddress, 3, pattern);
            Check(r.Success && r.Address == baseAddress + 0x1FF6 + 7, "match touching the section end");

            r = ScanRel(pid, baseAddress, imageSize - 0x1FF6 + 8, pattern); // operand lands in the guard page
            Check(!r.Success && r.Error!.Contains("unreadable"), "unreadable displacement is an error, not match+offset+4");

            code(int.MinValue).CopyTo(span[0x1FF6..]);
            r = ScanRel(pid, (ulong)0, 3, pattern);
            Check(!r.Success, "unreadable module base");
            r = ScanRel(pid, baseAddress, 3, pattern);
            Check(r.Success && r.Address == baseAddress + 0x1FF6 + 7 - 0x80000000UL, "int.MinValue displacement in memory");

            span[0] = (byte)'X';
            Check(ScanRel(pid, baseAddress, 3, pattern).Error?.Contains("MZ") == true, "missing MZ rejected");
            WriteHeader(span, 2);
            BinaryPrimitives.WriteInt32LittleEndian(span[0x3C..], 0x7FFF);
            Check(ScanRel(pid, baseAddress, 3, pattern).Error?.Contains("PE header") == true, "bad e_lfanew rejected");
            WriteHeader(span, 0);
            Check(ScanRel(pid, baseAddress, 3, pattern).Error?.Contains("section table") == true, "zero sections rejected");
            WriteHeader(span, 97);
            Check(ScanRel(pid, baseAddress, 3, pattern).Error?.Contains("section table") == true, "too many sections rejected");
        }

        if (failures.Count > 0)
        {
            foreach (var f in failures) Console.Error.WriteLine($"FAIL: relative scan: {f}.");
            return 3;
        }
        Console.WriteLine("PASS: rel32 arithmetic (signed, negative offsets, wrap rejection), PE section discovery, " +
            "ScanRel first-match order, section boundaries, unreadable operands and malformed headers.");
        return 0;
    }
}
