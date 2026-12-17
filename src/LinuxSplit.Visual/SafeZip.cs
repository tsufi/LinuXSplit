using System.IO.Compression;

namespace LinuxSplit.Visual;

public sealed class PackageException(string message) : Exception(message);

public sealed record ZipLimits(long MaxArchiveBytes, int MaxEntries, long MaxTotalBytes, long MaxEntryBytes, double MaxRatio = 200);

/// <summary>
/// Reads untrusted ZIP archives without trusting their metadata: entry names are checked against path traversal,
/// absolute paths, backslashes, duplicates (case-insensitive) and symbolic links; sizes are enforced while
/// decompressing (declared sizes can lie), so ZIP bombs stop at the limit.
/// </summary>
public static class SafeZip
{
    /// <summary>Returns the entries' bytes, keyed by their (validated) relative path.</summary>
    public static Dictionary<string, byte[]> Read(string zipPath, ZipLimits limits, Func<string, bool> allowedName)
    {
        var info = new FileInfo(zipPath);
        if (!info.Exists) throw new PackageException("The file does not exist.");
        if (info.LinkTarget is not null) throw new PackageException("The file is a symbolic link.");
        if (info.Length > limits.MaxArchiveBytes) throw new PackageException($"The file is too large ({info.Length / 1048576.0:0.#} MiB; maximum {limits.MaxArchiveBytes / 1048576} MiB).");
        ZipArchive zip;
        try { zip = ZipFile.OpenRead(zipPath); }
        catch (InvalidDataException) { throw new PackageException("The file is not a valid ZIP archive."); }
        using (zip)
        {
            if (zip.Entries.Count > limits.MaxEntries) throw new PackageException($"Too many files in the archive ({zip.Entries.Count}; maximum {limits.MaxEntries}).");
            var result = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long total = 0;
            foreach (var e in zip.Entries)
            {
                string name = e.FullName;
                if (name.EndsWith('/')) { CheckName(name.TrimEnd('/')); continue; } // directory entry
                CheckName(name);
                int unixMode = (e.ExternalAttributes >> 16) & 0xF000;
                if (unixMode == 0xA000) throw new PackageException($"'{name}' is a symbolic link; links are not allowed.");
                if (unixMode != 0 && unixMode != 0x8000) throw new PackageException($"'{name}' is not a regular file.");
                if (!allowedName(name)) throw new PackageException($"Unexpected file '{name}' in the archive.");
                if (!seen.Add(name)) throw new PackageException($"'{name}' appears twice in the archive.");
                if (e.Length > limits.MaxEntryBytes) throw new PackageException($"'{name}' is too large.");
                if (e.CompressedLength > 0 && e.Length / (double)e.CompressedLength > limits.MaxRatio && e.Length > 1_000_000)
                    throw new PackageException($"'{name}' has a suspicious compression ratio (possible ZIP bomb).");
                using var s = e.Open();
                using var ms = new MemoryStream();
                var buffer = new byte[81920];
                int n;
                while ((n = s.Read(buffer)) > 0)
                {
                    total += n;
                    if (ms.Length + n > limits.MaxEntryBytes) throw new PackageException($"'{name}' is larger than declared or allowed (possible ZIP bomb).");
                    if (total > limits.MaxTotalBytes) throw new PackageException($"The archive expands to more than {limits.MaxTotalBytes / 1048576} MiB (possible ZIP bomb).");
                    ms.Write(buffer, 0, n);
                }
                result[name] = ms.ToArray();
            }
            return result;
        }
    }

    private static void CheckName(string name)
    {
        if (name.Length == 0 || name.Length > 200 || name.StartsWith('/') || name.Contains('\\') || name.Contains(':') ||
            name.Any(char.IsControl) || name.Split('/').Any(p => p.Length == 0 || p == "." || p == ".."))
            throw new PackageException($"Unsafe file name '{name}' in the archive (path traversal or absolute path).");
    }

    /// <summary>Writes files (relative path → bytes) as a ZIP, atomically.</summary>
    public static void Write(string path, IEnumerable<KeyValuePair<string, byte[]>> files)
    {
        string temp = $"{path}.tmp-{Environment.ProcessId}-{Guid.NewGuid():N}";
        try
        {
            using (var fs = new FileStream(temp, FileMode.CreateNew))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
                foreach (var (name, data) in files.OrderBy(f => f.Key, StringComparer.Ordinal))
                {
                    var e = zip.CreateEntry(name, name.EndsWith(".png", StringComparison.Ordinal) ? CompressionLevel.NoCompression : CompressionLevel.Optimal);
                    e.LastWriteTime = new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero); // reproducible, no local timestamps
                    e.ExternalAttributes = 0x81A4 << 16; // regular file, 0644
                    using var s = e.Open();
                    s.Write(data);
                }
            File.Move(temp, path, overwrite: true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
