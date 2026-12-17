using Avalonia.Controls;
using Avalonia.Controls.Platform;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace LinuxSplit.Desktop;

/// <summary>
/// The toolkit's menu behaviour with one correction for nested submenus. When the pointer leaves an entry whose
/// submenu is open, the toolkit closes that submenu after its hover delay unless the pointer is over that submenu's
/// own popup. A submenu of the submenu is a separate popup and does not count, so when a nested submenu opens on top
/// of the menu (it flips to the left when there is no room on the right, as at 1366×768 at 125 %) and the pointer is
/// resting where it appears, the whole branch closed after 400 ms. Here the pointer counts as "inside" when it is over
/// any open submenu of the branch. Everything else (hover delays, keyboard, clicks) is the toolkit's.
/// </summary>
internal sealed class MenuInteraction() : DefaultMenuInteractionHandler(true)
{
    /// <summary>For tests: how often a close was skipped because the pointer was over a nested submenu.</summary>
    internal static int KeptOpen { get; private set; }

    protected override void PointerExited(object? sender, RoutedEventArgs e)
    {
        // Only a selected entry with an open submenu is affected (as in the toolkit); everything else is unchanged.
        if (Owner(e.Source) is not { IsSubMenuOpen: true, IsSelected: true, ItemCount: > 0 } item || item.Parent is not (MenuItem or ContextMenu))
        {
            base.PointerExited(sender, e);
            return;
        }
        // Same delay as the toolkit, then close only if the pointer is outside the whole open branch.
        DelayRun(() =>
        {
            if (!item.IsSubMenuOpen) return;
            if (PointerInBranch(item)) { KeptOpen++; return; }
            item.IsSubMenuOpen = false;
        }, MenuShowDelay);
    }

    private static MenuItem? Owner(object? source)
    {
        for (var v = source as Avalonia.Visual; v is not null; v = v.GetVisualParent())
            if (v is MenuItem m) return m;
        return null;
    }

    /// <summary>Whether the pointer is over the entry, its open submenu or any open submenu below it.</summary>
    internal static bool PointerInBranch(MenuItem item)
    {
        if (item.IsPointerOver) return true;
        if (!item.IsSubMenuOpen) return false;
        var first = item.Items.OfType<Control>().FirstOrDefault(c => c.IsAttachedToVisualTree());
        if (first is not null && TopLevel.GetTopLevel(first) is { IsPointerOver: true }) return true;
        return item.Items.OfType<MenuItem>().Any(c => c.IsSubMenuOpen && PointerInBranch(c));
    }
}
