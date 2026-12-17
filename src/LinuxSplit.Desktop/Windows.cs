using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LinuxSplit.Configuration;
using LinuxSplit.Layout;

namespace LinuxSplit.Desktop;

/// <summary>
/// Autosplitter selection and diagnostics: script path, LiveSplit base directory, strict mode, start/stop, attach
/// status, the nested settings tree and the runtime log. Only run trusted scripts (see the sandbox limits).
/// </summary>
public sealed class AutosplitterPanel : UserControl
{
    private Window OwnerWindow => TopLevel.GetTopLevel(this) as Window ?? throw new InvalidOperationException("The panel is not in a window.");
    private readonly TextBox _filter = Ui.SearchBox("Filter settings");
    private readonly CheckBox _autoScroll = new() { Content = "Auto-scroll", IsChecked = true };
    private readonly AppController _app;
    private readonly TextBlock _status = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
    private readonly Border _badge = WithMargin(Ui.StatusBadge(null, "Not running"));
    private static Border WithMargin(Border b) { b.Margin = new Thickness(0, 0, 10, 0); return b; }
    private readonly TreeView _tree = new() { Height = 380 };
    private readonly ListBox _log = new() { Height = 160, FontFamily = Branding.MonoFont, FontSize = 11 };
    /// <summary>For tests: the log list.</summary>
    internal ListBox LogList => _log;
    internal TextBox FilterBox => _filter;
    private readonly StackPanel _basic = new() { Orientation = Orientation.Horizontal, Spacing = 12 };
    internal Button StopButton { get; } = new() { Content = "Stop" };
    private readonly StackPanel _wasm = new() { Spacing = 6, IsVisible = false };
    private readonly TextBlock _diagnostics = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap, FontSize = 11, Opacity = 0.8 };
    private readonly CheckBox _fileAccess = new() { Content = "Allow read-only access to all files (some WebAssembly autosplitters read game files)" };
    private readonly Control _treeTools;
    private bool _updatingFileAccess;
    private DateTime _nextDiagnostics;

    public AutosplitterPanel(AppController app, string? scriptPath = null)
    {
        _app = app;
        var s = app.Settings;
        var path = new TextBox { Text = scriptPath ?? s.AutosplitterPath, PlaceholderText = "Path to a LiveSplit .asl script or .wasm autosplitter" };
        void PathChanged()
        {
            string p = path.Text ?? "";
            _updatingFileAccess = true;
            _fileAccess.IsVisible = p.EndsWith(".wasm", StringComparison.OrdinalIgnoreCase);
            _fileAccess.IsChecked = s.WasmFileAccess.Contains(Path.GetFileName(p));
            _updatingFileAccess = false;
        }
        path.TextChanged += (_, _) => PathChanged();
        PathChanged();
        _fileAccess.IsCheckedChanged += async (_, _) =>
        {
            if (_updatingFileAccess) return;
            if (await app.SetWasmFileAccessAsync(path.Text ?? "", _fileAccess.IsChecked == true) is { } error) _status.Text = error;
            await ReloadSettingsAsync();
        };
        var baseDir = new TextBox { Text = scriptPath is null ? s.AutosplitterBaseDir : "", PlaceholderText = "LiveSplit directory (contains Components/); empty = automatic" };
        var strict = new CheckBox { Content = "Strict LiveSplit mode (string watchers throw on null like LiveSplit)", IsChecked = s.StrictLiveSplit };
        strict.IsCheckedChanged += (_, _) => { s.StrictLiveSplit = strict.IsChecked == true; app.SaveSettings(); };
        var browse = new Button { Content = "Browse…" };
        browse.Click += async (_, _) =>
        {
            var files = await OwnerWindow.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Choose an autosplitter",
                FileTypeFilter =
                [
                    new FilePickerFileType("Autosplitters (ASL, WebAssembly)") { Patterns = ["*.asl", "*.wasm"] },
                    new FilePickerFileType("ASL script") { Patterns = ["*.asl"] },
                    new FilePickerFileType("WebAssembly autosplitter") { Patterns = ["*.wasm"] },
                ],
            });
            if (files.Count > 0 && files[0].TryGetLocalPath() is { } p) path.Text = p;
        };
        var start = new Button { Content = "Load & Start" };
        var stop = StopButton;
        start.Click += async (_, _) =>
        {
            if (!await ApproveIfNeededAsync(path.Text ?? "")) return;
            start.IsEnabled = false;
            _status.Text = "Compiling and starting…";
            var error = await app.StartAutosplitterAsync(path.Text ?? "", baseDir.Text);
            start.IsEnabled = true;
            if (error is not null) _status.Text = error;
            await ReloadSettingsAsync();
        };
        stop.Click += async (_, _) =>
        {
            // Stops the engine now; the Mode Manager applies the mode again on the next game, category or mode change.
            // Keeping autosplitters off is "Start autosplitters automatically" in Autosplitter Mode.
            await Task.Run(app.StopAutosplitter);
            app.AddLog("stopped; it starts again when the game, category or mode changes (Autosplitter Mode can keep it off)");
            await ReloadSettingsAsync();
        };
        var reload = new Button { Content = "Reload settings" };
        reload.Click += async (_, _) => await ReloadSettingsAsync();
        var expandAll = new Button { Content = "Expand all" };
        expandAll.Click += (_, _) => ExpandAll(true);
        var collapseAll = new Button { Content = "Collapse all" };
        collapseAll.Click += (_, _) => ExpandAll(false);
        _treeTools = new DockPanel
        {
            Children =
            {
                Docked(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { expandAll, collapseAll } }),
                new TextBlock { Text = "Changes apply immediately and are remembered per script. Dimmed: a parent setting is off.", VerticalAlignment = VerticalAlignment.Center,
                                TextWrapping = Avalonia.Media.TextWrapping.Wrap, Margin = new Thickness(0, 0, 8, 0) }.Classes("muted"),
            },
        };
        start.Classes.Add("primary");
        foreach (var b in new[] { StopButton, reload, browse, expandAll, collapseAll }) b.Classes.Add("secondary");
        _tree.Height = 340;
        path.Classes.Add("mono");
        baseDir.Classes.Add("mono");
        _log.Classes.Add("mono");
        _log.Height = double.NaN;
        _log.MinHeight = 140;
        // Avalonia re-runs the template with null while it recycles a row (ItemsControl.ClearContainerForItemOverride clears
        // the content first). The template must accept null: an exception here leaves the virtualizing panel half-updated
        // and the next layout pass fails (NotSupportedException in RealizeElements), which used to end the application.
        _log.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<string?>((line, _) => new TextBlock
        {
            Text = line ?? "", TextWrapping = Avalonia.Media.TextWrapping.Wrap, Foreground = LogBrush(line),
        });
        var copyLog = Ui.SecondaryButton("Copy");
        copyLog.Click += async (_, _) => { if (TopLevel.GetTopLevel(this)?.Clipboard is { } c) await Avalonia.Input.Platform.ClipboardExtensions.SetTextAsync(c, string.Join("\n", _app.AutosplitterLog)); };
        var clearLog = Ui.SecondaryButton("Clear");
        clearLog.Click += (_, _) => { _app.ClearAutosplitterLog(); RefreshStatus(); };
        _filter.TextChanged += (_, _) => ApplyFilter();
        var script = Ui.Panel(new StackPanel
        {
            Spacing = 10,
            Children =
            {
                Ui.Field("Autosplitter file (.asl or .wasm)", new DockPanel { Children = { Dock(browse, Avalonia.Controls.Dock.Right), path } }),
                Ui.Field("LiveSplit directory (ASL; empty = automatic)", baseDir),
                strict, _fileAccess,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { start, StopButton, reload } },
                new TextBlock
                {
                    Text = "ASL scripts run in an isolated, read-only process: only run trusted scripts. WebAssembly autosplitters are " +
                           "sandboxed (read-only game memory, no files unless allowed, time and memory limits).",
                }.Classes("muted"),
                new DockPanel { Children = { Ui.Docked(_badge, Avalonia.Controls.Dock.Left), _status } }, _diagnostics,
            },
        }, "Script");
        var settings = Ui.Panel(new StackPanel
        {
            Spacing = 8,
            Children = { _basic, _filter, _treeTools, _tree, _wasm },
        }, "Settings");
        var log = Ui.Panel(_log, "Log", new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { _autoScroll, copyLog, clearLog } }, deep: true);
        Content = new ScrollViewer
        {
            Content = new StackPanel { Margin = new Thickness(0), Spacing = 16, Children = { script, settings, log } },
        };
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(500), DispatcherPriority.Background, (_, _) => RefreshStatus());
        DetachedFromVisualTree += (_, _) => timer.Stop();
        AttachedToVisualTree += async (_, _) => { timer.Start(); RefreshStatus(); await ReloadSettingsAsync(); };
    }

    /// <summary>Shows settings whose label or id matches the filter (and their parents); expands matches.</summary>
    private void ApplyFilter()
    {
        string q = _filter.Text?.Trim() ?? "";
        bool Match(SettingNode n) => q.Length == 0 || n.Label.Contains(q, StringComparison.OrdinalIgnoreCase) || n.Id.Contains(q, StringComparison.OrdinalIgnoreCase);
        var visible = new HashSet<string>();
        foreach (var n in _nodes.Values.Where(Match))
            for (var cur = n; cur is not null; cur = cur.Parent is { } p && _nodes.TryGetValue(p, out var parent) ? parent : null)
                visible.Add(cur.Id);
        foreach (var n in _nodes.Values)
        {
            if (n.Item is null) continue;
            n.Item.IsVisible = visible.Contains(n.Id);
            if (q.Length > 0 && n.Item.IsVisible) n.Item.IsExpanded = true;
        }
        foreach (var c in _wasm.Children.OfType<Control>().Where(c => c.Tag is string))
            c.IsVisible = q.Length == 0 || (c.Tag as string)!.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                          (ToolTip.GetTip(c) as string)?.Contains(q, StringComparison.OrdinalIgnoreCase) == true;
    }

    /// <summary>Visible settings after filtering (tests).</summary>
    internal int VisibleSettingCount => _nodes.Values.Count(n => n.Item?.IsVisible == true);
    internal TextBox Filter => _filter;

    /// <summary>Database downloads run only after the user approves this exact script version.</summary>
    private async Task<bool> ApproveIfNeededAsync(string scriptPath)
    {
        if (scriptPath.Length == 0 || _app.TrustState(scriptPath) is not { FromDatabase: true, Approved: false } trust) return true;
        if (trust.Installed is null)
        {
            await Dialogs.Message(OwnerWindow, "Unknown script", "This script is in the managed autosplitter folder but not registered; reinstall it from the database.");
            return false;
        }
        if (!await Dialogs.Ask(OwnerWindow, "Unverified autosplitter",
                $"{Path.GetFileName(scriptPath)} was downloaded from {trust.Installed.Source} ({string.Join(", ", trust.Installed.Games.Take(2))}).\n\n" +
                (scriptPath.EndsWith(".wasm", StringComparison.OrdinalIgnoreCase)
                    ? "WebAssembly autosplitters are programs. LinuXSplit runs them in a sandbox: they can read game memory but not change it, " +
                      "and cannot see your files unless you allow it.\n\n"
                    : "Autosplitter scripts are programs. LinuXSplit isolates them in a separate process, but this is not full confinement yet: " +
                      "only run scripts from authors you trust.\n\n") +
                "Approve and run this exact version? Updates with changed code will ask again.",
                "Approve and run", "Cancel"))
            return false;
        _app.Autosplitters.Approve(trust.Installed.Id);
        return true;
    }

    private static Control Docked(Control c) => Dock(c, Avalonia.Controls.Dock.Right);

    private static Control Dock(Control c, Avalonia.Controls.Dock dock)
    {
        DockPanel.SetDock(c, dock);
        return c;
    }

    /// <summary>The colour of a log line (errors, warnings, timer and attach lines); null-safe.</summary>
    internal static Avalonia.Media.IBrush LogBrush(string? line) =>
        line is null ? Ui.Secondary
        : line.Contains("ERROR", StringComparison.Ordinal) || line.Contains("failed", StringComparison.OrdinalIgnoreCase) || line.Contains("stopped:", StringComparison.Ordinal) ? Ui.Accent
        : line.Contains("WARNING", StringComparison.Ordinal) || line.Contains("needs your approval", StringComparison.Ordinal) ? Ui.Warning
        : line.Contains(" timer ", StringComparison.Ordinal) || line.Contains("attached", StringComparison.OrdinalIgnoreCase) ? Ui.Ahead : Ui.Secondary;

    private long _shownLogVersion = -1;

    internal void RefreshStatus()
    {
        var a = _app.Autosplitter;
        var (kind, word) = a is null ? ((Ui.Kind?)null, "Not running")
            : a.LastError is not null && !a.Attached ? (Ui.Kind.Error, "Error")
            : a.Attached ? (Ui.Kind.Success, "Process connected") : (Ui.Kind.Warning, "Waiting for the game");
        Ui.SetBadge(_badge, kind, word);
        _status.Text = a is null ? "No autosplitter running."
            : a.Attached ? $"{a.ScriptName}: attached to {a.Process} (PID {a.Pid}){(a.Version is null ? "" : $", version {a.Version}")}"
            : $"{a.ScriptName}: waiting for the game";
        if (a?.LastError is { } err) _status.Text += "\nLast error: " + err;
        if (DateTime.UtcNow >= _nextDiagnostics)
        {
            _nextDiagnostics = DateTime.UtcNow.AddSeconds(2);
            _ = RefreshDiagnosticsAsync();
        }
        // The log is capped (300 lines), so its length stops changing when it is full: follow its version instead.
        var (log, version) = _app.AutosplitterLogSnapshot;
        if (version != _shownLogVersion)
        {
            _shownLogVersion = version;
            _log.ItemsSource = log;
            if (log.Count > 0 && _autoScroll.IsChecked == true) _log.ScrollIntoView(log.Count - 1);
        }
    }

    private sealed record SettingNode(string Id, string Label, string? Parent, string? ToolTip)
    {
        public bool Value { get; set; }
        public CheckBox? Box { get; set; }
        public TreeViewItem? Item { get; set; }
    }

    private readonly Dictionary<string, SettingNode> _nodes = [];

    /// <summary>All setting tree items, depth first (for tests and Expand/Collapse All).</summary>
    internal IEnumerable<TreeViewItem> AllItems() => _nodes.Values.Select(n => n.Item!).Where(i => i is not null);
    internal int SettingCount => _nodes.Count;
    internal CheckBox? CheckBoxOf(string id) => _nodes.TryGetValue(id, out var n) ? n.Box : null;
    internal TreeViewItem? ItemOf(string id) => _nodes.TryGetValue(id, out var n) ? n.Item : null;

    internal void ExpandAll(bool expand)
    {
        foreach (var item in AllItems()) item.IsExpanded = expand;
    }

    /// <summary>A setting reads true only if it and all its ancestors are on (LiveSplit's rule).</summary>
    private bool Effective(SettingNode n) =>
        n.Value && (n.Parent is null || !_nodes.TryGetValue(n.Parent, out var p) || Effective(p));

    /// <summary>Dims settings that are on but inactive because an ancestor is off; they stay visible and editable.</summary>
    private void UpdateEffectiveStates()
    {
        foreach (var n in _nodes.Values)
        {
            if (n.Box is null) continue;
            bool inactive = !Effective(n) && (n.Value || n.Parent is not null && _nodes.TryGetValue(n.Parent, out var p) && !Effective(p));
            n.Box.Opacity = inactive ? 0.55 : 1;
            string tip = (n.ToolTip is { Length: > 0 } t ? t + "\n" : "") + $"({n.Id})";
            if (inactive) tip += "\nInactive: a parent setting is off.";
            ToolTip.SetTip(n.Box, tip);
        }
    }

    /// <summary>
    /// Builds the nested settings tree from the running script. Children are added to each item's Items collection
    /// (not a plain list as ItemsSource, which the TreeView would not observe), so every level appears with an
    /// expander. Expansion is independent of the checkboxes; expansion state and scroll position survive reloads.
    /// </summary>
    internal async Task ReloadSettingsAsync()
    {
        var (response, error) = await _app.AutosplitterSettingsAsync();
        var expanded = _nodes.Values.Where(n => n.Item?.IsExpanded == true).Select(n => n.Id).ToHashSet();
        bool firstBuild = _nodes.Count == 0;
        var scroll = _tree.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
        var offset = scroll?.Offset ?? default;

        _basic.Children.Clear();
        if (error is not null) _status.Text = error;
        _nodes.Clear();
        _tree.Items.Clear();
        _wasm.Children.Clear();
        bool wasm = (string?)response?["kind"] == "wasm";
        _wasm.IsVisible = wasm;
        _tree.IsVisible = _treeTools.IsVisible = !wasm;
        if (response is null) return;
        if (wasm)
        {
            BuildWasmSettings(response);
            await RefreshDiagnosticsAsync();
            return;
        }
        foreach (var b in response["basic"]?.AsArray() ?? [])
        {
            string id = (string)b!;
            var box = new CheckBox { Content = $"Automatic {id}", IsChecked = true };
            box.IsCheckedChanged += (_, _) => Apply(id, box.IsChecked == true);
            _basic.Children.Add(box);
        }

        var order = new List<SettingNode>();
        foreach (var node in response["settings"]?.AsArray() ?? [])
        {
            var x = node!.AsObject();
            var n = new SettingNode((string)x["id"]!, (string?)x["label"] is { Length: > 0 } l ? l : (string)x["id"]!, (string?)x["parent"], (string?)x["toolTip"])
            {
                Value = (bool?)x["value"] == true,
            };
            _nodes[n.Id] = n;
            order.Add(n);
        }
        foreach (var n in order)
        {
            var box = new CheckBox { Content = n.Label, IsChecked = n.Value };
            box.IsCheckedChanged += (_, _) =>
            {
                n.Value = box.IsChecked == true;
                UpdateEffectiveStates();
                Apply(n.Id, n.Value);
            };
            n.Box = box;
            n.Item = new TreeViewItem { Header = box, IsExpanded = firstBuild ? n.Parent is null : expanded.Contains(n.Id) };
        }
        foreach (var n in order)
        {
            if (n.Parent is not null && _nodes.TryGetValue(n.Parent, out var parent)) parent.Item!.Items.Add(n.Item);
            else _tree.Items.Add(n.Item);
        }
        UpdateEffectiveStates();
        if (scroll is not null && !firstBuild)
            Dispatcher.UIThread.Post(() =>
            {
                if (_tree.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault() is { } sv) sv.Offset = offset;
            }, DispatcherPriority.Loaded);
    }

    /// <summary>Number of WebAssembly setting controls (titles excluded), for tests.</summary>
    internal int WasmSettingCount => _wasm.Children.OfType<Control>().Count(c => c.Tag is string);
    internal Control? WasmControl(string key) => _wasm.Children.OfType<Control>().FirstOrDefault(c => c.Tag as string == key);

    /// <summary>The module's own settings: titles, checkboxes, choices, text inputs and file selections.</summary>
    private void BuildWasmSettings(System.Text.Json.Nodes.JsonObject response)
    {
        var widgets = response["widgets"]?.AsArray() ?? [];
        _wasm.Children.Add(new TextBlock
        {
            Text = widgets.Count == 0 ? "This autosplitter has not declared any settings (yet)." : "Settings (apply immediately, remembered per autosplitter):",
        });
        foreach (var node in widgets)
        {
            var w = node!.AsObject();
            string key = (string)w["key"]!, label = (string?)w["description"] ?? key, kind = (string?)w["kind"] ?? "";
            Control control;
            switch (kind)
            {
                case "title":
                    int level = (int?)w["headingLevel"] ?? 0;
                    _wasm.Children.Add(new TextBlock
                    {
                        Text = label, FontWeight = Avalonia.Media.FontWeight.Bold, FontSize = Math.Max(12, 18 - 2 * level),
                        Margin = new Thickness(level * 12, 6, 0, 0),
                    });
                    continue;
                case "bool":
                    var box = new CheckBox { Content = label, IsChecked = (bool?)w["value"] == true };
                    box.IsCheckedChanged += async (_, _) => await ApplyWasm(key, box.IsChecked == true);
                    control = box;
                    break;
                case "choice":
                    var options = w["options"]?.AsArray().Select(o => ((string)o!["key"]!, (string?)o["description"] ?? (string)o["key"]!)).ToList() ?? [];
                    var combo = new ComboBox { ItemsSource = options.Select(o => o.Item2).ToList(), MinWidth = 200 };
                    combo.SelectedIndex = options.FindIndex(o => o.Item1 == (string?)w["value"]);
                    combo.SelectionChanged += async (_, _) =>
                    {
                        if (combo.SelectedIndex >= 0) await ApplyWasm(key, options[combo.SelectedIndex].Item1);
                    };
                    control = Row(label, combo);
                    break;
                case "text":
                    var text = new TextBox { Text = (string?)w["value"] ?? "", MinWidth = 240 };
                    text.LostFocus += async (_, _) => await ApplyWasm(key, text.Text ?? "");
                    text.KeyDown += async (_, e) => { if (e.Key == Avalonia.Input.Key.Enter) await ApplyWasm(key, text.Text ?? ""); };
                    control = Row(label, text);
                    break;
                case "file":
                    string? current = LinuxSplit.Wasm.WasiPath.ToNative((string?)w["value"]) ?? (string?)w["value"];
                    var shown = new TextBlock { Text = string.IsNullOrEmpty(current) ? "(none)" : current, VerticalAlignment = VerticalAlignment.Center };
                    var choose = new Button { Content = "Choose…" };
                    var patterns = w["filters"]?.AsArray().Select(f => (string?)f!["pattern"]).OfType<string>()
                        .SelectMany(p => p.Split(' ', StringSplitOptions.RemoveEmptyEntries)).ToList() ?? [];
                    choose.Click += async (_, _) =>
                    {
                        var files = await OwnerWindow.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
                        {
                            Title = label,
                            FileTypeFilter = patterns.Count > 0 ? [new FilePickerFileType(label) { Patterns = patterns }, FilePickerFileTypes.All] : null,
                        });
                        if (files.Count > 0 && files[0].TryGetLocalPath() is { } chosen) await ApplyWasm(key, chosen, filePath: true);
                    };
                    control = Row(label, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { choose, shown } });
                    break;
                default:
                    continue;
            }
            if ((string?)w["tooltip"] is { Length: > 0 } tip) ToolTip.SetTip(control, tip);
            control.Tag = key;
            _wasm.Children.Add(control);
        }
    }

    private static Control Row(string label, Control input) => new StackPanel
    {
        Orientation = Orientation.Horizontal, Spacing = 8,
        Children = { new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center }, input },
    };

    private async Task ApplyWasm(string key, System.Text.Json.Nodes.JsonNode value, bool filePath = false)
    {
        if (await _app.SetWasmSettingAsync(key, value, filePath) is { } error) _status.Text = error;
        if (filePath) await ReloadSettingsAsync();
    }

    private async Task RefreshDiagnosticsAsync()
    {
        var status = await _app.AutosplitterStatusAsync();
        if (status is null) { _diagnostics.Text = ""; return; }
        var processes = status["processes"]?.AsArray().Select(p => $"{p!["name"]} (PID {p["pid"]})").ToList() ?? [];
        var variables = _app.AutosplitterVariables;
        _diagnostics.Text =
            $"WebAssembly runtime: tick rate {(double?)status["tickRate"]:0.##} Hz; memory {(long?)status["memoryBytes"] / 1024} KiB of " +
            $"{(long?)status["memoryLimit"] / (1024 * 1024)} MiB; {status["handles"]} handles; updates limited to {(double?)status["callLimitMs"] / 1000:0.#} s; " +
            $"files: {((bool?)status["fileAccess"] == true ? "read-only, all" : status["readableDirs"]?.AsArray().Count > 0 ? "chosen files only" : "none")}" +
            ((bool?)status["usesWasi"] == true ? "; uses WASI" : "") +
            ((bool?)status["opensFiles"] == true && (bool?)status["fileAccess"] != true ? " (can open files: allow file access if it does not work)" : "") +
            $"\nAttached: {(processes.Count == 0 ? "none" : string.Join(", ", processes))}" +
            (variables.Count > 0 ? "\nVariables: " + string.Join(", ", variables.Take(12).Select(kv => $"{kv.Key} = {kv.Value}")) : "");
    }

    private async void Apply(string id, bool value)
    {
        if (await _app.SetAutosplitterSettingAsync(id, value) is { } error) _status.Text = error;
    }
}

/// <summary>The autosplitter panel in its own window (also embedded in Autosplitter Mode).</summary>
public sealed class AutosplitterWindow : Window
{
    internal AutosplitterPanel Panel { get; }

    public AutosplitterWindow(AppController app, string? scriptPath = null)
    {
        Title = "Autosplitter Settings";
        Width = 720;
        Height = 820;
        MinWidth = 520;
        MinHeight = 480;
        Icon = Branding.WindowIcon();
        Panel = new AutosplitterPanel(app, scriptPath);
        Content = new DockPanel
        {
            Children =
            {
                Ui.Docked(Ui.Header("Autosplitter Settings", app.Settings.Run.Game.Length > 0 ? $"{app.Settings.Run.Game} · {app.Settings.Run.Category}" : null), Avalonia.Controls.Dock.Top),
                new Border { Padding = new Thickness(16), Child = Panel },
            },
        };
    }

    internal Task ReloadSettingsAsync() => Panel.ReloadSettingsAsync();
    internal IEnumerable<TreeViewItem> AllItems() => Panel.AllItems();
    internal int SettingCount => Panel.SettingCount;
    internal CheckBox? CheckBoxOf(string id) => Panel.CheckBoxOf(id);
    internal TreeViewItem? ItemOf(string id) => Panel.ItemOf(id);
    internal void ExpandAll(bool expand) => Panel.ExpandAll(expand);
    internal int WasmSettingCount => Panel.WasmSettingCount;
    internal Control? WasmControl(string key) => Panel.WasmControl(key);
    internal Button StopButton => Panel.StopButton;
}