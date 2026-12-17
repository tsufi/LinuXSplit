# Notes, goals, quick switching and sessions

These features keep LinuXSplit's own information about a set of splits: notes, goals and a profile. That information
is **never written into the splits** (`.lss` files or library entries) and never changes your records.

## Where it is kept
- One small file per set of splits in the configuration folder: `~/.config/linuxsplit/runs/<hash>.json`.
- `.lss` splits are identified by their full path and library splits by their library ID. When you use **Save Splits
  As…** or move splits into the library, the notes and goals are copied to the new place. If the new place already has
  notes and goals, they are kept and nothing is overwritten.
- A damaged file is renamed `….damaged-<date>`, reported in the log and left there. LinuXSplit starts with empty
  notes instead of overwriting it.
- New splits that have not been saved yet cannot have notes or goals. Save them first.

## Notes & Goals (Splits → Notes & Goals…)
- **Profile:** the timing method and comparison to select whenever these splits are opened. A comparison that no
  longer exists is reported in the log and left alone.
- **Notes:** one note for the run and one per segment (for routes, reminders or strategies).
- **Goals:** a target time for the whole run, the Sum of Best, or single segments (gold goals), in Real Time or Game
  Time. The progress list compares the goals with your current Personal Best, Sum of Best and best segments. It only
  reads them.
- **Changed segments:** notes and goals remember the segment's name and position. If you rename, remove or reorder
  segments, they follow a segment whose name is unique; otherwise the window shows which notes no longer match.

## Attempt notes (Splits → Run History)
Select an attempt, type a note under its splits and choose **Save note**. The note is saved immediately, is not part
of Apply/Cancel and does not mark the splits as changed. The Note column shows the first line. Search also finds
notes. Deleting an attempt does not delete its note; the note is hidden because the attempt no longer exists.

## Switch Splits (Splits → Switch Splits…)
A searchable list of favourite and recent library entries and recently used `.lss` files. It is only available while
the timer is stopped. Unsaved changes are handled exactly as with Open Splits.

## Session Summary (Splits → Session Summary…)
Today's attempts, finished runs, resets, Personal Bests, golds and playtime for the splits in use and for all games,
plus a table of earlier days. A day starts at the rollover time in Settings → Run statistics (default 06:00 local
time). On days when daylight saving time changes, the rollover still happens once, at the local wall-clock time.
Playtime is the sum of the times of finished and reset attempts (Real Time). It does not include time between
attempts.

## Hotkeys
New actions, unbound by default (Settings → Hotkeys): **Switch Splits**, **Game Library**, **Run History** and
**Run Analytics**. They open these windows. Switch Splits does nothing during an attempt.

## Diagnostics (Help → Diagnostics…)
A report to attach to a bug report: version, system, displays, audio, hotkeys, storage, autosplitter state and recent
log lines. Before it is shown, the report hides the following:
- access tokens and passwords from your settings (`<token>`);
- your home folder (`~`) and other absolute paths, which keep only their last part (`<path>/file.lss`);
- network addresses (IPv4 and IPv6), except loopback. They are shown only if you tick **Include network addresses**.

Read the report before you share it. **Copy** puts it on the clipboard; **Save…** writes it to a file. LinuXSplit
never sends it anywhere.

## Streamer privacy
- Settings shows access tokens masked, with Show/Hide.
- The timer window and browser displays show no file paths, tokens or addresses.
- Dialogs such as Open, Settings → Storage and the log do show paths. Use a window capture of the timer window rather
  than a full-screen capture when you stream.
- There is no separate "streamer mode" switch in this version.

## Recovery after a crash
- `.lss` splits: after every reset and at exit, unsaved splits are written to `recovery.lss`. At the next start, it is
  used if it is newer than the splits file.
- Library splits: a small recovery journal holds this session's unsaved changes. At the next start it is applied only
  if the library entry has not changed since then.
- **Not recovered:** an attempt that was still running when LinuXSplit crashed or the computer lost power. LiveSplit
  behaves the same way. Completed splits of that attempt are lost; the attempt counter is not increased.
- The log says when the previous session did not shut down cleanly.

## Moving your configuration
- **Configuration → Export…** writes a `.lxsconfig` file with your settings, layouts and hotkeys, without
  machine-specific values. Notes and goals are **not** included, because they are tied to splits paths on this
  computer. To move them, copy `~/.config/linuxsplit/runs/` along with splits stored at the same paths.
- To keep everything in one folder (for example on a USB stick), start LinuXSplit with `--config <folder>` and set
  `XDG_DATA_HOME` and `XDG_CACHE_HOME` to folders beside it. There is no automatic portable mode.
