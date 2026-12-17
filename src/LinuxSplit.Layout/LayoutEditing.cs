namespace LinuxSplit.Layout;

/// <summary>Groups shown when adding components (LiveSplit's categories plus Other).</summary>
public enum ComponentCategory { Timing, Splits, Comparisons, Statistics, Information, Graphics, Audio, Other }

/// <summary>A component type that can be added: its stored type key, name, category and a one-line description.</summary>
public sealed record ComponentInfo(string Type, string Name, ComponentCategory Category, string Description)
{
    /// <summary>Case-insensitive match on the name, category or description (empty query matches everything).</summary>
    public bool Matches(string? query)
    {
        if (string.IsNullOrWhiteSpace(query)) return true;
        return query.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(word =>
            Name.Contains(word, StringComparison.OrdinalIgnoreCase) || Description.Contains(word, StringComparison.OrdinalIgnoreCase) ||
            Category.ToString().Contains(word, StringComparison.OrdinalIgnoreCase));
    }
}

/// <summary>Every component that can be added from the Layout Editor, in a stable order.</summary>
public static class ComponentCatalogue
{
    public static readonly IReadOnlyList<ComponentInfo> All =
    [
        new("timer", "Timer", ComponentCategory.Timing, "The run timer, with its own timing method, precision and colours."),
        new("detailedTimer", "Detailed Timer", ComponentCategory.Timing, "The timer with a segment timer and the segment's time in two comparisons."),
        new("manualGameTime", "Manual Game Time", ComponentCategory.Timing, "Type in game times for games without an autosplitter."),
        new("splits", "Splits", ComponentCategory.Splits, "The list of splits with deltas and split times."),
        new("subsplits", "Subsplits", ComponentCategory.Splits, "Splits grouped into sections (\"-\" subsplits and {Section} names), collapsible."),
        new("delta", "Delta", ComponentCategory.Comparisons, "How far ahead or behind the comparison the run is."),
        new("comparisonTime", "Comparison Time", ComponentCategory.Comparisons, "A comparison's split or final time."),
        new("currentComparison", "Current Comparison", ComponentCategory.Comparisons, "The name of the comparison the timer compares against."),
        new("previousSegment", "Previous Segment", ComponentCategory.Statistics, "Time gained or lost in the last segment (live while it is being lost)."),
        new("sumOfBest", "Sum of Best", ComponentCategory.Statistics, "The best possible time: the sum of the best segments."),
        new("runPrediction", "Current Pace", ComponentCategory.Statistics, "The final time if the rest of the run goes like the comparison (also Best Possible Time, Predicted Time)."),
        new("possibleTimeSave", "Possible Time Save", ComponentCategory.Statistics, "How much faster the current segment could be: its comparison time minus its best segment."),
        new("totalPossibleTimeSave", "Total Possible Time Save", ComponentCategory.Statistics, "Possible time save summed over the rest of the run."),
        new("pbChance", "PB Chance", ComponentCategory.Statistics, "How likely this attempt beats the Personal Best, judged from your recorded segment times."),
        new("totalPlaytime", "Total Playtime", ComponentCategory.Statistics, "Time spent in all attempts of these splits, including the current one."),
        new("title", "Title", ComponentCategory.Information, "Game, category, attempt count and the game icon."),
        new("text", "Text", ComponentCategory.Information, "Fixed text, or a label with a value."),
        new("autosplitterStatus", "Autosplitter Status", ComponentCategory.Information, "Whether the autosplitter is attached to the game."),
        new("counter", "Counter", ComponentCategory.Information, "A number you change with the Counter hotkeys (deaths, attempts at a trick…)."),
        new("hotkeyIndicator", "Hotkey Indicator", ComponentCategory.Information, "A thin bar showing whether global hotkeys are on (green) or off (red)."),
        new("currentTimingMethod", "Current Timing Method", ComponentCategory.Information, "Whether the timer shows Real Time or Game Time."),
        new("graph", "Graph", ComponentCategory.Graphics, "The run's delta at every split as a graph, ahead and behind (LiveSplit's Graph)."),
        new("separator", "Separator", ComponentCategory.Graphics, "A thin line between components."),
        new("blankSpace", "Blank Space", ComponentCategory.Graphics, "Empty space of a chosen height."),
        new("sound", "Sound Effects", ComponentCategory.Audio, "Plays sounds on timer events: start, splits (ahead/behind, best segment), personal best, reset and more."),
    ];

    public static ComponentInfo? Find(string type) => All.FirstOrDefault(i => i.Type == type);

    /// <summary>The catalogue entry of an existing component (null for unsupported imported components).</summary>
    public static ComponentInfo? Of(LayoutComponent component) => component is PossibleTimeSaveComponent { Total: true }
        ? Find("totalPossibleTimeSave")
        : All.FirstOrDefault(i => LayoutDocument.CreateComponent(i.Type).GetType() == component.GetType());
}

/// <summary>
/// Undo/redo for the Layout Editor: whole-document snapshots (layouts are small), merged when the same setting changes
/// repeatedly (typing, spinning a number) so one undo step restores the value before the edit started.
/// </summary>
public sealed class LayoutEditHistory
{
    public const int MaxSteps = 200;
    private readonly List<string> _undo = [], _redo = [];
    private string _current;
    private string _saved;
    private string? _mergeKey;

    public LayoutEditHistory(LayoutDocument start)
    {
        _current = start.ToJson();
        _saved = _current;
    }

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    /// <summary>True when the document differs from the last saved (or applied) state.</summary>
    public bool IsDirty => _current != _saved;

    /// <summary>
    /// Records <paramref name="after"/> as the new state. Consecutive records with the same non-null
    /// <paramref name="mergeKey"/> form one undo step. Returns false when nothing changed.
    /// </summary>
    public bool Record(LayoutDocument after, string? mergeKey = null)
    {
        string json = after.ToJson();
        if (json == _current) return false;
        if (mergeKey is null || mergeKey != _mergeKey || _undo.Count == 0)
        {
            _undo.Add(_current);
            if (_undo.Count > MaxSteps) _undo.RemoveAt(0);
        }
        _redo.Clear();
        _current = json;
        _mergeKey = mergeKey;
        return true;
    }

    /// <summary>Ends merging (the next change starts a new undo step).</summary>
    public void Seal() => _mergeKey = null;

    public LayoutDocument? Undo() => Step(_undo, _redo);
    public LayoutDocument? Redo() => Step(_redo, _undo);

    private LayoutDocument? Step(List<string> from, List<string> to)
    {
        if (from.Count == 0) return null;
        to.Add(_current);
        _current = from[^1];
        from.RemoveAt(from.Count - 1);
        _mergeKey = null;
        return LayoutDocument.FromJson(_current);
    }

    /// <summary>The current state was saved or applied.</summary>
    public void MarkSaved() => _saved = _current;

    /// <summary>The current document (a fresh copy).</summary>
    public LayoutDocument Current => LayoutDocument.FromJson(_current);
}

/// <summary>Copy and paste of component settings between components of the same type (the Enabled flag is kept).</summary>
public static class ComponentSettings
{
    public static string Copy(LayoutComponent component) => System.Text.Json.JsonSerializer.Serialize(component, LayoutJson.Options);

    /// <summary>Settings from <paramref name="copied"/> applied to a component of the same type, or null when the types differ.</summary>
    public static LayoutComponent? Paste(LayoutComponent target, string copied)
    {
        LayoutComponent? source;
        try { source = System.Text.Json.JsonSerializer.Deserialize<LayoutComponent>(copied, LayoutJson.Options); }
        catch (System.Text.Json.JsonException) { return null; }
        if (source is null || source.GetType() != target.GetType()) return null;
        source.Enabled = target.Enabled;
        return source;
    }

    /// <summary>A component of the same type with default settings (the Enabled flag is kept; imported LiveSplit data is dropped).</summary>
    public static LayoutComponent? Reset(LayoutComponent component)
    {
        if (ComponentCatalogue.Of(component) is not { } info) return null;
        var fresh = LayoutDocument.CreateComponent(info.Type);
        fresh.Enabled = component.Enabled;
        return fresh;
    }
}
