# Manual checklist: LiveSplit layout compatibility

Only the new functionality. Build and launch as in [MANUAL_TESTING.md](MANUAL_TESTING.md#0-build-and-launch).
Mark each row PASS, FAIL (with a note) or NOT TESTED. Details: [layout-compatibility.md](layout-compatibility.md).

**Results so far (user, 2026-12-03): 13 of 20 checks (L.1–L.20) passed; the other 7 are pending.** The user did not
say which rows; the Result column is filled in when they are reported individually.

**Supplemental Stage E results (user, 2026-12-11): 20 of 20 passed.** They are listed verbatim in
[Supplemental Stage E checks](#supplemental-stage-e-checks-user-2026-12-11) and reconciled with L.21–L.30 below: a row
is PASS only where the reported checks cover all of its steps; otherwise the reported part is noted and the row stays
open. Earlier rows (L.1–L.20) are not changed by this report.

**Supplemental Stage F results (user, 2026-12-11): 12 of 12 passed.** Listed verbatim in
[Supplemental Stage F checks](#supplemental-stage-f-checks-user-2026-12-11) and reconciled with L.31–L.39 the same way:
L.31, L.32, L.34, L.35, L.36 and L.37 PASS; L.39 partly reported (the hour with OBS works, but no CPU, GPU, memory or
OBS-lag figures were supplied); L.33 and L.38 not covered. L.20 and L.28 get notes and stay partly reported.

Use a **separate test installation**, so your real layouts and settings are not touched:
```
XDG_DATA_HOME=/tmp/lxs-lc-data XDG_CACHE_HOME=/tmp/lxs-lc-cache ./src/LinuxSplit.Desktop/bin/Release/net10.0/linuxsplit --config /tmp/lxs-lc-config
```
Import **copies** of your layouts and splits, for example your RE9 `.lsl` files and `.lss` splits. Importing never
changes the original files, but exports should go to new file names.

| # | Where | Steps | Expected | Result |
|---|---|---|---|---|
| L.1 | Layout → Import | Import your RE9 splits layout (Splits component). Open your RE9 splits. | Report: the scale and fonts are named. No warnings for DropShadows, UseRainbowColor, ShowGradient, CenterTimer, ShowFinishedRunsCount, icons or ShowColumnLabels. | |
| L.2 | Timer window, side by side with LiveSplit if possible | Compare with LiveSplit at the same window size. | Font sizes, row heights, timer size and the smaller decimals look close to LiveSplit. Column labels ("Time", "+/-") are shown. | |
| L.3 | Fonts | Look at the text, times and timer fonts. | Segoe UI / Century Gothic (or Times New Roman / Tahoma) or their fallbacks. No missing glyphs. Times are bold where the layout says so. | |
| L.4 | Shadows and gradient | Start a run. | Text has a subtle shadow. The timer has a light-to-dark gradient. | |
| L.5 | Delta colours | Do a run where you are ahead but lose time, then behind but gain time. | Four distinct colours: ahead gaining, ahead losing, behind gaining, behind losing. | |
| L.6 | Rainbow | With UseRainbowColor on (your rerequiem layout), get a gold. | The gold delta cycles through colours. It stops when no gold is visible. | |
| L.7 | Title | Check the title with ShowFinishedRunsCount on. | Game and category on two lines, "finished/attempts" at the bottom right. Finishing a run increases the first number at once. ShowVariables adds your variables, e.g. "No intro (FP/Both)". | |
| L.8 | Icons | Splits with a game icon and segment icons (add some in LiveSplit if your splits have none). | The game icon at the left of the title. Segment icons are aligned, and rows without one keep the space. | |
| L.9 | Subsplits layout | Import your rerequiem layout (Subsplits). Run through a section. | The active section's heading shows a live section timer (blue gradient) and the section's comparison time. After the section: its delta. Grouping, auto-expansion, clicking sections, scrolling and AutoFill work as before. | |
| L.10 | Window size | Resize the timer window taller and shorter. | More or fewer rows. It cannot get smaller than the fixed components plus three rows. | |
| L.11 | Layout Editor | Change: Times font bold, Ahead losing colour, Section timer off, Timer → Center, a component's Font → Own font. | Each change shows in the timer at once. | |
| L.12 | Layout Editor → Cancel | Close without saving. | Everything is as before. | |
| L.13 | Layout Editor → Save, restart | Save, restart LinuXSplit. | The changes are kept. | |
| L.14 | Layout → Export | Export the imported layout (unchanged) to a new file; open it in LiveSplit (Windows or Wine) if available. | LiveSplit shows it as before. A diff against the original shows no changes except possibly the version attribute. | |
| L.15 | Layout → Export after edits | Export after L.11. | LiveSplit shows the edits. Other settings are unchanged. | |
| L.16 | Always on top | Layout with AlwaysOnTop (your RE9 layouts): Settings → Always on top off. | The timer stays on top (KDE Wayland via XWayland, and X11). The editor's Always on top → Use app setting gives the Settings choice back. | |
| L.17 | Mouse pass-through | Layout with MousePassThroughWhileRunning. Start the timer, click into the game or another window, then click where the timer is. | The click goes to the window below while the timer runs. After pausing or resetting (hotkeys) or focusing the timer (taskbar or Alt+Tab), it is clickable again. If it is not supported, the log says so once. | |
| L.18 | Browser display | Web Displays → a display with "Active layout". Open it in a browser or OBS. | Fonts, shadows, gradient timer, small decimals, icons, section timer and rainbow golds as in the desktop. Transparency and the update rate behave as before. | |
| L.19 | Custom theme | A display with a custom theme. | The theme looks exactly as before (not restyled). | |
| L.20 | Native layouts | Switch to your existing LinuXSplit layouts. | They look as before. | Partly reported (user, 2026-12-10): the RE9 layouts look correct. Other layouts not reported. 2026-12-11: existing RE9 layouts remain correct after Stage F. |
| L.21 | RE9 splits layout, comparisons | With your RE9 splits layout, switch the comparison to Best Segments during a run. | The Time and +/- columns stay on Personal Best (the file sets it per column), as in LiveSplit. The live delta of the current split is drawn in the text colour. | |
| L.22 | Layout Editor → Splits → Columns | Turn on Custom columns, add a column, pick "SegmentDelta", move it, remove it, then Undo. Export the layout and open it in LiveSplit (if available). | The preview follows each change; LiveSplit shows the same columns. | Partly reported (user, 2026-12-10): adding, removing and reordering columns work; 2026-12-11: undo and redo, live preview pass (in general, not for this column). Not yet reported: the SegmentDelta preset, export to LiveSplit. |
| L.23 | Two rows, decimals | Turn on Two rows; set Delta decimals 2 and Delta drop decimals. | Names on their own row, times below; deltas of a minute or more show no decimals. | |
| L.24 | Layout Editor → Subsplits → Columns | With a splits file that has subsplits ("-" names and {Section} names), turn on Custom columns in Subsplits, add a "SegmentTime" column, start a run and finish a section. | Subsplit rows show the columns; the finished, collapsed section shows its whole-section segment time and its last split's delta; headings still show the section timer and delta. | PASS (user, 2026-12-11: custom columns in Subsplits; expanded and collapsed subsplits) |
| L.25 | Custom variable column | Use a WebAssembly autosplitter that sets timer variables (or add a custom variable in Edit Splits → Metadata). Add a "CustomVariable" column with that name; split a few times. | The current split shows the live value; finished splits keep the value from their split; undo and reset clear them. | PASS (user, 2026-12-11: custom variable columns) |
| L.26 | Styling | Layout settings: set a Text outline color, Opacity 0.8, a Border and Component spacing. In Splits choose an Alternating background; in Timer choose "Vertical delta". Open a browser display of the layout. | Desktop and browser show outlines, transparency, the border, gaps, alternating rows and a timer background that follows the delta colour. Undo reverts each change; Cancel restores the saved layout. Export to LiveSplit: outline, opacity, alternating and delta backgrounds appear there. | Partly reported (user, 2026-12-11): text outlines and shadows, fonts and colours, background gradients, borders/padding/spacing, undo and redo, Cancel pass. Not yet reported: the browser display, alternating rows and the "Vertical delta" timer background specifically, export to LiveSplit. |
| L.28 | Two-row information components | Add Sum of Best and Current Comparison; tick Two rows in each; set Value align to Center for one. Open a LiveSplit layout whose Previous Segment uses "Display 2 Rows". | The label is on the first row and the value below it (right, or centred); the imported Previous Segment shows two rows as in LiveSplit; browser displays match. Undo unticks Two rows. | Partly reported (user, 2026-12-11): two-row information components, undo and redo pass. Not yet reported: an imported LiveSplit layout with "Display 2 Rows", browser displays. 2026-12-11: two-row component sizing passes. |
| L.29 | Sound Effects | Add Sound Effects; give Start timer, Split and Personal best a short sound (Add file…); press Test, then Apply. Start the timer, split ahead and behind, undo, reset. Open two browser displays meanwhile. Import a LiveSplit layout with Sound Effects. | Test plays the sound; each timer event plays its sound once (not once per display); a new sound cuts the previous one; hotkeys stay responsive; unsaved changes in the editor do not play on timer events. Imported Windows paths are listed as missing. | Partly reported (user, 2026-12-11): Test and Stop, actual split sounds, gold segment sound, Personal Best sound, no duplicate sounds with web displays pass. Not yet reported: undo and reset sounds, a new sound cutting the previous one, hotkey responsiveness during playback, unsaved changes staying silent, an imported LiveSplit layout with sounds. |
| L.30 | Display scaling | With display scaling at 150 % and 200 % (or `AVALONIA_GLOBAL_SCALE_FACTOR=1.5` / `2`), open the Layout Editor; open each section of a Splits component, of Layout settings and of Sound Effects. | Sections, number fields (three digits visible), colour fields and the Sounds list fit and stay readable; the preview matches the timer window. | PASS (user, 2026-12-11: editor works at different display scales; live preview) |
| L.31 | Isolated preview | Open the Layout Editor while a browser display (or OBS) shows "Active layout". Read the one-time notice and press Got it. Change the timer colour and hide a component; do not Apply. | The editor preview shows the change; the timer window, the browser display and OBS do not. The notice does not come back when the editor is opened again. Apply: all of them show the change. | PASS (user, 2026-12-11: isolated Layout Editor preview; browser displays unaffected by unsaved edits; Cancel and Apply) |
| L.32 | Show on timer window | Tick "Show on timer window" in the preview toolbar; change a colour. Then press Cancel. Open the editor again. | The timer window shows the change with an orange "Layout preview" banner; the browser display does not. Cancel removes the banner and the change. The option is still ticked when the editor opens again. | PASS (user, 2026-12-11: optional live timer preview; Cancel and Apply) |
| L.33 | Editing during a run | Start the timer (or let the autosplitter start it); open the editor; pick simulated states (Running, Finished…) and edit. | The real run continues: splits, time and autosplitter are not affected; no sounds play from the editor's simulations. | |
| L.34 | Small screen | On a 1366×768 screen (or `AVALONIA_GLOBAL_SCALE_FACTOR=2` on 1920×1080), open the editor. Press Tab repeatedly. | The window fits the screen; panes scroll instead of being cut off; Apply and Cancel stay visible; the focused control always shows an outline. | PASS (user, 2026-12-11: Layout Editor at smaller window sizes) |
| L.35 | Background image blur | Open a LiveSplit layout with a blurred background image (or Layout settings → Background & images: an image and Image blur 0.5). Look at the timer window and at a browser display/OBS with "Active layout". Start the timer. | The image is blurred the same way in both, without dark edges; the timer runs as smoothly as without blur. Export: LiveSplit shows the same blur. | PASS (user, 2026-12-11: background image blur) |
| L.36 | Sound output device | Layout Editor → Sound Effects: pick another output (for example a stream mix or headphones) in Output device; press Test. Restart LinuXSplit. Then unplug that device (or pick a USB device and unplug it) and press Test. | Test plays on the chosen output; the choice is still selected after the restart; with the device unplugged the list says "(not connected)" and the sound plays on the system default. Your audio settings are unchanged. | PASS (user, 2026-12-11: audio output device selection) |
| L.37 | Sound volume | Set one event's volume to 20 and press Test; then 100. | The quieter setting is clearly quieter (pw-play/paplay). With only aplay installed, the editor says the volume is not supported. | PASS (user, 2026-12-11: audio volume adjustment) |
| L.38 | Older and newer LiveSplit layouts | Open a layout saved by an old LiveSplit version (for example from an old speedrun.com resource) and one saved by LiveSplit 1.8 with a component font changed (Layout Settings → a component → Font). Export both and open them in LiveSplit. | Fonts, background and gradient look as in LiveSplit; the 1.8 component font is used (also a component's own timer font); the import report names anything not supported. LiveSplit opens the exported files with the same look. | |
| L.39 | Long session with a large splits file | Use your real splits (with a long history) and your usual layout, with OBS showing a browser display. Keep LinuXSplit open through a session of an hour or more: attempts, resets, a few Layout Editor visits. Watch LinuXSplit in a system monitor at the start and at the end. | Splits and the display stay smooth; after the first few minutes memory stays about the same (no steady climb); CPU while the timer runs is similar at the end and at the start; OBS keeps updating. | Partly reported (user, 2026-12-11): a normal speedrun with OBS for at least one hour works. Not supplied: measured memory and CPU at the start and end (and GPU or OBS rendering lag), so "no steady climb" and "CPU similar" stay open. |
| L.27 | Background images, sections | Layout settings → Background & images: pick an image and try Fill, Fit, Tile and an alignment. Open and close sections; use a section's Reset to defaults, then Undo. | The image follows the fit mode on desktop and browser; sections you opened stay open when switching components; Reset to defaults resets only that section and Undo restores it. | Partly reported (user, 2026-12-11): background images and opacity, Reset section to defaults, undo and redo pass. Not yet reported: each fit mode and alignment in the browser, sections staying open when switching components. |
| L.40 | Replaced background image (Stage G.4) | Use a layout with a background image (also try blur). With LinuXSplit and a browser display open, save a changed picture over the same file from an image editor. | The timer window and the browser display show the new picture within about a second, blurred again if blur is on. No restart or layout switch needed. | |
| L.41 | Own timer font and right text font (Stage G.4) | In LiveSplit 1.8, give the Timer its own timer font (Layout Settings → Timer → Font) and a Text component a different right-text font; open the layout in LinuXSplit, then export it and open it in LiveSplit again. | LinuXSplit draws the timer and the right text in those fonts at LiveSplit's size; the import report has no font warning; LiveSplit shows the exported layout the same. | |
| L.42 | Context menu while the timer starts (Stage G.5; fixed in the Modern UI milestone, UI-B) | At 125 % or 175 % display scaling, open the timer's context menu → Timing → Active Comparison, keep the mouse over the nested submenu and start the timer with its hotkey (also split and switch the comparison). | The submenu and Timing stay open. Automated: the virtual-KWin menu walk passes at 1366×768 125 %/175 % and 1920×1080 175 % (it failed there before the fix). Manual result on a real desktop: pending. | |

## Supplemental Stage F checks (user, 2026-12-11)
Reported by the user after Stage F; all 12 passed. Not numbered rows; reconciled in the Result column above.

| Check | Result | Reconciled with |
|---|---|---|
| Subsplits header comparison and timing method | PASS | Stage F.1 feature; no numbered row (L.9 is the older general Subsplits row and stays open) |
| Two-row component sizing | PASS | L.28 (note; the row's import and alignment steps are not covered) |
| Isolated Layout Editor preview | PASS | L.31 |
| Optional live timer preview | PASS | L.32 |
| Cancel and Apply behavior | PASS | L.31, L.32 |
| Background image blur | PASS | L.35 |
| Audio output device selection | PASS | L.36 |
| Audio volume adjustment | PASS | L.37 |
| Layout Editor at smaller window sizes | PASS | L.34 |
| Existing RE9 layouts remain correct | PASS | L.20 (note; other layouts not reported) |
| Browser displays unaffected by unsaved edits | PASS | L.31 |
| Normal speedrun with OBS for at least one hour | PASS (functional) | L.39 partly: no measured CPU, GPU, memory or rendering-lag figures |

## Supplemental Stage E checks (user, 2026-12-11)
Reported by the user after Stage E; all 20 passed. They are not numbered rows of this checklist; the reconciliation
with L.21–L.30 is in the Result column above.

| Area | Check | Result |
|---|---|---|
| Layout components | Custom columns in Subsplits | PASS |
| Layout components | Expanded and collapsed subsplits | PASS |
| Layout components | Two-row information components | PASS |
| Layout components | Custom variable columns | PASS |
| Appearance | Text outlines and shadows | PASS |
| Appearance | Fonts and colors | PASS |
| Appearance | Background gradients | PASS |
| Appearance | Background images and opacity | PASS |
| Appearance | Borders, padding and spacing | PASS |
| Appearance | Reset section to defaults | PASS |
| Editor behavior | Live preview | PASS |
| Editor behavior | Undo and redo | PASS |
| Editor behavior | Cancel restores original layout | PASS |
| Editor behavior | Save and reload | PASS |
| Editor behavior | Editor works at different display scales | PASS |
| Sound effects | Test and Stop buttons | PASS |
| Sound effects | Actual split sounds | PASS |
| Sound effects | Gold segment sound | PASS |
| Sound effects | Personal Best sound | PASS |
| Sound effects | No duplicate sounds with web displays | PASS |

Reconciled: L.24, L.25 and L.30 PASS; L.22, L.26, L.27, L.28 and L.29 partly reported; L.21 and L.23 not covered
(the Splits component's own Two rows and delta decimals are not the information components' two rows).

## Timer precision and format
Results (user, 2026-12-03): 9 of 9 passed.

| # | Where | Steps | Expected | Result |
|---|---|---|---|---|
| T.1 | Layout Editor → Timer | Set Decimals to 0, 1, 2 and 3. | The timer changes at once: 15, 15.2, 15.23, 15.234. | PASS (user, 2026-12-03) |
| T.2 | Format | Automatic, Minutes, Hours, with a run past 1 minute and (optionally) 1 hour. | Automatic: 15.23 → 1:25.43 → 1:25:43.82. Minutes: 0:15.23. Hours: 0:00:15.23. | PASS (user, 2026-12-03) |
| T.3 | Small decimals and Decimals scale | Turn on, change the scale. | The decimals get smaller or larger; the digits stay. Off = same size as before. | PASS (user, 2026-12-03) |
| T.4 | Override decimals color | Turn on and pick a colour; also with Show gradient. | The decimals use their own colour (with its gradient); off = the timer colour. | PASS (user, 2026-12-03) |
| T.5 | Cancel, Save, restart | Cancel after changes, then change again and Save, restart. | Cancel restores; saved settings are kept. Configuration export/import (Layouts & Backups) keeps them too. | PASS (user, 2026-12-03) |
| T.6 | Start offset | Splits editor: an offset of −5 s. | Before the start the timer shows −5.00 (−0:05.00 with Minutes), counts up through 0 to positive times. | PASS (user, 2026-12-03) |
| T.7 | Paused and finished | Pause; finish a run. | Paused and final times use the chosen format and decimals. | PASS (user, 2026-12-03) |
| T.8 | Web display | Active layout in a browser or OBS; then set the display to Seconds only. | Same format as the desktop; Seconds only hides the decimals there, and the desktop layout keeps them. | PASS (user, 2026-12-03) |
| T.9 | LiveSplit | Export, open in LiveSplit if available; import a LiveSplit layout with a 0:00:01.23-style timer format. | LiveSplit shows the same digits and accuracy; import shows the same format. | PASS (user, 2026-12-03) |

Automated coverage (no need to repeat):
- Fixture import: scale, fonts and units, colours, title, icons, labels and column order, section timer.
- Unchanged export reproduces the files, including unknown settings. Edited export changes only the edited values.
- Native round trip; all four delta colours and golds; the rainbow cycle; timer gradient, centre and decimals.
- Finished runs counts; row heights and AutoFill; JSON persistence and validation.
- Web snapshot fields and real-browser rendering.
- Desktop: rendering, AlwaysOnTop, the pass-through rule, minimum height, and Layout Editor preview, cancel, save,
  reload and export.

- Timer format: every decimals/format combination over boundary and dense values (truncation, minute and hour
  transitions, negatives), browser and desktop formatters identical, offsets/zero/paused/finished, precision
  unchanged, JSON/migration/configuration backup/community package, LiveSplit TimerFormat/DigitsFormat/Accuracy/
  DecimalsSize import and export, Seconds only in a real browser, Layout Editor preview and cancel.

Run with Probe `layout-compat-self-test` and desktop `--self-test`.

The real-world OBS checks stay open: transparency over gameplay, update rates in OBS, and long-running CPU/GPU use
(ROADMAP.md, extended real-world testing).
