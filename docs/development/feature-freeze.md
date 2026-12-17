# Feature freeze for 0.1.0-alpha.1 (2026-12-16)

The final development roadmap's phase 4. From this point, only fixes, tests, documentation and release work go in.
New features wait for a later version. The version stays **0.1.0-alpha.1**.

Frozen at commit `acc8607` (phase 3) plus this document. Size: 231 C# files, 68,339 lines in 10 projects; 609
tracked files.

## Rules after the freeze
- **Allowed:** fixes for defects found by tests, soaks, the security review or manual checks; tests; documentation;
  packaging and release scripts.
- **Not allowed:** new features, new settings (except to fix a defect), new network listeners or remote commands,
  new file formats, dependency upgrades other than security fixes.
- Every fix is described in CHANGELOG.md and in the development record, with the test that shows it.

## Inventory

**Maturity labels:**
- **Alpha:** complete and tested automatically, and parts have been checked by hand by the owner.
- **Experimental:** opt-in, labelled in the UI.
- **New:** added in the final roadmap; automated tests only, no manual check yet.

| Area | What | Maturity | Automated evidence | Manual checklist |
|---|---|---|---|---|
| Timer | LiveSplit-compatible engine: Real/Game Time, pauses, load removal, skip/undo, resets with the update question, comparisons and deltas | Alpha | probe `timer-engine`, `comparisons`, `timer-formats`; desktop self-test | MANUAL_TESTING*.md (partly passed by the owner) |
| Splits `.lss` | Open/save/round trip, unknown XML kept, large files streamed (up to 8 GiB) | Alpha | probe `storage`, `storage-ondemand`, `layout-compat`; RE9 copies | MANUAL_TESTING_EDIT_SPLITS.md |
| Splits editor, Run History, Clean Sum of Best | Editing, history browsing and deletion with undo | Alpha | probe `run-editor`; desktop self-test | MANUAL_TESTING_EDIT_SPLITS.md, …COMPARISONS_HISTORY.md |
| Layouts | LiveSplit `.lsl` import/export, Layout Editor, components, images and blur | Alpha | probe `layouts`, `layout-compat`, `components`, `style`; GUI gallery | MANUAL_TESTING_LAYOUT_COMPAT.md |
| Autosplitters | ASL (sandboxed host), WASM, visual (`.lxsva`), Mode Manager | Alpha | probe `asl-*`, `wasm`, `visual-*`, `modes`; sound stress | MANUAL_TESTING_PHASE10_11.md, PHASE12 |
| Streaming | Web displays (localhost by default), OBS, LiveSplit Server and integration API (both off by default) | Alpha | probe `web-*`, `phase13` | MANUAL_TESTING_PHASE13.md |
| Community content | Offline index, package install/rollback, malicious-package checks | Alpha | probe `community` | MANUAL_TESTING_PHASE12.md |
| Desktop integration | Global hotkeys (portal/X11), tray, autostart, launcher, clean shutdown | Alpha | probe `phase13`; desktop self-test | MANUAL_TESTING_PHASE13.md |
| Splits library | SQLite library, Game Library, import/export, backups, on-demand history | **Experimental** (opt-in) | probe `storage*`, `storage-fuzz`, `storage-soak`, `storage-faults` | MANUAL_TESTING_NATIVE_STORAGE.md (open) |
| Run Analytics | Tables, charts and date ranges; indexed queries for library splits | New | probe `analytics`, `analytics-fuzz`; desktop self-test | MANUAL_TESTING_FINAL_ROADMAP.md A.1–A.6 |
| Notes, goals, profiles | Per-splits companion data, attempt notes | New | probe `companions`; desktop self-test | …FINAL_ROADMAP.md Q.1–Q.6 |
| Switch Splits, Session Summary, Diagnostics | Quick switching, daily statistics with playtime, redacted report | New | probe `diagnostics`, `session-statistics`; desktop self-test | Q.7–Q.12 |
| Practice Mode | Sections, targets, history, engine hold | New | probe `practice`; desktop self-test (both backends, mutation-checked) | P.1–P.8 |
| Packaging | Portable tarball, AppImage, Arch package, source archive, SBOM | Alpha | `--smoke-test`, packaging scripts, fake-home upgrade test | MANUAL_TESTING_PHASE14.md |

**Not in this version** (see ROADMAP.md):
- Windows, macOS and ARM64 builds;
- cloud sync, accounts, telemetry, Speedrun.com and racing integrations;
- an update check (only designed, in docs/versioning.md);
- a separate streamer-mode switch;
- practice control over the network.

## Audits at the freeze

| Audit | Method | Result |
|---|---|---|
| Build | Release build of every project, `--no-incremental -warnaserror` | 0 warnings, 0 errors |
| Tests | Probe self-test (46 groups) and desktop self-test (headless) | Both exit 0 (2026-12-16, on `acc8607`'s tree) |
| CI | Build workflow (restore with NuGet audit, build, probe, sound stress, desktop self-test) | Green on every commit of this roadmap that was checked (private development CI) |
| Open markers | `TODO`/`FIXME`/`HACK`/`XXX` in `src/**/*.cs` | 0 |
| Dependencies | 8 direct packages: Avalonia 12.2.1 (+ Desktop, Headless, Themes.Fluent), Microsoft.CodeAnalysis.CSharp 5.0.0, Microsoft.Data.Sqlite.Core 10.0.16, SQLitePCLRaw.bundle_e_sqlite3 2.1.14, Wasmtime 50.0.1 | Licences listed in THIRD_PARTY_NOTICES.md; NuGet vulnerability audit active in CI and passing |
| Documentation links | Every relative link in `docs/**/*.md` and the top-level `*.md` | 4 broken links in docs/development/probe.md, fixed. Now 0 |
| Menu commands | `DesktopSelfTest.MenuInventory`: every command reachable once, in order; each window-opening command opens its window | 69 entries; enforced by the self-test |
| Hotkey actions | `HotkeyAction` enum, defaults in `HotkeyBindings.GlobalDefaults` and `IntegrationSettings` | 22 actions. The 9 added in this roadmap are unbound by default, so no existing binding changes |
| Network listeners | Defaults in settings classes | Web displays: localhost only, token URLs. LiveSplit Server and integration API: off by default, localhost only. LAN only after a confirmation, and control always needs a token. No new listener in this roadmap |
| Data written | Paths in the code | Under the configuration folder: `settings.json`, `layouts/`, `backups/`, `logs/`, `recovery.lss`, `recovery-library.json`, `run-statistics.json`, `runs/` (new), `practice/` (new), `web-themes/`, `layout-assets/`, `community-installed.json`, `cache/`. Under the data folder (library opt-in only): `library.db`, `library-backups/`. Nothing outside these, except files the user chooses and the launcher and autostart entries the user enables |
| Defaults | `.lss` default, SQLite opt-in, version | Unchanged: `StorageBackend.Xml` default; library experimental; 0.1.0-alpha.1 |
| Owner decisions | Branding, provenance, legal, contact, public identity | Still open. See the release-readiness document (phase 8); none were decided here |
