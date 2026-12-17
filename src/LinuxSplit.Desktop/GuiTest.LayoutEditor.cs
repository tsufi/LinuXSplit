using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using LinuxSplit.Layout;

namespace LinuxSplit.Desktop;

public static partial class GuiTest
{
    /// <summary>
    /// The Layout Editor on the real windowing backend at the process's display scale (run once per scale with
    /// AVALONIA_GLOBAL_SCALE_FACTOR): opens it from the timer menu, adds components covering every settings section,
    /// opens every section of every component and checks, at the default, minimum, laptop-sized and large window sizes,
    /// that the window fits the screen, nothing is cut off at the right, number fields show three digits and labels are
    /// not clipped. Also keyboard reachability and focus indicators, text contrast, undo/redo, Apply and Cancel. Saves
    /// pictures. Only the temporary configuration is used.
    /// </summary>
    internal static async Task LayoutEditorGui(AppController app, MainWindow main, string? shots, List<string> failures)
    {
        string scale = main.RenderScaling.ToString("0.##", CultureInfo.InvariantCulture);
        string Tag(string state) => $"layout editor @{scale}x ({state})";
        main.TimerMenu.Items["layout.editor"].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await Wait(1200);
        if (main.OwnedWindows.OfType<LayoutEditorWindow>().FirstOrDefault() is not { } w) { failures.Add(Tag("open") + ": did not open from the menu"); return; }
        string appliedBefore = app.AppliedLayout.ToJson();
        var previousAnswer = Dialogs.AutoAnswer;
        int checkedControls = 0, contrastChecked = 0;
        double minContrast = double.MaxValue;
        string minContrastText = "";
        try
        {
            w.DismissPreviewNotice();
            foreach (string type in new[] { "subsplits", "sound", "sumOfBest", "detailedTimer", "graph", "text" })
            {
                w.ComponentList.SelectedIndex = w.Working.Components.Count - 1;
                w.AddComponent(type);
            }
            await Wait(300);

            var screen = w.Screens.ScreenFromWindow(w);
            Size area = screen is null ? new Size(double.MaxValue, double.MaxValue)
                : new Size(screen.WorkingArea.Width / screen.Scaling, screen.WorkingArea.Height / screen.Scaling);

            void Inside(string state, string name, Control? control, Rect client)
            {
                if (control is null || !control.IsEffectivelyVisible) { failures.Add($"{Tag(state)}: {name} is not shown"); return; }
                if (control.TranslatePoint(new Point(0, 0), w) is not { } p) { failures.Add($"{Tag(state)}: {name} is not laid out"); return; }
                var bounds = new Rect(p, control.Bounds.Size);
                if (bounds.Width < 1 || bounds.Height < 1 || !client.Contains(bounds.Inflate(-0.5))) failures.Add($"{Tag(state)}: {name} {bounds} is outside the window {client}");
            }

            Button Find(string text) => w.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == text);

            // Every visible control of the properties panel stays inside its scroll viewport horizontally; number
            // fields show "100"; labels without wrapping or trimming are not cut off.
            void Properties(string state)
            {
                var viewer = w.PropertiesPanel.FindAncestorOfType<ScrollViewer>()!;
                double right = viewer.Viewport.Width + 1;
                foreach (var control in w.PropertiesPanel.GetVisualDescendants().OfType<Control>().Where(c => c.IsEffectivelyVisible && c.Bounds.Width > 0))
                {
                    if (control is not (TextBox or ComboBox or CheckBox or Button or NumericUpDown or TextBlock)) continue;
                    if (control.FindAncestorOfType<ScrollViewer>() != viewer) continue; // inside a nested scroller (e.g. a combo's popup)
                    if (control.TranslatePoint(new Point(0, 0), w.PropertiesPanel) is not { } p) continue;
                    checkedControls++;
                    string label = control is TextBlock tb ? $"\"{tb.Text}\"" : control is ContentControl { Content: string s } ? $"\"{s}\"" : control.GetType().Name;
                    if (p.X + control.Bounds.Width > right) failures.Add($"{Tag(state)}: {label} ends at {p.X + control.Bounds.Width:0} beyond the panel width {right:0} ({SelectedName(w)})");
                    if (control is NumericUpDown number && number.GetVisualDescendants().OfType<TextBox>().FirstOrDefault() is { } inner
                        && inner.GetVisualDescendants().OfType<TextPresenter>().FirstOrDefault() is { } presenter
                        && TextWidth("100", inner) > presenter.Bounds.Width + 0.5)
                        failures.Add($"{Tag(state)}: a number field shows less than three digits ({presenter.Bounds.Width:0} px, {SelectedName(w)})");
                    if (control is TextBlock { TextWrapping: TextWrapping.NoWrap, TextTrimming: var trim } block && trim == TextTrimming.None && !string.IsNullOrEmpty(block.Text)
                        && TextWidth(block.Text, block) > block.Bounds.Width + 1)
                        failures.Add($"{Tag(state)}: label \"{block.Text}\" is cut off ({block.Bounds.Width:0} of {TextWidth(block.Text, block):0} px, {SelectedName(w)})");
                    if (control is TextBlock { Foreground: ISolidColorBrush fg } text && !string.IsNullOrWhiteSpace(text.Text) && Backdrop(text) is { } bg)
                    {
                        double ratio = Contrast(Blend(fg.Color, fg.Opacity * text.Opacity, bg), bg);
                        contrastChecked++;
                        if (ratio < minContrast) { minContrast = ratio; minContrastText = text.Text!; }
                        if (ratio < 4.5) failures.Add($"{Tag(state)}: low contrast {ratio:0.0}:1 for \"{text.Text}\" ({SelectedName(w)})");
                    }
                }
            }

            async Task Fits(string state)
            {
                await Wait(400);
                var client = new Rect(w.ClientSize);
                if (w.Bounds.Width > area.Width + 1 || w.Bounds.Height > area.Height + 1)
                    failures.Add($"{Tag(state)}: the window {w.Bounds.Width:0}×{w.Bounds.Height:0} is larger than the screen {area.Width:0}×{area.Height:0}");
                // The panes live in the scrolling workspace: each must be inside it (reachable by scrolling) with a
                // usable size; the workspace itself must be inside the window.
                Inside(state, "workspace", w.WorkspaceScroll, client);
                var workspace = (Control)w.WorkspaceScroll.Content!;
                foreach (var (name, pane) in new (string, Control?)[]
                {
                    ("component list", w.ComponentList), ("preview", w.PreviewView.FindAncestorOfType<ScrollViewer>()),
                    ("properties", w.PropertiesPanel.FindAncestorOfType<ScrollViewer>()),
                })
                {
                    if (pane?.TranslatePoint(new Point(0, 0), workspace) is not { } at) { failures.Add($"{Tag(state)}: {name} is not laid out"); continue; }
                    var r = new Rect(at, pane.Bounds.Size);
                    if (!new Rect(workspace.Bounds.Size).Contains(r.Inflate(-0.5)) || r.Width < 200 || r.Height < 120)
                        failures.Add($"{Tag(state)}: {name} {r} is cut off or too small in the workspace {workspace.Bounds.Size}");
                }
                foreach (string b in new[] { "Apply", "Save & close", "Cancel" }) Inside(state, b, Find(b), client);
                Inside(state, "Show on timer window", w.LiveTimerPreview, client);
                // Header: the layout name never runs under the Undo/Redo/Layout settings buttons.
                if (Find("Undo") is { } undo && w.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(t => t.Tag as string == "header-subtitle") is { } sub
                    && sub.TranslatePoint(new Point(0, 0), w) is { } sp && undo.TranslatePoint(new Point(0, 0), w) is { } up && sp.X + sub.Bounds.Width > up.X - 0.5)
                    failures.Add($"{Tag(state)}: the header subtitle ({sp.X + sub.Bounds.Width:0}) runs under the Undo button ({up.X:0})");
                for (int i = -1; i < w.Working.Components.Count; i++)
                {
                    if (i < 0) w.ShowLayoutSettings(); else w.ComponentList.SelectedIndex = i;
                    await Wait(60);
                    foreach (var section in w.PropertiesPanel.GetVisualDescendants().OfType<Expander>().ToList()) section.IsExpanded = true;
                    await Wait(120);
                    Properties(state);
                }
            }

            await Fits("default size");
            w.ComponentList.SelectedIndex = w.Working.Components.FindIndex(c => c is SubsplitsComponent);
            await Wait(200);
            Shot(w, shots, $"layout-editor-{scale}x");
            w.Width = w.MinWidth;
            w.Height = w.MinHeight;
            await Fits("minimum size");
            Shot(w, shots, $"layout-editor-{scale}x-minimum");
            w.Width = Math.Min(1366, area.Width);
            w.Height = Math.Min(768, area.Height);
            await Fits("laptop size");
            w.Width = Math.Min(2400, area.Width);
            w.Height = Math.Min(1400, area.Height);
            await Fits("large");

            // Keyboard: Tab reaches the list, the preview tools, the settings and the footer, without a trap.
            // Real Tab key presses: the window's keyboard navigation moves the focus.
            var visited = new List<IInputElement>();
            w.Activate();
            await Wait(300);
            w.ComponentList.ScrollIntoView(0); // the list may be scrolled (virtualised items have no container)
            await Wait(200);
            var start = (Control?)w.ComponentList.ContainerFromIndex(0) ?? w.ComponentList;
            bool focusedStart = start.Focus(NavigationMethod.Tab);
            await Wait(100);
            Console.WriteLine($"gui-test: keyboard start {start.GetType().Name} focus={focusedStart} focused={w.FocusManager?.GetFocusedElement()?.GetType().Name ?? "none"} active={w.IsActive}");
            for (int i = 0; i < 1500; i++)
            {
                var focused = w.FocusManager?.GetFocusedElement();
                if (focused is null) break;
                ((Interactive)focused).RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Tab, Source = (Interactive)focused });
                var next = w.FocusManager?.GetFocusedElement();
                if (next is null || next == focused || visited.Contains(next)) break;
                visited.Add(next);
                if (i % 50 == 0) await Wait(1);
            }
            bool Reached(Control c) => visited.Contains(c) || visited.OfType<Avalonia.Visual>().Any(v => v.FindAncestorOfType<Control>() == c || c.IsVisualAncestorOf(v));
            foreach (var (name, control) in new (string, Control)[] { ("Apply", Find("Apply")), ("Cancel", Find("Cancel")), ("Show on timer window", w.LiveTimerPreview), ("Undo", Find("Undo")) })
                if (!Reached(control)) failures.Add($"{Tag("keyboard")}: Tab does not reach {name} ({visited.Count} stops)");
            if (!visited.OfType<Avalonia.Visual>().Any(v => w.PropertiesPanel.IsVisualAncestorOf(v))) failures.Add($"{Tag("keyboard")}: Tab does not reach the settings");
            var apply = Find("Apply");
            apply.Focus(NavigationMethod.Tab);
            await Wait(150);
            if (!apply.Classes.Contains(":focus-visible")) failures.Add($"{Tag("keyboard")}: a Tab-focused button has no focus indicator");
            Shot(w, shots, $"layout-editor-{scale}x-focus");

            // Undo/redo, Apply and Cancel at this scale.
            int index = w.Working.Components.FindLastIndex(c => c is SumOfBestComponent);
            w.ComponentList.SelectedIndex = index;
            await Wait(100);
            var twoRows = w.PropertiesPanel.GetVisualDescendants().OfType<CheckBox>().First(c => c.FindAncestorOfType<DockPanel>()?.Children.OfType<TextBlock>().FirstOrDefault()?.Text == "Two rows");
            twoRows.IsChecked = true;
            await Wait(100);
            bool on = ((SumOfBestComponent)w.Working.Components[index]).TwoRows;
            w.Undo();
            bool undone = !((SumOfBestComponent)w.Working.Components[index]).TwoRows;
            w.Redo();
            if (!on || !undone || !((SumOfBestComponent)w.Working.Components[index]).TwoRows) failures.Add($"{Tag("undo")}: Two rows, Undo, Redo did not follow ({on}, {undone})");
            if (app.AppliedLayout.ToJson() != appliedBefore) failures.Add($"{Tag("isolation")}: unsaved changes reached the applied layout");
            if (!w.Apply() || app.AppliedLayout.Components.OfType<SumOfBestComponent>().LastOrDefault() is not { TwoRows: true }) failures.Add($"{Tag("apply")}: Apply did not save the change");
            string applied = app.AppliedLayout.ToJson();
            w.SetDirection(LayoutDirection.Horizontal);
            Dialogs.AutoAnswer = (_, _) => true; // Cancel → Discard
            w.Close();
            await Wait(400);
            if (w.IsVisible || app.AppliedLayout.ToJson() != applied || app.Layout.Direction != LayoutDirection.Vertical) failures.Add($"{Tag("cancel")}: Cancel did not discard the unsaved change");
            Console.WriteLine($"gui-test: {Tag("summary")}: {checkedControls} control checks, {contrastChecked} contrast checks (lowest {minContrast:0.0}:1 for \"{minContrastText}\"), {visited.Count} Tab stops, screen {area.Width:0}×{area.Height:0}");
        }
        finally
        {
            Dialogs.AutoAnswer = previousAnswer;
            if (w.IsVisible) { Dialogs.AutoAnswer = (_, _) => true; w.Close(); Dialogs.AutoAnswer = previousAnswer; }
            await Wait(300);
        }
    }

    private static string SelectedName(LayoutEditorWindow w) =>
        w.ComponentList.SelectedIndex >= 0 && w.ComponentList.SelectedIndex < w.Working.Components.Count ? w.Working.Components[w.ComponentList.SelectedIndex].DisplayName : "Layout settings";

    private static double TextWidth(string text, Control c)
    {
        var family = c is TextBlock t ? t.FontFamily : c is TemplatedControl tc ? tc.FontFamily : FontFamily.Default;
        double size = c is TextBlock t2 ? t2.FontSize : c is TemplatedControl tc2 ? tc2.FontSize : 14;
        var weight = c is TextBlock t3 ? t3.FontWeight : FontWeight.Normal;
        return new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface(family, FontStyle.Normal, weight), size, null).Width;
    }

    /// <summary>The nearest solid background behind a control (its ancestors', else the window's).</summary>
    private static Color? Backdrop(Avalonia.Visual v)
    {
        for (var p = v.GetVisualParent(); p is not null; p = p.GetVisualParent())
        {
            IBrush? brush = p switch { Border b => b.Background, Panel panel => panel.Background, TemplatedControl t => t.Background, _ => null };
            if (brush is ISolidColorBrush { Color.A: > 200 } solid) return solid.Color;
        }
        return null;
    }

    private static Color Blend(Color fg, double opacity, Color bg)
    {
        double a = fg.A / 255.0 * opacity;
        byte Mix(byte f, byte b) => (byte)Math.Round(f * a + b * (1 - a));
        return Color.FromRgb(Mix(fg.R, bg.R), Mix(fg.G, bg.G), Mix(fg.B, bg.B));
    }

    /// <summary>WCAG 2.1 contrast ratio.</summary>
    private static double Contrast(Color a, Color b)
    {
        static double L(Color c)
        {
            static double Ch(byte v) { double s = v / 255.0; return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }
            return 0.2126 * Ch(c.R) + 0.7152 * Ch(c.G) + 0.0722 * Ch(c.B);
        }
        double l1 = L(a), l2 = L(b);
        return (Math.Max(l1, l2) + 0.05) / (Math.Min(l1, l2) + 0.05);
    }
}
