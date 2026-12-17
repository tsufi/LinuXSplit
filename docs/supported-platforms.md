# Supported platforms

LinuXSplit's architecture is cross-platform (.NET and Avalonia; platform specifics are isolated behind interfaces).
**Linux x64 is the currently supported release platform.** Other platforms are not supported until they have been
implemented and verified.

| Platform | Status |
|---|---|
| Linux x64, KDE Plasma 6 (Wayland, through XWayland) | Developed and manually tested (CachyOS). |
| Linux x64, KDE Plasma (X11) | Expected to work; global hotkeys use X11 grabs. Not yet verified manually. |
| Linux x64, other desktops (GNOME, Xfce, Hyprland, …) | Expected to work for timing, layouts and displays. Global hotkeys need the GlobalShortcuts portal on Wayland; tray icons need StatusNotifierItem support. Not verified. |
| Linux on ARM (aarch64) | Not packaged; untested. The ASL host's seccomp filter is x86_64-only (it reports "seccomp not applied" elsewhere). |
| Windows (x64, ARM64) | Not supported yet; deferred until requested. Parts are prepared (hotkey backend interface, Windows pass-through, firewall guidance). |
| macOS (Intel, Apple Silicon) | Not supported; deferred until requested. |

What a port needs, area by area: [development/porting.md](development/porting.md).

Games: Windows games under Proton/Wine and native Linux games (memory reading for ASL/WASM; any game for Visual
autosplitters). Memory is only read.

Distributions tested with release packages: see docs/MANUAL_TESTING_PHASE14.md (results are recorded there as they
come in).
