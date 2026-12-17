using Avalonia;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;

namespace LinuxSplit.Desktop;

public static partial class DesktopSelfTest
{
    /// <summary>Every semantic token that windows use through Ui.cs or styles (Styles/LinuXSplitTheme.axaml).</summary>
    internal static readonly string[] DesignTokens =
    [
        "Lxs.Surface.App", "Lxs.Surface.Sunken", "Lxs.Surface.Panel", "Lxs.Surface.Elevated", "Lxs.Surface.Hover", "Lxs.Surface.Pressed",
        "Lxs.Text.Primary", "Lxs.Text.Secondary", "Lxs.Text.Muted", "Lxs.Text.Disabled", "Lxs.Text.OnAccent",
        "Lxs.Border.Default", "Lxs.Border.Strong", "Lxs.Border.Separator",
        "Lxs.Accent.Default", "Lxs.Accent.Hover", "Lxs.Accent.Pressed", "Lxs.Accent.Subtle", "Lxs.Accent.SubtleHover", "Lxs.Accent.Text", "Lxs.Focus",
        "Lxs.Status.Success", "Lxs.Status.SuccessSubtle", "Lxs.Status.Warning", "Lxs.Status.WarningSubtle", "Lxs.Status.Error", "Lxs.Status.ErrorSubtle",
        "Lxs.Status.Info", "Lxs.Status.InfoSubtle", "Lxs.Status.Neutral", "Lxs.Preview",
    ];

    /// <summary>WCAG relative-luminance contrast ratio.</summary>
    internal static double Contrast(Color a, Color b)
    {
        static double L(Color c)
        {
            static double Ch(byte v) { double s = v / 255.0; return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }
            return 0.2126 * Ch(c.R) + 0.7152 * Ch(c.G) + 0.0722 * Ch(c.B);
        }
        double la = L(a), lb = L(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    /// <summary>
    /// The Split Ring design system (UI-A/UI-B): tokens resolve to real resources (not the fallback), text and status
    /// colours are readable on every surface they are used on, shared dialogs are safe for destructive actions, and the
    /// Settings window's search and section reset work on the real window.
    /// </summary>
    private static void DesignSystem(MainWindow window, AppController app, Action<bool, string> check)
    {
        // ---- Tokens
        var missing = DesignTokens.Where(k => Application.Current?.TryGetResource(k, null, out var v) != true || v is not ISolidColorBrush).ToList();
        check(missing.Count == 0, "design: every semantic token is defined (" + string.Join(", ", missing) + ")");
        Color C(string key) => Application.Current!.TryGetResource(key, null, out var v) && v is ISolidColorBrush b ? b.Color : Colors.Magenta;
        check(Ui.Error is ISolidColorBrush e && e.Color == C("Lxs.Status.Error") && ((ISolidColorBrush)Ui.Accent).Color == C("Lxs.Accent.Default"),
              "design: Ui brushes come from the tokens (one source of colours)");

        // ---- Contrast (WCAG AA 4.5:1 for text; 3:1 for large/bold accents and disabled hints are exempt)
        var lows = new List<string>();
        foreach (string surface in new[] { "Lxs.Surface.App", "Lxs.Surface.Sunken", "Lxs.Surface.Panel", "Lxs.Surface.Elevated" })
            foreach (string text in new[] { "Lxs.Text.Primary", "Lxs.Text.Secondary", "Lxs.Text.Muted", "Lxs.Status.Success", "Lxs.Status.Warning", "Lxs.Status.Error", "Lxs.Status.Info", "Lxs.Accent.Text" })
            {
                double r = Contrast(C(text), C(surface));
                if (r < 4.5) lows.Add($"{text} on {surface} {r:0.0}:1");
            }
        foreach (string kind in new[] { "Success", "Warning", "Error", "Info" })
        {
            double r = Contrast(C("Lxs.Text.Primary"), C($"Lxs.Status.{kind}Subtle"));
            if (r < 4.5) lows.Add($"text on {kind} banner {r:0.0}:1");
        }
        double onAccent = Contrast(C("Lxs.Text.OnAccent"), C("Lxs.Accent.Default"));
        if (onAccent < 4.5) lows.Add($"primary button text {onAccent:0.0}:1");
        check(lows.Count == 0, "design: text and status colours reach 4.5:1 on their surfaces (" + string.Join("; ", lows) + ")");

        // ---- Shared dialogs: destructive questions default to Cancel; ordinary questions to the action.
        var auto = Dialogs.AutoAnswer;
        Dialogs.AutoAnswer = null;
        try
        {
            foreach (var (ok, destructive) in new[] { ("Delete", true), ("Reset", true), ("Import", false) })
            {
                var task = Dialogs.Ask(window, "Test question", "Body text.", ok, "Cancel", details: ok == "Import" ? "line 1\nline 2" : null);
                for (int i = 0; i < 40 && Dialogs.Current is null; i++) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(5); }
                if (Dialogs.Current is not { } d) { check(false, $"design: the {ok} dialog opened"); continue; }
                var buttons = d.GetLogicalDescendants().OfType<Button>().Where(b => b.Content is "Cancel" || Equals(b.Content, ok)).ToList();
                var action = buttons.FirstOrDefault(b => Equals(b.Content, ok));
                var cancel = buttons.FirstOrDefault(b => b.Content is "Cancel");
                bool ordered = buttons.Count == 2 && buttons[0] == cancel; // Cancel left of the action
                check(action is not null && cancel is not null && ordered && cancel.IsCancel &&
                      (destructive ? cancel.IsDefault && !action.IsDefault && action.Classes.Contains("danger") : action.IsDefault && action.Classes.Contains("primary")) &&
                      d.GetLogicalDescendants().OfType<TextBlock>().Any(t => t.Text == "Test question" && t.Classes.Contains("heading")) &&
                      (ok != "Import" || d.GetLogicalDescendants().OfType<Expander>().Any(x => x.Header as string == "Technical details")),
                      $"design: '{ok}' dialog: heading, Cancel then {ok}, {(destructive ? "red action and Cancel as the default (Enter never destroys)" : "the action as the default")}" +
                      (ok == "Import" ? ", copyable technical details" : ""));
                d.Close();
                for (int i = 0; i < 20 && !task.IsCompleted; i++) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(5); }
                check(task.IsCompleted && !task.Result, $"design: closing the '{ok}' dialog answers no");
            }
        }
        finally { Dialogs.AutoAnswer = auto; }

        // ---- Settings: search across sections, opening a result, section reset with confirmation.
        var settings = new SettingsWindow(app);
        settings.Show();
        Pump();
        try
        {
            settings.Search("redraw");
            var results = (settings.SearchResults.ItemsSource as IEnumerable<string>)?.ToList() ?? [];
            check(settings.SearchResults.IsVisible && results.Any(r => r.Contains("Redraw rate") && r.EndsWith("— General")),
                  "design: settings search finds 'Redraw rate (FPS)' in General (" + string.Join(" | ", results.Take(3)) + ")");
            settings.Search("simple sum");
            results = (settings.SearchResults.ItemsSource as IEnumerable<string>)?.ToList() ?? [];
            bool dimmed = settings.GetLogicalDescendants().OfType<Button>().Where(b => b.Classes.Contains("nav")).Count(b => b.Classes.Contains("dimmed")) >= 5;
            check(results.Any(r => r.EndsWith("— Comparisons & saving")) && dimmed, "design: searching 'simple sum' finds Comparisons & saving and dims unrelated sections");
            settings.SearchBox.Text = "simple sum";
            Pump();
            settings.SearchResults.SelectedIndex = 0;
            settings.SearchResults.RaiseEvent(new Avalonia.Input.KeyEventArgs { RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Enter });
            Pump(6);
            check(settings.Current == "Comparisons & saving", "design: Enter on a search result opens its section (" + settings.Current + ")");
            settings.Search("zzzz-nothing");
            results = (settings.SearchResults.ItemsSource as IEnumerable<string>)?.ToList() ?? [];
            check(results.SequenceEqual(["No matching settings"]) && !settings.SearchResults.IsEnabled, "design: a search without matches says so");
            settings.Search("");
            check(!settings.SearchResults.IsVisible, "design: clearing the search hides the results");

            int oldFps = app.Settings.Fps;
            app.Settings.Fps = 77;
            Dialogs.AutoAnswer = (title, _) => title == "Reset General settings?";
            settings.Show("General");
            Pump();
            var reset = settings.GetLogicalDescendants().OfType<Button>().FirstOrDefault(b => b.Content as string == "Reset to defaults…");
            reset?.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Pump(6);
            check(reset is not null && reset.Classes.Contains("danger") && app.Settings.Fps == 30, $"design: General → Reset to defaults… (confirmed) restores 30 FPS ({app.Settings.Fps})");
            app.Settings.Hotkeys["Reset"] = "F9";
            Dialogs.AutoAnswer = (_, _) => false;
            settings.Show("Hotkeys");
            Pump();
            settings.GetLogicalDescendants().OfType<Button>().First(b => b.Content as string == "Reset to defaults…").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Pump(6);
            check(app.Settings.Hotkeys["Reset"] == "F9", "design: refusing the reset question changes nothing");
            Dialogs.AutoAnswer = (_, _) => true;
            settings.GetLogicalDescendants().OfType<Button>().First(b => b.Content as string == "Reset to defaults…").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Pump(6);
            check(app.Settings.Hotkeys["Reset"] == new LinuxSplit.Configuration.AppSettings().Hotkeys["Reset"], "design: Hotkeys → Reset to defaults… restores the in-window keys");
            app.Settings.Fps = oldFps;
            app.SaveSettings();
        }
        finally
        {
            Dialogs.AutoAnswer = auto;
            settings.Close();
            Pump();
        }
    }
}
