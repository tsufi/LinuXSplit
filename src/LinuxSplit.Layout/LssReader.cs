using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using LinuxSplit.Layout;
using LinuxSplit.Timing;

namespace LinuxSplit.Configuration;

/// <summary>Where a streamed splits file goes: the in-memory run (<see cref="LssFile.Load"/>) or a library import.</summary>
public interface ILssSink
{
    /// <summary>A segment starts (its fields are filled in while it is read; <paramref name="segment"/>'s history stays empty).</summary>
    void SegmentStarted(int index, Segment segment);
    /// <summary>One segment history entry (in file order; a repeated id replaces the earlier one, as in LiveSplit).</summary>
    void History(int segment, int attemptId, TimePair time);
    /// <summary>The segment's fields are complete.</summary>
    void SegmentEnded(int index, Segment segment);
}

/// <summary>Progress of a streamed read: bytes of the file read so far, its size, and records (attempts and history entries) read.</summary>
public readonly record struct LssProgress(long Bytes, long TotalBytes, long Records);

/// <summary>
/// Reads LiveSplit splits files as a stream (Stage DB-J.2), so files of any size are read without holding the XML
/// document in memory: the result is exactly what <see cref="LssFile.Parse"/> makes of the same document.
/// <para>The file is untrusted. DTDs and external resources are refused, and every part that is kept as text or as a
/// small XML tree has a size budget (<see cref="Limits"/>); the whole file is limited only by
/// <see cref="Limits.MaxFileBytes"/>. Exceeding a budget stops the read with a clear message; nothing is half-applied
/// (the caller discards the partial result or rolls back).</para>
/// </summary>
public static class LssReader
{
    /// <summary>The safeguards of a streamed read. The defaults are far above real splits files.</summary>
    public sealed record Limits
    {
        /// <summary>The largest file read (8 GiB).</summary>
        public long MaxFileBytes { get; init; } = 8L << 30;
        /// <summary>One icon (base64 text) — 16 Mi characters.</summary>
        public int MaxIconChars { get; init; } = 16 << 20;
        /// <summary>All icons together — 256 Mi characters.</summary>
        public long MaxIconsTotalChars { get; init; } = 256L << 20;
        /// <summary>Metadata, autosplitter settings or one unknown element — 16 Mi characters.</summary>
        public int MaxRawElementChars { get; init; } = 16 << 20;
        /// <summary>All raw elements together — 64 Mi characters.</summary>
        public long MaxRawTotalChars { get; init; } = 64L << 20;
        /// <summary>One time record (an attempt, a split time, a history entry) — 64 Ki characters.</summary>
        public int MaxRecordChars { get; init; } = 64 << 10;
        /// <summary>Segments (100,000) and custom comparisons (1,000).</summary>
        public int MaxSegments { get; init; } = 100_000;
        public int MaxComparisons { get; init; } = 1_000;
        public static readonly Limits Default = new();
    }

    private const string PersonalBest = "Personal Best";

    /// <summary>
    /// Reads a splits file. The run returned has its fields, attempts and segments; segment histories go to
    /// <paramref name="sink"/> (and are not in the returned segments unless the sink puts them there).
    /// </summary>
    public static (Run Run, ImportReport Report) Read(string path, ILssSink sink, IProgress<LssProgress>? progress = null,
        CancellationToken cancel = default, Limits? limits = null)
    {
        limits ??= Limits.Default;
        string name = Path.GetFileName(path);
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan);
        if (file.Length > limits.MaxFileBytes)
            throw new LayoutFormatException($"{name} is too large ({file.Length / 1048576} MiB; LinuXSplit reads splits files up to {limits.MaxFileBytes >> 30} GiB).");
        using var text = new BudgetReader(new StreamReader(file, detectEncodingFromByteOrderMarks: true), name);
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = 0, // the file limit above, and the budgets below, bound the work
            MaxCharactersFromEntities = 1024,
            CloseInput = false,
        };
        try
        {
            using var reader = XmlReader.Create(text, settings);
            return new Parser(reader, text, file, sink, progress, cancel, limits, name).Run();
        }
        catch (XmlException ex)
        {
            throw new LayoutFormatException($"{name} is not valid or allowed XML: {ex.Message}");
        }
    }

    /// <summary>Counts the characters the XML reader takes, and stops a read that exceeds the current budget.</summary>
    private sealed class BudgetReader(TextReader inner, string name) : TextReader
    {
        private long _read, _limit = long.MaxValue;
        private string _what = "";

        public long CharsRead => _read;

        public void Budget(long chars, string what)
        {
            _limit = _read + chars + 65536; // the XML reader reads ahead by up to a buffer
            _what = what;
        }

        public void Unbudget() => _limit = long.MaxValue;

        private int Count(int n)
        {
            if (n > 0) _read += n;
            if (_read > _limit) throw new LayoutFormatException($"{name}: {_what} is larger than LinuXSplit accepts; the file was not read.");
            return n;
        }

        public override int Read(char[] buffer, int index, int count) => Count(inner.Read(buffer, index, count));
        public override int Read(Span<char> buffer) => Count(inner.Read(buffer));
        public override int Read() { int c = inner.Read(); if (c >= 0) Count(1); return c; }
        public override int Peek() => inner.Peek();
        protected override void Dispose(bool disposing) { if (disposing) inner.Dispose(); base.Dispose(disposing); }
    }

    private sealed class Parser(XmlReader r, BudgetReader text, FileStream file, ILssSink sink, IProgress<LssProgress>? progress,
        CancellationToken cancel, Limits limits, string name)
    {
        private readonly Run _run = new();
        private readonly List<string> _notes = [], _warnings = [];
        private readonly List<Attempt> _legacyAttempts = [];
        private long _records, _iconChars, _rawChars, _nextReport;
        private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
        private string _version = "1.0";
        private readonly HashSet<string> _seen = new(StringComparer.Ordinal);
        private static readonly HashSet<string> Known = new(StringComparer.Ordinal)
        {
            "GameIcon", "GameName", "CategoryName", "LayoutPath", "Metadata", "Offset", "AttemptCount", "AttemptHistory",
            "RunHistory", "Segments", "AutoSplitterSettings",
        };

        public (Run, ImportReport) Run()
        {
            r.MoveToContent();
            if (r.NodeType != XmlNodeType.Element || r.LocalName != "Run")
                throw new LayoutFormatException("Not a LiveSplit splits file (no <Run> root).");
            _version = r.GetAttribute("version") ?? "1.0";
            if (!r.IsEmptyElement)
            {
                r.Read();
                while (true)
                {
                    cancel.ThrowIfCancellationRequested();
                    if (r.NodeType == XmlNodeType.EndElement) break;
                    if (r.NodeType != XmlNodeType.Element) { if (!r.Read()) break; continue; }
                    // LssFile.Parse uses the first element of each known kind (XElement.Element); later ones are ignored.
                    // A known name in a namespace is neither read (Element() matches plain names) nor kept as unknown.
                    if (Known.Contains(r.LocalName) && (r.NamespaceURI.Length > 0 || !_seen.Add(r.LocalName))) { Skip(); continue; }
                    switch (r.LocalName)
                    {
                        case "GameName": _run.GameName = Small("game name"); break;
                        case "CategoryName": _run.CategoryName = Small("category name"); break;
                        case "LayoutPath": _run.LayoutPath = Small("layout path"); break;
                        case "GameIcon": _run.GameIcon = NonEmpty(Icon()); break;
                        case "Offset": _run.Offset = LssFile.ParseTimeText(Small("offset"), "Offset") ?? TimeSpan.Zero; break;
                        case "AttemptCount": if (int.TryParse(Small("attempt count"), out int count)) _run.AttemptCount = Math.Max(0, count); break;
                        case "Metadata": _run.MetadataXml = Raw("the run metadata").ToString(SaveOptions.DisableFormatting); break;
                        case "AutoSplitterSettings": _run.AutoSplitterSettingsXml = Raw("the autosplitter settings").ToString(SaveOptions.DisableFormatting); break;
                        case "AttemptHistory": Attempts(_run.AttemptHistory, "Attempt"); break;
                        case "RunHistory": Attempts(_legacyAttempts, "Time"); break;
                        case "Segments": Segments(); break;
                        default:
                        {
                            string element = r.LocalName;
                            _run.UnknownXml.Add(Raw($"the unknown element <{element}>").ToString(SaveOptions.DisableFormatting));
                            _warnings.Add($"Unknown element <{element}> is not used but will be written back unchanged.");
                            break;
                        }
                    }
                }
            }
            _run.AttemptHistory.AddRange(_legacyAttempts); // pre-1.6 attempt history follows, as LssFile.Parse adds it
            if (_run.Segments.Count == 0)
            {
                var empty = new Segment("Split 1");
                sink.SegmentStarted(0, empty);
                sink.SegmentEnded(0, empty);
                _run.Segments.Add(empty);
                _warnings.Insert(0, "The file has no segments; one empty segment was added.");
            }
            Report(force: true);
            return (_run, LssFile.Describe(_run, _version, _notes, _warnings));
        }

        private void Attempts(List<Attempt> into, string element)
        {
            if (r.IsEmptyElement) { r.Read(); return; }
            r.Read();
            while (r.NodeType != XmlNodeType.EndElement)
            {
                if (r.NodeType != XmlNodeType.Element) { r.Read(); continue; }
                if (!Plain(element)) { Skip(); continue; }
                var a = Record("an attempt");
                into.Add(element == "Attempt" ? LssFile.ReadAttempt(a) : LssFile.ReadLegacyAttempt(a));
                Counted();
            }
            r.Read();
        }

        private void Segments()
        {
            if (r.IsEmptyElement) { r.Read(); return; }
            r.Read();
            while (r.NodeType != XmlNodeType.EndElement)
            {
                if (r.NodeType != XmlNodeType.Element) { r.Read(); continue; }
                if (!Plain("Segment")) { Skip(); continue; }
                if (_run.Segments.Count >= limits.MaxSegments) throw new LayoutFormatException($"{name} has more than {limits.MaxSegments:N0} segments.");
                Segment();
            }
            r.Read();
        }

        private void Segment()
        {
            int index = _run.Segments.Count;
            var segment = new Segment("");
            _run.Segments.Add(segment);
            sink.SegmentStarted(index, segment);
            // LssFile.Parse takes the first Name, Icon, SplitTimes, BestSegmentTime and SegmentHistory child of each kind
            // (XElement.Element): later duplicates are ignored, as there.
            var seen = new HashSet<string>(StringComparer.Ordinal);
            TimePair? oldPb = null; // pre-1.2 PersonalBestSplitTime: applied after SplitTimes, wherever it is
            if (r.IsEmptyElement) { r.Read(); sink.SegmentEnded(index, segment); return; }
            r.Read();
            while (r.NodeType != XmlNodeType.EndElement)
            {
                cancel.ThrowIfCancellationRequested();
                if (r.NodeType != XmlNodeType.Element) { r.Read(); continue; }
                string child = r.NamespaceURI.Length == 0 ? r.LocalName : "";
                if (!seen.Add(child) && child is "Name" or "Icon" or "SplitTimes" or "BestSegmentTime" or "SegmentHistory" or "PersonalBestSplitTime")
                {
                    Skip();
                    continue;
                }
                switch (child)
                {
                    case "Name": segment.Name = Small("a segment name"); break;
                    case "Icon": segment.Icon = NonEmpty(Icon()); break;
                    case "SplitTimes": SplitTimes(segment); break;
                    case "PersonalBestSplitTime": oldPb = LssFile.ReadTimeOf(Record("a split time")); break;
                    case "BestSegmentTime": segment.BestSegmentTime = LssFile.ReadTimeOf(Record("a best segment time")); break;
                    case "SegmentHistory": History(index); break;
                    default: Skip(); break;
                }
            }
            r.Read();
            if (oldPb is { } pbTime) segment.PersonalBestSplitTime = pbTime;
            sink.SegmentEnded(index, segment);
        }

        private void SplitTimes(Segment segment)
        {
            if (r.IsEmptyElement) { r.Read(); return; }
            r.Read();
            var pb = segment.PersonalBestSplitTime;
            while (r.NodeType != XmlNodeType.EndElement)
            {
                if (r.NodeType != XmlNodeType.Element) { r.Read(); continue; }
                if (!Plain("SplitTime")) { Skip(); continue; }
                var e = Record("a split time");
                string comparison = (string?)e.Attribute("name") ?? PersonalBest;
                var time = LssFile.ReadTimeOf(e);
                if (comparison == PersonalBest) pb = time;
                else
                {
                    segment.Comparisons[comparison] = time;
                    if (!_run.CustomComparisons.Contains(comparison))
                    {
                        if (_run.CustomComparisons.Count >= limits.MaxComparisons) throw new LayoutFormatException($"{name} has more than {limits.MaxComparisons:N0} comparisons.");
                        _run.CustomComparisons.Add(comparison);
                    }
                }
            }
            r.Read();
            segment.PersonalBestSplitTime = pb;
        }

        private void History(int index)
        {
            if (r.IsEmptyElement) { r.Read(); return; }
            r.Read();
            while (r.NodeType != XmlNodeType.EndElement)
            {
                if (r.NodeType != XmlNodeType.Element) { r.Read(); continue; }
                if (!Plain("Time")) { Skip(); continue; }
                var e = Record("a history entry");
                if (int.TryParse((string?)e.Attribute("id"), out int id)) sink.History(index, id, LssFile.ReadTimeOf(e));
                Counted();
            }
            r.Read();
        }

        // ---- reading parts with budgets

        /// <summary>A small time record as an XElement (the same parsing as LssFile.Parse).</summary>
        private XElement Record(string what)
        {
            text.Budget(limits.MaxRecordChars, what);
            try { return (XElement)XNode.ReadFrom(r); }
            finally { text.Unbudget(); }
        }

        /// <summary>An element kept verbatim (metadata, autosplitter settings, unknown elements).</summary>
        private XElement Raw(string what)
        {
            long before = text.CharsRead;
            text.Budget(Math.Min(limits.MaxRawElementChars, limits.MaxRawTotalChars - _rawChars), what);
            try { return (XElement)XNode.ReadFrom(r); }
            finally
            {
                text.Unbudget();
                _rawChars += text.CharsRead - before;
            }
        }

        private string Icon()
        {
            long before = text.CharsRead;
            text.Budget(Math.Min(limits.MaxIconChars, limits.MaxIconsTotalChars - _iconChars), "an icon");
            try { return (string)(XElement)XNode.ReadFrom(r); }
            finally
            {
                text.Unbudget();
                _iconChars += text.CharsRead - before;
            }
        }

        /// <summary>A short text element (names, the offset): read as an element so its value is exactly XElement's.</summary>
        private string Small(string what)
        {
            text.Budget(limits.MaxRecordChars, what);
            try { return (string)(XElement)XNode.ReadFrom(r); }
            finally { text.Unbudget(); }
        }

        private void Skip()
        {
            text.Budget(limits.MaxRawElementChars, $"the element <{r.LocalName}>");
            try { r.Skip(); }
            finally { text.Unbudget(); }
        }

        private bool Plain(string local) => r.LocalName == local && r.NamespaceURI.Length == 0;

        private void Counted()
        {
            if (++_records >= _nextReport) Report(force: false);
        }

        private void Report(bool force)
        {
            _nextReport = _records + 50_000;
            cancel.ThrowIfCancellationRequested();
            if (progress is null) return;
            if (!force && _clock.ElapsedMilliseconds < 100) return;
            _clock.Restart();
            progress.Report(new LssProgress(file.Position, file.Length, _records));
        }

        private static string? NonEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;
    }

    /// <summary>The sink for <see cref="LssFile.Load"/>: histories go into the segments.</summary>
    /// <summary>What a file holds, read as a stream (import preview): the run without segment histories, the report, the
    /// content hash (<see cref="LssFile.Hash(Run)"/> of the whole run) and the number of history entries.</summary>
    public sealed record Inspection(Run Header, ImportReport Report, (ulong, ulong) ContentHash, long HistoryEntries);

    /// <summary>
    /// Reads a file as a stream without keeping its segment histories (each is hashed as it is read). A segment whose
    /// entries are not in increasing id order (not written by LiveSplit) is read again on its own and sorted in memory.
    /// </summary>
    public static Inspection Inspect(string path, IProgress<LssProgress>? progress = null, CancellationToken cancel = default, Limits? limits = null)
    {
        var sink = new HashingSink();
        var (header, report) = Read(path, sink, progress, cancel, limits);
        var hashes = sink.Hashers;
        long entries = sink.Entries;
        if (sink.Unordered.Count > 0)
        {
            var again = new SortingSink(sink.Unordered);
            Read(path, again, null, cancel, limits);
            entries = 0;
            for (int i = 0; i < hashes.Count; i++)
            {
                if (!again.Sorted.TryGetValue(i, out var sorted)) { entries += hashes[i].Count; continue; }
                var h = new LssFile.HistoryHasher();
                foreach (var (k, v) in sorted) h.Add(k, v);
                hashes[i] = h;
                entries += h.Count;
            }
        }
        return new Inspection(header, report, LssFile.Hash(header, hashes), entries);
    }

    private sealed class HashingSink : ILssSink
    {
        public readonly List<LssFile.HistoryHasher> Hashers = [];
        public readonly HashSet<int> Unordered = [];
        private int _last;
        public long Entries;
        public void SegmentStarted(int index, Segment segment) { Hashers.Add(new LssFile.HistoryHasher()); _last = int.MinValue; }
        public void History(int segment, int attemptId, TimePair time)
        {
            if (attemptId <= _last) Unordered.Add(segment);
            _last = attemptId;
            var h = Hashers[segment];
            h.Add(attemptId, time);
            Hashers[segment] = h;
            Entries++;
        }
        public void SegmentEnded(int index, Segment segment) { }
    }

    private sealed class SortingSink(HashSet<int> segments) : ILssSink
    {
        public readonly Dictionary<int, SortedDictionary<int, TimePair>> Sorted = [];
        public void SegmentStarted(int index, Segment segment) { if (segments.Contains(index)) Sorted[index] = []; }
        public void History(int segment, int attemptId, TimePair time) { if (Sorted.TryGetValue(segment, out var d)) d[attemptId] = time; }
        public void SegmentEnded(int index, Segment segment) { }
    }

    internal sealed class InMemory : ILssSink
    {
        private Segment? _current;
        public void SegmentStarted(int index, Segment segment) => _current = segment;
        public void History(int segment, int attemptId, TimePair time) => _current!.SegmentHistory[attemptId] = time;
        public void SegmentEnded(int index, Segment segment) => _current = null;
    }
}
