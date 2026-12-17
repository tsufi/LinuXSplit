# Comparisons and run history

The timer compares your current run against one **comparison** at a time. The deltas, the split times in the
comparison column, Possible Time Save, web displays and the LiveSplit Server all use it.

## Choosing a comparison
- **Timing → Active Comparison** lists every comparison. The current one is checked. The list has three groups:
  Personal Best, your custom comparisons, then the generated ones.
- **Timing → Previous / Next Comparison** (and their hotkeys) step through the *quick-switch* comparisons. Choose
  which ones take part in **Settings → Comparisons & saving**. By default these are Personal Best, Best Segments,
  Average Segments and your custom comparisons, as in LiveSplit.
- The choice is remembered across restarts. If other splits don't have that comparison (for example, a custom one),
  Personal Best is used for them. Your choice comes back when you open splits that have it.
- You can switch at any time, also during a run. Only what is displayed changes; recorded times stay the same.

## Comparisons
LinuXSplit computes the generated comparisons exactly as LiveSplit 1.8 does. They are derived from your attempt
history and recalculated after every reset or edit, not on every frame.

| Comparison | What it shows |
|---|---|
| Personal Best | Your stored PB split times. |
| Best Segments | Sum of Best at each split: best segments, plus combined times from skipped splits unless Simple Sum of Best is on. |
| Best Split Times | The fastest time you ever reached each split. |
| Average Segments | Weighted average of each segment (recent attempts count more). |
| Median Segments | Weighted median of each segment. |
| Worst Segments | Your slowest recorded segments. |
| Balanced PB | Segment times balanced across your history so that they add up to your PB. |
| Latest Run | Your most recent attempt. |
| None | No comparison (no deltas). |
| Custom | Times you entered, imported, copied or generated. |

Real Time and Game Time are separate. A comparison can have times for one method and not for the other.

## The reset question
When you reset from the menu or a hotkey and the attempt has new best segments or a new PB, LinuXSplit asks first:
- **Update times:** records the attempt and its best segments, as LiveSplit does.
- **Discard attempt:** forgets this attempt (no history, no golds).
- **Keep running:** goes back to the run.

You can turn this off in **Settings → Comparisons & saving** to update times without asking. Resets from an
autosplitter or a remote tool never ask; they update times, as in LiveSplit.

**Save the splits file automatically after each recorded attempt** is off by default. It only writes to a file that
LinuXSplit has saved before. Otherwise use Save Splits As… once.

## Run History
**Splits → Run History…** (or **History…** in Edit Splits) shows what your splits file records.

- **Summary:**
  - The *attempt counter* counts every run you started. *In history* counts the attempts recorded in the file. The two
    can differ, for example after deleting attempts or for runs reset before the first split.
  - Completed and reset attempts, completion rate, PB, Sum of Best, the average and median finished time, and total
    playtime.
- **Attempts:**
  - Every recorded attempt: its number, date, completed or reset, Real Time, Game Time, duration, pauses and the last
    segment reached.
  - Search, filter by status or dates, sort by any column, and select an attempt to see its splits.
  - Missing information (old files without dates, for example) stays empty. Nothing is estimated.
- **Segments:**
  - Every recorded time of a segment, newest first. Skipped splits and *combined* times (a time that covers skipped
    segments) are marked.
  - Statistics: fastest, mean and median single times.

**Deleting.** Deleting attempts or single history entries keeps your best segments, PB and attempt counter. They
are stored separately. The confirmation names golds and a PB that came from the deleted attempts. Generated
comparisons and the Sum of Best are recalculated. Undo restores everything until you apply.

**Applying.** Changes apply when you press **Apply**. A backup of the previous splits is made first. Applying is not
possible during a run.

## Clean Sum of Best
A skipped split stores one *combined* time for the segments it covers. If that time is lower than those best segments
added together, it is usually a mistake (for example, a late split), and it makes your Sum of Best too fast.
**Clean Sum of Best…** (Run History, or Edit Splits → Clear & reset) finds exactly the entries LiveSplit's Clean Sum
of Best asks about. Normal fast segments are never flagged.

- Each entry shows the attempt, the segments it spans, the recorded time and the best segments for the same stretch.
- Everything is **kept** unless you mark it. Press Space or double-click to toggle, or use Remove/Keep selected.
- The Sum of Best before and after is shown for Real Time and Game Time.
- Best segments are never deleted. Undo restores removed entries.

## Goal comparisons
**Edit Splits → Comparisons → Generate goal comparison…** builds a custom comparison that reaches a target time, using
livesplit-core's algorithm: each segment gets a time from its own history, balanced so the segments add up to the
target.

- Enter the target and a name, and choose the timing method. The preview shows every split.
- A target faster than your best recorded segments, or slower than your worst ones, is capped. The dialog says so.
- Segments without any recorded time (and the ones after them) get no goal time.
- Generating into an existing comparison replaces its times for that timing method only. You can undo this.

## Web displays and the LiveSplit Server
Displays and the LiveSplit Server's `getcomparisonsplittime` follow the active comparison. Layout components that name
a comparison (for example Previous Segment or Comparison Time set to "Average Segments") get its times. The LiveSplit
Server's `setcomparison` selects any comparison the timer offers.
