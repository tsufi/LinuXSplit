using System.Text.Json;
using LinuxSplit.Configuration;
using LinuxSplit.Layout;
using LinuxSplit.Library;
using LinuxSplit.Timing;

namespace LinuxSplit.Desktop;

/// <summary>
/// Crash recovery of unsaved splits. A .lss file's splits are written whole to recovery.lss. Splits in the library
/// (Stage DB-J.5) are written as a journal instead: the library entry and the revision it had, the run without segment
/// histories, and only the history entries changed in this session, so the recovery write after a reset does no work
/// in proportion to the stored history. At the next start the journal is applied to the entry only if the entry still
/// has that revision (nothing saved or changed since); otherwise the library already holds newer data and it is ignored.
/// </summary>
public sealed partial class AppController
{
    internal string RecoveryJournalPath => Path.Combine(Store.Root, "recovery-library.json");

    private sealed record RecoveryJournal(string Entry, long Revision, string Header, List<JournalSegment> Segments);

    /// <param name="Stored">The database segment whose history the entries change; null: the entries are the whole history.</param>
    /// <param name="Entries">[attempt id, real-time ticks, game-time ticks, removed (1) or not (0)]; null ticks: no time.</param>
    private sealed record JournalSegment(long? Stored, List<long?[]> Entries);

    /// <summary>Writes recovery.lss or, for splits in the library, the recovery journal (called with the recovery file lock held).</summary>
    private void WriteRecovery()
    {
        var copy = Engine.CopyRunForSaving();
        string uuid = Settings.Storage.CurrentEntry;
        if (uuid.Length > 0 && copy.Histories.Any(h => h.IsStoredView))
        {
            long? revision = null;
            try { revision = WithLibrary(db => db.FindByUuid(uuid) is { } id ? db.OpenedRevision(id) : null); }
            catch (Exception ex) when (IsLibraryError(ex)) { AddLog("recovery journal: the library could not be read: " + ex.Message); }
            if (revision is { } r)
            {
                var segments = new List<JournalSegment>();
                foreach (var h in copy.Histories)
                {
                    var entries = new List<long?[]>();
                    if (h.IsStoredView)
                        foreach (var (k, v) in h.Changes()) entries.Add(v is { } t ? [k, t.RealTime?.Ticks, t.GameTime?.Ticks, 0] : [k, null, null, 1]);
                    else
                        foreach (var (k, t) in h) entries.Add([k, t.RealTime?.Ticks, t.GameTime?.Ticks, 0]);
                    segments.Add(new JournalSegment(h.IsStoredView ? h.Segment : null, entries));
                }
                string header = LssFile.Serialize(new RunCopy(copy.Run, [.. copy.Histories.Select(_ => new HistoryMap())]));
                ConfigStore.WriteAtomic(RecoveryJournalPath, JsonSerializer.Serialize(new RecoveryJournal(uuid, r, header, segments)));
                File.Delete(Store.RecoveryPath); // replaced by the journal: recovery.lss would hold older data for these splits
                return;
            }
        }
        LssFile.Save(copy, Store.RecoveryPath);
        File.Delete(RecoveryJournalPath);
    }

    /// <summary>
    /// The library entry <paramref name="opened"/> with the recovery journal's unsaved changes applied, or null when there
    /// is no journal for this entry and revision (the journal is then left as it is; the next recovery write replaces it).
    /// </summary>
    private Run? ApplyRecoveryJournal(string uuid, LoadedRun opened, DateTime entryModifiedUtc)
    {
        if (!File.Exists(RecoveryJournalPath) || File.GetLastWriteTimeUtc(RecoveryJournalPath) <= entryModifiedUtc) return null;
        RecoveryJournal? journal;
        try { journal = JsonSerializer.Deserialize<RecoveryJournal>(File.ReadAllText(RecoveryJournalPath)); }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { AddLog($"recovery journal unreadable ({ex.Message}); ignored"); return null; }
        if (journal is null || journal.Entry != uuid) return null;
        if (journal.Revision != opened.Revision)
        {
            AddLog("recovery journal ignored: the library entry was saved or changed after it was written");
            return null;
        }
        try
        {
            var run = LssFile.Parse(System.Xml.Linq.XDocument.Parse(journal.Header, System.Xml.Linq.LoadOptions.PreserveWhitespace)).Run;
            if (run.Segments.Count != journal.Segments.Count) throw new LayoutFormatException("the journal's segments do not match its splits");
            var stored = opened.Run.Segments.Where(s => s.SegmentHistory.IsStoredView).ToDictionary(s => s.SegmentHistory.Segment, s => s.SegmentHistory);
            for (int i = 0; i < run.Segments.Count; i++)
            {
                var js = journal.Segments[i];
                HistoryMap history;
                if (js.Stored is { } segment)
                {
                    if (!stored.Remove(segment, out var view)) throw new LayoutFormatException("the journal refers to a segment the entry does not have");
                    history = view;
                }
                else history = new HistoryMap();
                foreach (var e in js.Entries)
                {
                    if (e.Length != 4 || e[0] is not { } key) throw new LayoutFormatException("a journal entry is malformed");
                    if (e[3] == 1) history.Remove((int)key);
                    else history[(int)key] = new TimePair(e[1] is { } rt ? TimeSpan.FromTicks(rt) : null, e[2] is { } gt ? TimeSpan.FromTicks(gt) : null);
                }
                run.Segments[i].ReplaceHistory(history);
            }
            AddLog($"restored unsaved changes to the library entry from {RecoveryJournalPath}");
            return run;
        }
        catch (Exception ex) when (ex is LayoutFormatException or System.Xml.XmlException or FormatException or OverflowException)
        {
            AddLog($"recovery journal unusable ({ex.Message}); ignored");
            return null;
        }
    }
}
