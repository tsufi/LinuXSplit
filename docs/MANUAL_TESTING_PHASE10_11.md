# Manual checklist: menu fix, Phase 10 and Phase 11

Only the new functionality. The 86 earlier checks passed (initial verification) and do not need repeating. Build
and launch as in [MANUAL_TESTING.md](MANUAL_TESTING.md#0-build-and-launch). Mark each row PASS, FAIL (with a note)
or NOT TESTED.

| # | Where | Steps | Expected | Result |
|---|---|---|---|---|
| M.1 | Right-click → Splits → Recent Splits | Hover the submenu for a few seconds during a run, then pick a file. | The submenu stays open with no flicker, and the file opens. Same for Layout → Recent Layout Files. | |
| 10.1 | Builder → Choose capture source… → Capture card or camera | Look at the device list with OBS running and using your card. | The card shows "in use by obs". Choosing it gives an explanation and suggests OBS Virtual Camera; OBS keeps working. | |
| 10.2 | OBS: Start Virtual Camera → choose "OBS Virtual Camera" in the list | Start the preview. | The builder shows OBS's output. | |
| 10.3 | Capture card free (OBS closed), choose it, pick a mode (e.g. 1920×1080 @ 60) | Start the preview. | The card's picture appears. *(First real capture-card test.)* | |
| 10.4 | While capturing from the card, unplug it, then plug it back in | Watch the status line. | Shows "not connected … retrying" and no trigger fires; the picture returns by itself. | |
| 10.5 | Builder → Calibrate… (game with black bars, or an emulator in 4:3) | Detect black bars. | The picture area fits the game image; the "After" preview shows only the game. | |
| 10.6 | Calibrate…: select a rule with an image → Match levels to reference | Compare confidence before and after. | Confidence rises when the capture is darker or brighter than the reference. | |
| 10.7 | Calibrate…: Smoothing 1–2 with a CRT/scanline shader or a noisy card | Watch live confidence. | Matching gets steadier, and absent images still stay below the required value. | |
| 10.8 | Calibrate…: Save as… "Capture card", change values, switch presets | Switch between presets. | Presets switch instantly and are kept after restarting LinuXSplit. | |
| 10.9 | Calibrate…: Performance Low vs Responsive, watch System Monitor | Compare the analysis fps and CPU. | Low uses clearly less CPU; the shown fps matches the mode. | |
| 10.10 | Builder dry-run panel | Run a real game for several minutes. | Capture/analysis fps, frame age, processing peak, dropped frames and trigger latency look plausible, with no growing delay. | |
| 10.11 | Image check → Compare: Colour histogram | Use it on a slightly moving or scaled element. | It matches where Pixels was borderline, and does not match unrelated scenes. | |
| 10.12 | Text check on real game text (e.g. "STAGE CLEAR", lap counter) | Dry run. | Matches reliably, including light text on a dark background. | |
| 10.13 | Builder → Save frame | Click it. | A full frame appears in the image library. | |
| 11.1 | Visual Autosplitters → select one → Export… | Fill in author, licence and version; check "Included" and "Not included"; save. | A `.lxsva` file is written. No calibration, capture device, paths or unused images are listed as included. | |
| 11.2 | Second installation (`linuxsplit --config /tmp/lxs-test-config`, with `XDG_DATA_HOME=/tmp/lxs-test-data` set) → Import… the file | Check the preview, then install it. | Rules and images arrive. It is not active and shows no capture source; after choosing a source it splits like the original. | |
| 11.3 | Drop the `.lxsva` file on the Visual Autosplitters window | Drop it. | The same preview appears, with "already installed" and "Update '…'". | |
| 11.4 | Export version 1.1 from the original, then update the copy | Update it. | Asks for confirmation; a backup appears in Backups…; the copy's calibration is kept. | |
| 11.5 | Try a renamed `.zip` or a broken file as `.lxsva` | Import it. | It is refused with a reason and nothing changes. | |
| 11.6 | *(optional)* User-level file association (docs/lxsva-format.md), then double-click a `.lxsva` file in Dolphin | Double-click it. | LinuXSplit opens the import preview, and the file shows the Split Ring `.lxsva` icon. | |

Known limitations:
- Physical capture cards have not been automatically tested.
- Rules are reordered with ↑/↓ buttons, not drag and drop.
- There is no "set game time" action.
- Recordings play only in real time.
- CPU is monitored, GPU is not.
- `.lxsva` extension conflicts are still to be checked before a public release.
