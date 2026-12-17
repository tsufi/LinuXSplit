# Visual autosplitters

Visual autosplitters split from the picture alone (no game memory access), so they work for games without an
autosplitter, emulators, consoles through capture cards and games running on another computer. Everything runs
locally; images and recognised text never leave the computer.

## Where they are stored

Each visual autosplitter is one directory named by a stable ID, under the user data directory:

| Platform | Location |
|---|---|
| Linux | `$XDG_DATA_HOME/linuxsplit/visual-autosplitters/` (default `~/.local/share/linuxsplit/visual-autosplitters/`) |
| other | the local application data folder, `LinuXSplit/visual-autosplitters/` |

Never inside the installation directory. LinuXSplit creates and organises every file itself; "Open autosplitter
folder" exists for advanced users only.

```
va-1a2b3c4d5e6f/
  manifest.json      identity, metadata, list of reference images
  rules.json         recognition rules
  settings.json      portable defaults (detection rate, analysis size, author options)
  references/        PNG reference images, named by image ID (img-….png)
  local/local.json   this computer only: calibration, capture source, capture consent, rule overrides
```

`local/` is never exported or shared. Other hidden directories next to the profiles: `.backups/` (ZIP backups,
20 per profile), `.trash/` (images removed by edits, kept 7 days for undo) and `.staging/` (in-progress
operations; cleaned up automatically).

## Format (version 1)

All files are UTF-8 JSON with camelCase names; enums are camelCase strings.

`manifest.json`:

| Field | Meaning |
|---|---|
| `format` | always `linuxsplit-visual-autosplitter` |
| `formatVersion` | `1`; newer versions are refused with a clear message |
| `id` | stable ID: lowercase letters, digits and `-`, 3–64 characters |
| `name`, `game`, `category`, `platform` | display name (may repeat), game, category, game platform |
| `setup`, `setupNotes` | `pc`, `emulator`, `console` or `other`, plus free notes (emulator, filters, capture card) |
| `description`, `author`, `version`, `license`, `attribution` | sharing metadata; `attribution` keeps the original author on copies |
| `compatiblePlatforms` | operating systems it was tested on (informational) |
| `capture` | `preferredSource`, `baseWidth`, `baseHeight`, `aspectRatio` of the reference images |
| `assets[]` | `id`, `name`, `file` (inside `references/`), `width`, `height`, `sha256`, `added`, `source`, `tags` |
| `packageId`, `packageVersion` | set when installed from a `.lxsva` package |

Rules refer to images by `id`, never by file name, so renaming an image never breaks a rule. Image files are never
changed in place: replacing an image writes a new file, which makes undo and crash recovery reliable.

`rules.json` holds `rules[]`, evaluated in order (see the builder documentation for every field): `id`, `name`,
`enabled`, `group`, `condition` (a tree of checks and AND/OR/NOT/sequence nodes with normalized regions),
`edge` (`becomes`, `ends`, `while`), `consecutiveFrames`, `delayMs`, `cooldownMs`, `repeatable`, `action`,
`phases`, `segments`, `after`.

## Visual Autosplitters window (Profile Manager)

Right-click the timer → **Autosplitters → Visual Autosplitters…**

- **Autosplitters** (left): search, filter by setup (PC, emulator, console), New, Duplicate, Delete (backed up
  first), Backups… (restore, or restore as a copy).
- **Details** (centre): name, game, category, platform, setup, description, author, version and licence; **Use for
  this game** selects Visual mode with this autosplitter for the current game; **Back up now**; **Open builder**.
- **Reference images** (right): thumbnails with usage ("2 rules", "unused"), search, import (several files at
  once, or drag and drop; PNG files are kept byte-for-byte, JPEG/BMP/WebP are converted to PNG losslessly; your
  originals are only read), rename, replace (you choose whether rules use the new image), duplicate, crop (saved as
  a new image), full-size preview with zoom, delete, remove unused, undo/redo (Ctrl+Z / Ctrl+Y).
- Deleting an image that a rule uses asks first and then removes it from those rules too; undo restores both.
- Missing or damaged image files and rules that refer to unknown images are listed under the details.

Selecting or editing a visual autosplitter never starts screen capture.

## Selection

When Visual mode is active, LinuXSplit uses the autosplitter chosen for the game or category ("Use for this game"),
otherwise one whose game and category match the splits, then one for the game without a category. With several
candidates, the most recently edited wins.

## Safety

- Writes go to a temporary file that is renamed into place; profile replacement (restore) moves the old version
  aside first, and an interrupted operation is repaired on the next start.
- IDs and file names are validated; paths with `..`, absolute paths, backslashes and symbolic links are refused.
- Reference images are limited to 4096×4096 pixels and 20 MiB and are fully decoded before they are accepted.

## Visual Autosplitter Builder

Open it from **Visual Autosplitters… → Open builder**. The builder is always a **dry run**: rules act on a
simulated timer shown in the diagnostics panel; the real timer is never touched. While the builder is open, Visual
mode's live capture is paused so only one capture runs.

| Panel | What it does |
|---|---|
| Rules (left) | Add, duplicate, delete, reorder (checked top to bottom; at most one action per frame), undo/redo. A dot shows whether each rule matches the current frame; groups appear as headings. |
| Capture preview (centre) | Choose capture source, Start/Stop, Pause recognition, zoom (slider or Ctrl+wheel), pan (Shift+drag or middle button). Drag to select a region, then **Use selection as region** or **Save selection as reference image** (saved straight into the profile's managed storage). Rule regions are drawn on the picture: red = selected rule, green = matching now, grey = waiting, dashed = disabled. |
| Rule properties (right) | Name, group, enabled, timer action, the condition tree (checks combined with AND/OR/NOT/sequence) with each check's settings, trigger (appears/disappears/while visible), consecutive frames, delay, cooldown, re-arming, timer phases, splits, required earlier rules. |
| Diagnostics (bottom) | Per-rule match, confidence and state for the current frame; frame time, analysed and dropped frames; last trigger and its outcome; blocked triggers and why; simulated timer; timestamped log (copyable); rule errors and warnings. |

### Capture sources

Nothing is captured until you choose a source **and** confirm the consent question; refusing stores nothing.

| Source | How | Needs |
|---|---|---|
| Game window / whole screen (Wayland) | XDG Desktop Portal; your desktop asks which window or screen to share; LinuXSplit reads the granted PipeWire stream | `gst-launch-1.0` with the PipeWire plugin (`gst-plugin-pipewire`), `xdg-desktop-portal` |
| Whole screen (X11) | FFmpeg `x11grab` | `ffmpeg` |
| Capture card or camera | V4L2 device `/dev/videoN` via FFmpeg | `ffmpeg`; the device must not be in use by OBS at the same time |
| Recorded video | FFmpeg plays the file in real time | `ffmpeg` |
| Folder of PNG screenshots | played in a loop at the chosen rate | nothing |

The capture size and rate are chosen in the source dialog (lower uses less CPU). Recognition analyses at most the
profile's detection rate (default 30 fps) on a downscaled copy (default 960 px wide); only the newest frame is
analysed and older frames are dropped, never queued. A refused, interrupted, ended or stale source (no new frame
for 2 s) can never trigger an action: partial confirmations and delayed actions are cancelled.

### Checks

| Check | Matches when |
|---|---|
| Image | the region looks like one of the reference images. **Pixels** (default): similarity 0–1 compared at 96, 48 and 24 px, so resolution, capture noise and compression matter less; small brightness differences are compensated. **Colour histogram**: compares the colour distribution, so small shifts and scaling filters matter less, but layout does not count. An optional mask image ignores its black parts; transparent pixels in the reference are ignored too. |
| Black screen | enough of the region is darker than the level |
| Brightness | the region's mean brightness is above/below a level |
| Colour / colour range | enough pixels are close to a colour, or inside a hue/saturation/brightness range |
| Text (OCR) | a locally installed Tesseract reads text that contains, equals or matches a pattern. Optional: it needs `tesseract` and `tesseract-data-eng`. The region is enlarged and converted to dark-on-light black and white first, which also handles light game text on dark backgrounds. At most 4 reads per second per region; nothing leaves the computer. |
| Scene change | the region changed by at least the level since the previous frame |
| Fade | brightness falls (fade out) or rises (fade in) by the amount over N frames |
| ALL / ANY / NOT / Sequence | combine checks; a sequence needs its steps in order, each within a time window |

### Triggers and actions

- **When it appears** fires once and re-arms only after the condition was false again, so a picture that stays on
  screen never splits twice. **When it disappears** fires after the condition was seen and then gone. **While
  visible** repeats after the cooldown (a cooldown of at least 100 ms is required).
- Consecutive frames, delay, cooldown, one-time (until reset) or repeatable, timer phases, splits, required earlier
  rules. The same action from any rule within 300 ms is treated as a duplicate.
- Actions: Start, Split, Finish (only on the last split), Skip, Undo, Reset, Pause/Resume (whole timer) and Pause/
  Resume game time (load removal; real time keeps running). Reset and undo happen only when a rule is set to them.
- Live actions go to the one timer engine as Visual commands and are accepted only while Visual is the active
  autosplitter; manual hotkeys always work.

## Capture cards and other video devices (Phase 10)

**Choose capture source… → Capture card or camera** lists V4L2 devices. LinuXSplit reads each device's name,
driver, supported formats, sizes and frame rates through read-only queries; it never streams just to look. Pick
a mode (for example `1920×1080 @ 60 fps (Motion-JPEG)`) or keep the device default.

- **Devices in use.** A capture card can usually be used by only one program at a time. The dialog shows which
  program holds a device (for example `obs`). LinuXSplit never stops another program and never takes a device
  over. If the device is busy, the capture reports why and offers alternatives:
  - **OBS Virtual Camera** (recommended with OBS): start it in OBS and choose *OBS Virtual Camera*. LinuXSplit
    then sees exactly what OBS outputs, and OBS keeps the card.
  - Capture OBS's projector or preview window as a *Game window* through the desktop portal.
  - Close the other program.
- **Disconnects.** If the device is unplugged or the capture program stops, Visual mode keeps retrying with a
  growing delay (2 s up to 15 s). While it retries, nothing is analysed and nothing can trigger.
- **Physical capture cards have not been tested yet.** Discovery, modes, busy detection and reconnection are tested
  with simulated devices only.

## Calibration (Phase 10)

**Builder → Calibrate…** adapts an autosplitter to *this* computer's capture without changing its portable rules.
Calibration is stored in `local/local.json` and is never shared. It works on the builder's dry-run preview and
shows the live confidence and performance of every rule.

| Setting | Use it for |
|---|---|
| Picture area (**Detect black bars**, or select it by hand) | letterbox or pillarbox, 4:3 content in a 16:9 capture, cropped borders. Rule regions are relative to this area. |
| Brightness / contrast (**Match levels to reference** uses the selected rule's image) | capture cards with other black or white levels, darker emulator shaders |
| Smoothing 0–3 | capture noise, compression blocks, scanlines and CRT filters. The reference images are smoothed the same way, so the comparison stays fair. |
| Threshold offset | making every check a little more or less tolerant at once |
| Saved calibrations | named presets such as "Capture card" or "RetroArch CRT", switched in one click |
| Performance | Low (15 fps, 640 px), Balanced (30 fps, 960 px), Responsive (60 fps, 1280 px) or the autosplitter's defaults |

The before/after preview shows exactly what recognition analyses. Small brightness differences (±15%) are
compensated automatically; larger ones need calibration, so a dimmed or different scene does not match by accident.

## Diagnostics and performance (Phase 10)

The builder's dry-run panel and the calibration window show:
- the capture and analysis frame rates;
- the frame's age when its analysis starts (average and peak), and the processing time (average and peak);
- the time from frame arrival to the last executed action;
- analysed and dropped frames, capture interruptions, and the slowest rules;
- CPU use of LinuXSplit plus its capture helper.

Only the newest frame is ever analysed; outdated frames are dropped, never queued. **Save frame** stores the current
picture in the image library, for crops or for investigating a false trigger.

## Visual mode

Choose **Use for this game** in Visual Autosplitters (or the Visual mode card / "Build a visual autosplitter" in the
no-autosplitter dialog). Visual mode stops any ASL or WebAssembly autosplitter first and then captures with the
source and consent saved in the builder. It does not start capture for an autosplitter that has no source or no
consent; the Mode window says why. Switching to another engine or to manual timing releases the capture program and
the recognition thread; switching to a different visual autosplitter during a run waits for the reset. Automatic
mode never picks Visual by itself.

## Example: a first visual autosplitter (start on a title logo)

1. Right-click the timer → **Autosplitters → Visual Autosplitters…** → **New** (it is named after your splits' game).
2. **Open builder** → **Choose capture source…** → *Game window* → **Continue** → **Allow capture**, then pick the
   game window in your desktop's dialog.
3. When the logo that appears as the run starts is visible, **Pause**, drag a box around it.
4. **Add rule** (the first rule starts the timer) → **Save selection as reference image**. **Resume**.
5. Watch the diagnostics: when the logo reappears the log shows `[dry run] Start: Start — would start the timer`.
6. Add more rules the same way (e.g. a "stage clear" banner → Split; a black loading screen → Pause game time, and a
   second rule on the same black check with *When it disappears* → Resume game time).
7. Close the builder, choose **Use for this game**, and start the run normally. The Mode window shows
   "Visual — <name>: running".
