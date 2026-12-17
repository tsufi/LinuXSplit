using System.Text.Json;
using System.Text.RegularExpressions;
using LinuxSplit.Timing;

namespace LinuxSplit.Visual;

public sealed record ValidationIssue(bool IsError, string Message, string? RuleId = null)
{
    public override string ToString() => (IsError ? "Error: " : "Warning: ") + Message;
}

/// <summary>Checks a profile for broken data and for impossible or contradictory rules (used by the editor, export and import).</summary>
public static class ProfileValidator
{
    public const int MaxRules = 500, MaxDepth = 12, MaxChildren = 32, MaxAssets = 2000, MaxTextLength = 200;

    /// <summary>The phases in which an action can do anything (used when a rule does not restrict phases).</summary>
    public static IReadOnlyList<RunPhase> DefaultPhases(VisualAction action) => action switch
    {
        VisualAction.Start => [RunPhase.NotRunning],
        VisualAction.Reset => [RunPhase.Running, RunPhase.Paused, RunPhase.Ended],
        VisualAction.Resume => [RunPhase.Paused],
        VisualAction.Undo => [RunPhase.Running, RunPhase.Ended],
        VisualAction.None => [RunPhase.NotRunning, RunPhase.Running, RunPhase.Paused, RunPhase.Ended],
        _ => [RunPhase.Running],
    };

    public static List<ValidationIssue> Validate(VisualProfile p, int? segmentCount = null)
    {
        var issues = new List<ValidationIssue>();
        void Error(string m, string? r = null) => issues.Add(new(true, m, r));
        void Warn(string m, string? r = null) => issues.Add(new(false, m, r));
        var m = p.Manifest;
        if (m.Format != VisualFormat.Format) Error($"Unknown format '{m.Format}'.");
        if (m.FormatVersion is < 1 or > VisualFormat.Version) Error($"Unsupported format version {m.FormatVersion} (this LinuXSplit reads up to {VisualFormat.Version}).");
        if (!Storage.IsValidId(m.Id)) Error("Invalid autosplitter ID.");
        if (m.Name.Trim().Length == 0) Error("The autosplitter needs a name.");
        if (m.Name.Length > 120 || m.Game.Length > 200 || m.Category.Length > 200 || m.Description.Length > 20000) Error("A text field is too long.");
        if (m.Assets.Count > MaxAssets) Error($"Too many images (maximum {MaxAssets}).");
        var assetIds = new HashSet<string>();
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var a in m.Assets)
        {
            if (!Storage.IsValidId(a.Id)) Error($"Invalid image ID '{a.Id}'.");
            else if (!assetIds.Add(a.Id)) Error($"Duplicate image ID '{a.Id}'.");
            if (!AssetFileName(a.File)) Error($"Invalid image file name '{a.File}'.");
            else if (!files.Add(a.File)) Error($"Two images share the file '{a.File}'.");
        }
        if (p.Rules.Rules.Count > MaxRules) Error($"Too many rules (maximum {MaxRules}).");
        var ruleIds = new HashSet<string>();
        foreach (var r in p.Rules.Rules)
        {
            string label = r.Name.Length > 0 ? $"Rule '{r.Name}'" : $"Rule {r.Id}";
            if (!Storage.IsValidId(r.Id)) Error($"{label} has an invalid ID.", r.Id);
            else if (!ruleIds.Add(r.Id)) Error($"Duplicate rule ID '{r.Id}'.", r.Id);
            if (r.ConsecutiveFrames is < 1 or > 600) Error($"{label}: consecutive frames must be 1–600.", r.Id);
            if (r.DelayMs is < 0 or > 600_000 || r.CooldownMs is < 0 or > 3_600_000) Error($"{label}: delay or cooldown out of range.", r.Id);
            if (r.Edge == TriggerEdge.While && r.CooldownMs < 100 && r.Action != VisualAction.None)
                Error($"{label}: a 'while visible' trigger needs a cooldown of at least 100 ms, or it would act on every frame.", r.Id);
            var allowed = DefaultPhases(r.Action);
            if (r.Phases.Count > 0 && !r.Phases.Any(allowed.Contains))
                Error($"{label}: {r.Action} can never run in the selected timer phases ({string.Join(", ", r.Phases)}).", r.Id);
            if (r.Action == VisualAction.Start && r.Segments.Count > 0)
                Warn($"{label}: segment restrictions are ignored for Start (no segment is active before the run).", r.Id);
            if (r.Segments.Any(s => s < 0 || (segmentCount is { } n && s >= n)))
                Error($"{label}: refers to a split that does not exist.", r.Id);
            if (r.After.Contains(r.Id)) Error($"{label} requires itself to have fired first, so it can never fire.", r.Id);
            if (r.Action == VisualAction.Reset && r.Enabled && r.Repeatable && r.ConsecutiveFrames < 3)
                Warn($"{label}: resets are destructive; consider at least 3 consecutive frames.", r.Id);
            ValidateCondition(r.Condition, label, r.Id, assetIds, 0, Error, Warn);
            if (Contradicts(r.Condition)) Error($"{label}: its condition requires something and its opposite at the same time, so it can never be true.", r.Id);
        }
        foreach (var r in p.Rules.Rules)
            foreach (var a in r.After.Where(a => a != r.Id && !ruleIds.Contains(a)))
                Error($"Rule '{r.Name}' requires unknown rule '{a}'.", r.Id);
        if (HasCycle(p.Rules.Rules)) Error("Rules require each other in a cycle, so none of them can fire.");
        if (p.Settings.DetectionFps is < 1 or > 120) Error("Detection rate must be 1–120 frames per second.");
        if (p.Settings.AnalysisWidth is < 0 or > 7680) Error("Analysis width out of range.");
        if (!p.Rules.Rules.Any(r => r.Action == VisualAction.Start && p.RuleEnabled(r)) && p.Rules.Rules.Count > 0)
            Warn("No enabled rule starts the timer: start it manually.");
        return issues;
    }

    public static bool AssetFileName(string f) => Regex.IsMatch(f, "^[a-z0-9][a-z0-9-]{2,80}\\.png$");

    private static void ValidateCondition(Condition c, string label, string ruleId, HashSet<string> assets, int depth,
        Action<string, string?> error, Action<string, string?> warn)
    {
        if (depth > MaxDepth) { error($"{label}: conditions nested too deeply.", ruleId); return; }
        if (c.Children.Count > MaxChildren) error($"{label}: too many sub-conditions.", ruleId);
        if (c.IsLeaf)
        {
            if (!c.Region.IsValid) error($"{label}: the region must lie inside the frame and not be empty.", ruleId);
            if (c.Children.Count > 0) error($"{label}: a {c.Kind} check cannot have sub-conditions.", ruleId);
        }
        if (c.Threshold is < 0 or > 1 || double.IsNaN(c.Threshold)) error($"{label}: threshold must be between 0 and 1.", ruleId);
        switch (c.Kind)
        {
            case ConditionKind.Image:
                if (c.Assets.Count == 0) error($"{label}: choose at least one reference image.", ruleId);
                foreach (var a in c.Assets.Append(c.Mask).OfType<string>().Where(a => !assets.Contains(a)))
                    error($"{label}: reference image '{a}' is missing.", ruleId);
                if (c.Threshold < 0.5) warn($"{label}: a similarity below 50% matches almost anything.", ruleId);
                break;
            case ConditionKind.Black or ConditionKind.Brightness:
                if (c.Level is < 0 or > 1) error($"{label}: level must be between 0 and 1.", ruleId);
                break;
            case ConditionKind.Color:
                if (!TryParseColor(c.Color, out _)) error($"{label}: colour must be #RRGGBB.", ruleId);
                if (c.Tolerance is < 0 or > 255) error($"{label}: tolerance must be 0–255.", ruleId);
                break;
            case ConditionKind.ColorRange:
                if (c.HueMin is < 0 or > 360 || c.HueMax is < 0 or > 360 || c.SatMin > c.SatMax || c.ValMin > c.ValMax ||
                    c.SatMin < 0 || c.SatMax > 1 || c.ValMin < 0 || c.ValMax > 1)
                    error($"{label}: invalid colour range.", ruleId);
                break;
            case ConditionKind.Text:
                if (c.Text.Length is 0 or > MaxTextLength) error($"{label}: enter the text to look for (up to {MaxTextLength} characters).", ruleId);
                if (c.TextMatch == TextMatch.Regex)
                    try { _ = new Regex(c.Text, RegexOptions.None, TimeSpan.FromMilliseconds(50)); }
                    catch (ArgumentException) { error($"{label}: the text pattern is not a valid regular expression.", ruleId); }
                break;
            case ConditionKind.Fade:
                if (c.Frames is < 2 or > 120) error($"{label}: fades are measured over 2–120 frames.", ruleId);
                break;
            case ConditionKind.Not:
                if (c.Children.Count != 1) error($"{label}: NOT needs exactly one condition.", ruleId);
                break;
            case ConditionKind.All or ConditionKind.Any:
                if (c.Children.Count == 0) error($"{label}: {(c.Kind == ConditionKind.All ? "AND" : "OR")} needs at least one condition.", ruleId);
                break;
            case ConditionKind.Sequence:
                if (c.Children.Count < 2) error($"{label}: a sequence needs at least two steps.", ruleId);
                if (c.WithinMs < 0) error($"{label}: the time window cannot be negative.", ruleId);
                break;
        }
        foreach (var child in c.Children) ValidateCondition(child, label, ruleId, assets, depth + 1, error, warn);
    }

    /// <summary>AND that contains both X and NOT X (same check).</summary>
    public static bool Contradicts(Condition c)
    {
        if (c.Kind == ConditionKind.All)
        {
            var plain = c.Children.Where(x => x.Kind != ConditionKind.Not).Select(Key).ToHashSet();
            if (c.Children.Any(x => x.Kind == ConditionKind.Not && x.Children.Count == 1 && plain.Contains(Key(x.Children[0])))) return true;
        }
        if (c.Kind == ConditionKind.Not && c.Children is [{ Kind: ConditionKind.Not, Children: [var inner] }]) return Contradicts(inner);
        return c.Children.Any(Contradicts);
    }

    private static string Key(Condition c) => JsonSerializer.Serialize(c, VisualFormat.Json);

    private static bool HasCycle(List<VisualRule> rules)
    {
        var map = rules.GroupBy(r => r.Id).ToDictionary(g => g.Key, g => g.First().After);
        var state = new Dictionary<string, int>();
        bool Visit(string id)
        {
            if (state.TryGetValue(id, out int s)) return s == 1;
            state[id] = 1;
            if (map.TryGetValue(id, out var after) && after.Where(a => a != id).Any(Visit)) return true;
            state[id] = 2;
            return false;
        }
        return map.Keys.Any(Visit);
    }

    public static bool TryParseColor(string s, out (byte R, byte G, byte B) rgb)
    {
        rgb = default;
        if (s.Length != 7 || s[0] != '#' || !int.TryParse(s.AsSpan(1), System.Globalization.NumberStyles.HexNumber, null, out int v)) return false;
        rgb = ((byte)(v >> 16), (byte)(v >> 8), (byte)v);
        return true;
    }
}
