# Manual testing guide: Phases 5–9

Written 2026-12-02 for the owner's setup: CachyOS with KDE Plasma (Wayland), RE9 under Proton, and OBS on a second
PC. Everything below is **not yet manually verified**. The automated tests (Probe `self-test` and the headless
desktop test, both green in CI) do not replace these checks, because they never capture your desktop, use
your game, OBS, a second PC or a capture card.

Mark every line: `PASS`, `FAIL` (with a short note) or `NOT TESTED`.

## 0. Build and launch

```sh
cd LinuxSplit && git pull
export MSBuildEnableWorkloadResolver=false
dotnet build src/LinuxSplit.Desktop -c Release      # must end with "0 Error(s)"
src/LinuxSplit.Desktop/bin/Release/net10.0/linuxsplit
```

All features are in the timer's **right-click menu**. Your splits, layouts and settings are used as they are.
Before testing, you may back up `~/.config/linuxsplit` and `~/.local/share/linuxsplit`.

Optional tools for visual autosplitters (check, do not install unless you want them):

```sh
pacman -Q ffmpeg gst-plugin-pipewire gstreamer tesseract tesseract-data-eng xdg-desktop-portal-kde
```

- `gst-plugin-pipewire`: needed for window/screen capture on Wayland.
- `ffmpeg`: needed for recordings and capture cards.
- `tesseract` and `tesseract-data-eng`: needed only for text checks.

## 1. Phase 5: WebAssembly autosplitters

| # | Steps | Expected | Result |
|---|---|---|---|
| 5.1 | RE9 with `RE9112.asl` as usual: start the game, start a run, load, split. | Attaches. Auto start, load removal and splits work as before. | |
| 5.2 | Autosplitter Database → search a game you own with a "WebAssembly autosplitter" entry → Install → Use → approve. | Waits for the game, then attaches. The status line shows the process and the tick rate. | |
| 5.3 | Change a WASM setting, restart LinuXSplit. | The setting is kept. | |
| 5.4 | Stop in the Autosplitter window, then run `pgrep -af asl-host`. | No `asl-host` process remains. | |

Limitation: WASM modules run sandboxed, with read-only memory access.

## 2. Phase 6: Autosplitter Mode Manager (re-test after the fixes)

| # | Steps | Expected | Result |
|---|---|---|---|
| 6.1 | Open RE9 splits → right-click → Autosplitter Mode…. | Shows RE9, "Automatic" or "ASL", engine ASL. Attaches when the game runs. | |
| 6.2 | During a run, set "This game" to Manual. | Status shows "Pending"; nothing switches. Hotkeys work. Reset → the ASL host ends (`pgrep -af asl-host` shows none). | |
| 6.3 | Your earlier sequence: RE9 Automatic → Visual for one category → open splits of another game → back to RE9. Keep the Mode window open. | The window follows the game. RE9 runs ASL again with no stale Visual state. Exactly one `asl-host`. | |
| 6.4 | Splits for a game with no autosplitter. | The "No autosplitter found" dialog appears once, with four options including "Build a visual autosplitter". | |
| 6.5 | Tick "Remember for <game> — <category>", choose Manual. | A category-specific rule is created; other categories are unaffected. | |
| 6.6 | Restart LinuXSplit. | Modes are kept. | |

## 3. Phase 7: Web displays and OBS

| # | Steps | Expected | Result |
|---|---|---|---|
| 7.1 | Web Displays… → Start server → New display → Copy URL → open it in Firefox. | Matches the desktop timer. Start/split/pause/reset follow immediately. Digits run smoothly. | |
| 7.2 | OBS (this PC): add a Browser source with a transparent display, 15 FPS. | No background, correct timer. OBS CPU use drops compared with 60 FPS. | |
| 7.3 | Two PCs: tick "Allow other devices on my network", confirm, use the LAN URL in OBS on the streaming PC. | Works. If the firewall blocks it, ports 27455/27456 need opening; LinuXSplit does not change your firewall. | |
| 7.4 | Close LinuXSplit, then start it again. | Within 3 s the display shows "Disconnected" and stops. It reconnects by itself. | |
| 7.5 | Zip `docs/web-themes/example`, Import theme…, select it for a display. | The theme renders and follows the timer. | |
| 7.6 | "New URL" on a display. | The old URL stops working; the new one works. | |

## 4. Split Ring interface redesign

| # | Steps | Expected | Result |
|---|---|---|---|
| R.1 | Compare Autosplitter Mode, the "No autosplitter" dialog and the Layout Editor with the design canvas. | Same structure and colours. Known differences: no top bar, real-data preview, form-style properties). | |
| R.2 | Use Tab, Shift+Tab, Enter and Space in those windows and in Visual Autosplitters / the builder. | Every control is reachable with a visible focus ring. | |
| R.3 | Resize each window to its smallest size. | Nothing is cut off and nothing overlaps; the windows cannot get smaller than the minimum. | |
| R.4 | Check the above on KDE Wayland. | Native window decorations work, and the taskbar icon is the Split Ring mark. | |

## 5. Phases 8–9: Visual autosplitters

### 5a. Beginner example: start the timer on a title logo

1. Open splits for a game (any PC game or emulator), right-click → **Visual Autosplitters…** → **New** → OK.
2. **Open builder** → **Choose capture source…** → **Game window** → **Continue** → **Allow capture**. KDE shows its
   screen-sharing dialog; pick the game window.
3. When something appears that should start the timer (a title logo, "Press Start", a level-name card), press
   **Pause**, then drag a box around it in the preview.
4. **Add rule** (the first rule is "Start"), then **Save selection as reference image**. Press **Resume**.
5. Make the logo appear again. The diagnostics show the rule's confidence rising and the log shows
   `[dry run] Start: Start — would start the timer`. The real timer does **not** start; the simulated timer does.
6. Optional: add a "Split" rule the same way. For load removal, add a rule with check *Black screen* and action
   *Pause game time*, then a second rule with the same check, trigger *When it disappears* and action *Resume game
   time*.
7. Close the builder → **Use for this game** → start the game.

   Expected: the Mode window shows "Visual — <name>: running…", the timer starts on the logo, and manual hotkeys
   still work.

### 5b. Checks

| # | Steps | Expected | Result |
|---|---|---|---|
| 8.1 | Visual Autosplitters: New, edit details, import several images (button and drag and drop from Dolphin). | Images appear as thumbnails. Your original files are unchanged. | |
| 8.2 | Rename, replace, duplicate, crop, preview and delete an image; then undo/redo; then Remove unused. | Each works. Deleting an image a rule uses asks first; undo restores it. | |
| 8.3 | Duplicate the autosplitter and change an image in the copy. | The original is unchanged. | |
| 8.4 | Delete an autosplitter → Backups… → Restore. | It returns with its images. | |
| 8.5 | Look in `~/.local/share/linuxsplit/visual-autosplitters/`. | One folder per autosplitter (`manifest.json`, `rules.json`, `settings.json`, `references/`, `local/`). Nothing in the program folder. | |
| 9.1 | Builder → Choose capture source → **Cancel** in the consent question. | Nothing is captured; no portal dialog appears. | |
| 9.2 | Allow capture, then **cancel KDE's screen-sharing dialog**. | Status shows "capture was refused"; no action is ever triggered. | |
| 9.3 | Allow capture and pick the game window. | The preview shows the game. Frame time and analysed/dropped counts appear in the diagnostics. | |
| 9.4 | Close the game window while capturing. | Status shows "capture interrupted"; no trigger happens. | |
| 9.5 | Leave a matching image on screen for a long time. | It triggers once. It triggers again only after it disappeared and reappeared. | |
| 9.6 | Visual mode live run (example 5a). | Start, splits and load removal act on the real timer. A different visual autosplitter is not switched in during a run. | |
| 9.7 | While Visual mode runs, open the builder. | Live capture pauses while the builder is open and resumes when it is closed. | |
| 9.8 | Switch the game back to ASL (RE9) or Manual. | Capture stops: no `gst-launch-1.0`/`ffmpeg` process remains (`pgrep -af "gst-launch\|ffmpeg"`). | |
| 9.9 | Watch CPU use while Visual mode runs (System Monitor). | Moderate (one capture process plus recognition). Lowering the capture size or rate reduces it. | |
| 9.10 | *(optional)* Capture card: Choose capture source → Capture card. | Works only if OBS is not using the device at the same time. | |
| 9.11 | *(optional)* Text check with Tesseract installed (e.g. "STAGE CLEAR"). | Matches the visible text. | |

### Known limitations (visual)

- **Never tested on real hardware or desktops:** the KDE portal capture, X11 capture, capture cards and OCR on real
  game text have not been tested.
- **Capture card and OBS:** a capture card cannot be used by OBS and LinuXSplit at the same time; there is no
  conflict detection yet (Phase 10).
- **Portal choice:** whether KDE remembers your window choice is decided by the desktop. LinuXSplit stores the
  portal's restore token.
- **No calibration tool yet:** calibration values exist in `local/local.json`; the tool to adjust them is Phase 10.
  Frame-accurate timing is not claimed; latency is not yet measured (Phase 10).
- **Automatic mode:** Automatic never chooses Visual; select it explicitly.

## 6. Where the automated evidence is

- **CI:** CI runs on every push to `main` (the repository's Actions page).
- **Screenshots:** the headless screenshots from this checkpoint are in
  `verification/2026-12-02-phase9/`. This folder is git-ignored and local only.
