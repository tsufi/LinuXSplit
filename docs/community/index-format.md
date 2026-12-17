# Community index format (version 1)

A community index is **one static JSON file**, plus the package and preview files it lists. Any static file
host can serve it (for example a Git repository with raw file URLs, or a web server), and a local folder works
too. No backend, account or API is needed. LinuXSplit only downloads an index when the user selects **Refresh**,
and keeps the last valid copy for offline browsing.

Example: [`example-index/index.json`](example-index/index.json), with its `packages/` and `previews/`.

## File

```json
{
  "lxsCommunityIndex": 1,
  "name": "My community index",
  "description": "Visual autosplitters and themes for my game's community.",
  "updated": "2026-12-02T00:00:00Z",
  "entries": [ … ]
}
```

| Field | Required | Meaning |
|---|---|---|
| `lxsCommunityIndex` | yes | Format version, an integer. LinuXSplit refuses indexes with a newer format and asks the user to update. |
| `name` | no | Shown in the browser (at most 80 characters). |
| `description` | no | At most 1000 characters. |
| `updated` | no | ISO 8601 date and time. |
| `entries` | yes | At most 5000 entries. The whole file may be at most 4 MiB. |

## Entry

```json
{
  "id": "demo-visual",
  "type": "lxsva",
  "name": "Demo visual",
  "version": "1.0.0",
  "author": "Runner A",
  "license": "CC-BY-4.0",
  "description": "Starts when the logo appears.",
  "setup": "Capture the game window; calibrate once.",
  "games": ["Demo Game"],
  "categories": ["Any%"],
  "platforms": ["PC"],
  "captureMethods": ["window", "capture card"],
  "tags": ["loads"],
  "requires": { "linuxsplit": "0.1.0", "format": 1 },
  "download": { "url": "packages/demo-visual-1.0.0.lxsva", "sha256": "…64 hex…", "size": 2126 },
  "previews": [ { "url": "previews/demo-visual-logo.png", "sha256": "…", "size": 228 } ],
  "homepage": "https://example.org/demo-visual",
  "issues": "https://example.org/demo-visual/issues",
  "published": "2026-12-02"
}
```

| Field | Required | Rules |
|---|---|---|
| `id` | yes | Stable identifier, unique in the index: 2–64 characters of `a-z`, `0-9` and `-`, starting with a letter or digit. **Never change it**: installed copies and updates are tracked by it. |
| `type` | yes | `lxsva` (visual autosplitter), `theme` (web theme) or `layout` (timer layout). Other types are shown as incompatible ("may need a newer LinuXSplit"), so future types do not break older versions. |
| `name` | yes | At most 80 characters. |
| `version` | yes | Like `1.2.0`: up to 20 characters of letters, digits, `.`, `+` and `-`. Compared numerically part by part (`1.10.0` > `1.9`). It should match the version inside the package. |
| `license` | yes | The licence of the content, preferably an SPDX identifier (`MIT`, `CC-BY-4.0`, `CC0-1.0`, …). |
| `author`, `description`, `setup` | no | Up to 80, 2000 and 2000 characters. |
| `games`, `categories`, `platforms`, `captureMethods`, `tags` | no | Lists of short strings (up to 30 items of up to 100 characters each). Games and categories drive the filters. Game names are matched ignoring case and punctuation. |
| `requires.linuxsplit` | no | Minimum LinuXSplit version. Older versions show the entry as incompatible and never download it. |
| `requires.format` | no (1) | Content format version: the `.lxsva` format version, the theme API version, or the layout schema version. |
| `download` | yes | `url`, `sha256` (64 lowercase hexadecimal characters) and `size` (exact size in bytes). |
| `previews` | no | Up to 4 PNG images, each with `url`, `sha256` and `size`: at most 2 MiB and 4096×4096 pixels. |
| `homepage`, `issues` | no | `https://` links, opened only when the user clicks them. Use `issues` for compatibility problem reports. |
| `published` | no | ISO 8601 date. |

Text is trimmed, control characters are removed, and overlong values are cut. An invalid entry is skipped with a
warning (shown in the browser), and the rest of the index still loads. Unknown fields are ignored, so they can be
added in later versions without a format change.

## URLs and download policy
- URLs may be relative to the index file (recommended) or absolute.
- Remote indexes may only use `https://` URLs. Plain `http://` is accepted only for `localhost`, `127.0.0.1` and
  `::1` (local mirrors and testing). URLs with user names or passwords are refused. Every redirect is checked
  again.
- A local index (a folder or an `index.json` path) may use local files only **inside its own folder**. A remote
  index can never point to a local file.
- Every download must match the listed `size` and `sha256` exactly. Otherwise nothing is installed and the file is
  deleted.
- Size limits per type: visual autosplitters 64 MiB, themes 20 MiB, layouts 1 MiB. They are checked before and
  during download.

## Compatibility and versioning rules
- **Index format.** Adding optional fields keeps format 1. Removing or changing the meaning of fields needs format
  2. Older LinuXSplit versions then refuse the index with a clear message instead of misreading it.
- **Entries.** Publishing a new version means changing `version`, `download` (new file name recommended, e.g.
  `name-1.1.0.lxsva`) and the checksum. Keep the `id`. Users then see **Update available**. A lower version than
  the installed one shows **Installed (newer)**, and installing it is offered as "Install older version".
- **Requirements.** Set `requires.linuxsplit` when content needs a feature added in that version, and
  `requires.format` when the package uses a newer format version.

## States in the browser
| State | Meaning |
|---|---|
| Available | Not installed from this index. |
| Installed | The installed version equals the index version. |
| Update available | The index has a newer version. |
| Installed (newer) | The installed version is newer than the index's. |
| Incompatible | Unknown type, needs a newer LinuXSplit or format, or is larger than allowed. It is never downloaded. |

Installed items are tracked in `community-installed.json` in the LinuXSplit configuration folder, by index and
`id`. An item deleted locally counts as not installed again.
