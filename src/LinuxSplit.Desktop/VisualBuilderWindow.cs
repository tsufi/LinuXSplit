using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using LinuxSplit.Timing;
using LinuxSplit.Visual;

namespace LinuxSplit.Desktop;

/// <summary>
/// Visual Autosplitter Builder: rules (left), capture preview with region drawing and reference capture (centre),
/// rule properties and condition editor (right), diagnostics (bottom). The builder always runs a dry run against a
/// simulated timer, so the real timer is never touched while building; while it is open the live Visual engine is
/// paused, so only one capture runs. Nothing is captured until the user chooses a source and allows it.
/// </summary>
public sealed class VisualBuilderWindow : Window
{
    private readonly AppController _app;
    private VisualProfileStore Store => _app.VisualProfiles;
    private VisualProfile _profile;
    private VisualProfile _before;
    private VisualSession? _session;
    private SimulatedTimer _sim;
    private VisualRule? _rule;
    private Condition? _node;
    private bool _loading;
    private WriteableBitmap? _bitmap;
    private long _shownFrame;
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(100) };

    internal StackPanel RuleList { get; } = new() { Spacing = 6 };
    internal RegionCanvas Preview { get; } = new();
    internal TextBlock SourceStatus { get; } = new TextBlock { TextWrapping = TextWrapping.Wrap }.Classes("muted");
    internal Button SourceButton { get; } = Ui.SecondaryButton("Choose capture source…");
    internal Button StartButton { get; } = Ui.Primary("Start preview");
    internal Button PauseButton { get; } = Ui.SecondaryButton("Pause");
    internal Button CaptureReference { get; } = Ui.SecondaryButton("Save selection as reference image");
    internal Button UseSelection { get; } = Ui.SecondaryButton("Use selection as region");
    internal Button CalibrateButton { get; } = Ui.SecondaryButton("Calibrate…");
    internal Button SaveFrameButton { get; } = Ui.SecondaryButton("Save frame");
    internal CalibrationWindow? Calibration { get; private set; }
    internal TextBlock RuleResults { get; } = new TextBlock { TextWrapping = TextWrapping.NoWrap }.Classes("mono");
    internal TextBlock Summary { get; } = new TextBlock { TextWrapping = TextWrapping.Wrap }.Classes("mono");
    internal ListBox Log { get; } = new() { MinHeight = 80 };
    internal TextBlock Issues { get; } = new() { Foreground = Ui.Warning, TextWrapping = TextWrapping.Wrap, FontSize = 12 };
    internal TextBlock SimStatus { get; } = new TextBlock().Classes("muted");
    private readonly StackPanel _props = new() { Spacing = 10 };
    private readonly StackPanel _nodeEditor = new() { Spacing = 8 };
    private ListBox _tree = new();
    private readonly Slider _zoom = new() { Minimum = 1, Maximum = 8, Value = 1, Width = 120 };

    internal VisualProfile Profile => _profile;
    internal VisualSession? Session => _session;
    internal SimulatedTimer Simulation => _sim;
    internal VisualRule? SelectedRule => _rule;

    public VisualBuilderWindow(AppController app, VisualProfile profile)
    {
        _app = app;
        _profile = Store.Load(profile.Id);
        _before = _profile.DeepClone();
        _sim = new SimulatedTimer(app.Engine.Run.Segments.Count);
        Title = "Visual Autosplitter Builder";
        Width = 1400;
        Height = 900;
        MinWidth = 1000;
        MinHeight = 640;
        Icon = Branding.WindowIcon();
        app.HoldVisualForBuilder();
        Closed += async (_, _) =>
        {
            _tick.Stop();
            StopPreview();
            await app.ReleaseVisualForBuilder();
        };

        // ---- Left: rules ----
        var add = Ui.SecondaryButton("Add rule");
        add.Click += (_, _) => AddRule();
        var dup = Ui.SecondaryButton("Duplicate");
        dup.Click += (_, _) => Edit(() =>
        {
            if (_rule is null) return;
            var copy = System.Text.Json.JsonSerializer.Deserialize<VisualRule>(System.Text.Json.JsonSerializer.Serialize(_rule, VisualFormat.Json), VisualFormat.Json)!;
            copy.Id = Storage.NewId("rule"); copy.Name = _rule.Name + " (copy)";
            _profile.Rules.Rules.Insert(_profile.Rules.Rules.IndexOf(_rule) + 1, copy);
            _rule = copy; _node = copy.Condition;
        });
        var remove = Ui.DangerButton("Delete");
        remove.Click += (_, _) => Edit(() =>
        {
            if (_rule is null) return;
            foreach (var r in _profile.Rules.Rules) r.After.Remove(_rule.Id);
            _profile.Rules.Rules.Remove(_rule);
            _rule = _profile.Rules.Rules.FirstOrDefault(); _node = _rule?.Condition;
        });
        var up = Ui.SecondaryButton("↑");
        up.Click += (_, _) => Move(-1);
        var down = Ui.SecondaryButton("↓");
        down.Click += (_, _) => Move(1);
        ToolTip.SetTip(up, "Move up (rules are checked from top to bottom; one action per frame)");
        ToolTip.SetTip(down, "Move down");
        Avalonia.Automation.AutomationProperties.SetName(up, "Move rule up");
        Avalonia.Automation.AutomationProperties.SetName(down, "Move rule down");
        var undo = Ui.SecondaryButton("Undo");
        undo.Click += (_, _) => UndoRedo(true);
        var redo = Ui.SecondaryButton("Redo");
        redo.Click += (_, _) => UndoRedo(false);
        var left = Ui.Panel(new DockPanel
        {
            Children =
            {
                Ui.Docked(new WrapPanel { ItemSpacing = 6, LineSpacing = 6, Margin = new Thickness(0, 10, 0, 0), Children = { add, dup, remove, up, down, undo, redo } }, Dock.Bottom),
                new ScrollViewer { Content = RuleList },
            },
        }, "Rules");

        // ---- Centre: preview ----
        SourceButton.Click += async (_, _) => await ChooseSourceAsync();
        StartButton.Click += async (_, _) => { if (_session is null) await StartPreviewAsync(); else StopPreview(); };
        PauseButton.Click += (_, _) =>
        {
            if (_session is null) return;
            _session.RecognitionPaused = !_session.RecognitionPaused;
            PauseButton.Content = _session.RecognitionPaused ? "Resume" : "Pause";
        };
        _zoom.ValueChanged += (_, _) => Preview.Zoom = _zoom.Value;
        UseSelection.Click += (_, _) => ApplySelectionAsRegion();
        CalibrateButton.Click += (_, _) => OpenCalibration();
        ToolTip.SetTip(SaveFrameButton, "Saves the current picture into the image library (for crops later, or to investigate a false trigger).");
        SaveFrameButton.Click += (_, _) => SaveFrame();
        CaptureReference.Click += (_, _) => SaveReferenceFromSelection();
        Preview.RegionDrawn += _ => UpdateButtons();
        var previewTools = new WrapPanel
        {
            ItemSpacing = 8, LineSpacing = 8, Margin = new Thickness(0, 0, 0, 10),
            Children = { SourceButton, StartButton, PauseButton, CalibrateButton, SaveFrameButton, new TextBlock { Text = "Zoom", VerticalAlignment = VerticalAlignment.Center }.Classes("label"), _zoom },
        };
        var center = Ui.Panel(new DockPanel
        {
            Children =
            {
                Ui.Docked(new StackPanel { Children = { previewTools, SourceStatus } }, Dock.Top),
                Ui.Docked(new StackPanel
                {
                    Spacing = 6, Margin = new Thickness(0, 10, 0, 0),
                    Children =
                    {
                        new WrapPanel { ItemSpacing = 8, LineSpacing = 8, Children = { UseSelection, CaptureReference } },
                        new TextBlock { Text = "Drag on the picture to select a region. Ctrl+wheel zooms, Shift+drag or the middle button pans." }.Classes("muted"),
                    },
                }, Dock.Bottom),
                Preview,
            },
        }, "Capture preview");

        // ---- Right: properties ----
        var right = Ui.Panel(new ScrollViewer { Content = new StackPanel { Margin = new Thickness(0, 0, 14, 0), Children = { _props } } }, "Rule properties");

        // ---- Bottom: diagnostics ----
        var resetSim = Ui.SecondaryButton("Reset simulated timer");
        resetSim.Click += (_, _) => { _sim = new SimulatedTimer(app.Engine.Run.Segments.Count); if (_session is not null) RestartSession(); UpdateSim(); };
        var simStart = Ui.SecondaryButton("Simulate start");
        simStart.Click += (_, _) => { _sim.Execute(VisualAction.Start); UpdateSim(); };
        var simSplit = Ui.SecondaryButton("Simulate split");
        simSplit.Click += (_, _) => { _sim.Execute(VisualAction.Split); UpdateSim(); };
        var copyLog = Ui.SecondaryButton("Copy log");
        copyLog.Click += async (_, _) => { if (Clipboard is { } c && _session is not null) await c.SetTextAsync(string.Join("\n", _session.LogLines)); };
        Log.Classes.Add("mono");
        Log.Styles.Add(new Avalonia.Styling.Style(x => Avalonia.Styling.Selectors.OfType<ListBoxItem>(x))
        {
            Setters = { new Avalonia.Styling.Setter(ListBoxItem.PaddingProperty, new Thickness(6, 1)), new Avalonia.Styling.Setter(ListBoxItem.MinHeightProperty, 0.0) },
        });
        var diag = new Grid { ColumnDefinitions = new ColumnDefinitions("2*,12,*,12,2*") };
        var c0 = new StackPanel { Spacing = 6, Children = { Ui.Label("Rule evaluation (this frame)"), new ScrollViewer { Content = RuleResults, MaxHeight = 150, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto } } };
        var c1 = new StackPanel { Spacing = 6, Children = { Ui.Label("Dry run"), SimStatus, Summary, new WrapPanel { ItemSpacing = 6, LineSpacing = 6, Children = { simStart, simSplit, resetSim } } } };
        var c2 = new DockPanel { Children = { Ui.Docked(new DockPanel { Children = { Ui.Docked(copyLog, Dock.Right), Ui.Label("Detection log") } }, Dock.Top), Ui.Docked(Issues, Dock.Bottom), Log } };
        Grid.SetColumn(c1, 2); Grid.SetColumn(c2, 4);
        diag.Children.Add(c0); diag.Children.Add(c1); diag.Children.Add(c2);
        var bottom = Ui.Panel(diag, "Diagnostics", deep: true);
        bottom.Height = 250;

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("280,6,*,6,360"), RowDefinitions = new RowDefinitions("*,6,Auto"), Margin = new Thickness(16) };
        grid.Children.Add(left);
        grid.Children.Add(new GridSplitter { Background = Brushes.Transparent, [Grid.ColumnProperty] = 1 });
        Grid.SetColumn(center, 2); grid.Children.Add(center);
        grid.Children.Add(new GridSplitter { Background = Brushes.Transparent, [Grid.ColumnProperty] = 3 });
        Grid.SetColumn(right, 4); grid.Children.Add(right);
        Grid.SetRow(bottom, 2); Grid.SetColumnSpan(bottom, 5); grid.Children.Add(bottom);
        var dryBadge = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center, Children = { Ui.Pill("DRY RUN", "pending") } };
        ToolTip.SetTip(dryBadge, "The builder never changes the real timer. Use Visual mode in Autosplitter Mode to split for real.");
        Content = new DockPanel { Children = { Ui.Docked(Ui.Header("Visual Autosplitter Builder", _profile.Manifest.Name, dryBadge), Dock.Top), grid } };
        KeyDown += (_, e) =>
        {
            if ((e.KeyModifiers & KeyModifiers.Control) == 0) return;
            if (e.Key == Key.Z) { UndoRedo(true); e.Handled = true; }
            else if (e.Key == Key.Y) { UndoRedo(false); e.Handled = true; }
        };
        _tick.Tick += (_, _) => Tick();
        _tick.Start();
        _rule = _profile.Rules.Rules.FirstOrDefault();
        _node = _rule?.Condition;
        RefreshAll();
    }

    // ---------------- Editing ----------------

    internal void AddRule() => Edit(() => { var r = NewRule(); _profile.Rules.Rules.Add(r); _rule = r; _node = r.Condition; });

    private VisualRule NewRule()
    {
        int n = _profile.Rules.Rules.Count + 1;
        return new VisualRule
        {
            Id = Storage.NewId("rule"), Name = n == 1 ? "Start" : $"Split {n - 1}", Action = n == 1 ? VisualAction.Start : VisualAction.Split,
            Condition = new Condition { Kind = ConditionKind.Image, Region = Preview.Selection ?? new NormRect(0.4, 0.4, 0.2, 0.2), Threshold = 0.9 },
            ConsecutiveFrames = 2, CooldownMs = 1000, Edge = TriggerEdge.Becomes,
        };
    }

    /// <summary>Applies one edit: records undo, saves, hands a copy to the dry run, refreshes.</summary>
    internal void Edit(Action change)
    {
        change();
        Commit();
        RefreshAll();
    }

    private void Commit()
    {
        string now = System.Text.Json.JsonSerializer.Serialize(new object[] { _profile.Manifest, _profile.Rules, _profile.Settings }, VisualFormat.Json);
        string was = System.Text.Json.JsonSerializer.Serialize(new object[] { _before.Manifest, _before.Rules, _before.Settings }, VisualFormat.Json);
        if (now == was) return;
        Store.Checkpoint(_before);
        Store.Save(_profile);
        _before = _profile.DeepClone();
        _session?.UpdateProfile(_profile.DeepClone());
    }

    internal void UndoRedo(bool undo)
    {
        Commit();
        string? ruleId = _rule?.Id;
        if (!(undo ? Store.Undo(_profile) : Store.Redo(_profile))) return;
        _before = _profile.DeepClone();
        _session?.UpdateProfile(_profile.DeepClone());
        _rule = _profile.Rules.Rules.FirstOrDefault(r => r.Id == ruleId) ?? _profile.Rules.Rules.FirstOrDefault();
        _node = _rule?.Condition;
        RefreshAll();
    }

    private void Move(int delta)
    {
        if (_rule is null) return;
        var list = _profile.Rules.Rules;
        int i = list.IndexOf(_rule), j = i + delta;
        if (j < 0 || j >= list.Count) return;
        Edit(() => { list.RemoveAt(i); list.Insert(j, _rule); });
    }

    internal void SelectRule(VisualRule r)
    {
        Commit();
        _rule = r;
        _node = r.Condition;
        RefreshAll();
    }

    internal void ApplySelectionAsRegion()
    {
        if (_node is not { IsLeaf: true } || Preview.Selection is not { } sel) return;
        // Regions are stored relative to the calibrated content area.
        var c = _profile.Local.Calibration.Content;
        var r = new NormRect((sel.X - c.X) / c.W, (sel.Y - c.Y) / c.H, sel.W / c.W, sel.H / c.H).Clamp();
        Edit(() => _node.Region = r);
    }

    /// <summary>Saves the selected part of the current frame as a reference image and uses it in the selected check.</summary>
    internal void SaveReferenceFromSelection()
    {
        if (_session?.LastFrame is not { } frame || Preview.Selection is not { } sel) return;
        var img = _session.CaptureArea != NormRect.Full ? frame.Image.Crop(_session.CaptureArea) : frame.Image;
        var crop = img.Crop(sel);
        string name = _rule is null ? "Capture" : $"{_rule.Name} reference";
        var asset = Store.AddAsset(_profile, crop, name, "capture");
        _before = _profile.DeepClone();
        if (_node is { Kind: ConditionKind.Image } node)
        {
            Edit(() =>
            {
                node.Assets.Add(asset.Id);
                var c = _profile.Local.Calibration.Content;
                node.Region = new NormRect((sel.X - c.X) / c.W, (sel.Y - c.Y) / c.H, sel.W / c.W, sel.H / c.H).Clamp();
            });
        }
        else RefreshAll();
        _session.Log($"saved reference image '{asset.Name}' ({asset.Width}×{asset.Height})");
    }

    internal CalibrationWindow OpenCalibration()
    {
        if (Calibration is { IsVisible: true } open) { open.Activate(); return open; }
        Calibration = new CalibrationWindow(this, _app);
        Calibration.Closed += (_, _) => { _profile = Store.Load(_profile.Id) is var fresh ? Merge(fresh) : _profile; Calibration = null; };
        Calibration.Show(this);
        return Calibration;
    }

    /// <summary>Keeps the builder's edits and takes the local settings saved by the calibration window.</summary>
    private VisualProfile Merge(VisualProfile fresh) { _profile.Local = fresh.Local; return _profile; }

    internal void SaveFrame()
    {
        if (_session?.LastFrame is not { } frame) return;
        var img = _session.CaptureArea != NormRect.Full ? frame.Image.Crop(_session.CaptureArea) : frame.Image;
        var asset = Store.AddAsset(_profile, img, $"Frame {DateTime.Now:HH-mm-ss}", "capture");
        _before = _profile.DeepClone();
        _session.Log($"saved frame '{asset.Name}' ({asset.Width}×{asset.Height}) to the image library");
        RefreshAll();
    }

    // ---------------- Capture ----------------

    internal async Task ChooseSourceAsync()
    {
        var choice = await CaptureSourceDialog.Show(this, _profile.Local.Capture);
        if (choice is null) return;
        bool consent = await Dialogs.Ask(this, "Allow capture?",
            $"LinuXSplit will capture {CaptureFactory.Describe(choice)} for '{_profile.Manifest.Name}'.\n\n" +
            "Frames are analysed on this computer only. Nothing is uploaded and nothing is saved, except reference images you save " +
            "yourself. On Wayland your desktop asks you which window or screen to share. You can stop capture at any time.",
            "Allow capture", "Cancel");
        if (!consent) return;
        StopPreview();
        _profile.Local.Capture = choice;
        _profile.Local.CaptureConsent = DateTime.UtcNow;
        Store.SaveLocal(_profile);
        _before = _profile.DeepClone();
        await StartPreviewAsync();
    }

    internal Task StartPreviewAsync()
    {
        if (_profile.Local.Capture is null || _profile.Local.CaptureConsent is null) return ChooseSourceAsync();
        StopPreview();
        try
        {
            var source = _app.CreateCapture(_profile);
            _session = new VisualSession(_profile.DeepClone(), id => Asset(id), source, _sim, dryRun: true, new TesseractOcr())
            {
                CaptureArea = _profile.Local.Capture.Kind == CaptureKind.Region ? _profile.Local.Capture.Area : NormRect.Full,
            };
            _session.Start();
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException)
        {
            SourceStatus.Text = "Cannot start capture: " + ex.Message;
            _session = null;
        }
        UpdateButtons();
        return Task.CompletedTask;
    }

    private void RestartSession() { StopPreview(); _ = StartPreviewAsync(); }

    internal void StopPreview()
    {
        _session?.Dispose();
        _session = null;
        _shownFrame = 0;
        UpdateButtons();
    }

    private RgbaImage? Asset(string id)
    {
        try { return Store.LoadAsset(_profile, id); }
        catch (Exception ex) when (ex is IOException or ImageFormatException or KeyNotFoundException or InvalidDataException) { return null; }
    }

    // ---------------- Refresh ----------------

    private void Tick()
    {
        UpdateButtons();
        if (_session is null) { SourceStatus.Text = _profile.Local.Capture is { } c ? $"Source: {CaptureFactory.Describe(c)}. Press Start preview." : "No capture source yet: choose one to start."; return; }
        SourceStatus.Text = _session.Status();
        if (_session.LastFrame is { } f && f.Sequence != _shownFrame)
        {
            _shownFrame = f.Sequence;
            var img = _session.CaptureArea != NormRect.Full ? f.Image.Crop(_session.CaptureArea) : f.Image;
            _bitmap = VisualBitmaps.ToBitmap(img, _bitmap);
            Preview.SetImage(_bitmap, new PixelSize(img.Width, img.Height));
        }
        if (_session.LastReport is { } rep)
        {
            RuleResults.Text = string.Join("\n", rep.Rules.Select(r => $"{(r.Raw ? "●" : "○")} {Trim(r.Name, 22),-22} {r.Confidence,6:P1}  {r.State}  {r.Detail}"));
            var last = _session.Triggers.LastOrDefault();
            Summary.Text = _session.Stats() + "\n" +
                           $"last trigger: {(last is null ? "none" : $"{last.RuleName} → {last.Action}")}\n{(last is null ? "" : last.Outcome)}" +
                           (rep.Blocked.Count > 0 ? "\nblocked: " + rep.Blocked[^1] : "");
            Preview.SetMarks(Marks(rep));
            UpdateRuleStatus(rep);
        }
        var lines = _session.LogLines;
        if (Log.ItemCount != lines.Count) { Log.ItemsSource = lines.TakeLast(200).ToList(); Log.ScrollIntoView(Log.ItemCount - 1); }
        UpdateSim();
    }

    private static string Trim(string s, int n) => s.Length <= n ? s : s[..(n - 1)] + "…";

    private void UpdateSim() => SimStatus.Text = $"Simulated timer: {_sim.Phase}, split {Math.Max(0, _sim.SplitIndex) + (_sim.Phase == RunPhase.NotRunning ? 0 : 1)}/{_sim.SegmentCount}{(_sim.GameTimePaused ? ", game time paused" : "")}. The real timer is not touched.";

    private List<RegionMark> Marks(FrameReport? rep)
    {
        var marks = new List<RegionMark>();
        var c = _profile.Local.Calibration.Content;
        if (c != NormRect.Full) marks.Add(new RegionMark(c, Ui.Secondary, "content", Dashed: true));
        foreach (var r in _profile.Rules.Rules)
        {
            bool matched = rep?.Rules.FirstOrDefault(x => x.RuleId == r.Id)?.Raw == true;
            foreach (var leaf in r.Condition.Walk().Where(x => x.IsLeaf))
            {
                var region = new NormRect(c.X + leaf.Region.X * c.W, c.Y + leaf.Region.Y * c.H, leaf.Region.W * c.W, leaf.Region.H * c.H);
                IBrush brush = r == _rule ? Ui.Accent : matched ? Ui.Ahead : Ui.Muted;
                marks.Add(new RegionMark(region, brush, r == _rule && leaf == _node ? r.Name + " ▸" : r.Name, Dashed: !_profile.RuleEnabled(r)));
            }
        }
        return marks;
    }

    private void UpdateButtons()
    {
        StartButton.Content = _session is null ? "Start preview" : "Stop";
        PauseButton.IsEnabled = _session is not null;
        CaptureReference.IsEnabled = _session?.LastFrame is not null && Preview.Selection is not null;
        SaveFrameButton.IsEnabled = _session?.LastFrame is not null;
        UseSelection.IsEnabled = Preview.Selection is not null && _node is { IsLeaf: true };
    }

    private void UpdateRuleStatus(FrameReport rep)
    {
        foreach (var card in RuleList.Children.OfType<Button>())
            if (card.Tag is string id && card.Content is DockPanel dock && dock.Children.OfType<Avalonia.Controls.Shapes.Ellipse>().FirstOrDefault() is { } dot)
            {
                var r = rep.Rules.FirstOrDefault(x => x.RuleId == id);
                dot.Fill = r is null || r.State == "disabled" ? Ui.Muted : r.Detail.StartsWith("error") ? Ui.Accent : r.Raw ? Ui.Ahead : Ui.Secondary;
            }
    }

    internal void RefreshAll()
    {
        _loading = true;
        RuleList.Children.Clear();
        string? group = null;
        foreach (var r in _profile.Rules.Rules)
        {
            if (r.Group.Length > 0 && r.Group != group) RuleList.Children.Add(new TextBlock { Text = r.Group.ToUpperInvariant(), Margin = new Thickness(4, 6, 0, 0) }.Classes("label"));
            group = r.Group;
            var dot = Ui.Dot(Ui.Muted);
            var text = new StackPanel { Spacing = 2, Margin = new Thickness(10, 0, 6, 0), Children = { new TextBlock { Text = r.Name, FontWeight = FontWeight.SemiBold, Foreground = _profile.RuleEnabled(r) ? Ui.Text : Ui.Muted }, new TextBlock { Text = Describe(r) }.Classes("muted") } };
            var pill = Ui.Pill(r.Action.ToString().ToUpperInvariant(), "outline");
            var card = new Button { Content = new DockPanel { Children = { Ui.Docked(dot, Dock.Left), Ui.Docked(pill, Dock.Right), text } }, Tag = r.Id }.Classes("card", "compact");
            Ui.Select(card, r == _rule);
            card.Click += (_, _) => SelectRule(r);
            RuleList.Children.Add(card);
        }
        if (_profile.Rules.Rules.Count == 0)
            RuleList.Children.Add(new TextBlock { Text = "No rules yet. Start the preview, drag over something that appears when the timer should start, then press Add rule and \"Save selection as reference image\"." }.Classes("muted"));
        BuildProperties();
        var issues = ProfileValidator.Validate(_profile, _app.Engine.Run.Segments.Count);
        Issues.Text = string.Join("\n", issues.Take(6).Select(i => i.ToString()));
        Preview.SetMarks(Marks(_session?.LastReport));
        UpdateButtons();
        _loading = false;
    }

    private static string Describe(VisualRule r) =>
        (r.Edge switch { TriggerEdge.Ends => "when gone: ", TriggerEdge.While => "while visible: ", _ => "when it appears: " }) +
        string.Join(" ", r.Condition.Walk().Where(c => c.IsLeaf).Take(3).Select(c => c.Kind.ToString().ToLowerInvariant())) +
        $" · {r.ConsecutiveFrames} frames";

    // ---------------- Properties ----------------

    private void BuildProperties()
    {
        _props.Children.Clear();
        if (_rule is not { } r) { _props.Children.Add(new TextBlock { Text = "Select or add a rule." }.Classes("muted")); return; }
        var name = new TextBox { Text = r.Name };
        name.LostFocus += (_, _) => { if (!_loading && name.Text is { Length: > 0 } t && t != r.Name) Edit(() => r.Name = t.Trim()); };
        var groupBox = new TextBox { Text = r.Group, PlaceholderText = "optional, e.g. Chapter 1" };
        groupBox.LostFocus += (_, _) => { if (!_loading && (groupBox.Text ?? "") != r.Group) Edit(() => r.Group = (groupBox.Text ?? "").Trim()); };
        var enabled = new CheckBox { Content = "Enabled", IsChecked = _profile.RuleEnabled(r) };
        enabled.IsCheckedChanged += (_, _) => { if (!_loading) Edit(() => { r.Enabled = enabled.IsChecked == true; _profile.Local.RuleOverrides.Remove(r.Id); Store.SaveLocal(_profile); }); };
        var action = Combo(Enum.GetNames<VisualAction>().Select(ActionLabel).ToArray(), (int)r.Action, i => r.Action = (VisualAction)i);
        var edge = Combo(["When it appears", "When it disappears", "While visible (repeats after the cooldown)"], (int)r.Edge, i => r.Edge = (TriggerEdge)i);
        var frames = Number(r.ConsecutiveFrames, 1, 600, v => r.ConsecutiveFrames = (int)v);
        var delay = Number(r.DelayMs, 0, 600000, v => r.DelayMs = (int)v, 50);
        var cooldown = Number(r.CooldownMs, 0, 3600000, v => r.CooldownMs = (int)v, 100);
        var repeat = new CheckBox { Content = "Can fire again in the same run (re-arms after it was gone)", IsChecked = r.Repeatable };
        repeat.IsCheckedChanged += (_, _) => { if (!_loading) Edit(() => r.Repeatable = repeat.IsChecked == true); };
        var phases = new WrapPanel { ItemSpacing = 10 };
        foreach (var ph in Enum.GetValues<RunPhase>())
        {
            var box = new CheckBox { Content = ph.ToString(), IsChecked = r.Phases.Contains(ph) };
            box.IsCheckedChanged += (_, _) => { if (!_loading) Edit(() => { r.Phases.Remove(ph); if (box.IsChecked == true) r.Phases.Add(ph); }); };
            phases.Children.Add(box);
        }
        var splits = new TextBox { Text = string.Join(", ", r.Segments.Select(s => s + 1)), PlaceholderText = "all splits (or e.g. 1, 3)" };
        splits.LostFocus += (_, _) =>
        {
            if (_loading) return;
            var list = (splits.Text ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(x => int.TryParse(x, out int n) ? n - 1 : -1).Where(n => n >= 0).Distinct().ToList();
            if (!list.SequenceEqual(r.Segments)) Edit(() => r.Segments = list);
        };
        var after = new WrapPanel { ItemSpacing = 10 };
        foreach (var other in _profile.Rules.Rules.Where(o => o != r))
        {
            var box = new CheckBox { Content = other.Name, IsChecked = r.After.Contains(other.Id) };
            box.IsCheckedChanged += (_, _) => { if (!_loading) Edit(() => { r.After.Remove(other.Id); if (box.IsChecked == true) r.After.Add(other.Id); }); };
            after.Children.Add(box);
        }
        _props.Children.Add(Ui.Field("Name", name));
        _props.Children.Add(Ui.Field("Group", groupBox));
        _props.Children.Add(enabled);
        _props.Children.Add(Ui.Field("Timer action", action));
        _props.Children.Add(new TextBlock { Text = "\"Pause game time\" removes loads (real time keeps running); \"Pause\" stops the whole timer. Reset and undo act only when you choose them." }.Classes("muted"));
        _props.Children.Add(Ui.Section("Condition"));
        _props.Children.Add(BuildTree(r));
        _props.Children.Add(_nodeEditor);
        BuildNodeEditor();
        _props.Children.Add(Ui.Section("Trigger"));
        _props.Children.Add(Ui.Field("Trigger", edge));
        _props.Children.Add(Ui.Field("Consecutive frames before it counts", frames));
        _props.Children.Add(Ui.Field("Delay before acting (ms)", delay));
        _props.Children.Add(Ui.Field("Cooldown (ms)", cooldown));
        _props.Children.Add(repeat);
        _props.Children.Add(Ui.Section("Only when"));
        _props.Children.Add(Ui.Field("Timer phases (none ticked = where the action makes sense)", phases));
        _props.Children.Add(Ui.Field("Splits", splits));
        if (after.Children.Count > 0) _props.Children.Add(Ui.Field("After these rules fired in the same split", after));
    }

    private static string ActionLabel(string name) => name switch
    {
        nameof(VisualAction.None) => "None (test only)",
        nameof(VisualAction.PauseGameTime) => "Pause game time (load removal)",
        nameof(VisualAction.ResumeGameTime) => "Resume game time",
        nameof(VisualAction.Pause) => "Pause whole timer",
        nameof(VisualAction.Resume) => "Resume whole timer",
        nameof(VisualAction.Finish) => "Finish (split on the last split only)",
        nameof(VisualAction.Skip) => "Skip split",
        nameof(VisualAction.Undo) => "Undo split",
        _ => name,
    };

    private ComboBox Combo(string[] items, int selected, Action<int> set)
    {
        var c = new ComboBox { ItemsSource = items, SelectedIndex = selected, HorizontalAlignment = HorizontalAlignment.Stretch };
        c.SelectionChanged += (_, _) => { if (!_loading && c.SelectedIndex >= 0) Edit(() => set(c.SelectedIndex)); };
        return c;
    }

    private NumericUpDown Number(double value, double min, double max, Action<double> set, double step = 1, string format = "0")
    {
        var n = new NumericUpDown { Value = (decimal)value, Minimum = (decimal)min, Maximum = (decimal)max, Increment = (decimal)step, FormatString = format, HorizontalAlignment = HorizontalAlignment.Stretch };
        n.ValueChanged += (_, _) => { if (!_loading && n.Value is { } v && (double)v != value) { value = (double)v; Edit(() => set((double)v)); } };
        return n;
    }

    private static readonly string[] KindLabels =
        ["Image (reference)", "Black screen", "Brightness", "Colour", "Colour range (HSV)", "Text (OCR)", "Scene change", "Fade", "ALL of (AND)", "ANY of (OR)", "NOT", "Sequence (in order)"];

    private Control BuildTree(VisualRule r)
    {
        var nodes = new List<(Condition Node, int Depth, Condition? Parent)>();
        void Walk(Condition c, int d, Condition? parent) { nodes.Add((c, d, parent)); foreach (var ch in c.Children) Walk(ch, d + 1, c); }
        Walk(r.Condition, 0, null);
        _tree = new ListBox { MaxHeight = 180 };
        _tree.ItemsSource = nodes.Select(n => new string(' ', n.Depth * 3) + (n.Depth > 0 ? "└ " : "") + KindLabels[(int)n.Node.Kind] +
            (n.Node.Kind == ConditionKind.Image && n.Node.Assets.Count > 0 ? $" ({string.Join(", ", n.Node.Assets.Select(a => _profile.Asset(a)?.Name ?? a))})" : "")).ToList();
        _tree.SelectedIndex = Math.Max(0, nodes.FindIndex(n => n.Node == _node));
        _tree.SelectionChanged += (_, _) =>
        {
            if (_loading || _tree.SelectedIndex < 0 || _tree.SelectedIndex >= nodes.Count) return;
            _node = nodes[_tree.SelectedIndex].Node;
            BuildNodeEditor();
            Preview.SetMarks(Marks(_session?.LastReport));
            UpdateButtons();
        };
        var addChild = Ui.SecondaryButton("Add check");
        addChild.Click += (_, _) =>
        {
            if (_node is null) return;
            Edit(() =>
            {
                var child = new Condition { Kind = ConditionKind.Image, Region = Preview.Selection ?? new NormRect(0.4, 0.4, 0.2, 0.2) };
                if (_node.IsLeaf)
                {
                    // Turn the check into "ALL of" with the old check and the new one.
                    var old = Copy(_node);
                    _node.Kind = ConditionKind.All; _node.Assets = []; _node.Mask = null; _node.Children = [old, child];
                }
                else _node.Children.Add(child);
                _node = child;
            });
        };
        var wrapNot = Ui.SecondaryButton("NOT");
        ToolTip.SetTip(wrapNot, "Wrap the selected check in NOT");
        wrapNot.Click += (_, _) => { if (_node is { } n) Edit(() => { var inner = Copy(n); n.Kind = ConditionKind.Not; n.Assets = []; n.Mask = null; n.Children = [inner]; _node = inner; }); };
        var removeNode = Ui.SecondaryButton("Remove check");
        removeNode.Click += (_, _) =>
        {
            var parent = nodes.FirstOrDefault(n => n.Node == _node).Parent;
            if (parent is null || _node is null) return;
            Edit(() => { parent.Children.Remove(_node); _node = parent; });
        };
        return new StackPanel { Spacing = 6, Children = { _tree, new WrapPanel { ItemSpacing = 6, LineSpacing = 6, Children = { addChild, wrapNot, removeNode } } } };
    }

    private static Condition Copy(Condition c) =>
        System.Text.Json.JsonSerializer.Deserialize<Condition>(System.Text.Json.JsonSerializer.Serialize(c, VisualFormat.Json), VisualFormat.Json)!;

    private void BuildNodeEditor()
    {
        bool was = _loading;
        _loading = true;
        _nodeEditor.Children.Clear();
        if (_node is not { } c) { _loading = was; return; }
        _nodeEditor.Children.Add(Ui.Field("Check", Combo(KindLabels, (int)c.Kind, i =>
        {
            var k = (ConditionKind)i;
            bool logical = k is ConditionKind.All or ConditionKind.Any or ConditionKind.Not or ConditionKind.Sequence;
            if (logical && c.Children.Count == 0) c.Children = [new Condition { Kind = ConditionKind.Image, Region = c.Region }];
            if (!logical) c.Children = [];
            c.Kind = k;
            if (k == ConditionKind.Black) { c.Level = 0.1; c.Threshold = 0.95; }
            if (k is ConditionKind.Color or ConditionKind.ColorRange) c.Threshold = 0.6;
            if (k == ConditionKind.RegionChange) c.Level = 0.15;
            if (k == ConditionKind.Fade) c.Level = 0.3;
        })));
        if (c.IsLeaf)
        {
            var region = new TextBlock { Text = $"Region: x {c.Region.X:0.000}, y {c.Region.Y:0.000}, {c.Region.W:0.000} × {c.Region.H:0.000} (fraction of the picture)" }.Classes("muted");
            _nodeEditor.Children.Add(region);
        }
        switch (c.Kind)
        {
            case ConditionKind.Image:
                {
                    var images = new StackPanel { Spacing = 4 };
                    foreach (var id in c.Assets.ToList())
                    {
                        var rm = Ui.SecondaryButton("×");
                        rm.Click += (_, _) => Edit(() => c.Assets.Remove(id));
                        images.Children.Add(new DockPanel { Children = { Ui.Docked(rm, Dock.Right), new TextBlock { Text = _profile.Asset(id)?.Name ?? id + " (missing)", VerticalAlignment = VerticalAlignment.Center } } });
                    }
                    var pick = new ComboBox { PlaceholderText = "Add a reference image from the library…", HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = _profile.Manifest.Assets.Select(a => a.Name).ToList() };
                    pick.SelectionChanged += (_, _) => { if (!_loading && pick.SelectedIndex >= 0) { var a = _profile.Manifest.Assets[pick.SelectedIndex]; Edit(() => { if (!c.Assets.Contains(a.Id)) c.Assets.Add(a.Id); }); } };
                    var mask = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = new[] { "No mask" }.Concat(_profile.Manifest.Assets.Select(a => a.Name)).ToList(),
                        SelectedIndex = c.Mask is null ? 0 : _profile.Manifest.Assets.FindIndex(a => a.Id == c.Mask) + 1 };
                    mask.SelectionChanged += (_, _) => { if (!_loading) Edit(() => c.Mask = mask.SelectedIndex <= 0 ? null : _profile.Manifest.Assets[mask.SelectedIndex - 1].Id); };
                    _nodeEditor.Children.Add(Ui.Field("Reference images (any one may match)", new StackPanel { Spacing = 6, Children = { images, pick } }));
                    _nodeEditor.Children.Add(Ui.Field("Mask (white = compared, black = ignored)", mask));
                    _nodeEditor.Children.Add(Ui.Field("Compare", Combo(["Pixels (layout and detail)", "Colour histogram (tolerates small shifts and filters)"], (int)c.Method, i => c.Method = (ImageMethod)i)));
                    _nodeEditor.Children.Add(Ui.Field("Required similarity", Number(c.Threshold, 0, 1, v => c.Threshold = v, 0.01, "0.00")));
                    break;
                }
            case ConditionKind.Black:
                _nodeEditor.Children.Add(Ui.Field("Darkest level counted as black (0–1)", Number(c.Level, 0, 1, v => c.Level = v, 0.01, "0.00")));
                _nodeEditor.Children.Add(Ui.Field("Share of black pixels required", Number(c.Threshold, 0, 1, v => c.Threshold = v, 0.01, "0.00")));
                break;
            case ConditionKind.Brightness:
                _nodeEditor.Children.Add(Ui.Field("Compare", Combo(["Brighter than", "Darker than"], (int)c.Compare, i => c.Compare = (Comparison)i)));
                _nodeEditor.Children.Add(Ui.Field("Level (0–1)", Number(c.Level, 0, 1, v => c.Level = v, 0.01, "0.00")));
                break;
            case ConditionKind.Color:
                {
                    var color = new TextBox { Text = c.Color };
                    color.LostFocus += (_, _) => { if (!_loading && color.Text is { } t && t != c.Color) Edit(() => c.Color = t.Trim().ToUpperInvariant()); };
                    _nodeEditor.Children.Add(Ui.Field("Colour (#RRGGBB)", color));
                    _nodeEditor.Children.Add(Ui.Field("Tolerance per channel (0–255)", Number(c.Tolerance, 0, 255, v => c.Tolerance = (int)v)));
                    _nodeEditor.Children.Add(Ui.Field("Share of matching pixels required", Number(c.Threshold, 0, 1, v => c.Threshold = v, 0.01, "0.00")));
                    if (_session?.LastFrame is not null && Preview.Selection is not null)
                    {
                        var sample = Ui.SecondaryButton("Pick average colour of the selection");
                        sample.Click += (_, _) =>
                        {
                            var img = _session.LastFrame!.Image.Crop(Preview.Selection!.Value).Resize(1, 1);
                            Edit(() => c.Color = $"#{img.Pixels[0]:X2}{img.Pixels[1]:X2}{img.Pixels[2]:X2}");
                        };
                        _nodeEditor.Children.Add(sample);
                    }
                    break;
                }
            case ConditionKind.ColorRange:
                _nodeEditor.Children.Add(Ui.Field("Hue from / to (degrees)", Pair(Number(c.HueMin, 0, 360, v => c.HueMin = v), Number(c.HueMax, 0, 360, v => c.HueMax = v))));
                _nodeEditor.Children.Add(Ui.Field("Saturation from / to", Pair(Number(c.SatMin, 0, 1, v => c.SatMin = v, 0.05, "0.00"), Number(c.SatMax, 0, 1, v => c.SatMax = v, 0.05, "0.00"))));
                _nodeEditor.Children.Add(Ui.Field("Brightness from / to", Pair(Number(c.ValMin, 0, 1, v => c.ValMin = v, 0.05, "0.00"), Number(c.ValMax, 0, 1, v => c.ValMax = v, 0.05, "0.00"))));
                _nodeEditor.Children.Add(Ui.Field("Share of pixels required", Number(c.Threshold, 0, 1, v => c.Threshold = v, 0.01, "0.00")));
                break;
            case ConditionKind.Text:
                {
                    var text = new TextBox { Text = c.Text };
                    text.LostFocus += (_, _) => { if (!_loading && (text.Text ?? "") != c.Text) Edit(() => c.Text = text.Text ?? ""); };
                    _nodeEditor.Children.Add(Ui.Field("Text", text));
                    _nodeEditor.Children.Add(Ui.Field("Match", Combo(["Contains", "Equals", "Pattern (regular expression)"], (int)c.TextMatch, i => c.TextMatch = (TextMatch)i)));
                    var cs = new CheckBox { Content = "Case-sensitive", IsChecked = c.CaseSensitive };
                    cs.IsCheckedChanged += (_, _) => { if (!_loading) Edit(() => c.CaseSensitive = cs.IsChecked == true); };
                    _nodeEditor.Children.Add(cs);
                    if (!new TesseractOcr().Available) _nodeEditor.Children.Add(new TextBlock { Text = "Text recognition needs Tesseract (package 'tesseract' and 'tesseract-data-eng'). It runs locally." }.Classes("muted"));
                    break;
                }
            case ConditionKind.RegionChange:
                _nodeEditor.Children.Add(Ui.Field("Minimum change between frames (0–1)", Number(c.Level, 0, 1, v => c.Level = v, 0.01, "0.00")));
                break;
            case ConditionKind.Fade:
                _nodeEditor.Children.Add(Ui.Field("Direction", Combo(["Fade in (gets brighter)", "Fade out (gets darker)"], (int)c.Fade, i => c.Fade = (FadeDirection)i)));
                _nodeEditor.Children.Add(Ui.Field("Brightness change required (0–1)", Number(c.Level, 0, 1, v => c.Level = v, 0.05, "0.00")));
                _nodeEditor.Children.Add(Ui.Field("Over frames", Number(c.Frames, 2, 120, v => c.Frames = (int)v)));
                break;
            case ConditionKind.Sequence:
                _nodeEditor.Children.Add(Ui.Field("Each step within (ms, 0 = no limit)", Number(c.WithinMs, 0, 600000, v => c.WithinMs = (int)v, 100)));
                break;
        }
        _loading = was;
    }

    private static Grid Pair(Control a, Control b)
    {
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("*,8,*") };
        g.Children.Add(a);
        Grid.SetColumn(b, 2); g.Children.Add(b);
        return g;
    }
}

/// <summary>Choose where frames come from (no capture happens here; the builder asks for consent afterwards).</summary>
internal static class CaptureSourceDialog
{
    /// <summary>Test hook: answer without showing the dialog.</summary>
    internal static Func<CaptureSelection?, CaptureSelection?>? AutoChoice { get; set; }

    public static async Task<CaptureSelection?> Show(Window owner, CaptureSelection? current)
    {
        if (AutoChoice is { } auto) return auto(current);
        var s = current is null ? new CaptureSelection() : System.Text.Json.JsonSerializer.Deserialize<CaptureSelection>(System.Text.Json.JsonSerializer.Serialize(current, VisualFormat.Json), VisualFormat.Json)!;
        var devices = CaptureFactory.VideoDevices();
        string wayland = CaptureFactory.IsWayland ? "Your desktop asks which window to share." : "Uses the desktop portal.";
        var options = new (CaptureKind Kind, string Icon, string Title, string Text, bool Enabled)[]
        {
            (CaptureKind.Window, "ModeVisual", "Game window", wayland + " Best for PC games and emulators.", PortalCaptureSource.IsAvailable),
            (CaptureKind.Monitor, "ModeVisual", "Whole screen", CaptureFactory.IsX11 ? "Captures the X11 screen." : "Your desktop asks which screen to share.", PortalCaptureSource.IsAvailable || CaptureFactory.IsX11),
            (CaptureKind.Device, "Import", "Capture card or camera", devices.Count > 0 ? $"{devices.Count} video device(s) found. For consoles via USB/HDMI capture." : "No video devices found.", devices.Count > 0 && ProcessCaptureSource.FindTool("ffmpeg") is not null),
            (CaptureKind.Recording, "Import", "Recorded video", "Test rules on a recording (plays in real time).", ProcessCaptureSource.FindTool("ffmpeg") is not null),
            (CaptureKind.ImageSequence, "Import", "Folder of screenshots (PNG)", "Repeatable tests from images.", true),
        };
        var cards = new List<Button>();
        var deviceBox = new ComboBox { ItemsSource = devices.Select(d => d.Describe()).ToList(), SelectedIndex = Math.Max(0, devices.ToList().FindIndex(d => d.Path == s.Target)), HorizontalAlignment = HorizontalAlignment.Stretch };
        var modeBox = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        var deviceNote = new TextBlock { TextWrapping = TextWrapping.Wrap }.Classes("muted");
        void ShowDevice()
        {
            if (deviceBox.SelectedIndex < 0 || deviceBox.SelectedIndex >= devices.Count) { modeBox.ItemsSource = null; deviceNote.Text = ""; return; }
            var d = devices[deviceBox.SelectedIndex];
            var modes = new[] { "Device default" }.Concat(d.Modes.Select(m => m.ToString())).ToList();
            modeBox.ItemsSource = modes;
            modeBox.SelectedIndex = Math.Max(0, d.Modes.ToList().FindIndex(m => m.Key == s.DeviceMode) + 1);
            deviceNote.Text = d.InUse
                ? $"In use by {string.Join(", ", d.UsedBy.Select(u => u.Name))}. A capture card can usually be used by only one program: LinuXSplit will not take it over. " +
                  "Alternative: start OBS's Virtual Camera and choose \"OBS Virtual Camera\" here, or capture the OBS projector window as a game window."
                : d.IsObsVirtualCamera ? "OBS Virtual Camera: LinuXSplit sees exactly what OBS outputs; OBS keeps the capture card."
                : $"{d.Driver} {d.Bus}".Trim();
        }
        deviceBox.SelectionChanged += (_, _) => ShowDevice();
        ShowDevice();
        var target = new TextBox { Text = s.Kind is CaptureKind.Recording or CaptureKind.ImageSequence ? s.Target : "", PlaceholderText = "File or folder" };
        var browse = Ui.SecondaryButton("Browse…");
        var width = new NumericUpDown { Value = s.Width, Minimum = 64, Maximum = 3840, Increment = 16, FormatString = "0" };
        var height = new NumericUpDown { Value = s.Height, Minimum = 36, Maximum = 2160, Increment = 9, FormatString = "0" };
        var fps = new NumericUpDown { Value = s.Fps, Minimum = 1, Maximum = 60, FormatString = "0" };
        CaptureKind kind = s.Kind == CaptureKind.Region ? CaptureKind.Monitor : s.Kind;
        var list = new StackPanel { Spacing = 8 };
        foreach (var o in options)
        {
            var card = Ui.Card(o.Icon, o.Title, o.Text, tile: false);
            card.Classes.Add("dark");
            card.IsEnabled = o.Enabled;
            card.Tag = o.Kind;
            card.Click += (_, _) => { kind = o.Kind; foreach (var c in cards) Ui.Select(c, c == card); };
            Ui.Select(card, o.Kind == kind);
            cards.Add(card);
            list.Children.Add(card);
        }
        var ok = Ui.Primary("Continue");
        var cancel = Ui.SecondaryButton("Cancel");
        var w = new Window
        {
            Title = "Capture source", Width = 620, SizeToContent = SizeToContent.Height, Icon = Branding.WindowIcon(), WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Thickness(16), Spacing = 10,
                Children =
                {
                    Ui.Title("Where should LinuXSplit look?"), list,
                    Ui.Field("Capture device", new StackPanel { Spacing = 6, Children = { deviceBox, modeBox, deviceNote } }),
                    Ui.Field("Recording or screenshot folder", new DockPanel { Children = { Ui.Docked(browse, Dock.Right), target } }),
                    Ui.Field("Capture size and rate", new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { width, new TextBlock { Text = "×", VerticalAlignment = VerticalAlignment.Center }, height, fps, new TextBlock { Text = "fps", VerticalAlignment = VerticalAlignment.Center } } }),
                    new TextBlock { Text = "Lower sizes and rates use less CPU. Rules use relative regions, so the size can change later." }.Classes("muted"),
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel, ok } },
                },
            },
        };
        browse.Click += async (_, _) =>
        {
            if (kind == CaptureKind.ImageSequence)
            {
                var dirs = await w.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Folder of PNG screenshots" });
                if (dirs.Count > 0 && dirs[0].TryGetLocalPath() is { } d) target.Text = d;
            }
            else
            {
                var files = await w.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Recorded gameplay", FileTypeFilter = [new FilePickerFileType("Videos") { Patterns = ["*.mkv", "*.mp4", "*.webm", "*.mov", "*.avi", "*.flv", "*.ts"] }] });
                if (files.Count > 0 && files[0].TryGetLocalPath() is { } f) target.Text = f;
            }
        };
        CaptureSelection? result = null;
        ok.Click += (_, _) =>
        {
            s.Kind = kind;
            s.Target = kind switch
            {
                CaptureKind.Device => deviceBox.SelectedIndex >= 0 && deviceBox.SelectedIndex < devices.Count ? devices[deviceBox.SelectedIndex].Path : "",
                CaptureKind.Recording or CaptureKind.ImageSequence => target.Text ?? "",
                _ => "",
            };
            s.DeviceMode = kind == CaptureKind.Device && deviceBox.SelectedIndex >= 0 && deviceBox.SelectedIndex < devices.Count && modeBox.SelectedIndex > 0
                ? devices[deviceBox.SelectedIndex].Modes[modeBox.SelectedIndex - 1].Key : "";
            if (kind is CaptureKind.Recording && !File.Exists(s.Target) || kind is CaptureKind.ImageSequence && !Directory.Exists(s.Target) || kind is CaptureKind.Device && s.Target.Length == 0) return;
            if (kind != current?.Kind) s.RestoreToken = null;
            s.Width = (int)(width.Value ?? 1280); s.Height = (int)(height.Value ?? 720); s.Fps = (int)(fps.Value ?? 30);
            result = s;
            w.Close();
        };
        cancel.Click += (_, _) => w.Close();
        await w.ShowDialog(owner);
        return result;
    }
}
