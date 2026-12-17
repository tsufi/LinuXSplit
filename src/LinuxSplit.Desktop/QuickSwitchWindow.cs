using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using LinuxSplit.Library;
using LinuxSplit.Layout;

namespace LinuxSplit.Desktop;

/// <summary>
/// Splits → Switch Splits… (or its hotkey): favourites, recent splits files and library entries in one searchable list;
/// Enter or double-click opens the selected splits. Opening goes through the same paths as Open Splits and the Game
/// Library: never during an attempt, unsaved changes are asked about first, and the splits' profile (timing method,
/// comparison) is applied after opening.
/// </summary>
internal sealed class QuickSwitchWindow : Window
{
    internal sealed record Item(string Title, string Detail, string? File, long? Entry, bool Favorite)
    {
        public override string ToString() => (Favorite ? "★ " : "") + Title + "  —  " + Detail;
    }

    private readonly AppController _app;
    private readonly MainWindow _main;
    private readonly TextBox _search = Ui.SearchBox("Search game, category or file");
    private readonly ListBox _list = new();
    private readonly TextBlock _status = new TextBlock { TextWrapping = TextWrapping.Wrap }.Classes("muted");
    private List<Item> _all = [];

    public QuickSwitchWindow(AppController app, MainWindow main)
    {
        _app = app;
        _main = main;
        Title = "Switch Splits";
        Width = 560;
        Height = 480;
        MinWidth = 420;
        MinHeight = 320;
        Icon = Branding.WindowIcon();
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Avalonia.Automation.AutomationProperties.SetName(_list, "Splits");
        _search.TextChanged += (_, _) => Filter();
        _search.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Down && _list.ItemCount > 0) { _list.SelectedIndex = Math.Min(_list.ItemCount - 1, _list.SelectedIndex + 1); e.Handled = true; }
            else if (e.Key == Key.Up && _list.ItemCount > 0) { _list.SelectedIndex = Math.Max(0, _list.SelectedIndex - 1); e.Handled = true; }
            else if (e.Key == Key.Enter) { _ = OpenAsync(); e.Handled = true; }
        };
        _list.DoubleTapped += (_, _) => _ = OpenAsync();
        _list.KeyDown += (_, e) => { if (e.Key == Key.Enter) { _ = OpenAsync(); e.Handled = true; } };
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        var open = Ui.Primary("Open");
        open.Click += (_, _) => _ = OpenAsync();
        var close = Ui.SecondaryButton("Close");
        close.Click += (_, _) => Close();
        Content = new DockPanel
        {
            Children =
            {
                Ui.Docked(Ui.Header("Switch Splits", "Favourites, recent files and the Game Library"), Dock.Top),
                Ui.Docked(Ui.Footer(_status, close, open), Dock.Bottom),
                new DockPanel
                {
                    Margin = new Thickness(16, 8, 16, 8),
                    Children = { Ui.Docked(_search, Dock.Top), new Border { Child = _list, Margin = new Thickness(0, 8, 0, 0) }.Classes("table") },
                },
            },
        };
        Opened += (_, _) => { Load(); _search.Focus(); };
    }

    /// <summary>The list: library favourites first, then recent files, then the other library entries (archived ones left out).</summary>
    internal void Load()
    {
        var items = new List<Item>();
        string? problem = null;
        if (_app.UsesLibrary || File.Exists(_app.LibraryPath))
        {
            try
            {
                var runs = _app.WithLibrary(db => db.ListRuns()).Where(r => !r.Archived).ToList();
                items.AddRange(runs.Where(r => r.Favorite).OrderBy(r => r.Game).ThenBy(r => r.Category).Select(Entry));
                items.AddRange(_app.Settings.RecentSplits.Where(File.Exists).Select(FileItem));
                items.AddRange(runs.Where(r => !r.Favorite).OrderBy(r => r.Game).ThenBy(r => r.Category).Select(Entry));
            }
            catch (Exception ex) when (ex is LibraryException or Microsoft.Data.Sqlite.SqliteException or IOException or InvalidOperationException)
            {
                problem = "The Game Library could not be read: " + ex.Message;
                items.AddRange(_app.Settings.RecentSplits.Where(File.Exists).Select(FileItem));
            }
        }
        else items.AddRange(_app.Settings.RecentSplits.Where(File.Exists).Select(FileItem));
        _all = items;
        Filter();
        _status.Text = problem ?? (_app.Engine.Phase != Timing.RunPhase.NotRunning ? "Reset or finish the attempt to switch splits." : $"{items.Count} splits");
    }

    private static Item Entry(RunSummary r) =>
        new(string.IsNullOrEmpty(r.Title) ? $"{r.Game} — {r.Category}" : $"{r.Game} — {r.Category} ({r.Title})", "Game Library", null, r.Id, r.Favorite);

    private static Item FileItem(string path) => new(Path.GetFileNameWithoutExtension(path), "File: " + Path.GetFileName(path), path, null, false);

    private void Filter()
    {
        string q = (_search.Text ?? "").Trim();
        var shown = q.Length == 0 ? _all : _all.Where(i => i.Title.Contains(q, StringComparison.OrdinalIgnoreCase) || i.Detail.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
        _list.ItemsSource = shown;
        if (shown.Count > 0) _list.SelectedIndex = 0;
    }

    internal IReadOnlyList<Item> Shown => (IReadOnlyList<Item>?)_list.ItemsSource ?? [];

    private async Task OpenAsync()
    {
        if (_list.SelectedItem is not Item item) return;
        if (_app.Engine.Phase != Timing.RunPhase.NotRunning)
        {
            _status.Text = "Reset or finish the attempt to switch splits (nothing was changed).";
            return;
        }
        if (item.File is { } file)
        {
            await _main.OpenSplitsFileAsync(file);
            if (_app.Settings.CurrentSplitsPath == Path.GetFullPath(file)) Close();
        }
        else if (item.Entry is { } id)
        {
            if (!await _main.ConfirmDiscardAsync()) return;
            if (_app.OpenLibraryEntry(id) is { } error) _status.Text = error;
            else Close();
        }
    }
}
