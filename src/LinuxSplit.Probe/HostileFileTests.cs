using System.Text;
using LinuxSplit.Configuration;
using LinuxSplit.Timing;

/// <summary>
/// Synthetic hostile files for the formats added in the final roadmap: notes-and-goals files (oversized, deeply
/// nested, wrong types, binary) and practice histories (oversized files and lines, impossible values, binary). Each
/// must be refused or skipped without crashing, without reading an oversized file into memory, and without changing
/// or deleting user data. Only temporary folders and generated files are used.
/// </summary>
internal static class HostileFileTests
{
    internal static int SelfTest()
    {
        var failures = new List<string>();
        void Check(bool ok, string what) { if (!ok) failures.Add(what); }
        string root = Path.Combine(Path.GetTempPath(), "linuxsplit-hostile-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            // ---- Notes and goals.
            var store = new RunCompanionStore(root);
            Directory.CreateDirectory(store.Directory);
            int n = 0;
            void Companion(string what, Action<string> write)
            {
                string id = $"file:/tmp/hostile-{n++}.lss";
                string path = store.PathFor(id);
                write(path);
                long before = GC.GetTotalAllocatedBytes();
                RunCompanion c;
                string? problem;
                try { c = store.Load(id, out problem); }
                catch (Exception ex) { failures.Add($"companion {what}: threw {ex.GetType().Name}: {ex.Message}"); return; }
                long allocated = GC.GetTotalAllocatedBytes() - before;
                Check(c.IsEmpty && problem is not null && !File.Exists(path) && Directory.GetFiles(store.Directory, Path.GetFileName(path) + ".damaged-*").Length == 1,
                      $"companion {what}: refused, reported and kept aside ({problem})");
                Check(allocated < 32L << 20, $"companion {what}: not read into memory ({allocated >> 20} MiB allocated)");
            }
            Companion("larger than the limit (sparse 80 MiB)", p => { using var f = File.Create(p); f.SetLength(80L << 20); });
            Companion("nested 100,000 deep", p => File.WriteAllText(p, "{\"Notes\":" + new string('[', 100_000) + new string(']', 100_000) + "}"));
            Companion("wrong types", p => File.WriteAllText(p, "{\"Version\":\"x\",\"Notes\":5,\"Goals\":[1,2]}"));
            Companion("binary", p => File.WriteAllBytes(p, [.. Enumerable.Range(0, 4096).Select(i => (byte)(i * 37))]));
            Companion("truncated", p => File.WriteAllText(p, "{\"Version\":1,\"Identity\":\"file:/tmp/hostile"));
            var tooMuch = new RunCompanion { Identity = "file:/tmp/hostile-big.lss" };
            for (int i = 0; i < 500; i++) tooMuch.Notes.Attempts[i] = new string('x', RunCompanion.MaxNoteLength);
            Check(tooMuch.Validate() is not null, "companion: notes above the total limit are refused when saving");

            // ---- Practice history.
            var practice = new PracticeHistoryStore(root);
            Directory.CreateDirectory(practice.Directory);
            string pid = "file:/tmp/hostile-practice.lss";
            string ppath = practice.PathFor(pid);
            var good = new PracticeAttempt(DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, 0, 1, ["A", "B"], [10, 20], true, 30, 0, "None", 30);
            practice.Append(pid, good);
            var lines = new StringBuilder();
            lines.Append(new string('a', PracticeHistoryStore.MaxLineLength + 10)).Append('\n');                   // too long
            lines.Append("{\"First\":-5,\"Last\":1,\"Names\":[\"A\"],\"SegmentTicks\":[1]}\n");                      // impossible range
            lines.Append("{\"First\":0,\"Last\":1,\"Names\":[\"A\",\"B\"],\"SegmentTicks\":[1]}\n");                 // lengths differ
            lines.Append("{\"First\":0,\"Last\":0,\"Names\":null,\"SegmentTicks\":null}\n");                         // missing arrays
            lines.Append("{\"First\":0,\"Last\":0,\"Names\":" + new string('[', 5000) + new string(']', 5000) + "}\n"); // nested
            lines.Append("\u0000\u0001\u0002\n");                                                                    // binary
            File.AppendAllText(ppath, lines.ToString());
            practice.Append(pid, good);
            byte[] beforeBytes = File.ReadAllBytes(ppath);
            var read = practice.Load(pid, out int skipped);
            Check(read.Count == 2 && skipped == 6, $"practice: hostile lines skipped, good ones kept ({read.Count} read, {skipped} skipped)");
            Check(File.ReadAllBytes(ppath).AsSpan().SequenceEqual(beforeBytes), "practice: reading never rewrites the file");
            Check(PracticeSummary.Of(read, 0, 1, ["A", "B"]).Completed == 2, "practice: summary of what was read");

            string bigId = "file:/tmp/hostile-practice-big.lss";
            using (var f = File.Create(practice.PathFor(bigId))) f.SetLength(PracticeHistoryStore.MaxFileBytes + 1);
            long alloc = GC.GetTotalAllocatedBytes();
            bool refused = false;
            try { practice.Load(bigId, out _); }
            catch (IOException) { refused = true; }
            Check(refused && GC.GetTotalAllocatedBytes() - alloc < 8L << 20, "practice: an oversized history is reported, not read");
            practice.Append(bigId, good);
            Check(new FileInfo(practice.PathFor(bigId)).Length > PracticeHistoryStore.MaxFileBytes, "practice: new tries are still added to an oversized history");
        }
        catch (Exception ex) { failures.Add("unexpected " + ex); }
        finally { try { Directory.Delete(root, true); } catch (IOException) { } }
        foreach (var f in failures) Console.Error.WriteLine("FAIL: hostile-files: " + f);
        if (failures.Count > 0) return 1;
        Console.WriteLine("PASS: hostile files (notes and goals: oversized, nested, wrong types, binary, truncated; practice history: long, impossible, nested and binary lines, oversized file; nothing crashes, nothing oversized is read, nothing is rewritten).");
        return 0;
    }
}
