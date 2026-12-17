# Platform support and porting

LinuXSplit is designed to run on more than one operating system. **Linux x64 is the only supported release platform
today.** Windows (x64, ARM64), macOS (Intel, Apple Silicon) and Linux ARM64 are possible later targets. Each is
implemented only when it is explicitly requested and can be tested. None of them is required for the first public
alpha.

This page lists:
- what is already platform-independent;
- where the platform-specific code lives;
- what a port has to provide.

## Platform-independent (no port work expected)
- **Timer engine** (`LinuxSplit.Timing`): commands, comparisons, timing methods, run history. The clock is injected
  (`ITimerClock`).
- **File formats:** LiveSplit `.lss` and `.lsl`, LinuXSplit layouts, configuration packages, `.lxsva` packages and
  community indexes.
  - Relative paths only.
  - File names that are portable and safe on case-insensitive filesystems (layout names follow Windows rules too).
- **Layouts:** the Classic Layout System, the web display renderer, themes.
- **Autosplitter runtimes:**
  - The ASL parser and compiler (Roslyn), the LiveSplit script model (`LinuxSplit.Compat`) and the Uhara layer.
  - The WASM runtime (Wasmtime); its NuGet package ships natives for linux, win and osx on x64 and arm64.
  - The visual rule engine and recognition.
- **Statistics, LiveSplit Server, integration API, web display server:** plain .NET sockets and HTTP.
- **UI:** Avalonia, which runs on all three systems. The Split Ring theme and icons are vector resources.

## Platform-specific areas
Each area sits behind an interface or in one file. Unsupported capabilities are reported to the user, and the rest of
the application keeps working.

| Area | Linux implementation | Interface / location | What a port needs |
|---|---|---|---|
| Game processes, module lists, memory reading (ASL) | `/proc/<pid>/maps`, `/proc/<pid>/stat`, `process_vm_readv` (read-only) | `IGameMemory` (Compat), `IGameConnector`, `ProcGameMemory.cs` | Windows: `OpenProcess` with read rights, `ReadProcessMemory`, Toolhelp32 module lists. macOS: `task_for_pid` needs entitlements and is restricted. |
| Game processes for WASM autosplitters | `/proc` directly | `Wasm/WasmProcess.cs` (not behind an interface yet) | Move behind the same connector interface as ASL before porting. |
| ASL host isolation | Separate process, `no_new_privs`, `RLIMIT_CORE`, seccomp filter (x86_64 only) | `Asl/AslSandbox.cs` | Linux ARM64: an aarch64 seccomp filter. Without one, the host reports "seccomp not applied". Windows: Job Object and restricted token or AppContainer. macOS: a sandbox profile. |
| Screen capture (visual autosplitters) | xdg-desktop-portal ScreenCast and PipeWire | `ICaptureSource`, `PortalCapture.cs` | Windows: Windows.Graphics.Capture. macOS: ScreenCaptureKit (screen-recording permission). |
| Capture devices | V4L2 (`/sys/class/video4linux`) | `Visual/Devices.cs` | Windows: Media Foundation. macOS: AVFoundation. |
| Global hotkeys | GlobalShortcuts portal (Wayland), X11 key grabs | `IGlobalHotkeyBackend`, `GlobalHotkeyBackends.cs` | Windows: `RegisterHotKey`. macOS: a Carbon hotkey or event tap (accessibility permission). |
| Mouse pass-through | X11 input shape (X11 and XWayland) | `WindowInput.cs` | Windows: `WS_EX_TRANSPARENT` (already written, untested). macOS: `ignoresMouseEvents`. |
| Launcher, autostart, file type | freedesktop `.desktop` entries, icons, shared-mime-info | `DesktopIntegration.cs` | Windows: Start-menu shortcut, Run key or startup folder, file association. macOS: app bundle, login item, UTI. |
| Tray icon | StatusNotifierItem (through Avalonia) | `TrayController.cs` | Avalonia supports Windows and macOS. Only verification is needed. |
| Shutdown signals | SIGTERM, SIGINT, SIGHUP (`PosixSignalRegistration`) | `ShutdownSignals` | Windows: console and session-end events (window closing already saves). |
| Configuration and data folders | `$XDG_CONFIG_HOME/linuxsplit`, `$XDG_DATA_HOME/linuxsplit` | `ConfigStore.DefaultRoot`, `Storage.DataRoot` | Already falls back to the platform's application-data folders. |
| Firewall help (LAN displays) | ufw, firewalld, nftables commands | `LanAssistant.cs` | Windows `netsh` / PowerShell commands are already generated (for guidance only). |
| Help files | `docs/`, LICENSE and notices next to the executable, opened with the default application | `Help.cs` | Works through Avalonia's launcher on all systems. |
| Changed image files | `FileSystemWatcher` (inotify) on the image folders | `ImageFileWatcher.cs` | .NET's watcher uses ReadDirectoryChangesW (Windows) and FSEvents (macOS); only verification is needed. Saving or switching a layout also reloads images. |

## Packaging
- Today: `linux-x64` only (portable package, AppImage, Arch PKGBUILD; see packaging/).
- Linux ARM64:
  - Publish for `linux-arm64`. .NET, Avalonia, SkiaSharp, HarfBuzzSharp and Wasmtime all have arm64 natives.
  - Add the aarch64 seccomp filter.
  - Test on ARM hardware. Windows games under Proton on ARM (FEX or box64) are a separate, untested question.
- Windows and macOS need their own packages and signing, and their own CI runners: real tests on each system before
  any release.

## Rules for new code
- Keep shared logic, formats and packages free of platform calls. Put OS calls behind an interface or in one
  platform file.
- No hard-coded absolute paths outside platform files; use `Path.Combine` and the folder helpers above.
- No architecture assumptions: check `RuntimeInformation.ProcessArchitecture` where native code or syscalls are
  involved, and report what is not available.
- A missing capability (no portal, no tray, no pass-through) shows a status or a log line once. It must not break
  other features.
- Do not add placeholder Windows or macOS backends until that port begins.
