# Manual checklist: Comparisons & Run History

Mark each row PASS, FAIL (with a note) or NOT TESTED.

**Already automated:**
- Probe self-test (`comparisons`):
  - every generated comparison on hand-checked runs (skipped splits, missing game time, no history);
  - goal comparisons: reachable targets, capped targets, no history, missing segments;
  - Clean Sum of Best, which never flags legitimate golds;
  - selection and quick switching, also during a run (recorded times unchanged), and the fallback when a comparison
    is deleted;
  - reset semantics: history, golds, discard, PB with imported history, FixSplits;
  - editor operations with undo/redo; the source run is never changed (copy-on-write); history views and deletion
    impact; `.lss` round trips;
  - performance at 80 segments × 1,500 attempts and 200 × 20,000.
- Differential test against the LiveSplit 1.8 source (not committed): 5,000 random runs,
  145,000 comparisons, 0 differences.
- Headless desktop self-test:
  - the menu with all comparisons; persistence across restarts and the fallback in other splits; quick-switch
    settings; the snapshot used by web displays and the LiveSplit Server;
  - the reset question (keep running, discard, update; automatic resets never ask; asking off); autosave rules;
  - Run History (summary, status, search, dates, sorting, deleting with undo, segment history, removing entries, Apply
    with backup, refused during a run);
  - Clean Sum of Best and Goal dialogs; Edit Splits duplicate, copy times and import;
  - the Comparisons & saving settings page.
- Screenshots in an isolated virtual session: [screenshots/comparisons-history/](screenshots/comparisons-history/).

**Only you can check:** your own splits and history (with a copy), real hotkeys, how it looks at your scaling, OBS and
browser displays, and LiveSplit opening the saved file.

**Use copies, never your only splits:**
```
mkdir -p /tmp/lxs-cmp && cp "<your splits>.lss" /tmp/lxs-cmp/test.lss
XDG_DATA_HOME=/tmp/lxs-cmp/data XDG_CACHE_HOME=/tmp/lxs-cmp/cache linuxsplit --config /tmp/lxs-cmp/config
```
Then Splits → Open Splits… → /tmp/lxs-cmp/test.lss. Guide: [comparisons-and-history.md](comparisons-and-history.md).

## Comparisons
| # | Steps | Expected | Result |
|---|---|---|---|
| C.1 | Timing → Active Comparison. | Personal Best, your custom comparisons, then Best Segments … None; the current one is checked. | |
| C.2 | Choose Average Segments, then Median Segments, then Latest Run. | The comparison column, deltas and Possible Time Save change at once. Compare a few values with LiveSplit on the same file (if available). | |
| C.3 | Use the Next/Previous Comparison hotkeys several times. | They cycle through Personal Best, your custom comparisons, Best Segments and Average Segments. | |
| C.4 | Settings → Comparisons & saving: add Worst Segments, remove a custom comparison; use the hotkeys again. | The cycle follows the settings; the cycle text in Settings matches. | |
| C.5 | Choose a custom comparison, quit, start again. | It is still selected. | |
| C.6 | Open other splits without that comparison, then the first ones again. | Personal Best for the other splits; your choice returns for the first. | |
| C.7 | Switch comparisons during a run, then reset and look at Run History. | Only the display changed; recorded times are the run's real times. | |
| C.8 | With a web display open (OBS or browser), switch comparisons. | The display follows; no extra flicker or lag. | |

## Comparison management (Edit Splits → Comparisons ▾)
| # | Steps | Expected | Result |
|---|---|---|---|
| C.9 | New comparison from → Average Segments. | A frozen copy appears as a column. | |
| C.10 | Duplicate a comparison; Copy times from Personal Best (current timing method), then (both). | Only the chosen method changes in the first case. Undo restores. | |
| C.11 | Import from splits file… with another splits file of the same game. | It says how many segments matched and lists unmatched names before importing; matched segments get times. | |
| C.12 | Generate goal comparison…: a target between your Sum of Best and PB; then one faster than the Sum of Best. | The preview reaches the target; the fast one is capped with an explanation. Create adds the column. | |
| C.13 | Save, open the file in LiveSplit (if available). | The comparisons appear in LiveSplit with the same times. | |

## Reset question and saving
| # | Steps | Expected | Result |
|---|---|---|---|
| C.14 | Start, split once quickly (a new best segment), press the Reset hotkey. | The question lists the new best segment. Keep running returns to the run. | |
| C.15 | Reset again → Discard attempt. | Nothing is recorded (Run History unchanged). | |
| C.16 | Repeat → Update times. | The attempt and the gold are recorded. | |
| C.17 | Let the autosplitter reset a run with a gold. | No question; times are updated. | |
| C.18 | Settings: turn off "Ask before updating times"; reset with a gold. | No question; times are updated. | |
| C.19 | Turn on autosave; Save Splits once; record an attempt. | The file on disk has the new attempt. | |

## Run History
| # | Steps | Expected | Result |
|---|---|---|---|
| C.20 | Splits → Run History…. | The summary shows the attempt counter and the number in history separately; completion rate, PB, Sum of Best, average/median and total playtime look right. | |
| C.21 | Search for an attempt number, filter by Reset, set a date range, sort by Real Time. | The list follows each filter; "x of y shown" is right; scrolling stays smooth. | |
| C.22 | Select an attempt. | Its split times appear; golds are highlighted; skipped splits are labelled. | |
| C.23 | Delete two attempts; read the confirmation; Undo; delete again; Apply. | The confirmation names golds/PB from those attempts and says they are kept. Undo restores. Apply makes a backup (backups/splits). | |
| C.24 | Segments tab: pick a segment, remove one entry. | Skipped and combined entries are marked; statistics update; the stored gold is unchanged. | |
| C.25 | Start a run while Run History is open. | A notice appears and Apply is unavailable until the reset. | |
| C.26 | Open History… from Edit Splits, delete an attempt, close, Cancel Edit Splits. | Nothing changed in the timer. | |

## Clean Sum of Best
| # | Steps | Expected | Result |
|---|---|---|---|
| C.27 | Run History → Clean Sum of Best… on splits with skipped splits. | Only combined times faster than the golds they span are listed, with attempt, segments and both times. "Nothing to clean" otherwise. | |
| C.28 | Mark one entry, check the Sum of Best before/after, then Remove; Undo. | The after value matches; golds unchanged; Undo restores. | |

## Large histories
| # | Steps | Expected | Result |
|---|---|---|---|
| C.29 | With a splits file with many attempts (1,000+), open Run History, search, sort and switch comparisons. | Opens in about a second; no stutter while the timer runs. | |
