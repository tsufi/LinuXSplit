# Changelog

All notable changes to LinuxSplit. Dates are UTC.

## Unreleased

### Added
- **Large splits (DB-J):** `.lss` files over 64 MB open (read as a stream, with safety limits; see
  docs/known-limitations.md). Splits in the experimental library open without reading their segment history, save
  only what changed (one attempt: about two rows per segment reached), and import and export as a stream with
  progress and Cancel. Tested with up to 25 million segment times.
- **Background comparisons for library splits:** after a reset, generated comparisons and the Sum of Best of library
  splits are calculated in the background. Until they are ready they are shown as missing, and the timer window says
  "Calculating comparisons…". Values from before the reset are never shown as current.
- **Recovery journal for library splits:** unsaved changes to library splits are protected by a small journal of
  this session's changes instead of a full `recovery.lss` after every reset.
- **The window title shows unsaved changes (•) and a running save.**
- **Splits library (experimental, opt-in):** splits can be kept in one local SQLite database instead of `.lss` files
  (Settings → Storage, or the question in Getting Started). `.lss` files stay the default and nothing is converted for
  you. Saves are transactional and incremental (one more attempt writes only that attempt), backups run once a day,
  and damaged or unknown database files are reported and left unchanged. Guide: docs/native-storage.md.
- **Game Library** (Splits → Game Library…): every set of splits in the library by game and category, with search,
  favourites, an archive, import with preview and duplicate detection (the file is not changed), export and removal
  from the library (files outside it are never touched).
- **Export LiveSplit Splits…** (Splits menu): a `.lss` copy of the splits in use, complete or without histories, icons
  or autosplitter settings, without changing where the splits are kept.
- **Run Analytics** (Splits → Run Analytics…): where attempts end, segment statistics, improvements among finished
  attempts and attempts per day, from the recorded history only.
- **Run Analytics charts and date ranges:** segment times with gold and median lines, best times over time
  (reconstructed from the history), resets per segment, activity per day, week, month or year, and segment
  consistency (interquartile range, standard deviation). Every chart has a table and a text description for screen
  readers. A date range (all, 7 days, 30 days, 12 months or custom) applies to every tab; undated attempts are
  counted separately. For library splits the statistics are read with indexed queries from one consistent snapshot
  (about 2.4× faster at 437,000 history rows, 2.8× at 25 million) and give the same results as for `.lss` splits.
- **Notes & Goals** (Splits → Notes & Goals…): a run note, segment notes, goals for the full run, the Sum of Best and
  single segments with progress, and a profile (timing method and comparison) applied when the splits are opened.
  Kept per splits in the configuration folder (`runs/`), never in the splits; copied on Save As and into the library.
- **Attempt notes** in Run History (Note column, searchable; saved at once, outside the splits).
- **Switch Splits** (Splits → Switch Splits…): favourites and recent files and library entries, with search, while
  the timer is stopped.
- **Session Summary** (Splits → Session Summary…): today's and earlier days' attempts, finished runs, resets, golds
  and playtime. Run statistics now also record playtime.
- **Diagnostics** (Help → Diagnostics…): a report for bug reports with tokens, paths and network addresses hidden,
  copied or saved only when you choose.
- **Hotkeys** (unbound by default) for Switch Splits, Game Library, Run History and Run Analytics.
- **Practice Mode** (Splits → Practice…): time a section of the splits against the PB, best segments or segment
  goals, with start/split, undo, skip, pause, reset, restart and next/previous section (timer hotkeys plus five new
  unbound practice hotkeys) and saved sections. While practising, the official timer is held against every source
  (hotkeys, menu, autosplitters, LiveSplit Server, integration API). Practice never changes the PB, golds, attempt
  counter, history, comparisons, splits or official statistics; tries go to a separate practice history
  (`practice/*.jsonl`) and practice counters. Guide: docs/practice-mode.md.
- Run statistics in web displays and the integration API: `playtimeMs`, `practiceAttempts`, `practiceCompleted`,
  `practiceMs`.
- **Layouts from every LiveSplit version:** layouts from before LiveSplit 1.3 (old font names, one background colour)
  and before 1.6.1 (old gradient setting) are read as LiveSplit reads them; LiveSplit 1.8's per-component font
  overrides (text, times and timer fonts) and the Text component's own left and right fonts import, are drawn and
  export.
- **Replaced background images are shown:** when an image file used by the layout is replaced at the same path, the
  timer window and browser displays show the new image within about a second (the image folders are watched, no
  polling); the blurred copy is made again. Saving or switching the layout also reloads images.
- **Settings from newer LinuXSplit versions are kept:** settings, layouts and components keep values this version
  does not know when they are saved (not included in shared exports).
- **Background image blur** (LiveSplit's ImageBlur; Layout settings → Background & images): imported, exported and
  drawn on the timer window and in browser displays. The blurred image is made once and reused, so a running timer
  pays nothing for it.
- **Sound output device** (Layout Editor → Sound Effects): System default or any PipeWire, PulseAudio or ALSA output,
  remembered per computer; when the device is unplugged, sounds play on the system default. With aplay, which cannot
  change the volume, the editor says so.
- **Isolated Layout Editor preview:** unsaved changes now appear only in the editor's preview; the timer window,
  browser displays, OBS, sounds and layout exports keep the applied layout until Apply. "Show on timer window"
  (remembered) also previews on the timer window, marked by an orange "Layout preview" banner. A one-time notice
  explains the change.
- **Subsplits heading settings** (LiveSplit's HeaderComparison, HeaderTimingMethod and HeaderText; Layout Editor →
  Subsplits → Headings): section headings can use their own comparison and timing method, and can hide the section
  name. Imported from and exported to LiveSplit layouts.
- **Comparison Time and Detailed Timer timing methods:** Comparison Time uses its own timing method (imported from
  LiveSplit instead of approximated), and the Detailed Timer's comparison times use the component's timing method,
  as in LiveSplit.
- **Faster text outlines:** outline shapes are reused between frames; a fully styled layout renders in about 2.4 ms
  instead of 11.5 ms ([docs/development/performance.md](docs/development/performance.md)).
- **Sound Effects** (LiveSplit's Sound component; [docs/layout-editor.md](docs/layout-editor.md)): sounds for start,
  splits (ahead/behind, gaining/losing, best segment), personal best or not, undo, skip, pause, resume and reset, with
  event and general volumes and several files per event (one picked at random). Only real timer events play sounds;
  the Layout Editor can test them. Played with the system's pw-play, paplay or aplay; LiveSplit layouts keep their
  sound settings on import and export.
- **Two-row information components** (LiveSplit's Display 2 Rows): Previous Segment, Sum of Best, Delta, Comparison
  Time, Possible Time Save, Current Pace, Total Playtime, Current Comparison, Text, Counter, PB Chance and Current
  Timing Method can show the label above the value, with their own label and value alignment, fonts (text font and
  times font) and colours. Imported from and exported to LiveSplit layouts; browser displays show the same rows.
- **Layout styling** ([docs/layout-editor.md](docs/layout-editor.md)): text outlines and layout opacity (imported from
  and exported to LiveSplit), alternating row backgrounds, timer backgrounds in the delta colour, value colours of
  information components, subsplit row colours, background image opacity. LinuXSplit-only settings: image fit
  (Fill, Fit, Stretch, Center, Tile) and alignment, borders, layout padding and component spacing, content inset and
  cell spacing, per-component opacity, minimum height, vertical alignment, times font, shadow and outline colours.
  Browser displays show the same styling. The Layout Editor groups settings into sections, each with Reset to defaults.
- **Split columns** (Layout Editor → Splits or Subsplits → Columns): LiveSplit's column types and livesplit-core's
  free combinations, each column with its own comparison and timing method; two-row split lists; split, delta and
  segment decimals; Drop Decimals; finished/current/upcoming times and live delta colours. In Subsplits a collapsed
  section shows whole-section values (section time and delta), as LiveSplit's Subsplits does. Custom variable columns
  show the splits file's custom variables and values set by WebAssembly autosplitters (the value at each split, the
  live value on the current split). All of this is imported from and exported to LiveSplit layouts.
- **Comparisons & Run History** ([docs/comparisons-and-history.md](docs/comparisons-and-history.md)):
  - All of LiveSplit's comparisons: Personal Best, Best Segments, Best Split Times, Average Segments, Median Segments,
    Worst Segments, Balanced PB, Latest Run, None and custom comparisons. They give the same results as LiveSplit 1.8:
    the algorithms are ported (MIT) and checked against LiveSplit's own source with 5,000 random runs.
  - Timing → Active Comparison (checked), Comparison Settings…: choose which comparisons Previous/Next Comparison
    cycle through; Simple Sum of Best. The chosen comparison is remembered; splits without it use Personal Best.
  - Web displays, layouts and the LiveSplit Server follow the active comparison. Layout components that name a
    comparison get its times, and `setcomparison` accepts every comparison.
  - Edit Splits → Comparisons: new comparison from any comparison, duplicate, copy times (one or both timing methods),
    import from another splits file (matched by segment name, with a preview), and generate a goal comparison for a
    target time (livesplit-core's algorithm, with a preview and capping explained).
  - Splits → Run History… (also from Edit Splits): summary (attempt counter vs. recorded attempts, completion rate,
    PB, Sum of Best, average and median finished time, total playtime). Attempts can be searched, filtered by status
    and date, sorted and deleted. Segment history shows skipped and combined entries and statistics, and single
    entries can be removed. All changes can be undone, are applied with a backup, and are locked during a run.
  - Clean Sum of Best…: lists exactly the entries LiveSplit asks about, with the Sum of Best before and after. Each
    entry is kept unless you mark it, and golds are never removed.
  - Reset question: menu and hotkey resets with new best times ask: Update times, Discard attempt or Keep running.
    This can be turned off. Autosplitter and remote resets update times without asking, as in LiveSplit.
  - Optional autosave of the splits file after each recorded attempt (only for files LinuXSplit saved before).

### Fixed
- Notes-and-goals files larger than 64 MiB and practice histories larger than 256 MiB are reported instead of read
  into memory; all notes together are limited to 8,000,000 characters when saving.
- The unclean-shutdown log line now also names the library recovery journal and says that an attempt still
  running at the crash is not recovered.
- A save that was waiting while other splits were opened could write the newly opened splits into the previous file
  or library entry. It now writes nothing and says why.
- Exit now waits (up to 60 s) for a splits save that is still running.
- Files are flushed to disk before they replace the previous version (splits, exports).
- An export to a file system that cannot hold the file (for example FAT32 over 4 GiB) failed with an unhandled error.
  It now reports the problem and leaves the previous file unchanged.
- A library backup is refused when the disk has no room for it. Before, it could fill the disk.
- Experimental library: memory no longer grows with every save of a long session. The log of older values (kept so
  that windows opened before a save keep showing their own state) now keeps only what an open view can still need,
  and a save after the library was opened again no longer rewrites entries that are already stored. Found by the new
  60-minute storage soak (the live managed heap grew by about 2.6 KB per reset).
- Exit waits for the automatic library backup started with LinuXSplit (up to 60 s) instead of cutting it off, and
  leftover partial backup files older than an hour are removed by the next backup.
- Large histories: Balanced PB, Average Segments and Median Segments no longer collect every segment's times before
  calculating, and the PB chance curves no longer keep spare capacity. For a 5-million-row run the peak memory of
  Balanced PB fell from 541 to 173 MiB, and the whole background calculation from 495 to 356 MiB. Results are
  unchanged (checked against the previous implementation).
- Experimental library: a library file replaced at the same path while LinuXSplit was running (for example a backup
  copied over it by hand) could still be read from the replaced file, and a later save could skip history entries the
  new file lacked. Opening a library file now always reads the current file. Found by the new 60-minute storage soak.
- A migration whose pre-migration backup failed raised an unhandled error.
- **Timer sounds could freeze LinuXSplit** (rare): starting a sound while the previous player was exiting could
  deadlock with .NET's process-exit handling (the CI run 140 hang). Sound players are now started without pipes and
  never inspected while LinuXSplit holds its own lock; a crash in .NET's pipe handling found on the way ("Bad file
  descriptor" when starting a player) is avoided too. 1,000,000 stress-test plays pass.
- **Saving large splits no longer blocks the window:** Save Splits and automatic saving write in the background.

### Changed
- **Faster comparisons for library splits:** the background calculation after a reset reads a history of up to 1.5
  million rows into memory once instead of streaming it for each comparison (437,000 rows: 7.4 s → about 1.1 s;
  25 million rows: 617 s → 313 s from other improvements). Results are unchanged (checked against the streamed path).
- **Splits library format 2.** A library from the previous version is upgraded when it is first opened, after a
  verified backup copy (`library-backups/…@before-upgrade-v1.db`).
- **One modern look for every window (Split Ring design system):** shared colours, type sizes, spacing and control
  styles for Settings, Edit Splits, Run History, the Layout Editor, Layouts & Backups, the autosplitter and visual
  autosplitter windows, Community Content, Web Displays, Getting Started and the dialogs. Timer layouts, saved
  settings and timer behaviour are unchanged.
  - Settings: search across all sections; "Reset to defaults…" per section (asks first; global hotkeys and the
    active comparison are kept); icons in the sidebar.
  - Questions that delete, remove, reset, discard or replace something show a red button, and Enter chooses Cancel.
    Error messages can show copyable technical details.
  - Layouts & Backups: deleting a layout asks first.
  - Web Displays: server status at a glance, the URL's access token hidden until Show, Duplicate display, and
    removing a display or making a new URL asks first.
  - Autosplitter Settings: status badge and a filter box for the settings.
  - Every button and field is reachable with Tab and shows a red focus outline.
- **Large histories stay responsive:** after the first reset, a reset checks only the attempts it changed instead of
  the whole history (with the exact result of LiveSplit's full check), and Best Split Times, Median, Average and PB
  Chance are calculated with less work; results are identical to LiveSplit's. With 200 segments × 20,000 attempts:
  a reset 0.55–0.8 s → 4–7 ms, the timer window after a split ~100 ms → under 1 ms, switching to Best Segments up to
  8.8 s → under 1 ms.
- **Less work per frame with auto-fill split lists:** the timer window evaluated the whole layout up to eight times a
  frame to find how many splits fit; it now evaluates only the split list for that (the same result; 21–26 % less
  memory allocated by layout evaluation).
- **Saving splits and the recovery copy:** splits files are written as they are produced instead of being built in
  memory first (a 300 MB file: 8.2 s → 1.7 s, the same bytes), and the recovery copy after a reset no longer holds
  the timer while it copies the run or the settings while it writes.
- **Clean build:** the Release build has no compiler warnings (obsolete Avalonia calls replaced, nullable and platform
  checks fixed); CI now fails on any new warning.
- **Long attempt histories no longer slow every frame:** the timer counted finished attempts across the whole
  history on every update; the count is now kept until the history changes (200 segments × 20,000 attempts:
  0.5–0.7 ms → 0.05–0.10 ms per update).
- **Decoded background images are bounded:** at most 16 are kept in memory (before, one per image file ever shown).
- **Faster timer window drawing:** unchanged texts and colours are reused between frames (bounded caches), halving
  the render time and allocations of a running timer (1.2 → 0.6 ms per frame; docs/development/performance.md).
- **Layout Editor on small and high-scale screens:** the window fits the screen; panes keep usable sizes and scroll
  instead of being cut off; setting names wrap and fields move below their names when needed. Tested at 100–200 %.
- **Browser displays pause while hidden:** a display in a hidden tab or an OBS source that is not shown stops
  redrawing and catches up at once when shown again.
- **Subsplits headings follow LiveSplit:** a running section shows its live delta once it is behind (before, its
  comparison time); deltas use the component's delta decimals.
- **Two-row information components are sized like LiveSplit:** 0.9 × (label line + value line), so imported layouts
  keep LiveSplit's proportions; in horizontal layouts information components always use two rows, as in LiveSplit.
- **Comparison Time** shows no split or segment time before the run, and no segment time when the previous split has
  no comparison time, as in LiveSplit.
- Resets now follow LiveSplit exactly:
  - After a reset, the splits are cleaned up as LiveSplit's FixSplits does.
  - A new PB keeps the previous PB's segment times as imported history.
  - The Sum of Best includes combined times from skipped splits, unless Simple Sum of Best is on.
  - Removing best segments no longer empties the Sum of Best: the PB and the history fill in.
- Undo in Edit Splits shares unchanged segment history between steps, which uses much less memory on long histories.
- **Edit Splits rebuilt** as a compact, resizable table ([docs/splits-editor.md](docs/splits-editor.md)):
  - Columns: icon, group, name, PB split (cumulative), PB segment, best segment (gold) and custom comparisons, with a
    Real Time / Game Time switch. Sum of Best, PB and possible time save are shown live.
  - Times can be edited, cleared, copied and pasted (tab-separated, validated as a whole). A missing time stays
    different from zero, and unchanged times keep their 100 ns precision. Real Time and Game Time are stored
    separately.
  - Undo/redo (200 steps); keyboard navigation; multi-selection; drag-and-drop and Alt+Up/Down reordering;
    insert/remove.
  - Segment and game icons are written in LiveSplit's `.lss` icon format.
  - Custom comparisons can be added (empty or from the PB), renamed, deleted and edited.
  - Clear & reset: PB, best segments, segment history, attempt history, attempt count, or all timing data
    (structure kept). Each asks first and can be undone.
  - Apply, Save and Cancel. Apply and Save are locked during a run. The previous splits are backed up before timing
    changes are applied, and Apply warns if the timer's splits changed while the editor was open.
- UI and usability polish.
  - **Timer menu reorganised:** timer controls first, then area submenus (Timing, Splits, Layout, Autosplitters,
    Streaming & Integrations, Community), then Configuration, Settings…, Help and Exit. No command was removed.
    - Open Layout… opens LiveSplit and LinuXSplit layouts, so the separate Import LiveSplit Layout… entry is gone.
    - Recent Layout Files is now Recent Layouts. Recent entries show the file name, with the path as a tooltip.
  - Unavailable commands are disabled by timer state, also while the menu is open (timer and autosplitter changes).
  - Checkmarks for the timing method and the comparison; the configured hotkeys are shown beside commands.
  - Keyboard navigation starts at the first available entry.
  - Split Ring menu colours with a clearly dimmed disabled state.
  - Window headings match the menu (Autosplitter Settings, Autosplitter Mode, Getting Started); the Mode window
    shows the game once.
  - Minimum sizes for Edit Splits, Autosplitter Database, Layouts & Backups and Getting Started.
  - The tray menu uses the same names and disables unavailable timer commands.
  - The configuration folder follows the platform's convention outside Linux (no change on Linux).

### Added
- Timer menu:
  - Timing → Comparison (choose Personal Best or Best Segments directly), Previous Comparison;
  - Streaming & Integrations → LiveSplit Server…, Integration API…, Run Statistics… (open the matching settings);
  - Community → Import Community Package… (`.lxsva`, with the existing preview);
  - Help → Documentation, Troubleshooting (guides installed with the application) and About LinuXSplit.
- The user guides, LICENSE and THIRD_PARTY_NOTICES.md are installed next to the application.
- Documentation: a LiveSplit functional parity audit (docs/development/livesplit-parity.md) and platform porting
  requirements (docs/development/porting.md).

### Fixed
- Timer menu: at 125 % or 175 % display scaling, Timing → Active Comparison no longer closes after a moment when it
  opens under the mouse pointer (it closed together with Timing, also while the timer started).
- "No autosplitter found" fits on small screens with large scaling (1366×768 at 150 % and more): its options scroll and
  the buttons stay visible.
- **Split times while the timer was busy:** a command took its time when the timer became free, not when it was
  given; with a very large history a split during the recovery copy could be recorded up to a second late. Commands
  now keep the time they were given (never before a command already applied).
- **Visual autosplitter:** a frame captured just before a capture interruption could still be analysed after it and
  confirm a match together with a frame from after the interruption (seen on a busy machine). Frames from before a
  capture state change are no longer analysed.
- The Autosplitter Settings description was cut off behind the Expand all / Collapse all buttons.
- Splits editor: moving a segment moved only its name. Its PB, gold and history stayed at the old position. Segments
  now move with all their data.

### Added (Phase 14.5)
- Phase 14.5: alpha release hardening.
  - **Licence:** GPL-3.0-or-later (LICENSE, licenses/, notices, package metadata), after a dependency and source
    compatibility review.
  - **Version:** 0.1.0-alpha.1, the first public testing alpha. Development phase numbers are no longer used as
    versions.
  - **AppImage:** built with pinned appimagetool 1.9.1 and AppImage runtime 20251108 (verified by SHA-256).
  - **Source archive** for every release (GPL corresponding source), from a sanitized public export.
  - `linuxsplit --gui-test`: a real-GUI self-check for isolated sessions.

### Fixed
- **Autosplitter window crash:** the log list's item template failed when Avalonia recycled a row (it is run with
  `null` then). This left the list's virtualizing panel half-updated, the next layout threw
  NotSupportedException, and the application aborted. The template is null-safe now.
- A full Autosplitter log (300 lines) kept showing old lines; it now always shows new ones.
- Phase 14: release preparation.
  - **Packages:** a self-contained portable package with per-user install and uninstall scripts (user data kept),
    an AppImage AppDir and an Arch Linux PKGBUILD. They include a desktop entry, icons, the `.lxsva` file type and
    AppStream metadata.
  - **Release pipeline:** the full regression suite, versioned artifacts, SHA256SUMS, BUILD-INFO.json, a CycloneDX
    SBOM, release notes, and checks that no private data is packaged. Nothing is published.
  - **One application version** (0.14.0-alpha.1, pre-release). `linuxsplit --version`, `--smoke-test`, and
    `--community-validate` / `--community-hash` (no SDK needed).
  - **Persistent log file** (`~/.config/linuxsplit/logs/linuxsplit.log`, rotated) and crash logging.
  - **Getting Started** window for new configurations (optional, dismissible; timer menu → Getting Started).
  - **Documentation:** installation, quick start, supported platforms, LiveSplit migration, autosplitters, OBS
    setup, troubleshooting, known limitations, FAQ, versioning; contributing, security, code of conduct; issue, pull
    request and release-notes templates; a community index repository template.
- Phase 13: desktop and streaming integration.
  - **Global hotkeys** (off by default): KDE Plasma Wayland through the desktop's global shortcuts portal, X11
    through key grabs. Modifiers and numpad keys; conflict detection; a held key acts once; Toggle Global Hotkeys,
    Toggle Always On Top, comparisons and timing method. No root rights or keyboard device access.
  - **Desktop:** window position restored safely across monitor changes; optional tray icon, minimise to tray,
    start minimised, start with the session; user-level launcher and icon; graceful shutdown on SIGTERM, SIGINT
    and SIGHUP; a note after an unclean shutdown.
  - **LiveSplit Server** compatible TCP server (port 16834; off and local by default). Read and control
    permissions; LAN read-only unless authenticated with `auth <token>`.
  - **Integration API** v1 (HTTP/WebSocket, port 27458; off and local by default) for bots and tools: state,
    events with stable ids, statistics, token-protected control. Example clients are in docs/integrations/examples.
  - **Persistent run statistics:** daily attempts, resets, completed runs and the last reset split, with a
    configurable day rollover (default 06:00). Available in web themes (`LinuXSplit.stats`, `onStats`) and the API.
  - **LAN setup assistance:** ports, addresses, detected firewalls, copy-ready ufw, firewalld, nftables and Windows
    commands, and listening vs verified status. Nothing is changed automatically.
  - **Settings window** reorganised: General, Hotkeys, Desktop, Web Displays, External integrations, Run statistics,
    Security & permissions.
  - **OBS diagnostics:** `?diag=1` on a display URL; OBS browser versions are logged.
- Timer precision and format per Timer component (Layout Editor, live preview):
  - **Decimals**: 0–3.
  - **Format**: automatic (15.23 → 1:25.43 → 1:25:43.82), always minutes (0:15.23) or always hours (0:00:15.23).
  - **Decimals appearance**: smaller decimals with a configurable size, and an optional own decimals colour.
  - Defaults keep the previous look. The settings are saved per component and kept by configuration backups and
    community layout packages.
  - Desktop and built-in browser displays format identically. A display's Seconds only setting hides the decimals
    there without changing the layout.
  - LiveSplit TimerFormat (DigitsFormat + Accuracy) and DecimalsSize are imported and exported; unchanged files
    still round-trip exactly.
- LiveSplit layout appearance compatibility, based on manual testing with RE9 LiveSplit 1.6.1 layouts:
  - **Sizes**: LiveSplit's window scale is applied on import (fonts, row heights, icons, timer). Fonts are read in
    pixels or points.
  - **Fonts**: separate text, times and timer fonts (family, size, bold, italic), per-component fonts, and
    fallbacks for Windows fonts (Segoe UI, Tahoma, Times New Roman, Century Gothic, Arial, Calibri, Consolas, …).
  - **Colours**: ahead gaining, ahead losing, behind gaining and behind losing (LiveSplit's rules); Show Best
    Segments; UseRainbowColor; DropShadows.
  - **Timer**: gradient, centred timer, smaller decimals (DecimalsSize), colour override, height.
  - **Title**: finished runs count, game icon, two lines, alignment, variables, platform and region.
  - **Splits and subsplits**: segment and section icons, row height, column labels and LiveSplit's column order,
    current split and heading gradients, the section timer, and LiveSplit's section deltas and comparison times on
    headings.
  - **Window**: the layout's AlwaysOnTop, and MousePassThroughWhileRunning on X11/XWayland and Windows.
  - All new settings are in the Layout Editor (font editors, an "Own font" option per component).
  - Browser displays render the same features. Custom HTML themes are not restyled.
  - Run snapshots add `finishedRuns`, `platform`, `region` and `variables`.
  - Test fixtures: docs/layout-fixtures. Guide: docs/layout-compatibility.md. Checklist:
    docs/MANUAL_TESTING_LAYOUT_COMPAT.md.
- Phase 12: optional community content.
  - **Community Content window** (timer menu): browse community indexes of visual autosplitters (`.lxsva`), web
    themes and timer layouts. Search; filter by type, game, category and state; details with licence,
    compatibility and previews.
  - **States and progress**: installed, update available, newer installed and incompatible states; download
    progress and cancel; clear error, offline and empty states.
  - **Installation**: explicit approval, backups on update, rollback. Nothing is activated or executed, and the
    user's own layouts are never overwritten.
  - **Index format**: static and versioned (`lxsCommunityIndex` 1), with https-only downloads (http only on this
    computer), exact size and SHA-256 checks, validation through the existing importers, and cached offline
    browsing.
  - **Off by default**: nothing is downloaded until a source is added and Refresh is selected.
  - **Documentation**: index format, an example index, an authoring, licensing and contribution guide, and a web
    theme developer guide.
  - **Tools**: `community-hash` and `community-validate`.
  - See docs/community/.
- Web themes: importing a theme with the same name as an installed one now keeps a backup of the installed
  version.
- Phase 11: `.lxsva` visual autosplitter packages. Export from the Profile Manager with metadata, licence and a
  preview of exactly what is shared (no calibration, capture settings, unused images or paths); import by button,
  drag and drop or opening the file, with preview, duplicate and version detection, install as copy or update with
  backup (keeping local calibration); untrusted-package validation (traversal, symlinks, ZIP bombs, limits,
  unexpected files, schema, rules, images, checksums) and transactional installation; imports are never activated.
  See docs/lxsva-format.md.
- Phase 10: capture device discovery with modes, busy detection (never taking a device over; OBS Virtual Camera
  as the alternative) and automatic reconnection; calibration workspace (picture area and black bars, levels and
  level matching, smoothing, threshold offset, local presets, performance modes, before/after preview, live
  confidence); colour-histogram image method, brightness compensation, OCR binarisation; performance and latency
  diagnostics; "Save frame". Review of AutoSplit, Pilgrim and OpenCV in docs/visual-recognition-research.md.
- Phase 9: Visual Autosplitter Builder. Recognition (multi-scale reference images with masks and alternatives,
  black screen, brightness, colour and HSV ranges, scene change, fades, local OCR, AND/OR/NOT/sequences,
  calibration), a rule engine with reliable triggers (appearance/disappearance/while, consecutive frames, re-arming,
  cooldown, delay, one-time, phase/split restrictions, required rules, one action per frame, duplicate guard), capture
  sources (Wayland portal + PipeWire, X11, V4L2 devices, recordings, PNG folders; latest frame only, stale/denied
  sources never trigger), dry run against a simulated timer, and the four-panel builder (rules, capture preview with
  region drawing and reference capture, properties, diagnostics). Visual mode in the Mode Manager now runs the live
  engine through the timer's command pipeline, with explicit capture consent and complete release on switching.
- Phase 8: visual autosplitter profiles and managed reference images (`src/LinuxSplit.Visual`). One versioned
  directory per autosplitter under `$XDG_DATA_HOME/linuxsplit/visual-autosplitters` (manifest, rules, settings,
  references, machine-local settings), automatic asset management (unique IDs, relative paths, immutable image
  files, originals untouched), rename/replace/duplicate/crop/delete with usage tracking and delete protection,
  unused and missing image detection, undo/redo, backups and restore, atomic writes with crash recovery, path and
  symlink guards, profile validation (including impossible or contradictory rules) and automatic selection by game
  and category. New "Visual Autosplitters…" window (Profile Manager). See docs/visual-autosplitters.md.
- Split Ring interface redesign (branch `ui/split-ring-redesign`): Autosplitter Mode Manager workspace (mode
  cards, scopes, status, script/settings/log panels), "No autosplitter found" dialog with selectable options,
  three-panel Layout Editor (components, live preview, properties), consistent headers and controls in the
  other tool windows, settings filter and log copy/clear/auto-scroll. Timer layouts are not restyled.
- Phase 7: web displays. Embedded HTTP/WebSocket display server (off by default, localhost unless LAN is allowed),
  read-only display URLs (revocable), multiple independent displays (layout, size, scale, transparency, update
  rate, font), browser renderer for the shared layout model with client-side timer animation from the engine's
  timing basis (no drift, stale/disconnected indicator, automatic reconnection), five Split Ring web layouts,
  custom HTML/CSS/JS themes (validated packages, sandboxed separate origin, read-only theme API v1), and the Web
  Displays window with OBS instructions. See docs/web-displays.md.

### Fixed
- Web displays: update rates (60/30/15 FPS, Seconds only). Every heartbeat added another 60 FPS redraw loop, so
  browser CPU use grew the longer a display stayed open (378 frame callbacks a second after a few seconds, measured).
  Seconds only redrew on an unrelated clock, up to a second after the displayed second changed (≈700 ms, measured).
  Custom themes ignored the rate entirely. Now exactly one loop runs, only while time runs, at the chosen rate (30 and
  15 FPS never draw twice per slot); Seconds only redraws just after each displayed second, without decimals; rate
  changes apply live. Themes get `LinuXSplit.fps`, `secondsOnly`, `formatTimer()` and `onFrame()` (redraws at the
  display's rate). Verified by counting actual redraws in a headless browser, in the built-in renderer and inside the
  sandboxed theme frame.
- Web displays: transparency in OBS. `<html>` kept the dark page background, because a selector for it could never
  match; this made "transparent" displays opaque, built-in layouts included. A theme frame declaring a dark colour
  scheme also got an opaque browser backdrop (Chromium/OBS), with Transparent on or off. Transparent areas now stay
  transparent, semi-transparent ones keep their alpha, and the setting applies live. Verified by rendering the
  served page with its sandboxed theme frame in a headless browser and checking PNG alpha.
- Right-click menu: Splits → Recent Splits and Layout → Recent Layout Files no longer flicker closed (the parent
  menu rebuilt its items whenever the nested submenu opened).
- Mode Manager: after a reset with a pending switch, the old engine can no longer restart the run before the switch
  applies; a visual session stopped before it started no longer leaves capture running.
- Visual rule engine: cooldown checks no longer overflow for rules that never acted; one-time rules re-arm when a
  reset and the next start happen between two analysed frames.
- Autosplitter Mode Manager: mode transitions are serialised (overlapping changes could start a second host); no
  stale Visual slot when the selected ASL/WASM autosplitter is not started; Stop in the Autosplitter window no
  longer turns automatic starting off permanently (restored once for existing settings); the Mode window follows
  game, category and rule changes; "Remember for this game and category" is category-specific (also for splits
  without a category).
- Phase 6: Autosplitter Mode Manager. Modes Automatic, ASL, WebAssembly, Visual (placeholder) and Manual, with a
  global default and per-game / per-game-and-category overrides (persisted). Automatic picks the autosplitter chosen
  for the game, else an installed one (WebAssembly first). Only one engine runs; switching ends the previous
  engine's host; a different engine never starts during a run (it waits for the reset). New "Autosplitter Mode…"
  window with status, and a dialog when nothing compatible exists (manual, community database, import; visual
  builder announced). Existing single-autosplitter settings migrate to a rule for the run's game.
- Split Ring theme for the application's screens (branch `ui/split-ring-theme`): Fluent dark palette from the brand
  colours (menus, dialogs, controls). Timer layouts keep their own colours and fonts.
- JetBrains Mono 2.304 bundled (SIL OFL 1.1) for monospaced UI text; layouts naming "JetBrains Mono" use it.

### Changed
- In-window hotkeys accept modifiers (e.g. Ctrl+R) and act once per key press.
- The timer engine accepts authorised remote commands (`CommandSource.Remote`) like manual input; the Reset event
  carries the split the run was on.
- Before a run starts, the timer shows the run's start offset (e.g. −5.00), as LiveSplit does (it showed 0.00).
- LiveSplit export no longer rewrites VerticalHeight of unchanged layouts whose window height is unset or whose
  scale is close to 1.
- LiveSplit layout export merges into the imported XML: only changed values are written, so untouched and
  unknown settings, fonts and images stay identical. Native layouts now export their fonts.
- Subsplit headings show LiveSplit's section delta (finished sections) or section comparison time (others) instead
  of the last split's cumulative values.
- The timer colour when finished follows LiveSplit: PB colour when faster than the comparison, else behind.
- The "Linux-first" tagline was removed from the desktop entry, roadmap and banner images.
- Autosplitter window: the "Load && Start" button reads "Load & Start".
- Split Ring branding (branch `branding/split-ring`): window icon, theme colours/brushes (`Lxs.*`) and 44 UI icons
  (`Icon.*`) as Avalonia resources, splash image, Linux icons/desktop entry/MIME definitions in `packaging/linux/`,
  logo and social images in `docs/branding/`, README banner. Existing screens are not restyled yet.
- Phase 5: WebAssembly autosplitters. LiveSplit's `.wasm` auto splitters run unmodified, sandboxed in the isolated
  host (Wasmtime 50): timer control through the engine, read-only game memory, settings in the Autosplitter window
  (remembered per module), diagnostics, time/memory/handle limits, no file access unless allowed per module.
  Installable from the autosplitter database (approval required). `asl-run` accepts `.wasm` (`--set`,
  `--file-access`), and `wasm-check` runs modules briefly in the isolated host.
- Responsive split lists: "Automatically fill available space" (Splits and Subsplits; on for new layouts) shows as
  many splits as the window height allows, keeps the current split visible and anchors the components below to the
  bottom. The logic is shared by all renderers.
- Minimum window size: an auto-fill window cannot be made smaller than its fixed components plus three split
  rows (minimum width 120 px).

- Subsplits component compatible with LiveSplit Classic:
  - LiveSplit notation; the active section expands with a heading and indented subsplits; click to toggle
  - Always Show Subsplits and Only Current Section; headers, indent, separators, colours and fonts
  - .lsl import/export
  - the splits editor edits groups instead of notation; names are kept verbatim
- Comparison Time and Manual Game Time components (native equivalents of LiveSplit's), with .lsl import/export.
- Layout text overflow settings: shrink-then-ellipsis (default), ellipsis or clip, plus a minimum font scale.

- Phase 4: LiveSplit compatibility.
  - `.lss` splits read/write (LiveSplit 1.0–1.7; lossless round trips verified on real files), with Open, Save,
    Save As, New and Recent; recovery.lss; backups and confirmation before overwriting foreign files; migration of
    run.json.
  - `.lsl` layout import with an import report and placeholders for unsupported components; `.lsl`/`.json` layout
    export.
  - Drag-and-drop of splits, layouts and scripts; unsaved-changes prompts.
  - LiveSplit autosplitter database: search, install with dependencies into managed storage, update, rollback,
    offline cache, explicit approval of downloaded scripts.
  - New CLI commands `lss-check` and `lsl-check` (read-only).

- Phase 3: LinuXSplit desktop application (`src/LinuxSplit.Desktop`, Avalonia 12, binary `linuxsplit`):
  - timer window with context menu and hotkeys
  - splits editor
  - autosplitter window (nested settings tree, status, log)
  - layout editor (drag-and-drop, generic properties, fonts, colours, gradients, images, live preview)
  - layouts and backups window, settings window
  - configuration export/import
  - `--self-test` (headless)
- `src/LinuxSplit.Layout`: versioned renderer-independent layouts, a pure layout evaluator, settings, layout
  profiles and rules, backups, `.lxsconfig` packages and run persistence (`run.json`).
- `AslSession`: the ASL tick loop shared by `asl-run` and the desktop app.

- Null-safe string watchers, **default since live test #4**. A failed `SetZeroOrNull` read yields null instead of
  LiveSplit's NullReferenceException, which RE9112 needs on game 1.1.2.0. `asl-run --strict-livesplit` restores
  exact LiveSplit behaviour.
- `asl-run --list-settings`, `--enable`, `--disable` (enabling also enables parents) and the host op
  `set-setting`.

- Phase 2: authoritative timer engine `src/LinuxSplit.Timing`, a C# port of LiveSplit's TimerModel timing rules.
  - Commands: start/split/finish/reset variants, pause/resume, skip/undo, load removal vs whole-timer pause,
    SetGameTime.
  - Run data: attempt history, golds, PB, segment history, comparisons, deltas, sum of best.
  - Guards against duplicate and conflicting commands.
  - Versioned `TimerDisplayState` JSON.
  - ASL integration and keyboard control in `asl-run`; `timer` console mode.

- Phase 1.9:
  - Game attachment through `/proc` (process_vm_readv, PE modules from maps, exit detection by start time).
  - A PE version-resource reader for `FileVersionInfo`.
  - The full ASL lifecycle (init, update, isLoading/gameTime, reset/split, start, on* events, exit, re-attach,
    version state switching, error recovery).
  - The `asl-run` console test mode and the `pe-version` command.

- Phase 1.8: Uhara `Settings.CreateFromXml`. It adds nested settings with defaults, labels, tooltips and parents,
  in document order, with paths relative to the LiveSplit base dir. `State` parsing is tolerant
  (true/false in any case, surrounding whitespace, 1/0, yes/no, on/off). Invalid entries are logged and skipped
  instead of silently aborting. DTDs and external entities are refused and there is a size limit. RE9112.asl and
  RE9.asl startup now complete (124 settings).
- `compile-asl --run` prints a settings summary.

- Phase 1.7: native Uhara 10 compatibility layer (`Asl/Uhara.cs`). `Assembly.Load(uhara10).CreateInstance("Main")`
  now yields a LinuxSplit implementation that sets `vars.Uhara` and `vars.Resolver`. It provides:
  - `Watch<T>`, `WatchString`, `Update` (old/current), `Uhara[name]`
  - `Read<T>`, `TryRead`, `ReadString`, `ReadBytes`, `Deref`
  - `ScanRel`, `Log`, `Is64Bit`

  Semantics follow static IL inspection of uhara10; the binary is never loaded or executed.
  `Settings.CreateFromXml` reports that it arrives in Phase 1.8.

- Phase 1.6: ASL C# compilation with Roslyn, reproducing LiveSplit's `ASLMethod`:
  - the same template and usings
  - Debug build with unsafe code allowed
  - the `return;` → `return null;` replacement
  - `#line` mapping, with columns mapped on the first body line too

  Compiler errors are reported at the script's line and column. `RE9112.asl` and `RE9.asl` compile with 0 errors.
- `src/LinuxSplit.Compat`: a LiveSplit API surface for scripts:
  - `LiveSplitState`, `TimerModel`, `Time` and layout/text components
  - `Log` and `MessageBox` (no GUI; it answers No/Cancel and logs the dialog)
  - ASL settings builder and reader
  - `ComponentUtil`: reads, `DeepPointer`, `MemoryWatcher`/`StringWatcher`/`MemoryWatcherList`,
    `SignatureScanner`, `SigScanTarget`

  Memory access goes through a read-only `IGameMemory`. Write, allocation and thread APIs compile but throw.
- Helper-assembly policy: `Assembly.Load/LoadFrom/LoadFile/UnsafeLoadFrom` calls in scripts are redirected at
  compile time. Helpers such as `uhara10` are identified from their metadata but never loaded.
- Isolated ASL host process (`asl-host`, JSON lines over pipes):
  - `no_new_privs` and core dumps disabled
  - a seccomp filter that denies `ptrace` and `process_vm_writev`
  - client timeouts that kill hung scripts
  - script stdout is kept away from the protocol
- `compile-asl [--base-dir] [--run <action>] [--summary] <file>...` command, and self-tests for the compiler,
  compatibility layer and host (run in CI).

- Phase 1.5: Uhara-compatible `ScanRel` (PE sections read from process memory, first match, sign-extended rel32;
  unreadable operands, wrap-around and malformed headers are errors) in `RelativeScan.cs`.
- Bounded string reads with LiveSplit `ReadString` semantics (exact-length read, UTF-8/UTF-16/ASCII/AutoDetect,
  NUL truncation, DeepPointer chains) in `MemoryStrings.cs`.
- ASL process-name matching: `state("re9")` finds `re9.exe` under Proton via argv[0]; `.exe` stripping and
  case-insensitivity as in LiveSplit.
- CLI commands `find-asl`, `scan-rel` and `read-string`; self-tests using guard-page buffers.

- ASL parser (`src/LinuxSplit.Probe/Asl/`, Phase 1.4): state declarations with process names, versions and typed
  descriptors; all 13 LiveSplit lifecycle actions; exact preservation of C# action bodies; C#-aware body scanning
  (regular/verbatim/interpolated/raw strings, char literals, comments, preprocessor lines); line/column diagnostics
  with stable codes; LiveSplit-compatible offset semantics.
- `parse-asl <file>...` command (parse and summarise only; nothing is executed).
- ASL parser self-tests (synthetic fixtures), run by `self-test` and CI.
- Documentation: ROADMAP.md, PROGRESS.md, CHANGELOG.md, THIRD_PARTY_NOTICES.md.

### Changed
- Uhara watcher failures now name the watcher and show where its pointer chain stops. `asl-run` rate-limits
  identical script errors and reports repeat counts and recovery. Semantics are unchanged: a failing watcher still
  aborts the update action, as in LiveSplit with Uhara 10.

- Documentation: RE9112.asl is the primary target (Nikoheart's latest working fix); RE9.asl is the original.

### Fixed
- With room for only one split row, the final split was shown instead of the current one (Splits and Subsplits).

- Responsive split lists did not apply to imported or older layouts (AutoFill was off for them) and were capped by the
  imported split count. AutoFill is now on for all layouts (schema 2 migration), the height alone decides the row
  count, and the window height is saved after resizing and on exit.

- Subsplits: the active section now expands automatically before and during a run; manual toggles reset when the run
  moves, so they no longer invert the newly active section.

- Long game/category titles overlapped the attempt counter, and long segment names were cut too early (right columns
  are now measured, and centred text fits the remaining space).

- Autosplitter installs in the same millisecond could collide on the version folder name.

- Autosplitter settings tree: nested settings were not shown or expandable (children were added to an unobserved
  list). All levels now appear, with Expand all / Collapse all, dimming of settings whose parent is off, tooltips,
  and expansion and scroll position kept on reload.

- Desktop crash "The stream is currently in use" when reloading autosplitter settings. Host requests are now
  serialised, a dedicated reader thread receives responses (no thread-pool starvation), and the GUI calls the host
  off the UI thread. UI handler exceptions are logged instead of terminating the app. Settings saves are
  synchronised, and atomic writes use unique temp files.
- With an empty LiveSplit directory, the directory is resolved from the `Components/` files a script references,
  missing files are reported clearly, and Uhara's settings XML is also found next to the script.

- Display-state gold flags covered golds from earlier attempts; they now cover the current attempt only.

- The ASL timer mirror applies the engine's acceptance rules, so commands the timer would refuse (a split at real
  time 0, automatic commands under manual override) no longer run onStart/onSplit/onReset.
- `asl-run` rate-limits identical log lines (e.g. RE9's faithful "Custom Setting Key doesn't exist").

- `asl-run` Ctrl+C: the script host ignores SIGINT, so the client can run exit/shutdown and stop cleanly instead of
  reporting an unexpected host exit.

- CI: the "Check SDK" step ran `dotnet --info`, which exits 1 on the CachyOS SDK because of missing workload
  manifests, so every run failed before building. It now uses `dotnet --version` and `dotnet --list-sdks`.

## 2026-11-30
- `e7b6ff0` Memory watchers with change detection and recovery.
- `33bc8a0` Memory signature scanning with wildcard support.
- `a75cc1d` Typed memory reading and pointer chain resolution.
- `a387a0d` Automated build pipeline.
- `d54f160` Initial Phase 0 prototype.
