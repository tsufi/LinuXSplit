# Versioning, upgrades and updates

## Versions
- One version for the application and every package: `Directory.Build.props` (`VersionPrefix` + `VersionSuffix`).
  `linuxsplit --version`, logs, BUILD-INFO.json and package names use it.
- Format: `MAJOR.MINOR.PATCH[-PRERELEASE]` (Semantic Versioning).
- **Pre-releases:**
  - `-alpha.N`: features may change; for testers. The current version is `0.1.0-alpha.1`.
  - `-beta.N`: feature-complete for the release; fixes only.
  - `-rc.N`: release candidate; ships unchanged unless a blocker is found.
  - No suffix: stable.
- Arch packages turn the hyphen into nothing (`0.1.0alpha.1`); pacman orders alpha < beta < rc < stable.
- **No stable version has been declared.** Choosing the first public version (and its stability) needs approval.

## Configuration compatibility
- **Data formats are versioned:** settings (`schemaVersion`), layouts (`schemaVersion`), visual autosplitters
  (`.lxsva` format), themes (`lxsTheme`), community indexes (`lxsCommunityIndex`), integration API (`v`) and display
  protocol (`v`).
- **Migration policy:**
  - Newer versions read older files and migrate them on load. Layouts and settings are backed up before
    overwriting.
  - Added fields keep the format version.
  - A changed meaning raises it, and the old version refuses the newer file with a clear message instead of
    misreading it.
- **Upgrades:** install the new package; data in `~/.config/linuxsplit` and `~/.local/share/linuxsplit` is kept and
  migrated as needed.
- **Downgrades:** files written by a newer version may be refused by an older one if their format version rose.
  Export the configuration before trying an older version; Layouts & Backups keeps earlier layout versions.

## Update checking (planned, not implemented)
**Status (2026-12-16):** not built. This version contains no update-check code, no feed address and no network request
for updates. Nothing is checked or sent. The design below is reviewed but waits for an owner decision on the feed's
public URL and signing key.

Design for a future, **opt-in** update check:
- **Off by default.** Settings → General gets "Check for updates" with the feed address shown.
- **When on, at most once a day,** it fetches a small static JSON feed over https (version, release date, release
  notes URL, SHA-256 of each package). No user data or identifiers are sent.
- **It only informs:** "Version X is available" with a link. LinuXSplit never downloads, installs or runs an update
  by itself. Package managers (pacman, AppImage tools) stay in charge of updates.
- **Offline:** stays silent.
- **Structure when built:**
  - a feed reader with no state, given the feed bytes. It parses with size limits, checks the feed's detached
    signature against a key built into the package, and compares versions by SemVer 2.0 precedence. Pre-release
    versions are offered only to users who are already on a pre-release;
  - a scheduler that stores only the time of the last check in settings;
  - a status line in Settings and About. No pop-up while a timer is running.
- **Privacy:** the request carries a generic User-Agent (`LinuXSplit/<version>`) and no cookies, IDs, settings, game
  names or hardware details. The feed host sees only the IP address, as with any download.
- **Testing:** the feed reader is tested with local files: valid, unsigned, tampered, oversized, older, newer and
  pre-release feeds. There is no network in tests.
