using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using LinuxSplit.Configuration;

namespace LinuxSplit.Desktop;

/// <summary>
/// Help files installed with the application (docs/, LICENSE, THIRD_PARTY_NOTICES.md next to the executable; see
/// LinuxSplit.Desktop.csproj). They open in the desktop's default application for the file type.
/// </summary>
public static class Help
{
    public const string Documentation = "docs/README.md";
    public const string Troubleshooting = "docs/troubleshooting.md";
    public const string Licence = "LICENSE";
    public const string Notices = "THIRD_PARTY_NOTICES.md";

    /// <summary>For tests: replaces opening a file with the desktop (nothing is launched on the test machine).</summary>
    internal static Func<string, bool>? OpenForTests { get; set; }

    /// <summary>The installed file, or null when this build does not include it.</summary>
    public static string? Find(string relative)
    {
        string path = Path.Combine(AppContext.BaseDirectory, relative.Replace('/', Path.DirectorySeparatorChar));
        return File.Exists(path) ? path : null;
    }

    /// <summary>Opens an installed help file; false (and a message) when it is missing or cannot be opened.</summary>
    public static async Task<bool> OpenAsync(TopLevel? owner, string relative)
    {
        if (Find(relative) is not { } path)
        {
            if (owner is Window w) await Dialogs.Message(w, "Help", $"{relative} is not installed with this build. The guides are in the docs/ folder of the source.");
            return false;
        }
        if (OpenForTests is { } open) return open(path);
        bool opened = owner is not null && await owner.Launcher.LaunchFileInfoAsync(new FileInfo(path));
        if (!opened && owner is Window window) await Dialogs.Message(window, "Help", $"No application could open {path}.");
        return opened;
    }
}

/// <summary>About LinuXSplit: version and build, licence, third-party notices.</summary>
public sealed class AboutWindow : Window
{
    public AboutWindow()
    {
        Title = "About LinuXSplit";
        Width = 520;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        Icon = Branding.WindowIcon();
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var licence = Ui.SecondaryButton("Licence");
        licence.Click += async (_, _) => await Help.OpenAsync(this, Help.Licence);
        licence.IsEnabled = Help.Find(Help.Licence) is not null;
        var notices = Ui.SecondaryButton("Third-party notices");
        notices.Click += async (_, _) => await Help.OpenAsync(this, Help.Notices);
        notices.IsEnabled = Help.Find(Help.Notices) is not null;
        var close = Ui.Primary("Close");
        close.Click += (_, _) => Close();
        close.IsDefault = true;
        close.IsCancel = true;
        var version = new SelectableTextBlock { Text = AppInfo.Describe(), TextWrapping = TextWrapping.Wrap, FontSize = 12 }.Classes("muted");
        Content = new DockPanel
        {
            Children =
            {
                Ui.Docked(Ui.Header("LinuXSplit", AppInfo.Version), Dock.Top),
                new StackPanel
                {
                    Margin = new Thickness(16), Spacing = 12,
                    Children =
                    {
                        new TextBlock { Text = "A speedrunning timer with LiveSplit compatibility, autosplitters and stream overlays.", TextWrapping = TextWrapping.Wrap },
                        version,
                        new TextBlock { Text = "Copyright (C) 2026 the LinuXSplit contributors. Free software under the GNU General Public License, " +
                                               "version 3 or later (GPL-3.0-or-later), with no warranty.", TextWrapping = TextWrapping.Wrap },
                        new TextBlock { Text = "Includes third-party components under their own licences (MIT, Apache-2.0, SIL OFL 1.1).", TextWrapping = TextWrapping.Wrap }.Classes("muted"),
                        new DockPanel
                        {
                            Margin = new Thickness(0, 4, 0, 0),
                            Children =
                            {
                                Ui.Docked(close, Dock.Right),
                                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { licence, notices } },
                            },
                        },
                    },
                },
            },
        };
    }
}
