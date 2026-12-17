using System.IO.Compression;
using System.Text;
using System.Text.Json;
using LinuxSplit.Layout;

namespace LinuxSplit.Configuration;

public sealed class RunDefinition
{
    public string Game { get; set; } = "";
    public string Category { get; set; } = "";
    public double OffsetSeconds { get; set; }
    public List<string> Segments { get; set; } = ["Split 1", "Split 2", "Split 3"];
}

/// <summary>Chooses a layout for a game/category (empty category = any category of that game).</summary>
public sealed class LayoutRule
{
    public string Game { get; set; } = "";
    public string Category { get; set; } = "";
    public string Layout { get; set; } = "";
}

public sealed class WindowSettings
{
    public int? X { get; set; }
    public int? Y { get; set; }
    public double Height { get; set; } = 420;
    public bool AlwaysOnTop { get; set; }
    /// <summary>The screen the window was on (name and working area), to restore it only where it is still visible.</summary>
    public string Screen { get; set; } = "";
    public int[]? ScreenArea { get; set; }
}

/// <summary>Layout Editor preferences (Stage F.2).</summary>
public sealed class LayoutEditorSettings
{
    /// <summary>
    /// Also show unsaved changes on the timer window while editing (live timer preview). Off: unsaved changes appear
    /// only in the editor's preview; the timer window, browser displays and sounds keep the applied layout.
    /// </summary>
    public bool LivePreview { get; set; }
    /// <summary>The editor explained the preview modes once (shown to existing and new configurations).</summary>
    public bool PreviewNoticeSeen { get; set; }
}

/// <summary>Sound Effects output (Stage F.4); this computer's choice, not part of layouts.</summary>
public sealed class SoundSettings
{
    /// <summary>The output device id (PipeWire/PulseAudio sink name or ALSA PCM name); empty: the system default.</summary>
    public string OutputDevice { get; set; } = "";
    /// <summary>The device's name when it was chosen (shown while it is not connected).</summary>
    public string OutputDeviceLabel { get; set; } = "";
}

/// <summary>All application settings (one JSON file). Machine-specific paths are marked for export filtering.</summary>
public sealed class AppSettings
{
    /// <summary>Settings from a newer LinuXSplit that this version does not know: kept and written back unchanged (not shared in exports).</summary>
    [System.Text.Json.Serialization.JsonExtensionData] public Dictionary<string, JsonElement>? Unknown { get; set; }
    public const int CurrentSchemaVersion = 1;
    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    public RunDefinition Run { get; set; } = new();
    public string TimingMethod { get; set; } = "RealTime";
    /// <summary>Machine-specific (not exported unless chosen).</summary>
    public string AutosplitterPath { get; set; } = "";
    /// <summary>Machine-specific (not exported unless chosen).</summary>
    public string AutosplitterBaseDir { get; set; } = "";
    public bool AutosplitterEnabled { get; set; }
    /// <summary>LiveSplit directories that worked before (machine-specific); tried for scripts stored elsewhere.</summary>
    public List<string> KnownLiveSplitDirs { get; set; } = [];
    public bool StrictLiveSplit { get; set; }
    /// <summary>User-changed autosplitter settings by script file name, then setting id.</summary>
    public Dictionary<string, Dictionary<string, bool>> AutosplitterSettings { get; set; } = [];
    /// <summary>User-changed WebAssembly autosplitter settings by module file name: key → bool or string (file paths in WASI form).</summary>
    public Dictionary<string, System.Text.Json.Nodes.JsonObject> WasmSettings { get; set; } = [];
    /// <summary>WebAssembly modules (file names) the user allowed read-only access to all files.</summary>
    public List<string> WasmFileAccess { get; set; } = [];
    /// <summary>Autosplitter Mode Manager: global default mode and per-game/category overrides (Phase 6).</summary>
    public ModeSettings Modes { get; set; } = new();
    /// <summary>Phase 7: embedded display server and browser displays.</summary>
    public WebServerSettings Web { get; set; } = new();
    /// <summary>Phase 12: community index sources the user added (https URLs or local folders). Empty = community browsing off.</summary>
    public List<string> CommunitySources { get; set; } = [];
    public string ActiveLayout { get; set; } = "Default";
    public bool AutoSwitchLayouts { get; set; } = true;
    /// <summary>Show the Getting Started window at start (true for a new configuration until the user turns it off).</summary>
    public bool ShowWelcome { get; set; } = true;
    public List<LayoutRule> LayoutRules { get; set; } = [];
    /// <summary>Redraw rate while the timer runs (lower = fewer resources; timing accuracy is unaffected).</summary>
    public int Fps { get; set; } = 30;
    public Dictionary<string, string> Hotkeys { get; set; } = new()
    {
        ["SplitOrStart"] = "Space", ["Reset"] = "R", ["UndoSplit"] = "U", ["SkipSplit"] = "K", ["TogglePause"] = "P",
        ["ToggleTimingMethod"] = "T",
    };
    public WindowSettings Window { get; set; } = new();
    /// <summary>Phase 13: system-wide hotkeys (separate bindings from the in-window <see cref="Hotkeys"/>).</summary>
    public GlobalHotkeySettings GlobalHotkeys { get; set; } = new();
    public DesktopSettings Desktop { get; set; } = new();
    public LiveSplitServerSettings LiveSplitServer { get; set; } = new();
    public IntegrationApiSettings Integration { get; set; } = new();
    public RunStatisticsSettings Statistics { get; set; } = new();
    public ComparisonSettings Comparisons { get; set; } = new();
    public SplitsSaveSettings Splits { get; set; } = new();
    public StorageSettings Storage { get; set; } = new();
    public LayoutEditorSettings LayoutEditor { get; set; } = new();
    /// <summary>Sound Effects output device (machine-specific).</summary>
    public SoundSettings Sound { get; set; } = new();
    /// <summary>The splits file in use (machine-specific); empty = unsaved new splits.</summary>
    public string CurrentSplitsPath { get; set; } = "";
    public List<string> RecentSplits { get; set; } = [];
    public List<string> RecentLayoutFiles { get; set; } = [];
    /// <summary>Splits files LinuXSplit may overwrite without asking (created by it, or confirmed once).</summary>
    public List<string> ConfirmedSplitsFiles { get; set; } = [];

    /// <summary>Moves a path to the front of a recent-files list (at most 10).</summary>
    public static void Remember(List<string> list, string path)
    {
        list.Remove(path);
        list.Insert(0, path);
        if (list.Count > 10) list.RemoveRange(10, list.Count - 10);
    }

    public string ToJson() => JsonSerializer.Serialize(this, LayoutJson.Options);

    public static AppSettings FromJson(string json)
    {
        AppSettings? s;
        try { s = JsonSerializer.Deserialize<AppSettings>(json, LayoutJson.Options); }
        catch (JsonException ex) { throw new LayoutFormatException($"Invalid settings JSON: {ex.Message}"); }
        if (s is null) throw new LayoutFormatException("Empty settings.");
        if (s.SchemaVersion > CurrentSchemaVersion) throw new LayoutFormatException($"Settings schema {s.SchemaVersion} is newer than supported.");
        s.Fps = Math.Clamp(s.Fps, 1, 240);
        if (s.Run.Segments.Count == 0) s.Run.Segments.Add("Split 1");
        s.GlobalHotkeys ??= new();
        s.LayoutEditor ??= new();
        s.Sound ??= new();
        s.Storage ??= new();
        s.Storage.BackupsKept = Math.Clamp(s.Storage.BackupsKept, 1, 100);
        s.GlobalHotkeys.Bindings ??= new GlobalHotkeySettings().Bindings;
        foreach (var (k, v) in new GlobalHotkeySettings().Bindings) s.GlobalHotkeys.Bindings.TryAdd(k, v); // actions added later
        s.Desktop ??= new();
        s.LiveSplitServer ??= new();
        s.Integration ??= new();
        s.Statistics ??= new();
        s.LiveSplitServer.Port = Math.Clamp(s.LiveSplitServer.Port, 1024, 65535);
        s.Integration.Port = Math.Clamp(s.Integration.Port, 1024, 65535);
        // Control without a token is never allowed for LAN clients.
        if (s.LiveSplitServer.LanPermission == ClientPermission.Control) s.LiveSplitServer.LanPermission = ClientPermission.Read;
        if (!TimeOnly.TryParseExact(s.Statistics.RolloverTime, "HH:mm", out _)) s.Statistics.RolloverTime = "06:00";
        return s;
    }

    public AppSettings Clone() => FromJson(ToJson());

    /// <summary>A copy without machine-specific paths (for sharing).</summary>
    public AppSettings WithoutMachineSpecific()
    {
        var copy = Clone();
        copy.AutosplitterPath = "";
        copy.AutosplitterBaseDir = "";
        copy.KnownLiveSplitDirs = [];
        foreach (var rule in copy.Modes.Rules) rule.AutosplitterPath = ""; // modes are shared, file locations are not
        copy.Web = new WebServerSettings { Port = copy.Web.Port }; // display URLs are secrets; LAN access is per machine
        copy.CurrentSplitsPath = "";
        copy.RecentSplits = [];
        copy.RecentLayoutFiles = [];
        copy.ConfirmedSplitsFiles = [];
        copy.Storage = new StorageSettings(); // where this computer keeps its splits is not shared
        // Tokens, network permissions, window placement and session autostart belong to this computer.
        copy.LiveSplitServer = new LiveSplitServerSettings { Port = copy.LiveSplitServer.Port };
        copy.Integration = new IntegrationApiSettings { Port = copy.Integration.Port };
        copy.Window = new WindowSettings { Height = copy.Window.Height, AlwaysOnTop = copy.Window.AlwaysOnTop };
        copy.Desktop.StartWithSession = false;
        copy.Sound = new SoundSettings(); // audio devices belong to this computer
        copy.Unknown = null; // unknown settings could hold anything (paths, tokens): not shared
        return copy;
    }
}

public static class LayoutSelector
{
    /// <summary>Exact game+category rule, then a game-only rule, then the active (manual) layout.</summary>
    public static string Select(AppSettings settings, string game, string category)
    {
        if (!settings.AutoSwitchLayouts) return settings.ActiveLayout;
        static bool Eq(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);
        var rule = settings.LayoutRules.FirstOrDefault(r => Eq(r.Game, game) && r.Category.Length > 0 && Eq(r.Category, category))
                   ?? settings.LayoutRules.FirstOrDefault(r => Eq(r.Game, game) && r.Category.Length == 0);
        return rule?.Layout is { Length: > 0 } name ? name : settings.ActiveLayout;
    }
}

public sealed record LayoutBackup(string LayoutName, DateTime CreatedUtc, string Path, string Reason);

/// <summary>
/// Settings, layout profiles and backups under one directory (XDG: <c>$XDG_CONFIG_HOME/linuxsplit</c>).
/// Writes are atomic (temporary file, then rename). Saving over or deleting a layout, and restoring a backup, first
/// back up the current version; at most <see cref="MaxBackupsPerLayout"/> are kept per layout.
/// </summary>
public sealed class ConfigStore
{
    public const int MaxBackupsPerLayout = 20;

    public ConfigStore(string root)
    {
        Root = root;
        Directory.CreateDirectory(LayoutsDir);
        Directory.CreateDirectory(BackupsDir);
    }

    /// <summary>
    /// $XDG_CONFIG_HOME/linuxsplit (default ~/.config/linuxsplit) on Linux and other XDG systems; the roaming
    /// application data folder elsewhere (future Windows and macOS ports). Relative XDG paths are ignored, as the XDG
    /// specification requires.
    /// </summary>
    public static string DefaultRoot()
    {
        if (OperatingSystem.IsLinux() || OperatingSystem.IsFreeBSD())
        {
            string config = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } x && Path.IsPathRooted(x)
                ? x : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
            return Path.Combine(config, "linuxsplit");
        }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LinuXSplit");
    }

    public string Root { get; }
    public string SettingsPath => Path.Combine(Root, "settings.json");
    public string LayoutsDir => Path.Combine(Root, "layouts");
    public string BackupsDir => Path.Combine(Root, "backups");

    /// <summary>
    /// Layout names become file names, portable to Windows too: 1-64 characters, no leading dot or surrounding
    /// spaces, no control characters, none of &lt;&gt;:"/\|?* and no '@' (used in backup names).
    /// </summary>
    public static bool IsValidName(string name) =>
        name.Length is > 0 and <= 64 && name.Trim() == name && !name.StartsWith('.') && !name.EndsWith('.') &&
        !name.Any(c => char.IsControl(c) || "<>:\"/\\|?*@".Contains(c));

    public string LayoutPath(string name) => IsValidName(name)
        ? Path.Combine(LayoutsDir, name + ".layout.json") : throw new ArgumentException($"Invalid layout name '{name}'.");

    public static void WriteAtomic(string path, string content)
    {
        string temp = $"{path}.tmp-{Environment.ProcessId}-{Guid.NewGuid():N}"; // unique: concurrent writers never share it
        File.WriteAllText(temp, content, new UTF8Encoding(false));
        File.Move(temp, path, overwrite: true);
    }

    /// <summary>The same, with the text written by <paramref name="write"/> (UTF-8 without BOM, as above) instead of built first.</summary>
    public static void WriteAtomic(string path, Action<TextWriter> write)
    {
        string temp = $"{path}.tmp-{Environment.ProcessId}-{Guid.NewGuid():N}";
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16))
            {
                using (var text = new StreamWriter(file, new UTF8Encoding(false), 1 << 16, leaveOpen: true)) write(text);
                file.Flush(flushToDisk: true); // on disk before it replaces the previous file (a crash leaves one of the two, complete)
            }
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex)
        {
            try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            // EFBIG (a file system's size limit, e.g. 4 GiB on FAT32) arrives as an argument error from FileStream.
            if (ex is ArgumentOutOfRangeException) throw new IOException($"{path}: the file is too large for this file system. The previous file was not changed.", ex);
            throw;
        }
    }

    public AppSettings LoadSettings() => File.Exists(SettingsPath) ? AppSettings.FromJson(File.ReadAllText(SettingsPath)) : new AppSettings();

    public void SaveSettings(AppSettings settings) => WriteAtomic(SettingsPath, settings.ToJson());

    public string RunPath => Path.Combine(Root, "run.json");
    /// <summary>Automatic copy of the current run (after every reset and on exit), used after a crash or unsaved exit.</summary>
    public string RecoveryPath => Path.Combine(Root, "recovery.lss");
    public string SplitsBackupsDir => Path.Combine(BackupsDir, "splits");

    /// <summary>Copies a splits file into backups/splits before it is overwritten (keeps the newest 20 per name).</summary>
    public string BackupSplitsFile(string path)
    {
        Directory.CreateDirectory(SplitsBackupsDir);
        string name = Path.GetFileNameWithoutExtension(path);
        string target = Path.Combine(SplitsBackupsDir, $"{name}@{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}.lss");
        File.Copy(path, target, overwrite: true);
        foreach (string old in Directory.EnumerateFiles(SplitsBackupsDir, name + "@*.lss").OrderDescending().Skip(MaxBackupsPerLayout)) File.Delete(old);
        return target;
    }

    /// <summary>
    /// Writes <paramref name="run"/> as a backup .lss in backups/splits (before the splits editor replaces it) and keeps the
    /// newest <see cref="MaxBackupsPerLayout"/> per name. Returns the backup path.
    /// </summary>
    public string BackupRun(LinuxSplit.Timing.Run run, string name)
    {
        Directory.CreateDirectory(SplitsBackupsDir);
        name = string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) || c == '@' ? '_' : c));
        if (name.Length == 0) name = "splits";
        string target = Path.Combine(SplitsBackupsDir, $"{name}@{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}.lss");
        for (int i = 1; File.Exists(target); i++) target = Path.Combine(SplitsBackupsDir, $"{name}@{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}-{i}.lss");
        LssFile.Save(run, target);
        foreach (string old in Directory.EnumerateFiles(SplitsBackupsDir, name + "@*.lss").OrderDescending().Skip(MaxBackupsPerLayout)) File.Delete(old);
        return target;
    }

    private static readonly JsonSerializerOptions RunJson = new(LayoutJson.Options)
    {
        PreferredObjectCreationHandling = System.Text.Json.Serialization.JsonObjectCreationHandling.Populate,
    };

    /// <summary>
    /// Saves the run's lasting data (segments, PB split times, best segments, segment and attempt history) as JSON.
    /// Interim format until LiveSplit .lss support (Phase 4); current-attempt split times are not stored.
    /// </summary>
    public void SaveRun(LinuxSplit.Timing.Run run) => WriteAtomic(RunPath, JsonSerializer.Serialize(run, RunJson));

    /// <summary>The saved run, or null if none exists or it cannot be read (the caller falls back to settings).</summary>
    public LinuxSplit.Timing.Run? LoadRun()
    {
        if (!File.Exists(RunPath)) return null;
        try
        {
            var run = JsonSerializer.Deserialize<LinuxSplit.Timing.Run>(File.ReadAllText(RunPath), RunJson);
            return run is { Segments.Count: > 0 } ? run : null;
        }
        catch (JsonException) { return null; }
    }

    public IReadOnlyList<string> ListLayouts() =>
        [.. Directory.EnumerateFiles(LayoutsDir, "*.layout.json").Select(f => Path.GetFileName(f)[..^".layout.json".Length]).Order()];

    /// <summary>Loads a layout; a missing "Default" is created.</summary>
    public LayoutDocument LoadLayout(string name)
    {
        string path = LayoutPath(name);
        if (!File.Exists(path))
        {
            if (name != "Default") throw new FileNotFoundException($"Layout '{name}' does not exist.");
            var created = LayoutDocument.CreateDefault();
            SaveLayout(created, backup: false);
            return created;
        }
        var doc = LayoutDocument.FromJson(File.ReadAllText(path));
        doc.Name = name;
        return doc;
    }

    public void SaveLayout(LayoutDocument layout, bool backup = true, string reason = "before save")
    {
        layout.Validate();
        string path = LayoutPath(layout.Name);
        if (backup && File.Exists(path)) Backup(layout.Name, reason);
        WriteAtomic(path, layout.ToJson());
    }

    public void DeleteLayout(string name)
    {
        string path = LayoutPath(name);
        if (!File.Exists(path)) return;
        Backup(name, "before delete");
        File.Delete(path);
    }

    public LayoutBackup Backup(string name, string reason = "manual")
    {
        string source = LayoutPath(name);
        var now = DateTime.UtcNow;
        string file = Path.Combine(BackupsDir, $"{name}@{now:yyyyMMdd-HHmmss-fff}@{Sanitize(reason)}.layout.json");
        for (int i = 1; File.Exists(file); i++) file = file.Replace(".layout.json", $"-{i}.layout.json");
        File.Copy(source, file);
        foreach (var old in ListBackups(name).Skip(MaxBackupsPerLayout)) File.Delete(old.Path);
        return new LayoutBackup(name, now, file, reason);
    }

    private static string Sanitize(string reason) => new(reason.Select(c => char.IsLetterOrDigit(c) ? c : '-').Take(32).ToArray());

    /// <summary>Backups, newest first (optionally for one layout).</summary>
    public IReadOnlyList<LayoutBackup> ListBackups(string? name = null)
    {
        var list = new List<LayoutBackup>();
        foreach (string file in Directory.EnumerateFiles(BackupsDir, "*.layout.json"))
        {
            string[] parts = Path.GetFileName(file)[..^".layout.json".Length].Split('@');
            if (parts.Length < 3 || (name is not null && parts[0] != name)) continue;
            if (!DateTime.TryParseExact(parts[1][..Math.Min(19, parts[1].Length)], "yyyyMMdd-HHmmss-fff", null,
                    System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out var at)) continue;
            list.Add(new LayoutBackup(parts[0], at, file, parts[2].Replace('-', ' ')));
        }
        return [.. list.OrderByDescending(b => b.CreatedUtc).ThenByDescending(b => b.Path, StringComparer.Ordinal)];
    }

    /// <summary>Restores a backup (validated) over the layout, backing up the current version first.</summary>
    public LayoutDocument RestoreBackup(LayoutBackup backup)
    {
        var doc = LayoutDocument.FromJson(File.ReadAllText(backup.Path));
        doc.Name = backup.LayoutName;
        SaveLayout(doc, backup: File.Exists(LayoutPath(backup.LayoutName)), reason: "before restore");
        return doc;
    }
}

public sealed record ImportPreview(
    AppSettings? Settings,
    IReadOnlyList<string> SettingsChanges,
    IReadOnlyDictionary<string, LayoutDocument> Layouts,
    IReadOnlyList<string> LayoutsAdded,
    IReadOnlyList<string> LayoutsChanged,
    IReadOnlyList<string> LayoutsUnchanged)
{
    public string Describe() =>
        $"Settings: {(Settings is null ? "not included" : SettingsChanges.Count == 0 ? "unchanged" : string.Join(", ", SettingsChanges))}\n" +
        $"Layouts added: {Join(LayoutsAdded)}\nLayouts replaced (backed up first): {Join(LayoutsChanged)}\nLayouts unchanged: {Join(LayoutsUnchanged)}";

    private static string Join(IReadOnlyList<string> list) => list.Count == 0 ? "none" : string.Join(", ", list);
}

/// <summary>
/// Portable configuration packages (<c>.lxsconfig</c>, a ZIP): manifest.json, settings.json, layouts/*.layout.json.
/// Imports are untrusted: only those entry names are accepted (no directories, traversal or other files), with size
/// limits, and every document is parsed and validated before anything is changed. <see cref="Preview"/> shows the
/// changes; <see cref="Apply"/> backs up what it replaces.
/// </summary>
public static class ConfigPackage
{
    public const string Format = "linuxsplit-config";
    public const int FormatVersion = 1;
    public const long MaxEntryBytes = 1 << 20;
    public const long MaxTotalBytes = 8 << 20;
    public const int MaxEntries = 202;

    public static void Export(string path, ConfigStore store, bool includeMachineSpecific = false, IEnumerable<string>? layouts = null)
    {
        var settings = store.LoadSettings();
        if (!includeMachineSpecific) settings = settings.WithoutMachineSpecific();
        string temp = path + ".tmp-" + Environment.ProcessId;
        using (var zip = ZipFile.Open(temp, ZipArchiveMode.Create))
        {
            void Add(string name, string content)
            {
                using var w = new StreamWriter(zip.CreateEntry(name, CompressionLevel.Optimal).Open(), new UTF8Encoding(false));
                w.Write(content);
            }
            Add("manifest.json", JsonSerializer.Serialize(new Dictionary<string, object>
            {
                ["format"] = Format, ["version"] = FormatVersion, ["created"] = DateTime.UtcNow.ToString("O"),
                ["machineSpecificIncluded"] = includeMachineSpecific,
            }, LayoutJson.Options));
            Add("settings.json", settings.ToJson());
            foreach (string name in layouts ?? store.ListLayouts())
            {
                var layout = store.LoadLayout(name);
                if (!includeMachineSpecific) StripLocalFiles(layout);
                Add($"layouts/{name}.layout.json", layout.ToJson());
            }
        }
        File.Move(temp, path, overwrite: true);
    }

    private static void StripLocalFiles(LayoutDocument layout)
    {
        layout.Style.Background.ImagePath = "";
        foreach (var c in layout.Components) if (c.Background is { } b) b.ImagePath = "";
        // Settings from a newer LinuXSplit could hold local paths: not shared.
        layout.Unknown = null;
        layout.Style.Unknown = null;
        foreach (var c in layout.Components) c.Unknown = null;
        foreach (var sound in layout.Components.OfType<SoundComponent>())
        {
            foreach (var s in sound.Sounds) s.Files.Clear(); // local sound file paths stay on this computer
            sound.LiveSplitXml = ""; // the imported LiveSplit settings hold the same paths
        }
    }

    public static ImportPreview Preview(string path, ConfigStore store)
    {
        if (new FileInfo(path).Length > MaxTotalBytes) throw new LayoutFormatException("The package is too large.");
        using var zip = ZipFile.OpenRead(path);
        if (zip.Entries.Count > MaxEntries) throw new LayoutFormatException("The package has too many entries.");
        string Read(ZipArchiveEntry e)
        {
            if (e.Length > MaxEntryBytes) throw new LayoutFormatException($"'{e.FullName}' is too large.");
            using var reader = new StreamReader(e.Open(), Encoding.UTF8);
            var buffer = new char[MaxEntryBytes + 1];
            int n = reader.ReadBlock(buffer, 0, buffer.Length);
            if (n > MaxEntryBytes) throw new LayoutFormatException($"'{e.FullName}' is too large."); // declared size may lie
            return new string(buffer, 0, n);
        }

        string? manifest = null, settingsJson = null;
        var layouts = new Dictionary<string, LayoutDocument>();
        long total = 0;
        foreach (var entry in zip.Entries)
        {
            total += entry.Length;
            if (total > MaxTotalBytes) throw new LayoutFormatException("The package expands to too much data.");
            string name = entry.FullName;
            if (name == "manifest.json") manifest = Read(entry);
            else if (name == "settings.json") settingsJson = Read(entry);
            else if (name.StartsWith("layouts/", StringComparison.Ordinal) && name.EndsWith(".layout.json", StringComparison.Ordinal) &&
                     ConfigStore.IsValidName(name["layouts/".Length..^".layout.json".Length]))
            {
                string layoutName = name["layouts/".Length..^".layout.json".Length];
                var doc = LayoutDocument.FromJson(Read(entry));
                doc.Name = layoutName;
                layouts[layoutName] = doc;
            }
            else throw new LayoutFormatException($"Unexpected entry '{name}' (only manifest.json, settings.json and layouts/<name>.layout.json are allowed).");
        }
        if (manifest is null) throw new LayoutFormatException("Not a LinuXSplit configuration package (no manifest).");
        using (var m = JsonDocument.Parse(manifest))
        {
            if (!m.RootElement.TryGetProperty("format", out var f) || f.GetString() != Format)
                throw new LayoutFormatException("Not a LinuXSplit configuration package.");
            if (m.RootElement.TryGetProperty("version", out var v) && v.GetInt32() > FormatVersion)
                throw new LayoutFormatException("The package format is newer than supported.");
        }

        AppSettings? settings = settingsJson is null ? null : AppSettings.FromJson(settingsJson);
        var changes = new List<string>();
        if (settings is not null)
        {
            var current = store.LoadSettings();
            using var a = JsonDocument.Parse(current.ToJson());
            using var b = JsonDocument.Parse(settings.ToJson());
            foreach (var p in b.RootElement.EnumerateObject())
                if (!a.RootElement.TryGetProperty(p.Name, out var old) || old.GetRawText() != p.Value.GetRawText()) changes.Add(p.Name);
        }
        var existing = store.ListLayouts().ToHashSet();
        var added = new List<string>(); var changed = new List<string>(); var unchanged = new List<string>();
        foreach (var (name, doc) in layouts.OrderBy(kv => kv.Key))
        {
            if (!existing.Contains(name)) added.Add(name);
            else if (store.LoadLayout(name).ToJson() == doc.ToJson()) unchanged.Add(name);
            else changed.Add(name);
        }
        return new ImportPreview(settings, changes, layouts, added, changed, unchanged);
    }

    /// <summary>Applies a preview. Machine-specific settings missing from the package keep their current values.</summary>
    public static void Apply(ImportPreview preview, ConfigStore store)
    {
        foreach (var (_, doc) in preview.Layouts) store.SaveLayout(doc, backup: true, reason: "before import");
        if (preview.Settings is { } imported)
        {
            var current = store.LoadSettings();
            if (File.Exists(store.SettingsPath))
                File.Copy(store.SettingsPath, Path.Combine(store.BackupsDir, $"settings@{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}@before-import.json"));
            if (imported.AutosplitterPath.Length == 0) imported.AutosplitterPath = current.AutosplitterPath;
            if (imported.AutosplitterBaseDir.Length == 0) imported.AutosplitterBaseDir = current.AutosplitterBaseDir;
            if (imported.KnownLiveSplitDirs.Count == 0) imported.KnownLiveSplitDirs = current.KnownLiveSplitDirs;
            if (imported.CurrentSplitsPath.Length == 0) imported.CurrentSplitsPath = current.CurrentSplitsPath;
            if (imported.RecentSplits.Count == 0) imported.RecentSplits = current.RecentSplits;
            if (imported.RecentLayoutFiles.Count == 0) imported.RecentLayoutFiles = current.RecentLayoutFiles;
            if (imported.ConfirmedSplitsFiles.Count == 0) imported.ConfirmedSplitsFiles = current.ConfirmedSplitsFiles;
            imported.Storage = current.Storage; // an imported package never switches this computer's splits storage
            store.SaveSettings(imported);
        }
    }
}
