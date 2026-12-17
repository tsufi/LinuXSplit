using System.Buffers.Binary;
using System.Text;
using LiveSplit.ComponentUtil;

namespace LinuxSplit.Asl;

/// <summary>
/// Reads the VS_VERSIONINFO resource of a Windows PE file (what Windows' FileVersionInfo.GetVersionInfo returns),
/// reading only the headers and the resource, never the whole file. String values come from the string table of the
/// first <c>VarFileInfo\Translation</c> entry, falling back to 040904B0, 040904E4, 04090000 and then the first table,
/// as Windows does. Numeric parts come from VS_FIXEDFILEINFO.
/// </summary>
public static class PeVersionInfo
{
    private const int MaxResourceBytes = 1 << 20;

    public static ModuleVersionInfo? TryRead(string path)
    {
        try
        {
            using var file = File.OpenHandle(path);
            return Read(file, path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentOutOfRangeException or InvalidDataException)
        {
            return null;
        }
    }

    private static byte[] ReadAt(Microsoft.Win32.SafeHandles.SafeFileHandle file, long offset, int length)
    {
        if (offset < 0 || length is < 0 or > MaxResourceBytes) throw new InvalidDataException("bad offset");
        var buffer = new byte[length];
        int done = 0;
        while (done < length)
        {
            int n = RandomAccess.Read(file, buffer.AsSpan(done), offset + done);
            if (n == 0) throw new InvalidDataException("truncated file");
            done += n;
        }
        return buffer;
    }

    private static ModuleVersionInfo? Read(Microsoft.Win32.SafeHandles.SafeFileHandle file, string path)
    {
        var dos = ReadAt(file, 0, 64);
        if (dos[0] != 'M' || dos[1] != 'Z') return null;
        int pe = BinaryPrimitives.ReadInt32LittleEndian(dos.AsSpan(0x3C));
        var coff = ReadAt(file, pe, 24);
        if (BinaryPrimitives.ReadUInt32LittleEndian(coff) != 0x00004550) return null;
        int sections = BinaryPrimitives.ReadUInt16LittleEndian(coff.AsSpan(6));
        int optionalSize = BinaryPrimitives.ReadUInt16LittleEndian(coff.AsSpan(20));
        var optional = ReadAt(file, pe + 24, optionalSize);
        int dataDirs = BinaryPrimitives.ReadUInt16LittleEndian(optional) == 0x20B ? 112 : 96;
        if (optionalSize < dataDirs + 24) return null;
        uint resourceRva = BinaryPrimitives.ReadUInt32LittleEndian(optional.AsSpan(dataDirs + 16));
        if (resourceRva == 0) return null;

        var table = ReadAt(file, pe + 24 + optionalSize, sections * 40);
        long RvaToOffset(uint rva)
        {
            for (int i = 0; i < sections; i++)
            {
                var s = table.AsSpan(i * 40);
                uint va = BinaryPrimitives.ReadUInt32LittleEndian(s[12..]);
                uint size = Math.Max(BinaryPrimitives.ReadUInt32LittleEndian(s[8..]), BinaryPrimitives.ReadUInt32LittleEndian(s[16..]));
                if (rva >= va && rva < va + size) return BinaryPrimitives.ReadUInt32LittleEndian(s[20..]) + (rva - va);
            }
            throw new InvalidDataException("RVA outside sections");
        }

        long root = RvaToOffset(resourceRva);
        // Resource directory entries: level 1 type (RT_VERSION = 16), level 2 name, level 3 language.
        uint Entry(long directory, uint? id)
        {
            var header = ReadAt(file, directory, 16);
            int named = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(12));
            int ids = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(14));
            var entries = ReadAt(file, directory + 16, (named + ids) * 8);
            for (int i = 0; i < named + ids; i++)
            {
                uint name = BinaryPrimitives.ReadUInt32LittleEndian(entries.AsSpan(i * 8));
                if (id is null || ((name & 0x80000000) == 0 && name == id))
                    return BinaryPrimitives.ReadUInt32LittleEndian(entries.AsSpan(i * 8 + 4));
            }
            throw new InvalidDataException("no version resource");
        }
        uint type = Entry(root, 16);
        uint name = Entry(root + (type & 0x7FFFFFFF), null);
        uint language = Entry(root + (name & 0x7FFFFFFF), null);
        if ((type & name & 0x80000000) == 0 || (language & 0x80000000) != 0) throw new InvalidDataException("bad resource tree");
        var dataEntry = ReadAt(file, root + language, 8);
        uint dataRva = BinaryPrimitives.ReadUInt32LittleEndian(dataEntry);
        int dataSize = BinaryPrimitives.ReadInt32LittleEndian(dataEntry.AsSpan(4));
        return Parse(ReadAt(file, RvaToOffset(dataRva), dataSize), path);
    }

    private readonly record struct Block(string Key, int ValueOffset, int ValueLength, int Type, int ChildrenOffset, int End);

    private static Block ReadBlock(byte[] data, int offset)
    {
        int length = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset));
        int valueLength = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset + 2));
        int type = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset + 4));
        int end = Math.Min(offset + length, data.Length);
        int keyStart = offset + 6, keyEnd = keyStart;
        while (keyEnd + 1 < end && (data[keyEnd] | data[keyEnd + 1]) != 0) keyEnd += 2;
        string key = Encoding.Unicode.GetString(data, keyStart, keyEnd - keyStart);
        int valueOffset = Align(keyEnd + 2);
        int valueBytes = type == 1 ? valueLength * 2 : valueLength;
        return new Block(key, valueOffset, Math.Min(valueBytes, Math.Max(0, end - valueOffset)), type, Align(valueOffset + valueBytes), end);
    }

    private static int Align(int offset) => (offset + 3) & ~3;

    private static IEnumerable<Block> Children(byte[] data, Block parent)
    {
        for (int offset = parent.ChildrenOffset; offset + 6 <= parent.End;)
        {
            var child = ReadBlock(data, offset);
            if (child.End <= offset) yield break;
            yield return child;
            offset = Align(child.End);
        }
    }

    internal static ModuleVersionInfo? Parse(byte[] data, string path)
    {
        var root = ReadBlock(data, 0);
        if (root.Key != "VS_VERSION_INFO") return null;
        var info = new ModuleVersionInfo { FileName = path };
        if (root.ValueLength >= 52 && BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(root.ValueOffset)) == 0xFEEF04BD)
        {
            var f = data.AsSpan(root.ValueOffset);
            uint fileMs = BinaryPrimitives.ReadUInt32LittleEndian(f[8..]), fileLs = BinaryPrimitives.ReadUInt32LittleEndian(f[12..]);
            uint prodMs = BinaryPrimitives.ReadUInt32LittleEndian(f[16..]), prodLs = BinaryPrimitives.ReadUInt32LittleEndian(f[20..]);
            (info.FileMajorPart, info.FileMinorPart, info.FileBuildPart, info.FilePrivatePart) =
                ((int)(fileMs >> 16), (int)(fileMs & 0xFFFF), (int)(fileLs >> 16), (int)(fileLs & 0xFFFF));
            (info.ProductMajorPart, info.ProductMinorPart, info.ProductBuildPart, info.ProductPrivatePart) =
                ((int)(prodMs >> 16), (int)(prodMs & 0xFFFF), (int)(prodLs >> 16), (int)(prodLs & 0xFFFF));
        }

        var tables = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        var order = new List<string>();
        string? translation = null;
        foreach (var child in Children(data, root))
        {
            if (child.Key == "StringFileInfo")
            {
                foreach (var table in Children(data, child))
                {
                    var strings = new Dictionary<string, string>(StringComparer.Ordinal);
                    foreach (var s in Children(data, table))
                    {
                        string value = Encoding.Unicode.GetString(data, s.ValueOffset, s.ValueLength);
                        int nul = value.IndexOf('\0');
                        strings[s.Key] = nul < 0 ? value : value[..nul];
                    }
                    tables.TryAdd(table.Key, strings);
                    order.Add(table.Key);
                }
            }
            else if (child.Key == "VarFileInfo")
            {
                var var = Children(data, child).FirstOrDefault(v => v.Key == "Translation");
                if (var.ValueLength >= 4)
                    translation = $"{BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(var.ValueOffset)):X4}" +
                                  $"{BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(var.ValueOffset + 2)):X4}";
            }
        }
        var chosen = new[] { translation, "040904B0", "040904E4", "04090000" }
            .Where(k => k is not null && tables.ContainsKey(k)).Select(k => tables[k!]).FirstOrDefault()
            ?? (order.Count > 0 ? tables[order[0]] : null);
        if (chosen is not null)
        {
            info.FileVersion = chosen.GetValueOrDefault("FileVersion");
            info.ProductVersion = chosen.GetValueOrDefault("ProductVersion");
            info.ProductName = chosen.GetValueOrDefault("ProductName");
            info.FileDescription = chosen.GetValueOrDefault("FileDescription");
            info.CompanyName = chosen.GetValueOrDefault("CompanyName");
        }
        return info;
    }
}
