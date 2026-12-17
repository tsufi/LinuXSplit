using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LinuxSplit.Timing;

namespace LinuxSplit.Configuration;

/// <summary>
/// The practice history (Practice Mode): one JSON line per practice attempt in <c>practice/&lt;hash&gt;.jsonl</c> in the
/// configuration folder, per set of splits (same identity as the notes and goals). It is kept apart from the splits,
/// their attempt history and the run statistics' official counters, and is never pruned automatically.
/// </summary>
public sealed class PracticeHistoryStore(string root)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    /// <summary>Longest line read back (a line longer than this is damaged, not a practice attempt).</summary>
    public const int MaxLineLength = 1 << 20;

    /// <summary>Largest practice history read (about 800,000 tries); a bigger file is reported, not read into memory.</summary>
    public const long MaxFileBytes = 256L << 20;

    public string Directory { get; } = Path.Combine(root, "practice");

    public string PathFor(string identity) =>
        Path.Combine(Directory, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(identity)))[..32] + ".jsonl");

    /// <summary>Appends one attempt and flushes it to disk. Splits without a place (never saved) cannot keep practice.</summary>
    public void Append(string identity, PracticeAttempt attempt)
    {
        if (identity.Length == 0) throw new InvalidOperationException("Save the splits first: practice is kept per saved splits.");
        System.IO.Directory.CreateDirectory(Directory);
        var line = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(attempt, Json) + "\n");
        using var stream = new FileStream(PathFor(identity), FileMode.Append, FileAccess.Write, FileShare.Read);
        stream.Write(line);
        stream.Flush(flushToDisk: true);
    }

    /// <summary>
    /// Every stored attempt, oldest first. Lines that cannot be read (for example the last line after a power loss
    /// during a write) are skipped and counted in <paramref name="skipped"/>; the file is not changed. A file above
    /// <see cref="MaxFileBytes"/> throws <see cref="IOException"/>.
    /// </summary>
    public List<PracticeAttempt> Load(string identity, out int skipped)
    {
        skipped = 0;
        var list = new List<PracticeAttempt>();
        if (identity.Length == 0) return list;
        string path = PathFor(identity);
        if (!File.Exists(path)) return list;
        if (new FileInfo(path).Length > MaxFileBytes)
            throw new IOException($"The practice history {Path.GetFileName(path)} is larger than {MaxFileBytes >> 20} MiB and was not read; new tries are still added.");
        using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite), Encoding.UTF8);
        while (reader.ReadLine() is { } line)
        {
            if (line.Length == 0) continue;
            if (line.Length > MaxLineLength) { skipped++; continue; }
            try
            {
                if (JsonSerializer.Deserialize<PracticeAttempt>(line, Json) is { Names: not null, SegmentTicks: not null } a &&
                    a.First >= 0 && a.Last >= a.First && a.Names.Length == a.Last - a.First + 1 && a.SegmentTicks.Length == a.Names.Length)
                    list.Add(a);
                else skipped++;
            }
            catch (JsonException) { skipped++; }
        }
        return list;
    }

    /// <summary>Removes the practice history of these splits (only when the user asks).</summary>
    public void Clear(string identity)
    {
        if (identity.Length > 0 && File.Exists(PathFor(identity))) File.Delete(PathFor(identity));
    }

    /// <summary>
    /// The splits moved (Save As, into the library): copies the practice history to the new place unless the new
    /// place already has one. Returns whether it copied.
    /// </summary>
    public bool CopyTo(string from, string to)
    {
        if (from.Length == 0 || to.Length == 0 || from == to) return false;
        string source = PathFor(from), target = PathFor(to);
        if (!File.Exists(source) || File.Exists(target)) return false;
        System.IO.Directory.CreateDirectory(Directory);
        File.Copy(source, target, overwrite: false);
        return true;
    }
}

/// <summary>Practice results for one range of segments.</summary>
public sealed record PracticeSummary(
    int Attempts, int Completed, TimeSpan? Best, TimeSpan? Average, TimeSpan? Latest,
    IReadOnlyList<TimeSpan?> BestSegments, IReadOnlyList<int> SegmentCounts)
{
    /// <summary>
    /// Summarises the attempts of exactly this range whose segment names still match the splits (attempts made before
    /// segments were renamed or moved are left out). Reads only; nothing is promoted to the official records.
    /// </summary>
    public static PracticeSummary Of(IEnumerable<PracticeAttempt> attempts, int first, int last, IReadOnlyList<string> names)
    {
        int count = last - first + 1;
        var expected = names.Skip(first).Take(count).ToArray();
        var matching = attempts.Where(a => a.First == first && a.Last == last && a.Names.SequenceEqual(expected)).ToList();
        var totals = matching.Where(a => a.Completed && a.Total is not null).Select(a => a.Total!.Value).ToList();
        var bestSegments = new TimeSpan?[count];
        var counts = new int[count];
        foreach (var a in matching)
            for (int k = 0; k < count; k++)
                if (a.SegmentTime(k) is { } t)
                {
                    counts[k]++;
                    if (bestSegments[k] is not { } b || t < b) bestSegments[k] = t;
                }
        return new PracticeSummary(matching.Count, totals.Count,
            totals.Count > 0 ? totals.Min() : null,
            totals.Count > 0 ? TimeSpan.FromTicks((long)totals.Average(t => (double)t.Ticks)) : null,
            matching.LastOrDefault(a => a.Completed)?.Total, bestSegments, counts);
    }
}
