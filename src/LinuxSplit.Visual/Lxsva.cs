using System.Text;
using System.Text.Json;

namespace LinuxSplit.Visual;

/// <summary>Metadata the user confirms when exporting.</summary>
public sealed record PackageInfo(string Name, string Author, string Version, string Description, string License);

/// <summary>What an export will contain (shown to the user before writing).</summary>
public sealed record ExportPreview(IReadOnlyList<string> Files, IReadOnlyList<string> Excluded, IReadOnlyList<ValidationIssue> Issues, long Bytes)
{
    public bool CanExport => !Issues.Any(i => i.IsError);
}

public enum PackageRelation { New, SameVersion, NewerThanInstalled, OlderThanInstalled }

/// <summary>A validated package, ready to install. Holds the checked file contents in memory.</summary>
public sealed class PackagePreview
{
    internal Dictionary<string, byte[]> Files { get; init; } = [];
    public required ProfileManifest Manifest { get; init; }
    public required int Rules { get; init; }
    public required int Images { get; init; }
    public required long Bytes { get; init; }
    public string Readme { get; init; } = "";
    public IReadOnlyList<ValidationIssue> Warnings { get; init; } = [];
    /// <summary>Installed autosplitters from the same package (same package ID).</summary>
    public IReadOnlyList<ProfileSummary> Installed { get; init; } = [];
    public PackageRelation Relation { get; init; }
    /// <summary>Installed autosplitters for the same game and category from other packages or made locally (possible duplicates).</summary>
    public IReadOnlyList<ProfileSummary> SimilarLocal { get; init; } = [];

    public string Describe()
    {
        var m = Manifest;
        var sb = new StringBuilder();
        sb.AppendLine($"{m.Name} {m.Version}" + (m.Author.Length > 0 ? $" by {m.Author}" : "") + (m.Attribution.Length > 0 && m.Attribution != m.Author ? $" (based on work by {m.Attribution})" : ""));
        sb.AppendLine($"Game: {(m.Game.Length > 0 ? m.Game : "—")}{(m.Category.Length > 0 ? " · " + m.Category : "")}{(m.Platform.Length > 0 ? " · " + m.Platform : "")} · setup: {m.Setup switch { SetupKind.Pc => "PC", SetupKind.Console => "console (capture card)", SetupKind.Emulator => "emulator", _ => "other" }}");
        sb.AppendLine($"Licence: {(m.License.Length > 0 ? m.License : "not stated")}");
        sb.AppendLine($"Made for {m.Capture.BaseWidth}×{m.Capture.BaseHeight} ({m.Capture.AspectRatio}), preferred source: {m.Capture.PreferredSource}" +
                      (m.CompatiblePlatforms.Count > 0 ? $"; tested on {string.Join(", ", m.CompatiblePlatforms)}" : ""));
        sb.AppendLine($"{Rules} rule(s), {Images} image(s), {Bytes / 1024.0:0} KiB");
        sb.Append(Relation switch
        {
            PackageRelation.SameVersion => "This version is already installed.",
            PackageRelation.NewerThanInstalled => $"Newer than the installed version {Installed[0].Version}.",
            PackageRelation.OlderThanInstalled => $"Older than the installed version {Installed[0].Version}.",
            _ => "Not installed yet.",
        });
        return sb.ToString();
    }
}

/// <summary>
/// <c>.lxsva</c> packages (ROADMAP Phase 11): a ZIP with manifest.json, rules.json, settings.json, README.md and
/// references/*.png — one complete, declarative visual autosplitter. Machine-specific data (calibration, capture
/// device, consent, rule overrides) and unused images are never exported. Imports are untrusted: every file is
/// checked before anything is written, installation is transactional, and nothing is activated.
/// </summary>
public static class Lxsva
{
    public const string Extension = ".lxsva";
    public static readonly ZipLimits Limits = new(MaxArchiveBytes: 64L * 1024 * 1024, MaxEntries: 1000, MaxTotalBytes: 256L * 1024 * 1024, MaxEntryBytes: VisualProfileStore.MaxReferenceBytes, MaxRatio: 200);

    /// <summary>Only these names may appear in a package; anything else (scripts, binaries, local settings) is rejected.</summary>
    public static bool AllowedName(string name) =>
        name is VisualFormat.ManifestFile or VisualFormat.RulesFile or VisualFormat.SettingsFile or "README.md" ||
        (name.StartsWith(VisualFormat.ReferencesDir + "/", StringComparison.Ordinal) && ProfileValidator.AssetFileName(name[(VisualFormat.ReferencesDir.Length + 1)..]));

    // ---------------- Export ----------------

    /// <summary>The images rules use (reference alternatives and masks).</summary>
    private static HashSet<string> UsedAssets(VisualProfile p) =>
        p.Rules.Rules.SelectMany(r => r.Condition.Walk()).SelectMany(c => c.Assets.Append(c.Mask)).OfType<string>().ToHashSet();

    public static ExportPreview PreviewExport(VisualProfileStore store, VisualProfile p)
    {
        var issues = ProfileValidator.Validate(p).ToList();
        issues.AddRange(store.MissingAssets(p).Select(m => new ValidationIssue(true, "Missing image: " + m)));
        if (p.Rules.Rules.Count == 0) issues.Add(new(true, "The autosplitter has no rules."));
        var used = UsedAssets(p);
        var files = new List<string> { VisualFormat.ManifestFile, VisualFormat.RulesFile, VisualFormat.SettingsFile, "README.md" };
        long bytes = 0;
        foreach (var a in p.Manifest.Assets.Where(a => used.Contains(a.Id)))
        {
            files.Add($"{VisualFormat.ReferencesDir}/{a.File} ({a.Name}, {a.Width}×{a.Height})");
            try { bytes += new FileInfo(store.AssetPath(p, a)).Length; } catch (Exception ex) when (ex is IOException or InvalidDataException) { }
        }
        var excluded = new List<string>
        {
            "Calibration, capture source and capture permission (this computer only)",
            "Your rule on/off overrides and saved calibrations",
        };
        int unused = p.Manifest.Assets.Count(a => !used.Contains(a.Id));
        if (unused > 0) excluded.Add($"{unused} image(s) no rule uses");
        excluded.Add("Backups, undo history and file paths");
        return new(files, excluded, issues, bytes);
    }

    /// <summary>
    /// Writes a package. Sets a stable package ID on the profile the first time (later exports keep it, so other
    /// users can update), records the version and author, and keeps earlier attribution.
    /// </summary>
    public static void Export(VisualProfileStore store, VisualProfile p, string destination, PackageInfo info)
    {
        var preview = PreviewExport(store, p);
        if (!preview.CanExport) throw new PackageException("The autosplitter cannot be exported:\n" + string.Join("\n", preview.Issues.Where(i => i.IsError).Take(10).Select(i => i.Message)));
        if (string.IsNullOrWhiteSpace(info.Name)) throw new PackageException("The package needs a name.");
        store.Checkpoint(p);
        var m = p.Manifest;
        m.PackageId ??= Storage.NewId("pkg");
        m.Name = info.Name.Trim();
        m.Author = info.Author.Trim();
        m.Version = info.Version.Trim().Length > 0 ? info.Version.Trim() : "1.0.0";
        m.Description = info.Description;
        m.License = info.License.Trim();
        m.PackageVersion = m.Version;
        store.Save(p);

        var used = UsedAssets(p);
        var manifest = JsonSerializer.Deserialize<ProfileManifest>(JsonSerializer.Serialize(m, VisualFormat.Json), VisualFormat.Json)!;
        manifest.Assets = manifest.Assets.Where(a => used.Contains(a.Id)).ToList();
        foreach (var a in manifest.Assets) { a.Source = "package"; }
        var files = new Dictionary<string, byte[]>
        {
            [VisualFormat.ManifestFile] = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(manifest, VisualFormat.Json)),
            [VisualFormat.RulesFile] = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(p.Rules, VisualFormat.Json)),
            [VisualFormat.SettingsFile] = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(p.Settings, VisualFormat.Json)),
            ["README.md"] = Encoding.UTF8.GetBytes(Readme(manifest, p)),
        };
        foreach (var a in manifest.Assets)
        {
            var bytes = File.ReadAllBytes(store.AssetPath(p, p.Asset(a.Id)!));
            if (Storage.Sha256(bytes) != a.Sha256) throw new PackageException($"Image '{a.Name}' changed on disk; check the image library.");
            files[$"{VisualFormat.ReferencesDir}/{a.File}"] = bytes;
        }
        SafeZip.Write(destination, files);
    }

    private static string Readme(ProfileManifest m, VisualProfile p)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# {m.Name}").AppendLine();
        sb.AppendLine($"Visual autosplitter for LinuXSplit (package format {VisualFormat.Format} v{VisualFormat.Version}).").AppendLine();
        sb.AppendLine($"- Game: {m.Game}{(m.Category.Length > 0 ? " — " + m.Category : "")}{(m.Platform.Length > 0 ? $" ({m.Platform})" : "")}");
        sb.AppendLine($"- Version: {m.Version}");
        if (m.Author.Length > 0) sb.AppendLine($"- Author: {m.Author}");
        if (m.Attribution.Length > 0) sb.AppendLine($"- Based on work by: {m.Attribution}");
        sb.AppendLine($"- Licence: {(m.License.Length > 0 ? m.License : "not stated")}");
        sb.AppendLine($"- Setup: {m.Setup}{(m.SetupNotes.Length > 0 ? " — " + m.SetupNotes : "")}");
        sb.AppendLine($"- Made for: {m.Capture.BaseWidth}×{m.Capture.BaseHeight} ({m.Capture.AspectRatio})").AppendLine();
        if (m.Description.Length > 0) sb.AppendLine(m.Description).AppendLine();
        sb.AppendLine("## Rules").AppendLine();
        foreach (var r in p.Rules.Rules) sb.AppendLine($"- {r.Name}: {r.Action}");
        sb.AppendLine().AppendLine("## Setup").AppendLine();
        sb.AppendLine("Open the file with LinuXSplit (Visual Autosplitters → Import), choose a capture source in the builder, calibrate if needed, then select \"Use for this game\".");
        return sb.ToString();
    }

    // ---------------- Import ----------------

    /// <summary>Reads and fully validates a package (nothing is written). Throws <see cref="PackageException"/> with a clear reason.</summary>
    public static PackagePreview Read(string path, VisualProfileStore store)
    {
        if (!path.EndsWith(Extension, StringComparison.OrdinalIgnoreCase)) throw new PackageException($"Not a {Extension} file.");
        var files = SafeZip.Read(path, Limits, AllowedName);
        if (!files.TryGetValue(VisualFormat.ManifestFile, out var manifestBytes)) throw new PackageException("manifest.json is missing: this is not a visual autosplitter package.");
        ProfileManifest manifest;
        RuleSet rules;
        try
        {
            manifest = JsonSerializer.Deserialize<ProfileManifest>(manifestBytes, VisualFormat.Json) ?? throw new PackageException("manifest.json is empty.");
            rules = files.TryGetValue(VisualFormat.RulesFile, out var r) ? JsonSerializer.Deserialize<RuleSet>(r, VisualFormat.Json) ?? new() : new();
            if (files.TryGetValue(VisualFormat.SettingsFile, out var st)) _ = JsonSerializer.Deserialize<ProfileSettings>(st, VisualFormat.Json);
        }
        catch (JsonException ex) { throw new PackageException("The package contains invalid data: " + ex.Message); }
        if (manifest.Format != VisualFormat.Format) throw new PackageException($"Unknown package format '{manifest.Format}'.");
        if (manifest.FormatVersion > VisualFormat.Version) throw new PackageException($"The package needs a newer LinuXSplit (format version {manifest.FormatVersion}; this version reads up to {VisualFormat.Version}).");
        if (manifest.FormatVersion < 1) throw new PackageException("Invalid format version.");
        if (manifest.PackageId is not { } pkg || !Storage.IsValidId(pkg)) throw new PackageException("The package has no valid package ID.");
        var listed = manifest.Assets.Select(a => $"{VisualFormat.ReferencesDir}/{a.File}").ToHashSet();
        if (files.Keys.FirstOrDefault(k => k.StartsWith(VisualFormat.ReferencesDir + "/", StringComparison.Ordinal) && !listed.Contains(k)) is { } stray)
            throw new PackageException($"'{stray}' is not listed in the manifest.");
        foreach (var a in manifest.Assets)
        {
            if (!files.TryGetValue($"{VisualFormat.ReferencesDir}/{a.File}", out var png)) throw new PackageException($"Image '{a.Name}' is missing from the package.");
            try { VisualProfileStore.CheckPng(png, a.Name); }
            catch (ImageFormatException ex) { throw new PackageException($"Image '{a.Name}' is invalid: {ex.Message}"); }
            catch (Exception ex) when (ex is InvalidDataException or IOException) { throw new PackageException($"Image '{a.Name}' is damaged."); }
            if (Storage.Sha256(png) != a.Sha256) throw new PackageException($"Image '{a.Name}' does not match its checksum.");
        }
        var probe = new VisualProfile { Manifest = manifest, Rules = rules };
        var issues = ProfileValidator.Validate(probe);
        if (issues.FirstOrDefault(i => i.IsError) is { } error) throw new PackageException("Invalid autosplitter: " + error.Message);

        var all = store.List();
        var installed = new List<ProfileSummary>();
        foreach (var s in all.Where(s => s.Error is null))
            try { if (store.Load(s.Id).Manifest.PackageId == pkg) installed.Add(s); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException) { }
        var relation = installed.Count == 0 ? PackageRelation.New : CompareVersions(manifest.Version, installed[0].Version) switch
        {
            0 => PackageRelation.SameVersion,
            > 0 => PackageRelation.NewerThanInstalled,
            _ => PackageRelation.OlderThanInstalled,
        };
        var similar = all.Where(s => s.Error is null && installed.All(i => i.Id != s.Id) &&
                                     LinuxSplit.Configuration.AutosplitterModeResolver.SameGame(s.Game, manifest.Game) &&
                                     LinuxSplit.Configuration.AutosplitterModeResolver.Normalize(s.Category) == LinuxSplit.Configuration.AutosplitterModeResolver.Normalize(manifest.Category)).ToList();
        return new PackagePreview
        {
            Files = files, Manifest = manifest, Rules = rules.Rules.Count, Images = manifest.Assets.Count, Bytes = new FileInfo(path).Length,
            Readme = files.TryGetValue("README.md", out var readme) ? Encoding.UTF8.GetString(readme) : "",
            Warnings = issues.Where(i => !i.IsError).ToList(), Installed = installed, Relation = relation, SimilarLocal = similar,
        };
    }

    /// <summary>Numeric dotted comparison ("1.10.0" &gt; "1.9"); non-numeric parts compare as text.</summary>
    public static int CompareVersions(string a, string b)
    {
        var pa = a.Split('.', '-', '+');
        var pb = b.Split('.', '-', '+');
        for (int i = 0; i < Math.Max(pa.Length, pb.Length); i++)
        {
            string x = i < pa.Length ? pa[i] : "0", y = i < pb.Length ? pb[i] : "0";
            int c = int.TryParse(x, out int nx) && int.TryParse(y, out int ny) ? nx.CompareTo(ny) : string.CompareOrdinal(x, y);
            if (c != 0) return Math.Sign(c);
        }
        return 0;
    }

    /// <summary>
    /// Installs a validated package. <paramref name="updateId"/> null: a new, separate autosplitter. Otherwise that
    /// installed autosplitter (which must come from the same package) is backed up and replaced in one step, keeping
    /// this computer's calibration, capture source and rule overrides. Imported autosplitters are never activated:
    /// capture permission is not carried over to a new copy.
    /// </summary>
    public static VisualProfile Install(VisualProfileStore store, PackagePreview preview, string? updateId = null)
    {
        string id;
        if (updateId is not null)
        {
            if (!store.Exists(updateId)) throw new PackageException("The autosplitter to update no longer exists.");
            if (store.Load(updateId).Manifest.PackageId != preview.Manifest.PackageId)
                throw new PackageException("That autosplitter comes from a different package; it is not replaced. Install the package as a new copy instead.");
            id = updateId;
        }
        else id = Storage.NewId("va");
        string staged = store.WriteStaged(id, preview.Files, m =>
        {
            m.Id = id;
            m.PackageVersion = m.Version;
            var now = DateTime.UtcNow;
            m.Modified = now;
            if (updateId is null) m.Created = now;
        });
        try
        {
            if (updateId is not null)
            {
                store.Backup(updateId, "before package update");
                store.KeepLocal(updateId, staged);
            }
            store.SwapIn(staged, id);
        }
        catch
        {
            if (Directory.Exists(staged)) Directory.Delete(staged, true);
            throw;
        }
        return store.Load(id);
    }
}
