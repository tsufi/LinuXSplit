# Manual checklist: analytics charts, quality of life and Practice Mode

Mark each row PASS, FAIL (with a note) or NOT TESTED. Nothing here has been checked by a person yet.

**What is already automated:**
- **Probe:**
  - `analytics`: library queries equal the in-memory calculation, ranges, snapshot isolation, downsampling;
  - `analytics-fuzz`;
  - `storage-fuzz`: in-memory vs streamed comparisons;
  - `companions`: storage, damaged files, copy without overwrite, segment references, read-only goal progress;
  - `diagnostics`: redaction;
  - `session-statistics`: daylight saving, playtime, practice counted apart;
  - `practice`: session timing, the engine hold against every source, history file, summary.
- **Desktop self-test (headless):**
  - the Run Analytics report sources, charts, periods and empty range;
  - every new menu command opens its window;
  - the diagnostics report hides the home folder;
  - attempt notes are saved outside the splits and are searchable;
  - Practice Mode with `.lss` and library splits: hotkey-driven tries faster than every gold; menu, autosplitter,
    server and API commands refused; afterwards the run, file or library entry, data version, unsaved state and
    official statistics are unchanged.

**What only you can check:** how charts and the new windows look and read on your desktop, a screen reader, real
hotkeys, and use over several days.

Use a separate test configuration and **copies** of your splits:
```
XDG_DATA_HOME=/tmp/lxs-fr-data XDG_CACHE_HOME=/tmp/lxs-fr-cache linuxsplit --config /tmp/lxs-fr-config
```

## Run Analytics (phase 1)
| # | Steps | Expected | Result |
|---|---|---|---|
| A.1 | Open copied splits with a long history. Splits → Run Analytics…, then visit every tab. | Every tab shows a chart and a table; hovering a point shows its value; nothing animates. | |
| A.2 | Range: 7 days, 30 days, 12 months, Custom with an end date of today. | The numbers change with the range; the end date is included; undated attempts are counted apart. | |
| A.3 | Same splits in the library (Import), then Run Analytics on the entry. | The source line says "library queries"; the numbers equal A.1. | |
| A.4 | Activity: Day / Week / Month / Year. | The bars regroup; the weeks start on Monday. | |
| A.5 | Screen reader (Orca) on a chart. | It reads the chart description (kind, number of points, range). | |
| A.6 | Large library history (≥ 400,000 rows): reset once and watch "Calculating comparisons…". | It disappears in a few seconds; the comparisons are then shown. | |

## Notes, goals and profiles (phase 2)
| # | Steps | Expected | Result |
|---|---|---|---|
| Q.1 | Splits → Notes & Goals…: write a run note and a segment note, set a full-run goal and one gold goal, then Save. Close and reopen LinuXSplit. | Everything is still there; the splits file is unchanged (compare checksums). | |
| Q.2 | Set a profile (Game Time, Best Segments). Open other splits, then reopen these. | The timing method and comparison switch to the profile's. | |
| Q.3 | Rename a segment with a note in Edit Splits and save. Open Notes & Goals. | The note follows if the name is unique; otherwise a banner names the note that no longer matches. | |
| Q.4 | Save Splits As… to a new file. | The notes and goals are present for the new file as well. | |
| Q.5 | Damage `~/.config/…/runs/<file>.json` (in the test configuration) by hand, then open Notes & Goals. | Empty notes, a log line about the damaged file, and a `.damaged-…` copy kept. | |
| Q.6 | Run History: add a note to an attempt, search for a word in it, then clear it. | Saved at once; the Note column and search show it; the splits are not marked changed. | |

## Switching, sessions, hotkeys, diagnostics (phase 2)
| # | Steps | Expected | Result |
|---|---|---|---|
| Q.7 | Splits → Switch Splits…: search, then open a recent file and a library favourite. | Both open; with unsaved changes the usual question appears first. | |
| Q.8 | Start an attempt, then try Switch Splits (menu and hotkey). | The menu entry is disabled; the hotkey does nothing. | |
| Q.9 | Bind hotkeys to Switch Splits, Game Library, Run History and Run Analytics; press each one while LinuXSplit is not focused. | Each window opens. | |
| Q.10 | Do a few attempts, then Splits → Session Summary…. | Today's attempts, resets, finished runs and playtime match what you did. | |
| Q.11 | Help → Diagnostics…: read the report, tick "Include network addresses", then Copy and Save. | No tokens and no home folder; addresses appear only when ticked; the saved file equals the text shown. | |
| Q.12 | Kill LinuXSplit (`kill -9`) after a reset with unsaved changes, then start it again. | The changes are restored; the log mentions the unclean shutdown and that a running attempt is not recovered. | |

## Practice Mode (phase 3)
| # | Steps | Expected | Result |
|---|---|---|---|
| P.1 | Note the PB, golds, attempt count and file checksum. Splits → Practice…, choose 2–3 segments, Start practice, do several tries with the real hotkeys (one finished, one reset, one restarted). Close the window. | The PB, golds, attempt count, Run History and file checksum are unchanged; Session Summary shows the practice tries apart. | |
| P.2 | During practice, press the timer hotkeys with LinuXSplit unfocused (global hotkeys). | They control practice; the official timer never starts. | |
| P.3 | With an autosplitter that starts on its own (or a LiveSplit Server client), trigger a start while practising. | The official timer stays stopped; the log shows nothing harmful. | |
| P.4 | Practise a segment faster than its gold. | Gold colour in the Practice window only; the timer's golds are unchanged after practice. | |
| P.5 | Save a section, rename one of its segments in Edit Splits, open Practice again and choose the section. | It follows a unique name; otherwise it says the section no longer matches. | |
| P.6 | Bind the practice hotkeys (open, restart, next/previous section, end) and use each. | Each works; "end" releases the official timer (banner gone). | |
| P.7 | Library splits: repeat P.1. | Same result; the library entry is unchanged. | |
| P.8 | Screen reader on the Practice window. | The fields, the time and the table are announced. | |

