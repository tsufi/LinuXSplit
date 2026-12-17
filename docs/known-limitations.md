# Known limitations (0.1.0-alpha.1)

- **Platforms:** Linux x64 only; Windows, macOS and Linux ARM64 are not supported yet (deferred; see
  docs/development/porting.md). Verified mainly on KDE Plasma 6 (Wayland via
  XWayland).
- **Security:** ASL scripts run isolated with restrictions, but this is not a complete sandbox; run trusted scripts
  only. Community indexes are trusted as a whole (no signatures).
- **OBS (open):** transparency over gameplay may look opaque in OBS; update rates and long-running CPU/GPU use in OBS
  are not verified.
- **Global hotkeys:** need the GlobalShortcuts portal on Wayland (KDE Plasma 6; other desktops vary). Plasma may change
  the keys. Windows hotkeys are not implemented.
- **Desktop:** mouse pass-through and window positions need X11 or XWayland; tray icons need StatusNotifierItem.
- **LiveSplit layouts:** MinimumMajorSplits,
  delta-coloured backgrounds outside the timers, the Detailed Timer's segment icon, per-counter
  keys (all counters share the Counter hotkeys) are not supported or approximated.
- **Settings from newer LinuXSplit versions** are kept at the top level of the settings, layouts, layout style and
  components; inside other sections (for example web displays) unknown settings are not kept.
- **Layout Editor:** colours are entered as hex values with a swatch; there is no visual colour picker (Avalonia's
  picker is a separate package and is not added for this). LiveSplit draws single-row information components 31 units
  high; LinuXSplit imports them 25 high (kept on purpose: the RE9 layouts look correct this way).
- **Text outlines** cost CPU: about 12 % of one core at 30 frames/s for a fully outlined layout on an i7-8700K.
- **Sound Effects:** play with pw-play, paplay or aplay through the system default or a chosen output; aplay cannot
  apply the volume (sounds play at full volume; the editor says so). LiveSplit's Windows device number is kept for
  export but not used. Formats are those the player reads (WAV, FLAC, Ogg; MP3 with
  recent libsndfile). Browser displays never play sounds.
- **Custom variables:** ASL scripts cannot set them (as in LiveSplit); WebAssembly autosplitters and the splits file can.
- **LiveSplit Server:** no splits editing or custom variables; legacy tools on other computers cannot authenticate and
  get read-only access.
- **Packaging:** GitHub pre-release packages only; no AUR, Flatpak or distribution packages yet. The AppImage needs FUSE (or its extract-and-run fallback) and
  does not add a menu entry by itself.
- **Run History:** tables have no horizontal scrolling; at the minimum window size some columns are cut off (widen
  the window). The tables are virtualized and only the visible rows are drawn. For a library run, the attempt list
  appears first and the per-attempt "reached" column is filled in by a background scan ("…" until known); for
  10 million stored rows the list appears in about 0.5 s and the full scan takes about 11 s. Saving a 300 MiB `.lss`
  takes about 1.2–1.6 s in the background; a library run saves only the new attempt.
- **Very large `.lss` files:** since DB-J, `.lss` files are read as a stream with safety limits instead of the
  former 64 MB limit:
  - DTDs and external entities are refused;
  - the file may be at most 8 GiB;
  - icons and raw elements (metadata, autosplitter settings) have size budgets;
  - each record may be at most 64 Ki characters;
  - at most 100,000 segments and 1,000 comparisons.

  A `.lss` file is still held in memory in full while it is open (LiveSplit does the same). For example, a 1.4 GB
  file with 10 million segment times used about 0.9 GB of memory to open, and every save rewrites the whole file
  (about 12 s for that file). For very long histories, the experimental splits library avoids both.
  Measurements: docs/development/performance.md.
- **Practice Mode:** practice times are Real Time only (no autosplitter, so no load removal); practice cannot be
  controlled through LiveSplit Server or the integration API; opening other splits ends practice
  (docs/practice-mode.md);

- **Splits library (experimental):**
  - Experimental — Early Development; `.lss` files remain the default;
  - after each reset, the generated comparisons (Average, Median, Worst, Balanced PB and the others; not the Personal
    Best or custom comparisons) are calculated again in the background, and are shown as missing until then
    ("Calculating comparisons…"). Measured: about 1 s for 19,000 history rows, about 1 s for 437,000 (since the
    2026-12-16 build, which reads the history once into memory when it holds at most 1.5 million rows), 2 minutes for
    5 million and about 5 minutes for 25 million (docs/development/performance.md);
  - memory while timing grows with the session's new entries (about 13 per reset in the soak test, roughly a hundred
    bytes each); it is released when the splits are opened again;
  - largest size tested: 25 million history rows. That is not a limit, but full passes such as the background
    comparisons and the import become impractical well before such sizes;
  - one computer only, with no sync between computers or with `.lss` files (use Export and Import);
  - no icons or per-game settings in the Game Library;
  - a `.lss` save that is killed (for example by a power cut) can leave its temporary file
    (`<name>.lss.tmp-<process>-<id>`) next to the file; the file itself is always a complete version;
  - not yet tested by players over a long time (docs/native-storage.md).
- **Context menu (found in Stage G.5, fixed in the Modern UI milestone):** at 125 % and 175 % display scaling, a
  nested submenu (Timing → Active Comparison) that opened under the mouse pointer closed with its parent. Fixed; the
  virtual-KWin test passes at those scales. Not yet checked on a real desktop (manual row L.42).
- **Appearance:** only the dark appearance exists; light and high-contrast modes are not available (deferred,
  docs/development/design-system.md). The application does not follow the desktop's light/dark setting.
- **Memory:** with a fully styled layout and web displays, LinuXSplit uses about 300–400 MiB resident memory; it
  rises during the first quarter of an hour (native drawing caches, memory the allocator keeps) and then stays flat
  (60-minute test, docs/development/performance.md). CPU and GPU use over long real sessions with OBS are not yet
  measured on real hardware (manual row L.39).
- **Background images:** a file replaced at the same path is shown within about a second (its folder is watched;
  saving or switching the layout also reloads images). On file systems without change notifications (some network
  or FUSE mounts) only saving or switching the layout reloads it.
- **LiveSplit features not yet available:** metadata editing, hotkey profiles, opening splits from a URL or speedrun.com, sharing and
  racing (docs/development/livesplit-parity.md).
- **Updates:** no update check (planned as opt-in; see docs/versioning.md).
- Earlier manual checks still open are listed in docs/MANUAL_TESTING_PHASE12.md, MANUAL_TESTING_LAYOUT_COMPAT.md,
  MANUAL_TESTING_PHASE13.md and MANUAL_TESTING_PHASE14.md.
