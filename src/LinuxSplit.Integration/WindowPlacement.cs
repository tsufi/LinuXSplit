namespace LinuxSplit.Integration;

/// <summary>A screen's working area (desktop coordinates, physical pixels).</summary>
public sealed record ScreenArea(string Name, int X, int Y, int Width, int Height)
{
    public bool Intersects(int x, int y, int w, int h, out int visibleWidth, out int visibleHeight)
    {
        visibleWidth = Math.Min(X + Width, x + w) - Math.Max(X, x);
        visibleHeight = Math.Min(Y + Height, y + h) - Math.Max(Y, y);
        return visibleWidth > 0 && visibleHeight > 0;
    }
}

/// <summary>
/// Restoring the timer window's position safely across monitor changes: the saved position is used only if the
/// window's title strip (its top 40 pixels, at least 120 pixels or half its width) is visible on a connected screen.
/// Otherwise (a monitor was disconnected, resolutions changed) the window opens at the default position.
/// </summary>
public static class WindowPlacement
{
    public const int TitleStrip = 40;

    public static (int X, int Y)? Restore(int? x, int? y, int width, int height, IReadOnlyList<ScreenArea> screens)
    {
        if (x is not { } px || y is not { } py || screens.Count == 0 || width <= 0) return null;
        int need = Math.Min(120, Math.Max(1, width / 2));
        foreach (var screen in screens)
        {
            if (!screen.Intersects(px, py, width, Math.Min(TitleStrip, Math.Max(1, height)), out int vw, out int vh)) continue;
            if (vw < need || vh < Math.Min(TitleStrip, height) || py < screen.Y) continue; // the title bar must not be above the screen
            return (px, py);
        }
        return null;
    }

    /// <summary>The screen containing most of the window (for remembering which monitor it was on).</summary>
    public static ScreenArea? ScreenOf(int x, int y, int width, int height, IReadOnlyList<ScreenArea> screens) =>
        screens.Select(s => (s, Area: s.Intersects(x, y, width, height, out int w, out int h) ? (long)w * h : 0)).Where(t => t.Area > 0)
            .OrderByDescending(t => t.Area).Select(t => t.s).FirstOrDefault();
}
