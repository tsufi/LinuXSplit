using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace LinuxSplit.Desktop;

/// <summary>
/// Getting Started (optional): shown once for a new configuration, and from the timer menu. Each card opens the
/// window that does the job; nothing happens unless the user clicks. Close or Esc dismisses it.
/// </summary>
public sealed class WelcomeWindow : Window
{
    /// <summary>For tests: the cards' titles.</summary>
    internal List<string> Cards { get; } = [];

    public WelcomeWindow(AppController app, MainWindow main)
    {
        Title = "Getting Started";
        Width = 760;
        Height = 640;
        MinWidth = 520;
        MinHeight = 420;
        Icon = Branding.WindowIcon();
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var list = new StackPanel { Spacing = 8 };
        void Card(string icon, string title, string text, Action open)
        {
            var card = Ui.Card(icon, title, text);
            card.HorizontalAlignment = HorizontalAlignment.Stretch;
            card.Click += (_, _) => open();
            list.Children.Add(card);
            Cards.Add(title);
        }
        list.Children.Add(StorageChoice(app));
        Card("Import", "Import LiveSplit splits (.lss)", "Personal bests, golds, history and comparisons are kept. Your file is not changed until you save.",
            () => _ = main.OpenSplitsAsync());
        Card("Layout", "Import a LiveSplit layout (.lsl)", "Fonts, colours, sizes and components are converted; the report lists anything approximated.",
            () => _ = main.OpenLayoutAsync("Import LiveSplit layout", ["*.lsl"]));
        Card("ModeAutomatic", "Choose how splits happen", "Autosplitter Mode: ASL scripts (LiveSplit's .asl, run isolated), WASM (sandboxed WebAssembly), " +
             "Visual (image recognition of the game picture), or Manual (hotkeys only). Automatic picks what fits the current game.",
            () => new ModeWindow(app).Show(main));
        Card("Package", "Find an autosplitter", "Search LiveSplit's autosplitter database. Downloaded scripts are only used after you approve them.",
            () => new DatabaseWindow(app).Show(main));
        Card("Hotkeys", "Set up hotkeys", "In-window hotkeys work right away; global hotkeys work while the game has focus (KDE Plasma asks once).",
            () => { var s = new SettingsWindow(app); s.Show(main); s.Show("Hotkeys"); });
        Card("Overlay", "Show the timer in OBS", "Web Displays: add a display, copy its URL into an OBS Browser Source. For a second streaming PC, " +
             "Settings → Web Displays shows the LAN setup and the firewall command.",
            () => new WebDisplayWindow(app).Show(main));
        Card("Community", "Community content (optional)", "Browse visual autosplitters, themes and layouts from an index you trust. Off until you add a source; " +
             "everything else works offline.", () => new CommunityWindow(app).Show(main));
        Card("Backup", "Back up your configuration", "Layouts & Backups and Export Configuration save settings, layouts and hotkeys (tokens and paths excluded).",
            () => new LayoutsWindow(app).Show(main));

        var show = new CheckBox { Content = "Show this window at start", IsChecked = app.Settings.ShowWelcome && !app.IsFirstRun };
        show.IsChecked = app.Settings.ShowWelcome && !app.IsFirstRun; // after the first time, off unless chosen
        var close = Ui.Primary("Close");
        close.Click += (_, _) => Close();
        Closed += (_, _) =>
        {
            app.Settings.Storage.Chosen = true; // asked once: closing keeps the selection (.lss files unless the library was chosen)
            app.Settings.ShowWelcome = show.IsChecked == true;
            app.SaveSettings();
        };
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        var footer = Ui.Footer(show, close);
        show.VerticalAlignment = VerticalAlignment.Center;
        Content = new DockPanel
        {
            Children =
            {
                Ui.Docked(Ui.Header("Getting Started", Configuration.AppInfo.Version), Dock.Top),
                Ui.Docked(footer, Dock.Bottom),
                Body(list),
            },
        };
    }

    /// <summary>
    /// Where splits are kept: .lss files (default, preselected) or the experimental library, which needs an explicit
    /// confirmation. Asked once; later in Settings → Storage.
    /// </summary>
    private Control StorageChoice(AppController app)
    {
        var st = app.Settings.Storage;
        var xml = new RadioButton { Content = StorageUi.XmlLabel, GroupName = "welcome-storage", IsChecked = st.Backend == Configuration.StorageBackend.Xml };
        var sqlite = new RadioButton { Content = StorageUi.SqliteLabel, GroupName = "welcome-storage", IsChecked = st.Backend == Configuration.StorageBackend.Sqlite };
        bool reverting = false;
        xml.IsCheckedChanged += (_, _) => { if (!reverting && xml.IsChecked == true && st.Backend != Configuration.StorageBackend.Xml) StorageUi.UseFiles(app); };
        sqlite.IsCheckedChanged += async (_, _) =>
        {
            if (reverting || sqlite.IsChecked != true || st.Backend == Configuration.StorageBackend.Sqlite) return;
            if (!await StorageUi.EnableLibraryAsync(this, app)) { reverting = true; xml.IsChecked = true; reverting = false; }
        };
        var panel = new StackPanel
        {
            Spacing = 6,
            Children =
            {
                new TextBlock { Text = st.Chosen ? "Splits storage" : "Where should LinuXSplit keep your splits?", FontWeight = FontWeight.SemiBold },
                xml,
                new TextBlock { Text = StorageUi.XmlDescription, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(28, 0, 0, 0), FontSize = 12 }.Classes("muted"),
                sqlite,
                new TextBlock { Text = StorageUi.SqliteDescription, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(28, 0, 0, 0), FontSize = 12 }.Classes("muted"),
                new TextBlock { Text = "You can change this later in Settings → Storage.", TextWrapping = TextWrapping.Wrap, FontSize = 12 }.Classes("muted"),
            },
        };
        return Ui.Panel(panel, "Storage");
    }

    /// <summary>The introduction and the scrolling list of steps.</summary>
    private static DockPanel Body(Control list) => new()
    {
        Margin = new Thickness(16, 4, 16, 8),
        Children =
        {
            Ui.Docked(new TextBlock
            {
                Text = "Everything here is optional; you can start timing right away (Space starts and splits). Find this window again in the " +
                       "timer menu → Getting Started. Guides: docs/quick-start.md.",
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 12),
            }.Classes("muted"), Dock.Top),
            new ScrollViewer { Content = list },
        },
    };
}
