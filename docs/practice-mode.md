# Practice Mode

Practice Mode times a part of your splits (one segment or a range of segments) as often as you like. It compares
each try with your Personal Best, your best segments or your segment goals. **It never changes your official
records.**

## What practice never changes
- Personal Best, best segments (golds), Sum of Best;
- the attempt counter, the attempt history and the segment history;
- generated comparisons (Average, Median, Balanced PB and others);
- the official run statistics: attempts, resets, finished runs, PBs, golds, playtime;
- the splits file or library entry; practice does not mark the splits as changed.

A practice segment faster than your gold is shown in gold in the Practice window only. Nothing is ever promoted to
the official records. To improve a gold or the PB, do it in a normal run.

## Starting
1. Reset or finish the official attempt.
2. **Splits → Practice…** (or the *Practice: open Practice Mode* hotkey).
3. Choose **From** and **To** segments and what to **Compare with**:
   - *Personal Best*: the PB's segment times;
   - *Best segments*: your golds;
   - *Segment goals*: the goals from Notes & Goals;
   - *Nothing*.
4. **Start practice**.

While practice is active:
- The timer window shows "Practice — official timer held", and its title ends in "— Practice".
- The official timer is **held**. Hotkeys, the timer menu, autosplitters, LiveSplit Server and the integration API
  cannot start, split or reset it. Switching the shown comparison or timing method still works.
- The **timer hotkeys control practice**: Start/Split, Reset, Undo, Skip and Pause.

## Controls
| Action | Button | Hotkey |
|---|---|---|
| Start, or split (the last split of the section finishes the try) | Start / Split | Start / Split |
| End the try (kept as not finished) | Reset | Reset |
| End the try and start again at once | Restart | *Practice: restart the section* |
| Undo the last split of a running try | Undo | Undo Split |
| Skip a segment (its time goes into the next one) | Skip | Skip Split |
| Pause / resume | Pause | Pause |
| The same number of segments after / before | Next section ▶ / ◀ Previous section | *Practice: next / previous section* |
| End practice | End practice (or close the window) | *Practice: end Practice Mode* |

The practice hotkeys are unbound by default (Settings → Hotkeys).

A finished try is already stored, so it cannot be undone. A skipped segment and the segment after it have no time
of their own and never count as a best practice time.

## Saved sections
Type a name and choose **Save section** to keep the current range and comparison. Saved sections are kept with the
notes and goals of these splits (never in the splits file). They follow renamed or moved segments whose names are
unique. If a section no longer matches, the window says so instead of guessing.

## Practice history and statistics
- Each try (finished or not) is appended to `~/.config/linuxsplit/practice/<hash>.jsonl`, one line per try, for
  these splits. With Save As or a move into the library, the history is copied to the new place.
- The window shows, for the chosen section: tries, finished tries, best, average and latest time, and each segment's
  best practice time. Tries made before segments were renamed or moved are left out of these numbers, but they
  stay in the file.
- Practice history is never deleted automatically. A damaged line (for example after a power loss) is skipped and
  counted; the file is not rewritten.
- The Session Summary and the stats in web displays and the integration API count practice tries and practice time
  apart from official attempts.
- New splits that have not been saved can be practised, but their results are not kept.

## Limits
- Practice times are **Real Time**. Autosplitters do not run practice, so there is no load removal. Segment goals in
  Game Time are compared as they are, and the window warns about this.
- Opening other splits ends practice.
- Practice cannot be controlled by LiveSplit Server or the integration API. This is on purpose, so that no new remote
  control is added.
