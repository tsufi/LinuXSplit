using System.Text;
using System.Text.RegularExpressions;

namespace LinuxSplit.Visual;

/// <summary>Filesystem helpers shared by the profile store and packages: data location, atomic writes, path guards.</summary>
public static partial class Storage
{
    /// <summary>
    /// The per-user data directory: $XDG_DATA_HOME/linuxsplit (default ~/.local/share/linuxsplit) on Linux, the local
    /// application data folder elsewhere. Never the installation directory.
    /// </summary>
    public static string DataRoot()
    {
        if (OperatingSystem.IsLinux() || OperatingSystem.IsFreeBSD())
        {
            string data = Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } x && Path.IsPathRooted(x)
                ? x : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
            return Path.Combine(data, "linuxsplit");
        }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LinuXSplit");
    }

    public static void WriteAtomic(string path, byte[] content)
    {
        string temp = $"{path}.tmp-{Environment.ProcessId}-{Guid.NewGuid():N}";
        using (var f = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
        {
            f.Write(content);
            f.Flush(flushToDisk: true);
        }
        File.Move(temp, path, overwrite: true);
    }

    public static void WriteAtomic(string path, string text) => WriteAtomic(path, new UTF8Encoding(false).GetBytes(text));

    public static bool IsTempFile(string name) => name.Contains(".tmp-", StringComparison.Ordinal);

    [GeneratedRegex("^[a-z0-9][a-z0-9-]{2,63}$")]
    private static partial Regex IdPattern();

    /// <summary>Profile and asset IDs: lowercase ASCII letters, digits and '-', 3–64 characters (safe on every filesystem).</summary>
    public static bool IsValidId(string? id) => id is not null && IdPattern().IsMatch(id);

    public static string NewId(string prefix) => $"{prefix}-{Guid.NewGuid():N}"[..(prefix.Length + 13)];

    /// <summary>
    /// Resolves <paramref name="relative"/> inside <paramref name="root"/>: rejects absolute paths, '..', empty
    /// segments, backslashes and symbolic links anywhere along the path.
    /// </summary>
    public static string SafeCombine(string root, string relative)
    {
        if (relative.Length == 0 || Path.IsPathRooted(relative) || relative.Contains('\\') || relative.Contains(':') || relative.Contains('\0'))
            throw new InvalidDataException($"Unsafe path '{relative}'.");
        var parts = relative.Split('/');
        if (parts.Any(p => p.Length == 0 || p == "." || p == ".."))
            throw new InvalidDataException($"Unsafe path '{relative}'.");
        string full = Path.GetFullPath(Path.Combine(root, Path.Combine(parts)));
        string rootFull = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(rootFull, StringComparison.Ordinal)) throw new InvalidDataException($"Path '{relative}' leaves its directory.");
        string probe = rootFull.TrimEnd(Path.DirectorySeparatorChar);
        foreach (var p in parts)
        {
            probe = Path.Combine(probe, p);
            if ((File.Exists(probe) || Directory.Exists(probe)) && new FileInfo(probe).LinkTarget is not null)
                throw new InvalidDataException($"Path '{relative}' goes through a symbolic link.");
        }
        return full;
    }

    /// <summary>Copies a directory tree (regular files only; links are refused).</summary>
    public static void CopyTree(string from, string to, Func<string, bool>? include = null)
    {
        Directory.CreateDirectory(to);
        foreach (var entry in new DirectoryInfo(from).EnumerateFileSystemInfos())
        {
            if (entry.LinkTarget is not null) throw new InvalidDataException($"'{entry.Name}' is a symbolic link.");
            if (include is not null && !include(Path.GetRelativePath(from, entry.FullName))) continue;
            string target = Path.Combine(to, entry.Name);
            if (entry is DirectoryInfo d) CopyTree(d.FullName, target, include is null ? null : rel => include(Path.Combine(entry.Name, rel)));
            else File.Copy(entry.FullName, target);
        }
    }

    public static string Sha256(byte[] data) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(data));
}
