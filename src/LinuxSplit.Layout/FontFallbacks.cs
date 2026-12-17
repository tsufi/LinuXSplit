namespace LinuxSplit.Layout;

/// <summary>
/// Font fallbacks for layouts made on other systems (mostly Windows fonts in LiveSplit layouts). A family is always
/// tried first; when it is not installed, metric-compatible or similar free fonts follow, then a generic family.
/// Used by the native renderer (Avalonia accepts comma-separated families) and by browser displays (CSS stacks).
/// </summary>
public static class FontFallbacks
{
    private static readonly Dictionary<string, string[]> Similar = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Segoe UI"] = ["Selawik", "Noto Sans", "Open Sans", "DejaVu Sans", "Liberation Sans"],
        ["Tahoma"] = ["DejaVu Sans", "Verdana", "Noto Sans", "Liberation Sans"],
        ["Verdana"] = ["DejaVu Sans", "Noto Sans", "Liberation Sans"],
        ["Arial"] = ["Liberation Sans", "Arimo", "Helvetica", "Noto Sans", "DejaVu Sans"],
        ["Helvetica"] = ["Liberation Sans", "Arimo", "Noto Sans", "DejaVu Sans"],
        ["Calibri"] = ["Carlito", "Noto Sans", "Liberation Sans", "DejaVu Sans"],
        ["Cambria"] = ["Caladea", "Noto Serif", "Liberation Serif", "DejaVu Serif"],
        ["Times New Roman"] = ["Liberation Serif", "Tinos", "Times", "Noto Serif", "DejaVu Serif"],
        ["Georgia"] = ["Gelasio", "Noto Serif", "Liberation Serif", "DejaVu Serif"],
        ["Century Gothic"] = ["URW Gothic", "TeX Gyre Adventor", "Avant Garde", "Questrial", "Noto Sans", "DejaVu Sans"],
        ["Trebuchet MS"] = ["Ubuntu", "Noto Sans", "DejaVu Sans"],
        ["Courier New"] = ["Liberation Mono", "Cousine", "Noto Sans Mono", "DejaVu Sans Mono"],
        ["Consolas"] = ["Inconsolata", "JetBrains Mono", "Noto Sans Mono", "DejaVu Sans Mono"],
        ["Lucida Console"] = ["DejaVu Sans Mono", "Noto Sans Mono", "Liberation Mono"],
        ["Comic Sans MS"] = ["Comic Neue", "Noto Sans"],
        ["Impact"] = ["Anton", "Oswald", "DejaVu Sans Condensed"],
    };

    private static readonly HashSet<string> Serif = new(StringComparer.OrdinalIgnoreCase) { "Times New Roman", "Georgia", "Cambria", "Times" };
    private static readonly HashSet<string> Mono = new(StringComparer.OrdinalIgnoreCase) { "Courier New", "Consolas", "Lucida Console" };

    /// <summary>The family followed by its fallbacks (empty list for an empty family).</summary>
    public static IReadOnlyList<string> For(string family)
    {
        family = family.Trim();
        if (family.Length == 0) return [];
        return Similar.TryGetValue(family, out var list) ? [family, .. list] : [family];
    }

    /// <summary>The generic CSS family that fits: serif, monospace or sans-serif.</summary>
    public static string Generic(string family) =>
        Serif.Contains(family.Trim()) ? "serif" : Mono.Contains(family.Trim()) ? "monospace" : "sans-serif";
}
