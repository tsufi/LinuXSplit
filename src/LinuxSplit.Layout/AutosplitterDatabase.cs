using System.Security.Cryptography;
using System.Text.Json;
using LinuxSplit.Layout;

namespace LinuxSplit.Configuration;

/// <summary>One entry of LiveSplit's autosplitter database (LiveSplit.AutoSplitters.xml).</summary>
public sealed record AutosplitterEntry(IReadOnlyList<string> Games, IReadOnlyList<string> Urls, string Type, string? ScriptType, string Description, string? Website)
{
    /// <summary>An ASL script entry (its files include an .asl).</summary>
    public bool IsAsl => Type == "Script" && ScriptType is null or "" or "ASL" &&
                         Urls.Any(u => u.EndsWith(".asl", StringComparison.OrdinalIgnoreCase));

    /// <summary>A LiveSplit auto-splitting runtime (WebAssembly) entry: a .wasm module.</summary>
    public bool IsWasm => Type == "Script" && ScriptType == "AutoSplittingRuntime" &&
                          Urls.Any(u => u.EndsWith(".wasm", StringComparison.OrdinalIgnoreCase));

    /// <summary>Installable here: ASL scripts and WebAssembly modules (never component DLLs).</summary>
    public bool IsInstallable => IsAsl || IsWasm;

    public string Support => IsAsl ? "ASL script"
        : IsWasm ? "WebAssembly autosplitter"
        : ScriptType == "AutoSplittingRuntime" ? "WebAssembly autosplitter without a .wasm file (not installable)"
        : Type == "Component" ? "LiveSplit component DLL (not supported: LinuXSplit never loads DLLs)"
        : "unsupported entry";

    /// <summary>Where the files come from, e.g. "raw.githubusercontent.com/Nikoheartttv".</summary>
    public string Source => Urls.Count > 0 && Uri.TryCreate(Urls[0], UriKind.Absolute, out var u)
        ? u.Host + (u.Segments.Length > 1 ? "/" + u.Segments[1].TrimEnd('/') : "") : "unknown";

    /// <summary>Stable id derived from the URLs.</summary>
    public string Id => Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(string.Join("\n", Urls))))[..16].ToLowerInvariant();
}

public static class AutosplitterDatabase
{
    public const string OfficialUrl = "https://raw.githubusercontent.com/LiveSplit/LiveSplit.AutoSplitters/master/LiveSplit.AutoSplitters.xml";

    public static IReadOnlyList<AutosplitterEntry> Parse(string path)
    {
        var root = LssFile.ReadXml(path).Root;
        if (root?.Name.LocalName != "AutoSplitters") throw new LayoutFormatException("Not a LiveSplit autosplitter database.");
        return [.. root.Elements("AutoSplitter").Select(e => new AutosplitterEntry(
            [.. e.Element("Games")?.Elements("Game").Select(g => g.Value.Trim()).Where(g => g.Length > 0) ?? []],
            [.. e.Element("URLs")?.Elements("URL").Select(u => u.Value.Trim()).Where(u => u.Length > 0) ?? []],
            (string?)e.Element("Type") ?? "", (string?)e.Element("ScriptType"),
            ((string?)e.Element("Description") ?? "").Trim(), (string?)e.Element("Website")))];
    }

    /// <summary>Case- and punctuation-insensitive search over game names; exact matches first, then prefixes.</summary>
    public static IReadOnlyList<AutosplitterEntry> Search(IEnumerable<AutosplitterEntry> entries, string query)
    {
        static string N(string s) => new(s.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
        string q = N(query);
        if (q.Length == 0) return [];
        return [.. entries.Select(e => (e, Rank: e.Games.Select(N).Min(g => g == q ? 0 : g.StartsWith(q) ? 1 : g.Contains(q) ? 2 : 9)))
            .Where(x => x.Rank < 9).OrderBy(x => x.Rank).ThenBy(x => x.e.Games.FirstOrDefault()).Select(x => x.e)];
    }
}

public sealed class InstalledVersion
{
    public string Folder { get; set; } = "";
    public DateTime InstalledUtc { get; set; }
    public Dictionary<string, string> Sha256 { get; set; } = [];
}

/// <summary>An autosplitter installed from the database (manifest.json in its folder).</summary>
public sealed class InstalledAutosplitter
{
    public string Id { get; set; } = "";
    public List<string> Games { get; set; } = [];
    public List<string> Urls { get; set; } = [];
    public string Description { get; set; } = "";
    public string Source { get; set; } = "";
    public string? Website { get; set; }
    public List<InstalledVersion> Versions { get; set; } = [];
    public string Current { get; set; } = "";
    /// <summary>SHA-256 of the script content the user explicitly approved (empty = unverified).</summary>
    public string ApprovedScriptSha256 { get; set; } = "";

    public InstalledVersion? CurrentVersion => Versions.FirstOrDefault(v => v.Folder == Current);
    /// <summary>The file that runs: the .asl script or the .wasm module.</summary>
    public string? ScriptFile => CurrentVersion?.Sha256.Keys.FirstOrDefault(f => f.EndsWith(".asl", StringComparison.OrdinalIgnoreCase))
                                 ?? CurrentVersion?.Sha256.Keys.FirstOrDefault(f => f.EndsWith(".wasm", StringComparison.OrdinalIgnoreCase));
    public bool Approved => ScriptFile is { } f && CurrentVersion!.Sha256[f] == ApprovedScriptSha256;
}

/// <summary>
/// Managed storage for database autosplitters: <c>$XDG_DATA_HOME/linuxsplit/autosplitters/&lt;id&gt;/&lt;version&gt;/Components/</c>
/// (LiveSplit's own layout, so dependencies such as settings XML and helper files resolve automatically), plus the
/// database cache in <c>$XDG_CACHE_HOME/linuxsplit</c> for offline browsing.
/// <list type="bullet">
/// <item>Downloads are HTTPS only, size-limited, and use validated file names.</item>
/// <item>An install is downloaded into a temporary folder and moved into place only when complete, so a failure
/// leaves nothing behind.</item>
/// <item>Updates keep the previous versions (3) for rollback.</item>
/// <item>A downloaded script is <b>unverified</b> until the user approves its exact content; an update with changed
/// script code needs a new approval.</item>
/// <item>Nothing here runs a script.</item>
/// </list>
/// </summary>
public sealed class AutosplitterStore
{
    public const long MaxFileBytes = 8 << 20;
    public const long MaxDatabaseBytes = 32 << 20;
    public const int KeepVersions = 3;
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };

    public AutosplitterStore(string dataRoot, string cacheRoot, Func<Uri, long, byte[]>? download = null)
    {
        Root = dataRoot;
        CacheRoot = cacheRoot;
        Download = download ?? DefaultDownload;
        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(CacheRoot);
    }

    public static AutosplitterStore CreateDefault()
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string data = Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } d ? d : Path.Combine(home, ".local", "share");
        string cache = Environment.GetEnvironmentVariable("XDG_CACHE_HOME") is { Length: > 0 } c ? c : Path.Combine(home, ".cache");
        return new AutosplitterStore(Path.Combine(data, "linuxsplit", "autosplitters"), Path.Combine(cache, "linuxsplit"));
    }

    public string Root { get; }
    public string CacheRoot { get; }
    public Func<Uri, long, byte[]> Download { get; }
    public string DatabaseCachePath => Path.Combine(CacheRoot, "LiveSplit.AutoSplitters.xml");

    private static byte[] DefaultDownload(Uri uri, long maxBytes)
    {
        using var response = Http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead).GetAwaiter().GetResult();
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > maxBytes) throw new IOException($"{uri} is larger than {maxBytes} bytes.");
        using var stream = response.Content.ReadAsStream();
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int n;
        while ((n = stream.Read(chunk)) > 0)
        {
            buffer.Write(chunk, 0, n);
            if (buffer.Length > maxBytes) throw new IOException($"{uri} is larger than {maxBytes} bytes.");
        }
        return buffer.ToArray();
    }

    private static Uri CheckedUri(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            throw new LayoutFormatException($"Refusing '{url}': only https downloads are allowed.");
        return uri;
    }

    /// <summary>The database, refreshed from the network if asked; falls back to the cache when offline.</summary>
    public (IReadOnlyList<AutosplitterEntry> Entries, bool FromCache, DateTime? CachedUtc, string? Error) LoadDatabase(bool refresh)
    {
        string? error = null;
        if (refresh || !File.Exists(DatabaseCachePath))
        {
            try
            {
                byte[] data = Download(CheckedUri(AutosplitterDatabase.OfficialUrl), MaxDatabaseBytes);
                string temp = DatabaseCachePath + ".tmp-" + Guid.NewGuid().ToString("N");
                File.WriteAllBytes(temp, data);
                try { AutosplitterDatabase.Parse(temp); } // only a valid database replaces the cache
                catch { File.Delete(temp); throw; }
                File.Move(temp, DatabaseCachePath, overwrite: true);
                return (AutosplitterDatabase.Parse(DatabaseCachePath), false, File.GetLastWriteTimeUtc(DatabaseCachePath), null);
            }
            catch (Exception ex) when (ex is IOException or HttpRequestException or TaskCanceledException or LayoutFormatException or UnauthorizedAccessException)
            {
                error = $"Could not download the autosplitter database ({ex.Message}).";
            }
        }
        if (!File.Exists(DatabaseCachePath)) return ([], true, null, error ?? "No cached database.");
        return (AutosplitterDatabase.Parse(DatabaseCachePath), true, File.GetLastWriteTimeUtc(DatabaseCachePath), error);
    }

    /// <summary>File names from URLs: the last path segment, decoded; letters, digits, space and ._()+- only.</summary>
    public static string SafeFileName(string url)
    {
        string name = Uri.UnescapeDataString(CheckedUri(url).Segments[^1]);
        if (name.Length is 0 or > 100 || name.StartsWith('.') || name.Contains("..") ||
            !name.All(c => char.IsLetterOrDigit(c) || c is ' ' or '.' or '_' or '(' or ')' or '+' or '-'))
            throw new LayoutFormatException($"Refusing unsafe file name '{name}' from {url}.");
        return name;
    }

    private string ManifestPath(string id) => Path.Combine(Root, id, "manifest.json");

    public IReadOnlyList<InstalledAutosplitter> List() =>
        [.. Directory.EnumerateDirectories(Root).Select(d => Path.Combine(d, "manifest.json")).Where(File.Exists)
            .Select(f => JsonSerializer.Deserialize<InstalledAutosplitter>(File.ReadAllText(f), LayoutJson.Options)!).Where(a => a is not null)];

    public InstalledAutosplitter? Get(string id) =>
        File.Exists(ManifestPath(id)) ? JsonSerializer.Deserialize<InstalledAutosplitter>(File.ReadAllText(ManifestPath(id)), LayoutJson.Options) : null;

    private void Save(InstalledAutosplitter a) => ConfigStore.WriteAtomic(ManifestPath(a.Id), JsonSerializer.Serialize(a, LayoutJson.Options));

    /// <summary>Full path of the current script (for the autosplitter runner), or null.</summary>
    public string? ScriptPath(InstalledAutosplitter a) =>
        a.ScriptFile is { } f ? Path.Combine(Root, a.Id, a.Current, "Components", f) : null;

    /// <summary>Downloads every file of an entry into a new version (install or update). The script stays unverified unless unchanged.</summary>
    public InstalledAutosplitter Install(AutosplitterEntry entry)
    {
        if (!entry.IsInstallable) throw new LayoutFormatException($"Cannot install: {entry.Support}.");
        var names = entry.Urls.Select(SafeFileName).ToList();
        if (names.Distinct(StringComparer.OrdinalIgnoreCase).Count() != names.Count) throw new LayoutFormatException("The entry has duplicate file names.");
        string folder = $"{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}-{Guid.NewGuid().ToString("N")[..6]}"; // unique even for rapid updates
        string dir = Path.Combine(Root, entry.Id);
        string temp = Path.Combine(dir, ".download-" + Guid.NewGuid().ToString("N"));
        var hashes = new Dictionary<string, string>();
        try
        {
            Directory.CreateDirectory(Path.Combine(temp, "Components"));
            for (int i = 0; i < entry.Urls.Count; i++)
            {
                byte[] data = Download(CheckedUri(entry.Urls[i]), MaxFileBytes);
                if (data.LongLength > MaxFileBytes) throw new IOException($"{names[i]} is larger than {MaxFileBytes} bytes.");
                File.WriteAllBytes(Path.Combine(temp, "Components", names[i]), data);
                hashes[names[i]] = Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
            }
            Directory.Move(temp, Path.Combine(dir, folder));
        }
        catch
        {
            if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true);
            if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
            throw;
        }
        var installed = Get(entry.Id) ?? new InstalledAutosplitter { Id = entry.Id };
        installed.Games = [.. entry.Games];
        installed.Urls = [.. entry.Urls];
        installed.Description = entry.Description;
        installed.Source = entry.Source;
        installed.Website = entry.Website;
        installed.Versions.Insert(0, new InstalledVersion { Folder = folder, InstalledUtc = DateTime.UtcNow, Sha256 = hashes });
        installed.Current = folder;
        foreach (var old in installed.Versions.Skip(KeepVersions).ToList())
        {
            string path = Path.Combine(dir, old.Folder);
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
            installed.Versions.Remove(old);
        }
        Save(installed);
        return installed;
    }

    /// <summary>Switches back to the previous version (if any).</summary>
    public InstalledAutosplitter Rollback(string id)
    {
        var a = Get(id) ?? throw new LayoutFormatException("Not installed.");
        int i = a.Versions.FindIndex(v => v.Folder == a.Current);
        if (i < 0 || i + 1 >= a.Versions.Count) throw new LayoutFormatException("There is no older version to roll back to.");
        a.Current = a.Versions[i + 1].Folder;
        Save(a);
        return a;
    }

    /// <summary>Records the user's explicit approval of the current script content.</summary>
    public InstalledAutosplitter Approve(string id)
    {
        var a = Get(id) ?? throw new LayoutFormatException("Not installed.");
        a.ApprovedScriptSha256 = a.ScriptFile is { } f ? a.CurrentVersion!.Sha256[f] : "";
        Save(a);
        return a;
    }

    public void Remove(string id)
    {
        string dir = Path.Combine(Root, id);
        if (Directory.Exists(dir) && Get(id) is not null) Directory.Delete(dir, recursive: true);
    }
}
