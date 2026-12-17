using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using LinuxSplit.Configuration;
using LinuxSplit.Layout;

namespace LinuxSplit.Desktop;

/// <summary>
/// The LiveSplit autosplitter database: search by game, details (games, source, description, website, support),
/// install into managed storage, and manage installed autosplitters (use, update, roll back, remove). Downloads
/// are marked unverified until approved; nothing is run from here without the approval prompt.
/// </summary>
public sealed class DatabaseWindow : Window
{
    private readonly AppController _app;
    private readonly TextBox _search = new() { PlaceholderText = "Game name, e.g. Resident Evil Requiem" };
    private readonly ListBox _results = new() { Height = 220 };
    private readonly TextBlock _details = new() { TextWrapping = TextWrapping.Wrap };
    private readonly ListBox _installed = new() { Height = 150 };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Opacity = 0.8 };
    private IReadOnlyList<AutosplitterEntry> _entries = [];
    private List<AutosplitterEntry> _shown = [];
    private List<InstalledAutosplitter> _installedList = [];

    public DatabaseWindow(AppController app)
    {
        _app = app;
        Title = "Autosplitter Database";
        Width = 680;
        Height = 760;
        MinWidth = 520;
        MinHeight = 460;
        var refresh = Button("Refresh database", async () => await LoadAsync(refresh: true));
        var install = Button("Install / Update", async () => await InstallAsync());
        var use = Button("Use", async () => await UseAsync());
        var update = Button("Update", async () =>
        {
            if (Selected() is { } a && _entries.FirstOrDefault(e => e.Id == a.Id) is { } entry) await InstallEntryAsync(entry);
            else _status.Text = "Select an installed autosplitter that is still in the database.";
        });
        var rollback = Button("Roll back", () => Manage(a => _app.Autosplitters.Rollback(a.Id), "rolled back"));
        var remove = Button("Remove", () => Manage(a => _app.Autosplitters.Remove(a.Id), "removed"));
        _search.TextChanged += (_, _) => Filter();
        _results.SelectionChanged += (_, _) => ShowDetails();
        Content = new ScrollViewer
        {
            Content = new StackPanel
            {
                Margin = new Thickness(12), Spacing = 8,
                Children =
                {
                    new DockPanel { Children = { Right(refresh), _search } },
                    _status, _results, _details, install,
                    new TextBlock { Text = "Installed (managed storage):", FontWeight = FontWeight.Bold },
                    _installed,
                    new WrapPanel { Children = { use, update, rollback, remove } },
                    new TextBlock
                    {
                        Text = "Downloads are unverified until you approve them when first running them. WebAssembly autosplitters run in a sandbox " +
                               "(read-only game memory, no files unless you allow it, time and memory limits). ASL scripts are isolated but not fully " +
                               "confined yet: only run scripts from authors you trust. Component DLLs are never loaded.",
                        TextWrapping = TextWrapping.Wrap, FontSize = 11, Opacity = 0.7,
                    },
                },
            },
        };
        Opened += async (_, _) => await LoadAsync(refresh: false);
    }

    private static Button Button(string text, Func<Task> action)
    {
        var b = new Button { Content = text };
        b.Click += async (_, _) => await action();
        return b;
    }

    private static Button Button(string text, Action action) => Button(text, () => { action(); return Task.CompletedTask; });

    private static Control Right(Control c)
    {
        DockPanel.SetDock(c, Dock.Right);
        return c;
    }

    internal async Task LoadAsync(bool refresh)
    {
        _status.Text = refresh ? "Downloading the database…" : "Loading…";
        var (entries, fromCache, cached, error) = await Task.Run(() => _app.Autosplitters.LoadDatabase(refresh));
        _entries = entries;
        _status.Text = (error is null ? "" : error + " ") +
                       $"{entries.Count} autosplitters{(fromCache && cached is { } t ? $" (cached {t.ToLocalTime():g}; works offline)" : "")}.";
        Filter();
        RefreshInstalled();
    }

    internal void Search(string text)
    {
        _search.Text = text;
        Filter();
    }

    internal IReadOnlyList<AutosplitterEntry> Shown => _shown;

    private void Filter()
    {
        _shown = [.. AutosplitterDatabase.Search(_entries, _search.Text ?? "").Take(100)];
        _results.ItemsSource = _shown.Select(e => $"{e.Games.FirstOrDefault()} — {e.Support}{(e.IsInstallable ? "" : " ✗")}").ToList();
    }

    private void ShowDetails()
    {
        if (_results.SelectedIndex < 0 || _results.SelectedIndex >= _shown.Count) { _details.Text = ""; return; }
        var e = _shown[_results.SelectedIndex];
        _details.Text = $"Games: {string.Join(", ", e.Games)}\nSource: {e.Source}\nType: {e.Support}\n" +
                        $"Description: {e.Description}\n{(e.Website is { } w ? "Website: " + w + "\n" : "")}Files: {string.Join(", ", e.Urls.Select(u => Path.GetFileName(Uri.UnescapeDataString(u))))}";
    }

    private async Task InstallAsync()
    {
        if (_results.SelectedIndex < 0 || _results.SelectedIndex >= _shown.Count) { _status.Text = "Select an autosplitter first."; return; }
        await InstallEntryAsync(_shown[_results.SelectedIndex]);
    }

    internal async Task<string?> InstallEntryAsync(AutosplitterEntry entry)
    {
        _status.Text = $"Downloading {entry.Urls.Count} file(s) from {entry.Source}…";
        try
        {
            var installed = await Task.Run(() => _app.Autosplitters.Install(entry));
            _status.Text = $"Installed {entry.Games.FirstOrDefault()} ({installed.Versions.Count} version(s) kept){(installed.Approved ? "" : " — unverified until you approve it")}.";
            RefreshInstalled();
            return null;
        }
        catch (Exception ex) when (ex is LayoutFormatException or IOException or HttpRequestException or TaskCanceledException or UnauthorizedAccessException)
        {
            _status.Text = "Install failed (nothing was changed): " + ex.Message;
            return ex.Message;
        }
    }

    private void RefreshInstalled()
    {
        _installedList = [.. _app.Autosplitters.List()];
        _installed.ItemsSource = _installedList.Select(a =>
            $"{a.Games.FirstOrDefault()} — {a.Source} — {(a.Approved ? "✓ approved" : "⚠ unverified")} — version {a.Current}").ToList();
    }

    private InstalledAutosplitter? Selected() =>
        _installed.SelectedIndex >= 0 && _installed.SelectedIndex < _installedList.Count ? _installedList[_installed.SelectedIndex] : null;

    private void Manage(Action<InstalledAutosplitter> action, string what)
    {
        if (Selected() is not { } a) { _status.Text = "Select an installed autosplitter."; return; }
        try
        {
            action(a);
            _status.Text = $"{a.Games.FirstOrDefault()} {what}.";
        }
        catch (Exception ex) when (ex is LayoutFormatException or IOException) { _status.Text = ex.Message; }
        RefreshInstalled();
    }

    /// <summary>Opens the Autosplitter window with the installed script; running it goes through the approval prompt.</summary>
    private Task UseAsync()
    {
        if (Selected() is not { } a || _app.Autosplitters.ScriptPath(a) is not { } script) { _status.Text = "Select an installed autosplitter."; return Task.CompletedTask; }
        new AutosplitterWindow(_app, script).Show(Owner as Window ?? this);
        return Task.CompletedTask;
    }
}
