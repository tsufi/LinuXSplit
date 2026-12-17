# LiveSplit functional parity audit

LinuXSplit aims for LiveSplit's functionality and workflow, not its appearance. This audit compares the two by
feature. Use it before adding something new: complete or improve what exists instead of building a second system.

Status: ✅ equivalent · 🟡 partial · ❌ missing · ➖ different by design or out of scope.
Audited against LiveSplit 1.8 (timer context menu, splits editor, layout system, settings), 2026-12-09; splits
editor rows updated after the Edit Splits modernization (2026-12-09). The Modern UI milestone (2026-12-12) changed
appearance only: every row below keeps its status; additions are listed under the menu table.

## Timer context menu

| LiveSplit | LinuXSplit | Status |
|---|---|---|
| Control: Start/Split, Reset, Undo Split, Skip Split, Pause, Undo All Pauses | Top of the menu with the same commands. Unavailable ones are disabled; hotkeys are shown. | ✅ |
| Control → Global Hotkeys (checkable) | Toggle Global Hotkeys hotkey; Settings → Hotkeys | 🟡 no menu entry |
| Compare Against → Real Time / Game Time | Timing → Timing Method (checked) | ✅ |
| Compare Against → comparisons | Timing → Active Comparison: Personal Best, custom and generated comparisons (checked); Previous/Next Comparison; Comparison Settings… | ✅ |
| Edit Splits…, Open Splits (file, recent), Save, Save As | Splits submenu (plus New Splits…) | ✅ |
| Open Splits → From URL / From Speedrun.com | — | ❌ |
| Close Splits | New Splits… replaces the run | 🟡 |
| Edit Layout…, Open Layout (file, recent, default), Save, Save As | Layout submenu, Layouts & Backups… | ✅ |
| Share… (speedrun.com, X, screenshots), Race (racetime.gg) | — | ➖ out of scope for the alpha |
| Settings…, About…, Exit | Settings…, Help → About LinuXSplit, Exit | ✅ |

LinuXSplit additions: autosplitter modes and settings, visual autosplitters, the autosplitter database, web
displays, LiveSplit Server and integration API, run statistics, community content, configuration export and import,
Getting Started and documentation. Settings search and per-section "Reset to defaults…"; red, Cancel-default
confirmations for destructive actions.

## Splits (.lss)

| LiveSplit | LinuXSplit | Status |
|---|---|---|
| Read and write `.lss`: PB, golds, attempt and segment history, icons, metadata, offset, autosplitter settings | Read and written; unknown elements kept | ✅ |
| Splits editor: names, game, category, offset, attempts, add/insert/move/remove segments, subsplits (`-` and `{Section}`) | Edit Splits… (table; moving keeps each segment's data, removing merges its time into the next segment) | ✅ |
| Splits editor: edit split times, segment times and best segments per timing method; per-segment icons; game icon | Edit Splits… ([splits-editor.md](../splits-editor.md)): Real Time / Game Time switch, cumulative and segment columns, copy/paste, undo/redo | ✅ |
| Splits editor: custom comparisons (add, rename, remove, edit times) | Edit Splits… → Comparisons | ✅ |
| Clear History, Clear Times, Reset attempts | Edit Splits… → Clear & reset (PB, golds, segment history, attempt history, attempt count, all timing data; confirmed, undoable, backed up on apply) | ✅ |
| Remove individual attempts, "Clean Sum of Best" | Splits → Run History… (attempts and segment history: search, filter, sort, delete with undo); Clean Sum of Best… (review each entry, before/after Sum of Best) | ✅ |
| Metadata (platform, region, variables, emulator) | Read, kept, shown by the title (ShowVariables etc.) | 🟡 not editable |
| Reset: save attempt, "Update times?" question | Menu and hotkey resets with new best times ask (Update times / Discard attempt / Keep running; can be turned off); autosplitter and remote resets update times, as in LiveSplit; optional autosave | ✅ |

## Comparisons and timing methods

| LiveSplit | LinuXSplit | Status |
|---|---|---|
| Personal Best, Best Segments | Selectable | ✅ |
| Custom comparisons stored in `.lss` | Selectable; create, rename, duplicate, delete, copy times, import from another `.lss` | ✅ |
| Generated: Average Segments, Median Segments, Worst Segments, Best Split Times, Balanced PB, Latest Run, None | Ported from LiveSplit 1.8 (differential test against the upstream source: 0 differences) | ✅ |
| Comparison generators on/off (quick switching) | Settings → Comparisons & saving: which comparisons Previous/Next cycle through | ✅ |
| Goal comparison (LiveSplit One: "Generate Goal Comparison") | Edit Splits… → Comparisons → Generate goal comparison… (livesplit-core's algorithm) | ✅ |
| Simple Sum of Best | Settings → Comparisons & saving | ✅ |
| Real Time / Game Time, load removal, game time from autosplitters | ✅ (ASL, WASM, visual) | ✅ |

## Layouts (.lsl)
Covered in detail by [layout-compatibility.md](../layout-compatibility.md).
- **Equivalent:** most components and settings, including Graph, Detailed Timer, Possible Time Save (and Total),
  Run Prediction (Current Pace / Best Possible Time / Worst Possible Time / Predicted Time), Total Playtime, Current
  Comparison, Blank Space and Counter (its keys are the Counter hotkey actions in Settings → Hotkeys, shared by all
  counters that respond to them) and Hotkey Indicator. LinuXSplit adds a Current Timing Method component and LiveSplit One's PB Chance
  (livesplit-core's skill-curve method, ported with its tests; the third-party PBChance.dll, which simulates runs,
  is kept as a placeholder because its numbers differ).
- **Sound Effects (E.5):** all fourteen events, LiveSplit's choice for splits (ahead/behind gaining/losing, best
  segment, personal best, no Reset sound after a finished run), random choice among an event's files, event and
  general volumes, one sound at a time. **Two rows (E.4)** for every label/value component.
- **Output device (F.4):** chosen per computer (System default or a PipeWire, PulseAudio or ALSA output), with a
  fallback to the default when it is unplugged; aplay plays at full volume (shown in the editor).
- **Not yet:** the Detailed Timer's segment icon.
- **Kept as placeholders:** World Record, Video, racing/online components and third-party DLL components (never loaded).
- **Split columns (Stage E):** LiveSplit's six column types with their own comparison and timing method, in
  LiveSplit's order, plus livesplit-core's free combinations (start with empty / comparison time / comparison segment
  time / possible time save; update with split time, delta, segment time, segment delta, with or without fallback;
  update on starting the segment, contextually or on ending it). Two-row splits, split/delta/segment decimals,
  Drop Decimals and the finished/current/upcoming times and live delta colours are supported, in Splits and Subsplits
  (collapsed sections show whole-section values, as LiveSplit's Subsplits). Custom variable columns show the splits
  file's custom variables and WebAssembly autosplitter variables (stored at each split, live on the current split).
- **Styling (E.3):** text outlines, window opacity, background image opacity, alternating rows, timer delta-colour
  backgrounds, value colours of information components, subsplit row colours. LinuXSplit adds borders, spacing,
  per-component opacity, image fit modes and per-component fonts and colours.
- **Image blur (F.4):** LiveSplit's ImageBlur on the timer window and in browser displays (without LiveSplit's
  display-scale factor).
- **Fonts (G.4):** LiveSplit 1.8 per-component font overrides including the timer font (Timer, Detailed Timer; the
  timer is sized from it), and the Text component's right-text font (Font2): imported, drawn, editable, exported.
- **Background image files (G.4):** a file replaced at the same path is shown again (LiveSplit keeps the image in the
  layout file; LinuXSplit refers to the file, so it watches it).

## Autosplitters

| LiveSplit | LinuXSplit | Status |
|---|---|---|
| ASL scripts | Unmodified, in an isolated host process; common helpers re-implemented (Uhara) | ✅ (helper DLLs ➖) |
| Auto Splitting Runtime (`.wasm`) | WebAssembly mode | ✅ |
| Component (`.dll`) autosplitters | Never loaded (security) | ➖ |
| Splits editor: autosplitter activation and settings | Autosplitter Mode…, Autosplitter Settings… (per script) | ✅ |
| Autosplitter list download | Autosplitter Database… (approval required) | ✅ |

## Hotkeys and settings

| LiveSplit | LinuXSplit | Status |
|---|---|---|
| Hotkeys: split, reset, undo, skip, pause, previous/next comparison, toggle timing method, toggle global hotkeys | In-window and global (portal or X11) | ✅ |
| Hotkey profiles | One profile | ❌ |
| Double-tap prevention, hotkey delay | Repeat guard (150 ms), held keys act once | 🟡 no delay setting |
| Warn on reset if better times, simple sum of best, refresh rate | All three (Settings → Comparisons & saving; refresh rate per layout) | ✅ |
| Always on top, window position | Layout setting plus app setting plus toggle hotkey; position restored safely | ✅ |

## Recommended order for completing parity
1. ~~Splits editor times, icons, comparisons, resets~~ (done 2026-12-09). Remaining: metadata editing.
2. ~~Comparisons, run history, Clean Sum of Best, reset prompt~~ (done 2026-12-09).
3. **Global Hotkeys entry in the timer menu** (checkable, like LiveSplit's Control menu).
4. **Layout editor modernisation** (next milestone).
5. **Open splits from a URL or speedrun.com:** network features, only on request and opt-in.
