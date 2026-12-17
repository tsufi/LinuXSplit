using System.Text.Json;
using System.Text.Json.Serialization;
using LinuxSplit.Timing;

namespace LinuxSplit.Visual;

/// <summary>
/// The on-disk (and .lxsva) format of one visual autosplitter. Versioned from the first version (ROADMAP Phase 8):
/// <c>manifest.json</c> (identity, metadata, assets), <c>rules.json</c> (recognition rules), <c>settings.json</c>
/// (portable defaults), <c>references/</c> (PNG images). Machine-specific data (calibration, capture source, consent)
/// lives in <c>local/local.json</c> and is never exported.
/// </summary>
public static class VisualFormat
{
    public const string Format = "linuxsplit-visual-autosplitter";
    public const int Version = 1;
    public const string ManifestFile = "manifest.json", RulesFile = "rules.json", SettingsFile = "settings.json",
        ReferencesDir = "references", LocalDir = "local", LocalFile = "local.json";

    public static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        MaxDepth = 64,
    };
}

public enum SetupKind { Pc, Emulator, Console, Other }

public enum CaptureKind { Window, Monitor, Region, Device, Recording, ImageSequence }

/// <summary>Portable capture expectations (not a device): what the rules were made for.</summary>
public sealed class CaptureDefaults
{
    public CaptureKind PreferredSource { get; set; } = CaptureKind.Window;
    /// <summary>Resolution of the reference images (rules use normalized regions, so other sizes work too).</summary>
    public int BaseWidth { get; set; } = 1920;
    public int BaseHeight { get; set; } = 1080;
    public string AspectRatio { get; set; } = "16:9";
}

public sealed class AssetInfo
{
    public string Id { get; set; } = "";
    /// <summary>Display name (may repeat; renaming never breaks references, which use <see cref="Id"/>).</summary>
    public string Name { get; set; } = "";
    /// <summary>File name inside references/ (changes when the image is replaced; files are never edited in place).</summary>
    public string File { get; set; } = "";
    public int Width { get; set; }
    public int Height { get; set; }
    public string Sha256 { get; set; } = "";
    public DateTime Added { get; set; }
    /// <summary>import, capture, crop, duplicate or package.</summary>
    public string Source { get; set; } = "import";
    public List<string> Tags { get; set; } = [];
}

public sealed class ProfileManifest
{
    public string Format { get; set; } = VisualFormat.Format;
    public int FormatVersion { get; set; } = VisualFormat.Version;
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Game { get; set; } = "";
    public string Category { get; set; } = "";
    /// <summary>The game's platform as players name it (e.g. "PC", "PS2", "SNES").</summary>
    public string Platform { get; set; } = "";
    public SetupKind Setup { get; set; } = SetupKind.Pc;
    /// <summary>Emulator or capture setup notes (e.g. "RetroArch, 4x integer scale").</summary>
    public string SetupNotes { get; set; } = "";
    public string Description { get; set; } = "";
    public string Author { get; set; } = "";
    public string Version { get; set; } = "1.0.0";
    public string License { get; set; } = "";
    /// <summary>Who made the original (kept on duplicates and re-exports).</summary>
    public string Attribution { get; set; } = "";
    /// <summary>Operating systems this profile was tested on (informational).</summary>
    public List<string> CompatiblePlatforms { get; set; } = [];
    public CaptureDefaults Capture { get; set; } = new();
    public List<AssetInfo> Assets { get; set; } = [];
    /// <summary>The .lxsva package this was installed from (Phase 11), if any.</summary>
    public string? PackageId { get; set; }
    public string? PackageVersion { get; set; }
    public DateTime Created { get; set; }
    public DateTime Modified { get; set; }
}

// ---------------- Rules ----------------

public enum ConditionKind
{
    /// <summary>Region looks like one of the reference images (alternatives).</summary>
    Image,
    /// <summary>Region is (almost) black.</summary>
    Black,
    /// <summary>Mean brightness above/below a level.</summary>
    Brightness,
    /// <summary>Enough pixels close to a colour.</summary>
    Color,
    /// <summary>Enough pixels inside an HSV range.</summary>
    ColorRange,
    /// <summary>OCR text (local Tesseract) matches.</summary>
    Text,
    /// <summary>Region changed since the previous frame (scene change).</summary>
    RegionChange,
    /// <summary>Brightness trends towards black (fade out) or away from it (fade in) over several frames.</summary>
    Fade,
    All, Any, Not,
    /// <summary>Children become true in order, each within <see cref="Condition.WithinMs"/> of the previous.</summary>
    Sequence,
}

public enum Comparison { Above, Below }
/// <summary>
/// Pixels: per-pixel colour difference at 96/48/24 px (layout and detail; the default). Histogram: colour
/// distribution of the region (tolerates small misalignment, scaling filters and moving details, but not
/// rearranged layouts).
/// </summary>
public enum ImageMethod { Pixels, Histogram }
public enum TextMatch { Contains, Equals, Regex }
public enum FadeDirection { In, Out }

/// <summary>A condition tree node. Leaves read one normalized region of the frame.</summary>
public sealed class Condition
{
    public ConditionKind Kind { get; set; } = ConditionKind.Image;
    public NormRect Region { get; set; } = NormRect.Full;
    /// <summary>Image: alternative reference asset IDs (any one may match).</summary>
    public List<string> Assets { get; set; } = [];
    /// <summary>Image: optional mask asset (white = compared, black = ignored).</summary>
    public string? Mask { get; set; }
    /// <summary>Image: how regions are compared with reference images.</summary>
    public ImageMethod Method { get; set; } = ImageMethod.Pixels;
    /// <summary>Required similarity/fraction 0..1 (Image, Color, ColorRange, Black, RegionChange).</summary>
    public double Threshold { get; set; } = 0.9;
    /// <summary>Black: maximum brightness (0..1) counted as black. Brightness: the level.</summary>
    public double Level { get; set; } = 0.1;
    public Comparison Compare { get; set; } = Comparison.Above;
    /// <summary>Color: target colour as #RRGGBB and per-channel tolerance 0..255.</summary>
    public string Color { get; set; } = "#FFFFFF";
    public int Tolerance { get; set; } = 24;
    /// <summary>ColorRange: hue degrees (min may exceed max to wrap), saturation and value 0..1.</summary>
    public double HueMin { get; set; }
    public double HueMax { get; set; } = 360;
    public double SatMin { get; set; }
    public double SatMax { get; set; } = 1;
    public double ValMin { get; set; }
    public double ValMax { get; set; } = 1;
    public string Text { get; set; } = "";
    public TextMatch TextMatch { get; set; } = TextMatch.Contains;
    public bool CaseSensitive { get; set; }
    public FadeDirection Fade { get; set; } = FadeDirection.Out;
    /// <summary>Fade: frames over which the trend is measured.</summary>
    public int Frames { get; set; } = 6;
    public List<Condition> Children { get; set; } = [];
    /// <summary>Sequence: maximum time between steps (0 = unlimited).</summary>
    public int WithinMs { get; set; }

    public bool IsLeaf => Kind is not (ConditionKind.All or ConditionKind.Any or ConditionKind.Not or ConditionKind.Sequence);

    public IEnumerable<Condition> Walk()
    {
        yield return this;
        foreach (var c in Children) foreach (var d in c.Walk()) yield return d;
    }
}

public enum VisualAction
{
    None, Start, Split, Reset, Finish, Skip, Undo,
    /// <summary>Pauses the whole timer (real and game time).</summary>
    Pause, Resume,
    /// <summary>Load removal: pauses only game time; real time keeps running.</summary>
    PauseGameTime, ResumeGameTime,
}

public enum TriggerEdge
{
    /// <summary>When the condition becomes true (appearance).</summary>
    Becomes,
    /// <summary>When the condition stops being true (disappearance).</summary>
    Ends,
    /// <summary>Every confirmed frame while true; only sensible with a cooldown (repeatable triggers).</summary>
    While,
}

public sealed class VisualRule
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public bool Enabled { get; set; } = true;
    /// <summary>Optional group name for organising related rules.</summary>
    public string Group { get; set; } = "";
    public Condition Condition { get; set; } = new();
    public TriggerEdge Edge { get; set; } = TriggerEdge.Becomes;
    /// <summary>Frames the condition must hold (or be gone, for Ends) before it counts.</summary>
    public int ConsecutiveFrames { get; set; } = 2;
    /// <summary>Wait after confirmation before acting (the condition is not re-checked).</summary>
    public int DelayMs { get; set; }
    /// <summary>Minimum time between two actions of this rule.</summary>
    public int CooldownMs { get; set; } = 1000;
    /// <summary>false: fires once per run until reset. true: re-arms after the condition was false (or after the cooldown for While).</summary>
    public bool Repeatable { get; set; } = true;
    public VisualAction Action { get; set; } = VisualAction.Split;
    /// <summary>Timer phases in which the rule may act; empty = the phases where the action makes sense.</summary>
    public List<RunPhase> Phases { get; set; } = [];
    /// <summary>Split indices (0-based) in which the rule may act; empty = all.</summary>
    public List<int> Segments { get; set; } = [];
    /// <summary>Rule IDs that must already have fired in the current segment (required previous matches).</summary>
    public List<string> After { get; set; } = [];
}

public sealed class RuleSet
{
    public int FormatVersion { get; set; } = VisualFormat.Version;
    /// <summary>Evaluated in this order; the first rule that acts in a frame wins (one action per frame).</summary>
    public List<VisualRule> Rules { get; set; } = [];
}

/// <summary>Portable defaults shipped with the autosplitter.</summary>
public sealed class ProfileSettings
{
    public int FormatVersion { get; set; } = VisualFormat.Version;
    /// <summary>Recognition rate (frames per second analysed).</summary>
    public int DetectionFps { get; set; } = 30;
    /// <summary>Frames are scaled to this width before recognition (height keeps the aspect ratio); 0 = native.</summary>
    public int AnalysisWidth { get; set; } = 960;
    /// <summary>Author-defined options shown to the user (e.g. "split on every door").</summary>
    public Dictionary<string, bool> Options { get; set; } = [];
}

/// <summary>Adapts portable rules to one machine's capture (kept out of packages).</summary>
public sealed class Calibration
{
    /// <summary>Where the game picture sits inside the captured frame (letterbox/pillarbox/crop).</summary>
    public NormRect Content { get; set; } = NormRect.Full;
    /// <summary>Applied to every pixel before matching: v' = (v - 128) * Contrast + 128 + Brightness.</summary>
    public double Brightness { get; set; }
    public double Contrast { get; set; } = 1;
    /// <summary>Added to every similarity threshold (negative = more tolerant).</summary>
    public double ThresholdOffset { get; set; }
    /// <summary>
    /// Smoothing radius 0–3 applied to frame regions before matching: evens out capture noise, compression blocks
    /// and emulator filters (scanlines, CRT shaders) that the reference images do not have.
    /// </summary>
    public int Smoothing { get; set; }
    public bool IsIdentity => Content == NormRect.Full && Brightness == 0 && Contrast == 1 && ThresholdOffset == 0 && Smoothing == 0;
    public Calibration Copy() => (Calibration)MemberwiseClone();
}

/// <summary>Recognition load on this computer (overrides the profile's portable defaults).</summary>
public enum PerformanceMode
{
    /// <summary>Use the autosplitter's own detection rate and analysis size.</summary>
    Default,
    /// <summary>15 fps, 640 px: least CPU, slightly later triggers.</summary>
    Low,
    /// <summary>30 fps, 960 px.</summary>
    Balanced,
    /// <summary>60 fps, native size up to 1280 px: fastest triggers, most CPU.</summary>
    Responsive,
}

public sealed class CaptureSelection
{
    public CaptureKind Kind { get; set; } = CaptureKind.Window;
    /// <summary>Device path (/dev/videoN), recording file, image-sequence directory or X11 display.</summary>
    public string Target { get; set; } = "";
    /// <summary>Region of the source to capture (Region kind), normalized.</summary>
    public NormRect Area { get; set; } = NormRect.Full;
    public int Width { get; set; } = 1280;
    public int Height { get; set; } = 720;
    public int Fps { get; set; } = 30;
    /// <summary>Capture device input mode ("1920x1080@60:MJPG"; empty = the device's default).</summary>
    public string DeviceMode { get; set; } = "";
    /// <summary>Desktop portal restore token (lets the portal reuse the user's earlier choice).</summary>
    public string? RestoreToken { get; set; }
}

/// <summary>Machine-specific state: never exported.</summary>
public sealed class LocalSettings
{
    public Calibration Calibration { get; set; } = new();
    public CaptureSelection? Capture { get; set; }
    /// <summary>When the user explicitly allowed capture for this autosplitter (null = never).</summary>
    public DateTime? CaptureConsent { get; set; }
    /// <summary>Per-rule enable overrides made by this user (rule ID → enabled).</summary>
    public Dictionary<string, bool> RuleOverrides { get; set; } = [];
    /// <summary>Saved calibrations by name (e.g. "Capture card", "RetroArch CRT"); <see cref="Calibration"/> is the active one.</summary>
    public Dictionary<string, Calibration> CalibrationPresets { get; set; } = [];
    public string ActivePreset { get; set; } = "";
    public PerformanceMode Performance { get; set; } = PerformanceMode.Default;

    /// <summary>Detection rate and analysis width after the local performance mode.</summary>
    public (int Fps, int Width) Effective(ProfileSettings s) => Performance switch
    {
        PerformanceMode.Low => (Math.Min(s.DetectionFps, 15), 640),
        PerformanceMode.Balanced => (30, 960),
        PerformanceMode.Responsive => (60, 1280),
        _ => (s.DetectionFps, s.AnalysisWidth),
    };
}

/// <summary>A loaded profile (all four files).</summary>
public sealed class VisualProfile
{
    public ProfileManifest Manifest { get; set; } = new();
    public RuleSet Rules { get; set; } = new();
    public ProfileSettings Settings { get; set; } = new();
    public LocalSettings Local { get; set; } = new();
    public string Directory { get; set; } = "";

    public string Id => Manifest.Id;
    public AssetInfo? Asset(string id) => Manifest.Assets.FirstOrDefault(a => a.Id == id);

    /// <summary>Rules that reference each asset (usage information).</summary>
    public IReadOnlyList<VisualRule> RulesUsing(string assetId) =>
        Rules.Rules.Where(r => r.Condition.Walk().Any(c => c.Assets.Contains(assetId) || c.Mask == assetId)).ToList();

    public bool RuleEnabled(VisualRule r) => Local.RuleOverrides.TryGetValue(r.Id, out var on) ? on : r.Enabled;
}

public static class VisualProfileExtensions
{
    /// <summary>Deep copy (JSON round trip) — the recognition thread gets its own copy of edited rules.</summary>
    public static VisualProfile DeepClone(this VisualProfile p) => new()
    {
        Directory = p.Directory,
        Manifest = System.Text.Json.JsonSerializer.Deserialize<ProfileManifest>(System.Text.Json.JsonSerializer.Serialize(p.Manifest, VisualFormat.Json), VisualFormat.Json)!,
        Rules = System.Text.Json.JsonSerializer.Deserialize<RuleSet>(System.Text.Json.JsonSerializer.Serialize(p.Rules, VisualFormat.Json), VisualFormat.Json)!,
        Settings = System.Text.Json.JsonSerializer.Deserialize<ProfileSettings>(System.Text.Json.JsonSerializer.Serialize(p.Settings, VisualFormat.Json), VisualFormat.Json)!,
        Local = System.Text.Json.JsonSerializer.Deserialize<LocalSettings>(System.Text.Json.JsonSerializer.Serialize(p.Local, VisualFormat.Json), VisualFormat.Json)!,
    };
}
