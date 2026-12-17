using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using LinuxSplit.Layout;
using LinuxSplit.Timing;

namespace LinuxSplit.Configuration;

/// <summary>What an import kept, approximated or could not use. Nothing is dropped silently.</summary>
public sealed record ImportReport(string Format, string Version, IReadOnlyList<string> Notes, IReadOnlyList<string> Warnings)
{
    public string Describe() =>
        $"{Format} {Version}\n" + string.Join("\n", Notes.Select(n => "• " + n).Concat(Warnings.Select(w => "⚠ " + w)));
}

/// <summary>
/// LiveSplit splits files (.lss). Reading follows LiveSplit's XmlRunFactory, including old layouts:
/// <list type="bullet">
/// <item>Times written as plain text (pre-1.4) are read as real time.</item>
/// <item><c>RunHistory</c> is read as attempt history.</item>
/// <item>Missing optional elements are allowed.</item>
/// </list>
/// Writing follows XmlRunSaver 1.7.0: times use TimeSpan "c" format (100 ns precision, exact round trip), and
/// attempt dates are UTC "MM/dd/yyyy HH:mm:ss". Icons, Metadata, AutoSplitterSettings, custom comparisons and unknown
/// elements are preserved verbatim. The XML is untrusted: DTDs and external resources are refused, with a size limit.
/// </summary>
public static class LssFile
{
    public const int MaxChars = 64 << 20;
    private const string PersonalBest = "Personal Best";
    private static readonly string[] DateFormats = ["MM/dd/yyyy HH:mm:ss", "M/d/yyyy H:mm:ss", "o"];

    public static XDocument ReadXml(string path)
    {
        if (new FileInfo(path).Length > MaxChars) throw new LayoutFormatException($"{Path.GetFileName(path)} is too large.");
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxChars };
        try
        {
            using var reader = XmlReader.Create(path, settings);
            return XDocument.Load(reader, LoadOptions.PreserveWhitespace); // raw parts (metadata) stay byte-exact
        }
        catch (XmlException ex)
        {
            throw new LayoutFormatException($"{Path.GetFileName(path)} is not valid or allowed XML: {ex.Message}");
        }
    }

    /// <summary>
    /// Reads a splits file into memory. Streamed (<see cref="LssReader"/>): no size limit besides the reader's safeguards,
    /// and the XML document is never held as a whole. The result is the same as <see cref="Parse"/> of the document.
    /// </summary>
    public static (Run Run, ImportReport Report) Load(string path, IProgress<LssProgress>? progress = null, CancellationToken cancel = default) =>
        LssReader.Read(path, new LssReader.InMemory(), progress, cancel);

    public static (Run Run, ImportReport Report) Parse(XDocument doc)
    {
        var root = doc.Root;
        if (root?.Name.LocalName != "Run") throw new LayoutFormatException("Not a LiveSplit splits file (no <Run> root).");
        string version = (string?)root.Attribute("version") ?? "1.0";
        var notes = new List<string>();
        var warnings = new List<string>();
        var run = new Run
        {
            GameName = (string?)root.Element("GameName") ?? "",
            CategoryName = (string?)root.Element("CategoryName") ?? "",
            LayoutPath = (string?)root.Element("LayoutPath") ?? "",
            GameIcon = NonEmpty((string?)root.Element("GameIcon")),
            MetadataXml = root.Element("Metadata")?.ToString(SaveOptions.DisableFormatting),
            AutoSplitterSettingsXml = root.Element("AutoSplitterSettings")?.ToString(SaveOptions.DisableFormatting),
        };
        if (root.Element("Offset") is { } offset) run.Offset = ParseTime((string)offset, "Offset") ?? TimeSpan.Zero;
        if (int.TryParse((string?)root.Element("AttemptCount"), out int count)) run.AttemptCount = Math.Max(0, count);

        foreach (var a in root.Element("AttemptHistory")?.Elements("Attempt") ?? []) run.AttemptHistory.Add(ReadAttempt(a));
        foreach (var t in root.Element("RunHistory")?.Elements("Time") ?? []) run.AttemptHistory.Add(ReadLegacyAttempt(t)); // pre-1.6

        foreach (var s in root.Element("Segments")?.Elements("Segment") ?? [])
        {
            var segment = new Segment((string?)s.Element("Name") ?? "") { Icon = NonEmpty((string?)s.Element("Icon")) };
            foreach (var st in s.Element("SplitTimes")?.Elements("SplitTime") ?? [])
            {
                string name = (string?)st.Attribute("name") ?? PersonalBest;
                var time = ReadTime(st);
                if (name == PersonalBest) segment.PersonalBestSplitTime = time;
                else
                {
                    segment.Comparisons[name] = time;
                    if (!run.CustomComparisons.Contains(name)) run.CustomComparisons.Add(name);
                }
            }
            if (s.Element("PersonalBestSplitTime") is { } oldPb) segment.PersonalBestSplitTime = ReadTime(oldPb); // pre-1.2
            if (s.Element("BestSegmentTime") is { } best) segment.BestSegmentTime = ReadTime(best);
            foreach (var h in s.Element("SegmentHistory")?.Elements("Time") ?? [])
                if (int.TryParse((string?)h.Attribute("id"), out int id)) segment.SegmentHistory[id] = ReadTime(h);
            run.Segments.Add(segment);
        }
        if (run.Segments.Count == 0)
        {
            run.Segments.Add(new Segment("Split 1"));
            warnings.Add("The file has no segments; one empty segment was added.");
        }

        string[] known = ["GameIcon", "GameName", "CategoryName", "LayoutPath", "Metadata", "Offset", "AttemptCount", "AttemptHistory",
            "RunHistory", "Segments", "AutoSplitterSettings"];
        foreach (var e in root.Elements().Where(e => !known.Contains(e.Name.LocalName)))
        {
            run.UnknownXml.Add(e.ToString(SaveOptions.DisableFormatting));
            warnings.Add($"Unknown element <{e.Name.LocalName}> is not used but will be written back unchanged.");
        }

        return (run, Describe(run, version, notes, warnings));
    }

    /// <summary>The import report of a read run (shared by <see cref="Parse"/> and the streamed reader).</summary>
    internal static ImportReport Describe(Run run, string version, List<string> notes, List<string> warnings)
    {
        notes.Add($"{run.Segments.Count} segments, {run.AttemptCount} attempts ({run.AttemptHistory.Count} in history), offset {run.Offset}.");
        int icons = run.Segments.Count(s => s.Icon is not null) + (run.GameIcon is null ? 0 : 1);
        if (icons > 0) notes.Add($"{icons} icon(s) preserved in the file (not displayed yet).");
        if (run.CustomComparisons.Count > 0) notes.Add($"Custom comparisons: {string.Join(", ", run.CustomComparisons)}.");
        if (run.MetadataXml is not null) notes.Add("Run metadata (platform, region, variables) preserved.");
        if (AutosplitterSettings(run) is { } asl)
            notes.Add($"Autosplitter settings for {Path.GetFileName(asl.ScriptPath)}: {asl.Settings.Count} values (applied when that script is used).");
        if (Version.TryParse(version, out var v) && v < new Version(1, 6)) warnings.Add($"Old file version {version}: read with the legacy rules; it will be saved as 1.7.0.");
        return new ImportReport("LiveSplit splits", version, notes, warnings);
    }

    public sealed record AslSettings(string ScriptPath, bool? Start, bool? Split, bool? Reset, IReadOnlyDictionary<string, bool> Settings);

    /// <summary>The autosplitter part of a splits file (script path and bool custom settings), if present.</summary>
    public static AslSettings? AutosplitterSettings(Run run)
    {
        if (run.AutoSplitterSettingsXml is null) return null;
        var e = XElement.Parse(run.AutoSplitterSettingsXml);
        bool? Bool(string name) => (string?)e.Element(name) is { } v ? string.Equals(v.Trim(), "True", StringComparison.OrdinalIgnoreCase) : null;
        var settings = new Dictionary<string, bool>();
        foreach (var s in e.Element("CustomSettings")?.Elements("Setting") ?? [])
            if ((string?)s.Attribute("id") is { } id && ((string?)s.Attribute("type") ?? "bool") == "bool")
                settings[id] = UharaScriptSettingsBool((string)s);
        return new AslSettings((string?)e.Element("ScriptPath") ?? "", Bool("Start"), Bool("Split"), Bool("Reset"), settings);
    }

    private static bool UharaScriptSettingsBool(string text) => bool.TryParse(text.Trim(), out bool b) && b;

    /// <summary>Replaces the CustomSettings values in the run's autosplitter element (others are kept).</summary>
    public static void SetAutosplitterSettings(Run run, string scriptPath, IReadOnlyDictionary<string, bool> values)
    {
        var e = run.AutoSplitterSettingsXml is { } xml ? XElement.Parse(xml) : new XElement("AutoSplitterSettings", new XElement("Version", "1.5"));
        e.SetElementValue("ScriptPath", scriptPath);
        var custom = e.Element("CustomSettings") ?? new XElement("CustomSettings");
        if (custom.Parent is null) e.Add(custom);
        foreach (var (id, value) in values)
        {
            var s = custom.Elements("Setting").FirstOrDefault(x => (string?)x.Attribute("id") == id);
            if (s is null) custom.Add(s = new XElement("Setting", new XAttribute("id", id), new XAttribute("type", "bool")));
            s.Value = value ? "True" : "False";
        }
        run.AutoSplitterSettingsXml = e.ToString(SaveOptions.DisableFormatting);
    }

    /// <summary>The file text of a run copied for saving (histories from <see cref="RunCopy.Histories"/>).</summary>
    public static string Serialize(RunCopy copy)
    {
        using var text = new StringWriter(CultureInfo.InvariantCulture);
        Write(copy.Run, text, copy.Histories);
        return text.ToString();
    }

    public static string Serialize(Run run)
    {
        using var text = new StringWriter(CultureInfo.InvariantCulture);
        Write(run, text);
        return text.ToString();
    }

    /// <summary>
    /// Writes the splits file text. The output is the same as building the whole document and calling
    /// <c>ToString()</c> on it (the same writer settings), but the attempt list and the segment histories are written
    /// entry by entry, so a large history is not held in memory a second time as an XML tree.
    /// </summary>
    public static void Write(Run run, TextWriter output) => Write(run, output, null);

    /// <summary>A run copied for saving (<see cref="TimerEngine.CopyRunForSaving"/>), with its histories from the arrays.</summary>
    public static void Save(RunCopy copy, string path) => ConfigStore.WriteAtomic(path, text => Write(copy.Run, text, copy.Histories));

    private static void Write(Run run, TextWriter output, IReadOnlyList<HistoryMap>? histories)
    {
        static XElement TimeElement(string name, TimePair t, params object[] attrs)
        {
            var e = new XElement(name, attrs);
            if (t.RealTime is { } r) e.Add(new XElement("RealTime", Format(r)));
            if (t.GameTime is { } g) e.Add(new XElement("GameTime", Format(g)));
            return e;
        }
        static XElement Icon(string name, string? icon) => icon is null ? new XElement(name) : new XElement(name, new XCData(icon));

        output.Write(new XDeclaration("1.0", "UTF-8", null).ToString());
        output.Write('\n');
        // XNode.ToString()'s settings, so the text matches what XElement.ToString() wrote before.
        using var w = XmlWriter.Create(output, new XmlWriterSettings { OmitXmlDeclaration = true, Indent = true });
        w.WriteStartElement("Run");
        w.WriteAttributeString("version", "1.7.0");
        Icon("GameIcon", run.GameIcon).WriteTo(w);
        new XElement("GameName", run.GameName).WriteTo(w);
        new XElement("CategoryName", run.CategoryName).WriteTo(w);
        new XElement("LayoutPath", run.LayoutPath).WriteTo(w);
        (run.MetadataXml is { } m ? XElement.Parse(m, LoadOptions.PreserveWhitespace) : new XElement("Metadata",
            new XElement("Run", new XAttribute("id", "")), new XElement("Platform", new XAttribute("usesEmulator", "False")),
            new XElement("Region"), new XElement("Variables"))).WriteTo(w);
        new XElement("Offset", Format(run.Offset)).WriteTo(w);
        new XElement("AttemptCount", run.AttemptCount.ToString(CultureInfo.InvariantCulture)).WriteTo(w);
        w.WriteStartElement("AttemptHistory");
        foreach (var a in run.AttemptHistory)
        {
            var e = TimeElement("Attempt", a.Time, new XAttribute("id", a.Index));
            if (a.Started is { } st) e.Add(new XAttribute("started", st.UtcDateTime.ToString(DateFormats[0], CultureInfo.InvariantCulture)),
                new XAttribute("isStartedSynced", a.StartedSynced ? "True" : "False"));
            if (a.Ended is { } en) e.Add(new XAttribute("ended", en.UtcDateTime.ToString(DateFormats[0], CultureInfo.InvariantCulture)),
                new XAttribute("isEndedSynced", a.EndedSynced ? "True" : "False"));
            if (a.PauseTime is { } p) e.Add(new XElement("PauseTime", Format(p)));
            e.WriteTo(w);
        }
        w.WriteEndElement();
        w.WriteStartElement("Segments");
        for (int index = 0; index < run.Segments.Count; index++)
        {
            var s = run.Segments[index];
            w.WriteStartElement("Segment");
            new XElement("Name", s.Name).WriteTo(w);
            Icon("Icon", s.Icon).WriteTo(w);
            new XElement("SplitTimes",
                new[] { TimeElement("SplitTime", s.PersonalBestSplitTime, new XAttribute("name", PersonalBest)) }
                    .Concat(run.CustomComparisons.Select(c => TimeElement("SplitTime", s.Comparisons.GetValueOrDefault(c), new XAttribute("name", c))))).WriteTo(w);
            TimeElement("BestSegmentTime", s.BestSegmentTime).WriteTo(w);
            w.WriteStartElement("SegmentHistory");
            foreach (var (id, t) in histories?[index] ?? s.SegmentHistory)
            {
                // <Time id="…"> with RealTime and GameTime children, as TimeElement writes it.
                w.WriteStartElement("Time");
                w.WriteAttributeString("id", id.ToString(CultureInfo.InvariantCulture));
                if (t.RealTime is { } r) w.WriteElementString("RealTime", Format(r));
                if (t.GameTime is { } g) w.WriteElementString("GameTime", Format(g));
                w.WriteEndElement();
            }
            w.WriteEndElement();
            w.WriteEndElement();
        }
        w.WriteEndElement();
        (run.AutoSplitterSettingsXml is { } asl ? XElement.Parse(asl, LoadOptions.PreserveWhitespace) : new XElement("AutoSplitterSettings")).WriteTo(w);
        foreach (string extra in run.UnknownXml) XElement.Parse(extra, LoadOptions.PreserveWhitespace).WriteTo(w);
        w.WriteEndElement();
    }

    /// <summary>Writes atomically. Callers handle confirmation and backups (see the desktop controller).</summary>
    public static void Save(Run run, string path) => ConfigStore.WriteAtomic(path, text => Write(run, text));

    public static string Format(TimeSpan t) => t.ToString("c", CultureInfo.InvariantCulture);

    /// <summary>
    /// A 128-bit hash of everything <see cref="Fingerprint"/> covers, without building the text (change detection for
    /// large histories). Equal runs always give equal hashes.
    /// </summary>
    public static (ulong, ulong) Hash(Run run) => Hash(run, null, shallow: false);

    /// <summary>The same hash for a run copied for saving (histories from <see cref="RunCopy.Histories"/>, in attempt order).</summary>
    public static (ulong, ulong) Hash(RunCopy copy) => Hash(copy.Run, copy.Histories, shallow: false);

    /// <summary>
    /// Change detection for editors: the same as <see cref="Hash(Run)"/>, except that a history read from the library
    /// counts as its database segment plus the changes made to it in this session (no pass over the stored history).
    /// Equal content in different forms may give different values (an edit undone by hand counts as a change).
    /// </summary>
    public static (ulong, ulong) EditHash(Run run) => Hash(run, null, shallow: true);

    private static RunHasher HeaderHash(Run run)
    {
        var h = new RunHasher();
        h.Add(run.GameName); h.Add(run.CategoryName); h.Add(run.LayoutPath); h.Add(run.Offset.Ticks); h.Add(run.AttemptCount);
        h.Add(run.GameIcon); h.Add(run.MetadataXml); h.Add(run.AutoSplitterSettingsXml);
        foreach (var c in run.CustomComparisons) h.Add(c);
        h.Add(-1);
        foreach (var x in run.UnknownXml) h.Add(x);
        h.Add(-2);
        foreach (var a in run.AttemptHistory)
        {
            h.Add(a.Index); h.Add(a.Time); h.Add(a.Started?.UtcTicks ?? -1); h.Add(a.Ended?.UtcTicks ?? -1); h.Add(a.PauseTime?.Ticks ?? -1);
            h.Add(a.StartedSynced ? 1 : 0); h.Add(a.EndedSynced ? 1 : 0);
        }
        h.Add(-3);
        return h;
    }

    private static void SegmentFields(ref RunHasher h, Run run, Segment s)
    {
        h.Add(s.Name); h.Add(s.Icon); h.Add(s.PersonalBestSplitTime); h.Add(s.BestSegmentTime);
        foreach (var c in run.CustomComparisons) h.Add(s.Comparisons.GetValueOrDefault(c));
    }

    private static (ulong, ulong) Hash(Run run, IReadOnlyList<HistoryMap>? histories, bool shallow)
    {
        var h = HeaderHash(run);
        for (int i = 0; i < run.Segments.Count; i++)
        {
            var s = run.Segments[i];
            SegmentFields(ref h, run, s);
            var history = histories?[i] ?? s.SegmentHistory;
            if (shallow && history.IsStoredView)
            {
                h.Add(history.Count);
                h.Add(-4); h.Add(history.Segment); h.Add(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(history.Store));
                foreach (var (k, v) in history.Changes()) { h.Add(k); h.Add(v ?? new TimePair(TimeSpan.MinValue, TimeSpan.MinValue)); }
            }
            else
            {
                // The history as a sub-hash after the segment's fields, so a streamed read can compute it entry by entry.
                var sub = new HistoryHasher();
                foreach (var (k, v) in history) sub.Add(k, v);
                h.AddHistory(sub);
            }
        }
        return h.Value;
    }

    /// <summary>The hash of one segment's history entries in key order (part of <see cref="Hash(Run)"/>).</summary>
    public struct HistoryHasher()
    {
        private ulong _a = 0xCBF29CE484222325UL, _b = 0x27D4EB2F165667C5UL;
        public int Count { get; private set; }
        public void Add(int key, TimePair t)
        {
            Count++;
            Mix(key); Mix(t.RealTime?.Ticks ?? long.MinValue); Mix(t.GameTime?.Ticks ?? long.MinValue);
        }
        private void Mix(long v)
        {
            _a = (_a ^ (ulong)v) * 1099511628211UL;
            _b = ulong.RotateLeft(_b ^ ((ulong)v * 0xC2B2AE3D27D4EB4FUL), 31) * 0x9E3779B97F4A7C15UL;
        }
        public readonly (ulong, ulong) Value => (_a, _b);
    }

    /// <summary>
    /// <see cref="Hash(Run)"/> of a run whose segment histories were hashed separately (a streamed import): the
    /// segments' fields from <paramref name="run"/>, each history from <paramref name="histories"/>.
    /// </summary>
    public static (ulong, ulong) Hash(Run run, IReadOnlyList<HistoryHasher> histories)
    {
        var h = HeaderHash(run);
        for (int i = 0; i < run.Segments.Count; i++)
        {
            SegmentFields(ref h, run, run.Segments[i]);
            h.AddHistory(histories[i]);
        }
        return h.Value;
    }

    private struct RunHasher()
    {
        public void AddHistory(HistoryHasher sub)
        {
            Add(sub.Count);
            var (a, b) = sub.Value;
            Add((long)a); Add((long)b);
        }

        private ulong _a = 14695981039346656037UL, _b = 0x9E3779B97F4A7C15UL;
        public void Add(long v)
        {
            _a = (_a ^ (ulong)v) * 1099511628211UL;
            _b = ulong.RotateLeft(_b ^ ((ulong)v * 0xC2B2AE3D27D4EB4FUL), 31) * 0x9E3779B97F4A7C15UL;
        }
        public void Add(string? s)
        {
            if (s is null) { Add(long.MinValue); return; }
            Add(s.Length);
            if (s.Length > 256) { Add(s.GetHashCode()); s = s[..64] + s[^64..]; } // icons: vectorised hash plus both ends
            foreach (char c in s) Add(c);
        }
        public void Add(TimePair t) { Add(t.RealTime?.Ticks ?? long.MinValue); Add(t.GameTime?.Ticks ?? long.MinValue); }
        public readonly (ulong, ulong) Value => (_a, _b);
    }

    /// <summary>
    /// SHA-256 of the exact .lss text <see cref="Save(Run, string)"/> writes for the run, without building the text
    /// (verifies an export: equal hashes mean the file reads back as what was written, at the file's precision — attempt
    /// dates are whole seconds in .lss files).
    /// </summary>
    public static string TextHash(Run run)
    {
        using var sha = System.Security.Cryptography.SHA256.Create();
        using (var crypto = new System.Security.Cryptography.CryptoStream(Stream.Null, sha, System.Security.Cryptography.CryptoStreamMode.Write))
        using (var text = new StreamWriter(crypto, new System.Text.UTF8Encoding(false), 1 << 16))
            Write(run, text);
        return Convert.ToHexStringLower(sha.Hash!);
    }

    /// <summary>A canonical text form of everything a run holds (for round-trip comparisons in tests and lss-check).</summary>
    public static string Fingerprint(Run run)
    {
        var sb = new System.Text.StringBuilder();
        sb.Append($"{run.GameName}|{run.CategoryName}|{run.LayoutPath}|{run.Offset.Ticks}|{run.AttemptCount}|{run.GameIcon?.Length}|{run.MetadataXml}|{run.AutoSplitterSettingsXml}|{string.Join(",", run.CustomComparisons)}|{string.Join("", run.UnknownXml)}\n");
        foreach (var a in run.AttemptHistory)
            sb.Append($"A{a.Index}|{a.Time.RealTime?.Ticks}|{a.Time.GameTime?.Ticks}|{a.Started?.ToUnixTimeSeconds()}|{a.Ended?.ToUnixTimeSeconds()}|{a.PauseTime?.Ticks}|{a.StartedSynced}{a.EndedSynced}\n");
        foreach (var s in run.Segments)
        {
            sb.Append($"S{s.Name}|{s.Icon?.GetHashCode()}|{s.PersonalBestSplitTime}|{s.BestSegmentTime}|");
            foreach (var c in run.CustomComparisons) sb.Append(s.Comparisons.GetValueOrDefault(c)).Append('|');
            foreach (var h in s.SegmentHistory) sb.Append($"{h.Key}:{h.Value.RealTime?.Ticks}/{h.Value.GameTime?.Ticks};");
            sb.Append('\n');
        }
        return sb.ToString();
    }

    internal static Attempt ReadAttempt(XElement a) => new(
        int.TryParse((string?)a.Attribute("id"), out int id) ? id : 0,
        ReadTime(a),
        ParseDate((string?)a.Attribute("started")), ParseDate((string?)a.Attribute("ended")),
        ParseTime((string?)a.Element("PauseTime"), "PauseTime"),
        !string.Equals((string?)a.Attribute("isStartedSynced"), "False", StringComparison.OrdinalIgnoreCase),
        !string.Equals((string?)a.Attribute("isEndedSynced"), "False", StringComparison.OrdinalIgnoreCase));

    internal static Attempt ReadLegacyAttempt(XElement t) => new(int.TryParse((string?)t.Attribute("id"), out int id) ? id : 0, ReadTime(t), null, null, null);

    internal static TimePair ReadTimeOf(XElement e) => ReadTime(e);

    internal static TimeSpan? ParseTimeText(string? text, string what) => ParseTime(text, what);

    private static TimePair ReadTime(XElement e)
    {
        if (e.Element("RealTime") is null && e.Element("GameTime") is null)
            return new TimePair(ParseTime(e.Nodes().OfType<XText>().FirstOrDefault()?.Value, e.Name.LocalName), null); // legacy text time
        return new TimePair(ParseTime((string?)e.Element("RealTime"), "RealTime"), ParseTime((string?)e.Element("GameTime"), "GameTime"));
    }

    private static TimeSpan? ParseTime(string? text, string what)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (TimeSpan.TryParse(text.Trim(), CultureInfo.InvariantCulture, out var t)) return t;
        throw new LayoutFormatException($"Invalid time '{text}' in <{what}>.");
    }

    private static DateTimeOffset? ParseDate(string? text) =>
        DateTime.TryParseExact(text, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var d)
            ? new DateTimeOffset(d, TimeSpan.Zero) : null;

    private static string? NonEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;
}
