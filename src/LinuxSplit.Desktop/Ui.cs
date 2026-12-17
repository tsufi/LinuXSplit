using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;

namespace LinuxSplit.Desktop;

/// <summary>
/// Split Ring building blocks for the application's own windows (styles in Styles/SplitRingControls.axaml).
/// Presentation only: no timer or autosplitter logic lives here.
/// </summary>
public static class Ui
{
    // Semantic colours from the Split Ring tokens (Styles/LinuXSplitTheme.axaml); the fallback is only used before the
    // application's resources exist. One lookup per key, then cached.
    private static readonly Dictionary<string, IBrush> Brushes = [];

    /// <summary>A brush from the design tokens (for example "Lxs.Status.Error").</summary>
    public static IBrush Brush(string key, string fallback = "#FF00FF")
    {
        if (Brushes.TryGetValue(key, out var cached)) return cached;
        if (Application.Current?.TryGetResource(key, null, out var res) == true && res is IBrush brush)
        {
            Brushes[key] = brush;
            return brush;
        }
        return new SolidColorBrush(Color.Parse(fallback));
    }

    public static IBrush Ahead => Brush("Lxs.Status.Success", "#3DFFA0");
    public static IBrush Success => Brush("Lxs.Status.Success", "#3DFFA0");
    public static IBrush Warning => Brush("Lxs.Status.Warning", "#FFD23F");
    public static IBrush Error => Brush("Lxs.Status.Error", "#FF5A6A");
    public static IBrush Info => Brush("Lxs.Status.Info", "#9CC3F5");
    public static IBrush Accent => Brush("Lxs.Accent.Default", "#FF2A3D");
    public static IBrush Muted => Brush("Lxs.Text.Muted", "#8E8E99");
    public static IBrush Text => Brush("Lxs.Text.Primary", "#F2F2F5");
    public static IBrush Secondary => Brush("Lxs.Text.Secondary", "#B5B5BF");
    public static IBrush Disabled => Brush("Lxs.Text.Disabled", "#5E5E69");
    public static IBrush Gold => Brush("Lxs.GoldBrush", "#FFD23F");
    public static IBrush Line => Brush("Lxs.Border.Default", "#22222A");
    public static IBrush StrongLine => Brush("Lxs.Border.Strong", "#3A3A46");
    public static IBrush AppSurface => Brush("Lxs.Surface.App", "#050506");
    public static IBrush SunkenSurface => Brush("Lxs.Surface.Sunken", "#0A0A0C");
    public static IBrush PanelSurface => Brush("Lxs.Surface.Panel", "#0E0E11");
    public static IBrush ElevatedSurface => Brush("Lxs.Surface.Elevated", "#16161B");

    /// <summary>Spacing tokens (px): one scale for every window.</summary>
    public static class Space
    {
        public const double Xs = 4, S = 6, M = 8, L = 12, Xl = 16, Xxl = 24;
        /// <summary>Window content padding, panel padding, gap between sections.</summary>
        public const double Window = 16, Panel = 16, Section = 14, Form = 10, Buttons = 8, Toolbar = 6;
    }

    public static T Classes<T>(this T control, params string[] classes) where T : StyledElement
    {
        foreach (var c in classes) control.Classes.Add(c);
        return control;
    }

    public static TextBlock Title(string text) => new TextBlock { Text = text }.Classes("title");
    public static TextBlock Section(string text) => new TextBlock { Text = text }.Classes("section");
    public static TextBlock Label(string text) => new TextBlock { Text = text }.Classes("label");
    public static TextBlock MutedText(string text) => new TextBlock { Text = text }.Classes("muted");
    public static TextBlock Mono(string text) => new TextBlock { Text = text }.Classes("mono");

    public static TextBlock Heading(string text) => new TextBlock { Text = text }.Classes("heading");

    public static Button Primary(string text) => new Button { Content = text }.Classes("primary");
    public static Button SecondaryButton(string text) => new Button { Content = text }.Classes("secondary");
    /// <summary>A destructive command (delete, reset, clear): outlined in the error colour, never the default button.</summary>
    public static Button DangerButton(string text) => new Button { Content = text }.Classes("danger");

    /// <summary>An icon-only button. The name is its tooltip and its accessible name (screen readers).</summary>
    public static Button IconButton(string icon, string name, double size = 18)
    {
        var b = new Button { Content = Icon(icon, size) }.Classes("icon");
        ToolTip.SetTip(b, name);
        Avalonia.Automation.AutomationProperties.SetName(b, name);
        return b;
    }

    /// <summary>A search field with a magnifier and a clear button (Escape clears too).</summary>
    public static TextBox SearchBox(string placeholder)
    {
        var box = new TextBox { PlaceholderText = placeholder }.Classes("search");
        box.InnerLeftContent = new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse("M 6.5,1 A 5.5,5.5 0 1 1 6.49,1 Z M 10.5,10.5 L 14.5,14.5"), Stroke = Muted, StrokeThickness = 1.6,
            StrokeLineCap = PenLineCap.Round, Width = 16, Height = 16, Margin = new Thickness(9, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center,
        };
        box.Classes.Add("clearButton");
        Avalonia.Automation.AutomationProperties.SetName(box, placeholder);
        box.KeyDown += (_, e) => { if (e.Key == Avalonia.Input.Key.Escape && !string.IsNullOrEmpty(box.Text)) { box.Text = ""; e.Handled = true; } };
        return box;
    }

    /// <summary>Kinds of feedback: each has its colour and its icon, so meaning never depends on colour alone.</summary>
    public enum Kind { Info, Success, Warning, Error }

    private static string IconName(Kind kind) => kind switch
    {
        Kind.Success => "StatusOk", Kind.Warning => "StatusWarning", Kind.Error => "StatusError", _ => "StatusInfo",
    };

    /// <summary>Inline feedback in a window (instead of a dialog for minor messages): icon, text, optional actions.</summary>
    public static Border Banner(Kind kind, string text, params Control[] actions)
    {
        var dock = new DockPanel();
        var icon = Icon(IconName(kind), 16);
        icon.Margin = new Thickness(0, 1, 8, 0);
        icon.VerticalAlignment = VerticalAlignment.Top;
        dock.Children.Add(Docked(icon, Dock.Left));
        if (actions.Length > 0)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = Space.S, Margin = new Thickness(Space.M, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            row.Children.AddRange(actions);
            dock.Children.Add(Docked(row, Dock.Right));
        }
        dock.Children.Add(new TextBlock { Text = text, Tag = "banner-text" });
        var banner = new Border { Child = dock }.Classes("banner", kind.ToString().ToLowerInvariant());
        Avalonia.Automation.AutomationProperties.SetName(banner, $"{kind}: {text}");
        return banner;
    }

    /// <summary>Changes a banner's kind and text in place (no new controls).</summary>
    public static void SetBanner(Border banner, Kind kind, string text)
    {
        foreach (var k in Enum.GetNames<Kind>()) banner.Classes.Remove(k.ToLowerInvariant());
        banner.Classes.Add(kind.ToString().ToLowerInvariant());
        if (banner.Child is DockPanel dock)
        {
            if (dock.Children.OfType<Image>().FirstOrDefault() is { } img &&
                Application.Current?.TryGetResource("Icon." + IconName(kind), null, out var res) == true && res is IImage i) img.Source = i;
            if (dock.Children.OfType<TextBlock>().FirstOrDefault(t => t.Tag as string == "banner-text") is { } t) t.Text = text;
        }
        Avalonia.Automation.AutomationProperties.SetName(banner, $"{kind}: {text}");
    }

    /// <summary>An empty list or page: icon, what is missing, what to do, and optionally the action that does it.</summary>
    public static StackPanel EmptyState(string icon, string title, string text, Control? action = null)
    {
        var panel = new StackPanel { Spacing = Space.M, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 340, Margin = new Thickness(Space.Xl) };
        var img = Icon(icon, 28);
        img.Opacity = 0.6;
        img.HorizontalAlignment = HorizontalAlignment.Center;
        panel.Children.Add(img);
        panel.Children.Add(new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, Foreground = Text, HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap });
        if (text.Length > 0) panel.Children.Add(new TextBlock { Text = text, TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center }.Classes("muted"));
        if (action is not null) { action.HorizontalAlignment = HorizontalAlignment.Center; action.Margin = new Thickness(0, Space.Xs, 0, 0); panel.Children.Add(action); }
        return panel;
    }

    /// <summary>A status badge: a short word in a coloured pill (the word carries the meaning).</summary>
    public static Border StatusBadge(Kind? kind, string text) => Pill(text, kind switch
    {
        Kind.Success => "ok", Kind.Warning => "warn", Kind.Error => "bad", Kind.Info => "info", _ => "neutral",
    });

    /// <summary>Changes a badge made by <see cref="StatusBadge"/> in place (only when the word or kind changed).</summary>
    public static void SetBadge(Border badge, Kind? kind, string text)
    {
        string cls = kind switch { Kind.Success => "ok", Kind.Warning => "warn", Kind.Error => "bad", Kind.Info => "info", _ => "neutral" };
        if (badge.Child is TextBlock t && t.Text == text && badge.Classes.Contains(cls)) return;
        foreach (var k in new[] { "ok", "warn", "bad", "info", "neutral" }) badge.Classes.Remove(k);
        badge.Classes.Add(cls);
        if (badge.Child is TextBlock tb) tb.Text = text;
        Avalonia.Automation.AutomationProperties.SetName(badge, text);
    }

    /// <summary>Marks an input as invalid (error outline) or valid; the message belongs in a visible text next to it.</summary>
    public static void SetInvalid(Control input, bool invalid, string? message = null)
    {
        if (invalid) { if (!input.Classes.Contains("invalid")) input.Classes.Add("invalid"); }
        else input.Classes.Remove("invalid");
        Avalonia.Automation.AutomationProperties.SetHelpText(input, invalid ? message : null);
    }

    /// <summary>Validation message under an input (hidden while empty).</summary>
    public static TextBlock ErrorText() => new TextBlock { IsVisible = false }.Classes("error");

    /// <summary>Shows or hides a validation message made by <see cref="ErrorText"/>.</summary>
    public static void SetError(TextBlock error, string? message)
    {
        error.Text = message ?? "";
        error.IsVisible = !string.IsNullOrEmpty(message);
    }

    /// <summary>A window's bottom action bar: optional left content (status, destructive actions), buttons on the right.</summary>
    public static Border Footer(Control? left, params Control[] buttons)
    {
        var dock = new DockPanel();
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = Space.Buttons, HorizontalAlignment = HorizontalAlignment.Right };
        row.Children.AddRange(buttons);
        dock.Children.Add(Docked(row, Dock.Right));
        if (left is not null) dock.Children.Add(left);
        return new Border { Child = dock }.Classes("footer");
    }

    /// <summary>A thin vertical separator between groups of toolbar buttons.</summary>
    public static Border ToolbarSeparator() => new Border().Classes("separator", "vertical");

    /// <summary>A panel (panel surface, 1 px border, radius 10) with an optional bold title row.</summary>
    public static Border Panel(Control content, string? title = null, Control? titleRight = null, bool deep = false)
    {
        Control body = content;
        if (title is not null)
        {
            var head = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
            if (titleRight is not null) { DockPanel.SetDock(titleRight, Dock.Right); head.Children.Add(titleRight); }
            head.Children.Add(Section(title));
            body = new DockPanel { Children = { Docked(head, Dock.Top), content } };
        }
        var panel = new Border { Child = body }.Classes("panel");
        if (deep) panel.Classes.Add("deep");
        return panel;
    }

    public static T Docked<T>(T control, Dock dock) where T : Control
    {
        DockPanel.SetDock(control, dock);
        return control;
    }

    /// <summary>An interface icon from the branding resources (Icon.&lt;Name&gt;), or an empty box if missing.</summary>
    public static Control Icon(string name, double size = 20)
    {
        var image = new Image { Width = size, Height = size };
        if (Application.Current?.TryGetResource("Icon." + name, null, out var res) == true && res is IImage img) image.Source = img;
        return image;
    }

    /// <summary>A 40 px dark icon tile (mode cards).</summary>
    public static Border IconTile(string name) => new()
    {
        Width = 40, Height = 40, CornerRadius = new CornerRadius(10), Background = AppSurface,
        Child = new Viewbox { Width = 22, Height = 22, Child = Icon(name, 22) },
    };

    public static Border Pill(string text, string? kind = null)
    {
        var pill = new Border { Child = new TextBlock { Text = text } }.Classes("pill");
        if (kind is not null) pill.Classes.Add(kind);
        return pill;
    }

    /// <summary>A selectable card: icon, title, description and an optional badge area.</summary>
    public static Button Card(string icon, string title, string description, StackPanel? badges = null, bool tile = true)
    {
        var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, Foreground = Text });
        if (description.Length > 0) text.Children.Add(MutedText(description));
        var row = new DockPanel();
        row.Children.Add(Docked(tile ? IconTile(icon) : (Control)new Viewbox { Width = 20, Height = 20, Child = Icon(icon), Margin = new Thickness(2, 0) }, Dock.Left));
        if (badges is not null) row.Children.Add(Docked(badges, Dock.Right));
        text.Margin = new Thickness(12, 0, 8, 0);
        row.Children.Add(text);
        return new Button { Content = row }.Classes("card");
    }

    public static void Select(Button button, bool selected)
    {
        if (selected) { if (!button.Classes.Contains("selected")) button.Classes.Add("selected"); }
        else button.Classes.Remove("selected");
    }

    /// <summary>A segmented control; returns the container and its buttons (call <see cref="Select"/> to mark one).</summary>
    public static (Border Control, Button[] Buttons) Segments(params string[] labels)
    {
        var buttons = labels.Select(l => new Button { Content = l }.Classes("segment")).ToArray();
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        row.Children.AddRange(buttons);
        return (new Border { Child = row }.Classes("segments"), buttons);
    }

    /// <summary>Tag of a header's subtitle (see <see cref="SetHeaderSubtitle"/>).</summary>
    private const string HeaderSubtitle = "header-subtitle";

    /// <summary>Changes the subtitle of a header made by <see cref="Header"/>.</summary>
    public static void SetHeaderSubtitle(Border? header, string text)
    {
        if (header?.GetLogicalDescendants().OfType<TextBlock>().FirstOrDefault(t => t.Tag as string == HeaderSubtitle) is { } sub)
        {
            sub.Text = text;
            ToolTip.SetTip(sub, text);
        }
    }

    /// <summary>Window header: Split Ring mark, title and optional subtitle and right-hand content.</summary>
    public static Border Header(string title, string? subtitle = null, Control? right = null)
    {
        var mark = Logo(26);
        mark.Margin = new Thickness(0, 0, 10, 0);
        // The subtitle takes the room left beside the buttons and is shortened with "…" (it never runs under them).
        var titles = new DockPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
        var main = Title(title);
        main.Margin = new Thickness(0, 0, 10, 0);
        main.VerticalAlignment = VerticalAlignment.Center;
        titles.Children.Add(Docked(main, Dock.Left));
        if (subtitle is not null)
        {
            var sub = new TextBlock { Text = subtitle, Foreground = Muted, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Tag = HeaderSubtitle };
            ToolTip.SetTip(sub, subtitle);
            titles.Children.Add(sub);
        }
        var dock = new DockPanel { LastChildFill = true };
        dock.Children.Add(Docked(mark, Dock.Left));
        if (right is not null) dock.Children.Add(Docked(right, Dock.Right));
        dock.Children.Add(titles);
        return new Border { Child = dock }.Classes("header");
    }

    /// <summary>Tool windows that get the Split Ring header and padding when they open.</summary>
    private static readonly HashSet<Type> Framed =
    [
        typeof(SplitsWindow), typeof(SettingsWindow), typeof(DatabaseWindow), typeof(LayoutsWindow), typeof(WebDisplayWindow),
        typeof(HistoryWindow), typeof(CleanSumOfBestWindow), typeof(GoalWindow), typeof(MetadataWindow),
    ];

    /// <summary>Registers the frame for <see cref="Framed"/> windows (once, from App.Initialize).</summary>
    public static void RegisterWindowFrames() =>
        Window.WindowOpenedEvent.AddClassHandler<Window>((w, _) => Frame(w));

    /// <summary>Wraps a tool window's content with the header (title from the window) and 16 px padding.</summary>
    public static void Frame(Window w)
    {
        if (!Framed.Contains(w.GetType()) || w.Content is not Control body || body.Tag as string == "framed") return;
        w.Content = null;
        // The frame brings the 16 px padding; a window's own uniform outer margin would double it.
        if (body.Margin is { Left: 12 or 14 or 16 } m && m.Left == m.Top && m.Left == m.Right && m.Left == m.Bottom) body.Margin = new Thickness(0);
        var frame = new DockPanel { Tag = "framed", Children = { Docked(Header(w.Title ?? "LinuXSplit"), Dock.Top), new Border { Padding = new Thickness(16), Child = body } } };
        w.Content = frame;
        w.Icon ??= Branding.WindowIcon();
        if (w.SizeToContent == SizeToContent.Height) w.InvalidateMeasure();
    }

    /// <summary>The Split Ring mark.</summary>
    public static Image Logo(double size)
    {
        var mark = new Image { Width = size, Height = size, VerticalAlignment = VerticalAlignment.Top };
        try
        {
            using var stream = Avalonia.Platform.AssetLoader.Open(Branding.IconUri);
            mark.Source = new Avalonia.Media.Imaging.Bitmap(stream);
        }
        catch (Exception ex) when (ex is IOException or FileNotFoundException or InvalidOperationException) { }
        return mark;
    }

    /// <summary>A status dot (attached green, waiting yellow, error red, off grey).</summary>
    public static Avalonia.Controls.Shapes.Ellipse Dot(IBrush brush) => new() { Width = 12, Height = 12, Fill = brush, VerticalAlignment = VerticalAlignment.Center };

    /// <summary>Label above a control (12 px muted label, 6 px gap).</summary>
    public static StackPanel Field(string label, Control input) => new() { Spacing = 6, Children = { Label(label), input } };
}
