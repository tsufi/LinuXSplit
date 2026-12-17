using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace LinuxSplit.Web;

public sealed class ThemePackageException(string message) : Exception(message);

/// <summary>An installed custom web layout (HTML/CSS/JS theme).</summary>
public sealed record ThemeInfo(string Id, string Name, string Version, string Author, string Description, string Entry,
    IReadOnlyList<ThemeOption> Options, string Directory);

/// <summary>A configuration option a theme declares (shown in the Web Display Manager, passed read-only to the theme).</summary>
public sealed record ThemeOption(string Key, string Label, string Default);

/// <summary>
/// Theme packages (.zip with <c>manifest.json</c>): validated as untrusted input and stored under the managed
/// themes folder. Nothing is executed natively; themes only run in the browser sandbox (separate origin, CSP).
/// <code>{ "lxsTheme": 1, "name": "…", "version": "1.0", "author": "…", "entry": "index.html", "options": [{ "key": "accent", "label": "Accent", "default": "#ff2a3d" }] }</code>
/// </summary>
public sealed partial class ThemeStore(string root)
{
    public const long MaxPackageBytes = 20L << 20, MaxFileBytes = 5L << 20;
    public const int MaxFiles = 500;

    /// <summary>Web content only: no executables, scripts for other platforms or archives.</summary>
    public static readonly IReadOnlyDictionary<string, string> ContentTypes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        [".html"] = "text/html; charset=utf-8", [".htm"] = "text/html; charset=utf-8", [".css"] = "text/css; charset=utf-8",
        [".js"] = "text/javascript; charset=utf-8", [".mjs"] = "text/javascript; charset=utf-8", [".json"] = "application/json",
        [".txt"] = "text/plain; charset=utf-8", [".md"] = "text/plain; charset=utf-8",
        [".png"] = "image/png", [".jpg"] = "image/jpeg", [".jpeg"] = "image/jpeg", [".gif"] = "image/gif", [".webp"] = "image/webp",
        [".svg"] = "image/svg+xml", [".ico"] = "image/x-icon",
        [".woff"] = "font/woff", [".woff2"] = "font/woff2", [".ttf"] = "font/ttf", [".otf"] = "font/otf",
        [".mp3"] = "audio/mpeg", [".ogg"] = "audio/ogg", [".wav"] = "audio/wav", [".webm"] = "video/webm", [".mp4"] = "video/mp4",
    };

    public string Root { get; } = root;

    [GeneratedRegex(@"^[A-Za-z0-9_\-][A-Za-z0-9_.\-]*$")]
    private static partial Regex SegmentPattern();

    /// <summary>A safe relative path: segments of letters, digits, "_", "-", "."; no "..", hidden files, drive letters or backslashes.</summary>
    public static bool IsSafePath(string path) =>
        path.Length is > 0 and <= 200 && !path.StartsWith('/') && !path.Contains('\\') &&
        path.Split('/').All(s => s.Length is > 0 and <= 100 && s != "." && s != ".." && SegmentPattern().IsMatch(s));

    public IReadOnlyList<ThemeInfo> List()
    {
        if (!Directory.Exists(Root)) return [];
        var list = new List<ThemeInfo>();
        foreach (var dir in Directory.EnumerateDirectories(Root).Where(d => !Path.GetFileName(d).StartsWith('.')).Order())
            try { list.Add(ReadManifest(dir, Path.GetFileName(dir))); }
            catch (Exception ex) when (ex is ThemePackageException or IOException or JsonException) { }
        return list;
    }

    public ThemeInfo? Get(string id) => IsSafePath(id) && !id.Contains('/') && Directory.Exists(Path.Combine(Root, id))
        ? List().FirstOrDefault(t => t.Id == id) : null;

    private static ThemeInfo ReadManifest(string dir, string id)
    {
        string path = Path.Combine(dir, "manifest.json");
        if (!File.Exists(path)) throw new ThemePackageException("manifest.json is missing.");
        if (new FileInfo(path).Length > 64 * 1024) throw new ThemePackageException("manifest.json is too large.");
        return ParseManifest(File.ReadAllText(path), id, dir);
    }

    private static ThemeInfo ParseManifest(string json, string id, string dir)
    {
        JsonObject m;
        try { m = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { MaxDepth = 16 })?.AsObject() ?? throw new ThemePackageException("manifest.json is empty."); }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { throw new ThemePackageException("manifest.json is not valid JSON: " + ex.Message); }
        if ((int?)m["lxsTheme"] != 1) throw new ThemePackageException("manifest.json must contain \"lxsTheme\": 1 (theme API version 1).");
        string name = Limit((string?)m["name"], 80) ?? throw new ThemePackageException("The theme needs a name.");
        string entry = (string?)m["entry"] ?? "index.html";
        if (!IsSafePath(entry) || !entry.EndsWith(".html", StringComparison.OrdinalIgnoreCase)) throw new ThemePackageException("The entry must be a relative .html file.");
        var options = (m["options"] as JsonArray ?? []).Take(50).Select(o => o as JsonObject).OfType<JsonObject>()
            .Select(o => new ThemeOption(Limit((string?)o["key"], 40) ?? "", Limit((string?)o["label"], 80) ?? (string?)o["key"] ?? "", Limit((string?)o["default"], 200) ?? ""))
            .Where(o => o.Key.Length > 0 && SegmentPattern().IsMatch(o.Key)).ToList();
        return new ThemeInfo(id, name, Limit((string?)m["version"], 20) ?? "", Limit((string?)m["author"], 80) ?? "",
            Limit((string?)m["description"], 400) ?? "", entry, options, dir);
    }

    private static string? Limit(string? s, int max) => s is null ? null : s.Length > max ? s[..max] : s;

    /// <summary>
    /// Validates a theme package without installing it (untrusted input: sizes, file names and types, manifest,
    /// entry file). Returns the theme it would install; <see cref="ThemeInfo.Directory"/> is empty.
    /// </summary>
    public ThemeInfo Inspect(string zipPath)
    {
        var (info, _, zip) = Open(zipPath);
        zip.Dispose();
        return info;
    }

    private static (ThemeInfo Info, List<ZipArchiveEntry> Files, ZipArchive Zip) Open(string zipPath)
    {
        var info = new FileInfo(zipPath);
        if (!info.Exists) throw new ThemePackageException("File not found.");
        if (info.Length > MaxPackageBytes) throw new ThemePackageException($"The package is larger than {MaxPackageBytes >> 20} MiB.");
        ZipArchive zip;
        try { zip = ZipFile.OpenRead(zipPath); }
        catch (InvalidDataException) { throw new ThemePackageException("This is not a valid theme package (.zip)."); }
        try
        {
            var files = zip.Entries.Where(e => !e.FullName.EndsWith('/')).ToList();
            if (files.Count == 0 || files.Count > MaxFiles) throw new ThemePackageException($"A theme has 1 to {MaxFiles} files.");
            long total = 0;
            foreach (var e in files)
            {
                if (!IsSafePath(e.FullName)) throw new ThemePackageException($"Unsafe file name: {e.FullName}");
                if (!ContentTypes.ContainsKey(Path.GetExtension(e.FullName)) && e.FullName != "manifest.json" && !e.FullName.EndsWith("LICENSE", StringComparison.Ordinal))
                    throw new ThemePackageException($"File type not allowed in themes: {e.FullName}");
                if (e.Length > MaxFileBytes) throw new ThemePackageException($"{e.FullName} is larger than {MaxFileBytes >> 20} MiB.");
                total += e.Length;
            }
            if (total > MaxPackageBytes) throw new ThemePackageException($"The unpacked theme is larger than {MaxPackageBytes >> 20} MiB.");
            var manifestEntry = zip.GetEntry("manifest.json") ?? throw new ThemePackageException("manifest.json is missing.");
            if (manifestEntry.Length > 64 * 1024) throw new ThemePackageException("manifest.json is too large.");
            string manifest;
            using (var reader = new StreamReader(manifestEntry.Open())) manifest = reader.ReadToEnd();
            var parsed = ParseManifest(manifest, "", "");
            if (zip.GetEntry(parsed.Entry) is null) throw new ThemePackageException($"The entry file {parsed.Entry} is missing.");
            string slug = new string(parsed.Name.ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-').ToArray()).Trim('-');
            if (slug.Length == 0) slug = "theme";
            string id = (slug.Length > 40 ? slug[..40] : slug) + "-" + Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(parsed.Name)))[..6].ToLowerInvariant();
            return (parsed with { Id = id }, files, zip);
        }
        catch
        {
            zip.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Validates and installs a theme package. Replaces an installed theme with the same name (the theme ID comes
    /// from the name, so displays using it keep working); with <paramref name="backup"/> the installed version is
    /// backed up first (see <see cref="ListBackups"/>).
    /// </summary>
    public ThemeInfo Import(string zipPath, bool backup = false)
    {
        var (parsed, files, zip) = Open(zipPath);
        using var _ = zip;
        string id = parsed.Id;
        Directory.CreateDirectory(Root);
        string temp = Path.Combine(Root, ".import-" + Guid.NewGuid().ToString("N"));
        try
        {
            long written = 0;
            foreach (var e in files)
            {
                string target = Path.GetFullPath(Path.Combine(temp, e.FullName));
                if (!target.StartsWith(Path.GetFullPath(temp) + Path.DirectorySeparatorChar, StringComparison.Ordinal)) throw new ThemePackageException("Unsafe path.");
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                using var input = e.Open();
                using var output = File.Create(target);
                CopyLimited(input, output, MaxFileBytes);
                written += output.Length;
                if (written > MaxPackageBytes) throw new ThemePackageException($"The unpacked theme is larger than {MaxPackageBytes >> 20} MiB.");
            }
            string final = Path.Combine(Root, id);
            if (Directory.Exists(final))
            {
                if (backup) Backup(id, "before update");
                Directory.Delete(final, recursive: true);
            }
            Directory.Move(temp, final);
            return ReadManifest(final, id);
        }
        finally
        {
            if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true);
        }
    }

    /// <summary>Copies at most <paramref name="max"/> bytes (zip headers can lie about sizes).</summary>
    private static void CopyLimited(Stream input, Stream output, long max)
    {
        var buffer = new byte[81920];
        long total = 0;
        int n;
        while ((n = input.Read(buffer)) > 0)
        {
            total += n;
            if (total > max) throw new ThemePackageException("A file is larger than declared.");
            output.Write(buffer, 0, n);
        }
    }

    public const int MaxBackupsPerTheme = 10;
    private string BackupsDir => Path.Combine(Root, ".backups");

    /// <summary>Copies an installed theme to <c>.backups/&lt;id&gt;@&lt;UTC time&gt;@&lt;reason&gt;</c> (newest 10 kept per theme).</summary>
    public string Backup(string id, string reason = "manual")
    {
        var theme = Get(id) ?? throw new ThemePackageException("The theme is not installed.");
        string safeReason = new string(reason.Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-').ToArray());
        string target = Path.Combine(BackupsDir, $"{id}@{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}@{safeReason}");
        CopyDirectory(theme.Directory, target);
        foreach (var old in ListBackups(id).Skip(MaxBackupsPerTheme)) Directory.Delete(old.Path, recursive: true);
        return target;
    }

    /// <summary>Backups of one theme, newest first.</summary>
    public IReadOnlyList<(string Path, DateTime CreatedUtc, string Version, string Reason)> ListBackups(string id)
    {
        if (!Directory.Exists(BackupsDir) || !IsSafePath(id) || id.Contains('/')) return [];
        return [.. Directory.EnumerateDirectories(BackupsDir, id + "@*")
            .Select(d => (Path: d, Parts: System.IO.Path.GetFileName(d).Split('@')))
            .Where(x => x.Parts.Length == 3 && x.Parts[0] == id)
            .Select(x =>
            {
                DateTime.TryParseExact(x.Parts[1], "yyyyMMdd-HHmmss-fff", null, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var t);
                string version = "";
                try { version = ReadManifest(x.Path, id).Version; } catch (Exception ex) when (ex is ThemePackageException or IOException) { }
                return (x.Path, t, version, x.Parts[2]);
            })
            .OrderByDescending(x => x.t)];
    }

    /// <summary>
    /// Restores the newest backup of a theme (only backups made for <paramref name="reason"/>, e.g. "before update",
    /// when given). The current version is backed up first; the restored backup is removed. Returns the restored theme.
    /// </summary>
    public ThemeInfo RestoreLatestBackup(string id, string? reason = null)
    {
        string? wanted = reason is null ? null : new string(reason.Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-').ToArray());
        var latest = ListBackups(id).FirstOrDefault(b => wanted is null || b.Reason == wanted);
        if (latest.Path is null) throw new ThemePackageException("There is no backup of this theme.");
        string staged = Path.Combine(Root, ".restore-" + Guid.NewGuid().ToString("N"));
        CopyDirectory(latest.Path, staged);
        string final = Path.Combine(Root, id);
        if (Directory.Exists(final)) { Backup(id, "before rollback"); Directory.Delete(final, recursive: true); }
        Directory.Move(staged, final);
        Directory.Delete(latest.Path, recursive: true); // that version is installed again
        return ReadManifest(final, id);
    }

    private static void CopyDirectory(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            if (new FileInfo(file).LinkTarget is not null) continue;
            string target = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }

    public void Remove(string id)
    {
        if (Get(id) is { } t) Directory.Delete(t.Directory, recursive: true);
    }

    /// <summary>A file of an installed theme, or null (unsafe path, unknown type, missing).</summary>
    public (string Path, string ContentType)? ThemeFile(string themeId, string relative)
    {
        if (Get(themeId) is not { } t || !IsSafePath(relative)) return null;
        if (!ContentTypes.TryGetValue(System.IO.Path.GetExtension(relative), out var type)) return null;
        string full = System.IO.Path.GetFullPath(System.IO.Path.Combine(t.Directory, relative));
        if (!full.StartsWith(System.IO.Path.GetFullPath(t.Directory) + System.IO.Path.DirectorySeparatorChar, StringComparison.Ordinal)) return null;
        var info = new FileInfo(full);
        if (!info.Exists || info.LinkTarget is not null || info.Length > MaxFileBytes) return null;
        return (full, type);
    }
}
