using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using LinuxSplit.Visual;

namespace LinuxSplit.Desktop;

/// <summary>
/// Calibration workspace: adapts a visual autosplitter to this computer's capture (resolution, black bars, levels,
/// noise/compression/emulator filters, thresholds) without touching its portable rules. Everything here is stored
/// in the profile's local settings. Works on the builder's dry-run preview, so the real timer is never touched.
/// </summary>
public sealed class CalibrationWindow : Window
{
    private readonly VisualBuilderWindow _builder;
    private readonly AppController _app;
    private Calibration _cal;
    private bool _loading;
    private WriteableBitmap? _beforeBmp, _afterBmp;
    private long _shown;
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(150) };

    internal RegionCanvas Before { get; } = new() { MinHeight = 200 };
    internal RegionCanvas After { get; } = new() { MinHeight = 200, AllowSelection = false };
    internal Slider BrightnessSlider { get; } = new() { Minimum = -128, Maximum = 128 };
    internal Slider ContrastSlider { get; } = new() { Minimum = 0.25, Maximum = 4 };
    internal Slider SmoothingSlider { get; } = new() { Minimum = 0, Maximum = 3, IsSnapToTickEnabled = true, TickFrequency = 1 };
    internal Slider OffsetSlider { get; } = new() { Minimum = -0.2, Maximum = 0.1 };
    internal ComboBox Presets { get; } = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    internal ComboBox Performance { get; } = new() { HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = new[] { "Autosplitter default", "Low (15 fps, 640 px)", "Balanced (30 fps, 960 px)", "Responsive (60 fps, 1280 px)" } };
    internal TextBlock ContentText { get; } = new TextBlock().Classes("muted");
    internal TextBlock Info { get; } = new TextBlock { TextWrapping = TextWrapping.Wrap }.Classes("muted");
    internal TextBlock Confidence { get; } = new TextBlock().Classes("mono");
    internal TextBlock Stats { get; } = new TextBlock { TextWrapping = TextWrapping.Wrap }.Classes("mono");
    private readonly TextBlock _values = new TextBlock().Classes("muted");

    internal Calibration Current => _cal;

    public CalibrationWindow(VisualBuilderWindow builder, AppController app)
    {
        _builder = builder;
        _app = app;
        _cal = builder.Profile.Local.Calibration.Copy();
        Title = "Calibration";
        Width = 1300; Height = 820; MinWidth = 960; MinHeight = 600;
        Icon = Branding.WindowIcon();
        var local = builder.Profile.Local;

        var detect = Ui.Primary("Detect black bars");
        detect.Click += (_, _) => DetectBars();
        var fromSel = Ui.SecondaryButton("Use selection as content area");
        fromSel.Click += (_, _) => { if (Before.Selection is { } r) Apply(c => c.Content = r); };
        var full = Ui.SecondaryButton("Full frame");
        full.Click += (_, _) => Apply(c => c.Content = NormRect.Full);
        var match = Ui.SecondaryButton("Match levels to reference");
        ToolTip.SetTip(match, "Compares the selected rule's region in the live picture with its reference image and sets brightness and contrast so they match.");
        match.Click += (_, _) => MatchLevels();
        var reset = Ui.SecondaryButton("Reset all");
        reset.Click += (_, _) => Apply(c => { c.Content = NormRect.Full; c.Brightness = 0; c.Contrast = 1; c.Smoothing = 0; c.ThresholdOffset = 0; });
        BrightnessSlider.ValueChanged += (_, _) => { if (!_loading) Apply(c => c.Brightness = Math.Round(BrightnessSlider.Value)); };
        ContrastSlider.ValueChanged += (_, _) => { if (!_loading) Apply(c => c.Contrast = Math.Round(ContrastSlider.Value, 2)); };
        SmoothingSlider.ValueChanged += (_, _) => { if (!_loading) Apply(c => c.Smoothing = (int)SmoothingSlider.Value); };
        OffsetSlider.ValueChanged += (_, _) => { if (!_loading) Apply(c => c.ThresholdOffset = Math.Round(OffsetSlider.Value, 2)); };
        Performance.SelectedIndex = (int)local.Performance;
        Performance.SelectionChanged += (_, _) =>
        {
            if (_loading || Performance.SelectedIndex < 0) return;
            builder.Profile.Local.Performance = (PerformanceMode)Performance.SelectedIndex;
            Save();
        };
        var savePreset = Ui.SecondaryButton("Save as…");
        savePreset.Click += async (_, _) =>
        {
            if (await Prompt.Text(this, "Save calibration", "Name (e.g. Capture card, RetroArch CRT)", local.ActivePreset.Length > 0 ? local.ActivePreset : "My setup") is not { Length: > 0 } name) return;
            local.CalibrationPresets[name.Trim()] = _cal.Copy();
            local.ActivePreset = name.Trim();
            Save();
            LoadPresets();
        };
        var deletePreset = Ui.DangerButton("Delete");
        deletePreset.Click += (_, _) =>
        {
            if (local.ActivePreset.Length == 0) return;
            local.CalibrationPresets.Remove(local.ActivePreset);
            local.ActivePreset = "";
            Save();
            LoadPresets();
        };
        Presets.SelectionChanged += (_, _) =>
        {
            if (_loading || Presets.SelectedItem is not string name || !local.CalibrationPresets.TryGetValue(name, out var preset)) return;
            local.ActivePreset = name;
            Apply(c => { c.Content = preset.Content; c.Brightness = preset.Brightness; c.Contrast = preset.Contrast; c.Smoothing = preset.Smoothing; c.ThresholdOffset = preset.ThresholdOffset; });
        };

        var controls = new StackPanel
        {
            Spacing = 10,
            Children =
            {
                Ui.Field("Saved calibrations (this computer)", new DockPanel { Children = { Ui.Docked(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(6, 0, 0, 0), Children = { savePreset, deletePreset } }, Dock.Right), Presets } }),
                Ui.Section("Picture area"),
                new TextBlock { Text = "Where the game picture sits in the capture (black bars, cropped borders). Rules keep their positions relative to this area." }.Classes("muted"),
                new WrapPanel { ItemSpacing = 6, LineSpacing = 6, Children = { detect, fromSel, full } },
                ContentText,
                Ui.Section("Levels"),
                Ui.Field("Brightness", BrightnessSlider),
                Ui.Field("Contrast", ContrastSlider),
                match,
                Ui.Section("Noise, compression and emulator filters"),
                Ui.Field("Smoothing (0 = off, up to 3)", SmoothingSlider),
                new TextBlock { Text = "Evens out capture noise, compression blocks and scanlines." }.Classes("muted"),
                Ui.Section("Tolerance"),
                Ui.Field("Threshold offset (negative = more tolerant)", OffsetSlider),
                _values,
                Ui.Section("Performance on this computer"),
                Performance,
                reset,
                Info,
            },
        };
        var left = Ui.Panel(new ScrollViewer { Content = new StackPanel { Margin = new Thickness(0, 0, 14, 0), Children = { controls } } }, "Calibration");
        var previews = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto,*") };
        previews.Children.Add(Ui.Label("Before: the captured picture (drag to select the picture area)"));
        Grid.SetRow(Before, 1); previews.Children.Add(Before);
        var afterLabel = Ui.Label("After: what recognition sees");
        afterLabel.Margin = new Thickness(0, 10, 0, 0);
        Grid.SetRow(afterLabel, 2); previews.Children.Add(afterLabel);
        Grid.SetRow(After, 3); previews.Children.Add(After);
        var center = Ui.Panel(previews, "Before and after");
        var right = Ui.Panel(new StackPanel
        {
            Spacing = 10,
            Children =
            {
                Ui.Label("Live confidence (rule: confidence / required)"), Confidence,
                Ui.Label("Performance"), Stats,
                new TextBlock { Text = "Calibration is saved for this computer only and is never included when the autosplitter is shared." }.Classes("muted"),
            },
        }, "Live recognition");
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("340,6,*,6,380"), Margin = new Thickness(16) };
        grid.Children.Add(left);
        Grid.SetColumn(center, 2); grid.Children.Add(center);
        Grid.SetColumn(right, 4); grid.Children.Add(right);
        Content = new DockPanel { Children = { Ui.Docked(Ui.Header("Calibration", builder.Profile.Manifest.Name, Ui.Pill("DRY RUN", "pending")), Dock.Top), grid } };
        LoadPresets();
        LoadValues();
        _tick.Tick += (_, _) => Tick();
        _tick.Start();
        Closed += (_, _) => _tick.Stop();
    }

    private void LoadPresets()
    {
        _loading = true;
        var local = _builder.Profile.Local;
        Presets.ItemsSource = local.CalibrationPresets.Keys.Order().ToList();
        Presets.SelectedItem = local.ActivePreset.Length > 0 && local.CalibrationPresets.ContainsKey(local.ActivePreset) ? local.ActivePreset : null;
        _loading = false;
    }

    private void LoadValues()
    {
        _loading = true;
        BrightnessSlider.Value = _cal.Brightness;
        ContrastSlider.Value = _cal.Contrast;
        SmoothingSlider.Value = _cal.Smoothing;
        OffsetSlider.Value = _cal.ThresholdOffset;
        _loading = false;
        var c = _cal.Content;
        ContentText.Text = c == NormRect.Full ? "Full frame" : $"x {c.X:0.000}, y {c.Y:0.000}, {c.W:0.000} × {c.H:0.000}";
        _values.Text = $"brightness {_cal.Brightness:+0;-0;0}, contrast {_cal.Contrast:0.00}, smoothing {_cal.Smoothing}, threshold offset {_cal.ThresholdOffset:+0.00;-0.00;0.00}";
    }

    /// <summary>Changes the active calibration, saves it locally and applies it to the running dry run.</summary>
    internal void Apply(Action<Calibration> change)
    {
        change(_cal);
        _builder.Profile.Local.Calibration = _cal.Copy();
        Save();
        LoadValues();
        _shown = 0; // redraw the previews
    }

    private void Save()
    {
        _app.VisualProfiles.SaveLocal(_builder.Profile);
        _builder.Session?.UpdateProfile(_builder.Profile.DeepClone());
    }

    private RgbaImage? Frame()
    {
        if (_builder.Session?.LastFrame is not { } f) return null;
        var img = _builder.Session.CaptureArea != NormRect.Full ? f.Image.Crop(_builder.Session.CaptureArea) : f.Image;
        return img.Width > 960 ? img.Resize(960, Math.Max(1, img.Height * 960 / img.Width)) : img;
    }

    internal void DetectBars()
    {
        if (Frame() is not { } frame) { Info.Text = "Start the preview in the builder first."; return; }
        var r = Calibrator.DetectContent(frame);
        Apply(c => c.Content = r);
        Info.Text = r == NormRect.Full ? "No black bars found: the picture fills the capture." : $"Picture area found: {r.W * frame.Width:0}×{r.H * frame.Height:0} px of {frame.Width}×{frame.Height}.";
    }

    internal void MatchLevels()
    {
        var p = _builder.Profile;
        if (Frame() is not { } frame) { Info.Text = "Start the preview in the builder first."; return; }
        var cond = _builder.SelectedRule?.Condition.Walk().FirstOrDefault(c => c.Kind == ConditionKind.Image && c.Assets.Count > 0);
        if (cond is null) { Info.Text = "Select a rule with an image check in the builder first."; return; }
        RgbaImage reference;
        try { reference = _app.VisualProfiles.LoadAsset(p, cond.Assets[0]); }
        catch (Exception ex) when (ex is IOException or ImageFormatException or KeyNotFoundException) { Info.Text = ex.Message; return; }
        var levelsOff = _cal.Copy();
        levelsOff.Brightness = 0; levelsOff.Contrast = 1; levelsOff.Smoothing = 0;
        var a = new FrameAnalyzer(_ => null, calibration: levelsOff);
        a.BeginFrame(frame, TimeSpan.Zero);
        var region = a.Region(cond.Region).Resize(reference.Width, reference.Height);
        var (b, k) = Calibrator.SuggestLevels(region, reference);
        Apply(c => { c.Brightness = Math.Round(b); c.Contrast = Math.Round(k, 2); });
        Info.Text = $"Levels set from '{_builder.SelectedRule!.Name}': brightness {b:+0;-0}, contrast {k:0.00}. Check that the image is really visible in the picture now.";
    }

    private void Tick()
    {
        var session = _builder.Session;
        if (session is null) { Info.Text = "Start the preview in the builder to calibrate."; return; }
        var p = _builder.Profile;
        if (session.LastFrame is { } f && f.Sequence != _shown && Frame() is { } frame)
        {
            _shown = f.Sequence;
            _beforeBmp = VisualBitmaps.ToBitmap(frame, _beforeBmp);
            Before.SetImage(_beforeBmp, new PixelSize(frame.Width, frame.Height));
            Before.SetMarks(_cal.Content == NormRect.Full ? [] : [new RegionMark(_cal.Content, Ui.Accent, "picture area")]);
            var after = Calibrator.Preview(frame, _cal);
            _afterBmp = VisualBitmaps.ToBitmap(after, _afterBmp);
            After.SetImage(_afterBmp, new PixelSize(after.Width, after.Height));
            After.SetMarks(p.Rules.Rules.SelectMany(r => r.Condition.Walk().Where(c => c.IsLeaf).Select(c => new RegionMark(c.Region, r == _builder.SelectedRule ? Ui.Accent : Ui.Muted, r.Name))).ToList());
            if (Info.Text?.Length is null or 0)
            {
                double aspect = (double)frame.Width * _cal.Content.W / Math.Max(1, frame.Height * _cal.Content.H);
                double baseAspect = (double)p.Manifest.Capture.BaseWidth / Math.Max(1, p.Manifest.Capture.BaseHeight);
                Info.Text = $"Capture {frame.Width}×{frame.Height}; picture aspect {aspect:0.00} vs. {baseAspect:0.00} expected by the autosplitter ({p.Manifest.Capture.BaseWidth}×{p.Manifest.Capture.BaseHeight})." +
                            (Math.Abs(aspect - baseAspect) > 0.05 ? " The shapes differ: set the picture area so that it contains only the game picture." : "");
            }
        }
        if (session.LastReport is { } rep)
        {
            Confidence.Text = string.Join("\n", rep.Rules.Select(r =>
            {
                var rule = p.Rules.Rules.FirstOrDefault(x => x.Id == r.RuleId);
                double required = rule?.Condition is { IsLeaf: true } c ? Math.Clamp(c.Threshold + _cal.ThresholdOffset, 0, 1) : double.NaN;
                return $"{(r.Raw ? "●" : "○")} {(r.Name.Length > 20 ? r.Name[..19] + "…" : r.Name),-20} {r.Confidence,6:P1}" + (double.IsNaN(required) ? "" : $" / {required:P0}");
            }));
        }
        Stats.Text = session.Stats().ToString();
    }
}
