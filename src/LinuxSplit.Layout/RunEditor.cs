using System.Globalization;
using System.Text;
using LinuxSplit.Configuration;
using LinuxSplit.Timing;

namespace LinuxSplit.Layout;

public enum EditorColumnKind { Group, Name, SplitTime, SegmentTime, BestSegment, Comparison }

/// <summary>
/// A column of the splits editor: the segment's group and name, then times. Split times and comparisons are cumulative;
/// segment and best segment times are durations.
/// </summary>
public readonly record struct EditorColumn(EditorColumnKind Kind, string? Comparison = null)
{
    public static readonly EditorColumn Group = new(EditorColumnKind.Group);
    public static readonly EditorColumn Name = new(EditorColumnKind.Name);
    public static readonly EditorColumn SplitTime = new(EditorColumnKind.SplitTime);
    public static readonly EditorColumn SegmentTime = new(EditorColumnKind.SegmentTime);
    public static readonly EditorColumn BestSegment = new(EditorColumnKind.BestSegment);
    public static EditorColumn For(string comparison) => new(EditorColumnKind.Comparison, comparison);

    public string Title => Kind switch
    {
        EditorColumnKind.Group => "Group",
        EditorColumnKind.Name => "Segment name",
        EditorColumnKind.SplitTime => "PB split",
        EditorColumnKind.SegmentTime => "PB segment",
        EditorColumnKind.BestSegment => "Best segment",
        _ => Comparison ?? "",
    };

    public bool IsTime => Kind >= EditorColumnKind.SplitTime;

    /// <summary>True for running totals from the start of the run; false for the duration of one segment.</summary>
    public bool IsCumulative => Kind is EditorColumnKind.SplitTime or EditorColumnKind.Comparison;
}

/// <summary>
/// Platform-independent splits editor. Works on a deep copy of a run; nothing reaches the timer until the caller takes
/// <see cref="Build"/>. Every change is one undo step. Times are edited for the selected timing method only; the other
/// method's values are never touched by cell edits. A missing time (null) is never turned into zero, and times keep their
/// full 100 ns precision unless the user changes them.
/// </summary>
public sealed class RunEditor
{
    public const int MaxUndo = 200;
    public const int MaxComparisonName = 100;

    /// <summary>Names LiveSplit uses for its built-in comparisons; custom comparisons cannot use them.</summary>
    public static readonly IReadOnlyList<string> ReservedComparisons =
    [
        "Personal Best", "Best Segments", "Average Segments", "Median Segments", "Worst Segments", "Best Split Times",
        "Latest Run", "Balanced PB", "None", "Current Comparison",
    ];
    public const string RacePrefix = "[Race]";

    private sealed record Snapshot(Run Run, List<string> Groups, (ulong, ulong) Fingerprint);

    private Run _run;
    private List<string> _groups;
    private IReadOnlyList<string> _originalNames;
    private IReadOnlyList<(string Name, string Group)> _decoded;
    private (ulong, ulong) _fingerprint;
    private (ulong, ulong) _savedFingerprint;
    private readonly List<Snapshot> _undo = [];
    private readonly List<Snapshot> _redo = [];

    public RunEditor(Run source)
    {
        _run = source.Clone();
        _originalNames = [.. source.Segments.Select(s => s.Name)];
        _decoded = Subsplits.Decode(_originalNames);
        _groups = [.. _decoded.Select(d => d.Group)];
        for (int i = 0; i < _run.Segments.Count; i++) _run.Segments[i].Name = _decoded[i].Name;
        _fingerprint = _savedFingerprint = ComputeFingerprint();
    }

    /// <summary>Raised after every change, undo and redo.</summary>
    public event Action? Changed;

    /// <summary>The method whose times the cells show and edit (a view setting; not part of undo).</summary>
    public TimingMethod Method { get; set; } = TimingMethod.RealTime;

    /// <summary>The working copy (segment names are display names; groups are separate). Read only; change it through the editor.</summary>
    public Run Working => _run;
    public int Count => _run.Segments.Count;
    public string Name(int row) => _run.Segments[row].Name;
    public string Group(int row) => _groups[row];
    public string? Icon(int row) => _run.Segments[row].Icon;
    public IReadOnlyList<string> CustomComparisons => _run.CustomComparisons;

    /// <summary>All columns: group, name, PB split, PB segment, best segment, then the custom comparisons.</summary>
    public IReadOnlyList<EditorColumn> Columns =>
        [EditorColumn.Group, EditorColumn.Name, EditorColumn.SplitTime, EditorColumn.SegmentTime, EditorColumn.BestSegment,
         .. _run.CustomComparisons.Select(EditorColumn.For)];

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    /// <summary>True when the working copy differs from the run the editor was opened with (or last applied).</summary>
    public bool IsDirty => _fingerprint != _savedFingerprint;
    /// <summary>True when anything other than names, groups, icons, game, category or offset differs from the opened run.</summary>
    public bool TimingChanged { get; private set; }

    // ------------------------------------------------------------------ reading

    public TimeSpan? Get(int row, EditorColumn column) => Get(row, column, Method);

    public TimeSpan? Get(int row, EditorColumn column, TimingMethod method)
    {
        var s = _run.Segments[row];
        return column.Kind switch
        {
            EditorColumnKind.SplitTime => s.PersonalBestSplitTime[method],
            EditorColumnKind.SegmentTime => s.PersonalBestSplitTime[method] is { } split ? split - PreviousSplit(row, method) : null,
            EditorColumnKind.BestSegment => s.BestSegmentTime[method],
            EditorColumnKind.Comparison => s.Comparisons.GetValueOrDefault(column.Comparison!)[method],
            _ => throw new ArgumentException("Group and name are not times.", nameof(column)),
        };
    }

    /// <summary>A cell as text: the group or name, or the time (display form, or every stored digit when <paramref name="exact"/>).</summary>
    public string Text(int row, EditorColumn column, bool exact = false) => column.Kind switch
    {
        EditorColumnKind.Group => _groups[row],
        EditorColumnKind.Name => _run.Segments[row].Name,
        _ => TimeText.Format(Get(row, column), exact),
    };

    /// <summary>The PB split time before <paramref name="row"/> that its segment time is measured from (zero at the start).</summary>
    private TimeSpan PreviousSplit(int row, TimingMethod method)
    {
        for (int i = row - 1; i >= 0; i--)
            if (_run.Segments[i].PersonalBestSplitTime[method] is { } t) return t;
        return TimeSpan.Zero;
    }

    /// <summary>LiveSplit's Simple Sum of Best setting for <see cref="SumOfBest"/>.</summary>
    public bool SimpleSumOfBest { get; set; }

    /// <summary>LiveSplit's Sum of Best: best segments, combined segments from skipped splits (unless simple) and the PB.</summary>
    public TimeSpan? SumOfBest(TimingMethod method) => SumOfSegments.SumOfBest(_run, method, SimpleSumOfBest, useCurrentRun: false);

    public TimeSpan? PersonalBest(TimingMethod method) => _run.Segments[^1].PersonalBestSplitTime[method];

    public TimeSpan? PossibleTimeSave(TimingMethod method) => PersonalBest(method) - SumOfBest(method);

    /// <summary>Segments whose PB segment time is negative (a split earlier than the one before it).</summary>
    public IReadOnlyList<int> OutOfOrder(TimingMethod method)
    {
        var bad = new List<int>();
        for (int i = 0; i < _run.Segments.Count; i++)
            if (Get(i, EditorColumn.SegmentTime, method) is { } d && d < TimeSpan.Zero) bad.Add(i);
        return bad;
    }

    // ------------------------------------------------------------------ cells

    /// <summary>Sets several time cells as one change. Fails (changing nothing) if a value is negative or a PB split would come before the previous one.</summary>
    public string? SetCells(IReadOnlyList<(int Row, EditorColumn Column, TimeSpan? Value)> cells) => Mutate(() => SetTimes(cells), timing: true);

    public string? SetCell(int row, EditorColumn column, TimeSpan? value) => SetCells([(row, column, value)]);

    private string? SetTimes(IReadOnlyList<(int Row, EditorColumn Column, TimeSpan? Value)> cells)
    {
        var method = Method;
        var before = OutOfOrder(method).ToHashSet();
        foreach (var (row, column, value) in cells)
        {
            if (row < 0 || row >= Count) return "That cell is outside the table.";
            if (!column.IsTime) return "Group and name are not times.";
            if (value < TimeSpan.Zero) return "Times cannot be negative.";
            if (column.Kind == EditorColumnKind.Comparison && !_run.CustomComparisons.Contains(column.Comparison!)) return $"There is no comparison named {column.Comparison}.";
            SetValue(row, column, value, method);
        }
        if (OutOfOrder(method).FirstOrDefault(i => !before.Contains(i), -1) is int broken and >= 0)
            return $"Segment {broken + 1} ({Name(broken)}) would end before the previous split. PB split times must not decrease.";
        return null;
    }

    /// <summary>Sets a cell from typed text. Unchanged text changes nothing (keeping full precision); invalid text is reported.</summary>
    public string? SetCellText(int row, EditorColumn column, string text) => SetTexts([(row, column, text)]);

    /// <summary>
    /// Sets cells from text as one change: groups and names verbatim (groups trimmed), times parsed. Cells whose text is
    /// unchanged are skipped, so untouched times keep their precision. Nothing changes if any value is invalid.
    /// </summary>
    public string? SetTexts(IReadOnlyList<(int Row, EditorColumn Column, string Text)> cells)
    {
        var times = new List<(int, EditorColumn, TimeSpan?)>();
        var texts = new List<(int Row, EditorColumn Column, string Text)>();
        foreach (var (row, column, text) in cells)
        {
            if (row < 0 || row >= Count) return "That cell is outside the table.";
            if (!column.IsTime)
            {
                texts.Add((row, column, text));
                continue;
            }
            if (text.Trim() == Text(row, column, exact: true)) continue;
            if (!TimeText.TryParse(text, out var value, out var error))
                return cells.Count == 1 ? error : $"{column.Title}, row {row + 1}: {error}";
            times.Add((row, column, value));
        }
        return Mutate(() =>
        {
            foreach (var (row, column, text) in texts)
            {
                if (column.Kind == EditorColumnKind.Group) _groups[row] = text.Trim();
                else _run.Segments[row].Name = text;
            }
            return times.Count == 0 ? null : SetTimes(times);
        }, timing: times.Count > 0);
    }

    private IEnumerable<(int Row, EditorColumn Column)> Rectangle(int firstRow, int firstColumn, int lastRow, int lastColumn)
    {
        var columns = Columns;
        for (int r = Math.Max(0, firstRow); r <= Math.Min(lastRow, Count - 1); r++)
            for (int c = Math.Max(0, firstColumn); c <= Math.Min(lastColumn, columns.Count - 1); c++) yield return (r, columns[c]);
    }

    /// <summary>Clears a rectangle of cells (rows and indexes into <see cref="Columns"/>): times become missing, groups and names empty.</summary>
    public string? Clear(int firstRow, int firstColumn, int lastRow, int lastColumn) =>
        SetTexts([.. Rectangle(firstRow, firstColumn, lastRow, lastColumn).Select(c => (c.Row, c.Column, ""))]);

    /// <summary>Clears the given cells (for non-contiguous selections).</summary>
    public string? Clear(IEnumerable<(int Row, EditorColumn Column)> cells) => SetTexts([.. cells.Select(c => (c.Row, c.Column, ""))]);

    /// <summary>Tab-separated text of a rectangle of cells (exact times; empty for missing times).</summary>
    public string Copy(int firstRow, int firstColumn, int lastRow, int lastColumn) => Copy(
        Enumerable.Range(firstRow, Math.Max(0, lastRow - firstRow + 1)), firstColumn, lastColumn);

    /// <summary>Tab-separated text of the given rows (in order) and a column range.</summary>
    public string Copy(IEnumerable<int> rows, int firstColumn, int lastColumn)
    {
        var columns = Columns;
        var sb = new StringBuilder();
        foreach (int r in rows.Where(r => r >= 0 && r < Count))
        {
            for (int c = firstColumn; c <= lastColumn && c < columns.Count; c++)
            {
                if (c > firstColumn) sb.Append('\t');
                sb.Append(Text(r, columns[c], exact: true).Replace('\t', ' ').Replace('\n', ' '));
            }
            sb.Append('\n');
        }
        return sb.ToString();
    }

    /// <summary>
    /// Pastes tab/line-separated values at the first cell of a selection. A single value fills the whole selection. All
    /// values are checked first; nothing changes if one is invalid or the block does not fit.
    /// </summary>
    public string? Paste(int firstRow, int firstColumn, int lastRow, int lastColumn, string text)
    {
        if (text.Length == 0) return "Nothing to paste.";
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').TrimEnd('\n').Split('\n').Select(l => l.Split('\t')).ToList();
        if (lines.Count == 1 && lines[0].Length == 1)
            return SetTexts([.. Rectangle(firstRow, firstColumn, lastRow, lastColumn).Select(c => (c.Row, c.Column, lines[0][0]))]);
        var columns = Columns;
        int width = lines.Max(l => l.Length);
        if (firstRow + lines.Count > Count || firstColumn + width > columns.Count)
            return $"The pasted block ({lines.Count} × {width}) does not fit at this cell.";
        var cells = new List<(int, EditorColumn, string)>();
        for (int i = 0; i < lines.Count; i++)
            for (int j = 0; j < lines[i].Length; j++) cells.Add((firstRow + i, columns[firstColumn + j], lines[i][j]));
        return SetTexts(cells);
    }

    private void SetValue(int row, EditorColumn column, TimeSpan? value, TimingMethod method)
    {
        var s = _run.Segments[row];
        switch (column.Kind)
        {
            case EditorColumnKind.SplitTime:
                s.PersonalBestSplitTime = With(s.PersonalBestSplitTime, method, value);
                LowerGold(row, method);
                if (NextSplit(row, method) is int next) LowerGold(next, method);
                break;
            case EditorColumnKind.SegmentTime:
                var old = s.PersonalBestSplitTime[method];
                var split = value is { } duration ? PreviousSplit(row, method) + duration : (TimeSpan?)null;
                s.PersonalBestSplitTime = With(s.PersonalBestSplitTime, method, split);
                if (old is { } o && split is { } n)
                {
                    // Later splits move with this segment, so their own segment times stay the same.
                    for (int i = row + 1; i < Count; i++)
                        if (_run.Segments[i].PersonalBestSplitTime[method] is { } t)
                            _run.Segments[i].PersonalBestSplitTime = With(_run.Segments[i].PersonalBestSplitTime, method, t + (n - o));
                }
                else if (NextSplit(row, method) is int following) LowerGold(following, method);
                LowerGold(row, method);
                break;
            case EditorColumnKind.BestSegment:
                s.BestSegmentTime = With(s.BestSegmentTime, method, value);
                break;
            default:
                s.Comparisons[column.Comparison!] = With(s.Comparisons.GetValueOrDefault(column.Comparison!), method, value);
                break;
        }
    }

    private int? NextSplit(int row, TimingMethod method)
    {
        for (int i = row + 1; i < Count; i++)
            if (_run.Segments[i].PersonalBestSplitTime[method] is not null) return i;
        return null;
    }

    /// <summary>
    /// A PB segment faster than the best segment becomes the new best segment (as LiveSplit does). Only when the PB time
    /// really covers this one segment, i.e. the previous split has a time.
    /// </summary>
    private void LowerGold(int row, TimingMethod method)
    {
        if (row > 0 && _run.Segments[row - 1].PersonalBestSplitTime[method] is null) return;
        if (Get(row, EditorColumn.SegmentTime, method) is not { } d || d < TimeSpan.Zero) return;
        var s = _run.Segments[row];
        if (s.BestSegmentTime[method] is not { } gold || d < gold) s.BestSegmentTime = With(s.BestSegmentTime, method, d);
    }

    private static TimePair With(TimePair pair, TimingMethod method, TimeSpan? value) =>
        method == TimingMethod.RealTime ? pair with { RealTime = value } : pair with { GameTime = value };

    // ------------------------------------------------------------------ resets (both timing methods)

    public string? ResetPersonalBest() => Mutate(() =>
    {
        foreach (var s in _run.Segments) s.PersonalBestSplitTime = TimePair.Empty;
        return null;
    }, timing: true);

    public string? ResetBestSegments() => Mutate(() =>
    {
        foreach (var s in _run.Segments) s.BestSegmentTime = TimePair.Empty;
        return null;
    }, timing: true);

    public string? ClearSegmentHistory() => Mutate(() =>
    {
        foreach (var s in _run.Segments) s.ReplaceHistory(new HistoryMap());
        return null;
    }, timing: true);

    /// <summary>
    /// Removes the attempt history and the segment history recorded for those attempts (new attempts are numbered from
    /// the history, so stale segment history would otherwise mix with them). The attempt count is kept.
    /// </summary>
    public string? ClearAttemptHistory() => Mutate(() =>
    {
        _run.AttemptHistory.Clear();
        foreach (var s in _run.Segments) s.ReplaceHistory(new HistoryMap());
        return null;
    }, timing: true);

    public string? ResetAttemptCount() => Mutate(() =>
    {
        _run.AttemptCount = 0;
        return null;
    }, timing: true);

    /// <summary>
    /// Removes every time (PB, best segments, custom comparison times, segment and attempt history, attempt count).
    /// Keeps segments, names, groups, icons, comparison names, offset, metadata and autosplitter settings.
    /// </summary>
    public string? ResetAllTiming() => Mutate(() =>
    {
        _run.AttemptHistory.Clear();
        _run.AttemptCount = 0;
        foreach (var s in _run.Segments)
        {
            s.PersonalBestSplitTime = TimePair.Empty;
            s.BestSegmentTime = TimePair.Empty;
            s.ReplaceHistory(new HistoryMap());
            foreach (var c in s.Comparisons.Keys.ToList()) s.Comparisons[c] = TimePair.Empty;
        }
        return null;
    }, timing: true);

    // ------------------------------------------------------------------ run and segment properties

    public string? SetGame(string game) => Mutate(() => { _run.GameName = game.Trim(); return null; });
    public string? SetCategory(string category) => Mutate(() => { _run.CategoryName = category.Trim(); return null; });
    /// <summary>Platform, region, run id and variables (see <see cref="RunMetadataValues"/>); unknown metadata is kept.</summary>
    public RunMetadataValues Metadata => RunMetadataValues.Parse(_run.MetadataXml);

    public string? SetMetadata(RunMetadataValues values) => Mutate(() =>
    {
        if (values.Validate() is { } error) return error;
        if (values == Metadata || Same(values, Metadata)) return null;
        _run.MetadataXml = values.Apply(_run.MetadataXml);
        return null;
    });

    private static bool Same(RunMetadataValues a, RunMetadataValues b) =>
        a.RunId.Trim() == b.RunId && a.Platform.Trim() == b.Platform && a.UsesEmulator == b.UsesEmulator && a.Region.Trim() == b.Region &&
        a.Variables.Select(v => (v.Name.Trim(), v.Value)).SequenceEqual(b.Variables.Select(v => (v.Name, v.Value))) &&
        a.CustomVariables.Select(v => (v.Name.Trim(), v.Value)).SequenceEqual(b.CustomVariables.Select(v => (v.Name, v.Value)));

    public string? SetOffset(TimeSpan offset) => Mutate(() => { _run.Offset = offset; return null; });

    public string? SetAttemptCount(int count) => Mutate(() =>
    {
        if (count < 0) return "The attempt count cannot be negative.";
        _run.AttemptCount = count;
        return null;
    }, timing: true);

    public string? SetName(int row, string name) => Mutate(() => { _run.Segments[row].Name = name; return null; });
    public string? SetGroup(int row, string group) => Mutate(() => { _groups[row] = group.Trim(); return null; });
    public string? SetIcon(int row, string? icon) => SetIcons([row], icon);

    /// <summary>Sets (or with null removes) the icon of several segments as one change.</summary>
    public string? SetIcons(IEnumerable<int> rows, string? icon) => Mutate(() =>
    {
        foreach (int row in rows) _run.Segments[row].Icon = string.IsNullOrEmpty(icon) ? null : icon;
        return null;
    });
    public string? SetGameIcon(string? icon) => Mutate(() => { _run.GameIcon = string.IsNullOrEmpty(icon) ? null : icon; return null; });

    // ------------------------------------------------------------------ structure

    /// <summary>
    /// Inserts an empty segment at <paramref name="at"/>; it joins <paramref name="group"/>, or by default the section it
    /// lands inside.
    /// </summary>
    public string? Insert(int at, string name = "", string? group = null) => Mutate(() =>
    {
        at = Math.Clamp(at, 0, Count);
        group = group?.Trim() ?? (at > 0 && at < Count && _groups[at - 1] == _groups[at] ? _groups[at] : "");
        _run.Segments.Insert(at, new Segment(name));
        _groups.Insert(at, group);
        return null;
    });

    /// <summary>
    /// Removes segments. The time of a removed segment is not lost: its history and duration merge into the next segment
    /// (as one longer segment), whose best segment is recalculated from the merged times. PB and comparison split times
    /// of the remaining segments are unchanged. Removing the last segment drops its times.
    /// </summary>
    public string? Remove(IEnumerable<int> rows) => Mutate(() =>
    {
        var remove = rows.Distinct().Where(r => r >= 0 && r < Count).OrderDescending().ToList();
        if (remove.Count == 0) return null;
        if (remove.Count >= Count) return "At least one segment is needed.";
        foreach (int r in remove)
        {
            if (r + 1 < Count) MergeInto(_run.Segments[r], _run.Segments[r + 1], r);
            _run.Segments.RemoveAt(r);
            _groups.RemoveAt(r);
        }
        return null;
    }, timing: true);

    private void MergeInto(Segment removed, Segment next, int removedIndex)
    {
        var merged = new HistoryMap();
        foreach (var (attempt, nextTime) in next.SegmentHistory)
        {
            if (!removed.SegmentHistory.TryGetValue(attempt, out var removedTime)) { merged[attempt] = nextTime; continue; }
            merged[attempt] = new TimePair(Combine(removedTime.RealTime, nextTime.RealTime), Combine(removedTime.GameTime, nextTime.GameTime));
        }
        // Attempts that ended in the removed segment never reached the next one; they are not part of its history.
        next.ReplaceHistory(merged);

        TimeSpan? Gold(TimingMethod m)
        {
            // A segment without any time (e.g. one just inserted) adds nothing: the next segment's gold stays.
            if (removed.BestSegmentTime[m] is null && removed.PersonalBestSplitTime[m] is null && removed.SegmentHistory.Values.All(v => v[m] is null))
                return next.BestSegmentTime[m];
            var candidates = merged.Values.Select(v => v[m]).Where(v => v is { } t && t >= TimeSpan.Zero).Select(v => v!.Value).ToList();
            var start = removedIndex == 0 ? TimeSpan.Zero : _run.Segments[removedIndex - 1].PersonalBestSplitTime[m];
            if (start is { } a && next.PersonalBestSplitTime[m] is { } b && b >= a) candidates.Add(b - a);
            if (candidates.Count > 0) return candidates.Min();
            return removed.BestSegmentTime[m] + next.BestSegmentTime[m];
        }
        next.BestSegmentTime = new TimePair(Gold(TimingMethod.RealTime), Gold(TimingMethod.GameTime));
    }

    /// <summary>A skipped removed segment (no time) already counts inside the next segment's time.</summary>
    private static TimeSpan? Combine(TimeSpan? removed, TimeSpan? next) => removed is null ? next : removed + next;

    /// <summary>
    /// Moves segments (kept in their order) so the first lands at <paramref name="target"/> among the remaining segments.
    /// Each segment keeps its own PB and comparison segment durations, best segment, history and icon; cumulative split
    /// times are recalculated so the final time stays the same.
    /// </summary>
    public string? Move(IEnumerable<int> rows, int target) => Mutate(() =>
    {
        var moving = rows.Distinct().Where(r => r >= 0 && r < Count).Order().ToList();
        if (moving.Count == 0) return null;
        var columns = new List<EditorColumn> { EditorColumn.SplitTime }.Concat(_run.CustomComparisons.Select(EditorColumn.For)).ToList();
        var durations = new Dictionary<Segment, Dictionary<(EditorColumn, TimingMethod), TimeSpan?>>();
        for (int i = 0; i < Count; i++)
        {
            var d = durations[_run.Segments[i]] = [];
            foreach (var column in columns)
                foreach (var m in Methods) d[(column, m)] = Duration(i, column, m);
        }
        var items = Enumerable.Range(0, Count).Select(i => (Segment: _run.Segments[i], Group: _groups[i])).ToList();
        var picked = moving.Select(i => items[i]).ToList();
        var rest = items.Where((_, i) => !moving.Contains(i)).ToList();
        rest.InsertRange(Math.Clamp(target, 0, rest.Count), picked);
        if (rest.Select(x => x.Segment).SequenceEqual(_run.Segments)) return null;
        _run.Segments.Clear();
        _run.Segments.AddRange(rest.Select(x => x.Segment));
        _groups = [.. rest.Select(x => x.Group)];
        foreach (var column in columns)
            foreach (var m in Methods)
            {
                TimeSpan running = TimeSpan.Zero;
                foreach (var s in _run.Segments)
                {
                    TimeSpan? value = durations[s][(column, m)] is { } d ? running += d : null;
                    if (column.Kind == EditorColumnKind.SplitTime) s.PersonalBestSplitTime = With(s.PersonalBestSplitTime, m, value);
                    else if (s.Comparisons.ContainsKey(column.Comparison!) || value is not null)
                        s.Comparisons[column.Comparison!] = With(s.Comparisons.GetValueOrDefault(column.Comparison!), m, value);
                }
            }
        return null;
    }, timing: true);

    private static readonly TimingMethod[] Methods = [TimingMethod.RealTime, TimingMethod.GameTime];

    /// <summary>The duration a cumulative column gives one segment (measured from the last earlier time in that column).</summary>
    private TimeSpan? Duration(int row, EditorColumn column, TimingMethod method)
    {
        if (Get(row, column, method) is not { } t) return null;
        for (int i = row - 1; i >= 0; i--)
            if (Get(i, column, method) is { } p) return t - p;
        return t;
    }

    // ------------------------------------------------------------------ comparisons

    /// <summary>Null when <paramref name="name"/> can be used for a new or renamed custom comparison; otherwise why not.</summary>
    public string? ValidateComparisonName(string name, string? renaming = null)
    {
        name = name.Trim();
        if (name.Length == 0) return "Enter a comparison name.";
        if (name.Length > MaxComparisonName) return $"Comparison names can have at most {MaxComparisonName} characters.";
        if (name.Any(char.IsControl)) return "Comparison names cannot contain control characters.";
        if (ReservedComparisons.Any(r => string.Equals(r, name, StringComparison.OrdinalIgnoreCase)))
            return $"\"{name}\" is a built-in comparison name.";
        if (name.StartsWith(RacePrefix, StringComparison.OrdinalIgnoreCase)) return $"Names starting with {RacePrefix} are reserved for races.";
        if (_run.CustomComparisons.Any(c => c != renaming && string.Equals(c, name, StringComparison.OrdinalIgnoreCase)))
            return $"A comparison named \"{name}\" already exists.";
        return null;
    }

    /// <summary>Adds an empty custom comparison, or one starting as a copy of the Personal Best split times.</summary>
    public string? AddComparison(string name, bool copyPersonalBest = false) => Mutate(() =>
    {
        if (ValidateComparisonName(name) is { } error) return error;
        name = name.Trim();
        _run.CustomComparisons.Add(name);
        if (copyPersonalBest)
            foreach (var s in _run.Segments) s.Comparisons[name] = s.PersonalBestSplitTime;
        return null;
    }, timing: true);

    public string? RenameComparison(string oldName, string newName) => Mutate(() =>
    {
        int index = _run.CustomComparisons.IndexOf(oldName);
        if (index < 0) return $"There is no comparison named {oldName}.";
        newName = newName.Trim();
        if (newName == oldName) return null;
        if (ValidateComparisonName(newName, renaming: oldName) is { } error) return error;
        _run.CustomComparisons[index] = newName;
        foreach (var s in _run.Segments)
            if (s.Comparisons.Remove(oldName, out var t)) s.Comparisons[newName] = t;
        return null;
    }, timing: true);

    public string? RemoveComparison(string name) => Mutate(() =>
    {
        if (!_run.CustomComparisons.Remove(name)) return $"There is no comparison named {name}.";
        foreach (var s in _run.Segments) s.Comparisons.Remove(name);
        return null;
    }, timing: true);

    /// <summary>Adds a custom comparison with the times of another one (Personal Best, custom or generated; both timing methods).</summary>
    public string? DuplicateComparison(string source, string name) => Mutate(() =>
    {
        if (ValidateComparisonName(name) is { } error) return error;
        var real = ComparisonGenerator.Generate(_run, source, TimingMethod.RealTime, SimpleSumOfBest);
        var game = ComparisonGenerator.Generate(_run, source, TimingMethod.GameTime, SimpleSumOfBest);
        if (real is null || game is null) return $"There is no comparison named {source}.";
        name = name.Trim();
        _run.CustomComparisons.Add(name);
        for (int i = 0; i < Count; i++) _run.Segments[i].Comparisons[name] = new TimePair(real[i], game[i]);
        return null;
    }, timing: true);

    /// <summary>
    /// Copies the split times of <paramref name="source"/> (any comparison) into the custom comparison
    /// <paramref name="target"/>, for one timing method or both (null). The other method is left untouched.
    /// </summary>
    public string? CopyComparisonTimes(string source, string target, TimingMethod? method) => Mutate(() =>
    {
        if (!_run.CustomComparisons.Contains(target)) return $"Times can only be copied into a custom comparison.";
        if (source == target) return "Choose a different comparison to copy from.";
        foreach (var m in method is { } only ? [only] : new[] { TimingMethod.RealTime, TimingMethod.GameTime })
        {
            var times = ComparisonGenerator.Generate(_run, source, m, SimpleSumOfBest);
            if (times is null) return $"There is no comparison named {source}.";
            for (int i = 0; i < Count; i++)
            {
                var s = _run.Segments[i];
                s.Comparisons[target] = s.Comparisons.GetValueOrDefault(target).With(m, times[i]);
            }
        }
        return null;
    }, timing: true);

    /// <summary>
    /// How another run's Personal Best would be imported as a comparison (LiveSplit's "Import Comparison"): segments are
    /// matched by name (case-insensitive, in order); the last segment always matches the last.
    /// </summary>
    public ComparisonImport PreviewImport(Run other)
    {
        var map = new int?[other.Segments.Count];
        int maxMatched = -1;
        for (int k = 0; k < other.Segments.Count; k++)
        {
            if (k == other.Segments.Count - 1) { map[k] = Count - 1; break; }
            // LiveSplit compares the stored names; here both sides are compared without subsplit notation ("-", "{Group}").
            string wanted = Subsplits.RawName(other.Segments[k].Name).Trim().ToLowerInvariant();
            for (int i = maxMatched + 1; i < Count; i++)
                if (_run.Segments[i].Name.Trim().ToLowerInvariant() == wanted)
                {
                    map[k] = i;
                    maxMatched = i;
                    break;
                }
        }
        var targets = new TimePair?[Count];
        for (int k = 0; k < map.Length; k++)
            if (map[k] is { } i) targets[i] = other.Segments[k].PersonalBestSplitTime;
        var unmatchedSource = Enumerable.Range(0, map.Length).Where(k => map[k] is null).Select(k => other.Segments[k].Name).ToList();
        var unmatchedTarget = Enumerable.Range(0, Count).Where(i => targets[i] is null).Select(i => _run.Segments[i].Name).ToList();
        bool hasTimes = other.Segments.Any(s => s.PersonalBestSplitTime.RealTime is not null || s.PersonalBestSplitTime.GameTime is not null);
        return new ComparisonImport(targets, unmatchedSource, unmatchedTarget, hasTimes);
    }

    /// <summary>
    /// Imports another run's Personal Best as a new custom comparison (see <see cref="PreviewImport"/>). Times that would
    /// go backwards are raised to the previous split, as LiveSplit's FixSplits does for comparisons; nothing else in the
    /// run changes.
    /// </summary>
    public string? ImportComparison(Run other, string name) => Mutate(() =>
    {
        if (ValidateComparisonName(name) is { } error) return error;
        var import = PreviewImport(other);
        if (!import.HasTimes) return "That splits file has no Personal Best times to import.";
        name = name.Trim();
        _run.CustomComparisons.Add(name);
        for (int i = 0; i < Count; i++) _run.Segments[i].Comparisons[name] = import.Times[i] ?? default;
        foreach (var m in new[] { TimingMethod.RealTime, TimingMethod.GameTime })
        {
            TimeSpan previous = TimeSpan.Zero;
            foreach (var s in _run.Segments)
            {
                if (s.Comparisons[name][m] is not { } t) continue;
                if (t < previous) s.Comparisons[name] = s.Comparisons[name].With(m, previous);
                else previous = t;
            }
        }
        return null;
    }, timing: true);

    /// <summary>
    /// Fills a custom comparison (created when missing) with goal split times for <paramref name="target"/> on one timing
    /// method (livesplit-core's goal comparison). The other method's times are kept.
    /// </summary>
    public string? GenerateGoalComparison(string name, TimingMethod method, TimeSpan target, out GoalResult? result)
    {
        GoalResult? generated = null;
        string? error = Mutate(() =>
        {
            name = name.Trim();
            if (!_run.CustomComparisons.Contains(name))
            {
                if (ValidateComparisonName(name) is { } invalid) return invalid;
                _run.CustomComparisons.Add(name);
            }
            generated = GoalComparison.Generate(_run, method, target);
            if (generated.CoveredSegments == 0) return "There is no recorded segment history to build a goal from.";
            for (int i = 0; i < Count; i++)
            {
                var s = _run.Segments[i];
                s.Comparisons[name] = s.Comparisons.GetValueOrDefault(name).With(method, generated.SplitTimes[i]);
            }
            return null;
        }, timing: true);
        result = generated;
        return error;
    }

    // ------------------------------------------------------------------ history

    /// <summary>Deletes attempts and their segment history (golds, PB and the attempt counter are kept).</summary>
    public string? DeleteAttempts(IReadOnlyCollection<int> ids) => Mutate(() =>
    {
        if (ids.Count == 0) return null;
        var set = ids.ToHashSet();
        _run.AttemptHistory.RemoveAll(a => set.Contains(a.Index));
        foreach (var s in _run.Segments)
            if (s.SegmentHistory.Keys.Any(set.Contains))
            {
                var h = Own(s);
                foreach (int id in set) h.Remove(id);
            }
        return null;
    }, timing: true);

    /// <summary>Removes single segment history entries (segment index, attempt id).</summary>
    public string? RemoveHistoryEntries(IReadOnlyCollection<(int Segment, int Attempt)> entries) => Mutate(() =>
    {
        foreach (var (segment, attempt) in entries)
        {
            if (segment < 0 || segment >= Count) return "That segment no longer exists.";
            if (_run.Segments[segment].SegmentHistory.ContainsKey(attempt)) Own(_run.Segments[segment]).Remove(attempt);
        }
        return null;
    }, timing: true);

    /// <summary>Clean Sum of Best: removes the accepted entries in LiveSplit's order. Returns the entries removed.</summary>
    public List<SumOfBestCleanup> CleanSumOfBest(IReadOnlyCollection<SumOfBestCleanup> accepted)
    {
        var removed = new List<SumOfBestCleanup>();
        Mutate(() =>
        {
            foreach (int end in accepted.Select(c => c.EndIndex).Distinct())
                if (end >= 0 && end < Count) Own(_run.Segments[end]);
            removed = SumOfBestCleaner.Apply(_run, accepted);
            return null;
        }, timing: true);
        return removed;
    }

    // ------------------------------------------------------------------ undo, build

    public bool Undo() => Step(_undo, _redo);
    public bool Redo() => Step(_redo, _undo);

    private bool Step(List<Snapshot> from, List<Snapshot> to)
    {
        if (from.Count == 0) return false;
        to.Add(Capture());
        Restore(from[^1]);
        from.RemoveAt(from.Count - 1);
        TimingChanged = true; // conservative: the caller backs the old file up before applying
        Changed?.Invoke();
        return true;
    }

    /// <summary>
    /// The edited run, with groups written as LiveSplit subsplit notation. When the names and groups are unchanged the
    /// original names are kept verbatim.
    /// </summary>
    public Run Build()
    {
        var run = _run.Clone();
        var rows = Enumerable.Range(0, Count).Select(i => (Name: _run.Segments[i].Name, Group: _groups[i])).ToList();
        var names = rows.SequenceEqual(_decoded) ? _originalNames : Subsplits.Encode(rows);
        for (int i = 0; i < run.Segments.Count; i++) run.Segments[i].Name = names[i];
        return run;
    }

    /// <summary>After the caller applied <paramref name="applied"/> (from <see cref="Build"/>): the editor is clean again.</summary>
    public void MarkApplied(Run applied)
    {
        _originalNames = [.. applied.Segments.Select(s => s.Name)];
        _decoded = [.. Enumerable.Range(0, Count).Select(i => (_run.Segments[i].Name, _groups[i]))];
        _savedFingerprint = _fingerprint;
        TimingChanged = false;
        Changed?.Invoke();
    }

    // Undo steps share the segment histories (the largest part of a run); an edit that changes a history replaces it
    // with a new collection first (see Own), so snapshots never change.
    private Snapshot Capture() => new(_run.Clone(shareHistory: true), [.. _groups], _fingerprint);

    /// <summary>A history this edit may change: copied once per edit, so undo snapshots keep the old one.</summary>
    private HistoryMap Own(Segment s)
    {
        if (_owned.Contains(s.SegmentHistory)) return s.SegmentHistory;
        var copy = s.SegmentHistory.Copy(); // a library history: a new view with its own changes (no history copied)
        s.ReplaceHistory(copy);
        _owned.Add(copy);
        return copy;
    }

    private readonly HashSet<HistoryMap> _owned = new(ReferenceEqualityComparer.Instance);

    private void Restore(Snapshot s)
    {
        _owned.Clear();
        _run = s.Run;
        _groups = s.Groups;
        _fingerprint = s.Fingerprint;
    }

    private string? Mutate(Func<string?> change, bool timing = false)
    {
        _owned.Clear();
        var before = Capture();
        string? error;
        try { error = change(); }
        catch
        {
            Restore(before);
            throw;
        }
        if (error is not null)
        {
            Restore(before);
            return error;
        }
        var fingerprint = ComputeFingerprint();
        if (fingerprint == before.Fingerprint) return null;
        _undo.Add(before);
        if (_undo.Count > MaxUndo) _undo.RemoveAt(0);
        _redo.Clear();
        _fingerprint = fingerprint;
        if (timing) TimingChanged = true;
        Changed?.Invoke();
        return null;
    }

    private (ulong, ulong) ComputeFingerprint()
    {
        var (a, b) = LssFile.EditHash(_run);
        ulong g = 1469598103934665603UL;
        foreach (string group in _groups)
        {
            foreach (char c in group) g = (g ^ c) * 1099511628211UL;
            g = (g ^ 0x1F) * 1099511628211UL;
        }
        return (a ^ g, b + g * 31);
    }
}

/// <summary>Time text for the splits editor: "h:mm:ss.fffffff", "m:ss.fff" or plain seconds; empty means no time.</summary>
/// <summary>
/// A comparison import preview: <see cref="Times"/> per segment of this run (null where nothing matched); the
/// segment names that did not match on either side.
/// </summary>
public sealed record ComparisonImport(TimePair?[] Times, IReadOnlyList<string> UnmatchedSource, IReadOnlyList<string> UnmatchedTarget, bool HasTimes)
{
    public int Matched => Times.Count(t => t is not null);
}

public static class TimeText
{
    public const string Help = "Use h:mm:ss.fff, m:ss.fff or seconds (for example 1:23.456). Leave it empty for no time.";
    private static readonly TimeSpan Max = TimeSpan.FromHours(10000);

    /// <summary>
    /// Formats a time. Display form truncates to milliseconds; the exact form shows every stored digit (at least three
    /// decimals) so editing it without changes reproduces the value.
    /// </summary>
    public static string Format(TimeSpan? time, bool exact = false)
    {
        if (time is not { } t) return "";
        string sign = t < TimeSpan.Zero ? "-" : "";
        if (t < TimeSpan.Zero) t = t.Negate();
        long hours = (long)t.TotalHours;
        string fraction = (t.Ticks % TimeSpan.TicksPerSecond).ToString("0000000", CultureInfo.InvariantCulture);
        fraction = exact ? fraction.TrimEnd('0').PadRight(3, '0') : fraction[..3];
        return hours > 0
            ? $"{sign}{hours}:{t.Minutes:00}:{t.Seconds:00}.{fraction}"
            : $"{sign}{t.Minutes}:{t.Seconds:00}.{fraction}";
    }

    /// <summary>Parses typed time text; empty or "-" is a missing time. Negative values only when allowed (the start offset).</summary>
    public static bool TryParse(string? text, out TimeSpan? value, out string? error, bool allowNegative = false)
    {
        value = null;
        error = null;
        string s = (text ?? "").Trim();
        if (s.Length == 0 || s is "-" or "—" or "–") return true;
        bool negative = s.StartsWith('-');
        if (negative)
        {
            if (!allowNegative) { error = "Times cannot be negative. " + Help; return false; }
            s = s[1..].Trim();
        }
        string[] parts = s.Split(':');
        if (parts.Length > 3) { error = Help; return false; }
        string last = parts[^1].Replace(',', '.');
        string[] secondParts = last.Split('.');
        if (secondParts.Length > 2 || secondParts[0].Length == 0 && parts.Length > 1 || secondParts.Length == 2 && secondParts[1].Length is 0 or > 7)
        {
            error = secondParts.Length == 2 && secondParts[1].Length > 7 ? "Times have at most 7 decimal places (100 ns)." : Help;
            return false;
        }
        long ticks;
        try
        {
            checked
            {
                long whole = 0;
                for (int i = 0; i < parts.Length - 1; i++)
                {
                    if (!Digits(parts[i]) || i > 0 && long.Parse(parts[i], CultureInfo.InvariantCulture) >= 60) { error = Help; return false; }
                    whole = whole * 60 + long.Parse(parts[i], CultureInfo.InvariantCulture);
                }
                string secText = secondParts[0].Length == 0 ? "0" : secondParts[0];
                if (!Digits(secText) || parts.Length > 1 && long.Parse(secText, CultureInfo.InvariantCulture) >= 60) { error = Help; return false; }
                if (secondParts.Length == 2 && !Digits(secondParts[1])) { error = Help; return false; }
                long seconds = whole * 60 + long.Parse(secText, CultureInfo.InvariantCulture);
                long fraction = secondParts.Length == 2 ? long.Parse(secondParts[1].PadRight(7, '0'), CultureInfo.InvariantCulture) : 0;
                ticks = seconds * TimeSpan.TicksPerSecond + fraction;
            }
        }
        catch (Exception ex) when (ex is OverflowException or FormatException)
        {
            error = "That time is too long.";
            return false;
        }
        var t = TimeSpan.FromTicks(ticks);
        if (t > Max) { error = "That time is too long."; return false; }
        value = negative ? t.Negate() : t;
        return true;
    }

    private static bool Digits(string s) => s.Length > 0 && s.Length <= 12 && s.All(char.IsAsciiDigit);
}

/// <summary>
/// Segment and game icons in LiveSplit's .lss form: a base64 .NET binary-serialised System.Drawing.Bitmap whose "Data"
/// member holds the image file. Only the wrapper is written; the image bytes are kept as given.
/// </summary>
public static class IconBlob
{
    public const int MaxImageBytes = 1024 * 1024;

    /// <summary>The .lss icon text for PNG, JPEG, GIF or BMP bytes, or null with a reason.</summary>
    public static string? Encode(byte[] image, out string? error)
    {
        error = null;
        if (image.Length == 0) { error = "The image file is empty."; return null; }
        if (image.Length > MaxImageBytes) { error = $"Icons can be at most {MaxImageBytes / 1024} KB."; return null; }
        if (!IsImage(image)) { error = "Only PNG, JPEG, GIF and BMP images can be used as icons."; return null; }
        using var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true))
        {
            w.Write((byte)0x00); w.Write(1); w.Write(-1); w.Write(1); w.Write(0);                     // header
            w.Write((byte)0x0C); w.Write(2);                                                           // library
            w.Write("System.Drawing, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b03f5f7f11d50a3a");
            w.Write((byte)0x05); w.Write(1); w.Write("System.Drawing.Bitmap"); w.Write(1); w.Write("Data"); // class
            w.Write((byte)0x07); w.Write((byte)0x02); w.Write(2);                                     // byte[] member
            w.Write((byte)0x09); w.Write(3);                                                           // reference
            w.Write((byte)0x0F); w.Write(3); w.Write(image.Length); w.Write((byte)0x02); w.Write(image); // array
            w.Write((byte)0x0B);                                                                       // end
        }
        return Convert.ToBase64String(ms.ToArray());
    }

    public static bool IsImage(ReadOnlySpan<byte> data) =>
        data.StartsWith((byte[])[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]) || data.StartsWith((byte[])[0xFF, 0xD8, 0xFF]) ||
        data.StartsWith("GIF8"u8) || data.Length > 26 && data.StartsWith("BM"u8);
}
