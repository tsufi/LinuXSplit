using LinuxSplit.Configuration;
using LinuxSplit.Integration;
using LinuxSplit.Timing;

/// <summary>
/// Run companions (notes, goals, profiles, practice profiles): stored per set of splits in the configuration folder,
/// never in the splits; damaged files are kept aside, not overwritten; segment references follow renames and reorders
/// or report the segment as gone; goal progress reads records without changing them. Temporary folders only.
/// </summary>
internal static class CompanionTests
{
    private static readonly List<string> Failures = [];
    private static void Check(bool ok, string what) { if (!ok) Failures.Add(what); }

    internal static int SelfTest()
    {
        Failures.Clear();
        string root = Path.Combine(Path.GetTempPath(), $"linuxsplit-companion-test-{Environment.ProcessId}");
        Directory.CreateDirectory(root);
        try
        {
            var store = new RunCompanionStore(root);
            string file = RunCompanionStore.Identity(null, Path.Combine(root, "a.lss"));
            string lib = RunCompanionStore.Identity("0f1e", Path.Combine(root, "a.lss"));
            Check(lib == "library:0f1e" && file.StartsWith("file:/", StringComparison.Ordinal) && RunCompanionStore.Identity(null, null) == "", "identities: library entry first, then the file");
            Check(store.Load(file, out var none).IsEmpty && none is null, "no companion yet: empty, no problem");

            var run = Run.Create("G", "C", ["One", "Two", "Three"]);
            var c = new RunCompanion { Identity = file };
            c.Notes.Run = "<script>alert(1)</script> stays text";
            c.Notes.Segments.Add(new SegmentText { Segment = SegmentRef.Of(run, 1), Text = "jump early" });
            c.Notes.Attempts[7] = "reset: missed cycle";
            c.Goals.FullRun = TimeSpan.FromMinutes(30);
            c.Goals.Segments.Add(new SegmentTarget { Segment = SegmentRef.Of(run, 2), Time = TimeSpan.FromSeconds(50) });
            c.Profile.Comparison = "Best Segments";
            c.PracticeProfiles.Add(new PracticeProfile { Name = "Two to Three", First = SegmentRef.Of(run, 1), Last = SegmentRef.Of(run, 2) });
            store.Save(c);
            var back = store.Load(file, out var p1);
            Check(p1 is null && back.Notes.Run == c.Notes.Run && back.Notes.Attempts[7] == "reset: missed cycle" && back.Goals.FullRun == TimeSpan.FromMinutes(30) &&
                  back.Notes.Segments[0].Segment == new SegmentRef("Two", 1) && back.PracticeProfiles[0].Id == c.PracticeProfiles[0].Id, "a companion reads back as saved");
            Check(Directory.GetFiles(store.Directory).Length == 1 && Path.GetFileName(store.PathFor(file)).Length == 37,
                "one file per set of splits, named by a hash of its identity");

            // Unknown values from newer versions survive a save.
            string json = File.ReadAllText(store.PathFor(file)).Replace("\"Version\": 1,", "\"Version\": 1, \"FutureThing\": {\"x\": 1},", StringComparison.Ordinal);
            File.WriteAllText(store.PathFor(file), json);
            var future = store.Load(file, out _);
            store.Save(future);
            Check(File.ReadAllText(store.PathFor(file)).Contains("FutureThing", StringComparison.Ordinal), "values from a newer version are kept when saving");

            // Copy to a new place (Save As, library import): copied once, never over existing data.
            Check(store.CopyTo(file, lib) && store.Load(lib, out _).Notes.Run == c.Notes.Run && store.Load(file, out _).Notes.Run == c.Notes.Run, "copy to the new place keeps the old one");
            var other = store.Load(lib, out _);
            other.Notes.Run = "changed";
            store.Save(other);
            Check(!store.CopyTo(file, lib) && store.Load(lib, out _).Notes.Run == "changed", "copying never overwrites the new place's data");

            // Damaged file: kept aside and reported, not overwritten.
            File.WriteAllText(store.PathFor(lib), "{ not json");
            var damaged = store.Load(lib, out var problem);
            Check(damaged.IsEmpty && problem is not null && Directory.GetFiles(store.Directory, "*.damaged-*").Length == 1 && !File.Exists(store.PathFor(lib)),
                $"a damaged file is kept aside and reported ({problem})");
            // A file that belongs to other splits (identity mismatch) is treated the same way.
            File.Copy(store.PathFor(file), store.PathFor(lib));
            Check(store.Load(lib, out var mismatch).IsEmpty && mismatch is not null, "a file for other splits is not used");

            // Limits and validation.
            var big = new RunCompanion { Identity = file };
            big.Notes.Run = new string('x', RunCompanion.MaxNoteLength + 1);
            Check(Throws(() => store.Save(big)), "notes over the length limit are refused");
            var negative = new RunCompanion { Identity = file };
            negative.Goals.Segments.Add(new SegmentTarget { Segment = new("One", 0), Time = TimeSpan.Zero });
            Check(Throws(() => store.Save(negative)), "a goal of zero is refused");
            Check(Throws(() => store.Save(new RunCompanion())), "splits without a place cannot have a companion yet");
            store.Save(new RunCompanion { Identity = file });
            Check(!File.Exists(store.PathFor(file)), "an emptied companion removes its file");

            // Segment references: rename, reorder, removal, duplicates.
            var renamed = Run.Create("G", "C", ["One", "2", "Three"]);
            Check(new SegmentRef("Three", 2).Resolve(renamed).Index == 2, "unchanged segment resolves by position");
            Check(new SegmentRef("Two", 1).Resolve(renamed) is (null, { }), "a renamed segment is reported, not replaced by another");
            var reordered = Run.Create("G", "C", ["Three", "One", "Two"]);
            Check(new SegmentRef("Two", 1).Resolve(reordered).Index == 2, "a moved segment is found by its unique name");
            var dup = Run.Create("G", "C", ["A", "B", "B"]);
            Check(new SegmentRef("B", 0).Resolve(dup) is (null, { }), "an ambiguous name is reported");
            Check(new SegmentRef("B", 2).Resolve(dup).Index == 2, "position and name together resolve duplicates");

            // Goal progress: from records, read only.
            run.Segments[2].PersonalBestSplitTime = new TimePair(TimeSpan.FromMinutes(31), null);
            run.Segments[2].BestSegmentTime = new TimePair(TimeSpan.FromSeconds(45), null);
            var goals = new RunGoals { FullRun = TimeSpan.FromMinutes(30), SumOfBest = TimeSpan.FromMinutes(29) };
            goals.Segments.Add(new SegmentTarget { Segment = new("Three", 2), Time = TimeSpan.FromSeconds(50) });
            goals.Segments.Add(new SegmentTarget { Segment = new("Gone", 9), Time = TimeSpan.FromSeconds(5) });
            var before = LssFile.Serialize(run);
            var lines = GoalProgress.Compute(run, goals, TimeSpan.FromMinutes(28));
            Check(lines.Count == 4 && lines[0].Remaining == TimeSpan.FromMinutes(1) && !lines[0].Reached && lines[1].Reached && lines[2].Reached && lines[3].Problem is not null,
                "goal progress: PB to go, Sum of Best and gold reached, missing segment reported");
            Check(LssFile.Serialize(run) == before, "goal progress does not change the run");
        }
        catch (Exception ex) { Failures.Add("unexpected " + ex); }
        finally { try { Directory.Delete(root, true); } catch (IOException) { } }
        if (Failures.Count > 0)
        {
            foreach (var f in Failures) Console.Error.WriteLine("FAIL: companions: " + f);
            return 1;
        }
        Console.WriteLine("PASS: companions (notes, goals, profiles stored per splits outside the splits file; damaged files kept aside; copy never overwrites; segment references follow renames and reorders or report; goal progress read only).");
        return 0;
    }

    private static bool Throws(Action a)
    {
        try { a(); return false; }
        catch (InvalidOperationException) { return true; }
    }
}

/// <summary>Diagnostics redaction (Help → Diagnostics…): secrets, paths and addresses are hidden before copying.</summary>
internal static class DiagnosticsTests
{
    internal static int SelfTest()
    {
        var failures = new List<string>();
        void Check(bool ok, string what) { if (!ok) failures.Add(what); }
        var settings = new AppSettings();
        settings.LiveSplitServer.ControlToken = "ctl-SECRET-123456";
        settings.Integration.ReadToken = "read-SECRET-abcdef";
        var secrets = DiagnosticText.SecretsOf(settings);
        Check(secrets.Contains("ctl-SECRET-123456") && secrets.Contains("read-SECRET-abcdef"), $"secrets found in the settings ({secrets.Count})");
        string text = "auth ctl-SECRET-123456 from 192.168.1.50 and fe80::1c2:3 at 12:34:56 and 1:02:03.45; local 127.0.0.1 ::1\n" +
                      "opened /home/someone/Documents/splits/Game.lss and /mnt/Data/private/run.lss\n" +
                      "display http://127.0.0.1:27455/d/AbCdEf0123456789xyz/ read-SECRET-abcdef 2001:db8:0:0:0:0:0:1";
        string r = DiagnosticText.Redact(text, secrets, "/home/someone", includeAddresses: false);
        Check(!r.Contains("SECRET", StringComparison.Ordinal), "tokens are hidden: " + r);
        Check(r.Contains("~/Documents/splits/Game.lss", StringComparison.Ordinal) && !r.Contains("/home/someone", StringComparison.Ordinal), "the home folder becomes ~: " + r);
        Check(r.Contains("<path>/run.lss", StringComparison.Ordinal) && !r.Contains("/mnt/Data", StringComparison.Ordinal), "other paths keep only the last part: " + r);
        Check(!r.Contains("192.168.1.50", StringComparison.Ordinal) && !r.Contains("fe80::1c2:3", StringComparison.Ordinal) && !r.Contains("2001:db8", StringComparison.Ordinal),
            "network addresses are hidden: " + r);
        Check(r.Contains("12:34:56", StringComparison.Ordinal) && r.Contains("1:02:03.45", StringComparison.Ordinal), "clock and split times are not taken for addresses: " + r);
        Check(r.Contains("127.0.0.1", StringComparison.Ordinal) && r.Contains("::1", StringComparison.Ordinal), "loopback addresses stay: " + r);
        Check(r.Contains("/d/<token>/", StringComparison.Ordinal) && !r.Contains("AbCdEf0123456789xyz", StringComparison.Ordinal), "display URL tokens are hidden: " + r);
        string withAddresses = DiagnosticText.Redact(text, secrets, "/home/someone", includeAddresses: true);
        Check(withAddresses.Contains("192.168.1.50", StringComparison.Ordinal) && !withAddresses.Contains("SECRET", StringComparison.Ordinal), "addresses only when asked; tokens never");
        if (failures.Count > 0) { foreach (var f in failures) Console.Error.WriteLine("FAIL: diagnostics: " + f); return 1; }
        Console.WriteLine("PASS: diagnostics (tokens, home folder, other paths and network addresses hidden; split times and loopback untouched; addresses only on request).");
        return 0;
    }
}

/// <summary>
/// Session statistics: statistics days around daylight-saving changes (the moment's own local wall time minus the
/// rollover), playtime from finished and reset attempts, practice counted apart from official attempts.
/// </summary>
internal static class SessionStatisticsTests
{
    internal static int SelfTest()
    {
        var failures = new List<string>();
        void Check(bool ok, string what) { if (!ok) failures.Add(what); }
        string root = Path.Combine(Path.GetTempPath(), "linuxsplit-session-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            // Spring forward (Europe, 2026-03-29 02:00 +01 → 03:00 +02) and fall back (2026-10-25 03:00 +02 → 02:00 +01).
            Check(RunStatistics.DayOf(new DateTimeOffset(2026, 3, 29, 1, 59, 0, TimeSpan.FromHours(1)), "06:00") == "2026-03-28" &&
                  RunStatistics.DayOf(new DateTimeOffset(2026, 3, 29, 3, 0, 0, TimeSpan.FromHours(2)), "06:00") == "2026-03-28" &&
                  RunStatistics.DayOf(new DateTimeOffset(2026, 3, 29, 6, 0, 0, TimeSpan.FromHours(2)), "06:00") == "2026-03-29",
                  "spring forward: the lost hour does not move the 06:00 rollover");
            Check(RunStatistics.DayOf(new DateTimeOffset(2026, 10, 25, 2, 30, 0, TimeSpan.FromHours(2)), "06:00") == "2026-10-24" &&
                  RunStatistics.DayOf(new DateTimeOffset(2026, 10, 25, 2, 30, 0, TimeSpan.FromHours(1)), "06:00") == "2026-10-24" &&
                  RunStatistics.DayOf(new DateTimeOffset(2026, 10, 25, 6, 0, 0, TimeSpan.FromHours(1)), "06:00") == "2026-10-25",
                  "fall back: both 02:30 belong to the same statistics day");
            Check(RunStatistics.DayOf(new DateTimeOffset(2026, 3, 29, 2, 30, 0, TimeSpan.FromHours(2)), "02:30") == "2026-03-29" &&
                  RunStatistics.DayOf(new DateTimeOffset(2026, 3, 29, 1, 0, 0, TimeSpan.FromHours(1)), "02:30") == "2026-03-28",
                  "a rollover inside the skipped hour still changes the day once");

            var now = new DateTimeOffset(2026, 10, 25, 1, 0, 0, TimeSpan.FromHours(2));
            var stats = new RunStatistics(Path.Combine(root, "run-statistics.json"), () => new RunStatisticsSettings(), () => now);
            var run = Run.Create("Game", "Any%", ["A", "B"]);
            var clock = new ManualTimerClock();
            var engine = new TimerEngine(run, clock);
            engine.EventRaised += e => stats.Record(e, run.GameName, run.CategoryName, [.. run.Segments.Select(x => x.Name)]);
            void Step(TimerCommand c, double seconds) { clock.Advance(TimeSpan.FromSeconds(seconds)); engine.Execute(c); }
            Step(TimerCommand.Start, 0); Step(TimerCommand.Split, 30); Step(TimerCommand.Reset, 15);          // reset after 45 s
            now = new DateTimeOffset(2026, 10, 25, 2, 30, 0, TimeSpan.FromHours(1));                         // after the clocks went back
            Step(TimerCommand.Start, 1); Step(TimerCommand.Split, 20); Step(TimerCommand.Split, 40); Step(TimerCommand.Reset, 1); // finished in 60 s
            stats.RecordPractice("Game", "Any%", completed: true, TimeSpan.FromSeconds(12));
            stats.RecordPractice("Game", "Any%", completed: false, TimeSpan.FromSeconds(5));
            var day = stats.Snapshot("Game", "Any%").Run;
            Check(stats.Today == "2026-10-24" && day.Attempts == 2 && day.Resets == 1 && day.Completed == 1,
                  $"both attempts on one statistics day across the change ({stats.Today}: {day.Attempts} attempts, {day.Resets} resets, {day.Completed} finished)");
            Check(day.PlaytimeTicks == TimeSpan.FromSeconds(105).Ticks, $"playtime is the sum of attempt times ({TimeSpan.FromTicks(day.PlaytimeTicks)})");
            Check(day.PracticeAttempts == 2 && day.PracticeCompleted == 1 && day.PracticeTicks == TimeSpan.FromSeconds(17).Ticks && day.Attempts == 2,
                  "practice is counted apart and does not change official attempts");
            var reread = new RunStatistics(Path.Combine(root, "run-statistics.json"), () => new RunStatisticsSettings(), () => now);
            Check(reread.Snapshot("Game", "Any%").Run.PlaytimeTicks == day.PlaytimeTicks && reread.History(3).Count >= 1, "statistics are stored and read back");
        }
        catch (Exception ex) { failures.Add("unexpected " + ex); }
        finally { try { Directory.Delete(root, true); } catch (IOException) { } }
        foreach (var f in failures) Console.Error.WriteLine("FAIL: session-statistics: " + f);
        if (failures.Count > 0) return 1;
        Console.WriteLine("PASS: session statistics (days across daylight-saving changes, playtime from attempts, practice apart from official attempts, stored and read back).");
        return 0;
    }
}
