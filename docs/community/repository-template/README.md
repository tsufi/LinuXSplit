# LinuXSplit community index (template)

> Template for a future community content repository. **No public index exists yet**; launching one needs the project
> owner's approval. Copy this folder into a new repository to start.

A community index is static files: `index.json` plus the packages and previews it lists, each with its exact size and
SHA-256 checksum. LinuXSplit users add the index's raw `index.json` URL under Community Content → Sources. No server,
account or tracking is involved, and LinuXSplit works fully without any index.

```
index.json                 the index (format: schema/index.schema.json, docs: index-format.md in LinuXSplit)
packages/<id>-<version>.<ext>   .lxsva visual autosplitters, theme .zip files, .layout.json layouts
previews/<id>-<n>.png      optional preview images (PNG, at most 2 MB and 4096×4096)
SUBMITTING.md              how to add or update content
MODERATION.md              review rules, licensing, removal
```

Examples of every content type: `docs/community/example-index/` in the LinuXSplit repository (a theme, a layout and a
visual autosplitter, with an index that validates).

## Validation
Every pull request runs `linuxsplit --community-validate .` (an index needs at least one entry to pass).
- It reads every entry exactly as an install would: URL policy, exact size and SHA-256, the type's own validator
  (`.lxsva` schema, rules and images; theme files and manifest; layout schema), compatibility, previews.
- It needs only a LinuXSplit release package; the workflow in `.forgejo/workflows/validate.yml` (or
  `.github/workflows/validate.yml`) downloads one, pinned by SHA-256.

Locally:
```sh
linuxsplit --community-hash packages/my-theme-1.1.0.zip   # size and sha256 for index.json
linuxsplit --community-validate .                         # must print "N valid entries, 0 problem(s)."
```

## Compatibility
- `requires.linuxsplit`: the oldest LinuXSplit version the content was tested with. Older versions list it as
  incompatible and never download it.
- `requires.format`: the content's format version (`.lxsva` format, theme API, layout schema).
- Entries of types a LinuXSplit version does not know are shown as incompatible, not as errors.

## Updates and removal
- **Update:** add the new package file (new file name with the version), and change `version`, `download.url`,
  `sha256` and `size`. Keep `id`. Users see "Update available"; installed copies are backed up before updating and
  can be rolled back.
- **Removal:** delete the entry, and the package after a grace period. Installed copies stay with users; LinuXSplit
  never deletes installed content because an index changed.
