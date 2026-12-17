# Hotkeys and desktop integration

## Global hotkeys
Settings → Hotkeys → **Use global hotkeys**. They are off by default, because enabling them asks your desktop for
permission.
- **Actions:**
  - Start/Split, Reset, Undo split, Skip split, Pause/Resume;
  - Previous/Next comparison, Toggle timing method;
  - Toggle always on top (for the current session);
  - Toggle global hotkeys: when off, only this hotkey still works.
- **Defaults** are LiveSplit's: NumPad1 split, NumPad3 reset, NumPad8 undo, NumPad2 skip, NumPad4/NumPad6
  comparisons.
- **Bindings** accept modifiers and numpad keys, e.g. `Ctrl+Shift+F1` or `NumPad5`.
- **A key bound to two actions** is reported, and neither action is registered.
- **A held key** acts once. Keys that are registered globally are not handled a second time by the focused timer
  window.
- **Privileges:** no root rights and no access to keyboard devices (/dev/input) are needed or used.

| Desktop | Mechanism | Notes |
|---|---|---|
| KDE Plasma 6 (Wayland) | XDG GlobalShortcuts portal | Plasma shows which shortcuts LinuXSplit asks for. You confirm or change them; later in System Settings → Shortcuts. The configured keys are preferences; the status shows the keys Plasma actually assigned. Installing the launcher (Settings → Desktop) gives the portal a known application. |
| Other Wayland desktops | GlobalShortcuts portal if offered | GNOME (47+), Hyprland and others vary. Without the portal, the status says global hotkeys are unavailable; in-window hotkeys keep working. |
| X11 | XGrabKey | Works on any X11 desktop. A key already grabbed by another application is reported. NumLock and CapsLock do not matter. |
| Windows | RegisterHotKey | Planned with Windows support (the backend interface is ready). |

Under Wayland, LinuXSplit's window runs through XWayland. X11 key grabs would only work while an X11 window has
focus, so the portal is used instead.

## Desktop behaviour (Settings → Desktop)
- **Always on top:** Settings, or per layout (LiveSplit's AlwaysOnTop), or the Toggle Always On Top hotkey for this
  session. KWin honours it for XWayland windows.
- **Mouse pass-through while running:** a layout setting (Layout Editor → Layout settings).
  - Clicks go to the window below while the timer runs and another window is active.
  - Supported on X11 and XWayland (KDE Plasma Wayland), using an empty X input shape, and on Windows. Elsewhere the
    timer stays clickable, and the log says so.
- **Window position:**
  - Remembered when the window moves, and restored at start.
  - A position on a monitor that is no longer connected, or mostly off-screen, is not used; the window opens at the
    default place on a connected screen.
  - Height is remembered for auto-fill layouts; width comes from the layout.
- **Tray icon** (off by default), with show/hide, Start/Split, Pause, Reset, Settings and Quit.
  - It uses the StatusNotifierItem protocol: KDE Plasma and most panels support it, GNOME needs the AppIndicator
    extension.
  - **Minimise to tray** hides the timer instead of minimising it.
  - Turning the tray off shows the timer again.
- **Start minimised** (setting, or `linuxsplit --minimized`).
- **Start when I log in:** writes `~/.config/autostart/io.linuxsplit.LinuXSplit.desktop`; turning it off removes it.
- **Application launcher:** writes `~/.local/share/applications/io.linuxsplit.LinuXSplit.desktop` and its icon for
  your user. It adds no file associations and changes nothing system-wide.
- **Shutdown and recovery:**
  - Logout, `kill`, systemd stop and Ctrl+C (SIGTERM, SIGINT, SIGHUP) close LinuXSplit normally, saving settings and
    splits.
  - After a crash or power loss, the log notes the unclean shutdown. Unsaved splits are restored from `recovery.lss`
    (library splits: the recovery journal). An attempt that was still running is not recovered
    ([details](notes-goals-and-sessions.md#recovery-after-a-crash)).

## Known limitations
- Wayland compositors decide about global shortcuts, always-on-top, window positions and input regions.
  - LinuXSplit uses only documented mechanisms (portal, X11 through XWayland) and no compositor-specific
    workarounds.
  - Behaviour on desktops other than KDE Plasma has not been verified.
- Native Wayland (without XWayland) and macOS are not supported for pass-through and positions.
- The portal may refuse or change keys. The configured bindings are only preferences there.
