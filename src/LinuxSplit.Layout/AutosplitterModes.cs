namespace LinuxSplit.Configuration;

/// <summary>Which autosplitter engine the user wants (ROADMAP Phase 6).</summary>
public enum AutosplitterMode { Automatic, Asl, Wasm, Visual, Manual }

/// <summary>The engine that actually runs.</summary>
public enum AutosplitterEngine { None, Asl, Wasm, Visual }

/// <summary>A per-game (empty category = every category) or per-game-and-category mode override.</summary>
public sealed class ModeRule
{
    public string Game { get; set; } = "";
    public string Category { get; set; } = "";
    /// <summary>Applies only to <see cref="Category"/> (which may be empty: "no category"), not the whole game.</summary>
    public bool CategorySpecific { get; set; }
    public AutosplitterMode Mode { get; set; }

    /// <summary>A category rule (also older rules with a non-empty category).</summary>
    public bool ForCategory => CategorySpecific || Category.Length > 0;
    /// <summary>An autosplitter file chosen for this game (by the user or imported); empty = search installed ones.</summary>
    public string AutosplitterPath { get; set; } = "";
    /// <summary>Visual mode: the visual autosplitter chosen for this scope (empty = pick one for the game automatically).</summary>
    public string VisualProfileId { get; set; } = "";
}

/// <summary>Persisted mode selections: the global default and the overrides.</summary>
public sealed class ModeSettings
{
    public AutosplitterMode Default { get; set; } = AutosplitterMode.Automatic;
    public List<ModeRule> Rules { get; set; } = [];
    /// <summary>The pre-Phase-6 autosplitter path was turned into a rule for the run's game (once).</summary>
    public bool Migrated { get; set; }
    /// <summary>
    /// 2: Stop in the Autosplitter window no longer turns automatic starting off for good; settings saved before
    /// that may have it off only because of Stop, so it is turned back on once.
    /// </summary>
    public int Version { get; set; }
}

/// <summary>An autosplitter that could serve a game.</summary>
/// <param name="Origin">Human-readable source, e.g. "chosen for this game", "installed (github.com/x)", "LiveSplit database".</param>
/// <param name="Installed">False for database entries that are not installed (offered, never started automatically).</param>
public sealed record AutosplitterCandidate(string Path, AutosplitterEngine Engine, string Origin, bool Installed, string? EntryId = null);

/// <summary>The result of resolving the mode for a game/category.</summary>
/// <param name="RequestedBy">"default", "game" or "game and category".</param>
/// <param name="Candidate">The autosplitter to run (ASL/WASM), or null.</param>
/// <param name="NoCompatible">ASL/WASM/Automatic found nothing runnable: offer the no-autosplitter choices.</param>
/// <param name="Offers">Not-installed database entries that would fit (for the dialog).</param>
public sealed record ModeDecision(
    AutosplitterMode Requested, string RequestedBy, AutosplitterEngine Engine, AutosplitterCandidate? Candidate,
    string Reason, bool NoCompatible, IReadOnlyList<AutosplitterCandidate> Offers)
{
    /// <summary>Same engine and file (switching would not change anything).</summary>
    public bool SameEngine(ModeDecision? other) =>
        other is not null && other.Engine == Engine && other.Candidate?.Path == Candidate?.Path;
}

/// <summary>
/// Resolves the effective autosplitter engine (pure; the desktop app gathers candidates and applies the decision):
/// <list type="bullet">
/// <item>Mode: a game-and-category rule, else a game rule (empty category), else the global default.</item>
/// <item>Manual: no engine. Visual: the visual engine slot (no recognition yet; nothing is captured).</item>
/// <item>ASL / WASM / Automatic: the rule's chosen file if it exists and fits, else installed autosplitters for the
/// game. Automatic prefers WebAssembly (sandboxed) over ASL. Database entries that are not installed are only
/// offered, never started.</item>
/// </list>
/// </summary>
public static class AutosplitterModeResolver
{
    public static string Normalize(string s) => new(s.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

    public static bool SameGame(string a, string b) => Normalize(a) is { Length: > 0 } x && x == Normalize(b);

    public static AutosplitterEngine EngineOf(string path) =>
        path.EndsWith(".wasm", StringComparison.OrdinalIgnoreCase) ? AutosplitterEngine.Wasm
        : path.EndsWith(".asl", StringComparison.OrdinalIgnoreCase) ? AutosplitterEngine.Asl
        : AutosplitterEngine.None;

    public static ModeRule? RuleFor(ModeSettings settings, string game, string category) =>
        settings.Rules.FirstOrDefault(r => SameGame(r.Game, game) && r.ForCategory && Normalize(r.Category) == Normalize(category))
        ?? settings.Rules.FirstOrDefault(r => SameGame(r.Game, game) && !r.ForCategory);

    /// <summary>The rule stored exactly for this scope (game-wide, or this category), not a fallback.</summary>
    public static ModeRule? ExactRule(ModeSettings settings, string game, string category, bool categorySpecific) =>
        settings.Rules.FirstOrDefault(r => Matches(r, game, category, categorySpecific));

    private static bool Matches(ModeRule r, string game, string category, bool categorySpecific) =>
        SameGame(r.Game, game) && r.ForCategory == categorySpecific && (!categorySpecific || Normalize(r.Category) == Normalize(category));

    /// <summary>
    /// Adds or replaces a rule: game-wide (<paramref name="categorySpecific"/> false; the category is ignored) or for
    /// exactly this category, which may be empty ("no category").
    /// </summary>
    public static ModeRule SetRule(ModeSettings settings, string game, string category, AutosplitterMode mode, string path = "", bool? categorySpecific = null)
    {
        bool specific = categorySpecific ?? category.Trim().Length > 0;
        settings.Rules.RemoveAll(r => Matches(r, game, category, specific));
        var rule = new ModeRule
        {
            Game = game.Trim(), Category = specific ? category.Trim() : "", CategorySpecific = specific, Mode = mode, AutosplitterPath = path,
        };
        settings.Rules.Add(rule);
        return rule;
    }

    public static bool RemoveRule(ModeSettings settings, string game, string category, bool? categorySpecific = null) =>
        settings.Rules.RemoveAll(r => Matches(r, game, category, categorySpecific ?? category.Trim().Length > 0)) > 0;

    public static string Describe(AutosplitterMode mode) => mode switch
    {
        AutosplitterMode.Automatic => "Automatic",
        AutosplitterMode.Asl => "ASL",
        AutosplitterMode.Wasm => "WebAssembly",
        AutosplitterMode.Visual => "Visual",
        _ => "Manual",
    };

    public static ModeDecision Resolve(ModeSettings settings, string game, string category, IEnumerable<AutosplitterCandidate> candidates)
    {
        var rule = RuleFor(settings, game, category);
        var mode = rule?.Mode ?? settings.Default;
        string by = rule is null ? "default" : rule.ForCategory ? "game and category" : "game";
        switch (mode)
        {
            case AutosplitterMode.Manual:
                return new(mode, by, AutosplitterEngine.None, null, "Manual mode: the timer is controlled by hotkeys and menus only.", false, []);
            case AutosplitterMode.Visual:
                return new(mode, by, AutosplitterEngine.Visual, null,
                    "Visual mode: image and text recognition is not available yet (planned). Nothing is captured; time manually.", false, []);
        }
        bool Fits(AutosplitterEngine e) => mode switch
        {
            AutosplitterMode.Asl => e == AutosplitterEngine.Asl,
            AutosplitterMode.Wasm => e == AutosplitterEngine.Wasm,
            _ => e is AutosplitterEngine.Asl or AutosplitterEngine.Wasm,
        };
        var list = candidates.Where(c => Fits(c.Engine)).ToList();
        var chosen = rule is { AutosplitterPath.Length: > 0 } && Fits(EngineOf(rule.AutosplitterPath))
            ? list.FirstOrDefault(c => c.Installed && c.Path == rule.AutosplitterPath)
            : null;
        chosen ??= list.Where(c => c.Installed)
            .OrderBy(c => mode == AutosplitterMode.Automatic && c.Engine == AutosplitterEngine.Wasm ? 0 : 1)
            .FirstOrDefault();
        var offers = list.Where(c => !c.Installed).ToList();
        string what = mode == AutosplitterMode.Automatic ? "autosplitter" : $"{Describe(mode)} autosplitter";
        if (chosen is null)
            return new(mode, by, AutosplitterEngine.None, null,
                game.Trim().Length == 0 ? $"No game is set in the splits, so no {what} can be chosen."
                : $"No installed {what} for {game}" + (offers.Count > 0 ? $" ({offers.Count} in the LiveSplit database)." : "."),
                true, offers);
        return new(mode, by, chosen.Engine, chosen, $"{Path.GetFileName(chosen.Path)} ({chosen.Origin})", false, offers);
    }
}
