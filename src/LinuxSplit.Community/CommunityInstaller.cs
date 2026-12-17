using System.Text.Json;
using System.Text.Json.Nodes;
using LinuxSplit.Configuration;
using LinuxSplit.Layout;
using LinuxSplit.Visual;
using LinuxSplit.Web;

namespace LinuxSplit.Community;

/// <summary>How an index entry relates to this installation.</summary>
public enum EntryState { Available, Installed, UpdateAvailable, InstalledNewer, Incompatible }

/// <summary>Something installed from a community index (stored in <c>community-installed.json</c>).</summary>
public sealed class InstallRecord
{
    public string SourceKey { get; set; } = "";
    public string Source { get; set; } = "";
    public string EntryId { get; set; } = "";
    public string Type { get; set; } = "";
    public string Name { get; set; } = "";
    public string Version { get; set; } = "";
    /// <summary>Profile ID, theme ID or layout name.</summary>
    public string LocalId { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public DateTime InstalledUtc { get; set; }
    /// <summary>Versions replaced by updates, newest last (for rollback).</summary>
    public List<string> PreviousVersions { get; set; } = [];
}

/// <summary>
/// A downloaded, verified and fully validated package, ready to install after the user's approval. Holds the
/// temporary download, which <see cref="Dispose"/> deletes.
/// </summary>
public sealed class InstallPlan : IDisposable
{
    public required CommunitySource Source { get; init; }
    public required CommunityEntry Entry { get; init; }
    public required string File { get; init; }
    /// <summary>What will be installed, for the approval dialog.</summary>
    public required string Summary { get; init; }
    public IReadOnlyList<string> Warnings { get; init; } = [];
    /// <summary>What an update replaces (null for a new item); a backup is made first.</summary>
    public string? Replaces { get; init; }
    public string? ReplacesLocalId { get; init; }
    public PackagePreview? Lxsva { get; init; }
    public ThemeInfo? Theme { get; init; }
    public LayoutDocument? Layout { get; init; }

    public void Dispose()
    {
        try { if (System.IO.File.Exists(File)) System.IO.File.Delete(File); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}

/// <summary>
/// Installs community content through the existing validators and stores, never around them:
/// <list type="bullet">
/// <item><c>.lxsva</c>: <see cref="Lxsva.Read"/> / <see cref="Lxsva.Install"/> (backup, keeps local calibration, never activates);</item>
/// <item>web themes: <see cref="ThemeStore"/> (validation, backup; served only in the sandbox);</item>
/// <item>layouts: <see cref="LayoutDocument.FromJson"/> and <see cref="ConfigStore.SaveLayout"/> (backup); the user's own
///   layouts are never overwritten by a community layout with the same name.</item>
/// </list>
/// Installing never runs downloaded code, starts capture or changes which autosplitter, layout or theme is in use.
/// </summary>
public sealed class CommunityInstaller(VisualProfileStore visual, ThemeStore themes, ConfigStore config, string recordsPath)
{
    private readonly object _lock = new();

    public VisualProfileStore Visual { get; } = visual;
    public ThemeStore Themes { get; } = themes;
    public ConfigStore Config { get; } = config;

    public IReadOnlyList<InstallRecord> Records()
    {
        lock (_lock)
        {
            if (!File.Exists(recordsPath)) return [];
            try { return JsonSerializer.Deserialize<List<InstallRecord>>(File.ReadAllText(recordsPath)) ?? []; }
            catch (JsonException) { return []; }
        }
    }

    private void SaveRecords(List<InstallRecord> records)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(recordsPath)!);
        string temp = recordsPath + ".tmp-" + Guid.NewGuid().ToString("N");
        File.WriteAllText(temp, JsonSerializer.Serialize(records, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temp, recordsPath, overwrite: true);
    }

    /// <summary>Whether the installed item a record refers to still exists (deleted items count as not installed).</summary>
    public bool LocalExists(InstallRecord r) => CommunityCompatibility.TypeOf(r.Type) switch
    {
        ContentType.VisualAutosplitter => Visual.Exists(r.LocalId),
        ContentType.WebTheme => Themes.Get(r.LocalId) is not null,
        ContentType.Layout => ConfigStore.IsValidName(r.LocalId) && File.Exists(Config.LayoutPath(r.LocalId)),
        _ => false,
    };

    public InstallRecord? RecordFor(CommunitySource source, CommunityEntry entry) =>
        Records().FirstOrDefault(r => r.SourceKey == source.Key && r.EntryId == entry.Id && LocalExists(r));

    public (EntryState State, InstallRecord? Record) StateOf(CommunitySource source, CommunityEntry entry)
    {
        var record = RecordFor(source, entry);
        if (record is null) return (entry.IncompatibleReason is null ? EntryState.Available : EntryState.Incompatible, null);
        int c = Lxsva.CompareVersions(entry.Version, record.Version);
        return (c == 0 ? EntryState.Installed
            : c < 0 ? EntryState.InstalledNewer
            : entry.IncompatibleReason is null ? EntryState.UpdateAvailable : EntryState.Installed, record);
    }

    /// <summary>
    /// Validates a downloaded package with the validator of its type and describes the installation. Throws
    /// <see cref="CommunityException"/> (the download is deleted) when the package is invalid or of the wrong type.
    /// </summary>
    public InstallPlan Inspect(CommunitySource source, CommunityEntry entry, string file)
    {
        try
        {
            var record = RecordFor(source, entry);
            var warnings = new List<string>();
            switch (entry.Type)
            {
                case ContentType.VisualAutosplitter:
                {
                    PackagePreview p;
                    try { p = Lxsva.Read(file, Visual); }
                    catch (PackageException ex) { throw new CommunityException("The visual autosplitter package is invalid: " + ex.Message); }
                    if (p.Manifest.Version != entry.Version) warnings.Add($"The package says version {p.Manifest.Version}; the index says {entry.Version}.");
                    var target = record is not null && p.Installed.Any(i => i.Id == record.LocalId) ? p.Installed.First(i => i.Id == record.LocalId)
                        : p.Installed.FirstOrDefault();
                    return new InstallPlan
                    {
                        Source = source, Entry = entry, File = file, Lxsva = p, Summary = p.Describe(), Warnings = warnings,
                        Replaces = target is null ? null : $"visual autosplitter '{target.Name}' ({target.Version})", ReplacesLocalId = target?.Id,
                    };
                }
                case ContentType.WebTheme:
                {
                    ThemeInfo t;
                    try { t = Themes.Inspect(file); }
                    catch (ThemePackageException ex) { throw new CommunityException("The web theme package is invalid: " + ex.Message); }
                    if (t.Version.Length > 0 && t.Version != entry.Version) warnings.Add($"The theme says version {t.Version}; the index says {entry.Version}.");
                    var existing = Themes.Get(t.Id);
                    if (existing is not null && record is null) warnings.Add($"A theme named '{existing.Name}' is already installed (not from this index). Installing replaces it; a backup is made first.");
                    return new InstallPlan
                    {
                        Source = source, Entry = entry, File = file, Theme = t, Warnings = warnings,
                        Summary = $"Web theme '{t.Name}' {t.Version}{(t.Author.Length > 0 ? " by " + t.Author : "")}. {t.Options.Count} option(s). Runs only in the display's browser sandbox (read-only timer data, no network).",
                        Replaces = existing is null ? null : $"web theme '{existing.Name}' ({(existing.Version.Length > 0 ? existing.Version : "no version")})", ReplacesLocalId = existing?.Id,
                    };
                }
                case ContentType.Layout:
                {
                    var (doc, stripped) = ReadLayout(file);
                    if (stripped) warnings.Add("Background images are not supported in community layouts and were removed.");
                    string name;
                    if (record is not null) name = record.LocalId;
                    else
                    {
                        string baseName = SafeLayoutName(entry.Name);
                        var existing = Config.ListLayouts().ToHashSet(StringComparer.OrdinalIgnoreCase);
                        name = baseName;
                        for (int i = 2; existing.Contains(name); i++) name = SafeLayoutName($"{baseName} ({i})");
                        if (name != baseName) warnings.Add($"You already have a layout named '{baseName}'; it is not changed. This one is installed as '{name}'.");
                    }
                    doc.Name = name;
                    return new InstallPlan
                    {
                        Source = source, Entry = entry, File = file, Layout = doc, Warnings = warnings,
                        Summary = $"Timer layout '{name}' ({doc.Components.Count} components, {doc.Width} px wide). It is not switched to automatically.",
                        Replaces = record is null ? null : $"layout '{name}' (installed from this index, version {record.Version})", ReplacesLocalId = record is null ? null : name,
                    };
                }
                default:
                    throw new CommunityException(entry.IncompatibleReason ?? "Unsupported content type.");
            }
        }
        catch
        {
            try { File.Delete(file); } catch (IOException) { }
            throw;
        }
    }

    /// <summary>Layout JSON from a package: validated; background image paths removed (absolute local paths are not portable or safe).</summary>
    private static (LayoutDocument Doc, bool Stripped) ReadLayout(string file)
    {
        JsonNode? node;
        try { node = JsonNode.Parse(File.ReadAllText(file), documentOptions: new JsonDocumentOptions { MaxDepth = 32 }); }
        catch (JsonException ex) { throw new CommunityException("The layout is not valid JSON: " + ex.Message); }
        bool stripped = false;
        void Strip(JsonNode? n)
        {
            if (n is JsonObject o)
            {
                foreach (var key in o.Select(kv => kv.Key).ToList())
                {
                    if (key.Equals("imagePath", StringComparison.OrdinalIgnoreCase) && o[key] is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0)
                    { o[key] = ""; stripped = true; }
                    else Strip(o[key]);
                }
            }
            else if (n is JsonArray a) foreach (var x in a) Strip(x);
        }
        Strip(node);
        try { return (LayoutDocument.FromJson(node?.ToJsonString() ?? "null"), stripped); }
        catch (LayoutFormatException ex) { throw new CommunityException("The layout is invalid: " + ex.Message); }
    }

    private static string SafeLayoutName(string name)
    {
        string s = new string(name.Where(c => !char.IsControl(c) && !"<>:\"/\\|?*@".Contains(c)).ToArray()).Trim().TrimStart('.').TrimEnd('.').Trim();
        if (s.Length > 64) s = s[..64].Trim();
        return ConfigStore.IsValidName(s) ? s : "Community layout";
    }

    /// <summary>
    /// Installs an approved plan. <paramref name="update"/>: replace <see cref="InstallPlan.ReplacesLocalId"/> (backed up
    /// first); otherwise a new item (for visual autosplitters, a separate copy). Returns the record.
    /// </summary>
    public InstallRecord Install(InstallPlan plan, bool update)
    {
        if (update && plan.ReplacesLocalId is null) update = false;
        string localId;
        switch (plan.Entry.Type)
        {
            case ContentType.VisualAutosplitter:
                try { localId = Lxsva.Install(Visual, plan.Lxsva!, update ? plan.ReplacesLocalId : null).Id; }
                catch (PackageException ex) { throw new CommunityException(ex.Message); }
                break;
            case ContentType.WebTheme:
                try { localId = Themes.Import(plan.File, backup: true).Id; } // a theme with the same name is always replaced (with backup)
                catch (ThemePackageException ex) { throw new CommunityException(ex.Message); }
                update = plan.ReplacesLocalId is not null;
                break;
            case ContentType.Layout:
                Config.SaveLayout(plan.Layout!, backup: true, reason: "before community update");
                localId = plan.Layout!.Name;
                break;
            default:
                throw new CommunityException("Unsupported content type.");
        }
        lock (_lock)
        {
            var records = Records().ToList();
            var old = records.FirstOrDefault(r => r.SourceKey == plan.Source.Key && r.EntryId == plan.Entry.Id);
            var previous = old is not null && update && old.LocalId == localId ? [.. old.PreviousVersions, old.Version] : new List<string>();
            if (old is not null && (update || !LocalExists(old))) records.Remove(old);
            var record = new InstallRecord
            {
                SourceKey = plan.Source.Key, Source = plan.Source.Location, EntryId = plan.Entry.Id, Type = plan.Entry.TypeName,
                Name = plan.Entry.Name, Version = plan.Entry.Version, LocalId = localId, Sha256 = plan.Entry.Download.Sha256,
                InstalledUtc = DateTime.UtcNow, PreviousVersions = previous,
            };
            records.Add(record);
            SaveRecords(records);
            return record;
        }
    }

    /// <summary>Restores the version an update replaced (from that store's backup); the current version is backed up first.</summary>
    public InstallRecord Rollback(InstallRecord record)
    {
        if (record.PreviousVersions.Count == 0) throw new CommunityException("There is no earlier version to go back to.");
        switch (CommunityCompatibility.TypeOf(record.Type))
        {
            case ContentType.VisualAutosplitter:
                var backup = Visual.ListBackups(record.LocalId).FirstOrDefault(b => b.Reason.Contains("package update", StringComparison.Ordinal))
                             ?? throw new CommunityException("The backup made before the update was not found.");
                Visual.RestoreBackup(backup);
                File.Delete(backup.Path); // that version is installed again; the next rollback goes further back
                break;
            case ContentType.WebTheme:
                try { Themes.RestoreLatestBackup(record.LocalId, "before update"); }
                catch (ThemePackageException ex) { throw new CommunityException(ex.Message); }
                break;
            case ContentType.Layout:
                var lb = Config.ListBackups(record.LocalId).FirstOrDefault(b => b.Reason.Contains("community", StringComparison.Ordinal))
                         ?? throw new CommunityException("The backup made before the update was not found.");
                Config.RestoreBackup(lb);
                File.Delete(lb.Path);
                break;
            default:
                throw new CommunityException("Unsupported content type.");
        }
        lock (_lock)
        {
            var records = Records().ToList();
            var r = records.First(x => x.SourceKey == record.SourceKey && x.EntryId == record.EntryId);
            r.Version = r.PreviousVersions[^1];
            r.PreviousVersions.RemoveAt(r.PreviousVersions.Count - 1);
            r.Sha256 = "";
            r.InstalledUtc = DateTime.UtcNow;
            SaveRecords(records);
            return r;
        }
    }
}
