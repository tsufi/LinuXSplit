# `.lxsva` package format (version 1)

A `.lxsva` file (**L**inu**X**Split **V**isual **A**utosplitter) holds one complete visual autosplitter, so it can
be shared without copying images, rules or settings by hand. It is a ZIP archive of the same files a visual
autosplitter uses on disk (see [visual-autosplitters.md](visual-autosplitters.md)), with nothing machine-specific in it.

The MIME type is `application/x-linuxsplit-lxsva` (`packaging/linux/linuxsplit-mime.xml`). The official Split Ring
file icons are in `packaging/linux/icons/hicolor/*/mimetypes/`.

## Contents

| Entry | Required | Content |
|---|---|---|
| `manifest.json` | yes | `format` = `linuxsplit-visual-autosplitter` and `formatVersion` = `1`; `id`; `packageId` (stable across versions); `version` = `packageVersion`; `name`, `game`, `category`, `platform`, `setup`, `setupNotes`; `description`, `author`, `license`, `attribution`; `compatiblePlatforms`; `capture` (base resolution, aspect ratio, preferred source); `assets[]` (`id`, `name`, `file`, `width`, `height`, `sha256`) |
| `rules.json` | yes | recognition rules (see the builder documentation) |
| `settings.json` | no | portable defaults: detection rate, analysis width, options |
| `README.md` | no | generated description and setup steps |
| `references/<file>.png` | per asset | every image a rule uses (references and masks), byte-for-byte |

No other entry is allowed. Packages are **declarative**: they contain no scripts, programs or libraries, and
LinuXSplit never executes anything from them.

### Never included

- `local/`: calibration, saved calibrations, capture source (device paths, recordings, portal tokens), capture
  permission, the user's rule on/off overrides.
- Images no rule uses (for example private screenshots in the library), backups, undo history.
- Absolute paths, user names and any other personal data.

The export preview lists exactly what is included and what is left out before anything is written.

## Export

Visual Autosplitters → select an autosplitter → **Export…**:

1. LinuXSplit validates the autosplitter and refuses to export with missing or damaged images, rule errors, or no
   rules.
2. Confirm the name, author, version, licence and description, and check the "Included" and "Not included" lists.
3. Choose where to save the file.

The first export assigns a stable `packageId`, which later exports keep, so other people can update. When you build
on someone else's autosplitter, `attribution` keeps the original author.

## Import

**Import…**, dropping a `.lxsva` file on the Visual Autosplitters window, or opening the file with LinuXSplit
(`linuxsplit path/to/file.lxsva`).

1. The package is fully validated before anything is written.
2. A preview shows the name, author, version, licence, game, setup, made-for resolution, contents and README. It also
   shows whether this package is already installed, and whether the installed version is the same, older or newer.
3. Choose one of:
   - **Install** / **Install as a separate copy**: a new autosplitter with its own ID.
   - **Update '<name>'** (only for an installed autosplitter from the same package; asks for confirmation): the
     installed version is backed up, then its rules and images are replaced in one step. This computer's calibration,
     capture source and rule overrides are kept. Older versions can also be installed this way (rollback), with a
     warning.

Importing **never activates** anything: a new copy has no capture source and no capture permission. Choose a source
in the builder and **Use for this game** when ready. Other autosplitters for the same game are listed but never
changed.

## Validation (imported packages are untrusted)

Rejected with a clear message, and with nothing written:

- **Archive-level problems:**
  - entry names with `..`, absolute paths, backslashes, drive letters or control characters;
  - symbolic links or non-regular files;
  - duplicate entries (case-insensitive);
  - any entry not in the table above (scripts, `.exe`, `.so`, `local/…`).
- **Size limits:**
  - archives over 64 MiB;
  - more than 1000 entries;
  - more than 256 MiB unpacked;
  - an entry over 20 MiB;
  - suspicious compression ratios. Sizes are enforced while decompressing, so a ZIP bomb stops at the limit.
- **Content problems:**
  - invalid JSON, an unknown format, a newer `formatVersion`, or a missing or invalid `packageId`;
  - rule errors (the same validation as the editor, including impossible or contradictory rules);
  - missing images, images not listed in the manifest, non-PNG or damaged images, images over 4096×4096, and
    checksum mismatches.

Installation writes into a staging directory and swaps it in. If anything fails, the staging directory is removed and
existing autosplitters are untouched. An interrupted swap is repaired on the next start.

## File association

The desktop file declares the MIME type, but LinuXSplit does not register it system-wide. To associate `.lxsva` files
for your user only:

```sh
xdg-mime install --mode user packaging/linux/linuxsplit-mime.xml
cp -r packaging/linux/icons/hicolor ~/.local/share/icons/
cp packaging/linux/linuxsplit.desktop ~/.local/share/applications/   # adjust Exec= to your linuxsplit path
update-desktop-database ~/.local/share/applications
```
