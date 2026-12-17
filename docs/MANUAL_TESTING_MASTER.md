# Master manual checklist (status 2026-12-16)

One page over every manual checklist: how many rows each has, what the owner has reported, and which rows matter
most before a public alpha. The rows themselves stay in their checklists, and results are entered there. Only
results reported by a person count as passed. Automated and virtual-session tests are recorded separately and never
mark a row passed.

| Checklist | Area | Rows | Passed | Partly | Failed | Open |
|---|---|---|---|---|---|---|
| [MANUAL_TESTING.md](MANUAL_TESTING.md) | Phases 5–9: WASM, Mode Manager, web displays, visual autosplitters | 36 | 0 | 0 | 0 | 36 |
| [MANUAL_TESTING_PHASE10_11.md](MANUAL_TESTING_PHASE10_11.md) | Visual autosplitters, `.lxsva` | 20 | 0 | 0 | 0 | 20 |
| [MANUAL_TESTING_PHASE12.md](MANUAL_TESTING_PHASE12.md) | Community content | 18 | 2 | 3 | 0 | 13 |
| [MANUAL_TESTING_PHASE13.md](MANUAL_TESTING_PHASE13.md) | Desktop integration, streaming, servers | 40 | 23 | 2 | 0 | 15 |
| [MANUAL_TESTING_PHASE14.md](MANUAL_TESTING_PHASE14.md) | Packages and installation, real-world release checks | 27 | 0 | 0 | 0 | 27 |
| [MANUAL_TESTING_LAYOUT_COMPAT.md](MANUAL_TESTING_LAYOUT_COMPAT.md) | LiveSplit layouts | 51 | 18 | 7 | 0 | 26 |
| [MANUAL_TESTING_EDIT_SPLITS.md](MANUAL_TESTING_EDIT_SPLITS.md) | Splits editor | 27 | 0 | 0 | 0 | 27 |
| [MANUAL_TESTING_COMPARISONS_HISTORY.md](MANUAL_TESTING_COMPARISONS_HISTORY.md) | Comparisons, Run History | 29 | 0 | 0 | 0 | 29 |
| [MANUAL_TESTING_UI_POLISH.md](MANUAL_TESTING_UI_POLISH.md) | UI polish and the modern UI | 31 | 0 | 0 | 0 | 31 |
| [MANUAL_TESTING_NATIVE_STORAGE.md](MANUAL_TESTING_NATIVE_STORAGE.md) | Stability fixes, experimental library, DB-J | 46 | 0 | 0 | 0 | 46 |
| [MANUAL_TESTING_FINAL_ROADMAP.md](MANUAL_TESTING_FINAL_ROADMAP.md) | Analytics, quality of life, Practice Mode | 26 | 0 | 0 | 0 | 26 |
| **Total** | | **351** | **43** | **12** | **0** | **296** |

"Partly" means a person reported some of the row's expectations; the rest of the row is still open.

## Before a public alpha: rows that matter most
These rows cover what automated and virtual-session tests cannot show: real hardware, real desktops, OBS, real
games and installation on a clean system. Recommended order:
1. **Install and start from each package on a clean user account** (MANUAL_TESTING_PHASE14.md, P.*): portable,
   AppImage, Arch package; upgrade from the previous alpha; removal keeps your data.
2. **A real speedrun session of at least an hour** with your splits, layout, autosplitter and OBS
   (PHASE14 R.*, LAYOUT_COMPAT L.39 rest): timing against LiveSplit or a video, load removal, global hotkeys in
   fullscreen and Proton games.
3. **Saving and recovery with your own splits**: Edit Splits, the reset question, Run History (EDIT_SPLITS,
   COMPARISONS_HISTORY), and a forced kill after a reset (FINAL_ROADMAP Q.12).
4. **Practice Mode isolation with real hotkeys** (FINAL_ROADMAP P.1–P.3, P.7): the most important new promise.
5. **Web displays and OBS** (MANUAL_TESTING.md phase 7 rows, PHASE13 rest): transparency, update rate, reconnects.
6. **Screen reader and keyboard use** of the main windows (UI_POLISH, FINAL_ROADMAP A.5, P.8).
7. **Experimental library** only if it is offered in the alpha (NATIVE_STORAGE J.*). It stays opt-in and labelled
   experimental either way.

Rows not listed can follow during the alpha; they cover features that are opt-in or already well covered by
automated tests.
