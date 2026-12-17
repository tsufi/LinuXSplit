using System.Diagnostics;
using System.Net.WebSockets;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using LinuxSplit.Configuration;
using LinuxSplit.Timing;
using LinuxSplit.Layout;

namespace LinuxSplit.Desktop;

/// <summary>
/// <c>linuxsplit --benchmark [seconds] [result.json]</c>: reproducible resource measurements of the real application
/// (the platform's windowing backend) with a temporary configuration and synthetic splits. Meant for isolated sessions
/// (a virtual compositor); it never touches the user's configuration. Each scenario runs for the given time (default
/// 10 s) and reports the process CPU (all threads), resident memory, managed allocations, layout evaluations and renders
/// per second, the average render time, and UI responsiveness (delay of a background-priority job posted every
/// 100 ms). One-off operations (reset, comparison switching) are timed separately. The compositor's own CPU and the GPU
/// are not included.
/// </summary>
public static class Benchmark
{
    public static int Run(string[] args)
    {
        double seconds = args.Length > 0 && double.TryParse(args[0], System.Globalization.CultureInfo.InvariantCulture, out double s) ? s : 10;
        string? output = args.Length > 1 ? args[1] : null;
        // "styled": only the timer-running scenarios with and without styling; "soak": one long-running scenario lasting
        // the given time in total (see Soak).
        Only = args.Length > 2 ? args[2] : null;
        string root = Path.Combine(Path.GetTempPath(), $"linuxsplit-benchmark-{Environment.ProcessId}");
        Environment.SetEnvironmentVariable("XDG_DATA_HOME", Path.Combine(root, "xdg-data"));
        Environment.SetEnvironmentVariable("XDG_CACHE_HOME", Path.Combine(root, "xdg-cache"));
        Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", Path.Combine(root, "xdg-config"));
        GlobalHotkeyBackends.BlockedForTests = true;
        var results = new JsonArray();
        var failures = new List<string>();
        int code;
        using (var app = new AppController(new ConfigStore(Path.Combine(root, "config"))))
        {
            App.Controller = app;
            App.GuiTestScript = lifetime => Dispatcher.UIThread.Post(async () =>
            {
                try
                {
                    if (Only == "soak") await Soak(app, lifetime, root, TimeSpan.FromSeconds(seconds), results, failures);
                    else await Script(app, lifetime, root, TimeSpan.FromSeconds(seconds), results);
                }
                catch (Exception ex) { failures.Add("unexpected " + ex); }
                finally { lifetime.Shutdown(failures.Count == 0 ? 0 : 1); }
            });
            code = Program.BuildAvaloniaApp().StartWithClassicDesktopLifetime([]);
        }
        try { Directory.Delete(root, true); } catch (IOException) { }
        var report = new JsonObject
        {
            ["date"] = DateTimeOffset.UtcNow.ToString("u"),
            ["version"] = AppInfo.Version,
            ["machine"] = Machine(),
            ["secondsPerScenario"] = seconds,
            ["results"] = results,
        };
        string text = report.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
        if (output is not null) File.WriteAllText(output, text);
        foreach (var f in failures) Console.WriteLine("FAIL " + f);
        Console.WriteLine(failures.Count == 0 && code == 0 ? "BENCHMARK DONE" : "BENCHMARK FAILED");
        return failures.Count == 0 && code == 0 ? 0 : 1;
    }

    private static string Machine()
    {
        string cpu = "";
        try { cpu = File.ReadLines("/proc/cpuinfo").FirstOrDefault(l => l.StartsWith("model name", StringComparison.Ordinal))?.Split(':', 2)[1].Trim() ?? ""; }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return $"{cpu} ({Environment.ProcessorCount} logical CPUs), {System.Runtime.InteropServices.RuntimeInformation.OSDescription}, .NET {Environment.Version}";
    }

    /// <summary>A synthetic run: <paramref name="segments"/> × <paramref name="attempts"/> with resets (15 % finish), both timing methods.</summary>
    internal static LinuxSplit.Timing.Run SyntheticRun(int segments, int attempts, int seed = 7)
    {
        var run = LinuxSplit.Timing.Run.Create("Benchmark Game", "Any%", [.. Enumerable.Range(1, segments).Select(i => $"Segment {i}")]);
        var rng = new Random(seed);
        for (int id = 1; id <= attempts; id++)
        {
            int reached = rng.NextDouble() < 0.15 ? segments : rng.Next(0, segments);
            TimeSpan total = TimeSpan.Zero;
            for (int s = 0; s < reached; s++)
            {
                var r = TimeSpan.FromMilliseconds(30000 + rng.Next(0, 20000));
                total += r;
                run.Segments[s].SegmentHistory[id] = new TimePair(r, r - TimeSpan.FromSeconds(1));
                if (run.Segments[s].BestSegmentTime.RealTime is not { } b || r < b) run.Segments[s].BestSegmentTime = new TimePair(r, r - TimeSpan.FromSeconds(1));
            }
            run.AttemptHistory.Add(new Attempt(id, reached == segments ? new TimePair(total, total - TimeSpan.FromSeconds(segments)) : default,
                DateTimeOffset.UnixEpoch.AddHours(id), DateTimeOffset.UnixEpoch.AddHours(id) + total, null));
        }
        run.AttemptCount = attempts;
        var pb = run.AttemptHistory.Where(a => a.Time.RealTime is not null).MinBy(a => a.Time.RealTime);
        if (pb is not null)
        {
            var rt = RunHistory.SplitTimes(run, pb.Index, TimingMethod.RealTime);
            var gt = RunHistory.SplitTimes(run, pb.Index, TimingMethod.GameTime);
            for (int i = 0; i < segments; i++) run.Segments[i].PersonalBestSplitTime = new TimePair(rt[i], gt[i]);
        }
        return run;
    }

    private static string Save(string root, string name, LinuxSplit.Timing.Run run)
    {
        string file = Path.Combine(root, "splits", name + ".lss");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        LssFile.Save(run, file);
        return file;
    }

    /// <summary>Measures a steady state for <paramref name="duration"/>.</summary>
    /// <param name="extra">
    /// An optional workload that runs during the measurement (for example repeated resets); it is cancelled through its
    /// token when the measurement ends, and awaited before the result is returned.
    /// </param>
    private static async Task<JsonObject> Measure(string name, TimeSpan duration, Func<JsonObject, CancellationToken, Task>? extra = null)
    {
        await Task.Delay(1000); // settle
        var process = Process.GetCurrentProcess();
        GC.Collect(); // once before measuring, so every scenario starts from the same heap (not during the measurement)
        process.Refresh();
        var cpu0 = process.TotalProcessorTime;
        long evalBytes0 = LayoutView.EvaluationBytes, renderBytes0 = LayoutView.RenderBytes, uiThread0 = await Dispatcher.UIThread.InvokeAsync(() => GC.GetAllocatedBytesForCurrentThread());
        long alloc0 = GC.GetTotalAllocatedBytes(), evals0 = LayoutView.Evaluations, renders0 = LayoutView.Renders, ticks0 = LayoutView.RenderTicks, texts0 = LayoutView.TextBuilds;
        int gen0 = GC.CollectionCount(0), gen1 = GC.CollectionCount(1), gen2 = GC.CollectionCount(2);
        var pause0 = GC.GetTotalPauseDuration();
        var gcEvents = GcEvents.Start();
        var frames = new List<(long Start, long Ticks)>(4096);
        LayoutView.RenderLog = frames;
        LayoutView.LoggedView = Main?.LayoutViewForTests;
        var wall = Stopwatch.StartNew();
        var latencies = new List<double>();
        var result = new JsonObject { ["scenario"] = name };
        using var stop = new CancellationTokenSource();
        Task? running = extra is null ? null : RunExtra(extra, result, stop.Token);
        while (wall.Elapsed < duration)
        {
            await Task.Delay(100);
            long posted = Stopwatch.GetTimestamp();
            await Dispatcher.UIThread.InvokeAsync(() => latencies.Add(Stopwatch.GetElapsedTime(posted).TotalMilliseconds), DispatcherPriority.Background);
        }
        double secs = wall.Elapsed.TotalSeconds;
        process.Refresh();
        double cpu = (process.TotalProcessorTime - cpu0).TotalSeconds / secs * 100;
        long renders = LayoutView.Renders - renders0;
        result["cpuPercent"] = Math.Round(cpu, 2);
        result["rssMiB"] = Math.Round(process.WorkingSet64 / 1048576.0, 1);
        result["managedMiB"] = Math.Round(GC.GetTotalMemory(false) / 1048576.0, 1);
        result["allocKiBPerSecond"] = Math.Round((GC.GetTotalAllocatedBytes() - alloc0) / 1024.0 / secs, 1);
        long uiThread = await Dispatcher.UIThread.InvokeAsync(() => GC.GetAllocatedBytesForCurrentThread()) - uiThread0;
        result["allocKiBPerSecondBy"] = new JsonObject
        {
            ["layoutEvaluation"] = Math.Round((LayoutView.EvaluationBytes - evalBytes0) / 1024.0 / secs, 1),
            ["drawingCommands"] = Math.Round((LayoutView.RenderBytes - renderBytes0) / 1024.0 / secs, 1),
            ["restOfUiThread"] = Math.Round((uiThread - (LayoutView.EvaluationBytes - evalBytes0) - (LayoutView.RenderBytes - renderBytes0)) / 1024.0 / secs, 1),
            ["otherThreads"] = Math.Round((GC.GetTotalAllocatedBytes() - alloc0 - uiThread) / 1024.0 / secs, 1),
        };
        result["gen0PerMinute"] = Math.Round((GC.CollectionCount(0) - gen0) / secs * 60, 1);
        // CollectionCount(n) counts every collection of generation n or higher: a gen-1 count equal to the gen-0
        // count means every collection was at least gen 1.
        result["gen1PerMinute"] = Math.Round((GC.CollectionCount(1) - gen1) / secs * 60, 1);
        result["gen2PerMinute"] = Math.Round((GC.CollectionCount(2) - gen2) / secs * 60, 1);
        result["gcPauseMsPerMinute"] = Math.Round((GC.GetTotalPauseDuration() - pause0).TotalMilliseconds / secs * 60, 2);
        gcEvents.Stop(result);
        var last = GC.GetGCMemoryInfo(GCKind.Ephemeral);
        if (last.Index > 0)
        {
            var gens = last.GenerationInfo;
            result["lastEphemeralGc"] = new JsonObject
            {
                ["generation"] = last.Generation,
                ["pauseMs"] = Math.Round(last.PauseDurations[0].TotalMilliseconds, 2),
                ["promotedKiB"] = Math.Round(last.PromotedBytes / 1024.0, 1),
                ["gen0KiBBeforeAfter"] = $"{gens[0].SizeBeforeBytes / 1024} → {gens[0].SizeAfterBytes / 1024}",
                ["gen1KiBBeforeAfter"] = $"{gens[1].SizeBeforeBytes / 1024} → {gens[1].SizeAfterBytes / 1024}",
                ["pinnedObjects"] = last.PinnedObjectsCount,
                ["compacted"] = last.Compacted,
                ["pausePercent"] = Math.Round(last.PauseTimePercentage, 2),
            };
        }
        LayoutView.RenderLog = null;
        LayoutView.LoggedView = null;
        FrameFigures(frames, result);
        MemoryFigures(result);
        result["evaluationsPerSecond"] = Math.Round((LayoutView.Evaluations - evals0) / secs, 1);
        result["rendersPerSecond"] = Math.Round(renders / secs, 1);
        result["textLayoutsPerRender"] = renders == 0 ? 0 : Math.Round((LayoutView.TextBuilds - texts0) / (double)renders, 2);
        result["renderMsAverage"] = renders == 0 ? 0 : Math.Round(Stopwatch.GetElapsedTime(0, LayoutView.RenderTicks - ticks0).TotalMilliseconds / renders, 3);
        latencies.Sort();
        result["uiLatencyMsMedian"] = latencies.Count == 0 ? 0 : Math.Round(latencies[latencies.Count / 2], 2);
        result["uiLatencyMsMax"] = latencies.Count == 0 ? 0 : Math.Round(latencies[^1], 2);
        result["cacheEntries"] = LayoutView.CacheEntries();
        if (running is not null) { await stop.CancelAsync(); await running; }
        Console.WriteLine($"BENCH {result.ToJsonString()}");
        return result;
    }

    private static MainWindow? Main;

    /// <summary>
    /// Frame figures of the main timer view: the time to build each frame's drawing (median, 95th percentile, max), the
    /// interval between frames, and frames later than 1.5 × the median interval ("late frames"). The interval includes
    /// waiting for the next tick, so it shows stalls, not GPU time (which is not measured).
    /// </summary>
    private static void FrameFigures(List<(long Start, long Ticks)> frames, JsonObject result)
    {
        if (frames.Count < 3) return;
        static double Ms(long ticks) => Stopwatch.GetElapsedTime(0, ticks).TotalMilliseconds;
        static double At(List<double> sorted, double p) => sorted[Math.Min(sorted.Count - 1, (int)(p * sorted.Count))];
        var build = frames.Select(f => Ms(f.Ticks)).Order().ToList();
        var intervals = new List<double>(frames.Count);
        for (int i = 1; i < frames.Count; i++) intervals.Add(Ms(frames[i].Start - frames[i - 1].Start));
        intervals.Sort();
        double median = At(intervals, 0.5);
        result["frameBuildMs"] = new JsonObject { ["median"] = Math.Round(At(build, 0.5), 3), ["p95"] = Math.Round(At(build, 0.95), 3), ["max"] = Math.Round(build[^1], 2) };
        result["frameIntervalMs"] = new JsonObject { ["median"] = Math.Round(median, 2), ["p95"] = Math.Round(At(intervals, 0.95), 2), ["max"] = Math.Round(intervals[^1], 1) };
        result["lateFrames"] = intervals.Count(x => x > median * 1.5);
    }

    /// <summary>
    /// Memory beyond the resident size, where the platform reports it (Linux /proc/self/smaps_rollup): proportional set
    /// size (shared pages divided among the processes using them) and unique set size (private pages only).
    /// </summary>
    private static void MemoryFigures(JsonObject result)
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/proc/self/smaps_rollup")) return;
        try
        {
            long pss = 0, priv = 0;
            foreach (string line in File.ReadLines("/proc/self/smaps_rollup"))
            {
                static long Kb(string l) => long.TryParse(l.Split(':', 2)[1].Trim().Split(' ')[0], out long v) ? v : 0;
                if (line.StartsWith("Pss:", StringComparison.Ordinal)) pss = Kb(line);
                else if (line.StartsWith("Private_Clean:", StringComparison.Ordinal) || line.StartsWith("Private_Dirty:", StringComparison.Ordinal)) priv += Kb(line);
            }
            result["pssMiB"] = Math.Round(pss / 1024.0, 1);
            result["ussMiB"] = Math.Round(priv / 1024.0, 1);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        result["threads"] = Process.GetCurrentProcess().Threads.Count;
    }

    /// <summary>
    /// Garbage collections by generation and reason during a measurement (the runtime's GCStart events, read in-process
    /// with an <see cref="System.Diagnostics.Tracing.EventListener"/>; no external tools), and the longest pause.
    /// </summary>
    private sealed class GcEvents : System.Diagnostics.Tracing.EventListener
    {
        private readonly Dictionary<string, int> _counts = [], _types = [];
        private long _suspendStarted, _longestPause;
        private bool _ready;

        public static GcEvents Start()
        {
            var listener = new GcEvents();
            listener._ready = true;
            return listener;
        }

        protected override void OnEventSourceCreated(System.Diagnostics.Tracing.EventSource source)
        {
            if (source.Name == "Microsoft-Windows-DotNETRuntime")
                // GC keyword; verbose adds the allocation samples (one about every 100 KB, with the type allocated).
                EnableEvents(source, Environment.GetEnvironmentVariable("LINUXSPLIT_BENCH_ALLOCATION_TYPES") == "1" ? System.Diagnostics.Tracing.EventLevel.Verbose : System.Diagnostics.Tracing.EventLevel.Informational, (System.Diagnostics.Tracing.EventKeywords)0x1);
        }

        protected override void OnEventWritten(System.Diagnostics.Tracing.EventWrittenEventArgs e)
        {
            if (!_ready) return;
            switch (e.EventName)
            {
                case "GCStart_V2" or "GCStart_V1" or "GCStart":
                {
                    string depth = e.Payload?.ElementAtOrDefault(e.PayloadNames?.IndexOf("Depth") ?? -1)?.ToString() ?? "?";
                    string reason = Reason(e.Payload?.ElementAtOrDefault(e.PayloadNames?.IndexOf("Reason") ?? -1));
                    string key = $"gen{depth} {reason}";
                    lock (_counts) _counts[key] = _counts.GetValueOrDefault(key) + 1;
                    break;
                }
                case "GCAllocationTick_V4" or "GCAllocationTick_V3" or "GCAllocationTick_V2":
                {
                    string type = e.Payload?.ElementAtOrDefault(e.PayloadNames?.IndexOf("TypeName") ?? -1)?.ToString() ?? "?";
                    lock (_types) _types[type] = _types.GetValueOrDefault(type) + 1;
                    break;
                }
                case "GCSuspendEEBegin_V1" or "GCSuspendEEBegin":
                    Interlocked.Exchange(ref _suspendStarted, e.TimeStamp.Ticks);
                    break;
                case "GCRestartEEEnd_V1" or "GCRestartEEEnd":
                    long started = Interlocked.Read(ref _suspendStarted);
                    if (started != 0)
                    {
                        long pause = e.TimeStamp.Ticks - started;
                        long seen;
                        do seen = Interlocked.Read(ref _longestPause); while (pause > seen && Interlocked.CompareExchange(ref _longestPause, pause, seen) != seen);
                    }
                    break;
            }
        }

        // The runtime's gc_reason values.
        private static string Reason(object? value) => (value is null ? -1 : Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture)) switch
        {
            0 => "small allocation", 1 => "induced", 2 => "low memory", 3 => "empty", 4 => "large allocation",
            5 => "out of space (small)", 6 => "out of space (large)", 7 => "induced, not forced", 8 => "stress",
            9 => "low memory (blocking)", 10 => "induced, compacting", 11 => "low memory (host)", 12 => "pm full GC",
            13 => "low memory (host, blocking)", 14 => "bgc tuning (soh)", 15 => "bgc tuning (loh)", 16 => "bgc stepping",
            17 => "induced, aggressive", int other => $"reason {other}",
        };

        public void Stop(JsonObject result)
        {
            _ready = false;
            Dispose();
            var reasons = new JsonObject();
            lock (_counts) foreach (var (k, v) in _counts.OrderByDescending(x => x.Value)) reasons[k] = v;
            result["gcByReason"] = reasons;
            var types = new JsonObject();
            lock (_types) foreach (var (k, v) in _types.OrderByDescending(x => x.Value).Take(12)) types[k] = v;
            result["allocationSamplesByType"] = types; // ~100 KB each
            result["gcLongestPauseMs"] = Math.Round(TimeSpan.FromTicks(Interlocked.Read(ref _longestPause)).TotalMilliseconds, 2);
        }
    }

    /// <summary>A copy of <paramref name="plain"/> with every Stage E styling feature switched on.</summary>
    private static LayoutDocument StyledLayout(string root, LayoutDocument plain)
    {
        var layout = plain.Clone();
        layout.Name = "Benchmark styled";
        string image = Path.Combine(root, "background.png");
        using (var bitmap = new Avalonia.Media.Imaging.WriteableBitmap(new Avalonia.PixelSize(512, 512), new Avalonia.Vector(96, 96), Avalonia.Platform.PixelFormat.Bgra8888, Avalonia.Platform.AlphaFormat.Premul))
        {
            using (var pixels = bitmap.Lock())
                for (int y = 0; y < 512; y++)
                {
                    var line = new int[512];
                    for (int x = 0; x < 512; x++) line[x] = unchecked((int)(0xFF000000u | (uint)(x / 2) << 16 | (uint)(y / 2) << 8 | 0x40u));
                    System.Runtime.InteropServices.Marshal.Copy(line, 0, pixels.Address + y * pixels.RowBytes, 512);
                }
            bitmap.Save(image, new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
        }
        var st = layout.Style;
        st.TextOutlineColor = "#FF000000";
        st.DropShadows = true;
        st.BorderColor = "#FFFF2A3D";
        st.BorderThickness = 2;
        st.LayoutPadding = 4;
        st.ComponentSpacing = 4;
        st.Background = new Background { Kind = BackgroundKind.Image, ImagePath = image, ImageOpacity = 0.6, ImageFit = ImageFit.Fill, Color1 = "#FF101010" };
        foreach (var c in layout.Components)
        {
            if (c is SplitsComponent sp)
            {
                sp.Background = new Background { Kind = BackgroundKind.Alternating, Color1 = "#10FFFFFF", Color2 = "#20FFFFFF" };
                sp.Columns = [new SplitColumn { Name = "+/-", UpdateWith = ColumnUpdateWith.Delta }, new SplitColumn { Name = "Seg", UpdateWith = ColumnUpdateWith.SegmentTime },
                    new SplitColumn { Name = "Time", StartWith = ColumnStartWith.ComparisonTime, UpdateWith = ColumnUpdateWith.SplitTime }];
                sp.ShowColumnLabels = true;
            }
            if (c is TimerComponent t) t.Background = new Background { Kind = BackgroundKind.VerticalDelta, Color1 = "#FF000000", Color2 = "#FF202020" };
            if (c is LabelValueComponent lv) { lv.TwoRows = true; lv.OutlineColor = "#FF200008"; lv.BorderColor = "#40FFFFFF"; lv.BorderThickness = 1; }
        }
        layout.Components.Add(new SoundComponent());
        return layout;
    }

    private static string? Only;

    private static async Task RunExtra(Func<JsonObject, CancellationToken, Task> extra, JsonObject result, CancellationToken token)
    {
        try { await extra(result, token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { result["error"] = ex.Message; }
    }

    private static async Task Script(AppController app, IClassicDesktopStyleApplicationLifetime lifetime, string root, TimeSpan duration, JsonArray results)
    {
        var main = (MainWindow)lifetime.MainWindow!;
        Main = main;
        await Task.Delay(1500);
        foreach (var w in lifetime.Windows.Where(w => w != main).ToList()) w.Close();
        app.Engine.ManualRepeatGuard = TimeSpan.Zero;
        string small = Save(root, "small", SyntheticRun(12, 50));
        app.OpenSplits(small);

        results.Add(await Measure("idle (timer stopped)", duration));
        app.Execute(TimerCommand.Start);
        results.Add(await Measure("active (timer running)", duration));
        app.Execute(TimerCommand.ResetWithoutSaving);

        // Stage E styling: the same run with outlines, shadows, a background image, alternating rows, custom columns,
        // two-row information components, borders, spacing and a Sound Effects component (silent output).
        var plain = app.Layout.Clone();
        app.Sounds.SetOutput(new LinuxSplit.Layout.SilentSoundOutput());
        foreach (var (name, variant) in new (string, Action<LayoutDocument>?)[]
        {
            ("styled layout (Stage E), timer running", null),
            ("styled layout without text outlines, timer running", l => { l.Style.TextOutlineColor = "#00000000"; foreach (var c in l.Components) c.OutlineColor = ""; }),
            ("styled layout without background image, timer running", l => l.Style.Background = new Background { Color1 = "#FF101010" }),
        })
        {
            var styled = StyledLayout(root, plain);
            variant?.Invoke(styled);
            app.SaveLayout(styled);
            long outlines = LayoutView.OutlineBuilds;
            app.Execute(TimerCommand.Start);
            var r = await Measure(name, duration);
            r["outlineBuildsPerSecond"] = Math.Round((LayoutView.OutlineBuilds - outlines) / (duration.TotalSeconds + 1), 1);
            results.Add(r);
            app.Execute(TimerCommand.ResetWithoutSaving);
        }
        app.SaveLayout(plain);
        if (Only == "styled") return;

        app.Execute(TimerCommand.Start);
        app.Execute(TimerCommand.Pause);
        results.Add(await Measure("timer paused", duration));
        app.Execute(TimerCommand.ResetWithoutSaving);

        // One component more (or changed) in the plain layout, timer running.
        foreach (var (name, change) in new (string, Action<LayoutDocument>)[]
        {
            ("Detailed Timer added, timer running", l => l.Components.Insert(l.Components.FindIndex(c => c is TimerComponent) + 1, new DetailedTimerComponent { ShowSplitName = true })),
            ("Graph added, timer running", l => l.Components.Insert(l.Components.FindIndex(c => c is TimerComponent) + 1, new GraphComponent())),
            ("custom columns (5) on the splits, timer running", l =>
            {
                foreach (var sp in l.Components.OfType<SplitsComponent>())
                {
                    sp.Columns = [.. SplitColumn.LiveSplitTypes.Take(5).Select(t => SplitColumn.FromLiveSplit(t.Type, t.Type))];
                    sp.ShowColumnLabels = true;
                }
            }),
        })
        {
            var variant = plain.Clone();
            change(variant);
            app.SaveLayout(variant);
            app.Execute(TimerCommand.Start);
            results.Add(await Measure(name, duration));
            app.Execute(TimerCommand.ResetWithoutSaving);
        }

        // Subsplits with every section expanded and a section timer (a run with 4 sections of 6 segments).
        var sectioned = SyntheticRun(24, 50);
        for (int i = 0; i < sectioned.Segments.Count; i++)
            sectioned.Segments[i].Name = i % 6 == 5 ? $"{{Section {i / 6 + 1}}}Boss {i / 6 + 1}" : $"-Part {i + 1}";
        app.OpenSplits(Save(root, "sections", sectioned));
        var expanded = plain.Clone();
        int splitsAt = expanded.Components.FindIndex(c => c is SplitsComponent);
        expanded.Components[splitsAt] = new SubsplitsComponent { AlwaysShowSubsplits = true, SectionTimer = true };
        app.SaveLayout(expanded);
        app.Execute(TimerCommand.Start);
        app.Execute(TimerCommand.Split);
        results.Add(await Measure("Subsplits, all sections expanded, timer running", duration));
        app.Execute(TimerCommand.ResetWithoutSaving);
        app.SaveLayout(plain);
        app.OpenSplits(small);

        var editor = new LayoutEditorWindow(app);
        editor.Show(main);
        results.Add(await Measure("layout editor open, static", duration));
        app.Execute(TimerCommand.Start);
        results.Add(await Measure("layout editor open, timer running", duration));
        app.Execute(TimerCommand.ResetWithoutSaving);
        // The preview's simulated Running state (a private copy of the run with a frozen clock: drawn once, then static).
        editor.SetScenario(PreviewScenario.Running);
        results.Add(await Measure("layout editor open, simulated Running state (frozen clock)", duration));
        editor.SetScenario(PreviewScenario.Live);
        // The active preview: unsaved edits shown on the timer window too ("Show on timer window"), timer running.
        editor.SetLivePreview(true);
        app.Execute(TimerCommand.Start);
        results.Add(await Measure("layout editor open, preview on the timer window, timer running", duration));
        app.Execute(TimerCommand.ResetWithoutSaving);
        editor.SetLivePreview(false);
        editor.Close();
        await Task.Delay(300);

        results.Add(await AudioPlayback(app, root, duration));

        // Web displays: three displays with a connected client each, timer running.
        results.Add(await WebDisplays(app, duration));

        // Large history: reset and comparison switching.
        foreach (var (segments, attempts) in new[] { (80, 1500), (200, 20000) })
        {
            var synthetic = SyntheticRun(segments, attempts);
            string file = Save(root, $"large-{segments}x{attempts}", synthetic);
            var r = new JsonObject { ["scenario"] = $"large history {segments}×{attempts}", ["fileMiB"] = Math.Round(new FileInfo(file).Length / 1048576.0, 1) };
            if (app.OpenSplits(file).Error is { } openError)
            {
                // Larger than a splits file may be (64 MB): measure the same run applied directly.
                r["loadedFrom"] = "memory (" + openError + ")";
                if (app.ApplyEditedRun(synthetic, timingChanged: true) is { } applyError) throw new InvalidOperationException(applyError);
            }
            if (app.Engine.Run.Segments.Count != segments || app.Engine.Run.AttemptHistory.Count != attempts) throw new InvalidOperationException($"the {segments}×{attempts} run was not loaded");
            app.SelectComparison(ComparisonNames.AverageSegments);
            main.Frame();
            app.Execute(TimerCommand.Start);
            app.Execute(TimerCommand.Split);
            app.Execute(TimerCommand.Split);
            var sw = Stopwatch.StartNew();
            app.Execute(TimerCommand.Reset);
            double reset = sw.Elapsed.TotalMilliseconds;
            main.Frame();
            r["resetMs"] = Math.Round(reset, 1);
            r["resetToFirstFrameMs"] = Math.Round(sw.Elapsed.TotalMilliseconds, 1);
            var switches = new JsonObject();
            foreach (var c in ComparisonNames.Generated)
            {
                sw.Restart();
                app.SelectComparison(c);
                main.Frame();
                switches[c] = Math.Round(sw.Elapsed.TotalMilliseconds, 1);
            }
            r["switchToComparisonMs"] = switches;
            sw.Restart();
            app.SelectComparison(ComparisonNames.BalancedPB);
            main.Frame();
            r["switchBackCachedMs"] = Math.Round(sw.Elapsed.TotalMilliseconds, 2);
            // The first reset after opening checks the whole history; later resets only check what changed.
            app.SelectComparison(ComparisonNames.AverageSegments);
            main.Frame();
            app.Execute(TimerCommand.Start);
            sw.Restart();
            app.Execute(TimerCommand.Split);
            r["splitMs"] = Math.Round(sw.Elapsed.TotalMilliseconds, 2);
            main.Frame();
            r["splitToFrameMs"] = Math.Round(sw.Elapsed.TotalMilliseconds, 1);
            app.Execute(TimerCommand.Split);
            main.Frame();
            sw.Restart();
            app.Execute(TimerCommand.Reset);
            r["secondResetMs"] = Math.Round(sw.Elapsed.TotalMilliseconds, 1);
            main.Frame();
            r["secondResetToFirstFrameMs"] = Math.Round(sw.Elapsed.TotalMilliseconds, 1);
            sw.Restart();
            app.Execute(TimerCommand.Start);
            app.Execute(TimerCommand.ResetWithoutSaving);
            r["startAndResetWithoutSavingMs"] = Math.Round(sw.Elapsed.TotalMilliseconds, 1);
            main.Frame();
            r["startAndResetWithoutSavingToFrameMs"] = Math.Round(sw.Elapsed.TotalMilliseconds, 1);
            // Saving the splits (on the UI thread, as Save Splits does).
            sw.Restart();
            var (saved, saveMessage) = app.SaveSplits(file, confirmOverwrite: true);
            r["saveSplitsMs"] = Math.Round(sw.Elapsed.TotalMilliseconds, 1);
            if (saved != AppController.SaveOutcome.Saved) r["saveError"] = saveMessage;
            else r["savedFileMiB"] = Math.Round(new FileInfo(file).Length / 1048576.0, 1);
            Console.WriteLine($"BENCH {r.ToJsonString()}");
            results.Add(r);
            app.Execute(TimerCommand.Start);
            results.Add(await Measure($"large history {segments}×{attempts}, timer running", duration));
            app.Execute(TimerCommand.ResetWithoutSaving);
            if (segments == 80)
            {
                results.Add(await FrequentResets(app, main, $"frequent resets (start, 2 splits, reset every second), {segments}×{attempts}", duration));
                results.Add(await ComparisonSwitching(app, main, $"comparison switching (every 0.5 s, timer running), {segments}×{attempts}", duration));
            }
        }
        app.OpenSplits(small);
    }

    /// <summary>Median, 95th percentile and maximum of <paramref name="values"/> (milliseconds).</summary>
    private static JsonObject Spread(List<double> values)
    {
        if (values.Count == 0) return new JsonObject { ["count"] = 0 };
        var sorted = values.Order().ToList();
        return new JsonObject
        {
            ["count"] = sorted.Count, ["median"] = Math.Round(sorted[sorted.Count / 2], 2),
            ["p95"] = Math.Round(sorted[Math.Min(sorted.Count - 1, (int)(0.95 * sorted.Count))], 2), ["max"] = Math.Round(sorted[^1], 2),
        };
    }

    /// <summary>A command applied, then the next frame of the timer window built; both times recorded.</summary>
    private static void Timed(AppController app, MainWindow main, TimerCommand command, List<double> commandMs, List<double> toFrameMs)
    {
        var sw = Stopwatch.StartNew();
        app.Execute(command);
        commandMs.Add(sw.Elapsed.TotalMilliseconds);
        main.Frame();
        toFrameMs.Add(sw.Elapsed.TotalMilliseconds);
    }

    /// <summary>Attempts in quick succession (each reset saves the attempt to the history, as a real reset does).</summary>
    private static async Task<JsonObject> FrequentResets(AppController app, MainWindow main, string name, TimeSpan duration)
    {
        List<double> start = [], startFrame = [], split = [], splitFrame = [], reset = [], resetFrame = [];
        int attemptsBefore = app.Engine.Run.AttemptHistory.Count;
        var r = await Measure(name, duration, async (_, token) =>
        {
            while (!token.IsCancellationRequested)
            {
                Timed(app, main, TimerCommand.Start, start, startFrame);
                await Task.Delay(250, token);
                Timed(app, main, TimerCommand.Split, split, splitFrame);
                await Task.Delay(250, token);
                Timed(app, main, TimerCommand.Split, split, splitFrame);
                await Task.Delay(250, token);
                Timed(app, main, TimerCommand.Reset, reset, resetFrame);
                await Task.Delay(250, token);
            }
        });
        if (app.Engine.Phase != RunPhase.NotRunning) app.Execute(TimerCommand.ResetWithoutSaving);
        r["attemptsAdded"] = app.Engine.Run.AttemptHistory.Count - attemptsBefore;
        r["commandMs"] = new JsonObject { ["start"] = Spread(start), ["split"] = Spread(split), ["reset"] = Spread(reset) };
        r["commandToFrameMs"] = new JsonObject { ["start"] = Spread(startFrame), ["split"] = Spread(splitFrame), ["reset"] = Spread(resetFrame) };
        Console.WriteLine($"BENCH resets {r["commandMs"]!.ToJsonString()} to frame {r["commandToFrameMs"]!.ToJsonString()}");
        return r;
    }

    /// <summary>The comparison switched every half second while the timer runs: each switch until its frame is built.</summary>
    private static async Task<JsonObject> ComparisonSwitching(AppController app, MainWindow main, string name, TimeSpan duration)
    {
        string[] cycle = [ComparisonNames.PersonalBest, .. ComparisonNames.Generated];
        var first = new JsonObject();
        List<double> later = [];
        app.Execute(TimerCommand.Start);
        var r = await Measure(name, duration, async (_, token) =>
        {
            for (int i = 0; !token.IsCancellationRequested; i++)
            {
                string comparison = cycle[i % cycle.Length];
                var sw = Stopwatch.StartNew();
                app.SelectComparison(comparison);
                main.Frame();
                double ms = sw.Elapsed.TotalMilliseconds;
                if (i < cycle.Length) first[comparison] = Math.Round(ms, 1);
                else later.Add(ms);
                await Task.Delay(500, token);
            }
        });
        app.Execute(TimerCommand.ResetWithoutSaving);
        app.SelectComparison(ComparisonNames.PersonalBest);
        r["firstSwitchToFrameMs"] = first;
        r["laterSwitchToFrameMs"] = Spread(later);
        Console.WriteLine($"BENCH switching first {first.ToJsonString()} later {r["laterSwitchToFrameMs"]!.ToJsonString()}");
        return r;
    }

    /// <summary>
    /// Sound Effects on split, reset and start, played through the real process output with a stand-in player (a
    /// script that reads the file and waits 0.3 s), so LinuXSplit's own cost (starting and stopping player processes)
    /// is measured without sending sound to the computer's outputs.
    /// </summary>
    private static async Task<JsonObject> AudioPlayback(AppController app, string root, TimeSpan duration)
    {
        if (!OperatingSystem.IsLinux()) return new JsonObject { ["scenario"] = "audio playback", ["skipped"] = "the stand-in player is a shell script" };
        string dir = Path.Combine(root, "sound");
        Directory.CreateDirectory(dir);
        string wav = Path.Combine(dir, "beep.wav");
        using (var w = new BinaryWriter(File.Create(wav)))
        {
            int samples = 22050 / 4; // 0.25 s, 16-bit mono, silence
            w.Write("RIFF"u8); w.Write(36 + samples * 2); w.Write("WAVEfmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1);
            w.Write(22050); w.Write(44100); w.Write((short)2); w.Write((short)16); w.Write("data"u8); w.Write(samples * 2);
            w.Write(new byte[samples * 2]);
        }
        string played = Path.Combine(dir, "played.txt");
        string player = Path.Combine(dir, "pw-play");
        File.WriteAllText(player, $"#!/bin/sh\nfor a; do f=\"$a\"; done\ncat \"$f\" > /dev/null\necho x >> '{played}'\nsleep 0.3\n");
        File.SetUnixFileMode(player, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var layout = app.Layout.Clone();
        var sounds = new SoundComponent();
        foreach (var e in new[] { SoundEvent.StartTimer, SoundEvent.Split, SoundEvent.Reset }) sounds.Edit(e).Files = [wav];
        layout.Components.Add(sounds);
        var before = app.Layout.Clone();
        app.SaveLayout(layout);
        app.Sounds.SetOutput(new ProcessSoundOutput(null, player));
        var r = await Measure("audio playback (sound on start, split and reset; stand-in player)", duration, async (_, token) =>
        {
            while (!token.IsCancellationRequested)
            {
                app.Execute(TimerCommand.Start);
                for (int i = 0; i < 3; i++)
                {
                    await Task.Delay(500, token);
                    app.Execute(TimerCommand.Split);
                }
                await Task.Delay(500, token);
                app.Execute(TimerCommand.ResetWithoutSaving);
                await Task.Delay(500, token);
            }
        });
        if (app.Engine.Phase != RunPhase.NotRunning) app.Execute(TimerCommand.ResetWithoutSaving);
        app.Sounds.SetOutput(new SilentSoundOutput());
        await Task.Delay(500);
        r["soundsPlayed"] = File.Exists(played) ? File.ReadAllLines(played).Length : 0;
        app.SaveLayout(before);
        return r;
    }

    private static async Task<JsonObject> WebDisplays(AppController app, TimeSpan duration)
    {
        app.Settings.Web.Port = 47000 + Random.Shared.Next(0, 2000);
        app.Settings.Web.Displays.Clear();
        app.Settings.Web.Displays.Add(new WebDisplay { Name = "Active layout", Layout = "active", Fps = 30 });
        foreach (var (id, name, _) in LinuxSplit.Web.BuiltinWebLayouts.All.Take(2))
            app.Settings.Web.Displays.Add(new WebDisplay { Name = name, Layout = "builtin:" + id, Fps = 30 });
        if (app.StartWebServer() is { } error) return new JsonObject { ["scenario"] = "web displays", ["error"] = error };
        long messages = 0, bytes = 0;
        var sockets = new List<ClientWebSocket>();
        foreach (var d in app.Settings.Web.Displays)
        {
            sockets.Add(await Client(app, d, n => { Interlocked.Add(ref bytes, n); Interlocked.Increment(ref messages); }));
        }
        app.Execute(TimerCommand.Start);
        await Task.Delay(1000);
        long m0 = Interlocked.Read(ref messages), b0 = Interlocked.Read(ref bytes);
        var sw = Stopwatch.StartNew();
        var result = await Measure("3 web displays connected, timer running", duration);
        double secs = sw.Elapsed.TotalSeconds;
        result["webMessagesPerSecond"] = Math.Round((Interlocked.Read(ref messages) - m0) / secs, 1);
        result["webKiBPerSecond"] = Math.Round((Interlocked.Read(ref bytes) - b0) / 1024.0 / secs, 2);
        Console.WriteLine($"BENCH web {result["webMessagesPerSecond"]} messages/s, {result["webKiBPerSecond"]} KiB/s");
        // A full snapshot of each display (sent when a client connects or the layout changes): build time and size.
        var snapshots = new JsonObject();
        foreach (var d in app.Settings.Web.Displays)
        {
            var times = new List<double>();
            int size = 0;
            for (int i = 0; i < 50; i++)
            {
                var t = Stopwatch.StartNew();
                var snapshot = app.WebServer.BuildSnapshot(d);
                size = snapshot is null ? 0 : System.Text.Encoding.UTF8.GetByteCount(snapshot.ToJsonString());
                times.Add(t.Elapsed.TotalMilliseconds);
            }
            snapshots[d.Name] = new JsonObject { ["bytes"] = size, ["buildAndSerializeMs"] = Spread(times) };
        }
        result["snapshots"] = snapshots;
        app.Execute(TimerCommand.ResetWithoutSaving);
        foreach (var ws in sockets) await Close(ws);
        app.StopWebServer();
        return result;
    }

    /// <summary>A WebSocket client of <paramref name="display"/> that counts each whole message's bytes.</summary>
    private static async Task<ClientWebSocket> Client(AppController app, WebDisplay display, Action<long> message)
    {
        var ws = new ClientWebSocket();
        await ws.ConnectAsync(new Uri($"ws://127.0.0.1:{app.Settings.Web.Port}/d/{display.Token}/ws"), CancellationToken.None);
        _ = Task.Run(async () =>
        {
            var buffer = new byte[65536];
            long size = 0;
            try
            {
                while (ws.State == WebSocketState.Open)
                {
                    var m = await ws.ReceiveAsync(buffer, CancellationToken.None);
                    size += m.Count;
                    if (m.EndOfMessage) { message(size); size = 0; }
                }
            }
            catch (WebSocketException) { }
            catch (ObjectDisposedException) { }
        });
        return ws;
    }

    private static async Task Close(ClientWebSocket ws)
    {
        try { await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "", CancellationToken.None); }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException) { }
        ws.Dispose();
    }

    [System.Runtime.InteropServices.DllImport("libc", EntryPoint = "malloc_trim")]
    private static extern int malloc_trim(nuint pad);

    private static void MallocTrim()
    {
        try { malloc_trim(0); }
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }
    }

    /// <summary>Managed heap after the runtime's most recent full collection (not forced), without free space; -1 before one.</summary>
    private static double LastFullHeapMiB()
    {
        var blocking = GC.GetGCMemoryInfo(GCKind.FullBlocking);
        var background = GC.GetGCMemoryInfo(GCKind.Background);
        var last = blocking.Index >= background.Index ? blocking : background;
        return last.Index == 0 ? -1 : (last.HeapSizeBytes - last.FragmentedBytes) / 1048576.0;
    }

    private static int OpenFiles()
    {
        try { return Directory.GetFiles("/proc/self/fd").Length; }
        catch (IOException) { return -1; }
        catch (UnauthorizedAccessException) { return -1; }
    }

    /// <summary>
    /// <c>--benchmark seconds out.json soak</c>: a long-running test of the real application with the styled layout,
    /// three connected web displays and the timer cycling all the time: a split every 0.5 s, a skipped and undone
    /// split, a pause and a comparison switch in every attempt; every tenth attempt is reset with saving (the history
    /// grows), the others without. Every minute the Layout Editor is opened and closed and one web client reconnects.
    /// Once a minute the process is sampled as it runs (no forced collection; managed memory is the heap after the
    /// runtime's latest full collection). Managed memory, resident memory, open
    /// files and threads must not still be growing in the last third of the run (compared with the middle third), the
    /// render caches must stay within their bounds and the web clients must receive updates.
    /// </summary>
    private static async Task Soak(AppController app, IClassicDesktopStyleApplicationLifetime lifetime, string root, TimeSpan duration, JsonArray results, List<string> failures)
    {
        var main = (MainWindow)lifetime.MainWindow!;
        Main = main;
        await Task.Delay(1500);
        foreach (var w in lifetime.Windows.Where(w => w != main).ToList()) w.Close();
        app.Engine.ManualRepeatGuard = TimeSpan.Zero;
        app.OpenSplits(Save(root, "soak", SyntheticRun(12, 300)));
        app.Sounds.SetOutput(new LinuxSplit.Layout.SilentSoundOutput());
        app.SaveLayout(StyledLayout(root, app.Layout.Clone()));

        app.Settings.Web.Port = 47000 + Random.Shared.Next(0, 2000);
        app.Settings.Web.Displays.Clear();
        app.Settings.Web.Displays.Add(new WebDisplay { Name = "Active layout", Layout = "active", Fps = 30 });
        foreach (var (id, name, _) in LinuxSplit.Web.BuiltinWebLayouts.All.Take(2))
            app.Settings.Web.Displays.Add(new WebDisplay { Name = name, Layout = "builtin:" + id, Fps = 30 });
        if (app.StartWebServer() is { } error) { failures.Add("soak: web server " + error); return; }
        long messages = 0, bytes = 0;
        void Count(long n) { Interlocked.Add(ref bytes, n); Interlocked.Increment(ref messages); }
        var sockets = new List<ClientWebSocket>();
        foreach (var d in app.Settings.Web.Displays) sockets.Add(await Client(app, d, Count));

        var process = Process.GetCurrentProcess();
        var samples = new List<JsonObject>();
        var wall = Stopwatch.StartNew();
        var nextSample = TimeSpan.Zero;
        // Diagnostics (benchmark only): LINUXSPLIT_SOAK_EDITOR_SECONDS changes the Layout Editor interval (0: never);
        // LINUXSPLIT_SOAK_TRIM=1 returns freed native heap memory to the system before each sample (glibc malloc_trim),
        // which separates memory the allocator keeps from memory still in use.
        var editorInterval = TimeSpan.FromSeconds(double.TryParse(Environment.GetEnvironmentVariable("LINUXSPLIT_SOAK_EDITOR_SECONDS"), System.Globalization.CultureInfo.InvariantCulture, out double es) ? es : 60);
        bool trim = Environment.GetEnvironmentVariable("LINUXSPLIT_SOAK_TRIM") == "1";
        // LINUXSPLIT_SOAK_FORCE_GC=1 collects before each sample (diagnosis only; results are then not the process as it runs).
        bool forceGc = Environment.GetEnvironmentVariable("LINUXSPLIT_SOAK_FORCE_GC") == "1";
        var nextWindows = editorInterval > TimeSpan.Zero ? editorInterval : TimeSpan.MaxValue;
        long renders0 = 0, messages0 = 0, bytes0 = 0, alloc0 = 0;
        int gen0 = 0, gen1 = 0, gen2 = 0, attempts = 0, reconnects = 0;
        double latencyMax = 0;
        var sampleClock = Stopwatch.StartNew();
        double Latency(long posted) => Stopwatch.GetElapsedTime(posted).TotalMilliseconds;

        while (true)
        {
            if (wall.Elapsed >= nextSample)
            {
                // The process as it runs: no forced collection and no trimming unless a diagnostic variable asks for it.
                if (forceGc) { GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); }
                if (trim) MallocTrim();
                process.Refresh();
                double secs = Math.Max(sampleClock.Elapsed.TotalSeconds, 0.001);
                var caches = LayoutView.CacheSizes;
                var sample = new JsonObject
                {
                    ["minute"] = Math.Round(wall.Elapsed.TotalMinutes, 1),
                    ["rssMiB"] = Math.Round(process.WorkingSet64 / 1048576.0, 1),
                    ["managedMiB"] = Math.Round(forceGc ? GC.GetTotalMemory(false) / 1048576.0 : LastFullHeapMiB(), 2),
                    ["heapNowMiB"] = Math.Round(GC.GetTotalMemory(false) / 1048576.0, 2),
                    ["openFiles"] = OpenFiles(),
                    ["threads"] = process.Threads.Count,
                    ["allocKiBPerSecond"] = Math.Round((GC.GetTotalAllocatedBytes() - alloc0) / 1024.0 / secs, 1),
                    ["gen0PerMinute"] = Math.Round((GC.CollectionCount(0) - gen0) / secs * 60, 1),
                    ["gen1PerMinute"] = Math.Round((GC.CollectionCount(1) - gen1) / secs * 60, 1),
                    ["gen2PerMinute"] = Math.Round((GC.CollectionCount(2) - gen2) / secs * 60, 1),
                    ["rendersPerSecond"] = Math.Round((LayoutView.Renders - renders0) / secs, 1),
                    ["webMessagesPerSecond"] = Math.Round((Interlocked.Read(ref messages) - messages0) / secs, 1),
                    ["webKiBPerSecond"] = Math.Round((Interlocked.Read(ref bytes) - bytes0) / 1024.0 / secs, 2),
                    ["uiLatencyMsMax"] = Math.Round(latencyMax, 1),
                    ["cachedTexts"] = caches.Texts, ["cachedOutlines"] = caches.Outlines, ["cachedBrushes"] = caches.Brushes,
                    ["attempts"] = attempts, ["historyAttempts"] = app.Engine.Run.AttemptHistory.Count, ["reconnects"] = reconnects,
                };
                if (samples.Count > 0) Console.WriteLine($"SOAK {sample.ToJsonString()}"); // the first sample has no interval
                samples.Add(sample);
                renders0 = LayoutView.Renders; messages0 = Interlocked.Read(ref messages); bytes0 = Interlocked.Read(ref bytes); alloc0 = GC.GetTotalAllocatedBytes();
                gen0 = GC.CollectionCount(0); gen1 = GC.CollectionCount(1); gen2 = GC.CollectionCount(2);
                latencyMax = 0;
                sampleClock.Restart();
                nextSample += TimeSpan.FromMinutes(1);
            }
            if (wall.Elapsed >= duration) break;
            if (wall.Elapsed >= nextWindows)
            {
                nextWindows += editorInterval;
                var editor = new LayoutEditorWindow(app);
                editor.Show(main);
                await Task.Delay(1500);
                editor.Close();
                int i = reconnects++ % sockets.Count;
                await Close(sockets[i]);
                sockets[i] = await Client(app, app.Settings.Web.Displays[i], Count);
            }

            // One attempt.
            attempts++;
            app.Execute(TimerCommand.Start);
            for (int s = 0; s < app.Engine.Run.Segments.Count; s++)
            {
                await Task.Delay(500);
                long posted = Stopwatch.GetTimestamp();
                await Dispatcher.UIThread.InvokeAsync(() => latencyMax = Math.Max(latencyMax, Latency(posted)), DispatcherPriority.Background);
                if (s == 3) { app.Execute(TimerCommand.SkipSplit); app.Execute(TimerCommand.UndoSplit); }
                if (s == 6) { app.Execute(TimerCommand.Pause); await Task.Delay(200); app.Execute(TimerCommand.Resume); }
                if (s == 8) app.Execute(TimerCommand.SwitchComparisonNext);
                app.Execute(TimerCommand.Split);
            }
            await Task.Delay(300);
            app.Execute(attempts % 10 == 0 ? TimerCommand.Reset : TimerCommand.ResetWithoutSaving);
        }
        foreach (var ws in sockets) await Close(ws);
        app.StopWebServer();

        // Growth: the average of the middle third of the samples against the last third. Native memory settles over
        // the first minutes (font, glyph and drawing caches; the allocator keeps freed memory), so a leak shows as
        // growth that continues into the last third. Total growth is reported too.
        static double Value(JsonObject x, string key) => double.Parse(x[key]!.ToJsonString(), System.Globalization.CultureInfo.InvariantCulture);
        var measured = samples.Skip(1).ToList(); // the first sample is taken before anything ran
        var summary = new JsonObject { ["scenario"] = $"soak {duration.TotalMinutes:0} min", ["attempts"] = attempts, ["editorEverySeconds"] = editorInterval.TotalSeconds, ["mallocTrim"] = trim, ["forcedGc"] = forceGc, ["samples"] = new JsonArray([.. samples.Select(x => (JsonNode)x.DeepClone())]) };
        if (measured.Count < 9) failures.Add($"soak: too short for a growth check ({measured.Count} samples; at least 9 minutes)");
        else
        {
            int third = measured.Count / 3;
            var middle = measured.Skip(third).Take(third).ToList();
            var last = measured.TakeLast(third).ToList();
            double Growth(string key) => last.Average(x => Value(x, key)) - middle.Average(x => Value(x, key));
            var growth = new JsonObject
            {
                ["managedMiB"] = Math.Round(Growth("managedMiB"), 2),
                ["rssMiB"] = Math.Round(Growth("rssMiB"), 1),
                ["openFiles"] = Math.Round(Growth("openFiles"), 1),
                ["threads"] = Math.Round(Growth("threads"), 1),
            };
            summary["growthMiddleToLastThird"] = growth;
            summary["rssMiBFirstToLast"] = $"{Value(measured[0], "rssMiB")} → {Value(measured[^1], "rssMiB")}";
            Console.WriteLine($"SOAK growth (middle → last third) {growth.ToJsonString()}; resident {summary["rssMiBFirstToLast"]} MiB");
            // Limits: managed memory may grow a little with the saved attempts (one per ten attempts).
            if (Value(growth, "managedMiB") > 2) failures.Add($"soak: managed memory still growing ({growth["managedMiB"]} MiB)");
            if (Value(growth, "rssMiB") > 16) failures.Add($"soak: resident memory still growing ({growth["rssMiB"]} MiB)");
            if (Value(growth, "openFiles") > 4) failures.Add($"soak: open files still growing (+{growth["openFiles"]})");
            if (Value(growth, "threads") > 4) failures.Add($"soak: threads still growing (+{growth["threads"]})");
        }
        foreach (var x in samples)
            if (Value(x, "cachedTexts") > 2048 || Value(x, "cachedOutlines") > 1024 || Value(x, "cachedBrushes") > 512)
                failures.Add($"soak: render caches above their bounds at minute {x["minute"]}");
        if (Interlocked.Read(ref messages) == 0) failures.Add("soak: the web clients received nothing");
        results.Add(summary);
    }
}
