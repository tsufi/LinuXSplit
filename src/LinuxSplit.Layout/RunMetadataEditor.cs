using System.Xml;
using System.Xml.Linq;

namespace LinuxSplit.Layout;

/// <summary>One named metadata value (a speedrun variable or a custom variable).</summary>
public sealed record MetadataVariable(string Name, string Value);

/// <summary>
/// Editable view of a splits file's LiveSplit <c>&lt;Metadata&gt;</c> element: run id, platform, emulator flag, region,
/// variables and custom variables. Applying the values back keeps everything else in the original element (unknown
/// elements and attributes, element order), so files round-trip through LiveSplit and later versions unchanged.
/// No online service is involved: all values are plain text.
/// </summary>
public sealed record RunMetadataValues(
    string RunId,
    string Platform,
    bool UsesEmulator,
    string Region,
    IReadOnlyList<MetadataVariable> Variables,
    IReadOnlyList<MetadataVariable> CustomVariables)
{
    public static readonly RunMetadataValues Empty = new("", "", false, "", [], []);

    /// <summary>Reads the values from metadata XML (null or invalid XML gives empty values).</summary>
    public static RunMetadataValues Parse(string? xml)
    {
        var root = Load(xml);
        if (root is null) return Empty;
        return new RunMetadataValues(
            ((string?)root.Element("Run")?.Attribute("id") ?? "").Trim(),
            ((string?)root.Element("Platform") ?? "").Trim(),
            string.Equals((string?)root.Element("Platform")?.Attribute("usesEmulator"), "True", StringComparison.OrdinalIgnoreCase),
            ((string?)root.Element("Region") ?? "").Trim(),
            Read(root.Element("Variables")),
            Read(root.Element("CustomVariables")));
    }

    /// <summary>
    /// Returns <paramref name="originalXml"/> with these values applied. Unknown content is preserved. An invalid or
    /// missing original produces a fresh element in LiveSplit's layout.
    /// </summary>
    public string Apply(string? originalXml)
    {
        var root = Load(originalXml) ?? new XElement("Metadata");
        Set(root, "Run", null, e => e.SetAttributeValue("id", RunId.Trim()), first: true);
        Set(root, "Platform", "Run", e =>
        {
            SetText(e, Platform.Trim());
            e.SetAttributeValue("usesEmulator", UsesEmulator ? "True" : "False");
        });
        Set(root, "Region", "Platform", e => SetText(e, Region.Trim()));
        WriteList(root, "Variables", "Region", Variables);
        // LiveSplit writes the element even when empty; keep files without it unchanged when nothing is set.
        if (CustomVariables.Count > 0 || root.Element("CustomVariables") is not null)
            WriteList(root, "CustomVariables", "Variables", CustomVariables);
        return root.ToString(SaveOptions.DisableFormatting);
    }

    /// <summary>Problems that would make the metadata ambiguous (blank or duplicate variable names).</summary>
    public string? Validate()
    {
        foreach (var (label, list) in new[] { ("variable", Variables), ("custom variable", CustomVariables) })
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var v in list)
            {
                string name = v.Name.Trim();
                if (name.Length == 0) return $"Every {label} needs a name.";
                if (!seen.Add(name)) return $"The {label} name \"{name}\" is used twice.";
                if (!IsXmlText(name) || !IsXmlText(v.Value)) return $"The {label} \"{name}\" contains characters that cannot be saved.";
            }
        }
        foreach (var text in new[] { RunId, Platform, Region })
            if (!IsXmlText(text)) return "A metadata value contains characters that cannot be saved.";
        return null;
    }

    private static bool IsXmlText(string s)
    {
        try { XmlConvert.VerifyXmlChars(s); return true; }
        catch (XmlException) { return false; }
    }

    private static XElement? Load(string? xml)
    {
        if (string.IsNullOrWhiteSpace(xml)) return null;
        try
        {
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
            using var reader = XmlReader.Create(new StringReader(xml), settings);
            var root = XElement.Load(reader, LoadOptions.PreserveWhitespace);
            return root.Name.LocalName == "Metadata" ? root : null;
        }
        catch (XmlException) { return null; }
    }

    private static List<MetadataVariable> Read(XElement? list) =>
        list is null ? [] : [.. list.Elements("Variable").Select(v => new MetadataVariable(((string?)v.Attribute("name") ?? "").Trim(), v.Value))];

    private static void Set(XElement root, string name, string? after, Action<XElement> update, bool first = false)
    {
        var e = root.Element(name);
        if (e is null)
        {
            e = new XElement(name);
            if (first) root.AddFirst(e);
            else if (after is not null && root.Element(after) is { } prev) prev.AddAfterSelf(e);
            else root.Add(e);
        }
        update(e);
    }

    /// <summary>Replaces the text nodes of an element, keeping its attributes and any child elements.</summary>
    private static void SetText(XElement e, string text)
    {
        foreach (var t in e.Nodes().OfType<XText>().ToList()) t.Remove();
        if (text.Length > 0) e.AddFirst(new XText(text));
    }

    private static void WriteList(XElement root, string name, string after, IReadOnlyList<MetadataVariable> values)
    {
        Set(root, name, after, list =>
        {
            // Keep unknown attributes on existing entries with the same name.
            var old = list.Elements("Variable").GroupBy(v => ((string?)v.Attribute("name") ?? "").Trim())
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
            list.Elements("Variable").Remove();
            foreach (var v in values)
            {
                string key = v.Name.Trim();
                var entry = old.TryGetValue(key, out var existing) ? new XElement(existing) : new XElement("Variable");
                entry.SetAttributeValue("name", key);
                SetText(entry, v.Value);
                list.Add(entry);
            }
        });
    }
}
