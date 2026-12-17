using Avalonia.Headless;
using Avalonia.Media.Imaging;
using LinuxSplit.Configuration;
using LinuxSplit.Visual;

namespace LinuxSplit.Desktop;

public static partial class DesktopSelfTest
{
    /// <summary>Phase 8 in the app: Profile Manager create/edit/search, image import (PNG kept, JPEG converted), pinning, isolation.</summary>
    private static void VisualProfiles(AppController app, string root, Action<bool, string> check, string[] args)
    {
        string dir = Path.Combine(root, "visual-ui");
        Directory.CreateDirectory(dir);
        check(app.VisualRoot.StartsWith(root, StringComparison.Ordinal), "visual autosplitters of the test live in the test folder");
        Dialogs.AutoAnswer = (_, _) => true;
        try
        {
            var w = new VisualProfilesWindow(app);
            w.Show();
            Pump(w.CreateAsync());
            var p = w.Current;
            check(p is not null && p.Manifest.Name == app.Settings.Run.Game + " (visual)" && p.Manifest.Game == app.Settings.Run.Game && p.Manifest.Category == app.Settings.Run.Category,
                $"New creates a profile for the current game and category ({p?.Manifest.Name}|{p?.Manifest.Game}|{p?.Manifest.Category})");
            if (p is null) return;

            // Bulk import: a PNG (kept byte-for-byte) and a JPEG (converted to PNG); the originals stay untouched.
            var img = RgbaImage.Solid(64, 36, 200, 40, 50);
            string png = Path.Combine(dir, "title.png"), jpg = Path.Combine(dir, "loading.jpg");
            File.WriteAllBytes(png, img.EncodePng());
            using (var bmp = VisualBitmaps.ToBitmap(img))
            using (var f = File.Create(jpg)) bmp.Save(f, new JpegBitmapEncoderOptions { Quality = 95 });
            var before = (File.ReadAllBytes(png), File.ReadAllBytes(jpg));
            Pump(w.ImportPathsAsync([png, jpg, Path.Combine(dir, "missing.png")]));
            var assets = w.Current!.Manifest.Assets;
            check(assets.Count == 2 && assets.All(a => a.File.EndsWith(".png")) &&
                  File.ReadAllBytes(app.VisualProfiles.AssetPath(w.Current, assets[0])).SequenceEqual(before.Item1) &&
                  RgbaImage.LooksLikePng(File.ReadAllBytes(app.VisualProfiles.AssetPath(w.Current, assets[1]))),
                $"bulk import copies PNG as-is and converts JPEG to PNG ({assets.Count})");
            check(File.ReadAllBytes(png).SequenceEqual(before.Item1) && File.ReadAllBytes(jpg).SequenceEqual(before.Item2), "imported originals are left untouched");
            check(w.AssetDetails.Text?.Contains("missing.png") == true, "a failed file in a bulk import is reported");
            check(w.AssetGrid.Children.Count == 2, "thumbnails are shown");
            w.AssetSearch.Text = "load";
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            check(w.AssetGrid.Children.Count == 1, $"image search filters ({w.AssetGrid.Children.Count}: {string.Join(",", w.Current.Manifest.Assets.Select(a => a.Name))})");
            w.AssetSearch.Text = "";

            w.NameBox.Text = "Renamed visual";
            w.SaveDetails();
            check(app.VisualProfiles.Load(p.Id).Manifest.Name == "Renamed visual", "metadata edits are saved");
            var copy = app.VisualProfiles.Duplicate(p.Id);
            w.RefreshList();
            check(w.ProfileList.Children.Count == 2, "profile list shows both");
            w.Search.Text = "(copy)";
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            check(w.ProfileList.Children.Count == 1, $"profile search filters ({w.ProfileList.Children.Count})");
            w.Search.Text = "";
            w.SetupFilter.SelectedIndex = 2; // Emulator
            check(w.ProfileList.Children.Count == 1 && w.ProfileList.Children[0] is Avalonia.Controls.TextBlock, "setup filter");
            w.SetupFilter.SelectedIndex = 0;

            app.Engine.Execute(LinuxSplit.Timing.TimerCommand.Reset);
            Pump(app.UseVisualProfileAsync(copy.Id));
            check(app.PinnedVisualProfile() == copy.Id && app.SelectVisualProfile()?.Id == copy.Id && app.ActiveEngine == AutosplitterEngine.Visual,
                $"Use for this game pins the profile and selects Visual mode ({app.PinnedVisualProfile()}/{copy.Id}, {app.ActiveEngine}, {app.Engine.Phase})");
            check(app.AutosplitterLog.All(l => !l.Contains("capture started")), "choosing a visual autosplitter does not start capture");
            var focused = TabCycle(w, 120);
            check(focused.Contains(w.Search) && focused.Contains(w.NameBox) && focused.Contains(w.OpenBuilder) && focused.Contains(w.AssetSearch),
                $"Profile Manager: Tab reaches search, details, builder button and image search ({focused.Count} stops)");
            check(FitsAtMinimum(w), "Profile Manager fits at its minimum size");
            if (args is ["--screenshot", var shot])
            {
                w.Show(p.Id);
                w.Width = 1240; w.Height = 820;
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                using var file = File.Create(Path.ChangeExtension(shot, null) + "-visual-profiles.png");
                w.CaptureRenderedFrame()?.Save(file, new PngBitmapEncoderOptions());
            }
            w.Close();
            // Leave the shared test app as it was for the following checks.
            Pump(app.SetModeAsync(null, ModeScope.Game));
        }
        finally { Dialogs.AutoAnswer = null; }
    }
}

public static partial class DesktopSelfTest
{
    /// <summary>Presses Tab repeatedly (headless keyboard input) and returns the controls that received focus.</summary>
    internal static HashSet<object> TabCycle(Avalonia.Controls.Window w, int presses = 250)
    {
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        for (int i = 0; i < presses; i++)
        {
            w.KeyPressQwerty(Avalonia.Input.PhysicalKey.Tab, Avalonia.Input.RawInputModifiers.None);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            if (w.FocusManager?.GetFocusedElement() is { } f) seen.Add(f);
        }
        return seen;
    }

    /// <summary>At its minimum size the window's content still fits (nothing is laid out wider/taller than the window).</summary>
    internal static bool FitsAtMinimum(Avalonia.Controls.Window w)
    {
        w.Width = w.MinWidth; w.Height = w.MinHeight;
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        w.UpdateLayout();
        return w.MinWidth >= 640 && w.MinHeight >= 480 && w.Content is Avalonia.Controls.Control c && c.Bounds.Width <= w.MinWidth + 1 && c.Bounds.Height <= w.MinHeight + 1;
    }

    /// <summary>OCR end to end on text rendered by the app (light text on a dark background, as in games).</summary>
    private static void Ocr(Action<bool, string> check)
    {
        var ocr = new TesseractOcr();
        if (!ocr.Available) { Console.WriteLine("SKIP: OCR end-to-end (Tesseract not installed)"); return; }
        var text = new Avalonia.Controls.Border
        {
            Width = 420, Height = 70, Background = Avalonia.Media.Brushes.MidnightBlue,
            Child = new Avalonia.Controls.TextBlock { Text = "STAGE CLEAR", FontSize = 40, FontWeight = Avalonia.Media.FontWeight.Bold, Foreground = Avalonia.Media.Brushes.White, Margin = new Avalonia.Thickness(16, 8) },
        };
        text.Measure(new Avalonia.Size(420, 70));
        text.Arrange(new Avalonia.Rect(0, 0, 420, 70));
        using var rtb = new RenderTargetBitmap(new Avalonia.PixelSize(420, 70));
        rtb.Render(text);
        using var ms = new MemoryStream();
        rtb.Save(ms, new PngBitmapEncoderOptions());
        var img = RgbaImage.DecodePng(ms.ToArray());
        string? read = ocr.Recognize(img);
        var cond = new Condition { Kind = ConditionKind.Text, Text = "stage clear" };
        check(read is not null && FrameAnalyzer.TextMatches(read, cond), $"local OCR reads rendered game text ('{read}')");
    }

    private sealed class RefusedSource : CaptureSourceBase
    {
        public override string Description => "refused test source";
        public override void Start() => SetState(CaptureState.Denied, "You cancelled the screen capture request.");
        public override void Stop() { }
    }

    private static RgbaImage BuilderFrame(bool logo)
    {
        var img = RgbaImage.Solid(320, 180, 30, 60, 110);
        for (int y = 18; y < 54; y++)
            for (int x = 32; x < 128; x++)
            {
                int i = (y * 320 + x) * 4;
                bool stripe = (x / 6 + y / 6) % 2 == 0;
                (img.Pixels[i], img.Pixels[i + 1], img.Pixels[i + 2]) = logo ? (stripe ? ((byte)230, (byte)40, (byte)60) : ((byte)250, (byte)220, (byte)230)) : ((byte)30, (byte)60, (byte)110);
            }
        return img;
    }

    private static bool PumpUntil(Func<bool> condition, int ms = 8000)
    {
        var until = DateTime.UtcNow.AddMilliseconds(ms);
        while (!condition() && DateTime.UtcNow < until) { Avalonia.Threading.Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
        return condition();
    }

    /// <summary>Phase 9 in the app: builder dry run, reference capture, consent and refusal, Visual mode lifecycle, exclusivity.</summary>
    private static void VisualBuilder(AppController app, string root, Action<bool, string> check, string[] args)
    {
        string frames = Path.Combine(root, "visual-frames");
        Directory.CreateDirectory(frames);
        for (int i = 0; i < 24; i++) BuilderFrame(logo: i % 12 >= 6).SavePng(Path.Combine(frames, $"f{i:00}.png"));
        app.Engine.Execute(LinuxSplit.Timing.TimerCommand.Reset);
        var p = app.VisualProfiles.Create("Builder test", app.Settings.Run.Game, app.Settings.Run.Category);
        var selection = new CaptureSelection { Kind = CaptureKind.ImageSequence, Target = frames, Width = 320, Height = 180, Fps = 30 };
        CaptureSourceDialog.AutoChoice = _ => selection;
        try
        {
            // Refusing consent: nothing starts, nothing is stored.
            Dialogs.AutoAnswer = (_, _) => false;
            var w = new VisualBuilderWindow(app, p);
            w.Show();
            Pump(w.ChooseSourceAsync());
            check(w.Session is null && app.VisualProfiles.Load(p.Id).Local.CaptureConsent is null, "refusing the capture consent starts nothing and stores no consent");

            Dialogs.AutoAnswer = (_, _) => true;
            Pump(w.ChooseSourceAsync());
            check(w.Session is { DryRun: true } && app.VisualProfiles.Load(p.Id).Local.CaptureConsent is not null, "allowing capture starts a dry-run preview");
            check(PumpUntil(() => w.Session?.LastFrame is not null && w.Session.LastFrame.Image.Pixels[(30 * 320 + 60) * 4] > 200), "preview shows captured frames");
            long version = app.Engine.StateVersion;

            // Beginner flow: select the logo, add a rule, save the selection as its reference image.
            w.Preview.SetSelection(new NormRect(0.1, 0.1, 0.3, 0.2));
            w.AddRule();
            w.SaveReferenceFromSelection();
            var rule = w.Profile.Rules.Rules.Single();
            var asset = w.Profile.Manifest.Assets.SingleOrDefault();
            check(rule.Action == VisualAction.Start && asset is { Source: "capture" } && rule.Condition.Assets.SequenceEqual([asset.Id]) &&
                  File.Exists(app.VisualProfiles.AssetPath(w.Profile, asset)), "a reference image captured from the preview goes into managed storage and the rule");
            check(PumpUntil(() => w.Session!.Triggers.Any(t => t.Action == VisualAction.Start)) && w.Simulation.Phase == LinuxSplit.Timing.RunPhase.Running,
                $"dry run: the rule triggers on the simulated timer ({w.Session!.Status()})");
            check(app.Engine.StateVersion == version && app.Engine.Phase == LinuxSplit.Timing.RunPhase.NotRunning, "dry run never touches the real timer");
            check(w.RuleResults.Text?.Contains(rule.Name) == true && w.Log.ItemCount > 0, "diagnostics show rule evaluation and the log");
            // Calibration workspace: local only, portable rules untouched, applied to the running dry run.
            string rulesBefore = File.ReadAllText(Path.Combine(w.Profile.Directory, "rules.json"));
            var cal = w.OpenCalibration();
            PumpUntil(() => false, 300);
            cal.DetectBars();
            cal.Apply(c => { c.Smoothing = 2; c.ThresholdOffset = -0.05; });
            cal.Performance.SelectedIndex = (int)PerformanceMode.Low;
            var saved = app.VisualProfiles.Load(p.Id);
            check(saved.Local.Calibration.Smoothing == 2 && saved.Local.Calibration.ThresholdOffset == -0.05 && saved.Local.Performance == PerformanceMode.Low &&
                  saved.Local.Calibration.Content == NormRect.Full && File.ReadAllText(Path.Combine(w.Profile.Directory, "rules.json")) == rulesBefore,
                "calibration and performance mode are saved locally; the portable rules are unchanged; no black bars on a full picture");
            check(PumpUntil(() => w.Session!.Engine.Analyzer.Calibration.Smoothing == 2) && PumpUntil(() => cal.Stats.Text?.Contains("processing") == true),
                "calibration applies to the running dry run; live performance statistics are shown");
            if (args is ["--screenshot", var calShot])
            {
                PumpUntil(() => false, 400);
                using var file = File.Create(Path.ChangeExtension(calShot, null) + "-calibration.png");
                cal.CaptureRenderedFrame()?.Save(file, new PngBitmapEncoderOptions());
            }
            cal.Apply(c => { c.Smoothing = 0; c.ThresholdOffset = 0; });
            cal.Performance.SelectedIndex = 0;
            cal.Close();
            var stops = TabCycle(w, 150);
            check(stops.Contains(w.SourceButton) && stops.Contains(w.StartButton) && stops.Contains(w.UseSelection) && stops.Contains(w.CaptureReference),
                $"Builder: Tab reaches the capture and region buttons ({stops.Count} stops)");
            check(FitsAtMinimum(w), "Builder fits at its minimum size");
            w.Width = 1400; w.Height = 900;
            w.Edit(() => rule.ConsecutiveFrames = 3);
            w.UndoRedo(true);
            check(w.Profile.Rules.Rules.Single().ConsecutiveFrames == 2, "builder undo");
            if (args is ["--screenshot", var shot])
            {
                PumpUntil(() => false, 400);
                using var file = File.Create(Path.ChangeExtension(shot, null) + "-visual-builder.png");
                w.CaptureRenderedFrame()?.Save(file, new PngBitmapEncoderOptions());
            }
            var preview = w.Session!;
            w.Close();
            check(PumpUntil(() => !preview.Running && preview.Source.State is CaptureState.Stopped or CaptureState.Ended), "closing the builder stops its capture");

            // Visual mode: live engine on the real timer through the authoritative command pipeline.
            Pump(app.UseVisualProfileAsync(p.Id));
            var live = app.LiveVisual;
            check(live is { DryRun: false } && app.ActiveEngine == AutosplitterEngine.Visual && app.Engine.ActiveAutoSplitter == LinuxSplit.Timing.CommandSource.Visual,
                $"Visual mode starts the live engine for the chosen profile ({app.ModeStatus().Replace('\n', '|')})");
            check(PumpUntil(() => app.Engine.Phase == LinuxSplit.Timing.RunPhase.Running) && app.Engine.RecentEvents.Any(e => e.Source == LinuxSplit.Timing.CommandSource.Visual),
                "the live visual autosplitter starts the real timer as a Visual command");
            check(app.ModeStatus().Contains("Visual — Builder test"), "Mode Manager shows the visual engine status");

            // Builder exclusivity: opening it pauses the live engine; closing resumes it.
            var w2 = new VisualBuilderWindow(app, p);
            w2.Show();
            check(app.LiveVisual is null && PumpUntil(() => !live!.Running), "opening the builder stops the live capture (one capture at a time)");
            w2.Close();
            check(PumpUntil(() => app.LiveVisual is not null), "closing the builder resumes Visual mode");

            // Switching away during a run waits; manual mode releases everything after the reset.
            var running = app.LiveVisual!;
            Pump(app.SetModeAsync(LinuxSplit.Configuration.AutosplitterMode.Manual, ModeScope.Game));
            check(app.LiveVisual == running && app.PendingModeDecision is not null, "no engine switch during the run");
            app.Engine.Execute(LinuxSplit.Timing.TimerCommand.Reset);
            // Regression: the looping start image used to restart the run before the pending switch applied.
            check(app.Engine.ActiveAutoSplitter is null || app.Engine.ActiveAutoSplitter != LinuxSplit.Timing.CommandSource.Visual,
                "from the reset on, the old engine's commands are refused until the switch applies");
            check(PumpUntil(() => app.LiveVisual is null) && PumpUntil(() => !running.Running && running.Source.State is CaptureState.Stopped or CaptureState.Ended),
                $"after the reset manual mode releases capture and recognition (live {app.LiveVisual is not null}, running {running.Running}, source {running.Source.State}, phase {app.Engine.Phase}, pending {app.PendingModeDecision?.Engine}, {app.ModeStatus().Replace('\n', '|')})");

            // Permission refused by the desktop: never triggers, reported.
            app.CaptureOverride = _ => new RefusedSource();
            Pump(app.SetModeAsync(LinuxSplit.Configuration.AutosplitterMode.Visual, ModeScope.Game));
            check(PumpUntil(() => app.LiveVisual?.Source.State == CaptureState.Denied) && app.ModeStatus().Contains("refused") && app.Engine.Phase == LinuxSplit.Timing.RunPhase.NotRunning,
                $"a refused capture is reported and never triggers ({app.ModeStatus().Replace('\n', '|')})");
            // Another engine takes over: no visual work remains.
            Pump(app.SetModeAsync(null, ModeScope.Game));
            check(app.LiveVisual is null, "leaving Visual mode releases the visual engine");
        }
        finally
        {
            Ocr(check);
            app.CaptureOverride = null;
            CaptureSourceDialog.AutoChoice = null;
            Dialogs.AutoAnswer = null;
            app.StopVisual("test end");
        }
    }
}
