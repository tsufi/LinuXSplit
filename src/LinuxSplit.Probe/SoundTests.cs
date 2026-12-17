using System.Diagnostics;
using System.Xml.Linq;
using LinuxSplit.Layout;
using LinuxSplit.Timing;

/// <summary>
/// Stage E.5 Sound Effects: LiveSplit's choice of sound for each timer event (split outcome, best segment, personal
/// best, reset after a finish), the single-slot worker (never blocks the timer, nothing queues up, one sound at a
/// time), missing files, disposal, LiveSplit import/export and saved layouts. No sound is played: a recording output.
/// </summary>
internal static class SoundTests
{
    private static readonly List<string> Failures = [];
    private static void Check(bool ok, string what) { if (!ok) Failures.Add(what); }
    private static TimeSpan S(double s) => TimeSpan.FromSeconds(s);

    internal static int SelfTest()
    {
        Failures.Clear();
        string dir = Path.Combine(Path.GetTempPath(), $"lxs-sound-{Environment.ProcessId}");
        Directory.CreateDirectory(dir);
        try
        {
            Choice(dir);
            Worker(dir);
            Lsl(dir);
            Saved();
            Package(dir);
        }
        catch (Exception ex) { Failures.Add("unexpected " + ex); }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
        if (Failures.Count > 0)
        {
            foreach (var f in Failures) Console.Error.WriteLine($"FAIL: sound: {f}");
            return 3;
        }
        Console.WriteLine("PASS: sound (LiveSplit's sound per timer event, split outcomes, golds, PB, reset after finish; single-slot worker never blocks; missing files; disposal; LiveSplit import/export; saved layouts)");
        return 0;
    }

    /// <summary>Records what would be played; optionally slow, to show the timer never waits for it.</summary>
    internal sealed class RecordingOutput(int delayMs = 0) : ISoundOutput
    {
        private readonly List<(string File, double Volume)> _plays = [];
        public int Stops;
        public bool Disposed;
        public string Name => "recording";
        public bool Available => true;
        public IReadOnlyList<(string File, double Volume)> Plays { get { lock (_plays) return [.. _plays]; } }
        public void Play(string path, double volume)
        {
            if (delayMs > 0) Thread.Sleep(delayMs);
            lock (_plays) _plays.Add((path, volume));
        }
        public void Stop() => Interlocked.Increment(ref Stops);
        public void Dispose() => Disposed = true;
    }

    private static bool WaitFor(Func<bool> condition, int ms = 3000)
    {
        var sw = Stopwatch.StartNew();
        while (!condition()) { if (sw.ElapsedMilliseconds > ms) return false; Thread.Sleep(5); }
        return true;
    }

    /// <summary>A component with one existing file per event (named after the event) at volume 50, general volume 80.</summary>
    private static SoundComponent Sounds(string dir, params SoundEvent[] without)
    {
        var sound = new SoundComponent { GeneralVolume = 80 };
        foreach (var e in Enum.GetValues<SoundEvent>())
        {
            if (without.Contains(e)) continue;
            string file = Path.Combine(dir, e + ".wav");
            File.WriteAllBytes(file, [0]);
            sound.Edit(e).Files.Add(file);
            sound.Edit(e).Volume = 50;
        }
        return sound;
    }

    private static (TimerEngine Engine, ManualTimerClock Clock) Run5()
    {
        var run = Run.Create("Sound Game", "Any%", "A", "B", "C", "D", "E");
        for (int i = 0; i < 5; i++)
        {
            run.Segments[i].PersonalBestSplitTime = new TimePair(S(60 * (i + 1)), S(60 * (i + 1)));
            run.Segments[i].BestSegmentTime = new TimePair(S(50), S(50));
        }
        var clock = new ManualTimerClock();
        return (new TimerEngine(run, clock), clock);
    }

    private static void Choice(string dir)
    {
        var sound = Sounds(dir);
        var (engine, clock) = Run5();
        var chosen = new List<SoundEvent?>();
        engine.EventRaised += e => chosen.Add(SoundEffects.Choose(e, sound, engine.Run.Segments.Count));
        engine.Execute(TimerCommand.Start);
        foreach (double at in new[] { 55.0, 63, 67, 58 }) { clock.Advance(S(at)); engine.Execute(TimerCommand.Split); }
        // A 55 (−5): ahead gaining; B 118 (−2): ahead losing; C 185 (+5): behind losing; D 243 (+3): behind gaining.
        var splits = chosen.Where(c => c is not null).ToList();
        Check(splits.SequenceEqual(new SoundEvent?[] { SoundEvent.StartTimer, SoundEvent.SplitAheadGaining, SoundEvent.SplitAheadLosing, SoundEvent.SplitBehindLosing, SoundEvent.SplitBehindGaining }),
            $"start and split outcomes as LiveSplit ({string.Join(", ", splits)})");
        chosen.Clear();
        clock.Advance(S(47)); // E 290 < PB 300
        engine.Execute(TimerCommand.Split);
        Check(chosen.Where(c => c is not null).SequenceEqual(new SoundEvent?[] { SoundEvent.PersonalBest }), $"the last split of a faster run: Personal Best only ({string.Join(", ", chosen)})");
        chosen.Clear();
        engine.Execute(TimerCommand.Reset);
        Check(chosen.All(c => c is null), "reset after a finished run plays nothing (LiveSplit)");

        // Gold, undo, skip, pause, resume, reset mid-run, a slower finish.
        (engine, clock) = Run5();
        chosen = [];
        engine.EventRaised += e => chosen.Add(SoundEffects.Choose(e, sound, engine.Run.Segments.Count));
        engine.Execute(TimerCommand.Start);
        clock.Advance(S(40));
        engine.Execute(TimerCommand.Split);
        Check(chosen.Last(c => c is not null) == SoundEvent.BestSegment, $"a gold plays the best segment sound ({string.Join(", ", chosen)})");
        var noGold = Sounds(dir, SoundEvent.BestSegment);
        Check(SoundEffects.Choose(engine.RecentEvents.Last(x => x.Kind == TimerEventKind.Split), noGold, 5) == SoundEvent.Split,
            "without a best segment sound the Split sound plays");
        engine.Execute(TimerCommand.UndoSplit);
        Check(chosen[^1] == SoundEvent.UndoSplit, "undo");
        engine.Execute(TimerCommand.SkipSplit);
        Check(chosen[^1] == SoundEvent.SkipSplit, "skip");
        engine.Execute(TimerCommand.Pause);
        Check(chosen[^1] == SoundEvent.Pause, "pause");
        engine.Execute(TimerCommand.Resume);
        Check(chosen[^1] == SoundEvent.Resume, "resume");
        engine.Execute(TimerCommand.Reset);
        Check(chosen[^1] == SoundEvent.Reset, "reset during a run");
        engine.Execute(TimerCommand.Start);
        for (int i = 0; i < 5; i++) { clock.Advance(S(70)); engine.Execute(TimerCommand.Split); }
        Check(chosen.Where(c => c is not null).Last() == SoundEvent.NotAPersonalBest, "a slower finish: Not a Personal Best");
        engine.Execute(TimerCommand.SwitchComparisonNext);
        engine.Execute(TimerCommand.InitializeGameTime);
        Check(chosen.Where(c => c is not null).Last() == SoundEvent.NotAPersonalBest, "other events play nothing");

        // No comparison time: the plain Split sound.
        var run = Run.Create("Sound Game", "Any%", "A", "B");
        var c2 = new ManualTimerClock();
        var e2 = new TimerEngine(run, c2);
        var got = new List<SoundEvent?>();
        e2.EventRaised += e => got.Add(SoundEffects.Choose(e, sound, 2));
        e2.Execute(TimerCommand.Start);
        c2.Advance(S(10));
        e2.Execute(TimerCommand.Split);
        Check(got.Contains(SoundEvent.BestSegment), "a first run's split is a best segment (no best yet), as LiveSplit");
        Check(e2.RecentEvents.First(x => x.Kind == TimerEventKind.Split).Outcome is { Result: SplitResult.NoComparison, BestSegment: true, Finished: false },
            "split outcome without a comparison");
    }

    private static void Worker(string dir)
    {
        var sound = Sounds(dir);
        var layout = new LayoutDocument { Components = [new TimerComponent(), sound] };
        var (engine, clock) = Run5();
        var output = new RecordingOutput(delayMs: 300);
        var logs = new List<string>();
        var effects = new SoundEffects(output, () => layout, () => engine.Run.Segments.Count, l => { lock (logs) logs.Add(l); });
        engine.EventRaised += effects.OnTimerEvent;
        engine.Execute(TimerCommand.Start);
        Check(WaitFor(() => output.Plays.Count >= 1) && output.Plays[0].File.EndsWith("StartTimer.wav") && Math.Abs(output.Plays[0].Volume - 0.4) < 1e-9,
            $"the start sound at event volume × general volume ({string.Join(", ", output.Plays)})");
        effects.Preview(sound, SoundEvent.Pause); // keeps the (slow) output busy
        Thread.Sleep(50);
        clock.Advance(S(55));
        var sw = Stopwatch.StartNew();
        engine.Execute(TimerCommand.Split);
        long took = sw.ElapsedMilliseconds;
        Check(took < 100, $"timer commands do not wait for audio ({took} ms while a 300 ms output is busy)");
        Check(WaitFor(() => output.Plays.Count >= 3) && output.Plays[2].File.EndsWith("SplitAheadGaining.wav"), $"the split sound follows ({string.Join(", ", output.Plays)})");

        // A burst: the newest request wins; nothing queues up behind the slow output.
        int before = output.Plays.Count;
        for (int i = 0; i < 50; i++) effects.Preview(sound, i % 2 == 0 ? SoundEvent.Pause : SoundEvent.Resume);
        effects.Preview(sound, SoundEvent.Reset);
        Check(WaitFor(() => output.Plays.Count > before && output.Plays[^1].File.EndsWith("Reset.wav")), "the newest request is played");
        Thread.Sleep(700);
        Check(output.Plays.Count - before <= 3, $"a burst of 51 requests is not queued ({output.Plays.Count - before} played)");

        // Disabled component or no Sound component: nothing. Events with no files stop the sound (LiveSplit).
        sound.Enabled = false;
        int n = output.Plays.Count;
        engine.Execute(TimerCommand.Pause);
        Thread.Sleep(400);
        Check(output.Plays.Count == n, "a disabled Sound Effects component plays nothing");
        sound.Enabled = true;
        int stops = output.Stops;
        sound.Edit(SoundEvent.Resume).Files.Clear();
        engine.Execute(TimerCommand.Resume);
        Check(WaitFor(() => output.Stops > stops) && output.Plays.Count == n, "an event without files stops the playing sound");

        // Missing files: skipped, reported once.
        sound.Edit(SoundEvent.UndoSplit).Files.Clear();
        sound.Edit(SoundEvent.UndoSplit).Files.Add(Path.Combine(dir, "missing.wav"));
        engine.Execute(TimerCommand.UndoSplit);
        clock.Advance(S(1));
        engine.Execute(TimerCommand.Split);
        Thread.Sleep(400);
        engine.Execute(TimerCommand.UndoSplit);
        Thread.Sleep(400);
        lock (logs) Check(logs.Count(l => l.Contains("missing.wav")) == 1, $"a missing file is logged once ({string.Join(" | ", logs)})");
        Check(output.Plays.All(p => !p.File.EndsWith("missing.wav")), "a missing file is not played");
        Check(SoundEffects.MissingFiles(sound).SequenceEqual([Path.Combine(dir, "missing.wav")]), "missing files are listed for the editor");

        // One subscription: one sound per event, however many displays read the timer.
        int plays = output.Plays.Count;
        for (int i = 0; i < 3; i++) _ = engine.Snapshot();
        engine.Execute(TimerCommand.Reset);
        Thread.Sleep(450);
        Check(output.Plays.Count == plays + 1, $"one sound per event ({output.Plays.Count - plays})");

        effects.Dispose();
        Check(output.Disposed, "disposing releases the output");
        int after = output.Plays.Count;
        engine.Execute(TimerCommand.Start);
        Thread.Sleep(200);
        Check(output.Plays.Count == after, "nothing plays after disposal");
        engine.EventRaised -= effects.OnTimerEvent;
    }

    private static void Lsl(string dir)
    {
        string xml = """
            <Layout version="1.6.1"><Mode>Vertical</Mode><VerticalWidth>300</VerticalWidth><Settings><TextColor>FFFFFFFF</TextColor></Settings><Components>
              <Component><Path>LiveSplit.Timer.dll</Path><Settings><Version>1.5</Version></Settings></Component>
              <Component><Path>LiveSplit.Sound.dll</Path><Settings><Version>1.6</Version><OutputDevice>0</OutputDevice><GeneralVolume>70</GeneralVolume><IsClearAddDragDrop>True</IsClearAddDragDrop><Split><path>C:\Sounds\split.wav</path><path>C:\Sounds\split2.wav</path></Split><SplitVolume>90</SplitVolume><SplitAheadGaining /><SplitAheadGainingVolume>100</SplitAheadGainingVolume><SplitAheadLosing /><SplitAheadLosingVolume>100</SplitAheadLosingVolume><SplitBehindGaining /><SplitBehindGainingVolume>100</SplitBehindGainingVolume><SplitBehindLosing /><SplitBehindLosingVolume>100</SplitBehindLosingVolume><BestSegment>C:\Sounds\gold.wav</BestSegment><BestSegmentVolume>40</BestSegmentVolume><UndoSplit /><UndoSplitVolume>100</UndoSplitVolume><SkipSplit /><SkipSplitVolume>100</SkipSplitVolume><PersonalBest /><PersonalBestVolume>100</PersonalBestVolume><NotAPersonalBest /><NotAPersonalBestVolume>100</NotAPersonalBestVolume><Reset /><ResetVolume>100</ResetVolume><Pause /><PauseVolume>100</PauseVolume><Resume /><ResumeVolume>100</ResumeVolume><StartTimer /><StartTimerVolume>100</StartTimerVolume></Settings></Component>
            </Components></Layout>
            """;
        string path = Path.Combine(dir, "sound.lsl");
        File.WriteAllText(path, xml);
        var (doc, report) = LslFile.Import(path, Path.Combine(dir, "assets"));
        var sound = doc.Components.OfType<SoundComponent>().FirstOrDefault();
        Check(sound is { GeneralVolume: 70 } && sound.Of(SoundEvent.Split).Files.SequenceEqual([@"C:\Sounds\split.wav", @"C:\Sounds\split2.wav"]) && sound.Of(SoundEvent.Split).Volume == 90 &&
              sound.Of(SoundEvent.BestSegment).Files.SequenceEqual([@"C:\Sounds\gold.wav"]) && sound.Of(SoundEvent.BestSegment).Volume == 40,
            "Sound Effects imported: path lists, the old single-path form, volumes, general volume");
        Check(!report.Warnings.Any(w => w.Contains("not supported")) && report.Warnings.Any(w => w.Contains("Sound Effects: 3 sound files are not on this computer")),
            $"no placeholder; Windows paths are reported as missing ({string.Join(" | ", report.Warnings)})");
        var (exported, _) = LslFile.Export(doc);
        var diff = LayoutTests.XmlDifferences(XElement.Parse(xml), XElement.Parse(exported[exported.IndexOf('<', 1)..]));
        Check(diff.Count == 0, $"unchanged export reproduces the file ({string.Join("; ", diff.Take(5))})");
        sound!.Edit(SoundEvent.Split).Files = ["/home/user/split.ogg"];
        sound.Edit(SoundEvent.PersonalBest).Volume = 30;
        sound.GeneralVolume = 55;
        var edited = XElement.Parse(LslFile.Export(doc).Xml is var x ? x[x.IndexOf('<', 1)..] : "").Descendants("Component").First(c => (string?)c.Element("Path") == "LiveSplit.Sound.dll").Element("Settings")!;
        Check(edited.Element("Split")!.Elements("path").Select(p => p.Value).SequenceEqual(["/home/user/split.ogg"]) && (string?)edited.Element("PersonalBestVolume") == "30" &&
              (string?)edited.Element("GeneralVolume") == "55" && (string?)edited.Element("BestSegment") == @"C:\Sounds\gold.wav" && (string?)edited.Element("IsClearAddDragDrop") == "True",
            "edits are exported; untouched settings stay as they were");
        var fresh = LslFile.Export(new LayoutDocument { Components = [Sounds(dir)] }).Xml;
        var created = XElement.Parse(fresh[fresh.IndexOf('<', 1)..]).Descendants("Component").First().Element("Settings")!;
        Check((string?)created.Element("Version") == "1.6" && created.Element("StartTimer")?.Element("path") is not null && (string?)created.Element("StartTimerVolume") == "50",
            "a new Sound Effects component is written in LiveSplit's format");
    }

    /// <summary>Configuration packages without machine-specific data leave local sound file paths out.</summary>
    private static void Package(string dir)
    {
        var store = new LinuxSplit.Configuration.ConfigStore(Path.Combine(dir, "config"));
        var sound = new SoundComponent { LiveSplitXml = "<Settings><Split><path>C:\\private\\split.wav</path></Split></Settings>" };
        sound.Edit(SoundEvent.Split).Files.Add("/home/someone/private/split.wav");
        store.SaveLayout(new LayoutDocument { Name = "Sounds", Components = [sound] }, backup: false);
        string package = Path.Combine(dir, "sounds.lxsconfig");
        LinuxSplit.Configuration.ConfigPackage.Export(package, store, layouts: ["Sounds"]);
        using var zip = System.IO.Compression.ZipFile.OpenRead(package);
        string all = string.Concat(zip.Entries.Select(e => new StreamReader(e.Open()).ReadToEnd()));
        Check(all.Contains("\"sound\"") && !all.Contains("private"), "community packages keep Sound Effects but not its local file paths");
    }

    private static void Saved()
    {
        var sound = new SoundComponent { GeneralVolume = 64 };
        sound.Edit(SoundEvent.Pause).Files.Add("/tmp/pause.wav");
        sound.Edit(SoundEvent.Pause).Volume = 12;
        var back = LayoutDocument.FromJson(new LayoutDocument { Components = [sound] }.ToJson()).Components[0] as SoundComponent;
        Check(back is { GeneralVolume: 64 } && back.Of(SoundEvent.Pause).Files.SequenceEqual(["/tmp/pause.wav"]) && back.Of(SoundEvent.Pause).Volume == 12 &&
              back.Sounds.Count == Enum.GetValues<SoundEvent>().Length, "saved and loaded");
        Check(ComponentCatalogue.Find("sound") is { Category: ComponentCategory.Audio } && LayoutDocument.CreateComponent("sound") is SoundComponent, "in the component catalogue (Audio)");
        var rows = LayoutEvaluator.Evaluate(new LayoutDocument { Components = [sound] }, Run5().Engine.Snapshot(), 0);
        Check(rows.Count == 0, "invisible: no rows");
        var tooMany = new SoundComponent();
        tooMany.Edit(SoundEvent.Split).Files = Enumerable.Range(0, 33).Select(i => $"/s{i}.wav").ToList();
        bool rejected = false;
        try { new LayoutDocument { Components = [tooMany] }.Validate(); } catch (LayoutFormatException) { rejected = true; }
        Check(rejected, "at most 32 files per event");
    }
}
