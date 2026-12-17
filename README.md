![LinuXSplit](docs/branding/social/readme-header.png)

# LinuXSplit

**A speedrun timer for Linux.** One authoritative timer engine, LiveSplit-compatible splits and layouts,
autosplitters (ASL, WebAssembly and visual), browser displays for OBS, and a Practice Mode that never touches your
records.

LinuXSplit is an independent project. It is **not affiliated with or endorsed by LiveSplit**; it reads and writes
LiveSplit's file formats and runs LiveSplit autosplitters for compatibility.

> [!WARNING]
> **0.1.0-alpha.1 is a testing alpha, not a stable release.** It passes its automated tests, but much of it has not
> yet been checked by hand on real hardware. Keep backups of your splits and layouts, and please
> [report problems](#reporting-problems). See [Testing status](#testing-status) for exactly what was and was not
> verified.

| | |
|---|---|
| ![Layout Editor with live preview](docs/screenshots/alpha/layout-editor.png) | ![Run Analytics with charts](docs/screenshots/alpha/run-analytics.png) |
| ![Autosplitter modes](docs/screenshots/alpha/autosplitter-mode.png) | ![Practice Mode](docs/screenshots/alpha/practice-running.png) |

<sub>Screenshots use synthetic demonstration data.</sub>

## Features
- **LiveSplit compatible:** splits (`.lss`, with PBs, golds, history and comparisons) and layouts (`.lsl`, with
  fonts, colours and sizes) open as they are and are saved back without losing unknown data.
- **One timer engine:** Real Time and Game Time, pauses and load removal, skip and undo, generated comparisons
  computed exactly as LiveSplit does.
- **Autosplitters:** run LiveSplit `.asl` scripts unmodified (in an isolated process), sandboxed WebAssembly
  autosplitters (`.wasm`, the livesplit-core ABI), and **visual autosplitters** that recognise the game picture with no
  memory access, built without code in the Visual Autosplitter Builder. Only one engine runs at a time.
- **Layouts:** a layout editor with live preview, subsplits, gradients, outlines, icons and LiveSplit's colours.
- **OBS and browser displays:** built-in and custom HTML displays for OBS on the same PC or a second streaming PC.
  They listen on localhost by default, and LAN access is opt-in.
- **Practice Mode:** practise any section with its own timer, targets and history. Your PB, golds, attempt count and
  history are never changed.
- **Run History and Run Analytics:** browse and clean attempts; charts for segments, resets and activity.
- **Notes, goals and session summary** per set of splits.
- **Desktop integration:** global hotkeys (desktop portal or X11), tray, autostart, a LiveSplit Server compatible
  interface and a versioned JSON/WebSocket API for stream bots (both off by default).
- **Community content (optional):** visual autosplitters, themes and layouts from indexes you choose to trust.
  Everything works offline.
- **Experimental SQLite splits library (opt-in):** keeps splits in one local database for very large histories.
  `.lss` files stay the default, and nothing is converted unless you choose to.

No telemetry, no accounts, no cloud sync. LinuXSplit only connects to the internet when you ask it to (for example
to download an autosplitter).

## Supported platforms
| Platform | Status |
|---|---|
| Linux x86_64 (Wayland or X11) | Supported in this alpha |
| Linux ARM64 | Not yet |
| Windows, macOS | Not supported yet (deferred) |

Details: [docs/supported-platforms.md](docs/supported-platforms.md).

## Installation
Download a package from the [Releases page](https://github.com/tsufi/LinuXSplit/releases). The packages are
self-contained: **no .NET installation is needed.**

| Package | How to use it |
|---|---|
| `linuxsplit-0.1.0-alpha.1-linux-x64.tar.gz` | Portable: unpack and run `app/linuxsplit`, or run `./install.sh` for a per-user install with a menu entry |
| `linuxsplit-0.1.0-alpha.1-x86_64.AppImage` | `chmod +x` it and run it |
| `linuxsplit-bin-0.1.0alpha.1-1-x86_64.pkg.tar.zst` | Arch Linux: `sudo pacman -U linuxsplit-bin-…pkg.tar.zst` |

Check the download against `SHA256SUMS` (`sha256sum -c SHA256SUMS --ignore-missing`). Installing, upgrading and
removing (your data is kept): [docs/installation.md](docs/installation.md). Then follow the
[quick start](docs/quick-start.md).

## Moving from LiveSplit
Open your `.lss` splits and `.lsl` layout directly. Your ASL autosplitter usually works unmodified. Settings, hotkeys
and what is different are covered in [docs/livesplit-migration.md](docs/livesplit-migration.md) and
[docs/layout-compatibility.md](docs/layout-compatibility.md).

## Autosplitters
| Kind | What it is | Notes |
|---|---|---|
| ASL (`.asl`) | LiveSplit scripts, unmodified | Runs in a separate process that may only read game memory. Common helpers are supported, including a compatible re-implementation of the Uhara 10 helper ([provenance](docs/release/licensing-review.md#uhara-10-compatibility-provenance-review-2026-12-17)). Only run scripts you trust |
| WebAssembly (`.wasm`) | livesplit-core auto-splitting runtime | Sandboxed: read-only game memory, no files unless allowed, time and memory limits |
| Visual (`.lxsva`) | Recognises the game picture | No memory access; screen capture starts only after you allow it |
| Manual | Hotkeys only | Always available |

More: [docs/autosplitters.md](docs/autosplitters.md), [docs/visual-autosplitters.md](docs/visual-autosplitters.md).

## OBS and browser displays
Add a display in **Web Displays** and paste its URL into an OBS browser source. For a second streaming PC, see
[docs/obs-setup.md](docs/obs-setup.md), [docs/web-displays.md](docs/web-displays.md) and
[docs/lan-setup.md](docs/lan-setup.md).

## More documentation
- [FAQ](docs/faq.md) · [Troubleshooting](docs/troubleshooting.md) · [Known limitations](docs/known-limitations.md)
- [Splits editor](docs/splits-editor.md) · [Comparisons and Run History](docs/comparisons-and-history.md) ·
  [Layout Editor](docs/layout-editor.md) · [Practice Mode](docs/practice-mode.md) ·
  [Notes, goals and sessions](docs/notes-goals-and-sessions.md)
- [Hotkeys and desktop integration](docs/desktop-integration.md) · [Integrations (API, LiveSplit Server)](docs/integrations.md)
- [Community content](docs/community/README.md) · [Experimental splits library](docs/native-storage.md)
- [Versioning and updates](docs/versioning.md) · [Architecture](docs/architecture.md) · [Roadmap](ROADMAP.md)

## Testing status
What was verified for 0.1.0-alpha.1, and what was not:

| Check | Result |
|---|---|
| Automated tests (timer engine, file formats, autosplitter hosts, storage, security cases, desktop self-test) | Passed |
| GUI checks in a virtual desktop session (15 screen sizes and scales) | Passed |
| 1-hour desktop endurance test | Passed |
| 8-hour storage endurance test (320,968 resets, 0 differences) | Passed |
| 24-hour desktop endurance test | **Incomplete, not passed** (interrupted by an unrelated machine problem) |
| Manual tests on real hardware (installs, real games, OBS, global hotkeys, screen readers) | **Mostly not done yet:** 43 of 351 checklist rows passed so far ([checklist](docs/MANUAL_TESTING_MASTER.md)) |

Also keep in mind:
- The SQLite splits library is **experimental** and off by default.
- OBS, capture-device and hardware compatibility have known limitations: [docs/known-limitations.md](docs/known-limitations.md).
- Only Linux x86_64 is supported.

## Reporting problems
- **Bugs and compatibility problems:** [open an issue](https://github.com/tsufi/LinuXSplit/issues/new/choose).
  Include `linuxsplit --version`, your distribution and desktop, and, if you can, the report from **Help →
  Diagnostics…** (it hides tokens, your home folder and network addresses; check it before sharing).
- **Security problems:** report privately, never in a public issue. See [SECURITY.md](SECURITY.md).
- **Contributing:** see [CONTRIBUTING.md](CONTRIBUTING.md) and the [code of conduct](CODE_OF_CONDUCT.md). The
  project is in a feature freeze for this alpha, so fixes are preferred over new features for now.

## Building from source
Needs the .NET 10 SDK.
```sh
dotnet build src/LinuxSplit.Desktop -c Release
dotnet run --project src/LinuxSplit.Desktop -c Release                    # the application
dotnet run --project src/LinuxSplit.Probe -c Release -- self-test         # automated tests
dotnet run --project src/LinuxSplit.Desktop -c Release -- --self-test     # desktop self-test (headless)
packaging/build-release.sh artifacts                                      # release packages
```
Some distribution SDKs need `MSBuildEnableWorkloadResolver=false` set (it works around a workload manifest problem).
The probe (`src/LinuxSplit.Probe`) is the developer tool for autosplitters and files:
[docs/development/probe.md](docs/development/probe.md).

## Licence
Copyright © the LinuXSplit contributors.

LinuXSplit is free software: you can redistribute it and/or modify it under the terms of the GNU General Public
License as published by the Free Software Foundation, either version 3 of the License, or (at your option) any later
version ([LICENSE](LICENSE)). It is distributed in the hope that it will be useful, but WITHOUT ANY WARRANTY.

Third-party components keep their own licences: [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) and
[licenses/](licenses/). The Split Ring logo and artwork are part of the project ([brand guide](docs/branding/BRAND.md)).
