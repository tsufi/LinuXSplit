# Manual checklist: stability fixes and the experimental splits library

Mark each row PASS, FAIL (with a note) or NOT TESTED. Nothing here has been checked by a person yet. The Modern UI
checklist (MANUAL_TESTING_UI_POLISH.md, "Modern UI") is still open as well.

**What is already automated:**
- **Desktop self-test** (headless): `.lss` stays the default; the opt-in; saving to the library (normal, background,
  automatic after a reset, and not when automatic saving is off); one location at a time; startup from the library;
  import with duplicate detection; export options; migration both ways; a damaged library left unchanged; the Game
  Library, Run Analytics and Settings → Storage windows open.
- **Probe `storage` group:**
  - lossless round trips (zero ≠ missing, negative ids, duplicate attempt ids, icons, unknown XML);
  - the same comparisons from `.lss` and from the library;
  - incremental saves;
  - refusal of a save over another instance's change;
  - cancelled imports leaving nothing;
  - text files, other programs' databases, newer libraries and damaged files refused or reported;
  - verified backups, compacting, analytics.
- **`--sound-stress`:** 1,000,000 player starts with players that exit at once, replacement, disposal during playback
  and failing players.
- **`library-check` on copies of your RE9 splits:** all equal after a round trip, and the files were not changed.

**What only you can check:** real sound output, the look of the new windows on your desktop, and working with the
library over days with your own splits.

Use a separate test configuration. With `--config`, the library is created next to that configuration, not in your
data folder:
```
linuxsplit --config /tmp/lxs-db-config
```
Use **copies** of your splits for the import rows.

## Sound effects (FIX-01)
| # | Steps | Expected | Result |
|---|---|---|---|
| S.1 | Layout with Sound Effects for Split, Personal Best and Reset. Split quickly many times in a row (hold the split key or tap fast). | Every split plays or replaces the previous sound; LinuXSplit never freezes; the timer keeps counting. | |
| S.2 | Layout Editor → Sound Effects → Test a long sound, close the Layout Editor while it plays. | The sound stops when the editor closes. | |
| S.3 | Play a long sound (split), then quit LinuXSplit. | The sound stops; no `pw-play`/`paplay` process is left (`pgrep -a pw-play`). | |
| S.4 | Choose an output device, unplug it (or pick one that is not connected), split. | The sound plays on the system default; the log says so once. | |
| S.5 | A Sound Effect pointing to a file that was deleted. Split. | No sound for that event, no error dialog, no freeze. | |

## Storage choice (DB-D)
| # | Steps | Expected | Result |
|---|---|---|---|
| D.1 | New configuration: Getting Started opens. | A "Where should LinuXSplit keep your splits?" panel at the top; `.lss` files preselected. | |
| D.2 | Choose "Splits library (SQLite) — Experimental", then "Keep .lss files" in the warning. | The choice goes back to `.lss` files; nothing changes. | |
| D.3 | Choose the library again and confirm. | Settings → Storage shows the library selected; no database file yet ("created when you first save or import"). | |
| D.4 | Settings → Storage: read the texts. | Clear what each option does; the library is marked experimental; it says the database is local and not encrypted. | |
| D.5 | Switch back to `.lss` files. | Splits that are open stay where they are; nothing is deleted. | |

## Library use (DB-C, DB-E, DB-F)
| # | Steps | Expected | Result |
|---|---|---|---|
| L.1 | Library on. New Splits…, then Save Splits. | No file dialog; the splits are saved to the library (log: "saved splits to the library"). | |
| L.2 | Run a few attempts with automatic saving off, then quit and choose Don't save. Restart. | The attempts are restored from the recovery copy and marked unsaved; the library still has the old version until you save. | |
| L.3 | Turn automatic saving on (Settings → Comparisons & saving). Run and reset an attempt. | The attempt is in the library right away (Game Library: attempts went up). | |
| L.4 | Splits → Game Library… → Import… a **copy** of an RE9 `.lss`. | A preview with segments, attempts and history counts. After Import, the entry appears; the copy's modification time is unchanged. | |
| L.5 | Import the same copy again. | The preview says it is already in the library (same file); importing again adds a separate entry. | |
| L.6 | Open the imported entry. Compare with the same file opened as `.lss` (another test configuration). | The same splits, personal best, golds, comparisons and Run History. | |
| L.7 | Game Library: search, Favourite, Archive (and Show archived), Title…. | Each works; archived entries are hidden until "Show archived". | |
| L.8 | Remove… an entry that is not open. | Asks first and says files outside are not touched; a backup is made; the entry disappears; the source `.lss` is still there. | |
| L.9 | Splits → Export LiveSplit Splits… with everything ticked; open the file in LiveSplit (if available) or in another test configuration. | The same splits; the splits in use stay in the library. | |
| L.10 | Export again without attempt and segment history. | The file has the personal best, golds and comparisons, no history. | |
| L.11 | Save Splits As… a `.lss` file while a library entry is open. | From now on Save writes that file; the library entry stays as it was. | |
| L.12 | Two LinuXSplit windows (two processes) on the same test configuration: open the same entry in both, save in one, then save in the other. | The second save is refused with a clear message; nothing is overwritten. | |

## Library safety and maintenance (DB-G)
| # | Steps | Expected | Result |
|---|---|---|---|
| G.1 | Settings → Storage → Back up now; Check integrity. | A backup file in `library-backups/`; "No problems found". | |
| G.2 | Restart LinuXSplit twice on the same day. | At most one automatic backup per day. | |
| G.3 | Close LinuXSplit; replace `library.db` in the test configuration with a text file; start. | LinuXSplit starts; Settings → Storage says the library could not be opened; the text file is unchanged. | |
| G.4 | Settings → Storage → Compact…. | Asks first, makes a backup, reports the size before and after. | |
| G.5 | Settings → Storage → Import .lss files… (several copies) and Export library to .lss files… into an empty folder. | A summary of done, skipped and failed; the source files unchanged; exported files open as `.lss`. | |

## Run Analytics (DB-H)
| # | Steps | Expected | Result |
|---|---|---|---|
| A.1 | Splits → Run Analytics… on an RE9 entry. | Summary (attempts, finished, PB, Sum of Best, playtime); Segments shows where attempts were reset; Improvements and Days fill. | |
| A.2 | Switch Real Time / Game Time. | The numbers change to the other timing method. | |
| A.3 | Compare with Run History for the same splits. | Attempt counts, PB and Sum of Best agree. | |

## Displays and scaling
| # | Steps | Expected | Result |
|---|---|---|---|
| V.1 | Game Library, Run Analytics, Settings → Storage and Getting Started at 100 %, 150 % and 200 % scaling. | Nothing cut off; text readable; buttons wrap on narrow windows. | |
| V.2 | Keyboard: Tab through the Game Library and Settings → Storage; Enter on a Game Library row. | Every control is reachable; Enter opens the entry. | |

## Large histories and reliability (DB-J)

Use a test configuration (`--config`) and synthetic or copied splits. To make a large test file:
`LinuxSplit.Probe dbj-bench gen 100 100000 /tmp/large.lss` (about 600 MB, 4.4 million segment times). Delete it
afterwards.

| # | Steps | Expected | Result |
|---|---|---|---|
| J.1 | Open the large `.lss` file (Open Splits…). | It opens (the former 64 MB limit is gone). Memory use is high (the file is held in memory), and the timer works. | |
| J.2 | Game Library → Import… the large file; press Cancel during the import. | Progress with MiB and records; after Cancel, "Nothing was added to the library"; the Game Library is unchanged. | |
| J.3 | Import it again and let it finish; open the entry. | The entry opens within about a second; the timer shows comparisons at once (calculated during the import). | |
| J.4 | Run an attempt, reset. | The timer stays responsive; "Calculating comparisons…" appears briefly at the bottom right; comparisons and Sum of Best then show values, never the old ones. | |
| J.5 | Split during "Calculating comparisons…". | The split is recorded at the moment you pressed it. | |
| J.6 | Run History on the large entry. | The attempt list appears at once ("…" in the Reached column for a moment, then filled); selecting a segment shows its history. | |
| J.7 | Export… the large entry, Cancel half-way, then export again to the same file. | After Cancel the previous file (if any) is unchanged; the second export completes and says it was checked. | |
| J.8 | With automatic saving off: run an attempt on a library entry, then end LinuXSplit with `kill -9`. Start it again. | The unsaved attempt is back (recovery journal), and the window title shows "•". Save Splits saves it. | |
| J.9 | With automatic saving on: reset several times quickly, then quit at once. | LinuXSplit waits for the running save; after restarting, every attempt is in the splits. | |
| J.10 | Start a save (Save Splits) of a large `.lss` file and immediately open other splits. | The other splits open; the large file is not overwritten with them (the log says the save wrote nothing). | |
| J.11 | Open an older library (made by the previous LinuXSplit version) with this version. | It opens; `library-backups/` has a `…before-upgrade-v1.db` copy; the log says the library was upgraded. | |
| J.12 | The window title. | "LinuXSplit •" with unsaved changes, "(saving…)" while a save runs, "LinuXSplit" after saving. | |
| J.13 | Use the library splits for a long session (an hour or more of attempts, several resets a minute). Watch LinuXSplit's memory (System Monitor). | Memory rises a little with the session's attempts but does not keep climbing at the earlier rate; the timer stays responsive. | |
| J.14 | Quit LinuXSplit right after starting it, on a day when the automatic library backup runs (Settings → Storage, back up at start). | Quitting waits for the backup (a few seconds at most for normal libraries); `library-backups/` has a complete `@auto.db` and no `.partial` file. | |
