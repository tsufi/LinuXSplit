using System.Diagnostics;
using LinuxSplit.Visual;
using F = VisualRecognitionTests;

/// <summary>Phase 10: calibration, smoothing, histogram matching, false-positive benchmark, OCR preprocessing, devices, recovery, performance.</summary>
internal static class VisualAdvancedTests
{
    private static int _failures;

    private static void Check(bool ok, string what)
    {
        if (ok) return;
        _failures++;
        Console.Error.WriteLine("FAIL: visual-advanced: " + what);
    }

    private static readonly NormRect Logo = new(0.1, 0.1, 0.3, 0.2), Marker = new(0.8, 0.75, 0.15, 0.15);

    private static FrameAnalyzer Analyzer(Dictionary<string, RgbaImage> assets, Calibration? c = null) => new(id => assets.GetValueOrDefault(id), calibration: c);

    private static Match Eval(FrameAnalyzer a, Condition c, RgbaImage frame)
    {
        a.BeginFrame(frame, TimeSpan.Zero);
        return a.Evaluate(c);
    }

    internal static int SelfTest()
    {
        _failures = 0;
        var assets = new Dictionary<string, RgbaImage> { ["img-logo"] = F.Frame(logo: true).Crop(Logo), ["img-marker"] = F.Frame(marker: true).Crop(Marker) };
        var logo = new Condition { Kind = ConditionKind.Image, Assets = ["img-logo"], Region = Logo, Threshold = 0.9 };
        var marker = new Condition { Kind = ConditionKind.Image, Assets = ["img-marker"], Region = Marker, Threshold = 0.9 };
        Calibration(assets, logo);
        Methods(assets, logo);
        Benchmark(assets, logo, marker);
        Ocr();
        Devices();
        Recovery();
        Performance(assets);
        Console.WriteLine(_failures == 0
            ? "PASS: visual advanced (black-bar detection, level matching, smoothing, histogram method, false-positive benchmark, OCR preprocessing, device discovery/busy/modes, reconnection, performance stats and modes)."
            : $"FAIL: visual advanced: {_failures} check(s)");
        return _failures == 0 ? 0 : 1;
    }

    private static void Calibration(Dictionary<string, RgbaImage> assets, Condition logo)
    {
        var pillar = F.Pillarbox(F.Frame(logo: true), 640, 360);
        var found = Calibrator.DetectContent(pillar);
        Check(Math.Abs(found.X - 0.125) < 0.01 && Math.Abs(found.W - 0.75) < 0.01 && found.Y == 0 && found.H == 1, $"pillarbox detected ({found})");
        var letter = RgbaImage.Solid(320, 240, 2, 2, 2);
        var content = F.Frame(logo: true).Resize(320, 180);
        for (int y = 0; y < 180; y++) Buffer.BlockCopy(content.Pixels, y * 320 * 4, letter.Pixels, ((y + 30) * 320) * 4, 320 * 4);
        var lf = Calibrator.DetectContent(letter);
        Check(Math.Abs(lf.Y - 0.125) < 0.01 && Math.Abs(lf.H - 0.75) < 0.01 && lf.X == 0, $"letterbox with near-black bars detected ({lf})");
        Check(Calibrator.DetectContent(F.Frame()) == NormRect.Full && Calibrator.DetectContent(RgbaImage.Solid(64, 36, 0, 0, 0)) == NormRect.Full, "no bars / all-black: full frame");
        var a = Analyzer(assets, new Calibration { Content = found });
        Check(Eval(a, logo, pillar).IsMatch, "detected content area makes the pillarboxed logo match");

        // Level matching restores a darker capture (e.g. a capture card with a raised black level and lower gain).
        var dim = F.Frame(logo: true, brightness: 0.55);
        var plain = Analyzer(assets);
        Check(!Eval(plain, logo, dim).IsMatch, "dim capture fails without calibration");
        plain.BeginFrame(dim, TimeSpan.Zero);
        var (b, k) = Calibrator.SuggestLevels(plain.Region(Logo).Resize(assets["img-logo"].Width, assets["img-logo"].Height), assets["img-logo"]);
        var leveled = Analyzer(assets, new Calibration { Brightness = b, Contrast = k });
        var m = Eval(leveled, logo, dim);
        Check(m.IsMatch, $"suggested levels (brightness {b:0}, contrast {k:0.00}) restore the match ({m.Confidence:P1})");
        Check(!Eval(leveled, logo, F.Frame(brightness: 0.55)).IsMatch, "calibrated levels do not make the absent logo match");

        // Smoothing: heavy capture noise, and emulator scanlines.
        var noisy = F.Frame(logo: true, noise: 70, seed: 3);
        var rawNoisy = Eval(Analyzer(assets), logo, noisy).Confidence;
        var smooth = Analyzer(assets, new Calibration { Smoothing = 2 });
        var smoothNoisy = Eval(smooth, logo, noisy);
        Check(smoothNoisy.Confidence > rawNoisy && smoothNoisy.IsMatch, $"smoothing helps with heavy noise ({rawNoisy:P1} → {smoothNoisy.Confidence:P1})");
        var scan = F.Frame(logo: true, w: 640, h: 360);
        for (int y = 0; y < 360; y += 2) for (int x = 0; x < 640; x++) { int i = (y * 640 + x) * 4; scan.Pixels[i] /= 3; scan.Pixels[i + 1] /= 3; scan.Pixels[i + 2] /= 3; }
        var scanCal = Analyzer(assets, new Calibration { Smoothing = 1, Contrast = 1.5, Brightness = 128 * (1.5 - 1) }); // scanlines: mean ×2/3 → v' = 1.5·v
        Check(Eval(scanCal, logo, scan).IsMatch, "emulator scanlines: smoothing + levels match");
        Check(!Eval(smooth, logo, F.Frame(noise: 70, seed: 4)).IsMatch && !Eval(scanCal, logo, F.Frame(w: 640, h: 360)).IsMatch, "calibration does not create false positives");

        var preview = Calibrator.Preview(pillar, new Calibration { Content = found });
        Check(Math.Abs(preview.Width - 480) <= 2 && preview.Height == 360, $"calibrated preview shows the picture area ({preview.Width}×{preview.Height})");
        var local = new LocalSettings { Performance = PerformanceMode.Low };
        Check(local.Effective(new ProfileSettings { DetectionFps = 60, AnalysisWidth = 1280 }) == (15, 640) &&
              new LocalSettings().Effective(new ProfileSettings { DetectionFps = 20, AnalysisWidth = 800 }) == (20, 800), "local performance modes override the portable defaults");
    }

    private static void Methods(Dictionary<string, RgbaImage> assets, Condition logo)
    {
        var a = Analyzer(assets);
        var shifted = new Condition { Kind = ConditionKind.Image, Assets = ["img-logo"], Region = new NormRect(0.1075, 0.105, 0.3, 0.2), Threshold = 0.9 }; // shifted by 2.5% of the region on both axes (~5% foreign pixels)
        var hist = new Condition { Kind = ConditionKind.Image, Assets = ["img-logo"], Region = shifted.Region, Threshold = 0.9, Method = ImageMethod.Histogram };
        double px = Eval(a, shifted, F.Frame(logo: true)).Confidence, hs = Eval(a, hist, F.Frame(logo: true)).Confidence;
        Check(hs >= 0.9 && hs > px, $"histogram method tolerates a small misalignment (pixels {px:P1}, histogram {hs:P1})");
        foreach (var (name, frame) in new[] { ("gradient", F.Frame()), ("marker", F.Frame(marker: true)), ("flat average colour", RgbaImage.Solid(320, 180, 240, 130, 145)), ("black", RgbaImage.Solid(320, 180, 0, 0, 0)) })
            Check(!Eval(a, hist, frame).IsMatch, $"histogram method rejects {name}");
    }

    /// <summary>Recognition on a labelled synthetic set: every positive found, no false positives on negatives.</summary>
    private static void Benchmark(Dictionary<string, RgbaImage> assets, Condition logo, Condition marker)
    {
        var rnd = new Random(1234);
        var positives = new List<RgbaImage>();
        var negatives = new List<RgbaImage>();
        for (int i = 0; i < 40; i++)
        {
            int w = new[] { 320, 640, 1280, 960 }[i % 4], h = w * 9 / 16;
            var f = F.Frame(logo: true, marker: i % 2 == 0, noise: rnd.Next(0, 25), seed: i, w: w, h: h, brightness: 0.95 + rnd.NextDouble() * 0.1);
            positives.Add(i % 3 == 0 ? F.Compress(f) : f);
            negatives.Add(F.Frame(marker: i % 2 == 0, noise: rnd.Next(0, 25), seed: 100 + i, w: w, h: h, brightness: 0.4 + rnd.NextDouble()));
        }
        for (int i = 0; i < 40; i++)
        {
            var img = RgbaImage.Solid(320, 180, (byte)rnd.Next(256), (byte)rnd.Next(256), (byte)rnd.Next(256));
            for (int k = 0; k < img.Pixels.Length; k += 4) { img.Pixels[k] ^= (byte)rnd.Next(64); img.Pixels[k + 1] ^= (byte)rnd.Next(64); }
            negatives.Add(img);
        }
        var a = Analyzer(assets);
        int found = positives.Count(f => Eval(a, logo, f).IsMatch), falsePos = negatives.Count(f => Eval(a, logo, f).IsMatch);
        double worstPositive = positives.Min(f => Eval(a, logo, f).Confidence), bestNegative = negatives.Max(f => Eval(a, logo, f).Confidence);
        Console.WriteLine($"  benchmark (logo, threshold 90%): {found}/{positives.Count} found, {falsePos}/{negatives.Count} false positives; worst positive {worstPositive:P1}, best negative {bestNegative:P1}");
        Check(found == positives.Count && falsePos == 0 && worstPositive - bestNegative > 0.1,
            $"logo: all positives, no false positives, margin > 10 points ({found}/{positives.Count}, {falsePos} FP, margin {(worstPositive - bestNegative):P1})");
        int markerFp = negatives.Count(f => !ReferenceEquals(f, null) && Eval(a, marker, f).IsMatch && !HasMarker(f));
        Check(markerFp == 0, $"marker: no false positives on frames without the marker ({markerFp})");
    }

    private static bool HasMarker(RgbaImage f)
    {
        var px = Marker.ToPixels(f.Width, f.Height);
        int i = ((px.Y + px.H / 2) * f.Width + px.X + px.W / 2) * 4;
        return f.Pixels[i + 1] > 180 && f.Pixels[i] < 100;
    }

    private static void Ocr()
    {
        // Light text on a dark, noisy background becomes dark text on white.
        var img = RgbaImage.Solid(60, 20, 20, 30, 60);
        for (int y = 6; y < 14; y++) for (int x = 10; x < 50; x++) if ((x / 4) % 2 == 0) { int i = (y * 60 + x) * 4; img.Pixels[i] = img.Pixels[i + 1] = img.Pixels[i + 2] = 240; }
        var bin = TesseractOcr.Binarize(img);
        Check(bin.Pixels[(10 * 60 + 10) * 4] == 0 && bin.Pixels[0] == 255, "OCR preprocessing: light-on-dark text is inverted to dark-on-light");
        var dark = RgbaImage.Solid(60, 20, 250, 250, 250);
        for (int x = 10; x < 20; x++) { int i = (10 * 60 + x) * 4; dark.Pixels[i] = dark.Pixels[i + 1] = dark.Pixels[i + 2] = 10; }
        var bin2 = TesseractOcr.Binarize(dark);
        Check(bin2.Pixels[(10 * 60 + 12) * 4] == 0 && bin2.Pixels[0] == 255, "OCR preprocessing keeps dark-on-light text");
    }

    private static void Devices()
    {
        string sys = Path.Combine(Path.GetTempPath(), $"lxs-sys-{Environment.ProcessId}");
        try
        {
            foreach (var (node, name) in new[] { ("video0", "USB Video: HDMI Capture"), ("video2", "OBS Virtual Camera") })
            {
                Directory.CreateDirectory(Path.Combine(sys, node));
                File.WriteAllText(Path.Combine(sys, node, "name"), name + "\n");
            }
            var list = CaptureDevices.List(sys, "/nonexistent-dev", queryModes: false);
            Check(list.Count == 2 && list[0].Name == "USB Video: HDMI Capture" && list[0].Path == "/nonexistent-dev/video0", "devices are discovered from sysfs");
            var obs = new CaptureDevice("/dev/video2", "OBS Virtual Camera", "v4l2 loopback", "platform:v4l2loopback-000", true, true, [], []);
            Check(obs.IsObsVirtualCamera && obs.Describe().Contains("OBS Virtual Camera"), "OBS Virtual Camera is recognised as a shareable feed");

            // Busy detection: another process holding the "device" is named, and the explanation offers alternatives.
            string fake = Path.Combine(sys, "fake-video");
            File.WriteAllText(fake, "x");
            using var holder = Process.Start(new ProcessStartInfo("tail", ["-f", fake]) { RedirectStandardOutput = true, UseShellExecute = false })!;
            Thread.Sleep(300);
            var holders = CaptureDevices.Holders(fake);
            Check(holders.Any(h => h.Pid == holder.Id && h.Name == "tail"), $"the process holding a device is found ({string.Join(",", holders)})");
            string why = CaptureDevices.Explain("[video4linux2] ioctl(VIDIOC_STREAMON): Device or resource busy", fake);
            Check(why.Contains("tail") && why.Contains("Virtual Camera") && why.Contains("does not take"), "a busy device is explained with alternatives, never taken over");
            holder.Kill();
            Check(CaptureDevices.Explain("Cannot open video device /dev/video9: No such file or directory", "/dev/video9").Contains("not connected"), "an unplugged device is explained");
        }
        finally { Directory.Delete(sys, true); }

        if (ProcessCaptureSource.FindTool("ffmpeg") is not null)
        {
            var src = ProcessCaptureSource.V4l2("/dev/video0", 640, 360, 30, "1920x1080@60:MJPG");
            var args = string.Join(" ", src.Arguments);
            Check(args.Contains("-input_format mjpeg -video_size 1920x1080 -framerate 60 -i /dev/video0"), $"device input mode is passed to FFmpeg ({args})");
            var bad = string.Join(" ", ProcessCaptureSource.V4l2("/dev/video0", 640, 360, 30, "1x1;rm -rf ~").Arguments);
            Check(!bad.Contains("rm -rf") && !bad.Contains("-video_size"), "an invalid input mode is ignored");
        }
        // Real devices (if any) are only queried read-only; nothing is streamed.
        var real = CaptureDevices.List();
        Console.WriteLine($"  capture devices on this computer: {(real.Count == 0 ? "none" : string.Join("; ", real.Select(d => d.Describe() + $" [{d.Modes.Count} modes]")))}");
    }

    private sealed class Flaky(bool fail) : CaptureSourceBase
    {
        public override string Description => "flaky";
        public override void Start() { if (fail) SetState(CaptureState.Interrupted, "No such device"); else { SetState(CaptureState.Running); Publish(RgbaImage.Solid(8, 8, 1, 2, 3)); } }
        public override void Stop() { if (State == CaptureState.Running) SetState(CaptureState.Stopped); }
    }

    private static bool WaitUntil(Func<bool> c, int ms = 5000)
    {
        var sw = Stopwatch.StartNew();
        while (!c() && sw.ElapsedMilliseconds < ms) Thread.Sleep(10);
        return c();
    }

    private static void Recovery()
    {
        int created = 0;
        var states = new List<CaptureState>();
        var rec = new RecoveringCaptureSource(() => new Flaky(fail: ++created < 3), "device", TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(200))
        {
            ExplainError = e => CaptureDevices.Explain(e, "/dev/video0"),
        };
        rec.StateChanged += s => { lock (states) states.Add(s); };
        rec.Start();
        Check(WaitUntil(() => rec.State == CaptureState.Running && rec.Latest is not null), $"a disconnected device is retried until it works ({created} attempts, {rec.State})");
        lock (states) Check(states.Contains(CaptureState.Interrupted) && rec.Reconnects == 2, $"interruptions are reported while reconnecting ({rec.Reconnects})");
        rec.Stop();
        int after = created;
        Thread.Sleep(300);
        Check(rec.State == CaptureState.Stopped && created == after, "stopping ends the retries");

        var denied = new RecoveringCaptureSource(() => new DeniedSource(), "denied", TimeSpan.FromMilliseconds(20));
        denied.Start();
        Thread.Sleep(200);
        Check(denied.State == CaptureState.Denied && denied.Reconnects == 0, "a refused capture is not retried");
        denied.Stop();
    }

    private sealed class DeniedSource : CaptureSourceBase
    {
        public override string Description => "denied";
        public override void Start() => SetState(CaptureState.Denied, "refused");
        public override void Stop() { }
    }

    private static void Performance(Dictionary<string, RgbaImage> assets)
    {
        var p = new VisualProfile { Manifest = new ProfileManifest { Id = "va-perf00000001", Name = "perf" } };
        p.Rules.Rules.Add(new VisualRule { Id = "rule-logo", Name = "Logo", Action = VisualAction.None, Condition = new Condition { Kind = ConditionKind.Image, Assets = ["img-logo"], Region = Logo } });
        p.Settings.DetectionFps = 30;
        p.Settings.AnalysisWidth = 0;
        var frames = Enumerable.Range(0, 30).Select(i => F.Frame(logo: i % 2 == 0, w: 640, h: 360)).ToList();
        var src = new ImageSequenceSource(frames, fps: 30, loop: true);
        using var s = new VisualSession(p, id => assets.GetValueOrDefault(id), src, new SimulatedTimer(3), dryRun: true);
        s.Start();
        s.Stats();
        Thread.Sleep(1600);
        var st = s.Stats();
        Check(st.CaptureFps is > 20 and < 40 && st.AnalysisFps is > 10 and <= 35 && st.ProcessingAvgMs > 0 && st.ProcessingPeakMs >= st.ProcessingAvgMs &&
              st.CaptureToAnalysisMs >= 0 && st.SlowestRules.Count == 1 && st.CpuPercent >= 0, $"performance statistics ({st.ToString().Replace('\n', ' ')})");
        p.Local.Performance = PerformanceMode.Low;
        p.Settings.DetectionFps = 60;
        s.UpdateProfile(p);
        Thread.Sleep(1100);
        s.Stats();
        Thread.Sleep(1100);
        var low = s.Stats();
        Check(low.AnalysisFps <= 17, $"low performance mode caps the analysis rate ({low.AnalysisFps:0.0} fps)");
    }
}
