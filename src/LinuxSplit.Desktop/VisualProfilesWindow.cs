using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using LinuxSplit.Visual;

namespace LinuxSplit.Desktop;

/// <summary>
/// Visual Autosplitters (Profile Manager): create, edit, duplicate, delete, back up and restore visual autosplitters
/// and manage their reference images. Files are organised automatically; nothing here starts capture.
/// </summary>
public sealed class VisualProfilesWindow : Window
{
    private readonly AppController _app;
    private VisualProfileStore Store => _app.VisualProfiles;
    private VisualProfile? _current;
    private string? _selectedAsset;
    private bool _loading;

    internal TextBox Search { get; } = new() { PlaceholderText = "Search name, game, category…" };
    internal ComboBox SetupFilter { get; } = new() { ItemsSource = new[] { "All setups", "PC", "Emulator", "Console", "Other" }, SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
    internal StackPanel ProfileList { get; } = new() { Spacing = 6 };
    internal TextBox NameBox { get; } = new();
    internal TextBox GameBox { get; } = new();
    internal TextBox CategoryBox { get; } = new();
    internal TextBox PlatformBox { get; } = new() { PlaceholderText = "PC, PS2, SNES…" };
    internal ComboBox SetupBox { get; } = new() { ItemsSource = new[] { "PC", "Emulator", "Console (capture card)", "Other" }, HorizontalAlignment = HorizontalAlignment.Stretch };
    internal TextBox NotesBox { get; } = new() { PlaceholderText = "Emulator, filters, capture card…" };
    internal TextBox DescriptionBox { get; } = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 70 };
    internal TextBox AuthorBox { get; } = new();
    internal TextBox VersionBox { get; } = new();
    internal TextBox LicenseBox { get; } = new() { PlaceholderText = "e.g. CC-BY-4.0" };
    internal TextBox AssetSearch { get; } = new() { PlaceholderText = "Search images…" };
    internal WrapPanel AssetGrid { get; } = new() { ItemSpacing = 8, LineSpacing = 8 };
    internal TextBlock AssetDetails { get; } = new TextBlock().Classes("muted");
    internal TextBlock Problems { get; } = new() { Foreground = Ui.Warning, TextWrapping = TextWrapping.Wrap, FontSize = 12 };
    internal TextBlock Summary { get; } = new TextBlock().Classes("muted");
    internal Button OpenBuilder { get; } = Ui.Primary("Open builder");
    internal Button UseForGame { get; } = Ui.SecondaryButton("Use for this game");
    private readonly StackPanel _details = new() { Spacing = 10 };
    private readonly Border _empty;
    private readonly List<Button> _profileActions = [];
    private readonly List<Button> _assetActions = [];
    private readonly Button _undo = Ui.SecondaryButton("Undo"), _redo = Ui.SecondaryButton("Redo");

    internal VisualProfile? Current => _current;
    internal string? SelectedAsset => _selectedAsset;

    /// <summary>Opens the visual builder for a profile (replaceable in tests).</summary>
    public static Func<AppController, VisualProfile, Window>? BuilderFactory { get; set; } = (app, p) => new VisualBuilderWindow(app, p);

    public VisualProfilesWindow(AppController app, string? select = null)
    {
        _app = app;
        Title = "Visual Autosplitters";
        Width = 1240;
        Height = 820;
        MinWidth = 900;
        MinHeight = 560;
        Icon = Branding.WindowIcon();

        // ---- Left: profiles ----
        Search.TextChanged += (_, _) => RefreshList();
        SetupFilter.SelectionChanged += (_, _) => RefreshList();
        var create = Ui.SecondaryButton("New");
        create.Click += async (_, _) => await CreateAsync();
        var duplicate = Ui.SecondaryButton("Duplicate");
        duplicate.Click += (_, _) => Guard(() => { var c = Store.Duplicate(_current!.Id); Show(c.Id); });
        var delete = Ui.DangerButton("Delete…");
        delete.Click += async (_, _) => await DeleteAsync();
        var backups = Ui.SecondaryButton("Backups…");
        backups.Click += async (_, _) => await BackupsAsync();
        var importPackage = Ui.SecondaryButton("Import…");
        ToolTip.SetTip(importPackage, "Import a .lxsva visual autosplitter package (or drop it on this window).");
        importPackage.Click += async (_, _) =>
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Import visual autosplitter", FileTypeFilter = [new FilePickerFileType("LinuXSplit visual autosplitter") { Patterns = ["*.lxsva"] }],
            });
            if (files.Count > 0 && files[0].TryGetLocalPath() is { } path) await ImportPackageAsync(path);
        };
        var export = Ui.SecondaryButton("Export…");
        ToolTip.SetTip(export, "Share this autosplitter as one .lxsva file.");
        export.Click += async (_, _) => await ExportPackageAsync();
        _profileActions.AddRange([duplicate, delete]);
        var left = Ui.Panel(new DockPanel
        {
            Children =
            {
                Ui.Docked(new StackPanel { Spacing = 8, Margin = new Thickness(0, 0, 0, 10), Children = { Search, SetupFilter } }, Dock.Top),
                Ui.Docked(new WrapPanel { ItemSpacing = 6, LineSpacing = 6, Margin = new Thickness(0, 10, 0, 0), Children = { create, duplicate, delete, importPackage, backups } }, Dock.Bottom),
                new ScrollViewer { Content = ProfileList },
            },
        }, "Autosplitters");

        // ---- Center: details ----
        foreach (var box in new[] { NameBox, GameBox, CategoryBox, PlatformBox, NotesBox, DescriptionBox, AuthorBox, VersionBox, LicenseBox })
            box.LostFocus += (_, _) => SaveDetails();
        SetupBox.SelectionChanged += (_, _) => SaveDetails();
        OpenBuilder.Click += (_, _) =>
        {
            if (_current is null) return;
            if (BuilderFactory is { } f) f(app, _current).Show(this);
        };
        UseForGame.Click += async (_, _) =>
        {
            if (_current is null) return;
            await app.UseVisualProfileAsync(_current.Id);
            Refresh();
        };
        var folder = Ui.SecondaryButton("Open autosplitter folder");
        ToolTip.SetTip(folder, "For advanced users: LinuXSplit manages these files itself; you never need to move them.");
        folder.Click += async (_, _) => { if (_current is not null) await Launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(_current.Directory)); };
        var backupNow = Ui.SecondaryButton("Back up now");
        backupNow.Click += (_, _) => Guard(() => { Store.Backup(_current!.Id); Problems.Text = "Backup saved."; });
        _profileActions.AddRange([OpenBuilder, UseForGame, folder, backupNow, export]);
        _details.Children.Add(Grid2(("Name", NameBox), ("Game", GameBox), ("Category", CategoryBox), ("Game platform", PlatformBox), ("Setup", SetupBox), ("Setup notes", NotesBox)));
        _details.Children.Add(Ui.Field("Description", DescriptionBox));
        _details.Children.Add(Grid2(("Author", AuthorBox), ("Version", VersionBox), ("Licence", LicenseBox)));
        _details.Children.Add(Summary);
        _details.Children.Add(Problems);
        _details.Children.Add(new WrapPanel { ItemSpacing = 8, LineSpacing = 8, Children = { OpenBuilder, UseForGame, export, backupNow, folder } });
        _details.Children.Add(new Border
        {
            Child = new TextBlock
            {
                Text = "Visual autosplitters only read the picture you choose to capture. Nothing is captured until you start it in the builder or " +
                       "select Visual mode and confirm the capture source. Images and rules are stored in your LinuXSplit data folder automatically.",
            }.Classes("muted"),
        }.Classes("note"));
        _empty = new Border { Child = new TextBlock { Text = "Create a visual autosplitter, or select one on the left." }.Classes("muted") };
        var center = Ui.Panel(new ScrollViewer { Content = new Panel { Margin = new Thickness(0, 0, 14, 0), Children = { _details, _empty } } }, "Details");

        // ---- Right: reference images ----
        AssetSearch.TextChanged += (_, _) => RefreshAssets();
        var import = Ui.SecondaryButton("Import…");
        import.Click += async (_, _) => await ImportAsync();
        var rename = Ui.SecondaryButton("Rename");
        rename.Click += async (_, _) => await RenameAssetAsync();
        var replace = Ui.SecondaryButton("Replace…");
        replace.Click += async (_, _) => await ReplaceAssetAsync();
        var dupAsset = Ui.SecondaryButton("Duplicate");
        dupAsset.Click += (_, _) => AssetOp(() => _selectedAsset = Store.DuplicateAsset(_current!, _selectedAsset!).Id);
        var crop = Ui.SecondaryButton("Crop…");
        crop.Click += async (_, _) => await CropAsync();
        var preview = Ui.SecondaryButton("Preview");
        preview.Click += (_, _) => PreviewAsset();
        var deleteAsset = Ui.DangerButton("Delete");
        deleteAsset.Click += async (_, _) => await DeleteAssetAsync();
        var cleanup = Ui.SecondaryButton("Remove unused…");
        cleanup.Click += async (_, _) =>
        {
            if (_current is null) return;
            var unused = Store.UnusedAssets(_current);
            if (unused.Count == 0) { AssetDetails.Text = "Every image is used by a rule."; return; }
            if (await Dialogs.Ask(this, "Remove unused images?", $"{unused.Count} image(s) are not used by any rule:\n{string.Join(", ", unused.Take(12).Select(a => a.Name))}\n\nUndo brings them back.", "Remove"))
                AssetOp(() => Store.CleanupUnused(_current));
        };
        _undo.Click += (_, _) => AssetOp(() => Store.Undo(_current!));
        _redo.Click += (_, _) => AssetOp(() => Store.Redo(_current!));
        _assetActions.AddRange([rename, replace, dupAsset, crop, preview, deleteAsset]);
        var drop = new Border
        {
            Child = new TextBlock { Text = "Drop images here (PNG, JPEG, BMP, WebP) — they are copied in; your files are not changed.", TextWrapping = TextWrapping.Wrap }.Classes("muted"),
        }.Classes("note");
        var right = Ui.Panel(new DockPanel
        {
            Children =
            {
                Ui.Docked(new StackPanel { Spacing = 8, Margin = new Thickness(0, 0, 0, 10), Children = { AssetSearch, drop } }, Dock.Top),
                Ui.Docked(new StackPanel
                {
                    Spacing = 8, Margin = new Thickness(0, 10, 0, 0),
                    Children =
                    {
                        AssetDetails,
                        new WrapPanel { ItemSpacing = 6, LineSpacing = 6, Children = { import, rename, replace, dupAsset, crop, preview, deleteAsset, cleanup, _undo, _redo } },
                    },
                }, Dock.Bottom),
                new ScrollViewer { Content = AssetGrid },
            },
        }, "Reference images");
        DragDrop.SetAllowDrop(right, true);
        right.AddHandler(DragDrop.DropEvent, async (_, e) =>
        {
            if (e.DataTransfer.TryGetFiles() is not { } items) return;
            var paths = items.Select(i => i.TryGetLocalPath()).OfType<string>().ToList();
            e.Handled = true;
            foreach (var pkg in paths.Where(IsPackage)) await ImportPackageAsync(pkg);
            await ImportPathsAsync(paths.Where(x => !IsPackage(x)).ToList());
        });
        // Packages can be dropped anywhere on the window.
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DropEvent, async (_, e) =>
        {
            if (e.Handled || e.DataTransfer.TryGetFiles() is not { } items) return;
            foreach (var pkg in items.Select(i => i.TryGetLocalPath()).OfType<string>().Where(IsPackage)) await ImportPackageAsync(pkg);
        });

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("300,6,*,6,400"), Margin = new Thickness(16) };
        grid.Children.Add(left);
        grid.Children.Add(new GridSplitter { Background = Brushes.Transparent, [Grid.ColumnProperty] = 1 });
        Grid.SetColumn(center, 2); grid.Children.Add(center);
        grid.Children.Add(new GridSplitter { Background = Brushes.Transparent, [Grid.ColumnProperty] = 3 });
        Grid.SetColumn(right, 4); grid.Children.Add(right);
        Content = new DockPanel
        {
            Children =
            {
                Ui.Docked(Ui.Header("Visual Autosplitters", "Profiles and reference images"), Dock.Top),
                grid,
            },
        };
        KeyDown += (_, e) =>
        {
            if ((e.KeyModifiers & KeyModifiers.Control) == 0 || _current is null) return;
            if (e.Key == Key.Z) { AssetOp(() => Store.Undo(_current)); e.Handled = true; }
            else if (e.Key == Key.Y) { AssetOp(() => Store.Redo(_current)); e.Handled = true; }
        };
        RefreshList();
        string? initial = select ?? app.SelectVisualProfile()?.Id;
        if (initial is not null && Store.Exists(initial)) Show(initial);
        else Refresh();
    }

    private static Grid Grid2(params (string Label, Control Editor)[] fields)
    {
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("*,12,*") };
        for (int i = 0; i < fields.Length; i++)
        {
            if (i % 2 == 0) g.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var f = Ui.Field(fields[i].Label, fields[i].Editor);
            f.Margin = new Thickness(0, 0, 0, 10);
            Grid.SetRow(f, i / 2); Grid.SetColumn(f, i % 2 == 0 ? 0 : 2);
            g.Children.Add(f);
        }
        return g;
    }

    private void Guard(Action action)
    {
        if (_current is null) return;
        try { action(); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ImageFormatException or PackageException or UnauthorizedAccessException or KeyNotFoundException or System.Text.Json.JsonException)
        {
            Problems.Text = ex.Message;
        }
        RefreshList();
        Refresh();
    }

    private void AssetOp(Action action)
    {
        if (_current is null) return;
        try { action(); AssetDetails.Text = ""; }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ImageFormatException or UnauthorizedAccessException or KeyNotFoundException or ArgumentException)
        {
            AssetDetails.Text = ex.Message;
        }
        Refresh();
    }

    // ---------------- Profiles ----------------

    internal void RefreshList()
    {
        string q = Search.Text ?? "";
        int setup = SetupFilter.SelectedIndex;
        ProfileList.Children.Clear();
        var all = Store.List();
        foreach (var s in all.Where(s => s.Matches(q) && (setup <= 0 || (int)s.Setup == setup - 1)))
        {
            var badges = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
            badges.Children.Add(Ui.Pill(s.Setup switch { SetupKind.Emulator => "EMU", SetupKind.Console => "CONSOLE", SetupKind.Other => "OTHER", _ => "PC" }, "outline"));
            string sub = s.Error ?? $"{(s.Game.Length > 0 ? s.Game : "No game")}{(s.Category.Length > 0 ? " — " + s.Category : "")} · {s.Rules} rules · {s.Assets} images";
            var card = Ui.Card("ModeVisual", s.Name, sub, badges, tile: false);
            card.Tag = s.Id;
            Ui.Select(card, s.Id == _current?.Id);
            card.Click += (_, _) => Show(s.Id);
            ProfileList.Children.Add(card);
        }
        if (ProfileList.Children.Count == 0)
            ProfileList.Children.Add(new TextBlock { Text = all.Count == 0 ? "No visual autosplitters yet. Press New to create one." : "Nothing matches the search." }.Classes("muted"));
    }

    internal void Show(string id)
    {
        try { _current = Store.Load(id); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException)
        {
            _current = null;
            Problems.Text = ex.Message;
        }
        _selectedAsset = null;
        RefreshList();
        Refresh();
    }

    internal void Refresh()
    {
        bool has = _current is not null;
        _details.IsVisible = has;
        _empty.IsVisible = !has;
        foreach (var b in _profileActions) b.IsEnabled = has;
        OpenBuilder.IsEnabled = has && BuilderFactory is not null;
        if (_current is { } p)
        {
            _loading = true;
            var m = p.Manifest;
            NameBox.Text = m.Name; GameBox.Text = m.Game; CategoryBox.Text = m.Category; PlatformBox.Text = m.Platform;
            SetupBox.SelectedIndex = (int)m.Setup; NotesBox.Text = m.SetupNotes; DescriptionBox.Text = m.Description;
            AuthorBox.Text = m.Author; VersionBox.Text = m.Version; LicenseBox.Text = m.License;
            _loading = false;
            bool pinned = _app.PinnedVisualProfile() == p.Id;
            Summary.Text = $"{p.Rules.Rules.Count} rule(s), {m.Assets.Count} image(s) · ID {p.Id}" +
                           (m.Attribution.Length > 0 ? $" · based on work by {m.Attribution}" : "") +
                           (m.PackageId is not null ? $" · installed from package {m.PackageId} v{m.PackageVersion}" : "") +
                           (pinned ? " · used for this game" : "");
            var issues = ProfileValidator.Validate(p).Select(i => i.ToString()).Concat(Store.MissingAssets(p).Select(x => "Missing: " + x)).ToList();
            if (issues.Count > 0 || Problems.Text?.Length is null or 0) Problems.Text = string.Join("\n", issues.Take(8));
        }
        RefreshAssets();
    }

    internal void SaveDetails()
    {
        if (_loading || _current is null) return;
        var m = _current.Manifest;
        string name = (NameBox.Text ?? "").Trim();
        if (name.Length == 0) { Problems.Text = "The autosplitter needs a name."; return; }
        var before = (m.Name, m.Game, m.Category, m.Platform, m.Setup, m.SetupNotes, m.Description, m.Author, m.Version, m.License);
        var after = (name, (GameBox.Text ?? "").Trim(), (CategoryBox.Text ?? "").Trim(), (PlatformBox.Text ?? "").Trim(), (SetupKind)Math.Max(0, SetupBox.SelectedIndex),
            NotesBox.Text ?? "", DescriptionBox.Text ?? "", (AuthorBox.Text ?? "").Trim(), (VersionBox.Text ?? "").Trim(), (LicenseBox.Text ?? "").Trim());
        if (before == after) return;
        Store.Checkpoint(_current);
        (m.Name, m.Game, m.Category, m.Platform, m.Setup, m.SetupNotes, m.Description, m.Author, m.Version, m.License) = after;
        Guard(() => Store.Save(_current));
    }

    internal async Task CreateAsync()
    {
        string? name = await Prompt.Text(this, "New visual autosplitter", "Name", _app.Settings.Run.Game.Length > 0 ? _app.Settings.Run.Game + " (visual)" : "New visual autosplitter");
        if (string.IsNullOrWhiteSpace(name)) return;
        var p = Store.Create(name, _app.Settings.Run.Game, _app.Settings.Run.Category);
        Show(p.Id);
    }

    private async Task DeleteAsync()
    {
        if (_current is not { } p) return;
        if (!await Dialogs.Ask(this, "Delete visual autosplitter?", $"Delete '{p.Manifest.Name}' with its {p.Manifest.Assets.Count} image(s)?\n\nA backup is kept and can be restored from Backups….", "Delete")) return;
        Guard(() => { Store.Delete(p.Id); _current = null; });
    }

    private async Task BackupsAsync()
    {
        var list = Store.ListBackups(_current?.Id);
        if (list.Count == 0) { Problems.Text = "No backups yet."; return; }
        var box = new ListBox { ItemsSource = list.Select(b => $"{b.CreatedUtc.ToLocalTime():g} — {b.ProfileId} — {b.Reason}").ToList(), SelectedIndex = 0, Height = 260 };
        var restore = Ui.Primary("Restore");
        var restoreCopy = Ui.SecondaryButton("Restore as copy");
        var close = Ui.SecondaryButton("Close");
        var w = new Window
        {
            Title = "Backups", Width = 560, SizeToContent = SizeToContent.Height, Icon = Branding.WindowIcon(), WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Thickness(16), Spacing = 10,
                Children =
                {
                    new TextBlock { Text = "Restoring replaces the autosplitter with the backup (its current version is backed up first). \"Restore as copy\" keeps both." }.Classes("muted"),
                    box, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { close, restoreCopy, restore } },
                },
            },
        };
        async Task Do(bool copy)
        {
            if (box.SelectedIndex < 0) return;
            try { var p = Store.RestoreBackup(list[box.SelectedIndex], copy); w.Close(); Show(p.Id); }
            catch (Exception ex) when (ex is PackageException or IOException or InvalidDataException) { await Dialogs.Message(w, "Cannot restore", ex.Message); }
        }
        restore.Click += async (_, _) => await Do(false);
        restoreCopy.Click += async (_, _) => await Do(true);
        close.Click += (_, _) => w.Close();
        await w.ShowDialog(this);
    }

    // ---------------- Packages (.lxsva) ----------------

    private static bool IsPackage(string path) => path.EndsWith(Lxsva.Extension, StringComparison.OrdinalIgnoreCase);

    /// <summary>Validates a package, shows its preview and installs it as chosen. Never activates it.</summary>
    internal async Task<VisualProfile?> ImportPackageAsync(string path)
    {
        PackagePreview preview;
        try { preview = Lxsva.Read(path, Store); }
        catch (Exception ex) when (ex is PackageException or IOException or UnauthorizedAccessException)
        {
            await Dialogs.Message(this, "Cannot import", $"{Path.GetFileName(path)} was not imported:\n{ex.Message}\n\nNothing was changed.");
            Problems.Text = "Import refused: " + ex.Message;
            return null;
        }
        string? choice = await PackageDialogs.ImportChoice(this, preview);
        if (choice is null) return null;
        try
        {
            var installed = Lxsva.Install(Store, preview, choice == "update" ? preview.Installed[0].Id : null);
            Show(installed.Id);
            Problems.Text = $"Installed '{installed.Manifest.Name}' {installed.Manifest.Version}. It is not active: set up a capture source in the builder and choose \"Use for this game\" when you are ready.";
            return installed;
        }
        catch (Exception ex) when (ex is PackageException or IOException or InvalidDataException or UnauthorizedAccessException)
        {
            await Dialogs.Message(this, "Cannot import", ex.Message + "\n\nNothing was changed.");
            return null;
        }
    }

    /// <summary>Test hook: answers the export dialog and the save location.</summary>
    internal static Func<PackageInfo?>? AutoExportInfo { get; set; }
    internal static string? AutoExportPath { get; set; }

    internal async Task<string?> ExportPackageAsync()
    {
        if (_current is not { } p) return null;
        var preview = Lxsva.PreviewExport(Store, p);
        var info = AutoExportInfo is { } auto ? auto() : await PackageDialogs.ExportInfo(this, p, preview);
        if (info is null) return null;
        string? path = AutoExportPath;
        if (path is null)
        {
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Export visual autosplitter", SuggestedFileName = string.Concat(info.Name.Split(Path.GetInvalidFileNameChars())) + "-" + info.Version + Lxsva.Extension,
                DefaultExtension = "lxsva", FileTypeChoices = [new FilePickerFileType("LinuXSplit visual autosplitter") { Patterns = ["*.lxsva"] }],
            });
            path = file?.TryGetLocalPath();
        }
        if (path is null) return null;
        if (!IsPackage(path)) path += Lxsva.Extension;
        try
        {
            Lxsva.Export(Store, p, path, info);
            Show(p.Id);
            Problems.Text = $"Exported to {path}.";
            return path;
        }
        catch (Exception ex) when (ex is PackageException or IOException or UnauthorizedAccessException)
        {
            Problems.Text = "Export failed: " + ex.Message;
            return null;
        }
    }

    // ---------------- Reference images ----------------

    internal void RefreshAssets()
    {
        AssetGrid.Children.Clear();
        _undo.IsEnabled = _current is not null && Store.CanUndo(_current);
        _redo.IsEnabled = _current is not null && Store.CanRedo(_current);
        foreach (var b in _assetActions) b.IsEnabled = _current is not null && _selectedAsset is not null && _current.Asset(_selectedAsset) is not null;
        if (_current is not { } p) return;
        string q = AssetSearch.Text ?? "";
        foreach (var a in p.Manifest.Assets.Where(a => q.Length == 0 || a.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || a.Tags.Any(t => t.Contains(q, StringComparison.OrdinalIgnoreCase))))
        {
            int uses = p.RulesUsing(a.Id).Count;
            string path = "";
            try { path = Store.AssetPath(p, a); } catch (InvalidDataException) { }
            var thumb = File.Exists(path) ? VisualBitmaps.Thumbnail(path, 160) : null;
            var content = new StackPanel
            {
                Spacing = 4, Width = 160,
                Children =
                {
                    new Border { Height = 90, Background = Ui.AppSurface, CornerRadius = new CornerRadius(6),
                        Child = thumb is null ? new TextBlock { Text = "missing", Foreground = Ui.Warning, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
                            : new Image { Source = thumb, Stretch = Stretch.Uniform } },
                    new TextBlock { Text = a.Name, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Ui.Text },
                    new TextBlock { Text = $"{a.Width}×{a.Height} · {(uses == 0 ? "unused" : uses == 1 ? "1 rule" : $"{uses} rules")}", FontSize = 11, Foreground = uses == 0 ? Ui.Warning : Ui.Muted },
                },
            };
            var card = new Button { Content = content, Tag = a.Id, Padding = new Thickness(8) }.Classes("card");
            card.MinHeight = 0;
            Ui.Select(card, a.Id == _selectedAsset);
            card.Click += (_, _) => { _selectedAsset = a.Id; ShowAssetDetails(); RefreshAssets(); };
            card.DoubleTapped += (_, _) => { _selectedAsset = a.Id; PreviewAsset(); };
            AssetGrid.Children.Add(card);
        }
        if (p.Manifest.Assets.Count == 0)
            AssetGrid.Children.Add(new TextBlock { Text = "No reference images yet. Import or drop images, or capture them in the builder.", TextWrapping = TextWrapping.Wrap }.Classes("muted"));
    }

    private void ShowAssetDetails()
    {
        if (_current?.Asset(_selectedAsset ?? "") is not { } a) { AssetDetails.Text = ""; return; }
        var users = _current.RulesUsing(a.Id);
        AssetDetails.Text = $"{a.Name} — {a.Width}×{a.Height}, added {a.Added.ToLocalTime():d} ({a.Source}). " +
                            (users.Count == 0 ? "Not used by any rule." : "Used by: " + string.Join(", ", users.Select(r => r.Name)));
    }

    private async Task ImportAsync()
    {
        if (_current is null) return;
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Import reference images", AllowMultiple = true,
            FileTypeFilter = [new FilePickerFileType("Images") { Patterns = ["*.png", "*.jpg", "*.jpeg", "*.bmp", "*.webp"] }],
        });
        await ImportPathsAsync(files.Select(f => f.TryGetLocalPath()).OfType<string>().ToList());
    }

    /// <summary>Copies image files into the current profile (bulk import, drag and drop).</summary>
    internal Task ImportPathsAsync(IReadOnlyList<string> paths)
    {
        if (_current is null || paths.Count == 0) return Task.CompletedTask;
        var errors = new List<string>();
        foreach (var path in paths)
        {
            try { _selectedAsset = Store.AddAssetBytes(_current, VisualBitmaps.ReadAsPng(path), Path.GetFileNameWithoutExtension(path)).Id; }
            catch (Exception ex) when (ex is IOException or ImageFormatException or UnauthorizedAccessException) { errors.Add($"{Path.GetFileName(path)}: {ex.Message}"); }
        }
        Refresh();
        AssetDetails.Text = errors.Count == 0 ? $"Imported {paths.Count} image(s)." : string.Join("\n", errors);
        return Task.CompletedTask;
    }

    private async Task RenameAssetAsync()
    {
        if (_current?.Asset(_selectedAsset ?? "") is not { } a) return;
        if (await Prompt.Text(this, "Rename image", "Name", a.Name) is { Length: > 0 } name) AssetOp(() => Store.RenameAsset(_current, a.Id, name));
    }

    private async Task ReplaceAssetAsync()
    {
        if (_current?.Asset(_selectedAsset ?? "") is not { } a) return;
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Replace image", FileTypeFilter = [new FilePickerFileType("Images") { Patterns = ["*.png", "*.jpg", "*.jpeg", "*.bmp", "*.webp"] }],
        });
        if (files.Count == 0 || files[0].TryGetLocalPath() is not { } path) return;
        int uses = _current.RulesUsing(a.Id).Count;
        bool follow = uses == 0 || await Dialogs.Ask(this, "Replace image",
            $"'{a.Name}' is used by {uses} rule(s). Should those rules use the new image?\n\nYes: the rules use the replacement.\nNo: the new image is added separately and the rules keep the old one.",
            "Rules use the new image", "Keep the old image in rules");
        AssetOp(() => Store.ReplaceAsset(_current, a.Id, VisualBitmaps.ReadAsPng(path), follow));
    }

    private async Task DeleteAssetAsync()
    {
        if (_current?.Asset(_selectedAsset ?? "") is not { } a) return;
        var users = _current.RulesUsing(a.Id);
        if (users.Count > 0)
        {
            if (!await Dialogs.Ask(this, "Image in use",
                    $"'{a.Name}' is used by: {string.Join(", ", users.Select(r => r.Name))}.\n\nDeleting it removes it from those rules too (undo restores both).", "Delete anyway"))
                return;
        }
        AssetOp(() => { Store.DeleteAsset(_current, a.Id, removeReferences: users.Count > 0); _selectedAsset = null; });
    }

    private async Task CropAsync()
    {
        if (_current?.Asset(_selectedAsset ?? "") is not { } a) return;
        var img = Store.LoadAsset(_current, a.Id);
        var canvas = new RegionCanvas { MinHeight = 360 };
        canvas.SetImage(VisualBitmaps.ToBitmap(img), new PixelSize(img.Width, img.Height));
        var info = new TextBlock { Text = "Drag to select the part to keep. Ctrl+wheel zooms, Shift+drag pans." }.Classes("muted");
        canvas.RegionDrawn += r => { var px = r.ToPixels(img.Width, img.Height); info.Text = $"{px.W}×{px.H} at {px.X},{px.Y}"; };
        var ok = Ui.Primary("Save crop as new image");
        var cancel = Ui.SecondaryButton("Cancel");
        var w = new Window
        {
            Title = "Crop " + a.Name, Width = 900, Height = 640, MinWidth = 480, MinHeight = 360, Icon = Branding.WindowIcon(), WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new DockPanel
            {
                Margin = new Thickness(16),
                Children =
                {
                    Ui.Docked(new DockPanel { Margin = new Thickness(0, 10, 0, 0), Children = { Ui.Docked(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { cancel, ok } }, Dock.Right), info } }, Dock.Bottom),
                    canvas,
                },
            },
        };
        ok.Click += (_, _) =>
        {
            if (canvas.Selection is not { } r) { info.Text = "Select a region first."; return; }
            var px = r.ToPixels(img.Width, img.Height);
            AssetOp(() => _selectedAsset = Store.CropAsset(_current, a.Id, px.X, px.Y, px.W, px.H).Id);
            w.Close();
        };
        cancel.Click += (_, _) => w.Close();
        await w.ShowDialog(this);
    }

    private void PreviewAsset()
    {
        if (_current?.Asset(_selectedAsset ?? "") is not { } a) return;
        RgbaImage img;
        try { img = Store.LoadAsset(_current, a.Id); }
        catch (Exception ex) when (ex is IOException or ImageFormatException or InvalidDataException) { AssetDetails.Text = ex.Message; return; }
        var canvas = new RegionCanvas { AllowSelection = false };
        canvas.SetImage(VisualBitmaps.ToBitmap(img), new PixelSize(img.Width, img.Height));
        new Window
        {
            Title = $"{a.Name} ({a.Width}×{a.Height})", Width = Math.Clamp(a.Width + 40, 360, 1400), Height = Math.Clamp(a.Height + 60, 260, 900),
            Icon = Branding.WindowIcon(), Content = new Border { Padding = new Thickness(12), Child = canvas },
        }.Show(this);
    }
}
