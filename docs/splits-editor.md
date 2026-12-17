# Editing splits

Timer menu → Splits → **Edit Splits…**. The editor works on a copy of your splits. Nothing changes in the timer
until you choose **Apply** or **Save**.

## The window
- **Top:** game icon, game, category, start offset (negative for a countdown), attempt count, and the
  **Real Time / Game Time** switch.
- **Table:** one row per segment.
- **Footer:** Sum of Best, Personal Best and possible time save. They update as you edit.

| Column | Meaning |
|---|---|
| ⋮⋮ | Drag handle: drag rows to move them. |
| Icon | Segment icon. Click it to choose or remove an image. |
| Group | Consecutive segments with the same group form a subsplit section. LinuXSplit writes LiveSplit's `-Name` / `{Group}Name` notation for you. |
| Segment name | The segment's name. |
| PB split *(cumulative)* | Personal Best split time: the running total at the end of the segment. |
| PB segment *(segment only)* | How long this segment took in the PB. Editing it moves the later PB splits by the same amount, so their own segment times stay the same. |
| Best segment *(gold)* | The fastest time ever for this segment alone. Sum of Best adds these up. |
| Custom comparisons | One column per comparison: split times (running totals). |

Segment-only columns have a darker background, and gold times are shown in gold. A missing time is shown as **—**.
A missing time is different from zero: clearing a cell removes the time, while typing `0` stores zero. If a PB split
is earlier than the split before it, the times are shown in orange.

## Times
- Type `1:23.456`, `1:02:03.5`, or plain seconds such as `83.456`. A comma works as the decimal separator.
- Up to 7 decimal places (100 ns) are accepted, which is LiveSplit's precision.
- The table shows milliseconds. When you edit a cell you see every stored digit. A cell you open and confirm without
  changing it keeps its exact value.
- Real Time and Game Time are stored separately. The switch chooses which one the table shows and edits.
  Edits never change the other method.
- A PB split that would come before the previous split is refused.
- When a PB segment becomes faster than its best segment, the best segment is lowered to match, as in LiveSplit.

## Keyboard and mouse
| Key | Action |
|---|---|
| Arrows, Home/End, Ctrl+Home/End, Page Up/Down | Move. Hold Shift to select. |
| Ctrl+click, Shift+click | Add a row to the selection, or extend it. |
| Click a column heading | Select the whole column. |
| Tab / Shift+Tab | Next / previous cell. |
| Enter, F2, double-click, or start typing | Edit the cell. Enter saves and moves down. Tab saves and moves right. Escape cancels. |
| Delete / Backspace | Clear the selected cells. |
| Ctrl+C, Ctrl+X, Ctrl+V | Copy, cut, paste. Values are tab-separated, so they work with spreadsheets. One copied value fills the whole selection. A paste is checked first: if any value is invalid, nothing changes. |
| Ctrl+Z, Ctrl+Y (Ctrl+Shift+Z) | Undo, redo (up to 200 steps, until the editor closes). |
| Alt+Up / Alt+Down, or drag ⋮⋮ | Move the selected segments. |
| Insert / Shift+Insert | Insert a segment below / above. |
| Ctrl+Delete | Remove the selected segments. |
| Ctrl+S | Save. |
| Escape | Close (asks if there are changes). |

Right-click the table for the same commands.

## Segments
- **Moving** a segment takes all its data with it: its own PB and comparison segment times, best segment, history
  and icon. The split times are recalculated, so the final time stays the same.
- **Removing** a segment keeps its time. Its time and history merge into the next segment, which then covers both
  parts. That segment's best segment is recalculated from the merged times. Removing the last segment drops its times.
  At least one segment always remains.
- **Inserting** adds an empty segment with no times. It joins the subsplit section it is inserted into.

## Comparisons
Use **Comparisons ▾**:
- **New empty comparison…**, **New comparison from Personal Best…**, or **New comparison from** any other
  comparison (for example, freeze today's Average Segments as a custom comparison).
- **Import from splits file…:** copies the Personal Best of another `.lss` as a comparison. Segments are matched by
  name (the last segment always matches the last). You see how many matched and which did not before anything changes.
- **Generate goal comparison…:** see [comparisons-and-history.md](comparisons-and-history.md#goal-comparisons).
- For each comparison: **Rename…**, **Duplicate…**, **Copy times from** another comparison (the current timing method
  or both), and **Delete…**.

The names of LiveSplit's built-in comparisons (Personal Best, Best Segments, Average Segments, and so on) and names
starting with `[Race]` are reserved. Custom comparisons are saved in the `.lss` file, and LiveSplit reads them. Choose
them in the timer with **Timing → Active Comparison**.

## Clearing and resetting
Use **Clear & reset ▾**. Every reset asks for confirmation first, and you can undo it until the editor closes.
- **Clear selected cells:** the selected times become missing.
- **Reset Personal Best:** removes all PB split times (Real Time and Game Time). Best segments and history stay.
- **Reset best segments:** removes all golds. The Sum of Best then comes from the PB and the history only.
- **Clean Sum of Best…:** see [comparisons-and-history.md](comparisons-and-history.md#clean-sum-of-best).
- **Clear segment history:** removes the recorded segment times of past attempts.
- **Clear attempt history:** removes the list of past attempts and their segment times. The PB, golds and attempt
  count stay.
- **Reset attempt count:** sets the count to 0.
- **Reset all timing data:** removes every time and the attempt count. It keeps the segments, names, groups, icons,
  comparison names, offset, metadata and autosplitter settings.

## Icons
Choose PNG, JPEG, GIF or BMP images. Images larger than 256 pixels are scaled down to 128 pixels. Icons are stored
in LiveSplit's own `.lss` format. To set the same icon on several segments, select them first.

## Apply, Save, Cancel
- **Apply:** the timer uses the edited splits now. The splits file is not written.
- **Save** (Ctrl+S): applies, writes the splits file, and closes the editor. For new splits it asks for a file name.
  A file LinuXSplit did not create is overwritten only after you confirm.
- **Cancel / Escape / closing the window:** discards the changes. If there are any, it asks first.

## Safety
- While a run is in progress, the editor shows a notice and Apply and Save are unavailable. Reset the run first.
  You can still look at the splits and prepare changes.
- Before applying changes to times or history, the previous splits are saved to the `backups/splits` folder in the
  configuration folder (the newest 20 per file).
- Saving over a splits file also backs up the old file first.
- If the timer's splits change while the editor is open (for example, a run started and reset with global hotkeys),
  Apply warns before replacing them.
- Subsplit names, metadata, autosplitter settings and unknown `.lss` data are kept unchanged.

## History
**History…** opens the Run History window on the same edits: deleting attempts or history entries there is part of
the editor's undo, Apply and Cancel. See [comparisons-and-history.md](comparisons-and-history.md).

## Not available yet
- Editing metadata (platform, region, variables).

See [known-limitations.md](known-limitations.md).
