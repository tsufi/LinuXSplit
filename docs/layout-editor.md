# Layout Editor

![Layout Editor sections](screenshots/layout-editor/sections.png)

Timer menu → Layout → **Layout Editor…** edits a copy of the current layout, and the editor's preview shows every
change.

- **Undo / Redo** (Ctrl+Z, Ctrl+Y or Ctrl+Shift+Z) cover every setting, including adding, removing, reordering and
  resetting.
- **Apply** (Ctrl+S) saves and keeps the editor open. **Save & close** saves and closes. Each save backs up the
  previous version (Layouts & Backups).
- **Cancel** discards everything since the last save and restores the saved layout.
- **Save as…** writes a new layout file.

## Preview modes
- **Isolated preview (default).** Unsaved changes appear only in the editor's preview. The timer window, browser
  displays (and OBS), sounds, counters and Layout → Save/Export keep using the applied layout until you press
  **Apply** or **Save & close**. Safe to use while streaming.
- **Show on timer window** (preview toolbar; remembered). The timer window also shows unsaved changes, with an orange
  "Layout preview" banner at its top. Browser displays, OBS and sounds still keep the applied layout. Cancel, closing
  the editor or unticking the option returns the timer window to the applied layout.
- Earlier versions always showed unsaved changes on the timer window. The editor explains the change once; tick
  "Show on timer window" to keep the old behaviour.
- **Simulated states** (the State list) run on a private copy of your splits: they never start, split or reset the
  real timer, change splits or history, reach autosplitters or integration APIs, or play sounds. Editing during a
  running timer is safe: the run continues untouched.

## Small screens and display scaling
The editor fits the screen it opens on (its size and minimum size never exceed the working area). On small or
high-scale screens the panes keep usable sizes and the workspace scrolls (sideways and down) instead of cutting a pane
off; the header (Undo, Redo) and the footer (Cancel, Apply, Save & close) stay in view. Setting names wrap; when a
setting's name and field do not fit side by side, the field moves below its name. Everything is reachable with Tab
and shows a focus outline. Tested at 100 %, 125 %, 150 %, 175 % and 200 % on 1920×1080, at 100–200 % on 1366×768 and
at 100 % on 2560×1440 (automated, in virtual KWin sessions).

## Components
Use the list on the left to manage components:
- Add, Duplicate or Remove (Delete) a component.
- Reorder with drag and drop, Up and Down, or Alt+Up and Alt+Down.
- **Layout settings** edits the whole layout.
- **Reset layout…** replaces everything with LiveSplit's default layout. Undo brings the old one back.

## Setting sections
Each component's settings, and the layout's, are grouped into collapsible sections. Sections you open stay open while
LinuXSplit runs. Each section has **Reset to defaults**, which only resets that section and can be undone.

| Section | Contents |
|---|---|
| General | What the component shows: comparison, timing method, labels, counts, options. Label/value components: Two rows, Label align, Value align |
| Columns | Splits and Subsplits: custom columns, column labels, two rows, decimals ([layout-compatibility.md](layout-compatibility.md)) |
| Headings | Subsplits only: section headings (show, name, times), the headings' own comparison and timing method, heading colours and decimals, and the section timer |
| Typography | Text, times and timer fonts. A component's own font, times font, timer font (Timer, Detailed Timer) or right-text font (Text) overrides the layout's |
| Colors | Text, value, times, delta, shadow and outline colours. Empty means "use the layout's"; transparent turns it off |
| Background & images | Plain, gradient, alternating and timer delta-colour backgrounds; an image with fit (Fill, Fit, Stretch, Center, Tile), alignment and opacity |
| Borders | Border colour and thickness, for a component or the whole layout |
| Sounds | Sound Effects only: general volume; per event the sound files (Add file…, Remove; missing files in red), volume and Test; Stop sound |
| Spacing & size | Row height, minimum height, vertical alignment, horizontal width, opacity; for the layout also padding, component spacing, content inset and cell spacing |

Settings that LiveSplit also has are written back when you export to LiveSplit. LinuXSplit-only settings (borders,
spacing, per-component opacity, image fit) stay in the LinuXSplit layout. They are listed in
[layout-compatibility.md](layout-compatibility.md).

## Two rows, columns and styling
Screenshots: [split columns](screenshots/layout-editor/columns.png),
[Subsplits columns](screenshots/layout-editor/subsplits-columns.png), [two-row components](screenshots/layout-editor/two-rows.png),
[typography](screenshots/layout-editor/typography.png), [background image and gradients](screenshots/layout-editor/styling.png),
[spacing](screenshots/layout-editor/spacing.png). Text outlines are the most expensive styling setting
(about 12 % of one CPU core at 30 frames/s on the test machine); see [performance](development/performance.md).

## Sound Effects
![Sound Effects](screenshots/layout-editor/sounds.png)

Sounds play only on real timer events (start, split, skip, undo, pause, resume, reset, finish), from the applied
layout: unsaved editor changes, the editor's simulated states, browser displays and history views never play
anything. **Test** plays a sound on purpose; closing the editor stops it. One sound plays at a time; a new one stops
the previous one, as in LiveSplit. LinuXSplit uses the first installed of `pw-play` (PipeWire), `paplay`
(PulseAudio) and `aplay` (ALSA). Community package exports leave sound file paths out.

**Output device.** *System default* follows your desktop's audio settings. The list shows the outputs the player can
use (PipeWire and PulseAudio outputs from `pactl`, ALSA devices from `aplay -L`), for example a separate stream mix;
**Refresh** lists them again after you plug something in. The choice is saved for this computer, not in the layout
(LiveSplit's Windows device number is kept in the layout for export, but has no meaning on Linux). When the chosen
device is not connected, sounds play on the system default and the list shows it as "(not connected)". LinuXSplit
only reads the list of outputs; it never changes your audio setup.

**Volume.** Each event's volume is multiplied by the general volume. pw-play and paplay apply it; **aplay cannot
change the volume**, so with aplay sounds play at full volume (the editor says so) and the settings are only kept
for LiveSplit and other players.

## Images
**Blur** (Layout settings → Background & images; LiveSplit's ImageBlur, 0–1): a Gaussian blur of the background
image, ImageBlur × 10 pixels of the image itself, with edges that do not fade. It is made once when the image or
the value changes (about 10–65 ms for a 1920×1080 image on the test machine) and reused for every frame, so it costs
nothing while the timer runs. Browser displays get the same blurred image from LinuXSplit. LiveSplit also scales
the blur with the Windows display scale; LinuXSplit does not.

Each image file is decoded once and cached (files up to 32 MB; a missing or unreadable file draws the background
colour only). Images inside imported LiveSplit layouts are extracted to files. Community package exports leave image
paths out. Large images take memory in the desktop app and in every browser display that shows the layout.
