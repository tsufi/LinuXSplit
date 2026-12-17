# Manual checklist: Edit Splits

Mark each row PASS, FAIL (with a note) or NOT TESTED.

**Status (2026-12-09, Comparisons & Run History milestone):** no results have been reported for this checklist yet;
every row is still open. Changes since it was written:
- After resetting or deleting best segments, the Sum of Best now comes from the PB and the history, as in LiveSplit
  (it used to become empty).
- The Comparisons menu has more entries (duplicate, copy times, import, goal comparison), and the toolbar has
  History…. Their checks are in [MANUAL_TESTING_COMPARISONS_HISTORY.md](MANUAL_TESTING_COMPARISONS_HISTORY.md).

**Already automated:**
- Probe self-test (`run-editor`), on the platform-independent editor:
  - time text: parsing, validation, missing vs zero, 100 ns precision;
  - PB split, PB segment, best segment and comparison edits for each timing method;
  - automatic golds; order checks; clearing;
  - every reset; insert, remove (merged history) and move;
  - comparisons; copy/paste; undo/redo (capped);
  - icons in LiveSplit format; `.lss` round trips; an 80-segment × 1,500-attempt run.
- Headless desktop self-test, on the window:
  - the table, keyboard navigation and in-place editing;
  - invalid input, Delete, undo/redo, copy/paste, moving with Alt+Down and by drop, insert/remove;
  - comparisons, resets with confirmation, icons;
  - the running-run lock;
  - Apply (with backup, and a warning when the timer's splits changed meanwhile), Save (backup of the overwritten
    file), Cancel;
  - a lossless unchanged save; a 120-segment run.
- `--gui-test` in an isolated virtual KDE session at 1×, 1.5× and 2×: opened from the menu; layout fits at the
  default, minimum and large sizes; cell editor focus; Enter commits.

**Only you can check:** real mouse dragging, the system clipboard with other applications, real keyboard focus on
your desktop, how it looks at your scaling, and LiveSplit opening the saved file.

**Use copies, never your only splits.** Test with a copy of a splits file in a test configuration:
```
mkdir -p /tmp/lxs-edit && cp "<your splits>.lss" /tmp/lxs-edit/test.lss
XDG_DATA_HOME=/tmp/lxs-edit/data XDG_CACHE_HOME=/tmp/lxs-edit/cache linuxsplit --config /tmp/lxs-edit/config
```
Then Splits → Open Splits… → /tmp/lxs-edit/test.lss. Guide: [splits-editor.md](splits-editor.md). Pictures:
[screenshots/edit-splits/](screenshots/edit-splits/).

## Table and editing
| # | Steps | Expected | Result |
|---|---|---|---|
| E.1 | Splits → Edit Splits…. | The table shows icons, groups, names, PB split, PB segment, Best segment (gold) and your comparisons. Missing times show "—". Segment-only columns are tinted. | |
| E.2 | Click a time and type `1:23.4`, then press Enter. | The value is saved and the cursor moves down. Sum of Best, PB and possible time save update. | |
| E.3 | Type `abc` into a time and press Enter. | An orange message explains the format, and the cell stays in editing. Escape restores the old value. | |
| E.4 | Open a cell with F2 and press Enter without changing anything. | The value is unchanged, including any digits beyond milliseconds. | |
| E.5 | Edit a PB segment time. | The later PB splits move by the difference; their segment times stay the same. | |
| E.6 | Select cells (drag with Shift, Ctrl+click rows) and press Delete. | The times show "—". Ctrl+Z brings them back; Ctrl+Y clears them again. | |
| E.7 | Switch to Game Time, edit a time, then switch back. | Real Time values are unchanged. | |
| E.8 | Arrows, Tab, Home/End, Page Up/Down, Ctrl+A. | Focus and selection move as expected; the table scrolls to the cursor. | |
| E.9 | Resize the window and drag the column borders in the header. | Columns resize, and the header stays aligned while scrolling sideways. Nothing overlaps at the smallest size. | |

## Copy, paste and segments
| # | Steps | Expected | Result |
|---|---|---|---|
| E.10 | Copy a block of times (Ctrl+C), paste it into a spreadsheet, change it, and paste it back. | The values round-trip. An invalid value refuses the whole paste. | |
| E.11 | Paste one value onto a selection of several cells. | Every selected cell gets the value. | |
| E.12 | Drag a row by ⋮⋮ to another position; use Alt+Up/Down. | A red line shows the drop position. The segment moves with its own times, gold and icon, and the final PB time is unchanged. | |
| E.13 | Insert above and below; remove a segment that has times. | Inserted rows are empty. The removed segment's time merges into the next segment. Undo restores it. | |
| E.14 | Group column: give two segments the same group, save, and open the file in LiveSplit (if available). | LiveSplit shows a subsplit section. | |

## Comparisons, icons and resets
| # | Steps | Expected | Result |
|---|---|---|---|
| E.15 | Comparisons ▾ → New comparison from Personal Best…, then rename it and edit a time. | A new column appears with the PB times; the rename shows in the header. | |
| E.16 | Try the names "Best Segments" and "[Race] x". | Refused, with an explanation. | |
| E.17 | Delete a comparison. | Asks first; the column disappears. | |
| E.18 | Click a segment icon → Choose icon… (a large PNG), then the game icon. | The icons appear. Large images are scaled down. After saving, LiveSplit shows the icons (if available). | |
| E.19 | Try each entry of Clear & reset ▾, answering Cancel, then Reset. | Each one asks first. Cancel changes nothing; Reset does what it says, and Undo restores it. | |

## Apply, Save, Cancel and safety
| # | Steps | Expected | Result |
|---|---|---|---|
| E.20 | Make changes → Apply. | The timer shows the new times. The window stays open. The splits file is unchanged until Save. | |
| E.21 | Make changes → Cancel (and Escape, and the window's close button). | Asks to discard. "Keep editing" keeps the window and the changes. | |
| E.22 | Make changes → Save (or Ctrl+S). | The file is written and the window closes. The old file is in `backups/splits` in the configuration folder. | |
| E.23 | After applying timing changes, look in `backups/splits`. | There is a `…-before-edit@….lss` copy of the previous splits. | |
| E.24 | Start a run (global hotkey) with the editor open. | A notice appears; Apply and Save are unavailable until the run is reset. | |
| E.25 | With the editor open, start and reset a run with a global hotkey, then Apply. | A warning says the timer's splits changed meanwhile. | |
| E.26 | Open the saved file in LiveSplit (if available). | PB, golds, history, comparisons, icons, subsplits and autosplitter settings are intact. | |
| E.27 | Open a large splits file (many segments and attempts). | The editor opens and edits respond without noticeable delay. | |

## Earlier checklists (still open)
Nothing here replaces them: MANUAL_TESTING_UI_POLISH.md, MANUAL_TESTING_PHASE14.md, MANUAL_TESTING_PHASE13.md,
MANUAL_TESTING_LAYOUT_COMPAT.md, MANUAL_TESTING_PHASE12.md, MANUAL_TESTING_PHASE10_11.md and MANUAL_TESTING.md.
The OBS transparency, FPS and long-running resource checks are still open, as is the extended real-world testing.
