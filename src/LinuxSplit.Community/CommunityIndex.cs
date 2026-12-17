using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace LinuxSplit.Community;

/// <summary>A community index or download problem, with a message meant for the user.</summary>
public sealed class CommunityException(string message) : Exception(message);

/// <summary>Community content types. Unknown types in an index are kept and shown as incompatible.</summary>
public enum ContentType { VisualAutosplitter, WebTheme, Layout, Unknown }

/// <summary>What this LinuXSplit version supports (index format, app version, per-type content formats).</summary>
public static class CommunityCompatibility
{
    /// <summary>Highest community index format version this version reads.</summary>
    public const int IndexFormat = 1;

    /// <summary>The LinuXSplit version compared with an entry's <c>requires.linuxsplit</c>.</summary>
    public static readonly string AppVersion = LinuxSplit.Configuration.AppInfo.NumericVersion;

    public static ContentType TypeOf(string name) => name switch
    {
        "lxsva" => ContentType.VisualAutosplitter,
        "theme" => ContentType.WebTheme,
        "layout" => ContentType.Layout,
        _ => ContentType.Unknown,
    };

    public static string TypeName(ContentType t) => t switch
    {
        ContentType.VisualAutosplitter => "lxsva",
        ContentType.WebTheme => "theme",
        ContentType.Layout => "layout",
        _ => "unknown",
    };

    public static string DisplayName(ContentType t) => t switch
    {
        ContentType.VisualAutosplitter => "Visual autosplitter",
        ContentType.WebTheme => "Web theme",
        ContentType.Layout => "Timer layout",
        _ => "Unsupported content",
    };

    /// <summary>Highest content format per type: .lxsva format version, theme API version, layout schema version.</summary>
    public static int SupportedFormat(ContentType t) => t switch
    {
        ContentType.VisualAutosplitter => LinuxSplit.Visual.VisualFormat.Version,
        ContentType.WebTheme => 1,
        ContentType.Layout => LinuxSplit.Layout.LayoutDocument.CurrentSchemaVersion,
        _ => 0,
    };

    /// <summary>Largest download per type (the type's own package limit).</summary>
    public static long MaxDownloadBytes(ContentType t) => t switch
    {
        ContentType.VisualAutosplitter => LinuxSplit.Visual.Lxsva.Limits.MaxArchiveBytes,
        ContentType.WebTheme => LinuxSplit.Web.ThemeStore.MaxPackageBytes,
        ContentType.Layout => 1L << 20,
        _ => 0,
    };

    public static string FileExtension(ContentType t) => t switch
    {
        ContentType.VisualAutosplitter => LinuxSplit.Visual.Lxsva.Extension,
        ContentType.WebTheme => ".zip",
        ContentType.Layout => ".layout.json",
        _ => ".bin",
    };

    /// <summary>Why this LinuXSplit cannot use an entry, or null when it can.</summary>
    public static string? Incompatibility(CommunityEntry e)
    {
        if (e.Type == ContentType.Unknown) return $"Unsupported content type '{e.TypeName}' (it may need a newer LinuXSplit).";
        if (e.MinAppVersion.Length > 0 && LinuxSplit.Visual.Lxsva.CompareVersions(e.MinAppVersion, AppVersion) > 0)
            return $"Needs LinuXSplit {e.MinAppVersion} or newer (this is {AppVersion}).";
        if (e.Format > SupportedFormat(e.Type))
            return $"Needs format version {e.Format}; this LinuXSplit supports up to {SupportedFormat(e.Type)} for {DisplayName(e.Type).ToLowerInvariant()}s.";
        if (e.Download.Size > MaxDownloadBytes(e.Type))
            return $"The package is larger than allowed for {DisplayName(e.Type).ToLowerInvariant()}s ({MaxDownloadBytes(e.Type) >> 20} MiB).";
        return null;
    }
}

/// <summary>A file referenced by an index: where it is, and the exact size and SHA-256 it must have.</summary>
public sealed record CommunityFile(Uri Url, string Sha256, long Size);

/// <summary>One installable item of a community index (format: docs/community/index-format.md).</summary>
public sealed record CommunityEntry
{
    public required string Id { get; init; }
    public required string TypeName { get; init; }
    public ContentType Type => CommunityCompatibility.TypeOf(TypeName);
    public required string Name { get; init; }
    public required string Version { get; init; }
    public string Author { get; init; } = "";
    public required string License { get; init; }
    public string Description { get; init; } = "";
    public string Setup { get; init; } = "";
    public IReadOnlyList<string> Games { get; init; } = [];
    public IReadOnlyList<string> Categories { get; init; } = [];
    public IReadOnlyList<string> Platforms { get; init; } = [];
    public IReadOnlyList<string> CaptureMethods { get; init; } = [];
    public IReadOnlyList<string> Tags { get; init; } = [];
    public string MinAppVersion { get; init; } = "";
    public int Format { get; init; } = 1;
    public required CommunityFile Download { get; init; }
    public IReadOnlyList<CommunityFile> Previews { get; init; } = [];
    public Uri? Homepage { get; init; }
    public Uri? Issues { get; init; }
    public DateTime? Published { get; init; }

    public string? IncompatibleReason => CommunityCompatibility.Incompatibility(this);
}

/// <summary>A parsed, validated community index.</summary>
public sealed partial record CommunityIndex(int FormatVersion, string Name, string Description, DateTime? Updated,
    IReadOnlyList<CommunityEntry> Entries, IReadOnlyList<string> Warnings)
{
    public const long MaxBytes = 4L << 20;
    public const int MaxEntries = 5000;
    public const int MaxPreviews = 4;

    /// <summary>
    /// Parses an index (untrusted). Invalid entries are skipped with a warning; an invalid index or a newer major
    /// format throws <see cref="CommunityException"/>. URLs are resolved against <paramref name="source"/> and must
    /// pass its policy (https; http only on this computer; local files only inside a local index's folder).
    /// </summary>
    public static CommunityIndex Parse(byte[] json, CommunitySource source)
    {
        if (json.Length > MaxBytes) throw new CommunityException($"The index is larger than {MaxBytes >> 20} MiB.");
        JsonObject root;
        try
        {
            root = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { MaxDepth = 16 }) as JsonObject
                   ?? throw new CommunityException("The index is not a JSON object.");
        }
        catch (JsonException ex) { throw new CommunityException("The index is not valid JSON: " + ex.Message); }
        int format;
        try { format = (int?)root["lxsCommunityIndex"] ?? 0; }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException) { format = 0; }
        if (format < 1) throw new CommunityException("This is not a LinuXSplit community index (\"lxsCommunityIndex\" is missing).");
        if (format > CommunityCompatibility.IndexFormat)
            throw new CommunityException($"The index uses format {format}; this LinuXSplit reads format {CommunityCompatibility.IndexFormat}. Update LinuXSplit to browse it.");
        if (root["entries"] is not JsonArray entries) throw new CommunityException("The index has no \"entries\" list.");
        if (entries.Count > MaxEntries) throw new CommunityException($"The index has more than {MaxEntries} entries.");

        var warnings = new List<string>();
        var list = new List<CommunityEntry>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        int n = 0;
        foreach (var node in entries)
        {
            n++;
            string label = node is JsonObject o0 && Str(o0, "id", 64) is { Length: > 0 } i0 ? $"'{i0}'" : $"#{n}";
            try
            {
                var e = Entry(node as JsonObject ?? throw new CommunityException("not an object"), source);
                if (!ids.Add(e.Id)) throw new CommunityException("duplicate id");
                list.Add(e);
            }
            catch (CommunityException ex) { warnings.Add($"Entry {label} skipped: {ex.Message}"); }
            catch (Exception ex) when (ex is InvalidOperationException or FormatException or ArgumentException) { warnings.Add($"Entry {label} skipped: invalid value ({ex.Message})"); }
        }
        return new CommunityIndex(format, Str(root, "name", 80) ?? source.DisplayName, Str(root, "description", 1000) ?? "",
            Date(root, "updated"), list, warnings);
    }

    private static CommunityEntry Entry(JsonObject o, CommunitySource source)
    {
        string id = Str(o, "id", 64) ?? throw new CommunityException("\"id\" is missing");
        if (!IdPattern().IsMatch(id)) throw new CommunityException("\"id\" must be 2–64 lowercase letters, digits or '-'");
        string type = Str(o, "type", 32) ?? throw new CommunityException("\"type\" is missing");
        string name = Str(o, "name", 80) is { Length: > 0 } nm ? nm : throw new CommunityException("\"name\" is missing");
        string version = Str(o, "version", 20) ?? throw new CommunityException("\"version\" is missing");
        if (!VersionPattern().IsMatch(version)) throw new CommunityException("\"version\" must look like 1.2.0");
        string license = Str(o, "license", 80) is { Length: > 0 } li ? li : throw new CommunityException("\"license\" is required");
        var requires = o["requires"] as JsonObject;
        string minApp = requires is null ? "" : Str(requires, "linuxsplit", 20) ?? "";
        if (minApp.Length > 0 && !VersionPattern().IsMatch(minApp)) throw new CommunityException("\"requires.linuxsplit\" must look like 0.12.0");
        int fmt = requires?["format"] is JsonValue fv ? fv.GetValue<int>() : 1;
        if (fmt < 1) throw new CommunityException("\"requires.format\" must be 1 or more");
        var download = File(o["download"] as JsonObject ?? throw new CommunityException("\"download\" is missing"), source, "download");
        var previews = (o["previews"] as JsonArray ?? []).Take(MaxPreviews)
            .Select((p, k) => File(p as JsonObject ?? throw new CommunityException("a preview is not an object"), source, $"previews[{k}]")).ToList();
        return new CommunityEntry
        {
            Id = id, TypeName = type, Name = name, Version = version, License = license,
            Author = Str(o, "author", 80) ?? "", Description = Str(o, "description", 2000) ?? "", Setup = Str(o, "setup", 2000) ?? "",
            Games = List(o, "games"), Categories = List(o, "categories"), Platforms = List(o, "platforms"),
            CaptureMethods = List(o, "captureMethods"), Tags = List(o, "tags"),
            MinAppVersion = minApp, Format = fmt, Download = download, Previews = previews,
            Homepage = WebLink(o, "homepage"), Issues = WebLink(o, "issues"), Published = Date(o, "published"),
        };
    }

    private static CommunityFile File(JsonObject o, CommunitySource source, string what)
    {
        string url = Str(o, "url", 2000) ?? throw new CommunityException($"\"{what}.url\" is missing");
        string sha = (Str(o, "sha256", 64) ?? "").ToLowerInvariant();
        if (!ShaPattern().IsMatch(sha)) throw new CommunityException($"\"{what}.sha256\" must be 64 hexadecimal characters");
        long size = o["size"] is JsonValue sv ? sv.GetValue<long>() : -1;
        if (size is < 1 or > 1L << 31) throw new CommunityException($"\"{what}.size\" must be the file size in bytes");
        return new CommunityFile(source.Resolve(url), sha, size);
    }

    private static Uri? WebLink(JsonObject o, string key) =>
        Str(o, key, 500) is { Length: > 0 } s && Uri.TryCreate(s, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps && u.UserInfo.Length == 0 ? u : null;

    private static DateTime? Date(JsonObject o, string key) =>
        Str(o, key, 40) is { } s && DateTime.TryParse(s, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var d) ? d : null;

    /// <summary>A string value: control characters removed, trimmed, cut to <paramref name="max"/> characters.</summary>
    internal static string? Str(JsonObject o, string key, int max)
    {
        if (o[key] is not JsonValue v || !v.TryGetValue<string>(out var s)) return null;
        s = new string(s.Where(c => !char.IsControl(c) || c == '\n').ToArray()).Trim();
        return s.Length > max ? s[..max] : s;
    }

    private static IReadOnlyList<string> List(JsonObject o, string key) =>
        (o[key] as JsonArray ?? []).Take(30).OfType<JsonValue>()
            .Select(v => v.TryGetValue<string>(out var s) ? new string(s.Where(c => !char.IsControl(c)).ToArray()).Trim() : "")
            .Where(s => s.Length is > 0 and <= 100).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    [GeneratedRegex("^[a-z0-9][a-z0-9-]{1,63}$")] private static partial Regex IdPattern();
    [GeneratedRegex("^[0-9A-Za-z][0-9A-Za-z.+-]{0,19}$")] private static partial Regex VersionPattern();
    [GeneratedRegex("^[0-9a-f]{64}$")] private static partial Regex ShaPattern();

    public static string Sha256Hex(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
}

/// <summary>
/// Where an index comes from, and the download policy for everything it references:
/// <list type="bullet">
/// <item>https:// anywhere (no credentials in URLs);</item>
/// <item>http:// only on this computer (localhost / 127.0.0.1 / ::1), for local mirrors and testing;</item>
/// <item>local files only for a local index, and only inside that index's folder.</item>
/// </list>
/// </summary>
public sealed class CommunitySource
{
    private CommunitySource(string location, Uri index) { Location = location; IndexUri = index; }

    /// <summary>As configured by the user.</summary>
    public string Location { get; }
    public Uri IndexUri { get; }
    public bool IsLocal => IndexUri.IsFile;
    public string DisplayName => IsLocal ? IndexUri.LocalPath : IndexUri.Host + IndexUri.AbsolutePath;
    /// <summary>Stable key for caches and install records.</summary>
    public string Key => CommunityIndex.Sha256Hex(Encoding.UTF8.GetBytes(IndexUri.AbsoluteUri))[..16];
    private string LocalRoot => Path.GetDirectoryName(IndexUri.LocalPath)!;

    /// <summary>Parses an https:// or loopback http:// index URL, or a local index file or folder (folder: its index.json).</summary>
    public static CommunitySource Parse(string location)
    {
        location = location.Trim();
        if (location.Length == 0) throw new CommunityException("Enter an index address or folder.");
        if (Uri.TryCreate(location, UriKind.Absolute, out var uri) && !uri.IsFile)
        {
            if (!IsAllowedRemote(uri)) throw new CommunityException("Use an https:// address (http:// is only allowed for this computer), or a local folder.");
            return new CommunitySource(location, uri);
        }
        string path = uri?.IsFile == true ? uri.LocalPath : location;
        if (!Path.IsPathRooted(path)) throw new CommunityException("Use an https:// address or a full local path.");
        path = Path.GetFullPath(path);
        if (Directory.Exists(path)) path = Path.Combine(path, "index.json");
        return new CommunitySource(location, new Uri(path));
    }

    /// <summary>The remote-download policy: https, or http only on this computer; never credentials in the URL.</summary>
    public static bool IsAllowedRemote(Uri uri) =>
        uri.IsAbsoluteUri && uri.UserInfo.Length == 0 &&
        (uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback));

    /// <summary>Resolves a URL from the index (relative to the index) and checks it against the policy.</summary>
    public Uri Resolve(string reference)
    {
        if (!Uri.TryCreate(IndexUri, reference, out var uri)) throw new CommunityException($"Invalid URL '{reference}'.");
        if (uri.IsFile)
        {
            if (!IsLocal) throw new CommunityException($"'{reference}' points to a local file; online indexes may only use web addresses.");
            string full = Path.GetFullPath(uri.LocalPath);
            if (!full.StartsWith(LocalRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                throw new CommunityException($"'{reference}' is outside the index folder.");
            return new Uri(full);
        }
        if (!IsAllowedRemote(uri)) throw new CommunityException($"'{reference}' is not allowed (https only; http only on this computer).");
        return uri;
    }

    public override string ToString() => Location;
}
