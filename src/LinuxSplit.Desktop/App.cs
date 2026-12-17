using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using LinuxSplit.Asl;
using LinuxSplit.Configuration;

namespace LinuxSplit.Desktop;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // The desktop binary is also the isolated ASL host (AslHostClient re-executes this program with "asl-host").
        if (args is ["asl-host"]) return AslHostServer.Run();
        if (args is ["--self-test", .. var rest]) return DesktopSelfTest.Run(rest);
        if (args is ["--version"]) { Console.WriteLine(AppInfo.Describe()); return 0; }
        // Community index tools for authors and index maintainers (no SDK needed): validate exactly like installs do.
        if (args is ["--community-validate", var indexLocation]) return CommunityTools.Validate(indexLocation);
        if (args is ["--community-hash", var hashFile]) return CommunityTools.Hash(hashFile);
        if (args is ["--smoke-test", .. var smoke]) return SmokeTest.Run(smoke);
        if (args is ["--gui-test", .. var gui]) return GuiTest.Run(gui);
        if (args is ["--benchmark", .. var bench]) return Benchmark.Run(bench);
        if (args is ["--sound-stress", .. var stress]) return SoundStress.Run(stress);
        string root = args is ["--config", var dir, ..] ? Path.GetFullPath(dir) : ConfigStore.DefaultRoot();
        // Crashes are written to the log file before the process ends (for bug reports).
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            LogFile.Append(Path.Combine(root, "logs"), "FATAL unhandled exception: " + (e.ExceptionObject as Exception)?.ToString().Replace('\n', ' '));
        var marker = new SessionMarker(root);
        bool unclean = marker.Begin();
        using var controller = new AppController(new ConfigStore(root));
        App.Controller = controller;
        if (unclean) controller.AddLog("LinuXSplit did not shut down cleanly last time; unsaved splits were restored from recovery.lss or the library recovery journal if there were any (see above). An attempt that was still running is not recovered.");
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            controller.AddLog("background error: " + e.Exception.GetBaseException().Message);
            e.SetObserved();
        };
        int code = BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        marker.End();
        return code;
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UsePlatformDetect().LogToTrace();
}

public sealed class App : Application
{
    public static AppController? Controller { get; set; }

    /// <summary>Set by <c>--gui-test</c>: runs a script once the real application has started.</summary>
    internal static Action<IClassicDesktopStyleApplicationLifetime>? GuiTestScript { get; set; }

    /// <summary>A failing button or menu handler must not terminate the timer: log it and keep running.</summary>
    public static void InstallErrorHandler(AppController app) =>
        Avalonia.Threading.Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            app.AddLog($"UI error: {e.Exception.GetType().Name}: {e.Exception.Message}");
            Console.Error.WriteLine(e.Exception);
            e.Handled = true;
        };

    public override void Initialize()
    {
        // Branding resources (colours/brushes Lxs.*, then icons Icon.*, which use Lxs.IconBrush).
        foreach (string source in Branding.ResourceDictionaries)
            Resources.MergedDictionaries.Add(new Avalonia.Markup.Xaml.Styling.ResourceInclude(new Uri("avares://linuxsplit/")) { Source = new Uri(source) });
        // Split Ring theme for the application's own screens: Fluent's dark palette from the brand colours. Timer
        // layouts draw their own (user-configurable) colours and fonts and are not affected.
        Styles.Add(new FluentTheme { Palettes = { [ThemeVariant.Dark] = Branding.Palette(this) } });
        Ui.RegisterWindowFrames();
        // Split Ring control styles (classes used by Ui.cs); after Fluent so they win.
        Styles.Add(new Avalonia.Markup.Xaml.Styling.StyleInclude(new Uri("avares://linuxsplit/")) { Source = new Uri("avares://linuxsplit/Styles/SplitRingControls.axaml") });
        RequestedThemeVariant = ThemeVariant.Dark;
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop && Controller is { } app)
        {
            InstallErrorHandler(app);
            var main = new MainWindow(app);
            desktop.MainWindow = main;
            // A new configuration: the optional Getting Started window (also in the timer menu).
            if (app.IsFirstRun && app.Settings.ShowWelcome) main.Opened += (_, _) => new WelcomeWindow(app, main).Show(main);
            main.Tray = new TrayController(app, main, desktop);
            main.Tray.Apply();
            // Launch minimised (setting or --minimized): minimised, or hidden in the tray when minimise-to-tray is on.
            if (app.Settings.Desktop.LaunchMinimized || desktop.Args?.Contains("--minimized") == true)
                main.Opened += (_, _) => main.WindowState = WindowState.Minimized;
            desktop.Exit += (_, _) => main.Tray?.Dispose();
            if (GuiTestScript is { } script) main.Opened += (_, _) => script(desktop);
            // Logout, systemd and Ctrl+C: shut down through the normal path (settings and splits are saved).
            ShutdownSignals.Install(() => Avalonia.Threading.Dispatcher.UIThread.Post(() => desktop.Shutdown()));
            desktop.ShutdownRequested += (_, _) => app.StopAutosplitter();
            // The Mode Manager picks (and starts) the autosplitter for the current game/category.
            main.Opened += async (_, _) => await app.ApplyModeAsync("startup");
            // Opening a .lxsva file (file manager, "linuxsplit file.lxsva"): show the import preview; nothing is activated.
            if (desktop.Args?.FirstOrDefault(a => a.EndsWith(".lxsva", StringComparison.OrdinalIgnoreCase) && File.Exists(a)) is { } package)
                main.Opened += async (_, _) =>
                {
                    var manager = new VisualProfilesWindow(app);
                    manager.Show(main);
                    await manager.ImportPackageAsync(Path.GetFullPath(package));
                };
        }
        base.OnFrameworkInitializationCompleted();
    }
}

/// <summary>Small modal helpers.</summary>
public static class Dialogs
{
    /// <summary>Headless tests only: answers dialogs without showing them (title, text → OK?).</summary>
    public static Func<string, string, bool>? AutoAnswer { get; set; }

    /// <summary>For tests: the last dialog shown (its window), while it is open.</summary>
    internal static Window? Current { get; private set; }

    /// <summary>Confirm labels that mark a question as destructive (red button, Cancel is the default).</summary>
    private static readonly string[] DestructiveVerbs = ["Delete", "Remove", "Reset", "Discard", "Overwrite", "Clear", "Roll back", "Replace"];

    internal static bool IsDestructive(string ok) => DestructiveVerbs.Any(v => ok.StartsWith(v, StringComparison.OrdinalIgnoreCase));

    private static bool IsFailure(string title) =>
        title.Contains("fail", StringComparison.OrdinalIgnoreCase) || title.StartsWith("Cannot", StringComparison.OrdinalIgnoreCase) ||
        title.StartsWith("Could not", StringComparison.OrdinalIgnoreCase) || title.StartsWith("Invalid", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// A question or message (Split Ring dialog): heading with an icon, explanation, optional copyable details, and the
    /// buttons on the right (Cancel, then the action). Destructive questions (delete, remove, reset, discard,
    /// overwrite, clear, replace; or <paramref name="destructive"/>) get a red action button and Cancel as the default,
    /// so Enter never destroys anything. Escape always cancels.
    /// </summary>
    public static async Task<bool> Ask(Window owner, string title, string text, string ok = "OK", string? cancel = "Cancel", bool? destructive = null, string? details = null)
    {
        if (AutoAnswer is { } auto) return auto(title, text);
        bool danger = cancel is not null && (destructive ?? IsDestructive(ok));
        bool result = false;
        var dialog = new Window
        {
            Title = title, Width = 480, MinWidth = 340, SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = false, Icon = Branding.WindowIcon(), ShowInTaskbar = false,
        };
        Ui.Kind kind = danger ? Ui.Kind.Warning : cancel is null && IsFailure(title) ? Ui.Kind.Error : Ui.Kind.Info;
        var okButton = danger ? Ui.DangerButton(ok) : cancel is null ? Ui.SecondaryButton(ok) : Ui.Primary(ok);
        okButton.IsDefault = !danger;
        okButton.Click += (_, _) => { result = true; dialog.Close(); };
        var buttons = new List<Control>();
        if (cancel is not null)
        {
            var cancelButton = Ui.SecondaryButton(cancel);
            cancelButton.IsCancel = true;
            cancelButton.IsDefault = danger;
            cancelButton.Click += (_, _) => dialog.Close();
            buttons.Add(cancelButton);
        }
        else okButton.IsCancel = true;
        buttons.Add(okButton);

        var icon = Ui.Icon(kind switch { Ui.Kind.Warning => "StatusWarning", Ui.Kind.Error => "StatusError", _ => "StatusInfo" }, 20);
        icon.VerticalAlignment = VerticalAlignment.Top;
        icon.Margin = new Thickness(0, 0, 12, 0);
        var body = new StackPanel { Spacing = 8 };
        body.Children.Add(new TextBlock { Text = title, TextWrapping = Avalonia.Media.TextWrapping.Wrap }.Classes("heading"));
        body.Children.Add(new SelectableTextBlock { Text = text, TextWrapping = Avalonia.Media.TextWrapping.Wrap, Foreground = Ui.Secondary });
        if (!string.IsNullOrEmpty(details))
        {
            var copy = new Button { Content = "Copy details" }.Classes("tool");
            copy.Click += async (_, _) => { if (TopLevel.GetTopLevel(dialog)?.Clipboard is { } clip) await Avalonia.Input.Platform.ClipboardExtensions.SetTextAsync(clip, details); };
            body.Children.Add(new Expander
            {
                Header = "Technical details", HorizontalAlignment = HorizontalAlignment.Stretch,
                Content = new StackPanel
                {
                    Spacing = 6,
                    Children =
                    {
                        new ScrollViewer { MaxHeight = 160, Content = new SelectableTextBlock { Text = details, TextWrapping = Avalonia.Media.TextWrapping.Wrap }.Classes("mono") },
                        copy,
                    },
                },
            });
        }
        var content = new DockPanel { Margin = new Thickness(20, 18, 20, 16) };
        content.Children.Add(Ui.Docked(icon, Dock.Left));
        content.Children.Add(body);
        dialog.Content = new DockPanel { Children = { Ui.Docked(Ui.Footer(null, [.. buttons]), Dock.Bottom), content } };
        Avalonia.Automation.AutomationProperties.SetName(dialog, title);
        dialog.Opened += (_, _) => (danger ? buttons[0] : okButton).Focus(Avalonia.Input.NavigationMethod.Tab);
        Current = dialog;
        try { await dialog.ShowDialog(owner); }
        finally { if (Current == dialog) Current = null; }
        return result;
    }

    public static Task Message(Window owner, string title, string text, string? details = null) => Ask(owner, title, text, "OK", null, details: details);

    public static Grid Form(params (string Label, Control Editor)[] rows)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), RowSpacing = 6, ColumnSpacing = 8 };
        for (int i = 0; i < rows.Length; i++)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var label = new TextBlock { Text = rows[i].Label, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetRow(label, i);
            Grid.SetRow(rows[i].Editor, i);
            Grid.SetColumn(rows[i].Editor, 1);
            grid.Children.Add(label);
            grid.Children.Add(rows[i].Editor);
        }
        return grid;
    }
}

/// <summary>LinuXSplit "Split Ring" branding assets (avares://linuxsplit/…).</summary>
public static class Branding
{
    public static readonly string[] ResourceDictionaries =
    [
        "avares://linuxsplit/Styles/LinuXSplitTheme.axaml",
        "avares://linuxsplit/Assets/Icons/LinuXSplitIcons.axaml",
    ];

    /// <summary>The bundled JetBrains Mono (SIL OFL 1.1, Assets/Fonts).</summary>
    public static readonly Avalonia.Media.FontFamily MonoFont = new("avares://linuxsplit/Assets/Fonts#JetBrains Mono");

    /// <summary>A layout font name: "JetBrains Mono" uses the bundled copy (installed or not); others are system fonts.</summary>
    public static Avalonia.Media.FontFamily LayoutFont(string name) =>
        name.Length == 0 ? Avalonia.Media.FontFamily.Default
        : name.Trim().Equals("JetBrains Mono", StringComparison.OrdinalIgnoreCase) ? MonoFont
        : new Avalonia.Media.FontFamily(string.Join(", ", LinuxSplit.Layout.FontFallbacks.For(name)));

    /// <summary>Fluent dark palette from the Lxs.* colours (accent, window, panels, lines, text, lists).</summary>
    public static Avalonia.Themes.Fluent.ColorPaletteResources Palette(Application app)
    {
        Avalonia.Media.Color C(string key) =>
            app.TryGetResource(key, null, out var v) && v is Avalonia.Media.Color c ? c : throw new InvalidOperationException($"missing {key}");
        var voidC = C("Lxs.VoidColor");
        var panel = C("Lxs.PanelColor");
        var line = C("Lxs.LineColor");
        var ember = C("Lxs.EmberColor");
        var red = C("Lxs.NeonRedColor");
        var text = C("Lxs.TextColor");
        var muted = C("Lxs.MutedColor");
        return new Avalonia.Themes.Fluent.ColorPaletteResources
        {
            Accent = red,
            RegionColor = voidC,
            AltHigh = voidC, AltMediumHigh = panel, AltMedium = panel, AltMediumLow = panel, AltLow = panel,
            BaseHigh = text, BaseMediumHigh = text, BaseMedium = muted, BaseMediumLow = muted, BaseLow = line,
            ChromeAltLow = text, ChromeBlackHigh = voidC, ChromeBlackMedium = voidC, ChromeBlackMediumLow = panel, ChromeBlackLow = line,
            ChromeHigh = line, ChromeMedium = panel, ChromeMediumLow = panel, ChromeLow = panel, ChromeGray = muted, ChromeWhite = text,
            ChromeDisabledHigh = line, ChromeDisabledLow = muted,
            ListLow = panel, ListMedium = ember,
            ErrorText = red,
        };
    }

    public static readonly Uri IconUri = new("avares://linuxsplit/Assets/linuxsplit.png");
    public static readonly Uri SplashUri = new("avares://linuxsplit/Assets/splash.png");

    /// <summary>The application icon for windows (null if the asset cannot be loaded).</summary>
    public static WindowIcon? WindowIcon()
    {
        try
        {
            using var stream = Avalonia.Platform.AssetLoader.Open(IconUri);
            return new WindowIcon(stream);
        }
        catch (Exception ex) when (ex is IOException or FileNotFoundException or InvalidOperationException)
        {
            return null;
        }
    }
}
