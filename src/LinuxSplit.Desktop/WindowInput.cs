using System.Runtime.InteropServices;
using Avalonia.Controls;

namespace LinuxSplit.Desktop;

/// <summary>
/// Mouse pass-through for the timer window (LiveSplit's MousePassThroughWhileRunning): clicks go to the window below.
/// <list type="bullet">
/// <item>X11, including XWayland on Wayland desktops (LinuXSplit's Avalonia backend on Linux): an empty input shape
/// (X Shape extension), the standard X11 mechanism. The compositor decides where clicks go; nothing else changes.</item>
/// <item>Windows: WS_EX_LAYERED | WS_EX_TRANSPARENT, as LiveSplit does.</item>
/// <item>Other platforms (macOS, native Wayland backends): not supported; the window stays clickable.</item>
/// </list>
/// Only the timer window's own input region is changed; it is restored as soon as the condition ends.
/// </summary>
internal static class WindowInput
{
    /// <summary>LiveSplit's rule: pass through while the timer runs and the timer window is not the active window.</summary>
    public static bool ShouldIgnoreMouse(bool enabled, bool running, bool windowActive) => enabled && running && !windowActive;

    /// <summary>Applies pass-through; false when the platform or window does not support it.</summary>
    public static bool Set(Window window, bool passThrough)
    {
        if (window.TryGetPlatformHandle() is not { } handle || handle.Handle == IntPtr.Zero) return false;
        try
        {
            if (OperatingSystem.IsWindows() && handle.HandleDescriptor == "HWND") return SetWin32(handle.Handle, passThrough);
            if (OperatingSystem.IsLinux() && handle.HandleDescriptor == "XID") return SetX11(handle.Handle, passThrough);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or MarshalDirectiveException) { }
        return false;
    }

    // ---- X11 ----
    private static IntPtr _display;

    private static bool SetX11(IntPtr window, bool passThrough)
    {
        if (_display == IntPtr.Zero) _display = XOpenDisplay(IntPtr.Zero);
        if (_display == IntPtr.Zero || !XShapeQueryExtension(_display, out _, out _)) return false;
        if (passThrough) XShapeCombineRectangles(_display, window, ShapeInput, 0, 0, IntPtr.Zero, 0, ShapeSet, 0); // no input area
        else XShapeCombineMask(_display, window, ShapeInput, 0, 0, IntPtr.Zero, ShapeSet); // default input area (the whole window)
        XFlush(_display);
        return true;
    }

    private const int ShapeSet = 0, ShapeInput = 2;
    [DllImport("libX11.so.6")] private static extern IntPtr XOpenDisplay(IntPtr name);
    [DllImport("libX11.so.6")] private static extern int XFlush(IntPtr display);
    [DllImport("libXext.so.6")] private static extern bool XShapeQueryExtension(IntPtr display, out int eventBase, out int errorBase);
    [DllImport("libXext.so.6")] private static extern void XShapeCombineRectangles(IntPtr display, IntPtr window, int kind, int x, int y, IntPtr rectangles, int count, int op, int ordering);
    [DllImport("libXext.so.6")] private static extern void XShapeCombineMask(IntPtr display, IntPtr window, int kind, int x, int y, IntPtr pixmap, int op);

    // ---- Windows ----
    private const int GwlExStyle = -20;
    private const long WsExLayered = 0x00080000, WsExTransparent = 0x00000020;

    private static bool SetWin32(IntPtr hwnd, bool passThrough)
    {
        long style = GetWindowLongPtrW(hwnd, GwlExStyle).ToInt64();
        long updated = passThrough ? style | WsExLayered | WsExTransparent : style & ~WsExTransparent;
        if (updated != style) SetWindowLongPtrW(hwnd, GwlExStyle, new IntPtr(updated));
        return true;
    }

    [DllImport("user32.dll")] private static extern IntPtr GetWindowLongPtrW(IntPtr hwnd, int index);
    [DllImport("user32.dll")] private static extern IntPtr SetWindowLongPtrW(IntPtr hwnd, int index, IntPtr value);
}
