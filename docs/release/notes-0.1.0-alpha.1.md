**The first public testing alpha of LinuXSplit**, an independent speedrun timer for Linux. LinuXSplit is not
affiliated with LiveSplit; it reads LiveSplit's files and runs its autosplitters for compatibility.

> **This is a testing alpha, not a stable release.** Keep backups of your splits and layouts, and please report
> problems in the issue tracker.

## Highlights
- LiveSplit-compatible splits (`.lss`) and layouts (`.lsl`), comparisons, Run History and Run Analytics.
- Autosplitters: ASL scripts unmodified (isolated process), sandboxed WebAssembly, visual autosplitters that
  recognise the game picture, and manual timing.
- Layout Editor with live preview; browser displays for OBS on the same PC or a second streaming PC.
- Practice Mode that never changes your PB, golds, attempt count or history.
- Optional community content, notes and goals, session summary and a redacted diagnostics report.
- Experimental, opt-in SQLite splits library (`.lss` stays the default).

## Downloads
| File | What it is |
|---|---|
| `linuxsplit-0.1.0-alpha.1-linux-x64.tar.gz` | Portable package (run `app/linuxsplit`, or `./install.sh` for your user) |
| `linuxsplit-0.1.0-alpha.1-x86_64.AppImage` | AppImage |
| `linuxsplit-bin-0.1.0alpha.1-1-x86_64.pkg.tar.zst` | Arch Linux package (`sudo pacman -U …`) |
| `linuxsplit-0.1.0-alpha.1-source.tar.gz` | Corresponding source (GPL-3.0-or-later) |
| `SHA256SUMS`, `sbom.cdx.json`, `BUILD-INFO.json` | Checksums, software bill of materials, build information |

All packages are self-contained for Linux x86_64: no .NET installation is needed. Verify downloads with
`sha256sum -c SHA256SUMS --ignore-missing`.

## Testing status
| Check | Result |
|---|---|
| Automated tests (timer engine, formats, autosplitter hosts, storage, security cases, desktop self-test) | Passed |
| GUI checks in a virtual desktop session (15 screen sizes and scales) | Passed |
| 1-hour desktop endurance test | Passed |
| 8-hour storage endurance test | Passed (320,968 resets, 0 differences) |
| 24-hour desktop endurance test | **Incomplete, not passed** |
| Manual tests on real hardware | **Mostly not done yet** (43 of 351 checklist rows) |

## Known limitations
- Linux x86_64 only. Windows, macOS and Linux ARM64 are not supported yet.
- The SQLite splits library is experimental.
- OBS, capture devices, global hotkeys in some fullscreen games and screen readers are not yet verified on real
  hardware; see `docs/known-limitations.md`.
- An attempt still running at a crash is not recovered (as in LiveSplit); everything up to the last reset is.
- Practice Mode uses Real Time only.

## Reporting problems
- Bugs: the issue tracker (include `linuxsplit --version` and the Help → Diagnostics… report if you can).
- Security problems: privately, via the repository's Security → Report a vulnerability (see SECURITY.md).
