using System.Text.Json;

namespace LinuxSplit.Visual;

public sealed class AssetInUseException(string message, IReadOnlyList<VisualRule> rules) : Exception(message)
{
    public IReadOnlyList<VisualRule> Rules { get; } = rules;
}

public sealed record ProfileSummary(string Id, string Name, string Game, string Category, string Platform, SetupKind Setup,
    string Author, string Version, int Rules, int Assets, DateTime Modified, string? Error = null)
{
    public bool Matches(string query) =>
        query.Length == 0 || new[] { Name, Game, Category, Platform, Author, Setup.ToString() }.Any(s => s.Contains(query, StringComparison.OrdinalIgnoreCase));
}

public sealed record ProfileBackup(string ProfileId, DateTime CreatedUtc, string Reason, string Path);

/// <summary>
/// Managed storage for visual autosplitters: one directory per autosplitter, named by its stable ID, under the user
/// data directory. Files are written to a temporary file and renamed; reference images are immutable once written
/// (replacing writes a new file), so undo/redo and interrupted operations can always be recovered. Users never move
/// files by hand.
/// </summary>
public sealed class VisualProfileStore
{
    public const int MaxBackupsPerProfile = 20;
    public const int MaxReferenceDimension = 4096;
    public const long MaxReferenceBytes = 20 * 1024 * 1024;
    private const string Staging = ".staging", Backups = ".backups", Trash = ".trash";

    private readonly Dictionary<string, (Stack<string> Undo, Stack<string> Redo)> _history = [];
    private readonly Dictionary<string, (string Sha, RgbaImage Image)> _imageCache = [];

    public VisualProfileStore(string root)
    {
        Root = Path.GetFullPath(root);
        Directory.CreateDirectory(Root);
        Recover();
    }

    public static string DefaultRoot() => Path.Combine(Storage.DataRoot(), "visual-autosplitters");

    public string Root { get; }
    public string BackupsDir => Path.Combine(Root, Backups);

    public string ProfileDir(string id) => Storage.IsValidId(id) ? Path.Combine(Root, id) : throw new ArgumentException($"Invalid autosplitter ID '{id}'.");

    public bool Exists(string id) => Storage.IsValidId(id) && File.Exists(Path.Combine(ProfileDir(id), VisualFormat.ManifestFile));

    /// <summary>
    /// Finishes or rolls back interrupted operations: removes temporary files and partial copies, restores a
    /// profile whose replacement was interrupted, and purges trash older than 7 days.
    /// </summary>
    public void Recover()
    {
        string staging = Path.Combine(Root, Staging);
        if (Directory.Exists(staging))
            foreach (var dir in Directory.GetDirectories(staging))
            {
                string name = Path.GetFileName(dir);
                int old = name.IndexOf(".old-", StringComparison.Ordinal);
                if (old > 0 && Storage.IsValidId(name[..old]) && !Directory.Exists(ProfileDir(name[..old])))
                    Directory.Move(dir, ProfileDir(name[..old])); // the swap was interrupted: put the original back
                else Directory.Delete(dir, true);
            }
        foreach (var dir in Directory.GetDirectories(Root).Where(d => Storage.IsValidId(Path.GetFileName(d))))
            foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Where(f => Storage.IsTempFile(Path.GetFileName(f))))
                File.Delete(f);
        string trash = Path.Combine(Root, Trash);
        if (Directory.Exists(trash))
            foreach (var f in Directory.EnumerateFiles(trash, "*", SearchOption.AllDirectories).Where(f => File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-7)))
                File.Delete(f);
    }

    // ---------------- Profiles ----------------

    public IReadOnlyList<ProfileSummary> List()
    {
        var list = new List<ProfileSummary>();
        foreach (var dir in Directory.GetDirectories(Root).Where(d => Storage.IsValidId(Path.GetFileName(d))).Order(StringComparer.Ordinal))
        {
            string id = Path.GetFileName(dir);
            try
            {
                var p = Load(id);
                var m = p.Manifest;
                list.Add(new(id, m.Name, m.Game, m.Category, m.Platform, m.Setup, m.Author, m.Version, p.Rules.Rules.Count, m.Assets.Count, m.Modified));
            }
            catch (Exception ex) when (ex is IOException or JsonException or InvalidDataException or UnauthorizedAccessException)
            {
                list.Add(new(id, id, "", "", "", SetupKind.Other, "", "", 0, 0, Directory.GetLastWriteTimeUtc(dir), "Cannot be read: " + ex.Message));
            }
        }
        return list.OrderBy(s => s.Game, StringComparer.OrdinalIgnoreCase).ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public VisualProfile Create(string name, string game = "", string category = "", SetupKind setup = SetupKind.Pc)
    {
        var now = DateTime.UtcNow;
        var p = new VisualProfile
        {
            Manifest = new ProfileManifest { Id = Storage.NewId("va"), Name = name.Trim(), Game = game.Trim(), Category = category.Trim(), Setup = setup, Created = now, Modified = now },
        };
        p.Directory = ProfileDir(p.Id);
        Directory.CreateDirectory(Path.Combine(p.Directory, VisualFormat.ReferencesDir));
        Save(p);
        return p;
    }

    public VisualProfile Load(string id)
    {
        string dir = ProfileDir(id);
        if (new DirectoryInfo(dir).LinkTarget is not null) throw new InvalidDataException("The autosplitter directory is a symbolic link.");
        var p = new VisualProfile
        {
            Directory = dir,
            Manifest = ReadJson<ProfileManifest>(Path.Combine(dir, VisualFormat.ManifestFile)) ?? throw new InvalidDataException("manifest.json is empty."),
            Rules = ReadJson<RuleSet>(Path.Combine(dir, VisualFormat.RulesFile)) ?? new(),
            Settings = ReadJson<ProfileSettings>(Path.Combine(dir, VisualFormat.SettingsFile)) ?? new(),
            Local = ReadJson<LocalSettings>(Path.Combine(dir, VisualFormat.LocalDir, VisualFormat.LocalFile)) ?? new(),
        };
        if (p.Manifest.Id != id) throw new InvalidDataException($"manifest.json belongs to '{p.Manifest.Id}', not '{id}'.");
        if (p.Manifest.FormatVersion > VisualFormat.Version) throw new InvalidDataException($"Made by a newer LinuXSplit (format {p.Manifest.FormatVersion}).");
        return p;
    }

    private static T? ReadJson<T>(string path) where T : class
    {
        if (!File.Exists(path)) return null;
        if (new FileInfo(path).Length > 16 * 1024 * 1024) throw new InvalidDataException($"{Path.GetFileName(path)} is too large.");
        return JsonSerializer.Deserialize<T>(File.ReadAllText(path), VisualFormat.Json);
    }

    /// <summary>Writes the portable files and the local settings (each atomically).</summary>
    public void Save(VisualProfile p)
    {
        string dir = ProfileDir(p.Id);
        p.Directory = dir;
        p.Manifest.Modified = DateTime.UtcNow;
        Directory.CreateDirectory(Path.Combine(dir, VisualFormat.ReferencesDir));
        Storage.WriteAtomic(Path.Combine(dir, VisualFormat.RulesFile), JsonSerializer.Serialize(p.Rules, VisualFormat.Json));
        Storage.WriteAtomic(Path.Combine(dir, VisualFormat.SettingsFile), JsonSerializer.Serialize(p.Settings, VisualFormat.Json));
        SaveLocal(p);
        Storage.WriteAtomic(Path.Combine(dir, VisualFormat.ManifestFile), JsonSerializer.Serialize(p.Manifest, VisualFormat.Json)); // last: marks the profile complete
    }

    public void SaveLocal(VisualProfile p)
    {
        string dir = Path.Combine(ProfileDir(p.Id), VisualFormat.LocalDir);
        Directory.CreateDirectory(dir);
        Storage.WriteAtomic(Path.Combine(dir, VisualFormat.LocalFile), JsonSerializer.Serialize(p.Local, VisualFormat.Json));
    }

    /// <summary>An independent copy with a new ID and its own copy of every image. Local consent is not copied.</summary>
    public VisualProfile Duplicate(string id, string? name = null)
    {
        var source = Load(id);
        string newId = Storage.NewId("va");
        string staged = Path.Combine(Root, Staging, newId + ".partial");
        Directory.CreateDirectory(Path.GetDirectoryName(staged)!);
        Storage.CopyTree(ProfileDir(id), staged, rel => !Storage.IsTempFile(rel));
        Directory.Move(staged, ProfileDir(newId));
        var copy = Load2(newId, source);
        copy.Manifest.Name = name ?? source.Manifest.Name + " (copy)";
        copy.Manifest.Created = DateTime.UtcNow;
        if (copy.Manifest.Attribution.Length == 0 && source.Manifest.Author.Length > 0) copy.Manifest.Attribution = source.Manifest.Author;
        copy.Manifest.PackageId = null;
        copy.Manifest.PackageVersion = null;
        copy.Local.CaptureConsent = null;
        Save(copy);
        return copy;
    }

    private VisualProfile Load2(string newId, VisualProfile source)
    {
        // The copied manifest still has the source ID; rewrite it before loading normally.
        string path = Path.Combine(ProfileDir(newId), VisualFormat.ManifestFile);
        var m = JsonSerializer.Deserialize<ProfileManifest>(File.ReadAllText(path), VisualFormat.Json)!;
        m.Id = newId;
        Storage.WriteAtomic(path, JsonSerializer.Serialize(m, VisualFormat.Json));
        return Load(newId);
    }

    /// <summary>Deletes an autosplitter after backing it up; returns the backup.</summary>
    public ProfileBackup Delete(string id)
    {
        var backup = Backup(id, "before delete");
        string trashDir = Path.Combine(Root, Staging, $"{id}.deleted-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.GetDirectoryName(trashDir)!);
        Directory.Move(ProfileDir(id), trashDir); // atomic disappearance; the copy is removed afterwards
        Directory.Delete(trashDir, true);
        _history.Remove(id);
        return backup;
    }

    // ---------------- Backups ----------------

    public ProfileBackup Backup(string id, string reason = "manual")
    {
        string dir = ProfileDir(id);
        if (!Exists(id)) throw new FileNotFoundException($"Autosplitter '{id}' does not exist.");
        Directory.CreateDirectory(BackupsDir);
        var now = DateTime.UtcNow;
        string safeReason = new string(reason.Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray()).Trim('-');
        string file = Path.Combine(BackupsDir, $"{id}@{now:yyyyMMddTHHmmssfff}@{safeReason}.zip");
        for (int i = 2; File.Exists(file); i++) file = Path.Combine(BackupsDir, $"{id}@{now:yyyyMMddTHHmmssfff}-{i}@{safeReason}.zip");
        var files = Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
            .Where(f => !Storage.IsTempFile(f))
            .Select(f => KeyValuePair.Create(Path.GetRelativePath(dir, f).Replace(Path.DirectorySeparatorChar, '/'), File.ReadAllBytes(f)));
        SafeZip.Write(file, files);
        foreach (var old in ListBackups(id).Skip(MaxBackupsPerProfile)) File.Delete(old.Path);
        return new(id, now, reason, file);
    }

    public IReadOnlyList<ProfileBackup> ListBackups(string? id = null)
    {
        if (!Directory.Exists(BackupsDir)) return [];
        var list = new List<ProfileBackup>();
        foreach (var f in Directory.GetFiles(BackupsDir, "*.zip"))
        {
            var parts = Path.GetFileNameWithoutExtension(f).Split('@');
            if (parts.Length != 3 || (id is not null && parts[0] != id)) continue;
            string stamp = parts[1].Split('-')[0];
            if (!DateTime.TryParseExact(stamp, "yyyyMMddTHHmmssfff", null, System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out var at)) continue;
            list.Add(new(parts[0], at, parts[2].Replace('-', ' '), f));
        }
        return list.OrderByDescending(b => b.CreatedUtc).ThenByDescending(b => b.Path, StringComparer.Ordinal).ToList();
    }

    private static readonly ZipLimits BackupLimits = new(512L * 1024 * 1024, 5000, 1024L * 1024 * 1024, MaxReferenceBytes, 1000);

    /// <summary>
    /// Restores a backup (validated like an untrusted archive). The current version is backed up first and replaced
    /// in one step; <paramref name="asCopy"/> installs it under a new ID instead.
    /// </summary>
    public VisualProfile RestoreBackup(ProfileBackup backup, bool asCopy = false)
    {
        var files = SafeZip.Read(backup.Path, BackupLimits, IsProfileFile);
        string id = asCopy ? Storage.NewId("va") : backup.ProfileId;
        string staged = WriteStaged(id, files, m => m.Id = id);
        if (!asCopy && Exists(id)) Backup(id, "before restore");
        SwapIn(staged, id);
        _history.Remove(id);
        var p = Load(id);
        if (asCopy) { p.Manifest.Name += " (restored)"; p.Local.CaptureConsent = null; Save(p); }
        return p;
    }

    internal static bool IsProfileFile(string name) =>
        name is VisualFormat.ManifestFile or VisualFormat.RulesFile or VisualFormat.SettingsFile or "README.md" ||
        name == $"{VisualFormat.LocalDir}/{VisualFormat.LocalFile}" ||
        (name.StartsWith(VisualFormat.ReferencesDir + "/", StringComparison.Ordinal) && ProfileValidator.AssetFileName(name[(VisualFormat.ReferencesDir.Length + 1)..]));

    /// <summary>Writes archive contents into a staging directory after validating manifest, rules and images.</summary>
    internal string WriteStaged(string id, Dictionary<string, byte[]> files, Action<ProfileManifest> adjust)
    {
        if (!files.TryGetValue(VisualFormat.ManifestFile, out var manifestBytes)) throw new PackageException("manifest.json is missing.");
        var p = new VisualProfile();
        try
        {
            p.Manifest = JsonSerializer.Deserialize<ProfileManifest>(manifestBytes, VisualFormat.Json) ?? throw new PackageException("manifest.json is empty.");
            p.Rules = files.TryGetValue(VisualFormat.RulesFile, out var r) ? JsonSerializer.Deserialize<RuleSet>(r, VisualFormat.Json) ?? new() : new();
            p.Settings = files.TryGetValue(VisualFormat.SettingsFile, out var s) ? JsonSerializer.Deserialize<ProfileSettings>(s, VisualFormat.Json) ?? new() : new();
            string local = $"{VisualFormat.LocalDir}/{VisualFormat.LocalFile}";
            p.Local = files.TryGetValue(local, out var l) ? JsonSerializer.Deserialize<LocalSettings>(l, VisualFormat.Json) ?? new() : new();
        }
        catch (JsonException ex) { throw new PackageException("Invalid JSON: " + ex.Message); }
        adjust(p.Manifest);
        var errors = ProfileValidator.Validate(p).Where(i => i.IsError).ToList();
        if (errors.Count > 0) throw new PackageException(string.Join("\n", errors.Take(10).Select(e => e.Message)));
        foreach (var a in p.Manifest.Assets)
        {
            if (!files.TryGetValue($"{VisualFormat.ReferencesDir}/{a.File}", out var png)) throw new PackageException($"Image '{a.Name}' ({a.File}) is missing.");
            CheckPng(png, a.Name);
        }
        string staged = Path.Combine(Root, Staging, $"{id}.partial-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(staged, VisualFormat.ReferencesDir));
        Directory.CreateDirectory(Path.Combine(staged, VisualFormat.LocalDir));
        try
        {
            foreach (var a in p.Manifest.Assets)
                File.WriteAllBytes(Storage.SafeCombine(staged, $"{VisualFormat.ReferencesDir}/{a.File}"), files[$"{VisualFormat.ReferencesDir}/{a.File}"]);
            if (files.TryGetValue("README.md", out var readme)) File.WriteAllBytes(Path.Combine(staged, "README.md"), readme);
            File.WriteAllText(Path.Combine(staged, VisualFormat.RulesFile), JsonSerializer.Serialize(p.Rules, VisualFormat.Json));
            File.WriteAllText(Path.Combine(staged, VisualFormat.SettingsFile), JsonSerializer.Serialize(p.Settings, VisualFormat.Json));
            File.WriteAllText(Path.Combine(staged, VisualFormat.LocalDir, VisualFormat.LocalFile), JsonSerializer.Serialize(p.Local, VisualFormat.Json));
            File.WriteAllText(Path.Combine(staged, VisualFormat.ManifestFile), JsonSerializer.Serialize(p.Manifest, VisualFormat.Json));
        }
        catch { Directory.Delete(staged, true); throw; }
        return staged;
    }

    /// <summary>Replaces (or creates) a profile directory with a staged one; interruption is repaired by <see cref="Recover"/>.</summary>
    internal void SwapIn(string staged, string id)
    {
        string target = ProfileDir(id);
        string old = Path.Combine(Root, Staging, $"{id}.old-{Guid.NewGuid():N}");
        bool had = Directory.Exists(target);
        if (had) Directory.Move(target, old);
        try { Directory.Move(staged, target); }
        catch
        {
            if (had) Directory.Move(old, target);
            throw;
        }
        if (had) Directory.Delete(old, true);
        _imageCache.Clear();
    }

    internal void KeepLocal(string id, string staged)
    {
        string local = Path.Combine(ProfileDir(id), VisualFormat.LocalDir, VisualFormat.LocalFile);
        if (File.Exists(local)) File.Copy(local, Path.Combine(staged, VisualFormat.LocalDir, VisualFormat.LocalFile), overwrite: true);
    }

    // ---------------- Reference images ----------------

    public static RgbaImage CheckPng(byte[] png, string label)
    {
        if (png.Length > MaxReferenceBytes) throw new ImageFormatException($"'{label}' is larger than {MaxReferenceBytes / 1048576} MiB.");
        var (w, h) = RgbaImage.PngSize(png);
        if (w <= 0 || h <= 0 || w > MaxReferenceDimension || h > MaxReferenceDimension)
            throw new ImageFormatException($"'{label}' is {w}×{h}; reference images can be at most {MaxReferenceDimension}×{MaxReferenceDimension}.");
        return RgbaImage.DecodePng(png); // fully decodes: corrupt data is rejected here
    }

    public string AssetPath(VisualProfile p, AssetInfo a) => Storage.SafeCombine(ProfileDir(p.Id), $"{VisualFormat.ReferencesDir}/{a.File}");

    /// <summary>Copies an image file into the profile (the original is only read). PNG bytes are kept exactly.</summary>
    public AssetInfo ImportAsset(VisualProfile p, string sourcePath, string? name = null)
    {
        var info = new FileInfo(sourcePath);
        if (!info.Exists) throw new FileNotFoundException("The image does not exist.", sourcePath);
        if (info.Length > MaxReferenceBytes) throw new ImageFormatException($"'{info.Name}' is larger than {MaxReferenceBytes / 1048576} MiB.");
        return AddAssetBytes(p, File.ReadAllBytes(sourcePath), name ?? Path.GetFileNameWithoutExtension(sourcePath), "import");
    }

    public AssetInfo AddAsset(VisualProfile p, RgbaImage image, string name, string source = "capture") =>
        AddAssetBytes(p, image.EncodePng(), name, source);

    public AssetInfo AddAssetBytes(VisualProfile p, byte[] png, string name, string source = "import")
    {
        var img = CheckPng(png, name);
        Checkpoint(p);
        var a = NewAsset(p, png, img, name, source);
        p.Manifest.Assets.Add(a);
        Save(p);
        return a;
    }

    private AssetInfo NewAsset(VisualProfile p, byte[] png, RgbaImage img, string name, string source)
    {
        string id;
        do id = Storage.NewId("img"); while (p.Asset(id) is not null);
        var a = new AssetInfo { Id = id, Name = CleanName(name), File = id + ".png", Width = img.Width, Height = img.Height, Sha256 = Storage.Sha256(png), Added = DateTime.UtcNow, Source = source };
        WriteAssetFile(p, a.File, png);
        return a;
    }

    private void WriteAssetFile(VisualProfile p, string file, byte[] png)
    {
        string path = Storage.SafeCombine(ProfileDir(p.Id), $"{VisualFormat.ReferencesDir}/{file}");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (File.Exists(path)) throw new IOException($"'{file}' already exists."); // never overwrite an image
        Storage.WriteAtomic(path, png);
    }

    private static string CleanName(string name)
    {
        string n = new string(name.Where(c => !char.IsControl(c)).ToArray()).Trim();
        return n.Length == 0 ? "Image" : n.Length > 80 ? n[..80] : n;
    }

    public RgbaImage LoadAsset(VisualProfile p, string assetId)
    {
        var a = p.Asset(assetId) ?? throw new KeyNotFoundException($"Image '{assetId}' does not exist.");
        string key = p.Id + "/" + a.File;
        lock (_imageCache)
            if (_imageCache.TryGetValue(key, out var c) && c.Sha == a.Sha256) return c.Image;
        var img = RgbaImage.LoadPng(AssetPath(p, a));
        lock (_imageCache) _imageCache[key] = (a.Sha256, img);
        return img;
    }

    public void RenameAsset(VisualProfile p, string assetId, string name)
    {
        var a = p.Asset(assetId) ?? throw new KeyNotFoundException(assetId);
        Checkpoint(p);
        a.Name = CleanName(name);
        Save(p);
    }

    /// <summary>
    /// Replaces an image. <paramref name="rulesFollow"/>: rules keep using this asset, which now shows the new
    /// image; otherwise the new image becomes a separate asset and rules keep the old one.
    /// </summary>
    public AssetInfo ReplaceAsset(VisualProfile p, string assetId, byte[] png, bool rulesFollow = true)
    {
        var a = p.Asset(assetId) ?? throw new KeyNotFoundException(assetId);
        var img = CheckPng(png, a.Name);
        Checkpoint(p);
        if (!rulesFollow)
        {
            var added = NewAsset(p, png, img, a.Name + " (new)", "import");
            p.Manifest.Assets.Add(added);
            Save(p);
            return added;
        }
        string file;
        int rev = 2;
        do file = $"{a.Id}-{rev++}.png"; while (File.Exists(Storage.SafeCombine(ProfileDir(p.Id), $"{VisualFormat.ReferencesDir}/{file}")) || p.Manifest.Assets.Any(x => x.File == file));
        WriteAssetFile(p, file, png);
        string oldFile = a.File;
        a.File = file; a.Width = img.Width; a.Height = img.Height; a.Sha256 = Storage.Sha256(png);
        Save(p);
        MoveToTrash(p, oldFile);
        return a;
    }

    public AssetInfo DuplicateAsset(VisualProfile p, string assetId)
    {
        var a = p.Asset(assetId) ?? throw new KeyNotFoundException(assetId);
        var png = File.ReadAllBytes(AssetPath(p, a));
        Checkpoint(p);
        var copy = NewAsset(p, png, LoadAsset(p, assetId), a.Name + " (copy)", "duplicate");
        copy.Tags = [.. a.Tags];
        p.Manifest.Assets.Add(copy);
        Save(p);
        return copy;
    }

    /// <summary>Saves a crop of an image (pixel rectangle) as a new image.</summary>
    public AssetInfo CropAsset(VisualProfile p, string assetId, int x, int y, int w, int h, string? name = null)
    {
        var a = p.Asset(assetId) ?? throw new KeyNotFoundException(assetId);
        var crop = LoadAsset(p, assetId).Crop(x, y, w, h);
        Checkpoint(p);
        var added = NewAsset(p, crop.EncodePng(), crop, name ?? a.Name + " (crop)", "crop");
        p.Manifest.Assets.Add(added);
        Save(p);
        return added;
    }

    /// <summary>
    /// Deletes an image. An image a rule uses is not deleted (<see cref="AssetInUseException"/>) unless
    /// <paramref name="removeReferences"/> confirms removing it from those rules too. Undo restores it.
    /// </summary>
    public void DeleteAsset(VisualProfile p, string assetId, bool removeReferences = false)
    {
        var a = p.Asset(assetId) ?? throw new KeyNotFoundException(assetId);
        var users = p.RulesUsing(assetId);
        if (users.Count > 0 && !removeReferences)
            throw new AssetInUseException($"'{a.Name}' is used by {users.Count} rule(s): {string.Join(", ", users.Select(r => r.Name))}.", users);
        Checkpoint(p);
        foreach (var c in p.Rules.Rules.SelectMany(r => r.Condition.Walk()))
        {
            c.Assets.Remove(assetId);
            if (c.Mask == assetId) c.Mask = null;
        }
        p.Manifest.Assets.Remove(a);
        Save(p);
        MoveToTrash(p, a.File);
    }

    public IReadOnlyList<AssetInfo> UnusedAssets(VisualProfile p) => p.Manifest.Assets.Where(a => p.RulesUsing(a.Id).Count == 0).ToList();

    /// <summary>Removes images no rule uses (recoverable with undo); returns how many.</summary>
    public int CleanupUnused(VisualProfile p)
    {
        var unused = UnusedAssets(p);
        if (unused.Count == 0) return 0;
        Checkpoint(p);
        foreach (var a in unused) p.Manifest.Assets.Remove(a);
        Save(p);
        foreach (var a in unused) MoveToTrash(p, a.File);
        return unused.Count;
    }

    /// <summary>Images listed in the manifest whose file is missing or damaged, and rule references to unknown images.</summary>
    public IReadOnlyList<string> MissingAssets(VisualProfile p)
    {
        var problems = new List<string>();
        foreach (var a in p.Manifest.Assets)
        {
            string path;
            try { path = AssetPath(p, a); }
            catch (InvalidDataException ex) { problems.Add($"{a.Name}: {ex.Message}"); continue; }
            if (!File.Exists(path)) problems.Add($"{a.Name}: file {a.File} is missing");
            else if (Storage.Sha256(File.ReadAllBytes(path)) != a.Sha256) problems.Add($"{a.Name}: file {a.File} was changed or damaged");
        }
        var known = p.Manifest.Assets.Select(a => a.Id).ToHashSet();
        foreach (var r in p.Rules.Rules)
            foreach (var id in r.Condition.Walk().SelectMany(c => c.Assets.Append(c.Mask)).OfType<string>().Where(id => !known.Contains(id)).Distinct())
                problems.Add($"Rule '{r.Name}': image {id} does not exist");
        return problems;
    }

    private void MoveToTrash(VisualProfile p, string file)
    {
        string path = Storage.SafeCombine(ProfileDir(p.Id), $"{VisualFormat.ReferencesDir}/{file}");
        if (!File.Exists(path)) return;
        string dir = Path.Combine(Root, Trash, p.Id);
        Directory.CreateDirectory(dir);
        File.Move(path, Path.Combine(dir, file), overwrite: true);
        File.SetLastWriteTimeUtc(Path.Combine(dir, file), DateTime.UtcNow);
    }

    // ---------------- Undo / redo ----------------

    private (Stack<string> Undo, Stack<string> Redo) History(string id) =>
        _history.TryGetValue(id, out var h) ? h : _history[id] = (new(), new());

    private static string Snapshot(VisualProfile p) =>
        JsonSerializer.Serialize(new object[] { p.Manifest, p.Rules, p.Settings }, VisualFormat.Json);

    /// <summary>Records the current state before a change (called by every edit; the editor calls it before rule edits).</summary>
    public void Checkpoint(VisualProfile p)
    {
        var h = History(p.Id);
        h.Undo.Push(Snapshot(p));
        h.Redo.Clear();
        if (h.Undo.Count > 200) { var keep = h.Undo.Take(200).Reverse().ToList(); h.Undo.Clear(); foreach (var s in keep) h.Undo.Push(s); }
    }

    public bool CanUndo(VisualProfile p) => History(p.Id).Undo.Count > 0;
    public bool CanRedo(VisualProfile p) => History(p.Id).Redo.Count > 0;

    public bool Undo(VisualProfile p) => Step(p, undo: true);
    public bool Redo(VisualProfile p) => Step(p, undo: false);

    private bool Step(VisualProfile p, bool undo)
    {
        var h = History(p.Id);
        var from = undo ? h.Undo : h.Redo;
        var to = undo ? h.Redo : h.Undo;
        if (from.Count == 0) return false;
        var before = p.Manifest.Assets.Select(a => a.File).ToHashSet();
        to.Push(Snapshot(p));
        using var doc = JsonDocument.Parse(from.Pop());
        var arr = doc.RootElement.EnumerateArray().ToArray();
        p.Manifest = arr[0].Deserialize<ProfileManifest>(VisualFormat.Json)!;
        p.Rules = arr[1].Deserialize<RuleSet>(VisualFormat.Json)!;
        p.Settings = arr[2].Deserialize<ProfileSettings>(VisualFormat.Json)!;
        // Files are immutable: bring back the images this state uses and set aside the ones it does not.
        string trash = Path.Combine(Root, Trash, p.Id);
        foreach (var a in p.Manifest.Assets)
        {
            string path = AssetPath(p, a), saved = Path.Combine(trash, a.File);
            if (!File.Exists(path) && File.Exists(saved)) File.Move(saved, path);
        }
        var now = p.Manifest.Assets.Select(a => a.File).ToHashSet();
        foreach (var f in before.Where(f => !now.Contains(f))) MoveToTrash(p, f);
        Save(p);
        return true;
    }
}

/// <summary>Picks the visual autosplitter for a game/category (automatic selection on game or category change).</summary>
public static class VisualProfileSelector
{
    /// <summary>
    /// The pinned profile if it exists; otherwise one for this game and category, then one for the game with no
    /// category. Within those, the preferred setup (emulator/console/PC) wins, then the most recently edited.
    /// </summary>
    public static ProfileSummary? Select(IEnumerable<ProfileSummary> profiles, string game, string category, string? pinnedId = null, SetupKind? setup = null)
    {
        var list = profiles.Where(p => p.Error is null).ToList();
        if (pinnedId is { Length: > 0 } && list.FirstOrDefault(p => p.Id == pinnedId) is { } pinned) return pinned;
        string g = LinuxSplit.Configuration.AutosplitterModeResolver.Normalize(game), c = LinuxSplit.Configuration.AutosplitterModeResolver.Normalize(category);
        if (g.Length == 0) return null;
        var forGame = list.Where(p => LinuxSplit.Configuration.AutosplitterModeResolver.Normalize(p.Game) == g).ToList();
        var exact = forGame.Where(p => LinuxSplit.Configuration.AutosplitterModeResolver.Normalize(p.Category) == c).ToList();
        var pool = exact.Count > 0 ? exact : forGame.Where(p => p.Category.Trim().Length == 0).ToList();
        return pool.OrderByDescending(p => setup is { } s && p.Setup == s).ThenByDescending(p => p.Modified).FirstOrDefault();
    }
}
