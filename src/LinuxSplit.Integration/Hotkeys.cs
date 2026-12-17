namespace LinuxSplit.Integration;

/// <summary>Actions that can be bound to hotkeys (in-window and global).</summary>
public enum HotkeyAction
{
    SplitOrStart, Reset, UndoSplit, SkipSplit, TogglePause, PreviousComparison, NextComparison, ToggleTimingMethod,
    ToggleAlwaysOnTop, ToggleGlobalHotkeys,
    CounterIncrement, CounterDecrement, CounterReset,
    // Windows (unbound by default).
    SwitchSplits, OpenGameLibrary, OpenRunHistory, OpenRunAnalytics,
    PracticeStart, PracticeRestart, PracticeEnd, PracticeNextSection, PracticePreviousSection,
}

[Flags]
public enum HotkeyModifiers { None = 0, Ctrl = 1, Shift = 2, Alt = 4, Super = 8 }

/// <summary>
/// A key with modifiers, written like "Ctrl+Shift+NumPad1". Key names are LinuXSplit's (the same as the desktop
/// toolkit's: A–Z, D0–D9, F1–F24, NumPad0–9, Add, Subtract, …). Platform backends translate them: X11/portal keysym
/// names (<see cref="Keysym"/>, <see cref="PortalTrigger"/>), later Windows virtual keys.
/// </summary>
public readonly record struct HotkeyBinding(HotkeyModifiers Modifiers, string Key)
{
    private static readonly Dictionary<string, string> Keysyms = BuildKeysyms();

    private static Dictionary<string, string> BuildKeysyms()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (char c = 'A'; c <= 'Z'; c++) map[c.ToString()] = char.ToLowerInvariant(c).ToString();
        for (int i = 0; i <= 9; i++) { map[$"D{i}"] = i.ToString(); map[$"NumPad{i}"] = $"KP_{i}"; }
        for (int i = 1; i <= 24; i++) map[$"F{i}"] = $"F{i}";
        foreach (var (name, sym) in new[]
                 {
                     ("Add", "KP_Add"), ("Subtract", "KP_Subtract"), ("Multiply", "KP_Multiply"), ("Divide", "KP_Divide"), ("Decimal", "KP_Decimal"),
                     ("Space", "space"), ("Enter", "Return"), ("Tab", "Tab"), ("Escape", "Escape"), ("Back", "BackSpace"), ("Insert", "Insert"),
                     ("Delete", "Delete"), ("Home", "Home"), ("End", "End"), ("PageUp", "Prior"), ("PageDown", "Next"), ("Left", "Left"),
                     ("Right", "Right"), ("Up", "Up"), ("Down", "Down"), ("Pause", "Pause"), ("Scroll", "Scroll_Lock"), ("PrintScreen", "Print"),
                     ("OemMinus", "minus"), ("OemPlus", "equal"), ("OemComma", "comma"), ("OemPeriod", "period"),
                 })
            map[name] = sym;
        return map;
    }

    /// <summary>Accepted key names (for the editor).</summary>
    public static IReadOnlyCollection<string> KeyNames => Keysyms.Keys;

    /// <summary>Aliases people type (and older settings): "Num1", "Numpad1", "1", "Return", "Plus".</summary>
    private static string Canonical(string key)
    {
        key = key.Trim();
        if (key.Length == 1 && char.IsAsciiDigit(key[0])) return "D" + key;
        if (key.Length == 1 && char.IsAsciiLetter(key[0])) return key.ToUpperInvariant();
        string lower = key.ToLowerInvariant();
        if ((lower.StartsWith("num") || lower.StartsWith("kp")) && key.Length > 0 && char.IsAsciiDigit(key[^1])) return "NumPad" + key[^1];
        string? alias = lower switch
        {
            "return" => "Enter", "esc" => "Escape", "backspace" => "Back", "del" => "Delete", "ins" => "Insert", "pgup" or "prior" => "PageUp",
            "pgdn" or "next" => "PageDown", "plus" or "numpadadd" or "kp_add" => "Add", "minus" or "numpadsubtract" or "kp_subtract" => "Subtract",
            "numpadmultiply" or "kp_multiply" => "Multiply", "numpaddivide" or "kp_divide" => "Divide", "numpaddecimal" or "kp_decimal" => "Decimal",
            _ => null,
        };
        if (alias is not null) return alias;
        return Keysyms.Keys.FirstOrDefault(k => k.Equals(key, StringComparison.OrdinalIgnoreCase)) ?? key;
    }

    public static bool TryParse(string? text, out HotkeyBinding binding)
    {
        binding = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var parts = text.Split('+', StringSplitOptions.TrimEntries);
        // "Ctrl++" is not supported; a trailing empty part is invalid.
        if (parts.Any(p => p.Length == 0)) return false;
        var mods = HotkeyModifiers.None;
        foreach (string m in parts[..^1])
        {
            var mod = m.ToLowerInvariant() switch
            {
                "ctrl" or "control" => HotkeyModifiers.Ctrl, "shift" => HotkeyModifiers.Shift, "alt" => HotkeyModifiers.Alt,
                "super" or "meta" or "win" or "logo" => HotkeyModifiers.Super, _ => (HotkeyModifiers?)null,
            };
            if (mod is null || mods.HasFlag(mod.Value)) return false;
            mods |= mod.Value;
        }
        string key = Canonical(parts[^1]);
        if (!Keysyms.ContainsKey(key)) return false;
        binding = new HotkeyBinding(mods, key);
        return true;
    }

    public override string ToString()
    {
        var parts = new List<string>();
        if (Modifiers.HasFlag(HotkeyModifiers.Ctrl)) parts.Add("Ctrl");
        if (Modifiers.HasFlag(HotkeyModifiers.Shift)) parts.Add("Shift");
        if (Modifiers.HasFlag(HotkeyModifiers.Alt)) parts.Add("Alt");
        if (Modifiers.HasFlag(HotkeyModifiers.Super)) parts.Add("Super");
        parts.Add(Key);
        return string.Join("+", parts);
    }

    /// <summary>The X11/xkb keysym name ("KP_1", "a", "F1").</summary>
    public string Keysym => Keysyms[Key];

    public bool IsNumPad => Keysym.StartsWith("KP_", StringComparison.Ordinal);

    /// <summary>The trigger in the XDG shortcuts format the GlobalShortcuts portal expects: "CTRL+SHIFT+KP_1".</summary>
    public string PortalTrigger
    {
        get
        {
            var mods = Modifiers;
            return string.Join("+", new[] { (HotkeyModifiers.Ctrl, "CTRL"), (HotkeyModifiers.Alt, "ALT"), (HotkeyModifiers.Shift, "SHIFT"), (HotkeyModifiers.Super, "LOGO") }
                .Where(m => mods.HasFlag(m.Item1)).Select(m => m.Item2).Append(Keysym));
        }
    }
}

/// <summary>Global hotkey bindings: parsing, defaults and conflicts.</summary>
public static class HotkeyBindings
{
    /// <summary>LiveSplit's global hotkey defaults (numpad keys); toggles are unbound.</summary>
    public static Dictionary<string, string> GlobalDefaults() => new()
    {
        [nameof(HotkeyAction.SplitOrStart)] = "NumPad1", [nameof(HotkeyAction.Reset)] = "NumPad3", [nameof(HotkeyAction.UndoSplit)] = "NumPad8",
        [nameof(HotkeyAction.SkipSplit)] = "NumPad2", [nameof(HotkeyAction.TogglePause)] = "", [nameof(HotkeyAction.PreviousComparison)] = "NumPad4",
        [nameof(HotkeyAction.NextComparison)] = "NumPad6", [nameof(HotkeyAction.ToggleTimingMethod)] = "", [nameof(HotkeyAction.ToggleAlwaysOnTop)] = "",
        [nameof(HotkeyAction.ToggleGlobalHotkeys)] = "",
        [nameof(HotkeyAction.CounterIncrement)] = "", [nameof(HotkeyAction.CounterDecrement)] = "", [nameof(HotkeyAction.CounterReset)] = "",
        [nameof(HotkeyAction.SwitchSplits)] = "", [nameof(HotkeyAction.OpenGameLibrary)] = "", [nameof(HotkeyAction.OpenRunHistory)] = "",
        [nameof(HotkeyAction.OpenRunAnalytics)] = "",
        [nameof(HotkeyAction.PracticeStart)] = "", [nameof(HotkeyAction.PracticeRestart)] = "", [nameof(HotkeyAction.PracticeEnd)] = "",
        [nameof(HotkeyAction.PracticeNextSection)] = "", [nameof(HotkeyAction.PracticePreviousSection)] = "",
    };

    public sealed record Problem(string Message, IReadOnlyList<HotkeyAction> Actions);

    /// <summary>
    /// Parses the bindings of known actions (empty = unbound). Returns the valid bindings and the problems: unknown
    /// actions or keys, and keys bound to more than one action (none of those actions is registered then).
    /// </summary>
    public static (Dictionary<HotkeyAction, HotkeyBinding> Bindings, List<Problem> Problems) Parse(IReadOnlyDictionary<string, string> settings)
    {
        var parsed = new Dictionary<HotkeyAction, HotkeyBinding>();
        var problems = new List<Problem>();
        foreach (var (name, text) in settings)
        {
            if (!Enum.TryParse(name, out HotkeyAction action)) { problems.Add(new($"Unknown action '{name}'.", [])); continue; }
            if (string.IsNullOrWhiteSpace(text)) continue;
            if (!HotkeyBinding.TryParse(text, out var binding)) { problems.Add(new($"'{text}' for {Describe(action)} is not a valid key (examples: NumPad1, F5, Ctrl+Shift+S).", [action])); continue; }
            parsed[action] = binding;
        }
        foreach (var group in parsed.GroupBy(p => p.Value).Where(g => g.Count() > 1))
        {
            var actions = group.Select(g => g.Key).Order().ToList();
            problems.Add(new($"{group.Key} is bound to {string.Join(" and ", actions.Select(Describe))}; change one of them.", actions));
            foreach (var a in actions) parsed.Remove(a);
        }
        return (parsed, problems);
    }

    public static string Describe(HotkeyAction a) => a switch
    {
        HotkeyAction.SplitOrStart => "Start / Split", HotkeyAction.Reset => "Reset", HotkeyAction.UndoSplit => "Undo split",
        HotkeyAction.SkipSplit => "Skip split", HotkeyAction.TogglePause => "Pause / Resume", HotkeyAction.PreviousComparison => "Previous comparison",
        HotkeyAction.NextComparison => "Next comparison", HotkeyAction.ToggleTimingMethod => "Toggle timing method",
        HotkeyAction.ToggleAlwaysOnTop => "Toggle always on top", HotkeyAction.ToggleGlobalHotkeys => "Toggle global hotkeys",
        HotkeyAction.CounterIncrement => "Counter: increase", HotkeyAction.CounterDecrement => "Counter: decrease", HotkeyAction.CounterReset => "Counter: reset",
        HotkeyAction.SwitchSplits => "Switch splits…", HotkeyAction.OpenGameLibrary => "Open Game Library", HotkeyAction.OpenRunHistory => "Open Run History",
        HotkeyAction.OpenRunAnalytics => "Open Run Analytics",
        HotkeyAction.PracticeStart => "Practice: open Practice Mode", HotkeyAction.PracticeRestart => "Practice: restart the section",
        HotkeyAction.PracticeEnd => "Practice: end Practice Mode", HotkeyAction.PracticeNextSection => "Practice: next section",
        HotkeyAction.PracticePreviousSection => "Practice: previous section",
        _ => a.ToString(),
    };
}

/// <summary>
/// Turns key presses from any backend into actions, once per physical press: a held key (auto-repeat) fires only
/// when it was released in between. Backends without release events get a minimum interval instead.
/// Thread-safe; the clock is injectable for tests.
/// </summary>
public sealed class HotkeyDispatcher(Func<TimeSpan> clock)
{
    private readonly object _lock = new();
    private readonly HashSet<string> _down = [];
    private readonly Dictionary<HotkeyAction, TimeSpan> _last = [];

    /// <summary>Minimum time between two triggers of one action (also covers backends without release events).</summary>
    public TimeSpan MinInterval { get; set; } = TimeSpan.FromMilliseconds(150);

    public HotkeyDispatcher() : this(() => System.Diagnostics.Stopwatch.GetElapsedTime(0)) { }

    /// <summary>A key went down. True when the action should run (not a repeat of a held key, not too soon).</summary>
    public bool Press(string keyId, HotkeyAction action)
    {
        lock (_lock)
        {
            if (!_down.Add(keyId)) return false; // still held: auto-repeat
            var now = clock();
            if (_last.TryGetValue(action, out var at) && now - at < MinInterval) return false;
            _last[action] = now;
            return true;
        }
    }

    public void Release(string keyId)
    {
        lock (_lock) _down.Remove(keyId);
    }

    /// <summary>Backends that only report activations: the press counts as released right away (interval still applies).</summary>
    public bool Trigger(string keyId, HotkeyAction action)
    {
        bool fire = Press(keyId, action);
        Release(keyId);
        return fire;
    }

    public void Reset()
    {
        lock (_lock) { _down.Clear(); _last.Clear(); }
    }
}
