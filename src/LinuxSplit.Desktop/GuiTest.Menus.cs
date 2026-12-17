using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;

namespace LinuxSplit.Desktop;

public static partial class GuiTest
{
    /// <summary>
    /// Opens the real timer context menu (real windowing backend), walks every submenu and nested submenu, checks that
    /// open submenus stay open while the timer runs, and saves pictures: the timer window with every open menu popup
    /// drawn at its screen position.
    /// </summary>
    internal static async Task MenuWalk(AppController app, MainWindow main, string? shots, string prefix, List<string> failures)
    {
        app.Settings.RecentSplits.Insert(0, "/nonexistent/Example Game - Any%.lss");
        app.Settings.RecentSplits.Insert(0, "/nonexistent/Other Game - 100%.lss");
        app.Settings.RecentLayoutFiles.Insert(0, "/nonexistent/Example layout.lsl");
        var menu = main.ContextMenu!;
        var (placement, rect) = (menu.Placement, menu.PlacementRect);
        menu.Placement = PlacementMode.AnchorAndGravity;
        menu.PlacementAnchor = Avalonia.Controls.Primitives.PopupPositioning.PopupAnchor.TopLeft;
        menu.PlacementGravity = Avalonia.Controls.Primitives.PopupPositioning.PopupGravity.BottomRight;
        menu.PlacementRect = new Rect(24, 24, 1, 1);
        try
        {
            menu.Open(main);
            await Wait(400);
            if (!menu.IsOpen) { failures.Add("the context menu did not open"); return; }
            Composite(main, [menu], shots, $"{prefix}-main");
            // During a run: unavailable entries are disabled in place (the menu stays open).
            app.Execute(LinuxSplit.Timing.TimerCommand.SplitOrStart);
            await Wait(300);
            Composite(main, [menu], shots, $"{prefix}-main-running");
            app.Execute(LinuxSplit.Timing.TimerCommand.Reset);
            await Wait(200);
            int index = 0;
            foreach (var item in menu.Items.OfType<MenuItem>().ToList())
            {
                index++;
                if (item.ItemCount == 0 && item.ItemsSource is null) continue;
                item.IsSubMenuOpen = true;
                await Wait(300);
                if (!item.IsSubMenuOpen) { failures.Add($"submenu {item.Header} did not open"); continue; }
                string name = Slug(item.Header);
                Composite(main, [menu, item], shots, $"{prefix}-{index:00}-{name}");
                foreach (var child in item.Items.OfType<MenuItem>().Where(c => c.ItemCount > 0).ToList())
                {
                    child.IsSubMenuOpen = true;
                    // Where the nested submenu opens on top of the menu, under the resting pointer (1366×768 at 125 % and
                    // 175 %, 1920×1080 at 175 % in a virtual session: the pointer rests at the screen centre), the pointer
                    // leaves the parent entry and enters the nested popup. The branch must stay open (MenuInteraction).
                    bool under = false;
                    EventHandler<PointerEventArgs> entered = (_, _) => under = true;
                    foreach (var nested in child.Items.OfType<MenuItem>()) nested.AddHandler(InputElement.PointerEnteredEvent, entered, Avalonia.Interactivity.RoutingStrategies.Direct, true);
                    int kept = MenuInteraction.KeptOpen;
                    // The timer runs while the nested submenu is open (it must not be rebuilt and close).
                    app.Execute(LinuxSplit.Timing.TimerCommand.SplitOrStart);
                    // Longer than the toolkit's 400 ms hover delay, after which an unwanted close would happen. Meanwhile:
                    // a split, comparison switches (as by hotkey, which moves the check mark in the open submenu) and
                    // autosplitter events from another thread.
                    var autosplitter = Task.Run(async () =>
                    {
                        for (int i = 0; i < 20; i++)
                        {
                            app.Engine.Execute(i % 2 == 0 ? LinuxSplit.Timing.TimerCommand.PauseGameTime : LinuxSplit.Timing.TimerCommand.ResumeGameTime, LinuxSplit.Timing.CommandSource.Asl);
                            app.AddLog("autosplitter: event " + i);
                            app.Notify();
                            await Task.Delay(15);
                        }
                    });
                    for (int i = 0; i < 14; i++)
                    {
                        if (i == 4) app.Execute(LinuxSplit.Timing.TimerCommand.Split);
                        if (i is 6 or 8) app.Execute(LinuxSplit.Timing.TimerCommand.SwitchComparisonNext);
                        await Wait(50);
                    }
                    await autosplitter;
                    app.Execute(LinuxSplit.Timing.TimerCommand.SwitchComparisonPrevious);
                    app.Execute(LinuxSplit.Timing.TimerCommand.SwitchComparisonPrevious);
                    app.Execute(LinuxSplit.Timing.TimerCommand.Reset);
                    for (int i = 0; i < 10; i++) await Wait(50);
                    foreach (var nested in child.Items.OfType<MenuItem>()) nested.RemoveHandler(InputElement.PointerEnteredEvent, entered);
                    if (under) Console.WriteLine($"gui-test: {item.Header} → {child.Header} opened under the pointer; close prevented {MenuInteraction.KeptOpen - kept} time(s)");
                    if (!child.IsSubMenuOpen || !item.IsSubMenuOpen || !item.Items.Contains(child))
                        failures.Add($"{item.Header} → {child.Header} closed or was rebuilt while the timer ran, split, switched comparison, reset and received autosplitter events (submenu open {child.IsSubMenuOpen}, " +
                            $"parent open {item.IsSubMenuOpen}, same item {item.Items.Contains(child)})");
                    Composite(main, [menu, item, child], shots, $"{prefix}-{index:00}-{name}-{Slug(child.Header)}");
                    child.IsSubMenuOpen = false;
                    app.Execute(LinuxSplit.Timing.TimerCommand.Reset);
                    await Wait(100);
                }
                item.IsSubMenuOpen = false;
                await Wait(150);
            }
        }
        finally
        {
            menu.Close();
            menu.Placement = placement;
            menu.PlacementRect = rect;
            app.Settings.RecentSplits.Remove("/nonexistent/Example Game - Any%.lss");
            app.Settings.RecentSplits.Remove("/nonexistent/Other Game - 100%.lss");
            app.Settings.RecentLayoutFiles.Remove("/nonexistent/Example layout.lsl");
            await Wait(200);
        }
    }

    /// <summary>
    /// Real backend: keyboard navigation, and every menu and submenu fully on screen when the timer sits in the
    /// bottom-right corner of the screen (submenus must open towards the free side).
    /// </summary>
    internal static async Task MenuEdges(AppController app, MainWindow main, string? shots, List<string> failures)
    {
        var menu = main.ContextMenu!;
        var items = main.TimerMenu.Items;
        menu.Open(main);
        await Wait(300);
        string kb = DesktopSelfTest.MenuKeyboard(main, menu, items);
        if (kb != "") failures.Add("keyboard: " + kb);
        menu.Close();
        await Wait(200);

        if (main.Screens.ScreenFromWindow(main) is not { } screen) { failures.Add("no screen for the timer window"); return; }
        var area = screen.Bounds;
        double scale = main.RenderScaling;
        var old = main.Position;
        main.Position = new PixelPoint(area.Right - (int)(main.Bounds.Width * scale) - 2, area.Bottom - (int)(main.Bounds.Height * scale) - 2);
        await Wait(500);
        var (placement, rect) = (menu.Placement, menu.PlacementRect);
        menu.Placement = PlacementMode.AnchorAndGravity;
        menu.PlacementAnchor = Avalonia.Controls.Primitives.PopupPositioning.PopupAnchor.TopLeft;
        menu.PlacementGravity = Avalonia.Controls.Primitives.PopupPositioning.PopupGravity.BottomRight;
        menu.PlacementRect = new Rect(main.Bounds.Width - 4, main.Bounds.Height - 4, 1, 1);
        int checkedPopups = 0;
        void OnScreen(string what, Control? inside)
        {
            if (inside is null || TopLevel.GetTopLevel(inside) is not { } top || top == main) { failures.Add($"edge: no popup for {what}"); return; }
            var at = top.PointToScreen(new Point(0, 0));
            var size = new PixelSize((int)Math.Round(top.Bounds.Width * top.RenderScaling), (int)Math.Round(top.Bounds.Height * top.RenderScaling));
            var r = new PixelRect(at, size);
            checkedPopups++;
            if (r.X < area.X || r.Y < area.Y || r.Right > area.Right + 1 || r.Bottom > area.Bottom + 1)
                failures.Add($"edge: {what} is partly off screen ({r} on {area}, scale {scale})");
        }
        try
        {
            menu.Open(main);
            await Wait(400);
            OnScreen("the menu", items["timer.split"]);
            foreach (var parent in menu.Items.OfType<MenuItem>().Where(m => m.ItemCount > 0).ToList())
            {
                parent.IsSubMenuOpen = true;
                await Wait(250);
                OnScreen(parent.Header as string ?? "?", parent.Items.OfType<MenuItem>().FirstOrDefault());
                foreach (var child in parent.Items.OfType<MenuItem>().Where(c => c.ItemCount > 0 && c.IsEnabled).ToList())
                {
                    child.IsSubMenuOpen = true;
                    await Wait(250);
                    OnScreen($"{parent.Header} → {child.Header}", child.Items.OfType<MenuItem>().FirstOrDefault());
                    if (child.Name == "splits.recent") Composite(main, [menu, parent, child], shots, "menu-edge-recent-splits");
                    child.IsSubMenuOpen = false;
                }
                parent.IsSubMenuOpen = false;
                await Wait(100);
            }
            Console.WriteLine($"gui-test: menu at the bottom-right screen corner: {checkedPopups} popups checked on {area} (scale {scale})");
        }
        finally
        {
            menu.Close();
            menu.Placement = placement;
            menu.PlacementRect = rect;
            main.Position = old;
            await Wait(300);
        }
    }

    private static string Slug(object? header) =>
        new string((header?.ToString() ?? "item").ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray()).Trim('-').Replace("--", "-");

    /// <summary>The timer window plus the popups of the given open menus, as one picture (screen coordinates).</summary>
    private static void Composite(Window main, IReadOnlyList<Control> open, string? dir, string name)
    {
        if (dir is null) return;
        var layers = new List<(TopLevel Top, PixelPoint At)> { (main, main.PointToScreen(new Point(0, 0))) };
        foreach (var control in open)
        {
            // A ContextMenu is itself inside its popup; a MenuItem's submenu items are inside the submenu popup.
            Avalonia.Visual? inside = control is ContextMenu cm ? cm : (control as MenuItem)?.Items.OfType<Avalonia.Visual>().FirstOrDefault(v => v.IsAttachedToVisualTree());
            if (inside is null || TopLevel.GetTopLevel(inside) is not { } top || top == main || layers.Any(l => l.Top == top)) continue;
            layers.Add((top, top.PointToScreen(new Point(0, 0))));
        }
        int minX = layers.Min(l => l.At.X), minY = layers.Min(l => l.At.Y);
        int maxX = layers.Max(l => l.At.X + (int)Math.Ceiling(l.Top.Bounds.Width)), maxY = layers.Max(l => l.At.Y + (int)Math.Ceiling(l.Top.Bounds.Height));
        using var canvas = new RenderTargetBitmap(new PixelSize(maxX - minX + 16, maxY - minY + 16));
        using (var ctx = canvas.CreateDrawingContext())
        {
            ctx.FillRectangle(new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#202024")), new Rect(0, 0, canvas.Size.Width, canvas.Size.Height));
            foreach (var (top, at) in layers)
            {
                var size = new PixelSize(Math.Max(1, (int)Math.Ceiling(top.Bounds.Width)), Math.Max(1, (int)Math.Ceiling(top.Bounds.Height)));
                using var layer = new RenderTargetBitmap(size);
                layer.Render(top);
                ctx.DrawImage(layer, new Rect(at.X - minX + 8, at.Y - minY + 8, size.Width, size.Height));
            }
        }
        using var file = File.Create(Path.Combine(dir, name + ".png"));
        canvas.Save(file, new PngBitmapEncoderOptions());
    }
}
