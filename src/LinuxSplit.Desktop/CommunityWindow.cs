using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using LinuxSplit.Community;

namespace LinuxSplit.Desktop;

/// <summary>
/// Community Content (Phase 12, optional): browse community indexes the user added, filter by type, game, category
/// and state, see details, licence, compatibility and previews, and install or update with explicit approval.
/// Indexes are downloaded only on Refresh; the last copy is browsable offline. Installing goes through the existing
/// package validators, makes backups and never activates anything.
/// </summary>
public sealed class CommunityWindow : Window
{
    private readonly AppController _app;
    private readonly List<IndexResult> _results = [];
    private List<CatalogItem> _all = [];
    private List<CatalogItem> _shown = [];
    private CatalogItem? _selected;
    private CancellationTokenSource? _busy, _previewLoad;

    internal TextBox Search { get; } = new() { PlaceholderText = "Search name, game, author, tags…" };
    internal ComboBox TypeFilter { get; } = new() { ItemsSource = new[] { "All types", "Visual autosplitters", "Web themes", "Timer layouts" }, SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
    internal ComboBox GameFilter { get; } = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    internal ComboBox CategoryFilter { get; } = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    internal ComboBox StateFilter { get; } = new() { ItemsSource = new[] { "Any state", "Installed", "Updates available", "Not installed", "Incompatible" }, SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
    internal StackPanel List { get; } = new() { Spacing = 6 };
    internal TextBlock Status { get; } = new TextBlock { TextWrapping = TextWrapping.Wrap }.Classes("muted");
    internal Border Banner { get; } = new Border { IsVisible = false }.Classes("note");
    internal TextBlock BannerText { get; } = new() { TextWrapping = TextWrapping.Wrap };
    internal Button Refresh { get; } = Ui.SecondaryButton("Refresh");
    internal Button InstallButton { get; } = Ui.Primary("Install");
    internal Button RollbackButton { get; } = Ui.SecondaryButton("Roll back");
    internal Button CancelButton { get; } = Ui.SecondaryButton("Cancel");
    internal ProgressBar Progress { get; } = new() { IsVisible = false, Minimum = 0, Maximum = 1, Height = 6 };
    internal TextBlock ActionStatus { get; } = new() { TextWrapping = TextWrapping.Wrap };
    internal IReadOnlyList<CatalogItem> Shown => _shown;
    internal CatalogItem? Selected => _selected;

    private readonly StackPanel _details = new() { Spacing = 10 };
    private readonly Border _detailsEmpty = new() { Child = new TextBlock { Text = "Select an item to see its details.", TextWrapping = TextWrapping.Wrap }.Classes("muted") };
    private readonly StackPanel _emptyList = new() { Spacing = 10, Margin = new Thickness(4) };
    private readonly Image _preview = new() { MaxHeight = 220, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBlock _previewNote = new TextBlock { TextWrapping = TextWrapping.Wrap }.Classes("muted");
    private bool _filling;

    /// <summary>Headless tests: answers the install approval without a dialog ("install", "update", "copy" or null = cancel).</summary>
    internal static Func<InstallPlan, string?>? AutoApprove { get; set; }

    public CommunityWindow(AppController app)
    {
        _app = app;
        Title = "Community Content";
        Width = 1180;
        Height = 780;
        MinWidth = 860;
        MinHeight = 520;
        Icon = Branding.WindowIcon();

        Refresh.Click += async (_, _) => await LoadAsync(refresh: true);
        ToolTip.SetTip(Refresh, "Download the latest version of every index source. Nothing is downloaded otherwise.");
        var sources = Ui.SecondaryButton("Sources…");
        sources.Click += async (_, _) => await SourcesAsync();
        Search.TextChanged += (_, _) => Filter();
        TypeFilter.SelectionChanged += (_, _) => Filter();
        StateFilter.SelectionChanged += (_, _) => Filter();
        GameFilter.SelectionChanged += (_, _) => { if (!_filling) { FillCategories(); Filter(); } };
        CategoryFilter.SelectionChanged += (_, _) => { if (!_filling) Filter(); };
        InstallButton.Click += async (_, _) => { if (_selected is { } s) await InstallAsync(s); };
        RollbackButton.Click += async (_, _) => await RollbackAsync();
        CancelButton.Click += (_, _) => _busy?.Cancel();
        CancelButton.IsVisible = false;
        Banner.Child = BannerText;

        var left = Ui.Panel(new DockPanel
        {
            Children =
            {
                Ui.Docked(new StackPanel
                {
                    Spacing = 8, Margin = new Thickness(0, 0, 0, 10),
                    Children = { Search, TypeFilter, GameFilter, CategoryFilter, StateFilter },
                }, Dock.Top),
                new ScrollViewer { Content = new Panel { Children = { List, _emptyList } } },
            },
        }, "Content");

        var actions = new WrapPanel { ItemSpacing = 8, LineSpacing = 8, Children = { InstallButton, RollbackButton, CancelButton } };
        var right = Ui.Panel(new ScrollViewer
        {
            Content = new StackPanel
            {
                Margin = new Thickness(0, 0, 14, 0), Spacing = 10,
                Children = { new Panel { Children = { _details, _detailsEmpty } }, actions, Progress, ActionStatus, TrustNote() },
            },
        }, "Details");

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("380,6,*") };
        grid.Children.Add(left);
        grid.Children.Add(new GridSplitter { Background = Brushes.Transparent, [Grid.ColumnProperty] = 1 });
        Grid.SetColumn(right, 2);
        grid.Children.Add(right);

        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        top.Children.Add(Ui.Docked(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { sources, Refresh } }, Dock.Right));
        top.Children.Add(new StackPanel { Spacing = 6, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0), Children = { Status } });

        Content = new DockPanel
        {
            Children =
            {
                Ui.Docked(Ui.Header("Community Content", "visual autosplitters, web themes and layouts"), Dock.Top),
                new DockPanel
                {
                    Margin = new Thickness(16),
                    Children = { Ui.Docked(top, Dock.Top), Ui.Docked(Banner, Dock.Top), grid },
                },
            },
        };
        Banner.Margin = new Thickness(0, 0, 0, 12);
        ShowDetails(null);
        Opened += async (_, _) => await LoadAsync(refresh: false);
        Closed += (_, _) => { _busy?.Cancel(); _previewLoad?.Cancel(); };
    }

    private static Border TrustNote() => new Border
    {
        Child = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Text = "Community content is made by other people. LinuXSplit checks every download against the index's SHA-256 checksum and validates it " +
                   "like a local import (file types, paths, sizes, formats), but it cannot check that content works well or that its author is trustworthy. " +
                   "Installing never runs a program: visual autosplitters are rules and images and are never activated automatically; web themes only run in " +
                   "the display's browser sandbox with read-only timer data and no network; layouts are settings. Updates make a backup first.",
        }.Classes("muted"),
    }.Classes("note");

    // ---------------- Loading ----------------

    internal async Task LoadAsync(bool refresh)
    {
        var sources = _app.CommunitySources();
        _results.Clear();
        if (sources.Count == 0)
        {
            _all = [];
            Status.Text = "Community content is off: no index source has been added.";
            SetBanner(null);
            Filter();
            return;
        }
        Refresh.IsEnabled = false;
        Status.Text = refresh ? "Downloading indexes…" : "Loading…";
        try
        {
            foreach (var s in sources)
                _results.Add(await Task.Run(() => _app.Community.LoadAsync(s, refresh)));
        }
        finally { Refresh.IsEnabled = true; }
        Rebuild();
        int entries = _results.Sum(r => r.Index?.Entries.Count ?? 0);
        var cached = _results.Where(r => r.FromCache && r.Index is not null).ToList();
        Status.Text = $"{entries} item(s) from {_results.Count(r => r.Index is not null)} of {_results.Count} index source(s)." +
                      (cached.Count > 0 && cached.Min(r => r.FetchedUtc) is { } t ? $" Cached copy from {t.ToLocalTime():g}." : "");
        var errors = _results.Where(r => r.Error is not null).Select(r => $"{r.Source.DisplayName}: {r.Error}").ToList();
        var warnings = _results.Where(r => r.Index is not null).SelectMany(r => r.Index!.Warnings.Take(3).Select(w => $"{r.Source.DisplayName}: {w}")).ToList();
        if (errors.Count > 0 && refresh && cached.Count > 0) errors.Insert(0, "Offline or unavailable — showing the cached index. Everything installed keeps working.");
        SetBanner(errors.Count + warnings.Count == 0 ? null : string.Join("\n", errors.Concat(warnings)), errors.Count > 0);
    }

    private void SetBanner(string? text, bool warning = false)
    {
        Banner.IsVisible = text is not null;
        BannerText.Text = text ?? "";
        BannerText.Foreground = warning ? Ui.Warning : Ui.Secondary;
    }

    /// <summary>Recomputes every entry's state (after loading, installing or rolling back).</summary>
    private void Rebuild()
    {
        var installer = _app.CommunityInstaller;
        _all = [.. _results.Where(r => r.Index is not null).SelectMany(r => r.Index!.Entries.Select(e =>
        {
            var (state, record) = installer.StateOf(r.Source, e);
            return new CatalogItem(r.Source, e, state, record);
        }))];
        _filling = true;
        string game = GameFilter.SelectedItem as string ?? "";
        var games = new List<string> { "All games" };
        games.AddRange(CommunityCatalog.Games(_all));
        GameFilter.ItemsSource = games;
        GameFilter.SelectedIndex = Math.Max(0, games.IndexOf(game));
        _filling = false;
        FillCategories();
        Filter();
    }

    private void FillCategories()
    {
        _filling = true;
        string current = CategoryFilter.SelectedItem as string ?? "";
        var cats = new List<string> { "All categories" };
        cats.AddRange(CommunityCatalog.Categories(_all, GameFilter.SelectedIndex > 0 ? GameFilter.SelectedItem as string ?? "" : ""));
        CategoryFilter.ItemsSource = cats;
        CategoryFilter.SelectedIndex = Math.Max(0, cats.IndexOf(current));
        _filling = false;
    }

    private void Filter()
    {
        var filter = new CatalogFilter
        {
            Query = Search.Text ?? "",
            Type = TypeFilter.SelectedIndex switch { 1 => ContentType.VisualAutosplitter, 2 => ContentType.WebTheme, 3 => ContentType.Layout, _ => null },
            Game = GameFilter.SelectedIndex > 0 ? GameFilter.SelectedItem as string ?? "" : "",
            Category = CategoryFilter.SelectedIndex > 0 ? CategoryFilter.SelectedItem as string ?? "" : "",
            InstalledAny = StateFilter.SelectedIndex == 1,
            State = StateFilter.SelectedIndex switch { 2 => EntryState.UpdateAvailable, 3 => EntryState.Available, 4 => EntryState.Incompatible, _ => null },
        };
        _shown = [.. CommunityCatalog.Filter(_all, filter)];
        List.Children.Clear();
        foreach (var item in _shown) List.Children.Add(Card(item));
        _emptyList.Children.Clear();
        _emptyList.IsVisible = _shown.Count == 0;
        if (_app.Settings.CommunitySources.Count == 0)
        {
            var add = Ui.Primary("Add an index source…");
            add.Click += async (_, _) => await SourcesAsync();
            _emptyList.Children.Add(new TextBlock { Text = "Community content is optional and off by default.", TextWrapping = TextWrapping.Wrap });
            _emptyList.Children.Add(new TextBlock
            {
                Text = "Add a community index (an https:// address or a local folder) to browse visual autosplitters, web themes and layouts. " +
                       "LinuXSplit then downloads that index only when you select Refresh. No account, nothing about you is sent.",
                TextWrapping = TextWrapping.Wrap,
            }.Classes("muted"));
            _emptyList.Children.Add(add);
        }
        else if (_all.Count == 0)
            _emptyList.Children.Add(new TextBlock { Text = _results.Any(r => r.Index is null) ? "No index loaded yet. Select Refresh to download it." : "The index is empty.", TextWrapping = TextWrapping.Wrap }.Classes("muted"));
        else _emptyList.Children.Add(new TextBlock { Text = "Nothing matches the search and filters.", TextWrapping = TextWrapping.Wrap }.Classes("muted"));
        var keep = _selected is null ? null : _shown.FirstOrDefault(i => i.Source.Key == _selected.Source.Key && i.Entry.Id == _selected.Entry.Id);
        ShowDetails(keep);
    }

    private static string IconFor(ContentType t) => t switch
    {
        ContentType.VisualAutosplitter => "ModeVisual",
        ContentType.WebTheme => "LayoutWeb",
        ContentType.Layout => "Layout",
        _ => "StatusWarning",
    };

    private static Border StatePill(EntryState s) => Ui.Pill(CommunityCatalog.StateText(s), s switch
    {
        EntryState.Installed or EntryState.InstalledNewer => null,
        EntryState.UpdateAvailable => "pending",
        _ => "outline",
    });

    private Button Card(CatalogItem item)
    {
        var e = item.Entry;
        string games = e.Games.Count > 0 ? " · " + string.Join(", ", e.Games.Take(2)) : "";
        var card = Ui.Card(IconFor(e.Type), e.Name, $"{CommunityCompatibility.DisplayName(e.Type)} · {e.Version}{(e.Author.Length > 0 ? " · " + e.Author : "")}{games}",
            new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { StatePill(item.State) } }, tile: false);
        card.Classes.Add("compact");
        card.HorizontalAlignment = HorizontalAlignment.Stretch;
        card.Tag = item;
        card.Click += (_, _) => Select(item);
        return card;
    }

    internal void Select(string entryId) => Select(_shown.FirstOrDefault(i => i.Entry.Id == entryId));

    /// <summary>User selection: shows the item and clears the previous item's action message.</summary>
    private void Select(CatalogItem? item)
    {
        if (_busy is null) ActionStatus.Text = "";
        ShowDetails(item);
    }

    // ---------------- Details ----------------

    private void ShowDetails(CatalogItem? item)
    {
        _selected = item;
        _details.Children.Clear();
        _details.IsVisible = item is not null;
        _detailsEmpty.IsVisible = item is null;
        _previewLoad?.Cancel();
        UpdateActions();
        foreach (var c in List.Children.OfType<Button>())
            Ui.Select(c, item is not null && c.Tag is CatalogItem ci && ci.Source.Key == item.Source.Key && ci.Entry.Id == item.Entry.Id);
        if (item is null) return;
        var e = item.Entry;
        _details.Children.Add(new DockPanel
        {
            Children =
            {
                Ui.Docked(new Viewbox { Width = 28, Height = 28, Child = Ui.Icon(IconFor(e.Type), 28), Margin = new Thickness(0, 0, 12, 0) }, Dock.Left),
                new StackPanel { Spacing = 4, Children = { Ui.Title(e.Name), new TextBlock { Text = $"{CommunityCompatibility.DisplayName(e.Type)} · version {e.Version}{(e.Author.Length > 0 ? " · by " + e.Author : "")}" }.Classes("muted") } },
            },
        });
        var pills = new WrapPanel { ItemSpacing = 6, LineSpacing = 6, Children = { StatePill(item.State) } };
        if (item.Record is { } rec && rec.Version != e.Version) pills.Children.Add(Ui.Pill("installed " + rec.Version, "outline"));
        _details.Children.Add(pills);
        if (e.IncompatibleReason is { } why)
            _details.Children.Add(new TextBlock { Text = why, Foreground = Ui.Warning, TextWrapping = TextWrapping.Wrap });
        if (e.Description.Length > 0) _details.Children.Add(new TextBlock { Text = e.Description, TextWrapping = TextWrapping.Wrap });
        var rows = new List<(string, string)>
        {
            ("Licence", e.License),
            ("Games", string.Join(", ", e.Games)),
            ("Categories", string.Join(", ", e.Categories)),
            ("Platforms", string.Join(", ", e.Platforms)),
            ("Capture", string.Join(", ", e.CaptureMethods)),
            ("Tags", string.Join(", ", e.Tags)),
            ("Requires", $"LinuXSplit {(e.MinAppVersion.Length > 0 ? e.MinAppVersion : "any")} · format {e.Format} (this version: {CommunityCompatibility.AppVersion}, format {CommunityCompatibility.SupportedFormat(e.Type)})"),
            ("Size", e.Download.Size >= 1 << 20 ? $"{e.Download.Size / 1048576.0:0.0} MiB" : $"{Math.Max(1, e.Download.Size / 1024)} KiB"),
            ("SHA-256", e.Download.Sha256[..16] + "…"),
            ("Source", item.Source.DisplayName),
            ("Published", e.Published is { } p ? p.ToLocalTime().ToString("d") : ""),
        };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("110,*"), RowSpacing = 4 };
        foreach (var (label, value) in rows.Where(r => r.Item2.Length > 0))
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var l = Ui.Label(label); Grid.SetRow(l, grid.RowDefinitions.Count - 1);
            var v = new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap }; Grid.SetRow(v, grid.RowDefinitions.Count - 1); Grid.SetColumn(v, 1);
            grid.Children.Add(l); grid.Children.Add(v);
        }
        _details.Children.Add(grid);
        if (e.Setup.Length > 0) _details.Children.Add(Ui.Field("Setup", new TextBlock { Text = e.Setup, TextWrapping = TextWrapping.Wrap }));
        var links = new WrapPanel { ItemSpacing = 8 };
        if (e.Homepage is { } home) links.Children.Add(Link("Homepage", home));
        if (e.Issues is { } issues) links.Children.Add(Link("Report a problem", issues));
        if (links.Children.Count > 0) _details.Children.Add(links);
        _preview.Source = null;
        _previewNote.Text = "";
        if (e.Previews.Count > 0)
        {
            _details.Children.Add(Ui.Field("Preview", new StackPanel { Spacing = 4, Children = { _preview, _previewNote } }));
            _ = LoadPreviewAsync(e.Previews[0]);
        }
    }

    private Button Link(string text, Uri uri)
    {
        var b = Ui.SecondaryButton(text);
        ToolTip.SetTip(b, uri.AbsoluteUri);
        b.Click += async (_, _) => await Launcher.LaunchUriAsync(uri);
        return b;
    }

    private async Task LoadPreviewAsync(CommunityFile file)
    {
        var cts = _previewLoad = new CancellationTokenSource();
        _previewNote.Text = "Loading preview…";
        try
        {
            var bytes = await Task.Run(() => _app.Community.PreviewAsync(file, allowNetwork: true, cts.Token));
            if (cts.IsCancellationRequested) return;
            if (bytes is null) { _previewNote.Text = "No preview available."; return; }
            using var ms = new MemoryStream(bytes);
            _preview.Source = new Bitmap(ms);
            _previewNote.Text = "";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is CommunityException or IOException or HttpRequestException)
        {
            if (!cts.IsCancellationRequested) _previewNote.Text = "Preview unavailable" + (ex is CommunityException ? ": " + ex.Message : " (offline?).");
        }
    }

    private void UpdateActions()
    {
        bool busy = _busy is not null;
        var item = _selected;
        InstallButton.Content = item?.State switch
        {
            EntryState.UpdateAvailable => "Update to " + item.Entry.Version,
            EntryState.Installed => "Reinstall",
            EntryState.InstalledNewer => "Install older version",
            _ => "Install",
        };
        InstallButton.IsEnabled = !busy && item is not null && item.State != EntryState.Incompatible;
        RollbackButton.IsVisible = item?.Record is { PreviousVersions.Count: > 0 };
        RollbackButton.IsEnabled = !busy;
        if (item?.Record is { PreviousVersions.Count: > 0 } r) RollbackButton.Content = "Roll back to " + r.PreviousVersions[^1];
        CancelButton.IsVisible = busy;
        Refresh.IsEnabled = !busy;
    }

    // ---------------- Install / update / rollback ----------------

    internal async Task<string?> InstallAsync(CatalogItem item)
    {
        if (_busy is not null) return "busy";
        var cts = _busy = new CancellationTokenSource();
        UpdateActions();
        Progress.IsVisible = true;
        Progress.IsIndeterminate = false;
        Progress.Value = 0;
        ActionStatus.Foreground = Ui.Text;
        ActionStatus.Text = $"Downloading {item.Entry.Name}…";
        InstallPlan? plan = null;
        try
        {
            var progress = new Progress<TransferProgress>(p =>
            {
                double total = p.Total ?? item.Entry.Download.Size;
                Progress.Value = total > 0 ? Math.Min(1, p.Bytes / total) : 0;
                ActionStatus.Text = $"Downloading {item.Entry.Name}… {p.Bytes / 1024} of {total / 1024:0} KiB";
            });
            string file = await Task.Run(() => _app.Community.DownloadAsync(item.Entry, progress, cts.Token));
            ActionStatus.Text = "Checking the package…";
            Progress.IsIndeterminate = true;
            plan = await Task.Run(() => _app.CommunityInstaller.Inspect(item.Source, item.Entry, file));
            Progress.IsIndeterminate = false;
            Progress.Value = 1;
            string? choice = AutoApprove is { } auto ? auto(plan) : await ApproveAsync(plan);
            if (choice is null) { ActionStatus.Text = "Cancelled. Nothing was installed."; return "cancelled"; }
            ActionStatus.Text = "Installing…";
            var record = await Task.Run(() => _app.CommunityInstaller.Install(plan, update: choice == "update"));
            ActionStatus.Foreground = Ui.Ahead;
            ActionStatus.Text = item.Entry.Type switch
            {
                ContentType.VisualAutosplitter => $"Installed {item.Entry.Name} {record.Version}. It is not active: open Visual Autosplitters to choose a capture source, calibrate and select \"Use for this game\".",
                ContentType.WebTheme => $"Installed web theme {item.Entry.Name} {record.Version}. Choose it for a display in Web Displays.",
                ContentType.Layout => $"Installed layout '{record.LocalId}' {record.Version}. Switch to it from the Layout menu when you want to.",
                _ => "Installed.",
            };
            _app.NotifyChanged();
            return null;
        }
        catch (OperationCanceledException)
        {
            ActionStatus.Text = "Download cancelled. Nothing was installed.";
            return "cancelled";
        }
        catch (Exception ex) when (ex is CommunityException or IOException or HttpRequestException or UnauthorizedAccessException or LinuxSplit.Layout.LayoutFormatException)
        {
            ActionStatus.Foreground = Ui.Accent;
            ActionStatus.Text = "Not installed: " + (ex is HttpRequestException ? $"the download failed ({ex.Message}). Check your connection or the index source." : ex.Message);
            return ex.Message;
        }
        finally
        {
            plan?.Dispose();
            Progress.IsVisible = false;
            Progress.IsIndeterminate = false;
            _busy = null;
            cts.Dispose();
            var key = (item.Source.Key, item.Entry.Id);
            Rebuild();
            ShowDetails(_shown.FirstOrDefault(i => (i.Source.Key, i.Entry.Id) == key));
        }
    }

    /// <summary>The approval dialog: what is installed, what it replaces (with backup) and warnings. Returns "install", "update", "copy" or null.</summary>
    private async Task<string?> ApproveAsync(InstallPlan plan)
    {
        if (plan.Lxsva is { } preview) return await PackageDialogs.ImportChoice(this, preview) switch { "update" => "update", "copy" => "copy", _ => null };
        string? result = null;
        var text = new StackPanel { Spacing = 8 };
        text.Children.Add(new TextBlock { Text = plan.Summary, TextWrapping = TextWrapping.Wrap });
        text.Children.Add(new TextBlock { Text = $"Licence: {plan.Entry.License}. Source: {plan.Source.DisplayName}. Checksum verified.", TextWrapping = TextWrapping.Wrap }.Classes("muted"));
        if (plan.Replaces is { } r) text.Children.Add(new TextBlock { Text = $"This replaces {r}. A backup is made first; you can roll back.", TextWrapping = TextWrapping.Wrap, Foreground = Ui.Warning });
        foreach (var w in plan.Warnings) text.Children.Add(new TextBlock { Text = w, TextWrapping = TextWrapping.Wrap, Foreground = Ui.Warning });
        var ok = Ui.Primary(plan.Replaces is null ? "Install" : "Update");
        var cancel = Ui.SecondaryButton("Cancel");
        var win = new Window
        {
            Title = "Install community content?", Width = 560, SizeToContent = SizeToContent.Height, Icon = Branding.WindowIcon(),
            WindowStartupLocation = WindowStartupLocation.CenterOwner, CanResize = false,
            Content = new StackPanel
            {
                Margin = new Thickness(16), Spacing = 12,
                Children =
                {
                    Ui.Title(plan.Entry.Name), text, TrustNote(),
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel, ok } },
                },
            },
        };
        ok.Click += (_, _) => { result = plan.Replaces is null ? "install" : "update"; win.Close(); };
        cancel.Click += (_, _) => win.Close();
        await win.ShowDialog(this);
        return result;
    }

    internal async Task<string?> RollbackAsync()
    {
        if (_selected?.Record is not { PreviousVersions.Count: > 0 } record) return "nothing";
        if (!await Dialogs.Ask(this, "Roll back?", $"Restore {record.Name} {record.PreviousVersions[^1]} (the version before the last update)? The current version is backed up first.", "Roll back"))
            return "cancelled";
        try
        {
            var r = await Task.Run(() => _app.CommunityInstaller.Rollback(record));
            ActionStatus.Foreground = Ui.Ahead;
            ActionStatus.Text = $"Rolled back to {r.Name} {r.Version}.";
            _app.NotifyChanged();
            return null;
        }
        catch (Exception ex) when (ex is CommunityException or IOException or LinuxSplit.Layout.LayoutFormatException or LinuxSplit.Visual.PackageException)
        {
            ActionStatus.Foreground = Ui.Accent;
            ActionStatus.Text = "Rollback failed (nothing was changed): " + ex.Message;
            return ex.Message;
        }
        finally
        {
            var key = (_selected!.Source.Key, _selected.Entry.Id);
            Rebuild();
            ShowDetails(_shown.FirstOrDefault(i => (i.Source.Key, i.Entry.Id) == key));
        }
    }

    // ---------------- Sources ----------------

    private async Task SourcesAsync()
    {
        var list = new StackPanel { Spacing = 6 };
        var input = new TextBox { PlaceholderText = "https://…/index.json or /path/to/index-folder" };
        var error = new TextBlock { Foreground = Ui.Warning, TextWrapping = TextWrapping.Wrap };
        void Fill()
        {
            list.Children.Clear();
            if (_app.Settings.CommunitySources.Count == 0) list.Children.Add(Ui.MutedText("No sources yet."));
            foreach (var location in _app.Settings.CommunitySources.ToList())
            {
                var remove = Ui.SecondaryButton("Remove");
                remove.Click += (_, _) => { _app.RemoveCommunitySource(location); Fill(); };
                string? problem = null;
                try { CommunitySource.Parse(location); } catch (CommunityException ex) { problem = ex.Message; }
                list.Children.Add(new DockPanel
                {
                    Children =
                    {
                        Ui.Docked(remove, Dock.Right),
                        new TextBlock { Text = location + (problem is null ? "" : " — " + problem), VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap }.Classes("mono"),
                    },
                });
            }
        }
        var add = Ui.Primary("Add");
        add.Click += (_, _) =>
        {
            try { _app.AddCommunitySource(input.Text ?? ""); input.Text = ""; error.Text = ""; Fill(); }
            catch (CommunityException ex) { error.Text = ex.Message; }
        };
        var folder = Ui.SecondaryButton("Add local folder…");
        var win = new Window { Title = "Community index sources", Width = 620, SizeToContent = SizeToContent.Height, Icon = Branding.WindowIcon(), WindowStartupLocation = WindowStartupLocation.CenterOwner };
        folder.Click += async (_, _) =>
        {
            var picked = await win.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Folder with a community index.json" });
            if (picked.Count > 0 && picked[0].TryGetLocalPath() is { } path)
                try { _app.AddCommunitySource(path); error.Text = ""; Fill(); }
                catch (CommunityException ex) { error.Text = ex.Message; }
        };
        var close = Ui.SecondaryButton("Close");
        close.Click += (_, _) => win.Close();
        Fill();
        win.Content = new StackPanel
        {
            Margin = new Thickness(16), Spacing = 10,
            Children =
            {
                Ui.Section("Index sources"), list,
                new DockPanel { Children = { Ui.Docked(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(8, 0, 0, 0), Children = { add, folder } }, Dock.Right), input } },
                error,
                new Border
                {
                    Child = new TextBlock
                    {
                        TextWrapping = TextWrapping.Wrap,
                        Text = "An index lists community content with download addresses and checksums. LinuXSplit downloads it only when you select Refresh, " +
                               "and downloads content only when you install it or view its preview. It sends no account or personal data. Only https:// addresses " +
                               "are allowed (http:// only on this computer), or a local folder. LinuXSplit does not run an official public index yet.",
                    }.Classes("muted"),
                }.Classes("note"),
                new StackPanel { HorizontalAlignment = HorizontalAlignment.Right, Children = { close } },
            },
        };
        await win.ShowDialog(this);
        await LoadAsync(refresh: false);
    }
}
