using System.Runtime.InteropServices;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using LinuxSplit.Configuration;
using LinuxSplit.Library;
using LinuxSplit.Layout;

namespace LinuxSplit.Desktop;

/// <summary>
/// Help → Diagnostics…: a report for bug reports, shown before anything is copied so it can be read first. It has the
/// version, system, storage, autosplitter, hotkey and server states and the recent log — not run history, splits
/// contents or settings values. Tokens are replaced, the home folder becomes "~", other paths keep only their last
/// part, and network addresses are left out unless "Include network addresses" is ticked. Nothing is sent anywhere.
/// </summary>
internal sealed class DiagnosticsWindow : Window
{
    private readonly AppController _app;
    private readonly TextBox _text = new() { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, FontFamily = Branding.MonoFont, FontSize = 12 };
    private readonly CheckBox _addresses = new() { Content = "Include network addresses" };
    private readonly TextBlock _status = new TextBlock().Classes("muted");

    public DiagnosticsWindow(AppController app)
    {
        _app = app;
        Title = "Diagnostics";
        Width = 760;
        Height = 620;
        MinWidth = 520;
        MinHeight = 360;
        Icon = Branding.WindowIcon();
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Avalonia.Automation.AutomationProperties.SetName(_text, "Diagnostic report");
        _addresses.IsCheckedChanged += (_, _) => Refresh();
        var copy = Ui.Primary("Copy");
        copy.Click += async (_, _) =>
        {
            if (Clipboard is { } clipboard) { await Avalonia.Input.Platform.ClipboardExtensions.SetTextAsync(clipboard, _text.Text ?? ""); _status.Text = "Copied. Read it before you share it."; }
        };
        var save = Ui.SecondaryButton("Save…");
        save.Click += async (_, _) =>
        {
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions { Title = "Save diagnostics", SuggestedFileName = "linuxsplit-diagnostics.txt", DefaultExtension = "txt" });
            if (file?.TryGetLocalPath() is { } path)
            {
                try { ConfigStore.WriteAtomic(path, _text.Text ?? ""); _status.Text = "Saved."; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _status.Text = "Not saved: " + ex.Message; }
            }
        };
        var close = Ui.SecondaryButton("Close");
        close.Click += (_, _) => Close();
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        Content = new DockPanel
        {
            Children =
            {
                Ui.Docked(Ui.Header("Diagnostics", "For bug reports. Nothing is sent: copy or save it yourself."), Dock.Top),
                Ui.Docked(Ui.Footer(_status, close, save, copy), Dock.Bottom),
                new DockPanel
                {
                    Margin = new Thickness(16, 8, 16, 8),
                    Children =
                    {
                        Ui.Docked(new StackPanel
                        {
                            Spacing = 6, Margin = new Thickness(0, 0, 0, 8),
                            Children =
                            {
                                Ui.MutedText("Tokens, your home folder and other paths are hidden. Network addresses are hidden unless you include them."),
                                _addresses,
                            },
                        }, Dock.Top),
                        _text,
                    },
                },
            },
        };
        Refresh();
    }

    internal string Report => _text.Text ?? "";

    internal void Refresh() => _text.Text = Build(_app, _addresses.IsChecked == true);

    internal static string Build(AppController app, bool includeAddresses)
    {
        var s = app.Settings;
        var b = new StringBuilder();
        b.AppendLine("LinuXSplit diagnostics");
        b.AppendLine(AppInfo.Describe());
        b.AppendLine($"System: {RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture}), .NET {Environment.Version}");
        b.AppendLine($"Session: {Environment.GetEnvironmentVariable("XDG_SESSION_TYPE") ?? "unknown"}, desktop {Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP") ?? "unknown"}");
        b.AppendLine();
        b.AppendLine("Storage");
        b.AppendLine($"  splits kept as: {(app.UsesLibrary ? "splits library (experimental SQLite)" : ".lss files (default)")}; SQLite {Safe(() => LibraryDatabase.SqliteVersion)}");
        if (app.UsesLibrary || File.Exists(app.LibraryPath))
            b.AppendLine($"  library: format {Safe(() => LibraryDatabase.FileVersion(app.LibraryPath).ToString())}, " +
                         $"{Safe(() => (new FileInfo(app.LibraryPath).Length / 1048576.0).ToString("0.0") + " MiB")}, {Safe(() => app.WithLibrary(db => db.ListRuns().Count).ToString())} entries");
        var run = app.Engine.Run;
        b.AppendLine($"  splits in use: {run.Segments.Count} segments, {run.AttemptHistory.Count} recorded attempts, " +
                     $"{(run.Segments.Count > 0 && run.Segments[0].SegmentHistory.IsStoredView ? "history in the library" : "history in memory")}, " +
                     $"{(app.UnsavedChanges ? "unsaved changes" : "saved")}");
        b.AppendLine($"  timer: {app.Engine.Phase}, {app.Engine.TimingMethod}, comparison {app.Engine.Comparison}; comparisons calculating: {app.Engine.ComparisonsCalculating}" +
                     (app.Engine.LastCalculationError is { } err ? $"; last calculation error: {err}" : ""));
        b.AppendLine();
        b.AppendLine("Autosplitter");
        b.AppendLine($"  {(app.CurrentModeDecision is { } d ? d.ToString() : "no mode decided")}");
        b.AppendLine();
        b.AppendLine("Hotkeys and servers");
        b.AppendLine($"  global hotkeys: {(s.GlobalHotkeys.Enabled ? "enabled" : "off")}, state {Safe(() => app.GlobalHotkeys.Status.State.ToString())}");
        b.AppendLine($"  web displays: {(s.Web.Enabled ? "on" : "off")}, port {s.Web.Port}, {(s.Web.AllowLan ? "LAN" : "this computer only")}, {s.Web.Displays.Count} displays");
        b.AppendLine($"  LiveSplit Server: {(s.LiveSplitServer.Enabled ? "on" : "off")}, port {s.LiveSplitServer.Port}");
        b.AppendLine($"  integration API: {(s.Integration.Enabled ? "on" : "off")}, port {s.Integration.Port}");
        b.AppendLine();
        b.AppendLine("Recent log");
        foreach (var line in app.AutosplitterLog.TakeLast(80)) b.AppendLine("  " + line);
        return DiagnosticText.Redact(b.ToString(), DiagnosticText.SecretsOf(s), Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), includeAddresses);
    }

    private static string Safe(Func<string> value)
    {
        try { return value(); }
        catch (Exception ex) { return "unavailable (" + ex.GetType().Name + ")"; }
    }
}
