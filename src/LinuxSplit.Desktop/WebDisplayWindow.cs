using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using LinuxSplit.Configuration;
using LinuxSplit.Web;

namespace LinuxSplit.Desktop;

/// <summary>
/// Web Displays: the embedded display server (start/stop, port, LAN opt-in) and browser displays (OBS overlays,
/// second monitors, phones). Display URLs are read-only; they never control the timer.
/// </summary>
public sealed class WebDisplayWindow : Window
{
    private readonly AppController _app;
    private readonly TextBlock _serverStatus = new() { VerticalAlignment = VerticalAlignment.Center, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
    internal Button StartStop { get; } = new();
    internal NumericUpDown Port { get; } = new() { Minimum = 1024, Maximum = 65534, Increment = 1, FormatString = "0", Width = 130 };
    internal CheckBox Lan { get; } = new() { Content = "Allow other devices on my network (LAN)" };
    internal ListBox List { get; } = new() { MinHeight = 180 };
    internal TextBox DisplayName { get; } = new();
    internal ComboBox LayoutChoice { get; } = new() { MinWidth = 260 };
    internal NumericUpDown DisplayWidth { get; } = new() { Minimum = 0, Maximum = 7680, Increment = 10, FormatString = "0" };
    internal NumericUpDown DisplayHeight { get; } = new() { Minimum = 0, Maximum = 4320, Increment = 10, FormatString = "0" };
    internal NumericUpDown Scale { get; } = new() { Minimum = 0.25m, Maximum = 4, Increment = 0.25m, FormatString = "0.##" };
    internal CheckBox Transparent { get; } = new() { Content = "Transparent background (OBS overlay)" };
    internal ComboBox Fps { get; } = new() { ItemsSource = new[] { "60 FPS", "30 FPS", "15 FPS", "Seconds only" } };
    internal TextBox Font { get; } = new() { PlaceholderText = "Layout font" };
    internal CheckBox DisplayEnabled { get; } = new() { Content = "Enabled" };
    /// <summary>The selected display's real URL (with its access token); shown masked in <see cref="UrlShown"/>.</summary>
    internal TextBox Url { get; } = new() { IsReadOnly = true, IsVisible = false };
    internal TextBox UrlShown { get; } = new() { IsReadOnly = true, FontFamily = Branding.MonoFont, FontSize = 12 };
    private bool _revealToken;
    private readonly Border _serverBadge = Ui.StatusBadge(null, "Stopped");
    private readonly TextBlock _access = new TextBlock { TextWrapping = Avalonia.Media.TextWrapping.Wrap }.Classes("muted");
    private readonly Panel _listHost = new();
    private Control? _empty;
    private readonly TextBlock _report = new TextBlock { TextWrapping = Avalonia.Media.TextWrapping.Wrap }.Classes("muted");
    private readonly StackPanel _details = new() { Spacing = 8 };
    private List<(string Spec, string Label)> _layouts = [];
    private bool _loading;

    public WebDisplayWindow(AppController app)
    {
        _app = app;
        Title = "Web Displays";
        Width = 860;
        Height = 680;
        MinWidth = 640;
        MinHeight = 480;
        Icon = Branding.WindowIcon();
        Port.Value = app.Settings.Web.Port;
        Lan.IsChecked = app.Settings.Web.AllowLan;
        StartStop.Click += (_, _) => ToggleServer();
        Port.ValueChanged += (_, _) => { if (!_loading) ApplyServerConfig(); };
        Lan.IsCheckedChanged += async (_, _) =>
        {
            if (_loading) return;
            if (Lan.IsChecked == true && !await Dialogs.Ask(this, "Allow LAN access?",
                    "Displays will be reachable from other devices on your network (for a second streaming PC or a phone). " +
                    "Anyone on the network who has a display URL can see your timer, but cannot control it.\n\n" +
                    "LinuXSplit does not change your firewall or router; the service is not exposed to the internet unless you forward the port yourself.",
                    "Allow LAN", "Cancel"))
            {
                _loading = true;
                Lan.IsChecked = false;
                _loading = false;
                return;
            }
            ApplyServerConfig();
        };

        var add = Ui.Primary("New display");
        ToolTip.SetTip(add, "Add a browser display (for an OBS Browser Source)");
        add.Click += (_, _) => AddDisplay();
        var duplicate = new Button { Content = "Duplicate" };
        ToolTip.SetTip(duplicate, "A copy of the selected display with its own URL");
        duplicate.Click += (_, _) =>
        {
            if (Selected() is not { } src) return;
            var d = app.AddDisplay(src.Name + " copy", src.Layout);
            app.UpdateDisplay(d.Id, c =>
            {
                c.Width = src.Width; c.Height = src.Height; c.Scale = src.Scale; c.Transparent = src.Transparent;
                c.Fps = src.Fps; c.FontFamily = src.FontFamily; c.Enabled = src.Enabled;
            });
            RefreshList(d.Id);
        };
        var remove = Ui.DangerButton("Remove…");
        remove.Click += async (_, _) =>
        {
            if (Selected() is not { } d) return;
            if (!await Dialogs.Ask(this, "Remove display?", $"Remove \"{d.Name}\"? Its URL stops working and OBS sources using it show nothing.", "Remove", "Cancel")) return;
            app.RemoveDisplay(d.Id);
            RefreshList(null);
        };
        var copy = new Button { Content = "Copy URL" };
        copy.Click += async (_, _) => { if (Clipboard is { } c && Url.Text is { Length: > 0 } u) await c.SetTextAsync(u); };
        var show = new Button { Content = "Show" }.Classes("tool");
        ToolTip.SetTip(show, "Show the access token in the URL (hidden so it does not appear in screenshots or streams)");
        show.Click += (_, _) => { _revealToken = !_revealToken; show.Content = _revealToken ? "Hide" : "Show"; ShowUrl(); };
        var open = new Button { Content = "Open in browser" };
        open.Click += (_, _) => OpenBrowser();
        var regenerate = new Button { Content = "New URL…" };
        ToolTip.SetTip(regenerate, "Revokes the current URL (connected displays disconnect).");
        regenerate.Click += async (_, _) =>
        {
            if (Selected() is null) return;
            if (!await Dialogs.Ask(this, "New URL?", "The current URL stops working; displays using it disconnect until you paste the new URL into OBS.", "Replace URL", "Cancel")) return;
            Edit(d => d.Token = WebDisplay.NewToken());
        };
        var customize = new Button { Content = "Copy layout for editing" };
        ToolTip.SetTip(customize, "Saves a built-in web layout as your own layout (Layout Editor) and uses it here.");
        customize.Click += (_, _) =>
        {
            if (Selected() is { Layout: var spec } && spec.StartsWith("builtin:", StringComparison.Ordinal) && app.CopyBuiltinLayout(spec[8..]) is { } name)
            {
                Edit(d => d.Layout = "layout:" + name);
                LoadDetails();
            }
        };
        var importTheme = new Button { Content = "Import theme…" };
        importTheme.Click += async (_, _) => await ImportTheme();
        foreach (var (control, name) in new (Control, string)[] { (List, "Web displays"), (UrlShown, "Display URL (token hidden)"), (Port, "Port") })
            Avalonia.Automation.AutomationProperties.SetName(control, name);

        foreach (var c in new Control[] { DisplayName, DisplayWidth, DisplayHeight, Scale, Font })
            c.LostFocus += (_, _) => SaveDetails();
        LayoutChoice.SelectionChanged += (_, _) => SaveDetails();
        Fps.SelectionChanged += (_, _) => SaveDetails();
        Transparent.IsCheckedChanged += (_, _) => SaveDetails();
        DisplayEnabled.IsCheckedChanged += (_, _) => SaveDetails();
        List.SelectionChanged += (_, _) => LoadDetails();

        _details.Spacing = Ui.Space.Section;
        _details.Children.AddRange(
        [
            Ui.Panel(new StackPanel
            {
                Spacing = Ui.Space.M,
                Children =
                {
                    new DockPanel { Children = { Dock(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(6, 0, 0, 0), Children = { show, copy, open } }), UrlShown } },
                    Url,
                    _access,
                    new WrapPanel { ItemSpacing = 6, LineSpacing = 6, Children = { regenerate } },
                },
            }, "Address for OBS"),
            Ui.Panel(new StackPanel
            {
                Spacing = Ui.Space.Form,
                Children =
                {
                    Dialogs.Form([
                        ("Name", DisplayName), ("Layout", LayoutChoice), ("Width (0 = window)", DisplayWidth), ("Height (0 = window)", DisplayHeight),
                        ("Scale", Scale), ("Update rate", Fps), ("Font", Font),
                    ]),
                    Transparent, DisplayEnabled,
                    new WrapPanel { ItemSpacing = 6, LineSpacing = 6, Children = { customize, importTheme } },
                    _report,
                },
            }, "Display"),
            new Expander
            {
                Header = "Connection instructions (OBS, second streaming PC)", HorizontalAlignment = HorizontalAlignment.Stretch,
                Content = new StackPanel
                {
                    Spacing = 6,
                    Children =
                    {
                        Ui.MutedText("OBS on this PC: Sources → + → Browser, paste the URL, set the display's width and height, tick nothing else. Use a transparent display for overlays."),
                        Ui.MutedText("Second streaming PC: allow LAN above, then use the LAN URL on the streaming PC. The gaming PC keeps autosplitting and timing; the streaming PC only shows it."),
                        Ui.MutedText("Displays reconnect on their own and show \"Disconnected\" (with the timer stopped) while LinuXSplit is unreachable. LinuXSplit never changes your firewall; Settings → Web Displays shows the command for your firewall."),
                    },
                },
            },
        ]);

        var serverBar = new StackPanel
        {
            Spacing = Ui.Space.L,
            Children =
            {
                new DockPanel { Children = { Dock(_serverBadge, Avalonia.Controls.Dock.Left), _serverStatus } },
                new WrapPanel
                {
                    ItemSpacing = 8, LineSpacing = 6,
                    Children = { new TextBlock { Text = "Port", VerticalAlignment = VerticalAlignment.Center }, Port, Lan, StartStop },
                },
            },
        };
        _serverBadge.Margin = new Thickness(0, 0, 10, 0);
        _listHost.Children.Add(List);
        var left = Ui.Panel(new DockPanel
        {
            Children = { Dock(new WrapPanel { ItemSpacing = 6, LineSpacing = 6, Margin = new Thickness(0, 10, 0, 0), Children = { add, duplicate, remove } }, Avalonia.Controls.Dock.Bottom), _listHost },
        }, "Displays");
        left.Width = 270;
        Content = new DockPanel
        {
            Children =
            {
                Dock(Ui.Panel(serverBar, "Server"), Avalonia.Controls.Dock.Top),
                Dock(left, Avalonia.Controls.Dock.Left),
                new ScrollViewer { Margin = new Thickness(Ui.Space.Section, 0, 0, 0), Content = _details },
            },
        };
        ((DockPanel)Content).Children[0].Margin = new Thickness(0, 0, 0, Ui.Space.Section);
        RefreshList(null);
        RefreshServer();
        var timer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => RefreshServer());
        timer.Start();
        Closed += (_, _) => timer.Stop();
    }

    private void AddDisplay()
    {
        var d = _app.AddDisplay($"Display {_app.Settings.Web.Displays.Count + 1}", "builtin:classic");
        RefreshList(d.Id);
    }

    /// <summary>The URL as shown: the access token is masked unless the user chose Show.</summary>
    private void ShowUrl()
    {
        string url = Url.Text ?? "";
        if (!_revealToken && Selected() is { Token.Length: > 0 } d) url = url.Replace(d.Token, new string('•', 8));
        UrlShown.Text = url;
    }

    private static Control Dock(Control c, Avalonia.Controls.Dock dock = Avalonia.Controls.Dock.Right)
    {
        DockPanel.SetDock(c, dock);
        return c;
    }

    internal WebDisplay? Selected() =>
        List.SelectedIndex >= 0 && List.SelectedIndex < _app.Settings.Web.Displays.Count ? _app.Settings.Web.Displays[List.SelectedIndex] : null;

    internal void RefreshList(string? selectId)
    {
        _loading = true;
        var displays = _app.Settings.Web.Displays;
        string? keep = selectId ?? Selected()?.Id;
        List.ItemsSource = displays.Select(d => $"{(d.Enabled ? "●" : "○")} {d.Name}").ToList();
        int index = displays.FindIndex(d => d.Id == keep);
        List.SelectedIndex = index >= 0 ? index : displays.Count > 0 ? 0 : -1;
        if (displays.Count == 0 && _empty is null)
        {
            _empty = Ui.EmptyState("Overlay", "No web displays yet", "A display shows the timer in OBS or a browser, on this PC or a second streaming PC. Add one with New display.");
            _listHost.Children.Add(_empty);
        }
        if (_empty is not null) _empty.IsVisible = displays.Count == 0;
        List.IsVisible = displays.Count > 0;
        _loading = false;
        LoadDetails();
    }

    internal void RefreshServer()
    {
        var s = _app.WebServer;
        StartStop.Content = s.Running ? "Stop server" : "Start server";
        StartStop.Classes.Set("primary", !s.Running);
        _serverStatus.Text = s.Running
            ? $"{(s.Lan ? "This computer and the local network (LAN)" : "This computer only")}, port {s.Port} · {s.ClientCount} display connection(s)"
            : s.LastError is { } e ? e : "Displays are offline until the server runs.";
        _serverStatus.Foreground = s.LastError is not null && !s.Running ? Ui.Error : Ui.Secondary;
        var (kind, word) = s.Running ? (Ui.Kind.Success, "Running") : s.LastError is null ? ((Ui.Kind?)null, "Stopped") : (Ui.Kind.Error, "Error");
        if (_serverBadge.Child is TextBlock t && t.Text != word)
        {
            t.Text = word;
            foreach (var k in new[] { "ok", "warn", "bad", "info", "neutral" }) _serverBadge.Classes.Remove(k);
            _serverBadge.Classes.Add(kind switch { Ui.Kind.Success => "ok", Ui.Kind.Error => "bad", _ => "neutral" });
        }
        if (Selected() is { } d)
        {
            if (Url.Text != UrlFor(d)) Url.Text = UrlFor(d);
            ShowUrl();
            _access.Text = (_app.Settings.Web.AllowLan ? "Reachable from this computer and your local network" : "Reachable from this computer only") +
                           " · read-only: displays show the timer and cannot control it" + (d.Enabled ? "" : " · this display is disabled");
        }
    }

    private string UrlFor(WebDisplay d)
    {
        string local = _app.WebServer.DisplayUrl(d);
        if (!_app.Settings.Web.AllowLan) return local;
        var lan = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses).Select(a => a.Address)
            .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a));
        return lan is null ? local : _app.WebServer.DisplayUrl(d, lan.ToString());
    }

    private void ToggleServer()
    {
        if (_app.WebServer.Running) _app.StopWebServer();
        else if (_app.StartWebServer() is { } error) _serverStatus.Text = error;
        RefreshServer();
    }

    private void ApplyServerConfig()
    {
        if (_app.ConfigureWebServer((int)(Port.Value ?? 27455), Lan.IsChecked == true) is { } error) _serverStatus.Text = error;
        RefreshServer();
    }

    private void LoadLayoutChoices()
    {
        _layouts =
        [
            ("active", "The timer's current layout"),
            .. _app.Store.ListLayouts().Select(n => ("layout:" + n, "Layout: " + n)),
            .. BuiltinWebLayouts.All.Select(b => ("builtin:" + b.Id, "Split Ring: " + b.Name)),
            .. _app.WebServer.Themes.List().Select(t => ("theme:" + t.Id, "Theme: " + t.Name)),
        ];
        LayoutChoice.ItemsSource = _layouts.Select(l => l.Label).ToList();
    }

    private void LoadDetails()
    {
        if (_loading) return;
        _loading = true;
        var d = Selected();
        _details.IsEnabled = d is not null;
        _details.IsVisible = d is not null;
        LoadLayoutChoices();
        if (d is not null)
        {
            DisplayName.Text = d.Name;
            int i = _layouts.FindIndex(l => l.Spec == d.Layout);
            if (i < 0) { _layouts.Add((d.Layout, d.Layout + " (missing)")); LayoutChoice.ItemsSource = _layouts.Select(l => l.Label).ToList(); i = _layouts.Count - 1; }
            LayoutChoice.SelectedIndex = i;
            DisplayWidth.Value = d.Width;
            DisplayHeight.Value = d.Height;
            Scale.Value = (decimal)d.Scale;
            Fps.SelectedIndex = Array.IndexOf(WebDisplay.FpsChoices, d.Fps) is var f and >= 0 ? f : 1;
            Font.Text = d.FontFamily;
            Transparent.IsChecked = d.Transparent;
            DisplayEnabled.IsChecked = d.Enabled;
            Url.Text = UrlFor(d);
            ShowUrl();
            var report = _app.DisplayReport(d);
            _report.Text = report.Count == 0 ? "Renders like the desktop timer." : "Compatibility:\n• " + string.Join("\n• ", report);
        }
        _loading = false;
    }

    private void Edit(Action<WebDisplay> edit)
    {
        if (Selected() is not { } d) return;
        _app.UpdateDisplay(d.Id, edit);
        RefreshList(d.Id);
    }

    internal void SaveDetails()
    {
        if (_loading || Selected() is null) return;
        Edit(d =>
        {
            d.Name = string.IsNullOrWhiteSpace(DisplayName.Text) ? "Display" : DisplayName.Text.Trim();
            if (LayoutChoice.SelectedIndex >= 0 && LayoutChoice.SelectedIndex < _layouts.Count) d.Layout = _layouts[LayoutChoice.SelectedIndex].Spec;
            d.Width = (int)(DisplayWidth.Value ?? 0);
            d.Height = (int)(DisplayHeight.Value ?? 0);
            d.Scale = (double)(Scale.Value ?? 1);
            d.Fps = Fps.SelectedIndex >= 0 ? WebDisplay.FpsChoices[Fps.SelectedIndex] : 30;
            d.FontFamily = Font.Text?.Trim() ?? "";
            d.Transparent = Transparent.IsChecked == true;
            d.Enabled = DisplayEnabled.IsChecked == true;
        });
    }

    private void OpenBrowser()
    {
        if (Url.Text is not { Length: > 0 } url) return;
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { _report.Text = "Could not open a browser: " + ex.Message; }
    }

    private async Task ImportTheme()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Import a web theme (.zip with manifest.json)",
            FileTypeFilter = [new FilePickerFileType("LinuXSplit web theme") { Patterns = ["*.zip"] }],
        });
        if (files.Count == 0 || files[0].TryGetLocalPath() is not { } path) return;
        try
        {
            var theme = _app.WebServer.Themes.Import(path, backup: true); // replacing a theme with the same name keeps a backup
            _app.AddLog($"web: theme \"{theme.Name}\" imported");
            if (Selected() is not null) Edit(d => d.Layout = "theme:" + theme.Id);
        }
        catch (Exception ex) when (ex is ThemePackageException or IOException or InvalidDataException)
        {
            _report.Text = "Theme not imported: " + ex.Message;
        }
    }
}
