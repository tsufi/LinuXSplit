# Roadmap

LinuXSplit is in **testing alpha** (0.1.0-alpha.1). This page lists what exists, what comes next and what is not
planned. It is a plan, not a promise; priorities follow what testers report.

## 0.1.0-alpha.1 (current)
Feature-complete for a first alpha and in a feature freeze. The release focuses on getting real-world feedback.
- Timer engine with LiveSplit-compatible splits (`.lss`) and layouts (`.lsl`), comparisons and Run History.
- Autosplitters: ASL (isolated process), WebAssembly (sandboxed), visual autosplitters (`.lxsva`) and manual timing.
- Layout Editor, browser displays for OBS (same PC or second PC), global hotkeys and desktop integration.
- Practice Mode, Run Analytics, notes and goals, session summary, diagnostics report.
- Community content from indexes you choose (optional, works offline).
- Experimental, opt-in SQLite splits library for very large histories.
- Linux x86_64 packages: portable, AppImage, Arch Linux.

## Next: alpha hardening
- [ ] Manual verification on real hardware and desktops: clean installs from each package, real speedrun sessions
  with OBS, global hotkeys in fullscreen and Proton games, screen readers and keyboard use
  ([docs/MANUAL_TESTING_MASTER.md](docs/MANUAL_TESTING_MASTER.md)).
- [ ] Fixes for problems reported by testers.
- [ ] A complete 24-hour desktop endurance test (the 1-hour desktop and 8-hour storage tests passed; the first 24-hour
  run was interrupted). Automated desktop soaks can run with CPU rendering (`tools/soak/`).
- [ ] Small UI fixes found in testing (for example the Practice window's button row at 1366×768 and 200 % scale).

## Later
- [ ] Faster generated comparisons for library splits with very large histories (millions of segment times).
- [ ] Lower CPU cost for text outlines in styled layouts.
- [ ] Decide when the SQLite library can leave "experimental". `.lss` files stay supported either way.
- [ ] More packaging options, once the alpha is stable.

## Deferred
- Windows and macOS ports (the core is portable; packages, signing and real tests on each system are needed first;
  see [docs/development/porting.md](docs/development/porting.md)).
- Linux ARM64.

## Not planned for now
- Telemetry, mandatory accounts or cloud synchronisation.
- Speedrun.com and racing integrations.

Changes in each release: [CHANGELOG.md](CHANGELOG.md).
