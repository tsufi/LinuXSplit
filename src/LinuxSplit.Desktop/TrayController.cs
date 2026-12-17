using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using LinuxSplit.Integration;

namespace LinuxSplit.Desktop;

/// <summary>
/// The optional tray icon (off by default): show/hide the timer, timer actions, settings, quit. On Linux it uses the
/// StatusNotifierItem protocol (KDE Plasma and most panels; GNOME needs an extension). Minimise to tray hides the
/// timer window when it is minimised.
/// </summary>
public sealed class TrayController(AppController app, Window main, IClassicDesktopStyleApplicationLifetime? lifetime) : IDisposable
{
    private TrayIcon? _icon;

    /// <summary>Why the tray icon could not be created (null = fine or off).</summary>
    public string? Error { get; private set; }
    public bool Shown => _icon is not null;

    public void Apply()
    {
        bool want = app.Settings.Desktop.TrayIcon;
        if (want == (_icon is not null)) return;
        if (!want) { Remove(); return; }
        try
        {
            NativeMenuItem Item(string header, Action action)
            {
                var item = new NativeMenuItem(header);
                item.Click += (_, _) => Dispatcher.UIThread.Post(action);
                return item;
            }
            var menu = new NativeMenu();
            menu.Items.Add(Item("Show / Hide Timer", ToggleWindow));
            menu.Items.Add(new NativeMenuItemSeparator());
            // The same names and availability as the timer's context menu (TimerMenu).
            var timerItems = new (NativeMenuItem Item, Timing.TimerCommand Command)[]
            {
                (Item("Start / Split", () => app.RunHotkeyAction(HotkeyAction.SplitOrStart)), Timing.TimerCommand.SplitOrStart),
                (Item("Pause / Resume", () => app.RunHotkeyAction(HotkeyAction.TogglePause)), Timing.TimerCommand.TogglePause),
                (Item("Reset", () => app.RunHotkeyAction(HotkeyAction.Reset)), Timing.TimerCommand.Reset),
            };
            foreach (var (item, _) in timerItems) menu.Items.Add(item);
            menu.NeedsUpdate += (_, _) => { foreach (var (item, command) in timerItems) item.IsEnabled = app.Engine.CanExecute(command); };
            menu.Items.Add(new NativeMenuItemSeparator());
            menu.Items.Add(Item("Settings…", () => { ShowWindow(); new SettingsWindow(app).Show(main); }));
            menu.Items.Add(Item("Exit LinuXSplit", () => { if (lifetime is not null) lifetime.Shutdown(); else main.Close(); }));
            _icon = new TrayIcon { Icon = Branding.WindowIcon(), ToolTipText = "LinuXSplit", Menu = menu, IsVisible = true };
            _icon.Clicked += (_, _) => ToggleWindow();
            if (Application.Current is { } application) TrayIcon.SetIcons(application, [_icon]);
            Error = null;
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or PlatformNotSupportedException)
        {
            _icon = null;
            Error = "The tray icon is not available on this desktop: " + ex.Message;
            app.AddLog(Error);
        }
    }

    public void ToggleWindow()
    {
        if (main.IsVisible && main.WindowState != WindowState.Minimized) main.Hide();
        else ShowWindow();
    }

    public void ShowWindow()
    {
        main.Show();
        if (main.WindowState == WindowState.Minimized) main.WindowState = WindowState.Normal;
        main.Activate();
    }

    private void Remove()
    {
        if (_icon is null) return;
        _icon.IsVisible = false;
        if (Application.Current is { } application) TrayIcon.SetIcons(application, []);
        _icon.Dispose();
        _icon = null;
        if (!main.IsVisible) ShowWindow(); // never leave the timer unreachable
    }

    public void Dispose() => Remove();
}
