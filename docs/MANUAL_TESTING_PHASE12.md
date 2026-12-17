# Manual checklist: Phase 12 (community content)

Only the new functionality. Build and launch as in [MANUAL_TESTING.md](MANUAL_TESTING.md#0-build-and-launch).
Mark each row PASS, FAIL (with a note) or NOT TESTED. Results reported so far are recorded in the Result column
(2026-12-03: index loading, package installation and layout/theme discovery work). Empty rows are still open.

Use a **separate test installation**, so your real layouts, themes and visual autosplitters are not touched:
```
XDG_DATA_HOME=/tmp/lxs-p12-data XDG_CACHE_HOME=/tmp/lxs-p12-cache ./src/LinuxSplit.Desktop/bin/Release/net10.0/linuxsplit --config /tmp/lxs-p12-config
```
Test index: copy `docs/community/example-index` to `/tmp/lxs-p12-index`. Some rows edit this copy.

| # | Where | Steps | Expected | Result |
|---|---|---|---|---|
| 12.1 | Right-click → Community Content… | Open it with no sources. | Explains that community content is off and offers "Add an index source…". Nothing is downloaded. | |
| 12.2 | Sources… | Enter `http://example.org/index.json`. | Refused: https only (http only for this computer). | |
| 12.3 | Sources… → Add local folder… → `/tmp/lxs-p12-index` | Close the dialog. | The window says the index is not downloaded yet ("Select Refresh"). | PASS (user, 2026-12-03: community index loading) |
| 12.4 | Refresh | — | Three items: Split Ring example theme, Split Ring Compact, Demo visual. All "Available". | PASS (user, 2026-12-03: community index loading) |
| 12.5 | Search and filters | Type "compact"; choose Web themes; choose game "Demo Game"; choose state Not installed. | The list follows each filter. "Nothing matches" appears when nothing does. | |
| 12.6 | Select Demo visual | Look at the details. | Licence, games, platforms, capture methods, requirements, size, checksum, source and a preview image are shown. | |
| 12.7 | Demo visual → Install | Look at the preview dialog, then install as a copy. | The visual autosplitter preview appears. After installing, the message says it is not active. In Visual Autosplitters it has no capture source, and the mode is unchanged. | Installation works (user, 2026-12-03); the other expectations of this row were not reported yet |
| 12.8 | Split Ring example theme → Install → Install | Then Web Displays → create a display with "Theme: Example Neon Timer" and open it in a browser or OBS. | The theme shows the timer and follows the display's update rate (Seconds only = no decimals). Transparency works as before. | Installation and discovery in Web Displays work (user, 2026-12-03); rendering, update rate and transparency not reported yet |
| 12.9 | Split Ring Compact → Install | Then open the Layout menu. | The layout is listed but not active. If a layout with that name already exists, the new one gets "(2)" and yours is unchanged. | Installation and discovery in the Layout menu work (user, 2026-12-03); "not active" and "(2)" naming not reported yet |
| 12.10 | Cancel | Install something, and cancel the approval dialog. | "Cancelled. Nothing was installed." | |
| 12.11 | Update | In `/tmp/lxs-p12-index`, change the theme's `manifest.json` version to 1.2.0, re-zip it as `packages/split-ring-example-theme-1.2.0.zip`, and update the entry's `version`, `url`, `sha256` and `size` (`community-hash`). Then Refresh. | "Update available". Updating asks for approval, names what it replaces, makes a backup and leaves your display settings working. | |
| 12.12 | Roll back | Select the updated theme → Roll back to 1.1.0. | The previous version is restored, and "Update available" appears again. | |
| 12.13 | Wrong checksum | Change one character of a `sha256` in the copy, Refresh, then Install. | "Not installed: … does not match the SHA-256 checksum …". Nothing changes. | |
| 12.14 | Failed download | Rename a package file in the copy, then Install. | "Not installed: File not found …", with no error dialog or crash. | |
| 12.15 | Offline cache | Rename `index.json` in the copy (or use an https index with the network off), then Refresh. | A banner says the cached index is shown. Items and installed states are still there. | |
| 12.16 | Incompatible | Set an entry's `requires.linuxsplit` to `99.0.0`, then Refresh. | The entry is listed as Incompatible with the reason, and it cannot be installed. | |
| 12.17 | Responsiveness | Install the visual autosplitter while the timer runs. | The timer keeps running smoothly, and the progress bar moves. | |
| 12.18 | *(optional)* An https index you trust (e.g. a Git repository serving raw files) | Add it, Refresh, install. | It works like the local index. No account or login is involved. | |

Automated coverage (no need to repeat): index format and URL policy, malformed and malicious indexes and packages,
checksums, sizes, redirects, progress, offline cache, install, update and rollback for all three types, data
preservation, theme serving in the sandbox, and the window's states and filters (Probe `community-self-test`,
desktop `--self-test`).

Known limitations:
- No official public index, submission process or moderation exists yet; those are decided before the public
  release.
- Only visual autosplitters, web themes and timer layouts are supported. Splits, ASL and WASM autosplitters are not
  distributed through community indexes.
- Index signatures are not supported. Trust comes from the index source (https) and its checksums.
- Previews are PNG only.
