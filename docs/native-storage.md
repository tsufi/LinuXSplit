# Splits library (SQLite) — experimental

LinuXSplit keeps your splits in **LiveSplit `.lss` files** by default, exactly like LiveSplit. As an **experimental,
early-development** option you can keep them in a **splits library** instead: one local database file with a **Game
Library** to browse every game and category you run.

> The library has been tested automatically (round trips, crash and corruption tests, real LiveSplit files), but not yet
> by players over a long time. Keep your `.lss` files and export important splits regularly. Nothing is converted or
> deleted for you.

![Game Library](screenshots/native-storage/game-library.png)

Screenshots: [Settings → Storage](screenshots/native-storage/settings-storage.png), [Run Analytics](screenshots/native-storage/run-analytics.png)
(virtual test session with example splits).

## Turning it on (or off)

- **Getting Started** asks once where to keep splits. `.lss` files are preselected.
- **Settings → Storage** switches at any time. Choosing the library shows a warning that you confirm first.

Switching changes where **new** splits are saved. Splits that are open stay where they are until you use
**Save Splits As…**. Switching back to `.lss` files never deletes the library; its entries can be exported.

## Where things are

| What | Where |
|---|---|
| Library database | `$XDG_DATA_HOME/linuxsplit/library.db` (normally `~/.local/share/linuxsplit/library.db`) |
| Library backups | `library-backups/` next to the database |
| Recovery of unsaved changes | `~/.config/linuxsplit/recovery-library.json` for library splits (only this session's changes); `recovery.lss` for `.lss` splits |

The database is a **local file**. Nothing is uploaded, there is no account and no telemetry. The file is **not
encrypted**: anyone who can read your home folder can read it, as with `.lss` files.

## Using the library

- **Save Splits** saves the splits in use to their library entry. New splits get a new entry.
- **Large histories.** Opening an entry does not read its segment history; it is read from the database when
  something needs it. Saving after an attempt writes only that attempt, however long the history is. After a reset,
  the generated comparisons (Average, Median, Best Split Times and so on) and the Sum of Best are calculated in the
  background. Until they are ready, they are shown as missing and the timer window says "Calculating comparisons…".
  Values from before the reset are never shown as current. The timer keeps timing exactly during the calculation.
- **Splits → Game Library…** lists every entry by game and category, with search, favourites and an archive. From
  here you can:
  - **Open** an entry in the timer.
  - **Import…** a `.lss` file. A preview shows what the file holds and whether the same file or the same splits are
    already in the library. Importing again creates a separate entry; histories are never merged. The file itself is
    not changed. Large files are read as a stream, with progress and **Cancel**. Cancelling adds nothing. After the
    import, the comparisons are calculated once, so the first open is quick.
  - **Export…** an entry as a LiveSplit `.lss` file. A complete export is written from one consistent state of the
    database, as a stream, to a temporary file. It replaces an existing file only when it is complete, and is checked
    afterwards. Cancelling or an error leaves an existing file as it was.
  - **Remove…** an entry from the library. The library is backed up first. Files outside the library are never
    touched.
- **Splits → Export LiveSplit Splits…** writes a `.lss` copy of the splits in use without changing where they are kept.
  With every option ticked the file is a complete, lossless copy. You can leave out the attempt history, the segment
  history, icons or autosplitter settings; the personal best, best segments and comparisons are always included.
- **Splits → Run Analytics…** (also in the Game Library) shows, from the recorded history only:
  - where attempts end;
  - segment statistics;
  - finished attempts that beat every earlier finished attempt;
  - attempts per day.

  Splits files do not record when a personal best was accepted, so Run Analytics does not invent that.
- **Automatic saving** (Settings → Comparisons & saving) works the same way: with it on, each recorded attempt is
  saved to the library entry. With it off, nothing is written until you save (the recovery copy protects you either
  way).

## Moving between `.lss` files and the library

Settings → Storage:

- **Import .lss files…** copies files into the library. Each import is checked by reading it back. Files already in the
  library (same contents) are skipped. The library is backed up first, and the files are never changed or deleted.
- **Export library to .lss files…** writes every entry as a `.lss` file into a folder you choose. Each file is checked by
  reading it back, and existing files are never overwritten (new names are used).

Round trips are lossless: a `.lss` file imported and exported again holds the same splits. A file written by LinuXSplit
comes back byte-for-byte identical. A file written by LiveSplit may differ only in formatting.

## Safety

- **Saving:** every save is one transaction. SQLite's write-ahead log is used with full synchronisation, so a finished
  save survives a crash or power loss, and an interrupted one leaves the previous version.
- **Incremental saving:** only what changed is written. After one more attempt, only that attempt's rows are added.
- **Unsaved changes after a crash:** library splits keep a small recovery journal of this session's changes. At the
  next start it is applied to the entry if the entry has not been saved since. Otherwise the library already holds
  newer data, and the journal is ignored.
- **Saving while you switch splits:** a save that was waiting when you opened other splits writes nothing. It never
  writes the new splits into the old entry or file.
- **Upgrades:** a library from an earlier LinuXSplit version is upgraded when it is first opened. A verified copy is
  made first (`library-backups/library@…@before-upgrade-v1.db`), and the upgrade happens in one step that either
  completes or changes nothing.
- **One writer:** if another LinuXSplit changed the same entry since you opened it, your save is refused (nothing is
  overwritten) and you are asked to reopen.
- **Damaged or unknown files:** a database that is damaged, belongs to another program, or comes from a newer
  LinuXSplit is reported and left exactly as it is. It is never replaced, "repaired" or emptied automatically.
- **Backups:**
  - automatically once a day when LinuXSplit starts with the library (newest 7 kept, adjustable);
  - before migrations, compacting and removals;
  - with **Back up now**.

  Backups use SQLite's online backup, so they are consistent while LinuXSplit runs. Manual backups are never removed
  automatically. Attempts are never deleted because they are old. A backup is refused, with a message, when the disk
  does not have room for it. Backups are not compressed (measurements: [development/performance.md](development/performance.md)).
- **Maintenance** (Settings → Storage):
  - **Check integrity** runs SQLite's integrity and foreign-key checks without changing anything.
  - **Compact…** returns unused space to the system, only when you ask for it, after a backup.

### Restoring a backup

Close LinuXSplit, then copy a file from `library-backups/` over `library.db`. First rename the current `library.db`
(with any `library.db-wal` and `library.db-shm` next to it) so you keep it.

## Limits of this early version

- **Experimental — Early Development.** `.lss` files remain the default. Nothing is migrated unless you ask.
- **Large histories** were tested with up to 25 million segment times (a 3.4 GB `.lss` file). That does not mean
  there is no limit: memory for the attempt list, background calculation time after each reset (about 2 minutes for
  5 million segment times, about 5 minutes for 25 million) and disk space all grow with the history.
  Measurements: [development/performance.md](development/performance.md).
- One computer only: there is no synchronisation between computers and no two-way sync with `.lss` files. Use Export
  and Import.
- The Game Library has no icons yet and no per-game settings.

See [known-limitations.md](known-limitations.md) and, for developers,
[development/storage-architecture.md](development/storage-architecture.md).
