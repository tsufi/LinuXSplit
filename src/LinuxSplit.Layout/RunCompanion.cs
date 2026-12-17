using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using LinuxSplit.Timing;

namespace LinuxSplit.Configuration;

/// <summary>
/// A reference to a segment that survives renaming or reordering when it can: the name and the position it had.
/// <see cref="Resolve"/> finds it by position when the name there still matches, otherwise by a unique name; when
/// neither works it reports that the segment is gone instead of choosing another one.
/// </summary>
public sealed record SegmentRef(string Name, int Index)
{
    public static SegmentRef Of(Run run, int index) => new(run.Segments[index].Name, index);

    /// <summary>The segment's current index, or null with the reason (never a different segment).</summary>
    public (int? Index, string? Problem) Resolve(Run run)
    {
        if (Index >= 0 && Index < run.Segments.Count && run.Segments[Index].Name == Name) return (Index, null);
        var matches = Enumerable.Range(0, run.Segments.Count).Where(i => run.Segments[i].Name == Name).ToList();
        return matches.Count switch
        {
            1 => (matches[0], null),
            0 => (null, $"The segment \"{Name}\" is no longer in these splits."),
            _ => (null, $"Several segments are now called \"{Name}\"; choose the segment again."),
        };
    }
}

public sealed class SegmentText
{
    public SegmentRef Segment { get; set; } = new("", 0);
    public string Text { get; set; } = "";
}

public sealed class SegmentTarget
{
    public SegmentRef Segment { get; set; } = new("", 0);
    public TimeSpan Time { get; set; }
}

/// <summary>What to use when these splits are opened (each null: leave the current choice).</summary>
public sealed class RunProfile
{
    /// <summary>"RealTime" or "GameTime".</summary>
    public string? TimingMethod { get; set; }
    /// <summary>A comparison name (Personal Best, a custom or a generated comparison).</summary>
    public string? Comparison { get; set; }
}

/// <summary>Private notes: plain text only (never interpreted as markup or run).</summary>
public sealed class RunNotes
{
    public string Run { get; set; } = "";
    public List<SegmentText> Segments { get; set; } = [];
    /// <summary>Attempt id → note (e.g. why it was reset).</summary>
    public SortedDictionary<int, string> Attempts { get; set; } = [];
}

/// <summary>Personal goals. They never change the splits' records; progress is computed from them for display.</summary>
public sealed class RunGoals
{
    /// <summary>"RealTime" or "GameTime": the timing method the targets are in.</summary>
    public string TimingMethod { get; set; } = "RealTime";
    public TimeSpan? FullRun { get; set; }
    public TimeSpan? SumOfBest { get; set; }
    public List<SegmentTarget> Segments { get; set; } = [];
    /// <summary>Practice goal: a practice result for a saved practice section (by its id), see Practice Mode.</summary>
    public Dictionary<string, TimeSpan> Practice { get; set; } = [];
}

/// <summary>
/// LinuXSplit's own data about one set of splits that LiveSplit files have no place for: the profile used when they
/// are opened, notes and goals (Practice Mode adds its profiles). Kept in the configuration folder (runs/), one small
/// JSON file per set of splits, so the splits files themselves are never changed and stay LiveSplit-compatible.
/// </summary>
public sealed class RunCompanion
{
    public const int FormatVersion = 1;
    public const int MaxNoteLength = 20_000;
    public const int MaxAttemptNotes = 20_000;
    /// <summary>All notes together (keeps the file well below <see cref="RunCompanionStore.MaxFileBytes"/>).</summary>
    public const int MaxTotalNoteCharacters = 8_000_000;

    public int Version { get; set; } = FormatVersion;
    /// <summary>"library:UUID" or "file:/full/path.lss" (see <see cref="RunCompanionStore.Identity"/>).</summary>
    public string Identity { get; set; } = "";
    public string Game { get; set; } = "";
    public string Category { get; set; } = "";
    public RunProfile Profile { get; set; } = new();
    public RunNotes Notes { get; set; } = new();
    public RunGoals Goals { get; set; } = new();
    public List<PracticeProfile> PracticeProfiles { get; set; } = [];
    /// <summary>Values written by a newer version, kept when this version saves.</summary>
    [JsonExtensionData] public Dictionary<string, JsonElement>? Unknown { get; set; }

    /// <summary>Problems that make the data unsafe to save (too long, too many entries); null when fine.</summary>
    public string? Validate()
    {
        if (Notes.Run.Length > MaxNoteLength) return $"The run note is longer than {MaxNoteLength:N0} characters.";
        if (Notes.Segments.Any(s => s.Text.Length > MaxNoteLength)) return $"A segment note is longer than {MaxNoteLength:N0} characters.";
        if (Notes.Attempts.Count > MaxAttemptNotes || Notes.Attempts.Values.Any(t => t.Length > MaxNoteLength)) return "Too many or too long attempt notes.";
        long total = (long)Notes.Run.Length + Notes.Segments.Sum(x => (long)x.Text.Length) + Notes.Attempts.Values.Sum(t => (long)t.Length);
        if (total > MaxTotalNoteCharacters) return $"All notes together are longer than {MaxTotalNoteCharacters:N0} characters.";
        if (Goals.FullRun < TimeSpan.Zero || Goals.SumOfBest < TimeSpan.Zero || Goals.Segments.Any(s => s.Time <= TimeSpan.Zero)) return "Goals must be positive times.";
        return null;
    }

    public bool IsEmpty => Profile.TimingMethod is null && Profile.Comparison is null && Notes.Run.Length == 0 && Notes.Segments.Count == 0 &&
                           Notes.Attempts.Count == 0 && Goals.FullRun is null && Goals.SumOfBest is null && Goals.Segments.Count == 0 &&
                           Goals.Practice.Count == 0 && PracticeProfiles.Count == 0 && Unknown is null;
}

/// <summary>A saved practice section (Practice Mode): a stable id, a name and the segments it covers.</summary>
public sealed class PracticeProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public SegmentRef First { get; set; } = new("", 0);
    public SegmentRef Last { get; set; } = new("", 0);
    /// <summary>"RealTime" or "GameTime".</summary>
    public string TimingMethod { get; set; } = "RealTime";
    /// <summary>The practice comparison target kind (Practice Mode), e.g. "PersonalBest".</summary>
    public string Target { get; set; } = "PersonalBest";
    public TimeSpan? CustomTarget { get; set; }
}

/// <summary>Reads and writes <see cref="RunCompanion"/>s: one file per set of splits, written atomically.</summary>
public sealed class RunCompanionStore(string root)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>Largest notes-and-goals file read.</summary>
    public const long MaxFileBytes = 64L << 20;

    public string Directory { get; } = Path.Combine(root, "runs");

    /// <summary>The identity of splits in the library (by UUID) or in a file (by full path).</summary>
    public static string Identity(string? libraryUuid, string? file) =>
        !string.IsNullOrEmpty(libraryUuid) ? "library:" + libraryUuid : !string.IsNullOrEmpty(file) ? "file:" + Path.GetFullPath(file) : "";

    public string PathFor(string identity) =>
        Path.Combine(Directory, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(identity)))[..32] + ".json");

    /// <summary>
    /// The companion of these splits (empty when there is none yet). A damaged file is kept aside (renamed
    /// <c>.damaged-…</c>) and reported in <paramref name="problem"/>; it is never overwritten silently.
    /// </summary>
    public RunCompanion Load(string identity, out string? problem)
    {
        problem = null;
        var empty = new RunCompanion { Identity = identity };
        if (identity.Length == 0) return empty;
        string path = PathFor(identity);
        if (!File.Exists(path)) return empty;
        try
        {
            // Far above what the limits allow (20,000 notes of 20,000 characters would be larger, but are refused
            // when saving long before); a bigger file is not ours and is not read into memory.
            if (new FileInfo(path).Length > MaxFileBytes) throw new JsonException($"The file is larger than {MaxFileBytes >> 20} MiB.");
            var c = JsonSerializer.Deserialize<RunCompanion>(File.ReadAllText(path), Json);
            if (c is null || c.Identity != identity) throw new JsonException("The file belongs to other splits.");
            if (c.Version > RunCompanion.FormatVersion) problem = "Notes and goals were saved by a newer LinuXSplit; values it added are kept.";
            return c;
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            string aside = $"{path}.damaged-{DateTime.UtcNow:yyyyMMddHHmmss}";
            try { File.Move(path, aside); } catch (IOException) { }
            problem = $"The notes and goals file could not be read and was kept aside as {Path.GetFileName(aside)} ({ex.Message}).";
            return empty;
        }
    }

    public void Save(RunCompanion companion)
    {
        if (companion.Identity.Length == 0) throw new InvalidOperationException("Splits without a file or library entry have no notes file yet; save the splits first.");
        if (companion.Validate() is { } invalid) throw new InvalidOperationException(invalid);
        System.IO.Directory.CreateDirectory(Directory);
        string path = PathFor(companion.Identity);
        if (companion.IsEmpty) { File.Delete(path); return; }
        companion.Version = Math.Max(companion.Version, RunCompanion.FormatVersion);
        ConfigStore.WriteAtomic(path, w => w.Write(JsonSerializer.Serialize(companion, Json)));
    }

    /// <summary>
    /// After Save As or an import into the library: the new place gets a copy of the old place's data (the old file stays,
    /// since the old splits still exist). Nothing is copied over existing data of the new place.
    /// </summary>
    public bool CopyTo(string fromIdentity, string toIdentity)
    {
        if (fromIdentity.Length == 0 || toIdentity.Length == 0 || fromIdentity == toIdentity) return false;
        var from = Load(fromIdentity, out var problem);
        if (problem is not null || from.IsEmpty || File.Exists(PathFor(toIdentity))) return false;
        from.Identity = toIdentity;
        Save(from);
        return true;
    }
}

/// <summary>Progress toward goals, from the splits' records (read only; goals never change records).</summary>
public static class GoalProgress
{
    public sealed record Line(string What, TimeSpan? Current, TimeSpan Target, string? Problem = null)
    {
        /// <summary>Time still to gain (positive) or already ahead of the target (zero or negative); null without a current time.</summary>
        public TimeSpan? Remaining => Current is { } c ? c - Target : null;
        public bool Reached => Current is { } c && c <= Target;
    }

    /// <param name="sumOfBest">The Sum of Best in the goals' timing method (the caller calculates it with the engine).</param>
    public static List<Line> Compute(Run run, RunGoals goals, TimeSpan? sumOfBest)
    {
        var method = Enum.TryParse<TimingMethod>(goals.TimingMethod, out var m) ? m : TimingMethod.RealTime;
        var lines = new List<Line>();
        if (goals.FullRun is { } full) lines.Add(new("Personal Best", run.Segments.Count == 0 ? null : run.Segments[^1].PersonalBestSplitTime[method], full));
        if (goals.SumOfBest is { } sob) lines.Add(new("Sum of Best", sumOfBest, sob));
        foreach (var target in goals.Segments)
        {
            var (index, problem) = target.Segment.Resolve(run);
            lines.Add(index is { } i
                ? new($"Gold: {run.Segments[i].Name}", run.Segments[i].BestSegmentTime[method], target.Time)
                : new($"Gold: {target.Segment.Name}", null, target.Time, problem));
        }
        return lines;
    }
}
