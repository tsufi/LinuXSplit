using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using LinuxSplit.Library;

namespace LinuxSplit.Desktop;

/// <summary>
/// Game Library (Splits → Game Library…, experimental SQLite storage): every set of splits in the library, by game and
/// category, with search, favourites and archive. Open loads an entry into the timer; Import adds .lss files (with a
/// preview and duplicate check; the files are not changed); Export writes LiveSplit .lss copies; Remove deletes an
/// entry from the library only (files outside it are never touched). Nothing here runs automatically.
/// </summary>
internal sealed class GameLibraryWindow : Window
{
    private readonly AppController _app;
    private readonly MainWindow _main;
    private readonly VirtualTable _table = new() { EmptyText = "No splits in the library yet. Use Import… to add LiveSplit .lss files." };
    private readonly TextBox _search = Ui.SearchBox("Search game, category or title");
    private readonly CheckBox _archived = new() { Content = "Show archived" };
    private readonly TextBlock _details = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Opacity = 0.8 };
    private IReadOnlyList<RunSummary> _all = [];
    private readonly Button _open = Ui.Primary("Open");
    private readonly Button _export = Ui.SecondaryButton("Export…");
    private readonly Button _analytics = Ui.SecondaryButton("Analytics…");
    private readonly Button _favorite = Ui.SecondaryButton("Favourite");
    private readonly Button _archive = Ui.SecondaryButton("Archive");
    private readonly Button _rename = Ui.SecondaryButton("Title…");
    private readonly Button _remove = Ui.DangerButton("Remove…");

    public GameLibraryWindow(AppController app, MainWindow main)
    {
        _app = app;
        _main = main;
        Title = "Game Library";
        Width = 940;
        Height = 620;
        MinWidth = 640;
        MinHeight = 420;
        Icon = Branding.WindowIcon();
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        _table.SetColumns(
        [
            new("★", 30, i => _all[i].Favorite ? "★" : "", Color: _ => Ui.Gold, Sort: (a, b) => _all[a].Favorite.CompareTo(_all[b].Favorite)),
            new("Game", 220, i => _all[i].Game, Sort: (a, b) => string.Compare(_all[a].Game, _all[b].Game, StringComparison.CurrentCultureIgnoreCase)),
            new("Category", 170, i => _all[i].Category, Sort: (a, b) => string.Compare(_all[a].Category, _all[b].Category, StringComparison.CurrentCultureIgnoreCase)),
            new("Title", 120, i => _all[i].Title + (_all[i].Archived ? " (archived)" : ""), Color: i => _all[i].Archived ? Ui.Muted : null),
            new("Segments", 76, i => _all[i].Segments.ToString(CultureInfo.CurrentCulture), true, Sort: (a, b) => _all[a].Segments.CompareTo(_all[b].Segments)),
            new("Attempts", 80, i => _all[i].AttemptCount.ToString("N0", CultureInfo.CurrentCulture), true, Sort: (a, b) => _all[a].AttemptCount.CompareTo(_all[b].AttemptCount)),
            new("Changed", 140, i => _all[i].ModifiedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.CurrentCulture), Sort: (a, b) => _all[a].ModifiedUtc.CompareTo(_all[b].ModifiedUtc)),
        ]);
        Avalonia.Automation.AutomationProperties.SetName(_table, "Library entries");
        _table.SelectionChanged += ShowSelection;
        _table.Activated += row => _ = OpenAsync();
        _table.DeleteRequested += () => _ = RemoveAsync();
        _search.TextChanged += (_, _) => Filter();
        _archived.IsCheckedChanged += (_, _) => Filter();

        var import = Ui.SecondaryButton("Import…");
        import.Click += async (_, _) => await ImportAsync();
        _open.Click += async (_, _) => await OpenAsync();
        _export.Click += async (_, _) => { if (Selected() is { } s) await ExportDialog.ShowAsync(this, _app, s); };
        _analytics.Click += (_, _) => { if (Selected() is { } s) new AnalyticsWindow(_app, s.Id).Show(this); };
        _favorite.Click += (_, _) => Change(s => _app.WithLibrary(db => db.SetFavorite(s.Id, !s.Favorite)));
        _archive.Click += (_, _) => Change(s => _app.WithLibrary(db => db.SetArchived(s.Id, !s.Archived)));
        _rename.Click += async (_, _) =>
        {
            if (Selected() is not { } s) return;
            if (await Prompt.Text(this, "Entry title", "A title to tell apart splits of the same category (optional):", s.Title) is { } title)
                Change(e => _app.WithLibrary(db => db.SetTitle(e.Id, title.Trim())));
        };
        _remove.Click += async (_, _) => await RemoveAsync();

        var toolbar = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 8, LineSpacing = 8, Children = { _search, _archived, import } };
        _search.Width = 280;
        _archived.VerticalAlignment = VerticalAlignment.Center;
        var actions = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 8, LineSpacing = 8, Children = { _open, _export, _analytics, _favorite, _archive, _rename, _remove } };
        var detailsPanel = Ui.Panel(new StackPanel { Spacing = 8, Children = { _details, actions } }, "Selected");
        var close = Ui.SecondaryButton("Close");
        close.Click += (_, _) => Close();
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        Content = new DockPanel
        {
            Children =
            {
                Ui.Docked(Ui.Header("Game Library", "Experimental"), Dock.Top),
                Ui.Docked(Ui.Footer(_status, close), Dock.Bottom),
                new DockPanel
                {
                    Margin = new Thickness(16, 8, 16, 8),
                    Children =
                    {
                        Ui.Docked(toolbar, Dock.Top),
                        Ui.Docked(detailsPanel, Dock.Bottom),
                        new Border { Child = _table, Margin = new Thickness(0, 8, 0, 8) }.Classes("table"),
                    },
                },
            },
        };
        Opened += (_, _) => Reload();
    }

    private RunSummary? Selected() => _table.CurrentItem is >= 0 and var i && i < _all.Count ? _all[i] : null;

    internal void Reload()
    {
        try
        {
            _all = _app.WithLibrary(db => db.ListRuns());
            Filter();
            _status.Text = $"{_all.Count} entries in {_app.LibraryPath}";
        }
        catch (Exception ex) when (ex is LibraryException or Microsoft.Data.Sqlite.SqliteException or IOException or UnauthorizedAccessException)
        {
            _all = [];
            _table.SetRows([]);
            _status.Text = "The library could not be opened: " + ex.Message + " The file was not changed (Settings → Storage has the backups).";
        }
        ShowSelection();
    }

    private void Filter()
    {
        string q = _search.Text?.Trim() ?? "";
        bool archived = _archived.IsChecked == true;
        _table.SetRows(Enumerable.Range(0, _all.Count).Where(i =>
            (archived || !_all[i].Archived) &&
            (q.Length == 0 || $"{_all[i].Game} {_all[i].Category} {_all[i].Title}".Contains(q, StringComparison.CurrentCultureIgnoreCase))));
        ShowSelection();
    }

    private void ShowSelection()
    {
        var s = Selected();
        foreach (var b in new[] { _open, _export, _analytics, _favorite, _archive, _rename, _remove }) b.IsEnabled = s is not null;
        if (s is null) { _details.Text = "Select an entry."; return; }
        _favorite.Content = s.Favorite ? "Unfavourite" : "Favourite";
        _archive.Content = s.Archived ? "Unarchive" : "Archive";
        bool current = _app.Settings.Storage.CurrentEntry == s.Uuid;
        _details.Text = $"{s.Game} — {s.Category}{(s.Title.Length > 0 ? $" ({s.Title})" : "")}{(current ? "   • open in the timer" : "")}\n" +
                        $"{s.Segments} segments, {s.AttemptCount:N0} attempts ({s.HistoryAttempts:N0} in the history). " +
                        $"Added {s.CreatedUtc.ToLocalTime():yyyy-MM-dd HH:mm}, changed {s.ModifiedUtc.ToLocalTime():yyyy-MM-dd HH:mm}." +
                        (s.SourcePath is { } src ? $"\nImported from {src} (that file is not changed by the library)." : "");
    }

    private void Change(Action<RunSummary> change)
    {
        if (Selected() is not { } s) return;
        try { change(s); }
        catch (Exception ex) when (ex is LibraryException or Microsoft.Data.Sqlite.SqliteException) { _status.Text = ex.Message; }
        int index = _table.CurrentItem;
        Reload();
        if (index >= 0) _table.SelectItems([index]);
    }

    private async Task OpenAsync()
    {
        if (Selected() is not { } s) return;
        if (!await _main.ConfirmDiscardAsync()) return;
        if (_app.OpenLibraryEntry(s.Id) is { } error) await Dialogs.Message(this, "Open splits", error);
        else Reload();
    }

    private async Task RemoveAsync()
    {
        if (Selected() is not { } s) return;
        if (_app.Settings.Storage.CurrentEntry == s.Uuid)
        {
            await Dialogs.Message(this, "Remove from the library", "These splits are open in the timer. Open other splits first.");
            return;
        }
        if (!await Dialogs.Ask(this, "Remove from the library?",
            $"{s.Game} — {s.Category}: {s.AttemptCount:N0} attempts and their history are removed from the library. A backup of the library is made first.\n\n" +
            "Files outside the library (such as the .lss it was imported from) are not touched.", "Remove", "Cancel", destructive: true)) return;
        try
        {
            await Task.Run(() =>
            {
                _app.BackupLibrary("before-remove");
                _app.WithLibrary(db => db.Remove(s.Id));
            });
            _app.AddLog($"removed {s.Game} — {s.Category} from the library");
        }
        catch (Exception ex) when (ex is LibraryException or Microsoft.Data.Sqlite.SqliteException or IOException) { await Dialogs.Message(this, "Remove failed", ex.Message); }
        Reload();
    }

    internal async Task ImportAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Import splits into the library", AllowMultiple = false, FileTypeFilter = [new FilePickerFileType("LiveSplit splits") { Patterns = ["*.lss"] }],
        });
        if (files.Count == 0 || files[0].TryGetLocalPath() is not { } path) return;
        if (await ImportDialog.ShowAsync(this, _app, path) is { } id)
        {
            Reload();
            int index = _all.ToList().FindIndex(s => s.Id == id);
            if (index >= 0) _table.SelectItems([index]);
        }
    }
}

/// <summary>Import preview: what the file holds, duplicates already in the library, then a cancellable import with progress.</summary>
internal static class ImportDialog
{
    public static async Task<long?> ShowAsync(Window owner, AppController app, string path)
    {
        AppController.ImportPreview preview;
        // The file is read as a stream for the preview (large files take a while): progress and Cancel.
        using (var reading = new ProgressWindow(owner, "Reading", $"Reading {Path.GetFileName(path)}…"))
        {
            var bytes = new Progress<LinuxSplit.Configuration.LssProgress>(p => reading.Show(p.TotalBytes > 0 ? (double)p.Bytes / p.TotalBytes : 0,
                $"Reading {Path.GetFileName(path)}… {p.Bytes / 1048576.0:N0} of {p.TotalBytes / 1048576.0:N0} MiB, {p.Records:N0} records"));
            try { preview = await Task.Run(() => app.PreviewImport(path, bytes, reading.Token)); }
            catch (OperationCanceledException) { return null; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Layout.LayoutFormatException or LibraryException or Microsoft.Data.Sqlite.SqliteException)
            {
                reading.Close();
                await Dialogs.Message(owner, "Import splits", $"{Path.GetFileName(path)} could not be read: {ex.Message}");
                return null;
            }
        }
        var run = preview.Run;
        string text = $"{run.GameName} — {run.CategoryName}\n{run.Segments.Count} segments, {run.AttemptCount:N0} attempts, " +
                      $"{run.AttemptHistory.Count:N0} in the attempt history, {preview.HistoryEntries:N0} segment times.\n\n{preview.Report.Describe()}";
        if (preview.Duplicates.Count > 0)
            text += "\n\nAlready in the library:\n" + string.Join("\n", preview.Duplicates.Select(d =>
                $"• {d.Game} — {d.Category}{(d.Title.Length > 0 ? $" ({d.Title})" : "")}, {d.AttemptCount:N0} attempts" +
                (d.SourceSha256 == preview.Sha256 ? " — the same file" : " — the same splits"))) +
                "\nImporting again adds a separate entry; histories are never merged.";
        text += "\n\nThe file is copied into the library and checked; the file itself is not changed.";
        if (!await Dialogs.Ask(owner, "Import into the library?", text, preview.Duplicates.Count > 0 ? "Import as a separate entry" : "Import", "Cancel")) return null;

        using var window = new ProgressWindow(owner, "Importing", $"Importing {Path.GetFileName(path)}…");
        var started = System.Diagnostics.Stopwatch.StartNew();
        var progress = new Progress<double>(p => window.Show(p, $"Importing {Path.GetFileName(path)}… {p:P0}, {started.Elapsed:m\\:ss}"));
        var task = Task.Run(() => app.Import(preview, "", progress, window.Token));
        try
        {
            long id = await task;
            return id;
        }
        catch (OperationCanceledException)
        {
            await Dialogs.Message(owner, "Import cancelled", "Nothing was added to the library.");
            return null;
        }
        catch (Exception ex) when (ex is LibraryException or Microsoft.Data.Sqlite.SqliteException or IOException)
        {
            await Dialogs.Message(owner, "Import failed", ex.Message + "\nNothing was added to the library.");
            return null;
        }
    }
}

/// <summary>A small modal window with a label, a progress bar and Cancel (long library operations).</summary>
internal sealed class ProgressWindow : IDisposable
{
    private readonly Window _window;
    private readonly ProgressBar _bar = new() { Minimum = 0, Maximum = 1, Height = 8, MinWidth = 420 };
    private readonly TextBlock _label;
    private readonly CancellationTokenSource _cts = new();
    private bool _closed;

    public ProgressWindow(Window owner, string title, string text)
    {
        _label = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 460 };
        var cancel = Ui.SecondaryButton("Cancel");
        cancel.Click += (_, _) => { _cts.Cancel(); _label.Text = "Cancelling…"; };
        _window = new Window
        {
            Title = title, SizeToContent = SizeToContent.WidthAndHeight, CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel { Margin = new Thickness(20), Spacing = 12, Children = { _label, _bar, cancel } },
        };
        if (Dialogs.AutoAnswer is null) _ = _window.ShowDialog(owner);
    }

    public CancellationToken Token => _cts.Token;

    /// <summary>Shows progress (any thread).</summary>
    public void Show(double fraction, string text) => Dispatcher.UIThread.Post(() =>
    {
        if (_closed || _cts.IsCancellationRequested) return;
        _bar.Value = fraction;
        _label.Text = text;
    });

    public void Close()
    {
        if (_closed) return;
        _closed = true;
        _window.Close();
    }

    public void Dispose()
    {
        Close();
        _cts.Dispose();
    }
}

/// <summary>Splits → Export LiveSplit Splits… (and the library's Export): what to include, then where.</summary>
internal static class ExportDialog
{
    public static async Task ShowAsync(Window owner, AppController app, RunSummary? entry = null)
    {
        var attempts = new CheckBox { Content = "Attempt history", IsChecked = true };
        var segments = new CheckBox { Content = "Segment history (every segment time of every attempt)", IsChecked = true };
        var icons = new CheckBox { Content = "Icons", IsChecked = true };
        var asl = new CheckBox { Content = "Autosplitter settings", IsChecked = true };
        var ok = Ui.Primary("Choose file…");
        var cancel = Ui.SecondaryButton("Cancel");
        bool chosen = false;
        var window = new Window
        {
            Title = "Export LiveSplit Splits", SizeToContent = SizeToContent.WidthAndHeight, CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Thickness(20), Spacing = 10,
                Children =
                {
                    new TextBlock { Text = entry is null ? "A LiveSplit .lss copy of the splits in use." : $"A LiveSplit .lss copy of {entry.Game} — {entry.Category}.", TextWrapping = TextWrapping.Wrap, MaxWidth = 460 },
                    new TextBlock { Text = "Segment names, personal best, best segments and custom comparisons are always included. With everything ticked the file is a complete, lossless copy.", TextWrapping = TextWrapping.Wrap, MaxWidth = 460 }.Classes("muted"),
                    attempts, segments, icons, asl,
                    new TextBlock { Text = "The splits in use stay where they are; an existing file is backed up before it is replaced.", TextWrapping = TextWrapping.Wrap, MaxWidth = 460 }.Classes("muted"),
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel, ok } },
                },
            },
        };
        ok.Click += (_, _) => { chosen = true; window.Close(); };
        cancel.Click += (_, _) => window.Close();
        if (Dialogs.AutoAnswer is { } auto) chosen = auto("Export LiveSplit Splits", "");
        else await window.ShowDialog(owner);
        if (!chosen) return;
        var options = new AppController.ExportOptions(attempts.IsChecked == true, segments.IsChecked == true, icons.IsChecked == true, asl.IsChecked == true);
        var run = app.Engine.Run;
        string name = entry is null ? $"{run.GameName} - {run.CategoryName}" : $"{entry.Game} - {entry.Category}";
        var file = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export LiveSplit splits", DefaultExtension = "lss",
            SuggestedFileName = name.Trim(' ', '-') is { Length: > 0 } n ? n + ".lss" : "splits.lss",
            FileTypeChoices = [new FilePickerFileType("LiveSplit splits") { Patterns = ["*.lss"] }],
        });
        if (file?.TryGetLocalPath() is not { } path) return;
        string? error;
        using (var writing = new ProgressWindow(owner, "Exporting", $"Writing {Path.GetFileName(path)}…"))
        {
            var bytes = new Progress<long>(b => writing.Show(0, $"Writing {Path.GetFileName(path)}… {b / 1048576.0:N0} MiB"));
            try { error = await Task.Run(() => entry is null ? app.ExportSplits(path, options) : app.ExportLibraryEntry(entry.Id, path, options, bytes, writing.Token)); }
            catch (OperationCanceledException) { error = "Export cancelled. An existing file was left as it was."; }
        }
        await Dialogs.Message(owner, "Export LiveSplit Splits", error ?? $"Exported to {path} and checked.");
    }
}
