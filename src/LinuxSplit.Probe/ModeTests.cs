using LinuxSplit.Configuration;
using R = LinuxSplit.Configuration.AutosplitterModeResolver;

/// <summary>Autosplitter Mode Manager resolution (Phase 6): precedence, engines, preference, offers.</summary>
internal static class ModeTests
{
    internal static int SelfTest()
    {
        int failures = 0;
        void Check(bool ok, string what)
        {
            if (ok) return;
            failures++;
            Console.Error.WriteLine("FAIL: modes: " + what);
        }
        AutosplitterCandidate C(string path, bool installed = true) => new(path, R.EngineOf(path), installed ? "installed" : "LiveSplit database", installed);
        var asl = C("/a/re9.asl");
        var wasm = C("/a/re9.wasm");
        var offer = C("https://example.org/x.wasm", installed: false);
        var s = new ModeSettings();

        var d = R.Resolve(s, "Resident Evil Requiem", "Any%", [asl, wasm, offer]);
        Check(d is { Requested: AutosplitterMode.Automatic, RequestedBy: "default", Engine: AutosplitterEngine.Wasm, NoCompatible: false } && d.Candidate == wasm && d.Offers.Count == 1,
            $"Automatic prefers an installed WebAssembly autosplitter ({d.Engine})");
        Check(R.Resolve(s, "RE", "", [asl, offer]) is { Engine: AutosplitterEngine.Asl } x && x.Candidate == asl, "Automatic falls back to ASL");
        var none = R.Resolve(s, "RE", "", [offer]);
        Check(none is { NoCompatible: true, Engine: AutosplitterEngine.None, Candidate: null } && none.Offers.Count == 1 && none.Reason.Contains("1 in the LiveSplit database"),
            "database entries are offered, never started");
        Check(R.Resolve(s, "", "", []) is { NoCompatible: true } e && e.Reason.Contains("No game"), "no game name: explained");

        s.Default = AutosplitterMode.Asl;
        Check(R.Resolve(s, "RE", "", [asl, wasm]).Candidate == asl, "ASL mode only runs ASL");
        s.Default = AutosplitterMode.Wasm;
        Check(R.Resolve(s, "RE", "", [asl]) is { NoCompatible: true } w && w.Reason.Contains("WebAssembly"), "WASM mode with only ASL installed: none compatible");

        s.Default = AutosplitterMode.Automatic;
        R.SetRule(s, "Resident Evil Requiem", "", AutosplitterMode.Manual);
        R.SetRule(s, "resident evil: requiem", "Any% NG", AutosplitterMode.Asl, "/a/re9.asl");
        Check(s.Rules.Count == 2, "rules are per game and per game+category (same game name normalised)");
        Check(R.Resolve(s, "Resident Evil Requiem", "Any%", [asl, wasm]) is { Requested: AutosplitterMode.Manual, RequestedBy: "game", Engine: AutosplitterEngine.None, NoCompatible: false },
            "a game rule overrides the default (manual: no engine, no dialog)");
        Check(R.Resolve(s, "RESIDENT EVIL REQUIEM", "any% ng", [asl, wasm]) is { RequestedBy: "game and category", Engine: AutosplitterEngine.Asl } r && r.Candidate == asl,
            "a game+category rule wins over the game rule; its chosen file is used");
        Check(R.Resolve(s, "Other Game", "", [asl]) is { RequestedBy: "default", Engine: AutosplitterEngine.Asl }, "other games use the default");
        R.SetRule(s, "Resident Evil Requiem", "", AutosplitterMode.Visual);
        Check(R.Resolve(s, "Resident Evil Requiem", "", [asl, wasm]) is { Engine: AutosplitterEngine.Visual, Candidate: null, NoCompatible: false } v && v.Reason.Contains("not available yet"),
            "Visual mode reserves the visual engine slot without recognition or capture");
        Check(s.Rules.Count(rr => rr.Category.Length == 0) == 1 && R.RemoveRule(s, "Resident Evil Requiem", "") && R.RuleFor(s, "Resident Evil Requiem", "") is null,
            "setting a rule replaces it; removing restores the default");
        // "Remember for this game and category" with no category must not become game-wide.
        R.SetRule(s, "Other", "", AutosplitterMode.Manual, categorySpecific: true);
        Check(R.RuleFor(s, "Other", "") is { Mode: AutosplitterMode.Manual, ForCategory: true } && R.RuleFor(s, "Other", "Glitchless") is null &&
              R.Resolve(s, "Other", "Glitchless", [asl]).RequestedBy == "default",
            "a category rule for an empty category applies only to that (empty) category");
        R.SetRule(s, "Other", "", AutosplitterMode.Visual, categorySpecific: false);
        Check(R.ExactRule(s, "Other", "", true)?.Mode == AutosplitterMode.Manual && R.ExactRule(s, "Other", "x", false)?.Mode == AutosplitterMode.Visual &&
              R.RuleFor(s, "Other", "x")?.Mode == AutosplitterMode.Visual && R.RuleFor(s, "Other", "")?.Mode == AutosplitterMode.Manual,
            "game-wide and empty-category rules coexist; the category rule wins for its category");
        var a = R.Resolve(s, "x", "", [asl]);
        Check(a.SameEngine(R.Resolve(s, "x", "", [asl])) && !a.SameEngine(R.Resolve(s, "x", "", [wasm])), "decisions compare by engine and file");
        var json = new AppSettings { Modes = s }.ToJson();
        var back = AppSettings.FromJson(json).Modes;
        Check(back.Rules.Count == s.Rules.Count && back.Rules[0].Mode == AutosplitterMode.Asl && json.Contains("\"asl\""), "mode settings persist (JSON)");
        Check(new AppSettings { Modes = s }.WithoutMachineSpecific().Modes.Rules.All(rr => rr.AutosplitterPath.Length == 0) && s.Rules.Any(rr => rr.AutosplitterPath.Length > 0),
            "exported configuration keeps modes but not file locations");
        if (failures > 0) return 3;
        Console.WriteLine("PASS: autosplitter modes (default/game/game+category precedence, Automatic WASM-then-ASL, ASL/WASM-only, Manual, Visual slot, offers, persistence).");
        return 0;
    }
}
