using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;

namespace LinuxSplit.Desktop;

public static partial class DesktopSelfTest
{
    /// <summary>
    /// Keyboard navigation (UI-F): in every main window, every Settings section and the shared dialogs, Tab reaches
    /// every visible, enabled button, text box, check box, combo box, slider and number field. Controls inside list
    /// items are reached with the arrow keys instead (the list itself is one Tab stop), so they are not required here.
    /// </summary>
    private static void KeyboardNavigation(MainWindow main, AppController app, Action<bool, string> check)
    {
        void Walk(Window w, string name)
        {
            w.Show();
            Pump(4);
            var missing = Unreachable(w);
            string Path() { var o = TabOrder(w); return $"; {o.Count} Tab stops, last: {string.Join(" → ", o.TakeLast(4).OfType<Control>().Select(c => $"{c.GetType().Name} \"{AutomationName(c)}\""))}"; }
            check(missing.Count == 0, $"keyboard: Tab reaches every control in {name}" + (missing.Count > 0 ? $" (not reached: {string.Join(", ", missing.Take(6))}{Path()})" : ""));
        }
        void WalkClose(Window w, string name)
        {
            try { Walk(w, name); }
            finally { w.Close(); Pump(); }
        }

        var settings = new SettingsWindow(app);
        try
        {
            settings.Show();
            Pump(4);
            foreach (string section in SettingsWindow.SectionNames)
            {
                settings.Show(section);
                Walk(settings, "Settings → " + section);
            }
        }
        finally { settings.Close(); Pump(); }

        WalkClose(new SplitsWindow(app), "Edit Splits");
        WalkClose(new HistoryWindow(app), "Run History");
        WalkClose(new LayoutEditorWindow(app), "the Layout Editor");
        WalkClose(new LayoutsWindow(app), "Layouts & Backups");
        WalkClose(new CommunityWindow(app), "Community Content");
        WalkClose(new AutosplitterWindow(app), "Autosplitter Settings");
        WalkClose(new ModeWindow(app), "Autosplitter Mode");
        WalkClose(new WebDisplayWindow(app), "Web Displays");
        WalkClose(new VisualProfilesWindow(app), "Visual Autosplitters");
        WalkClose(new WelcomeWindow(app, main), "Getting Started");
        WalkClose(new AboutWindow(), "About");

        // Shared dialogs: the action and Cancel are both Tab stops (Cancel first, matching the visual order).
        var auto = Dialogs.AutoAnswer;
        Dialogs.AutoAnswer = null;
        try
        {
            var ask = Dialogs.Ask(main, "Delete layout?", "The layout file is removed.", "Delete", details: "path");
            for (int i = 0; i < 40 && Dialogs.Current is null; i++) { Avalonia.Threading.Dispatcher.UIThread.RunJobs(); Thread.Sleep(5); }
            if (Dialogs.Current is { } dialog)
            {
                Pump(4);
                var missing = Unreachable(dialog);
                check(missing.Count == 0, "keyboard: Tab reaches every control in a destructive question" + (missing.Count > 0 ? $" (not reached: {string.Join(", ", missing)})" : ""));
                var order = TabOrder(dialog).OfType<Button>().Select(b => b.Content as string).Where(t => t is "Cancel" or "Delete").ToList();
                check(order.SequenceEqual(["Cancel", "Delete"]), $"keyboard: in a question, Tab goes from Cancel to the action ({string.Join(" → ", order)})");
                dialog.Close();
            }
            else check(false, "keyboard: the question dialog did not open");
            for (int i = 0; i < 20 && !ask.IsCompleted; i++) { Avalonia.Threading.Dispatcher.UIThread.RunJobs(); Thread.Sleep(5); }
        }
        finally { Dialogs.AutoAnswer = auto; }
    }

    /// <summary>
    /// The elements Tab visits: focus the window's first focusable element, then press Tab until focus comes back to
    /// an element already visited (or stays where it is).
    /// </summary>
    internal static List<IInputElement> TabOrder(Window w)
    {
        var order = new List<IInputElement>();
        var seen = new HashSet<IInputElement>();
        if (w.FocusManager is not { } fm || fm.FindFirstFocusableElement() is not { } first) return order;
        first.Focus(NavigationMethod.Tab);
        Pump(1);
        while (fm.GetFocusedElement() is { } current && order.Count < 3000 && seen.Add(current))
        {
            order.Add(current);
            // A real Tab key press through the window's keyboard handler, as a user would press it.
            Avalonia.Headless.HeadlessWindowExtensions.KeyPressQwerty(w, PhysicalKey.Tab, RawInputModifiers.None);
            Avalonia.Headless.HeadlessWindowExtensions.KeyReleaseQwerty(w, PhysicalKey.Tab, RawInputModifiers.None);
            Pump(1);
        }
        return order;
    }

    /// <summary>Visible, enabled input controls in <paramref name="w"/> that Tab never reaches (itself or inside it).</summary>
    internal static List<string> Unreachable(Window w)
    {
        var visited = TabOrder(w).OfType<Avalonia.Visual>().ToList();
        bool Reached(Control c) => visited.Any(v => v == c || v.GetVisualAncestors().Contains(c));
        static bool Required(Control c) =>
            c is Button or TextBox or CheckBox or ComboBox or Slider or NumericUpDown &&
            c.TemplatedParent is null && c.IsEffectivelyVisible && c.IsEffectivelyEnabled && c.Bounds.Width > 0 &&
            Avalonia.Input.KeyboardNavigation.GetIsTabStop(c) &&
            !c.GetVisualAncestors().Any(a => a is ListBoxItem or TreeViewItem or MenuItem or Avalonia.Controls.Primitives.Popup);
        return w.GetVisualDescendants().OfType<Control>().Where(Required).Where(c => !Reached(c))
            .Select(c => $"{c.GetType().Name} \"{AutomationName(c)}\"" +
                         (c.GetVisualAncestors().OfType<Expander>().FirstOrDefault() is { } e ? $" in \"{e.Header}\" ({(e.IsExpanded ? "open" : "closed")})" : "")).ToList();
    }

    private static string AutomationName(Control c) =>
        Avalonia.Automation.AutomationProperties.GetName(c) is { Length: > 0 } n ? n
        : c is ContentControl { Content: string s } ? s
        : c is TextBox { PlaceholderText: string wm } ? wm
        : c.Name ?? c.GetType().Name;
}
