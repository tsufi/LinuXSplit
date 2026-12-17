using System.Diagnostics;
using LinuxSplit.Timing;
using LinuxSplit.Visual;

/// <summary>Phase 9/10: recognition fixtures, rule engine reliability, dry run, timer integration, capture lifecycle.</summary>
internal static class VisualRecognitionTests
{
    private static int _failures;

    private static void Check(bool ok, string what)
    {
        if (ok) return;
        _failures++;
        Console.Error.WriteLine("FAIL: visual-recognition: " + what);
    }

    // ---------------- Synthetic gameplay fixtures (no user data, no screen capture) ----------------

    /// <summary>A 320×180 "game" frame: gradient background, optional logo (top left), marker (bottom right), brightness factor.</summary>
    internal static RgbaImage Frame(bool logo = false, bool marker = false, double brightness = 1, int noise = 0, int seed = 1, int w = 320, int h = 180)
    {
        var img = new RgbaImage(w, h);
        var rnd = new Random(seed);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                double fx = (double)x / w, fy = (double)y / h;
                int r = (int)(40 + 80 * fx), g = (int)(60 + 60 * fy), b = 110;
                if (logo && fx is >= 0.1 and < 0.4 && fy is >= 0.1 and < 0.3)
                {
                    bool stripe = ((int)(fx * 60) + (int)(fy * 40)) % 2 == 0;
                    (r, g, b) = stripe ? (230, 40, 60) : (250, 220, 230);
                }
                if (marker && fx is >= 0.8 and < 0.95 && fy is >= 0.75 and < 0.9) (r, g, b) = (40, 230, 120);
                int i = (y * w + x) * 4;
                img.Pixels[i] = Px(r * brightness, noise, rnd); img.Pixels[i + 1] = Px(g * brightness, noise, rnd); img.Pixels[i + 2] = Px(b * brightness, noise, rnd); img.Pixels[i + 3] = 255;
            }
        return img;
    }

    private static byte Px(double v, int noise, Random rnd) => (byte)Math.Clamp(v + (noise > 0 ? rnd.Next(-noise, noise + 1) : 0), 0, 255);

    /// <summary>Block-averages 8×8 blocks with some quantisation, roughly like heavy video compression.</summary>
    internal static RgbaImage Compress(RgbaImage src)
    {
        var o = src.Clone();
        for (int by = 0; by < src.Height; by += 8)
            for (int bx = 0; bx < src.Width; bx += 8)
                for (int c = 0; c < 3; c++)
                {
                    int sum = 0, n = 0;
                    for (int y = by; y < Math.Min(by + 8, src.Height); y++) for (int x = bx; x < Math.Min(bx + 8, src.Width); x++) { sum += src.Pixels[(y * src.Width + x) * 4 + c]; n++; }
                    int mean = sum / n;
                    for (int y = by; y < Math.Min(by + 8, src.Height); y++)
                        for (int x = bx; x < Math.Min(bx + 8, src.Width); x++)
                        {
                            int i = (y * src.Width + x) * 4 + c;
                            o.Pixels[i] = (byte)Math.Clamp((mean + (src.Pixels[i] - mean) / 2) / 6 * 6, 0, 255);
                        }
                }
        return o;
    }

    /// <summary>Pillarboxed 4:3 content inside a 16:9 frame (emulator with black bars).</summary>
    internal static RgbaImage Pillarbox(RgbaImage content, int w, int h)
    {
        var o = RgbaImage.Solid(w, h, 0, 0, 0);
        int cw = h * 4 / 3, x0 = (w - cw) / 2;
        var scaled = content.Resize(cw, h);
        for (int y = 0; y < h; y++) Buffer.BlockCopy(scaled.Pixels, y * cw * 4, o.Pixels, (y * w + x0) * 4, cw * 4);
        return o;
    }

    private static readonly NormRect LogoRegion = new(0.1, 0.1, 0.3, 0.2);
    private static readonly NormRect MarkerRegion = new(0.8, 0.75, 0.15, 0.15);

    internal static int SelfTest()
    {
        _failures = 0;
        string root = Path.Combine(Path.GetTempPath(), $"lxs-visual-rec-{Environment.ProcessId}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            Recognition();
            Rules();
            Integration();
            Sessions(root);
        }
        finally { Directory.Delete(root, true); }
        Console.WriteLine(_failures == 0
            ? "PASS: visual recognition (image/mask/alternatives, resolution, noise, compression, black, brightness, colour, HSV, scene change, fades, sequences, calibration), " +
              "rules (edges, confirmation, re-arming, cooldown, delay, one-time, phases, splits, required rules, one action per frame, duplicates, invalidation), dry run, timer integration, capture lifecycle."
            : $"FAIL: visual recognition: {_failures} check(s)");
        return _failures == 0 ? 0 : 1;
    }

    private static (VisualProfile Profile, Dictionary<string, RgbaImage> Assets) Profile(params VisualRule[] rules)
    {
        var assets = new Dictionary<string, RgbaImage> { ["img-logo0000001"] = Frame(logo: true).Crop(LogoRegion), ["img-marker00001"] = Frame(marker: true).Crop(MarkerRegion) };
        var p = new VisualProfile { Manifest = new ProfileManifest { Id = "va-test0000001", Name = "Fixture" } };
        p.Rules.Rules.AddRange(rules);
        p.Settings.AnalysisWidth = 0;
        return (p, assets);
    }

    private static Condition Logo(double threshold = 0.9) => new() { Kind = ConditionKind.Image, Assets = ["img-logo0000001"], Region = LogoRegion, Threshold = threshold };
    private static Condition Marker() => new() { Kind = ConditionKind.Image, Assets = ["img-marker00001"], Region = MarkerRegion, Threshold = 0.9 };
    private static Condition Black() => new() { Kind = ConditionKind.Black, Level = 0.08, Threshold = 0.95 };

    private static Match Eval(FrameAnalyzer a, Condition c, RgbaImage frame, double ms = 0)
    {
        a.BeginFrame(frame, TimeSpan.FromMilliseconds(ms));
        return a.Evaluate(c);
    }

    private static void Recognition()
    {
        var (_, assets) = Profile();
        var a = new FrameAnalyzer(id => assets.GetValueOrDefault(id));
        var logo = Logo();
        var hit = Eval(a, logo, Frame(logo: true));
        Check(hit.IsMatch && hit.Confidence > 0.99, $"exact reference matches ({hit.Confidence:P1})");
        var miss = Eval(a, logo, Frame());
        Check(!miss.IsMatch && miss.Confidence < 0.8, $"absent logo does not match ({miss.Confidence:P1})");
        var big = Eval(a, logo, Frame(logo: true, w: 1280, h: 720));
        Check(big.IsMatch && big.Confidence > 0.95, $"resolution independent: 1280×720 frame vs 320×180 reference ({big.Confidence:P1})");
        var noisy = Eval(a, logo, Frame(logo: true, noise: 25, seed: 7));
        Check(noisy.IsMatch, $"capture noise tolerated ({noisy.Confidence:P1})");
        var compressed = Eval(a, logo, Compress(Frame(logo: true, noise: 10)));
        Check(compressed.IsMatch, $"compression artefacts tolerated ({compressed.Confidence:P1})");
        var shifted = Eval(a, new Condition { Kind = ConditionKind.Image, Assets = ["img-logo0000001"], Region = new(0.13, 0.12, 0.3, 0.2) }, Frame(logo: true));
        Check(!shifted.IsMatch, $"a clearly misaligned region does not match ({shifted.Confidence:P1})");
        Check(!Eval(a, logo, Frame(marker: true)).IsMatch && !Eval(a, logo, RgbaImage.Solid(320, 180, 240, 120, 140)).IsMatch && !Eval(a, logo, RgbaImage.Solid(320, 180, 0, 0, 0)).IsMatch,
            "unrelated pictures (other content, flat colour close to the logo's average, black) do not match");
        var dim = Eval(a, logo, Frame(logo: true, brightness: 0.6));
        Check(!dim.IsMatch, $"strongly darker picture does not match without calibration ({dim.Confidence:P1})");
        a.Calibration = new Calibration { Contrast = 1 / 0.6, Brightness = 128 * (1 / 0.6 - 1) }; // v' = v / 0.6
        var calibrated = Eval(a, logo, Frame(logo: true, brightness: 0.6));
        Check(calibrated.IsMatch, $"brightness/contrast calibration restores the match ({calibrated.Confidence:P1})");
        a.Calibration = new Calibration();

        // Alternatives: the second image matches.
        var alt = new Condition { Kind = ConditionKind.Image, Assets = ["img-marker00001", "img-logo0000001"], Region = LogoRegion, Threshold = 0.9 };
        Check(Eval(a, alt, Frame(logo: true)) is { IsMatch: true, Detail: var d } && d.Contains("img-logo"), "alternative reference images");

        // Mask: ignore the right half of the logo region, which differs.
        var altered = Frame(logo: true);
        var px = LogoRegion.ToPixels(320, 180);
        for (int y = px.Y; y < px.Y + px.H; y++) for (int x = px.X + px.W / 2; x < px.X + px.W; x++) { int i = (y * 320 + x) * 4; altered.Pixels[i] = 0; altered.Pixels[i + 1] = 255; altered.Pixels[i + 2] = 0; }
        var mask = new RgbaImage(px.W, px.H);
        for (int y = 0; y < px.H; y++) for (int x = 0; x < px.W; x++) { int i = (y * px.W + x) * 4; byte v = x < px.W / 2 - 2 ? (byte)255 : (byte)0; mask.Pixels[i] = mask.Pixels[i + 1] = mask.Pixels[i + 2] = v; mask.Pixels[i + 3] = 255; }
        assets["img-mask0000001"] = mask;
        Check(!Eval(a, logo, altered).IsMatch, "partly covered logo fails without a mask");
        var masked = Eval(a, new Condition { Kind = ConditionKind.Image, Assets = ["img-logo0000001"], Mask = "img-mask0000001", Region = LogoRegion, Threshold = 0.9 }, altered);
        Check(masked.IsMatch, $"mask ignores the covered part ({masked.Confidence:P1})");

        // Calibration: pillarboxed emulator output.
        var boxed = Pillarbox(Frame(logo: true), 640, 360);
        Check(!Eval(a, logo, boxed).IsMatch, "pillarboxed frame does not match uncalibrated");
        a.Calibration = new Calibration { Content = new NormRect(0.125, 0, 0.75, 1) };
        Check(Eval(a, logo, boxed).IsMatch, "content-area calibration (4:3 in 16:9) restores the match");
        a.Calibration = new Calibration();

        Check(Eval(a, Black(), RgbaImage.Solid(64, 36, 3, 3, 3)).IsMatch && !Eval(a, Black(), Frame()).IsMatch, "black-screen detection");
        Check(Eval(a, Black(), RgbaImage.Solid(64, 36, 12, 12, 12)).IsMatch, "near-black (capture card black level) still counts as black");
        var bright = new Condition { Kind = ConditionKind.Brightness, Level = 0.7, Compare = Comparison.Above };
        Check(Eval(a, bright, RgbaImage.Solid(8, 8, 240, 240, 240)).IsMatch && !Eval(a, bright, Frame()).IsMatch, "brightness above");
        bright.Compare = Comparison.Below; bright.Level = 0.2;
        Check(Eval(a, bright, RgbaImage.Solid(8, 8, 20, 20, 20)).IsMatch, "brightness below");
        var green = new Condition { Kind = ConditionKind.Color, Color = "#28E678", Tolerance = 20, Threshold = 0.9, Region = MarkerRegion };
        Check(Eval(a, green, Frame(marker: true)).IsMatch && !Eval(a, green, Frame()).IsMatch, "colour detection");
        var hue = new Condition { Kind = ConditionKind.ColorRange, HueMin = 120, HueMax = 170, SatMin = 0.5, ValMin = 0.5, Threshold = 0.9, Region = MarkerRegion };
        Check(Eval(a, hue, Frame(marker: true, noise: 15)).IsMatch && !Eval(a, hue, Frame()).IsMatch, "HSV colour range (with noise)");
        var wrap = new Condition { Kind = ConditionKind.ColorRange, HueMin = 340, HueMax = 20, SatMin = 0.5, ValMin = 0.3, Threshold = 0.9 };
        Check(Eval(a, wrap, RgbaImage.Solid(8, 8, 220, 20, 30)).IsMatch, "hue range wrapping around red");

        var change = new Condition { Kind = ConditionKind.RegionChange, Level = 0.1 };
        Eval(a, change, Frame());
        Check(!Eval(a, change, Frame(noise: 3)).IsMatch && Eval(a, change, Frame(logo: true, marker: true, brightness: 0.3)).IsMatch, "scene change ignores noise, detects a cut");

        var fade = new Condition { Kind = ConditionKind.Fade, Fade = FadeDirection.Out, Level = 0.2, Frames = 5 };
        bool faded = false;
        for (int i = 0; i < 6; i++) faded = Eval(a, fade, Frame(brightness: 1 - i * 0.18), i * 33).IsMatch;
        Check(faded, "fade-out detected over several frames");
        var steady = new Condition { Kind = ConditionKind.Fade, Fade = FadeDirection.Out, Level = 0.2, Frames = 5 };
        bool steadyHit = false;
        for (int i = 0; i < 6; i++) steadyHit |= Eval(a, steady, Frame(noise: 5, seed: i), i * 33).IsMatch;
        Check(!steadyHit, "steady picture is not a fade");
        var fadeIn = new Condition { Kind = ConditionKind.Fade, Fade = FadeDirection.In, Level = 0.2, Frames = 4 };
        bool inHit = false;
        for (int i = 0; i < 5; i++) inHit = Eval(a, fadeIn, Frame(brightness: 0.1 + i * 0.2), i * 33).IsMatch;
        Check(inHit, "fade-in detected");

        // Sequence: logo then marker within 500 ms.
        var seq = new Condition { Kind = ConditionKind.Sequence, Children = [Logo(), Marker()], WithinMs = 500 };
        Check(!Eval(a, seq, Frame(marker: true), 0).IsMatch, "sequence: second step alone does nothing");
        Eval(a, seq, Frame(logo: true), 100);
        Check(Eval(a, seq, Frame(marker: true), 300).IsMatch, "sequence: first then second within the window");
        Eval(a, seq, Frame(logo: true), 1000);
        Check(!Eval(a, seq, Frame(marker: true), 2000).IsMatch, "sequence: window expired");
        var logic = new Condition { Kind = ConditionKind.All, Children = [Logo(), new Condition { Kind = ConditionKind.Not, Children = [Marker()] }] };
        Check(Eval(a, logic, Frame(logo: true)).IsMatch && !Eval(a, logic, Frame(logo: true, marker: true)).IsMatch, "AND / NOT");
        var any = new Condition { Kind = ConditionKind.Any, Children = [Logo(), Marker()] };
        Check(Eval(a, any, Frame(marker: true)).IsMatch && !Eval(a, any, Frame()).IsMatch, "OR");

        var text = new Condition { Kind = ConditionKind.Text, Text = "stage clear" };
        Check(FrameAnalyzer.TextMatches("  STAGE\n CLEAR! ", text), "text contains (case-insensitive, whitespace normalised)");
        text.TextMatch = TextMatch.Equals; text.CaseSensitive = true;
        Check(!FrameAnalyzer.TextMatches("Stage clear", text), "text equals, case-sensitive");
        text.TextMatch = TextMatch.Regex; text.Text = @"^LAP \d/3$"; text.CaseSensitive = false;
        Check(FrameAnalyzer.TextMatches("lap 2/3", text) && !FrameAnalyzer.TextMatches("lap x/3", text), "text pattern");
        var noOcr = new FrameAnalyzer(_ => null, ocr: null);
        Check(Eval(noOcr, new Condition { Kind = ConditionKind.Text, Text = "x" }, Frame()) is { IsMatch: false, Detail: var nd } && nd.Contains("unavailable"), "text check without OCR never matches");

        // Performance: a 1280×720 frame through several checks stays cheap.
        var perf = new FrameAnalyzer(id => assets.GetValueOrDefault(id));
        var hd = Frame(logo: true, marker: true, w: 1280, h: 720);
        var sw = Stopwatch.StartNew();
        for (int i = 0; i < 20; i++) { perf.BeginFrame(hd, TimeSpan.FromMilliseconds(i * 33)); perf.Evaluate(Logo()); perf.Evaluate(Marker()); perf.Evaluate(Black()); perf.Evaluate(green); }
        double perFrame = sw.Elapsed.TotalMilliseconds / 20;
        Check(perFrame < 40, $"four checks on a 720p frame take {perFrame:0.0} ms (< 40 ms)");
    }

    private static VisualRule R(string id, VisualAction action, Condition c, TriggerEdge edge = TriggerEdge.Becomes, int frames = 2, int cooldown = 0) =>
        new() { Id = id, Name = id, Action = action, Condition = c, Edge = edge, ConsecutiveFrames = frames, CooldownMs = cooldown };

    private static List<TriggerRecord> Run(VisualRuleEngine engine, IActionSink sink, IEnumerable<RgbaImage> frames, double stepMs = 33, double startMs = 0, List<FrameReport>? reports = null)
    {
        var list = new List<TriggerRecord>();
        double t = startMs;
        foreach (var f in frames)
        {
            var r = engine.Process(f, TimeSpan.FromMilliseconds(t), sink);
            reports?.Add(r);
            if (r.Trigger is { } tr) list.Add(tr);
            t += stepMs;
        }
        return list;
    }

    private static IEnumerable<RgbaImage> Repeat(RgbaImage f, int n) => Enumerable.Repeat(f, n);

    private static VisualRuleEngine Engine(VisualProfile p, Dictionary<string, RgbaImage> assets, bool dry = true) =>
        new(p, new FrameAnalyzer(id => assets.GetValueOrDefault(id)), dry);

    private static void Rules()
    {
        var plain = Frame();
        var logo = Frame(logo: true);
        var marker = Frame(marker: true);

        // Continuously visible start image: exactly one start; manual-style flicker of one frame is ignored.
        var (p, assets) = Profile(R("rule-start", VisualAction.Start, Logo()));
        var sim = new SimulatedTimer(3);
        var e = Engine(p, assets);
        var t = Run(e, sim, [plain, logo, plain, .. Repeat(logo, 20)]);
        Check(t.Count == 1 && t[0].Action == VisualAction.Start && sim.Phase == RunPhase.Running, $"a continuously visible image fires once; one-frame flicker ignored ({t.Count})");

        // Split on marker appearance, re-armed only after it disappears.
        (p, assets) = Profile(R("rule-split", VisualAction.Split, Marker()));
        sim = new SimulatedTimer(5); sim.Execute(VisualAction.Start);
        e = Engine(p, assets);
        t = Run(e, sim, [.. Repeat(marker, 5), .. Repeat(plain, 1), marker, .. Repeat(plain, 3), .. Repeat(marker, 4)]);
        Check(t.Count == 2 && sim.SplitIndex == 2, $"appearance → split; one absent frame does not count twice ({t.Count}, split {sim.SplitIndex})");

        // Disappearance edge (end of a loading screen).
        (p, assets) = Profile(R("rule-end", VisualAction.Split, Black(), TriggerEdge.Ends));
        sim = new SimulatedTimer(5); sim.Execute(VisualAction.Start);
        e = Engine(p, assets);
        var black = RgbaImage.Solid(320, 180, 0, 0, 0);
        t = Run(e, sim, [.. Repeat(plain, 3), .. Repeat(black, 5), plain]);
        Check(t.Count == 0, "disappearance needs the confirmation frames");
        t = Run(e, sim, [plain], startMs: 400);
        Check(t.Count == 1, "disappearance edge fires after it was seen and is gone");

        // Load removal pair: game-time pause/resume, distinct from whole-timer pause.
        (p, assets) = Profile(R("rule-load-on", VisualAction.PauseGameTime, Black(), frames: 1), R("rule-load-off", VisualAction.ResumeGameTime, Black(), TriggerEdge.Ends, frames: 1));
        sim = new SimulatedTimer(3); sim.Execute(VisualAction.Start);
        e = Engine(p, assets);
        t = Run(e, sim, [plain, .. Repeat(black, 10), .. Repeat(plain, 3)]);
        Check(t.Select(x => x.Action).SequenceEqual([VisualAction.PauseGameTime, VisualAction.ResumeGameTime]) && sim.Phase == RunPhase.Running && !sim.GameTimePaused,
            "load removal pauses and resumes game time only");

        // Regression (OverflowException): a rule with a cooldown that has never acted must not compare against a sentinel time.
        (p, assets) = Profile(R("rule-cool", VisualAction.Split, Marker(), frames: 1, cooldown: 1000));
        sim = new SimulatedTimer(3); sim.Execute(VisualAction.Start);
        t = Run(Engine(p, assets), sim, [plain, marker], startMs: -5000);
        Check(t.Count == 1, "first action of a rule with a cooldown (also at negative/early timestamps) works");

        // Cooldown on a 'while' trigger.
        (p, assets) = Profile(R("rule-while", VisualAction.None, Marker(), TriggerEdge.While, frames: 1, cooldown: 500));
        e = Engine(p, assets);
        t = Run(e, new SimulatedTimer(3), Repeat(marker, 46)); // 0–1.5 s at 33 ms: acts at 0, 528 and 1056 ms
        Check(t.Count == 3 && t[1].At >= TimeSpan.FromMilliseconds(500), $"'while' trigger respects the cooldown ({t.Count} in 1.5 s at 500 ms)");

        // One action per frame + duplicate guard.
        (p, assets) = Profile(R("rule-a", VisualAction.Split, Marker(), frames: 1), R("rule-b", VisualAction.Split, Marker(), frames: 1));
        sim = new SimulatedTimer(5); sim.Execute(VisualAction.Start);
        e = Engine(p, assets);
        var reports = new List<FrameReport>();
        t = Run(e, sim, [plain, marker, marker], reports: reports);
        Check(t.Count == 1 && t[0].RuleId == "rule-a" && sim.SplitIndex == 1 && reports[1].Blocked.Any(b => b.Contains("another rule")),
            "ordered rules: only the first acts in a frame");
        (p, assets) = Profile(R("rule-a", VisualAction.Split, Marker(), frames: 1), R("rule-b", VisualAction.Split, Logo(), frames: 1));
        sim = new SimulatedTimer(5); sim.Execute(VisualAction.Start);
        e = Engine(p, assets);
        reports.Clear();
        t = Run(e, sim, [plain, marker, logo], stepMs: 50, reports: reports);
        Check(t.Count == 1 && reports[2].Blocked.Any(b => b.Contains("duplicate")), "the same action twice within 300 ms is a duplicate");

        // Phase restrictions.
        (p, assets) = Profile(R("rule-split", VisualAction.Split, Marker(), frames: 1));
        sim = new SimulatedTimer(3);
        e = Engine(p, assets);
        reports.Clear();
        t = Run(e, sim, [plain, marker], reports: reports);
        Check(t.Count == 0 && reports[1].Blocked.Any(b => b.Contains("NotRunning")), "split is not sent before the run starts");
        (p, assets) = Profile(R("rule-start", VisualAction.Start, Logo(), frames: 1));
        sim = new SimulatedTimer(3); sim.Execute(VisualAction.Start); sim.Execute(VisualAction.Split);
        e = Engine(p, assets);
        t = Run(e, sim, [plain, logo]);
        Check(t.Count == 0 && sim.SplitIndex == 1, "start is ignored during a run (no restart)");

        // Split restrictions and required previous rule.
        var only2 = R("rule-only2", VisualAction.Split, Marker(), frames: 1);
        only2.Segments = [1];
        (p, assets) = Profile(only2);
        sim = new SimulatedTimer(4); sim.Execute(VisualAction.Start);
        e = Engine(p, assets);
        t = Run(e, sim, [plain, marker, plain]);
        Check(t.Count == 0, "segment-restricted rule does not act in split 1");
        sim.Execute(VisualAction.Split);
        t = Run(e, sim, [marker], startMs: 1000);
        Check(t.Count == 1 && sim.SplitIndex == 2, "segment-restricted rule acts in split 2");
        var first = R("rule-first", VisualAction.None, Logo(), frames: 1);
        var second = R("rule-second", VisualAction.Split, Marker(), frames: 1);
        second.After = ["rule-first"];
        (p, assets) = Profile(first, second);
        sim = new SimulatedTimer(4); sim.Execute(VisualAction.Start);
        e = Engine(p, assets);
        t = Run(e, sim, [plain, marker, plain, logo, plain, marker], stepMs: 400);
        Check(t.Count(x => x.Action == VisualAction.Split) == 1 && t.Last().RuleId == "rule-second", "required previous match: B only after A in this split");

        // One-time trigger until reset.
        var once = R("rule-once", VisualAction.Split, Marker(), frames: 1);
        once.Repeatable = false;
        (p, assets) = Profile(once);
        sim = new SimulatedTimer(6); sim.Execute(VisualAction.Start);
        e = Engine(p, assets);
        t = Run(e, sim, [marker, plain, marker, plain, marker], stepMs: 400);
        Check(t.Count == 1, "one-time trigger fires once per run");
        sim.Execute(VisualAction.Reset); sim.Execute(VisualAction.Start);
        t = Run(e, sim, [plain, marker], startMs: 5000);
        Check(t.Count == 1, "one-time trigger re-arms after a reset");

        // Delay: acts later, even if the image is gone by then; invalidation cancels it.
        var delayed = R("rule-delay", VisualAction.Split, Marker(), frames: 1);
        delayed.DelayMs = 200;
        (p, assets) = Profile(delayed);
        sim = new SimulatedTimer(4); sim.Execute(VisualAction.Start);
        e = Engine(p, assets);
        t = Run(e, sim, [marker, plain, plain, plain, plain, plain, plain, plain]);
        Check(t.Count == 1 && t[0].At >= TimeSpan.FromMilliseconds(200), "delayed action executes after the delay");
        e = Engine(p, assets);
        Run(e, sim, [marker, plain], startMs: 0);
        e.Invalidate();
        t = Run(e, sim, Repeat(plain, 10), startMs: 100);
        Check(t.Count == 0, "a source interruption cancels a delayed action");

        // Invalidation clears partial confirmation.
        (p, assets) = Profile(R("rule-split", VisualAction.Split, Marker(), frames: 3));
        sim = new SimulatedTimer(4); sim.Execute(VisualAction.Start);
        e = Engine(p, assets);
        Run(e, sim, [marker, marker]);
        e.Invalidate();
        t = Run(e, sim, [marker], startMs: 100);
        Check(t.Count == 0, "frames before an interruption never complete a confirmation");
        t = Run(e, sim, [marker, marker], startMs: 200);
        Check(t.Count == 1, "confirmation restarts after the interruption");

        // Disabled rules and local overrides.
        (p, assets) = Profile(R("rule-split", VisualAction.Split, Marker(), frames: 1));
        p.Local.RuleOverrides["rule-split"] = false;
        sim = new SimulatedTimer(3); sim.Execute(VisualAction.Start);
        t = Run(Engine(p, assets), sim, [plain, marker]);
        Check(t.Count == 0, "a rule disabled on this computer never acts");
    }

    private static void Integration()
    {
        // Dry run never touches the real timer; live mode goes through the engine's command pipeline.
        var run = Run_();
        var engine = new TimerEngine(run) { ActiveAutoSplitter = CommandSource.Visual };
        var (p, assets) = Profile(R("rule-start", VisualAction.Start, Logo(), frames: 1), R("rule-split", VisualAction.Split, Marker(), frames: 1), R("rule-finish", VisualAction.Finish, Black(), frames: 1));
        var frames = new[] { Frame(), Frame(logo: true), Frame(), Frame(marker: true), Frame(), RgbaImage.Solid(320, 180, 0, 0, 0) };
        var dry = Engine(p, assets, dry: true);
        var t = Run(dry, new SimulatedTimer(run.Segments.Count), frames, stepMs: 400);
        Check(t.Count == 3 && t.All(x => x.DryRun) && engine.Phase == RunPhase.NotRunning && engine.StateVersion == 0, "dry run reports actions and leaves the real timer untouched");

        var live = Engine(p, assets, dry: false);
        var sink = new TimerEngineSink(engine);
        t = Run(live, sink, frames, stepMs: 400);
        Check(engine.Phase == RunPhase.Running && engine.CurrentSplitIndex == 1 && t.Count(x => x.Applied) == 2, $"live: start and split applied as Visual commands ({engine.Phase}, {engine.CurrentSplitIndex})");
        Check(t.Last() is { Action: VisualAction.Finish, Applied: false } last && last.Outcome.Contains("last split"), "finish is refused unless on the last split");
        Check(engine.RecentEvents.All(ev => ev.Source == CommandSource.Visual), "events come from the Visual source");

        engine.ActiveAutoSplitter = CommandSource.Asl; // another engine is active
        var before = engine.StateVersion;
        var (applied, outcome) = sink.Execute(VisualAction.Split);
        Check(!applied && engine.StateVersion == before, $"visual commands are refused when Visual is not the active autosplitter ({outcome})");
        engine.ActiveAutoSplitter = CommandSource.Visual;
        Check(engine.Execute(TimerCommand.Split, CommandSource.Manual).WasApplied, "manual controls still work");

        // Game-time pause initialises game time and keeps real time running.
        var e2 = new TimerEngine(Run_()) { ActiveAutoSplitter = CommandSource.Visual };
        var s2 = new TimerEngineSink(e2);
        s2.Execute(VisualAction.Start);
        Check(s2.Execute(VisualAction.PauseGameTime).Applied && e2.IsGameTimePaused && e2.Phase == RunPhase.Running, "game-time pause is load removal (timer keeps running)");
        Check(s2.Execute(VisualAction.ResumeGameTime).Applied && !e2.IsGameTimePaused, "game-time resume");
        Check(s2.Execute(VisualAction.Pause).Applied && e2.Phase == RunPhase.Paused && s2.Execute(VisualAction.Resume).Applied, "whole-timer pause/resume");
        Thread.Sleep(20);
        Check(s2.Execute(VisualAction.Split).Applied && s2.Execute(VisualAction.Undo).Applied && e2.CurrentSplitIndex == 0, "undo");
        Check(s2.Execute(VisualAction.Skip).Applied && e2.CurrentSplitIndex == 1, "skip");
        Check(s2.Execute(VisualAction.Reset).Applied && e2.Phase == RunPhase.NotRunning, "reset");
    }

    private static Run Run_() => LinuxSplit.Timing.Run.Create("Fixture Game", "Any%", "One", "Two", "Three");

    private sealed class FakeSource(string name) : CaptureSourceBase
    {
        public override string Description => name;
        public void Push(RgbaImage f) => Publish(f);
        public void Set(CaptureState s, string? error = null) => SetState(s, error);
        public override void Start() { }
        public override void Stop() { if (State == CaptureState.Running) SetState(CaptureState.Stopped); }
    }

    private static bool WaitUntil(Func<bool> condition, int ms = 5000)
    {
        var sw = Stopwatch.StartNew();
        while (!condition() && sw.ElapsedMilliseconds < ms) Thread.Sleep(10);
        return condition();
    }

    private static void Sessions(string root)
    {
        var (p, assets) = Profile(R("rule-start", VisualAction.Start, Logo(), frames: 2), R("rule-split", VisualAction.Split, Marker(), frames: 2));
        p.Settings.DetectionFps = 60;
        // Recorded image sequence through a dry-run session.
        var frames = new List<RgbaImage> { Frame(), Frame(logo: true), Frame(logo: true), Frame(logo: true), Frame(), Frame(), Frame(marker: true), Frame(marker: true), Frame(marker: true), Frame() };
        var seq = new ImageSequenceSource(frames, fps: 20);
        var session = new VisualSession(p, id => assets.GetValueOrDefault(id), seq, new SimulatedTimer(3), dryRun: true);
        session.Start();
        Check(WaitUntil(() => seq.State == CaptureState.Ended) && WaitUntil(() => session.Triggers.Count >= 2, 2000), $"image sequence → dry-run session finds start and split ({session.Triggers.Count}; {session.Status()})");
        Check(session.Triggers.Select(x => x.Action).SequenceEqual([VisualAction.Start, VisualAction.Split]), "triggers in order");
        session.Dispose();
        Check(!session.Running && session.LogLines.Any(l => l.Contains("released")), "session stops and reports released resources");

        // Regression: a stop that wins a race with the start leaves nothing running.
        var lateSource = new ImageSequenceSource([Frame()], fps: 30, loop: true);
        var late = new VisualSession(p, id => assets.GetValueOrDefault(id), lateSource, new SimulatedTimer(3), dryRun: true);
        late.Dispose();
        late.Start();
        Thread.Sleep(100);
        Check(!late.Running && lateSource.State != CaptureState.Running && lateSource.FrameCount == 0, "Start after Dispose starts no capture");

        // Denied, interrupted and stale sources can never trigger.
        var fake = new FakeSource("fake");
        var sim = new SimulatedTimer(3);
        session = new VisualSession(p, id => assets.GetValueOrDefault(id), fake, sim, dryRun: true) { StaleAfter = TimeSpan.FromMilliseconds(300) };
        session.Start();
        fake.Set(CaptureState.Denied, "permission refused");
        for (int i = 0; i < 5; i++) { fake.Push(Frame(logo: true)); Thread.Sleep(30); }
        Check(session.ProcessedFrames == 0 && session.Triggers.Count == 0 && session.Status().Contains("refused"), "a denied source is never analysed");
        fake.Set(CaptureState.Running);
        fake.Push(Frame(logo: true));
        Check(WaitUntil(() => session.ProcessedFrames >= 1), "frames are analysed once running");
        fake.Set(CaptureState.Interrupted, "window closed");
        fake.Set(CaptureState.Running);
        fake.Push(Frame(logo: true));
        Check(WaitUntil(() => session.ProcessedFrames >= 2) && session.Triggers.Count == 0, "an interruption between two matching frames prevents the trigger");
        Thread.Sleep(450); // the last frame is now stale
        Check(WaitUntil(() => session.Status().Contains("stale")) && session.Triggers.Count == 0, $"stale capture is not analysed ({session.Status()})");
        fake.Push(Frame(logo: true));
        Check(WaitUntil(() => session.ProcessedFrames >= 3) && session.Triggers.Count == 0, "after a stale period confirmation starts over");
        fake.Push(Frame(logo: true));
        Check(WaitUntil(() => session.Triggers.Count == 1), "fresh frames confirm again");
        session.Dispose();

        // A frame captured before an interruption but not yet analysed (the recognition thread was late, here held by a
        // pause) never counts together with a frame from after it.
        var late2 = new FakeSource("late");
        session = new VisualSession(p, id => assets.GetValueOrDefault(id), late2, new SimulatedTimer(3), dryRun: true) { StaleAfter = TimeSpan.FromSeconds(30) };
        session.Start();
        late2.Set(CaptureState.Running);
        session.RecognitionPaused = true;
        late2.Push(Frame(logo: true));
        late2.Set(CaptureState.Interrupted, "window closed");
        late2.Set(CaptureState.Running);
        session.RecognitionPaused = false;
        Thread.Sleep(200);
        late2.Push(Frame(logo: true));
        Check(WaitUntil(() => session.ProcessedFrames >= 1) && !WaitUntil(() => session.Triggers.Count > 0, 400) && session.ProcessedFrames == 1,
            $"a frame from before an interruption is not analysed after it ({session.ProcessedFrames} analysed, {session.Triggers.Count} triggers)");
        session.Dispose();

        // Frame dropping: a fast source with slow recognition analyses only the latest frames.
        var fast = new FakeSource("fast");
        p.Settings.DetectionFps = 10;
        session = new VisualSession(p, id => assets.GetValueOrDefault(id), fast, new SimulatedTimer(3), dryRun: true);
        session.Start();
        var pushing = System.Diagnostics.Stopwatch.StartNew();
        fast.Set(CaptureState.Running);
        for (int i = 0; i < 60; i++) { fast.Push(Frame(noise: 2, seed: i)); Thread.Sleep(5); }
        Thread.Sleep(150);
        // At most DetectionFps analyses per second of real time (sleeps run long on a busy machine), plus one in progress.
        int allowed = (int)(pushing.Elapsed.TotalSeconds * p.Settings.DetectionFps) + 2;
        Check(session.ProcessedFrames > 0 && session.ProcessedFrames <= Math.Min(allowed, 40) && session.DroppedFrames > 0,
            $"outdated frames are dropped, not queued ({session.ProcessedFrames} analysed, {session.DroppedFrames} dropped, at most {allowed} in {pushing.Elapsed.TotalMilliseconds:0} ms)");
        session.Dispose();

        // External capture program (FFmpeg) playing a generated recording; the process ends with the session.
        if (ProcessCaptureSource.FindTool("ffmpeg") is not { } ffmpeg)
        {
            Console.WriteLine("SKIP: visual recording capture (FFmpeg not installed)");
            return;
        }
        string video = Path.Combine(root, "fixture.mkv");
        var gen = Process.Start(new ProcessStartInfo(ffmpeg)
        {
            ArgumentList = { "-hide_banner", "-loglevel", "error", "-f", "lavfi", "-i", "color=c=black:s=160x90:r=30:d=1", "-f", "lavfi", "-i", "color=c=white:s=160x90:r=30:d=1",
                "-filter_complex", "[0:v][1:v]concat=n=2:v=1[v]", "-map", "[v]", "-c:v", "ffv1", "-y", video },
            RedirectStandardError = true, UseShellExecute = false,
        })!;
        gen.WaitForExit(30000);
        if (!File.Exists(video)) { Check(false, "could not generate the recording fixture: " + gen.StandardError.ReadToEnd()); return; }
        var (vp, vassets) = Profile(R("rule-load", VisualAction.PauseGameTime, Black(), frames: 2), R("rule-loaded", VisualAction.ResumeGameTime, Black(), TriggerEdge.Ends, frames: 2));
        vp.Settings.DetectionFps = 30;
        var rec = ProcessCaptureSource.Recording(video, 160, 90, 30);
        var timer = new TimerEngine(Run_()) { ActiveAutoSplitter = CommandSource.Visual };
        timer.Execute(TimerCommand.Start);
        session = new VisualSession(vp, id => vassets.GetValueOrDefault(id), rec, new TimerEngineSink(timer), dryRun: false);
        session.Start();
        Check(WaitUntil(() => rec.State == CaptureState.Ended, 8000), $"the recording plays to the end ({rec.State}, {rec.Error})");
        Check(WaitUntil(() => session.Triggers.Count == 2, 2000) && !timer.IsGameTimePaused && timer.Phase == RunPhase.Running,
            $"recorded loading screen pauses and resumes game time on the real timer ({session.Triggers.Count}: {string.Join("; ", session.Triggers)})");
        session.Dispose();

        var live = ProcessCaptureSource.Recording(video, 160, 90, 30);
        live.Start();
        Check(WaitUntil(() => live.FrameCount > 0), "capture program delivers frames");
        int? pid = live.ProcessId;
        live.Stop();
        Check(pid is not null && WaitUntil(() => !Directory.Exists($"/proc/{pid}") || File.ReadAllText($"/proc/{pid}/stat").Contains(") Z ")), "stopping ends the capture program");
        var broken = new ProcessCaptureSource("broken", ffmpeg, ["-hide_banner", "-loglevel", "error", "-i", Path.Combine(root, "missing.mkv"), "-f", "rawvideo", "pipe:1"], 16, 16);
        broken.Start();
        Check(WaitUntil(() => broken.State == CaptureState.Interrupted) && broken.Error is { Length: > 0 }, $"a failing capture program is reported, not analysed ({broken.State}: {broken.Error})");
        broken.Dispose();
    }
}
