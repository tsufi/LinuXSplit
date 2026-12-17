namespace LinuxSplit.Layout;

/// <summary>A group of consecutive segments. <see cref="IsGroup"/> is false for a standalone split.</summary>
public sealed record SplitSection(int Index, string Name, int First, int Last, bool IsGroup)
{
    public bool Contains(int segment) => segment >= First && segment <= Last;
}

/// <summary>
/// LiveSplit's subsplit naming convention, used purely for display:
/// <list type="bullet">
/// <item><c>-Name</c> is a subsplit inside the current section.</item>
/// <item><c>{Section}Name</c> is the last segment of a section and names it.</item>
/// <item>A plain name is a standalone split, or ends a section of preceding subsplits.</item>
/// </list>
/// The stored names are never changed, so segment indexes, timing, history and autosplitters are unaffected.
/// </summary>
public static class Subsplits
{
    public static bool IsSubsplit(string name) => name.StartsWith('-');

    /// <summary>The section name in a leading <c>{…}</c>, or null.</summary>
    public static string? SectionName(string name)
    {
        if (!name.StartsWith('{')) return null;
        int close = name.IndexOf('}');
        return close > 0 ? name[1..close].Trim() : null;
    }

    /// <summary>The name to show: without the leading '-' or <c>{Section}</c>, trimmed.</summary>
    public static string DisplayName(string name) => RawName(name).Trim();

    /// <summary>The name after the notation, exactly as stored (e.g. " Escape" in "{X} Escape").</summary>
    public static string RawName(string name)
    {
        if (IsSubsplit(name)) return name[1..];
        if (SectionName(name) is not null) return name[(name.IndexOf('}') + 1)..];
        return name;
    }

    /// <summary>Groups segment names into sections in order (every segment belongs to exactly one section).</summary>
    public static IReadOnlyList<SplitSection> Parse(IReadOnlyList<string> names)
    {
        var sections = new List<SplitSection>();
        int start = 0;
        for (int i = 0; i < names.Count; i++)
        {
            bool last = i == names.Count - 1;
            if (IsSubsplit(names[i]) && !last) continue;
            bool group = i > start || SectionName(names[i]) is not null;
            string title = SectionName(names[i]) is { Length: > 0 } s ? s : DisplayName(names[i]);
            sections.Add(new SplitSection(sections.Count, title, start, i, group));
            start = i + 1;
        }
        return sections;
    }

    /// <summary>True when any name uses the convention.</summary>
    public static bool UsesSubsplits(IEnumerable<string> names) => names.Any(n => IsSubsplit(n) || SectionName(n) is not null);

    /// <summary>For the splits editor: (display name, group name or "") per segment.</summary>
    public static IReadOnlyList<(string Name, string Group)> Decode(IReadOnlyList<string> names)
    {
        var result = new List<(string, string)>();
        foreach (var s in Parse(names))
            for (int i = s.First; i <= s.Last; i++)
                result.Add((RawName(names[i]), s.IsGroup ? s.Name : ""));
        return result;
    }

    /// <summary>
    /// For the splits editor: consecutive segments with the same non-empty group become a section
    /// ("-Name" … "{Group}Name"); ungrouped segments stay plain. Decode then Encode reproduces conventional names.
    /// </summary>
    public static IReadOnlyList<string> Encode(IReadOnlyList<(string Name, string Group)> rows)
    {
        var names = new List<string>();
        for (int i = 0; i < rows.Count; i++)
        {
            string name = rows[i].Name, group = rows[i].Group.Trim();
            bool lastOfGroup = group.Length > 0 && (i == rows.Count - 1 || rows[i + 1].Group.Trim() != group);
            bool firstOfGroup = group.Length > 0 && (i == 0 || rows[i - 1].Group.Trim() != group);
            // A plain name after subsplits also closes a section (LiveSplit names it after that segment).
            bool plainCloser = lastOfGroup && !firstOfGroup && name.Trim() == group && !name.StartsWith('{');
            names.Add(group.Length == 0 ? name.TrimStart('-') : plainCloser ? name : lastOfGroup ? $"{{{group}}}{name}" : "-" + name);
        }
        return names;
    }
}
