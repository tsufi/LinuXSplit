using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using LinuxSplit.Visual;

namespace LinuxSplit.Desktop;

/// <summary>Conversions between recognition images and Avalonia bitmaps.</summary>
public static class VisualBitmaps
{
    public static WriteableBitmap ToBitmap(RgbaImage img, WriteableBitmap? reuse = null)
    {
        var bmp = reuse is not null && reuse.PixelSize.Width == img.Width && reuse.PixelSize.Height == img.Height
            ? reuse : new WriteableBitmap(new PixelSize(img.Width, img.Height), new Vector(96, 96), PixelFormat.Rgba8888, AlphaFormat.Unpremul);
        using var fb = bmp.Lock();
        for (int y = 0; y < img.Height; y++)
            System.Runtime.InteropServices.Marshal.Copy(img.Pixels, y * img.Width * 4, fb.Address + y * fb.RowBytes, img.Width * 4);
        return bmp;
    }

    /// <summary>
    /// Reads any image Avalonia can decode (PNG, JPEG, BMP, WebP…) as PNG bytes: PNG files are kept byte-for-byte,
    /// other formats are converted losslessly from their decoded pixels.
    /// </summary>
    public static byte[] ReadAsPng(string path)
    {
        var bytes = File.ReadAllBytes(path);
        if (bytes.Length > VisualProfileStore.MaxReferenceBytes) throw new ImageFormatException($"'{System.IO.Path.GetFileName(path)}' is larger than {VisualProfileStore.MaxReferenceBytes / 1048576} MiB.");
        if (RgbaImage.LooksLikePng(bytes)) return bytes;
        try
        {
            using var ms = new MemoryStream(bytes);
            using var bmp = new Bitmap(ms);
            using var outStream = new MemoryStream();
            bmp.Save(outStream, new PngBitmapEncoderOptions());
            return outStream.ToArray();
        }
        catch (Exception ex) when (ex is not ImageFormatException)
        {
            throw new ImageFormatException($"'{System.IO.Path.GetFileName(path)}' is not a supported image ({ex.Message}).");
        }
    }

    public static Bitmap? Thumbnail(string path, int width)
    {
        try
        {
            using var s = File.OpenRead(path);
            return Bitmap.DecodeToWidth(s, width);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or InvalidOperationException or UnauthorizedAccessException) { return null; }
    }
}

/// <summary>An overlay rectangle on a <see cref="RegionCanvas"/>.</summary>
public sealed record RegionMark(NormRect Rect, IBrush Stroke, string Label, bool Dashed = false);

/// <summary>
/// Shows an image (or live frame) scaled to fit, with zoom and pan, overlay rectangles and drag-to-select of a
/// normalized region. Used for cropping reference images and drawing recognition regions.
/// </summary>
public sealed class RegionCanvas : UserControl
{
    private readonly Image _image = new() { Stretch = Stretch.Fill };
    private readonly Canvas _overlay = new() { Background = Brushes.Transparent };
    private readonly Grid _surface = new();
    private readonly LayoutTransformControl _zoomHost = new();
    private readonly ScrollViewer _scroll = new() { HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto };
    private readonly Rectangle _selection = new() { Stroke = Ui.Accent, StrokeThickness = 2, Fill = new SolidColorBrush(Color.Parse("#33FF2A3D")), IsVisible = false };
    private Point? _dragStart;
    private Point? _panStart;
    private Vector _panOffset;
    private IReadOnlyList<RegionMark> _marks = [];
    private double _zoom = 1;
    private PixelSize _imageSize = new(16, 9);

    /// <summary>Raised when the user finishes drawing a region.</summary>
    public event Action<NormRect>? RegionDrawn;

    public NormRect? Selection { get; private set; }
    public bool AllowSelection { get; set; } = true;

    public RegionCanvas()
    {
        _surface.Children.Add(_image);
        _surface.Children.Add(_overlay);
        _zoomHost.Child = _surface;
        _scroll.Content = _zoomHost;
        Content = new Border { Background = Ui.AppSurface, CornerRadius = new CornerRadius(8), ClipToBounds = true, Child = _scroll };
        _overlay.Children.Add(_selection);
        _overlay.PointerPressed += OnPressed;
        _overlay.PointerMoved += OnMoved;
        _overlay.PointerReleased += OnReleased;
        _scroll.SizeChanged += (_, _) => Fit();
        AddHandler(PointerWheelChangedEvent, (_, e) =>
        {
            if ((e.KeyModifiers & KeyModifiers.Control) == 0) return;
            Zoom = Math.Clamp(Zoom * (e.Delta.Y > 0 ? 1.25 : 0.8), 1, 8);
            e.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    /// <summary>1 = fit to the panel; up to 8×.</summary>
    public double Zoom
    {
        get => _zoom;
        set { _zoom = Math.Clamp(value, 1, 8); _zoomHost.LayoutTransform = new ScaleTransform(_zoom, _zoom); Redraw(); }
    }

    public void SetImage(IImage? image, PixelSize size)
    {
        _image.Source = image;
        if (size != _imageSize) { _imageSize = size; Fit(); }
        _image.InvalidateVisual();
    }

    public void SetMarks(IReadOnlyList<RegionMark> marks) { _marks = marks; Redraw(); }

    public void SetSelection(NormRect? r) { Selection = r; Redraw(); }

    private void Fit()
    {
        double aw = Math.Max(1, _scroll.Bounds.Width - 4), ah = Math.Max(1, _scroll.Bounds.Height - 4);
        double scale = Math.Min(aw / _imageSize.Width, ah / _imageSize.Height);
        _surface.Width = Math.Max(1, _imageSize.Width * scale);
        _surface.Height = Math.Max(1, _imageSize.Height * scale);
        Redraw();
    }

    private Rect ToView(NormRect r) => new(r.X * _surface.Width, r.Y * _surface.Height, r.W * _surface.Width, r.H * _surface.Height);

    private void Redraw()
    {
        if (double.IsNaN(_surface.Width)) return;
        _overlay.Children.Clear();
        double thickness = 2 / _zoom;
        foreach (var m in _marks)
        {
            var v = ToView(m.Rect);
            var rect = new Rectangle { Width = v.Width, Height = v.Height, Stroke = m.Stroke, StrokeThickness = thickness, StrokeDashArray = m.Dashed ? [4, 3] : null };
            Canvas.SetLeft(rect, v.X); Canvas.SetTop(rect, v.Y);
            _overlay.Children.Add(rect);
            if (m.Label.Length > 0)
            {
                var label = new Border { Background = m.Stroke, Padding = new Thickness(3, 0), Child = new TextBlock { Text = m.Label, FontSize = 10 / _zoom, Foreground = Brushes.Black } };
                Canvas.SetLeft(label, v.X); Canvas.SetTop(label, Math.Max(0, v.Y - 14 / _zoom));
                _overlay.Children.Add(label);
            }
        }
        _selection.StrokeThickness = thickness;
        _overlay.Children.Add(_selection);
        if (Selection is { } s)
        {
            var v = ToView(s);
            _selection.Width = v.Width; _selection.Height = v.Height;
            Canvas.SetLeft(_selection, v.X); Canvas.SetTop(_selection, v.Y);
            _selection.IsVisible = true;
        }
        else _selection.IsVisible = false;
    }

    private void OnPressed(object? sender, PointerPressedEventArgs e)
    {
        var props = e.GetCurrentPoint(_overlay).Properties;
        if (props.IsMiddleButtonPressed || (props.IsLeftButtonPressed && (e.KeyModifiers & KeyModifiers.Shift) != 0))
        {
            _panStart = e.GetPosition(_scroll);
            _panOffset = _scroll.Offset;
            e.Pointer.Capture(_overlay);
            return;
        }
        if (!AllowSelection || !props.IsLeftButtonPressed) return;
        _dragStart = Clamp(e.GetPosition(_overlay));
        e.Pointer.Capture(_overlay);
    }

    private void OnMoved(object? sender, PointerEventArgs e)
    {
        if (_panStart is { } p)
        {
            var now = e.GetPosition(_scroll);
            _scroll.Offset = new Vector(_panOffset.X - (now.X - p.X), _panOffset.Y - (now.Y - p.Y));
            return;
        }
        if (_dragStart is not { } start) return;
        var end = Clamp(e.GetPosition(_overlay));
        Selection = Normalize(start, end);
        Redraw();
    }

    private void OnReleased(object? sender, PointerReleasedEventArgs e)
    {
        e.Pointer.Capture(null);
        if (_panStart is not null) { _panStart = null; return; }
        if (_dragStart is not { } start) return;
        _dragStart = null;
        var r = Normalize(start, Clamp(e.GetPosition(_overlay)));
        if (r.W * _imageSize.Width < 2 || r.H * _imageSize.Height < 2) { Selection = null; Redraw(); return; } // a click, not a drag
        Selection = r;
        Redraw();
        RegionDrawn?.Invoke(r);
    }

    private Point Clamp(Point p) => new(Math.Clamp(p.X, 0, _surface.Width), Math.Clamp(p.Y, 0, _surface.Height));

    private NormRect Normalize(Point a, Point b)
    {
        double x = Math.Min(a.X, b.X) / _surface.Width, y = Math.Min(a.Y, b.Y) / _surface.Height;
        return new NormRect(x, y, Math.Abs(a.X - b.X) / _surface.Width, Math.Abs(a.Y - b.Y) / _surface.Height).Clamp();
    }
}

/// <summary>Small text-entry dialog (Dialogs.AutoAnswer makes it return the default in tests).</summary>
public static class Prompt
{
    public static async Task<string?> Text(Window owner, string title, string label, string value)
    {
        if (Dialogs.AutoAnswer is { } auto) return auto(title, label) ? value : null;
        var box = new TextBox { Text = value, MinWidth = 320 };
        var ok = Ui.Primary("OK");
        var cancel = Ui.SecondaryButton("Cancel");
        var w = new Window
        {
            Title = title, SizeToContent = SizeToContent.WidthAndHeight, CanResize = false, Icon = Branding.WindowIcon(),
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Thickness(16), Spacing = 10,
                Children = { Ui.Field(label, box), new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel, ok } } },
            },
        };
        string? result = null;
        ok.Click += (_, _) => { result = box.Text; w.Close(); };
        cancel.Click += (_, _) => w.Close();
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { result = box.Text; w.Close(); } };
        w.Opened += (_, _) => { box.Focus(); box.SelectAll(); };
        await w.ShowDialog(owner);
        return result;
    }
}

/// <summary>Import preview and export dialogs for .lxsva packages (Phase 11).</summary>
public static class PackageDialogs
{
    /// <summary>Test hook: "copy", "update" or null (cancel) without showing the dialog.</summary>
    internal static Func<LinuxSplit.Visual.PackagePreview, string?>? AutoChoice { get; set; }

    public static Image FileIcon(double size = 48)
    {
        var img = new Image { Width = size, Height = size, VerticalAlignment = VerticalAlignment.Top };
        try { using var s = AssetLoader.Open(new Uri("avares://linuxsplit/Assets/FileTypes/lxsva.png")); img.Source = new Bitmap(s); }
        catch (Exception ex) when (ex is IOException or FileNotFoundException or InvalidOperationException) { }
        return img;
    }

    /// <summary>Shows what a package contains and asks how to install it: "copy", "update" or null.</summary>
    public static async Task<string?> ImportChoice(Window owner, LinuxSplit.Visual.PackagePreview p)
    {
        if (AutoChoice is { } auto) return auto(p);
        string? result = null;
        var win = ImportWindow(p, r => result = r);
        await win.ShowDialog(owner);
        return result;
    }

    /// <summary>The import preview window; <paramref name="done"/> receives "copy", "update" or null.</summary>
    internal static Window ImportWindow(LinuxSplit.Visual.PackagePreview p, Action<string?> done)
    {
        var m = p.Manifest;
        var copy = Ui.Primary(p.Installed.Count > 0 ? "Install as a separate copy" : "Install");
        var update = Ui.SecondaryButton(p.Installed.Count > 0 ? $"Update '{p.Installed[0].Name}'" : "Update");
        update.IsVisible = p.Installed.Count > 0;
        var cancel = Ui.SecondaryButton("Cancel");
        var details = new StackPanel { Spacing = 8 };
        details.Children.Add(new TextBlock { Text = p.Describe(), TextWrapping = TextWrapping.Wrap }.Classes("secondary"));
        if (m.Description.Length > 0) details.Children.Add(new TextBlock { Text = m.Description, TextWrapping = TextWrapping.Wrap });
        if (p.SimilarLocal.Count > 0)
            details.Children.Add(new TextBlock { Text = $"You already have {p.SimilarLocal.Count} visual autosplitter(s) for this game and category: {string.Join(", ", p.SimilarLocal.Select(s => s.Name))}. They are not changed.", TextWrapping = TextWrapping.Wrap, Foreground = Ui.Warning });
        if (p.Relation == LinuxSplit.Visual.PackageRelation.OlderThanInstalled)
            details.Children.Add(new TextBlock { Text = "This package is OLDER than the installed version. Updating would roll it back (a backup is made first).", TextWrapping = TextWrapping.Wrap, Foreground = Ui.Warning });
        foreach (var w in p.Warnings.Take(4)) details.Children.Add(new TextBlock { Text = w.ToString(), TextWrapping = TextWrapping.Wrap }.Classes("muted"));
        details.Children.Add(new Border
        {
            Child = new TextBlock
            {
                Text = "Packages contain only rules, settings and images — no programs. Installing does not activate it and does not start any capture: " +
                       "choose a capture source in the builder and select \"Use for this game\" when you are ready. Updating keeps your calibration and capture settings and makes a backup first.",
                TextWrapping = TextWrapping.Wrap,
            }.Classes("muted"),
        }.Classes("note"));
        if (p.Readme.Length > 0)
            details.Children.Add(new Expander { Header = "README", Content = new ScrollViewer { MaxHeight = 220, Content = new TextBlock { Text = p.Readme, TextWrapping = TextWrapping.Wrap }.Classes("mono") } });
        var win = new Window
        {
            Title = "Import visual autosplitter", Width = 640, SizeToContent = SizeToContent.Height, Icon = Branding.WindowIcon(), WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Thickness(16), Spacing = 12,
                Children =
                {
                    new DockPanel { Children = { Ui.Docked(FileIcon(), Dock.Left), new StackPanel { Margin = new Thickness(12, 0, 0, 0), Spacing = 4, Children = { Ui.Title(m.Name), new TextBlock { Text = (m.Author.Length > 0 ? "by " + m.Author + " · " : "") + "version " + m.Version + " · " + (m.License.Length > 0 ? m.License : "licence not stated") }.Classes("muted") } } } },
                    details,
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel, update, copy } },
                },
            },
        };
        copy.Click += (_, _) => { done("copy"); win.Close(); };
        update.Click += async (_, _) =>
        {
            if (await Dialogs.Ask(win, "Update visual autosplitter?",
                    $"Replace the rules and images of '{p.Installed[0].Name}' ({p.Installed[0].Version}) with version {m.Version}? A backup is made first; your calibration and capture settings stay.", "Update"))
            { done("update"); win.Close(); }
        };
        cancel.Click += (_, _) => win.Close();
        return win;
    }

    /// <summary>Asks for the package metadata and shows exactly what will be shared; null = cancelled.</summary>
    public static async Task<LinuxSplit.Visual.PackageInfo?> ExportInfo(Window owner, LinuxSplit.Visual.VisualProfile p, LinuxSplit.Visual.ExportPreview preview)
    {
        var m = p.Manifest;
        var name = new TextBox { Text = m.Name };
        var author = new TextBox { Text = m.Author, PlaceholderText = "Your public name (shown to people who import it)" };
        var version = new TextBox { Text = m.Version };
        var license = new TextBox { Text = m.License, PlaceholderText = "e.g. CC-BY-4.0, CC0-1.0, MIT" };
        var description = new TextBox { Text = m.Description, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 70 };
        var ok = Ui.Primary("Export…");
        ok.IsEnabled = preview.CanExport;
        var cancel = Ui.SecondaryButton("Cancel");
        var issues = new TextBlock { Text = string.Join("\n", preview.Issues.Take(8).Select(i => i.ToString())), Foreground = Ui.Warning, TextWrapping = TextWrapping.Wrap };
        LinuxSplit.Visual.PackageInfo? result = null;
        var win = new Window
        {
            Title = "Export visual autosplitter", Width = 640, SizeToContent = SizeToContent.Height, Icon = Branding.WindowIcon(), WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new ScrollViewer
            {
                MaxHeight = 780,
                Content = new StackPanel
                {
                    Margin = new Thickness(16), Spacing = 10,
                    Children =
                    {
                        new DockPanel { Children = { Ui.Docked(FileIcon(40), Dock.Left), new StackPanel { Margin = new Thickness(12, 0, 0, 0), Children = { Ui.Title("Share as a .lxsva package"), new TextBlock { Text = "One file with the rules and images. Anyone with LinuXSplit can import it." }.Classes("muted") } } } },
                        Ui.Field("Name", name), Ui.Field("Author", author), Ui.Field("Version", version), Ui.Field("Licence", license), Ui.Field("Description and setup notes", description),
                        Ui.Section("Included"), new TextBlock { Text = string.Join("\n", preview.Files) + $"\n({preview.Bytes / 1024.0:0} KiB of images)" }.Classes("mono"),
                        Ui.Section("Not included"), new TextBlock { Text = string.Join("\n", preview.Excluded.Select(e => "• " + e)), TextWrapping = TextWrapping.Wrap }.Classes("muted"),
                        issues,
                        new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel, ok } },
                    },
                },
            },
        };
        ok.Click += (_, _) => { result = new(name.Text ?? "", author.Text ?? "", version.Text ?? "", description.Text ?? "", license.Text ?? ""); win.Close(); };
        cancel.Click += (_, _) => win.Close();
        await win.ShowDialog(owner);
        return result;
    }
}
