# Manual checklist: Phase 14 (packages, first run, release verification)

Mark each row PASS, FAIL (with a note) or NOT TESTED. Automated tests do not prove that packages work on other
distributions, desktops or hardware; these rows do.

Packages: build them with `packaging/build-release.sh` (into `./artifacts`), or download them from the release
pipeline's private workflow run. Check them with `sha256sum -c SHA256SUMS --ignore-missing`.

## Packages and installation
| # | Steps | Expected | Result |
|---|---|---|---|
| P.1 | Portable: extract into a temporary folder, run `./app/linuxsplit --version` and `--smoke-test`. | Version with commit; SMOKE TEST PASSED. | |
| P.2 | `./install.sh`, then start LinuXSplit from the application menu. | Menu entry with icon; it starts. `linuxsplit` works in a terminal if `~/.local/bin` is in PATH. | |
| P.3 | Double-click a `.lxsva` file in the file manager. | LinuXSplit opens the import preview. | |
| P.4 | Upgrade: install a newer package's `install.sh` (or reinstall the same one). | Settings, splits, layouts and statistics are unchanged. | |
| P.5 | `~/.local/opt/linuxsplit/uninstall.sh`. | Menu entry, icon and command gone; `~/.config/linuxsplit` kept. | |
| P.6 | Arch: `makepkg -si` with the PKGBUILD and the tar.gz; start; `sudo pacman -R linuxsplit-bin`. | Installs under /opt, starts, removes cleanly; user data kept. | |
| P.7 | AppImage: `chmod +x`, double-click it or run it; then `--appimage-extract-and-run --version`. | Starts (Getting Started for a new configuration); the fallback works without FUSE. | |
| P.9 | Autosplitter window (crash regression): open it from the timer menu, run an autosplitter or a script that logs a lot, resize the window, Clear, close and reopen it several times. | No crash; new log lines keep appearing even after 300 lines. | |
| P.10 | Real upgrade: install an older package (e.g. a previous alpha), use it, then install this one. | Settings, splits, layouts, statistics and visual autosplitters are kept and work. | |
| P.11 | Licences: `~/.local/opt/linuxsplit/LICENSE` and `licenses/`, or `/usr/share/licenses/linuxsplit-bin/` (Arch). | GPL-3.0 text and third-party licences are present. | |
| P.8 | On a second distribution or desktop (e.g. Fedora GNOME, Ubuntu, X11 session): P.1–P.2. | Works; note any missing system library. | |

## First run
| # | Steps | Expected | Result |
|---|---|---|---|
| F.1 | Start with a fresh configuration: `linuxsplit --config /tmp/lxs-fresh`. | Getting Started opens over the timer. Space starts and splits right away. | |
| F.2 | Use each Getting Started card once. | Each opens the right window (splits import, layout import, Autosplitter Mode, Database, Hotkeys, Web Displays, Community, Layouts & Backups). | |
| F.3 | Close it; restart with the same configuration. | It does not open again; timer menu → Getting Started opens it. | |
| F.4 | Import your real LiveSplit splits and layout into the fresh configuration. | Same results as with your main configuration. | |
| F.5 | Read docs/quick-start.md and docs/installation.md as a new user. | Clear enough to install, import and set up OBS without help (note anything unclear). | |

## Release verification (long-running and real-world; each may take many sessions)
| # | Area | Expected | Result |
|---|---|---|---|
| R.1 | Long speedrun sessions (several hours, many resets) | No drift, crash or slowdown; statistics and history correct. | |
| R.2 | Timing accuracy and load removal against LiveSplit (same run, both timers) | Real and game time match within a frame. | |
| R.3 | ASL and WASM autosplitters in several games | Start, split, reset and load removal work; failures are logged clearly. | |
| R.4 | Visual autosplitter reliability on real footage | No false or missed triggers over full runs. | |
| R.5 | Capture device unplugged and plugged in during a run | Clear status; the timer keeps running; capture recovers. | |
| R.6 | CPU, GPU and memory during long sessions (LinuXSplit and OBS) | Stable; note the numbers. | |
| R.7 | OBS: transparency, update rates, long connections (with `?diag=1`) | See MANUAL_TESTING_PHASE13.md O.1–O.5. | |
| R.8 | Global hotkeys during gameplay (fullscreen games, Proton) | Act once per press; never double. | |
| R.9 | Network interruption (unplug LAN during a dual-PC stream) | Displays show Disconnected, reconnect by themselves. | |
| R.10 | Configuration corruption (damage settings.json or a layout in a copy) | LinuXSplit starts, reports it, and backups restore it. | |
| R.11 | Crash recovery (`kill -9` during a run with unsaved splits) | Splits restored from recovery.lss; log notes the unclean shutdown. | |

Still open from earlier phases (unchanged):
- MANUAL_TESTING_PHASE12.md (community);
- MANUAL_TESTING_LAYOUT_COMPAT.md (7 of 20 open);
- MANUAL_TESTING_PHASE13.md (14 of 40 open, incl. OBS).
