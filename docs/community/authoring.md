# Creating and submitting community content

This guide is for people who make visual autosplitters, web themes or layouts and want to share them through a
community index ([index-format.md](index-format.md)).

> There is no official public index or submission process yet. The rules below are the planned process and apply
> to any index you run yourself. Nothing is published by LinuXSplit on your behalf.

## 1. Make the package

### Visual autosplitter (`.lxsva`)
1. Build and test it in **Visual Autosplitters** → **Open builder** (dry run, then a real run).
2. In the Profile Manager, select **Export…**. Fill in name, author, version, description and licence. The preview
   shows exactly what is shared. Calibration, capture devices, recordings, private paths and unused images are
   never included.
3. The result is one `.lxsva` file. Format details: [../lxsva-format.md](../lxsva-format.md).

Keep the package ID: export updates from the same autosplitter, so that users' installed copies update in place and
keep their calibration.

### Web theme (`.zip`)
A ZIP containing `manifest.json`, an HTML entry file, and CSS, JavaScript, images, fonts and sounds. See
[../web-themes/DEVELOPING.md](../web-themes/DEVELOPING.md) and the example in
[../web-themes/example](../web-themes/example). Zip the **contents** of the theme folder: `manifest.json` must be
at the top level of the ZIP.

### Timer layout (`.layout.json`)
A LinuXSplit layout file, as stored in the configuration folder's `layouts/` (Layout Editor → save). Rules:
- Background images are not supported in community layouts: absolute image paths are removed on install.
- Use fonts that exist on most systems, or the bundled "JetBrains Mono".
- The layout name inside the file is ignored. It is installed under the index entry's `name`, and never
  overwrites a user's own layout of the same name.

## 2. Versioning and compatibility
- Use `MAJOR.MINOR.PATCH` versions. Increase the version for every change you publish; a changed file with the
  same version is never offered as an update.
- Set the same version in the package (export dialog or theme `manifest.json`) and in the index entry.
- Keep the entry `id` (and, for visual autosplitters, the package ID) forever.
- Set `requires.linuxsplit` to the oldest LinuXSplit version you tested with, if the content needs a recent feature.
  Set `requires.format` if the package uses a newer format version than 1.
- Prefer new file names per version (`my-theme-1.1.0.zip`). Caches and checksums then never get confused.

## 3. Licensing requirements
- Every entry must state a licence (`license`). Prefer an SPDX identifier. Creative Commons licences
  (`CC-BY-4.0`, `CC0-1.0`) suit images and autosplitters; `MIT` or `Apache-2.0` suit theme code.
- You must have the right to share everything in the package:
  - Reference images and previews: screenshots of games are usually acceptable as small reference crops. Do not
    include large copyrighted artwork, logos you have no right to use, or anything from paid assets.
  - Fonts: only fonts whose licence allows redistribution (for example SIL OFL). Include the licence file in the
    theme.
  - Sounds and images in themes: your own work, or files under a licence that allows redistribution, with
    attribution where required.
- Modified versions of someone else's content must keep their attribution and follow their licence.

## 4. Add the entry and validate
1. Put the package (and optional PNG previews) next to your `index.json`, for example in `packages/` and
   `previews/`.
2. Get the size and checksum:
   ```
   dotnet run --project src/LinuxSplit.Probe -c Release -- community-hash packages/my-theme-1.1.0.zip
   → { "sha256": "…", "size": 12345 }
   ```
3. Add or update the entry (see [index-format.md](index-format.md)).
4. Validate the whole index exactly as LinuXSplit will install it. Every file is downloaded or read, checksums are
   compared, and each package goes through its type's validator, using throw-away storage:
   ```
   dotnet run --project src/LinuxSplit.Probe -c Release -- community-validate path/to/index-folder
   dotnet run --project src/LinuxSplit.Probe -c Release -- community-validate https://example.org/lxs/index.json
   ```
   It exits with 0 and prints `N valid entries, 0 problem(s).` when everything is fine.
5. Test the real thing: add the folder in **Community Content → Sources…**, select **Refresh**, install, and check
   the content works.

## 5. Submitting (planned process)
For an index hosted in a Git repository:
1. Fork the index repository and add your files and entry in a branch.
2. Run `community-validate` and include its output in the pull request.
3. Describe what the content does, which game and setup you tested it with, and the licence.
4. Maintainers review it and merge it. The index is then served as static files.

Planned review rules, to be finalised before a public index exists:
- Declarative content only: no executables, scripts outside web themes, or obfuscated theme code.
- Web themes must not try to escape the sandbox, track users, or load remote resources (the sandbox blocks
  network access anyway).
- Accurate metadata: game, category, setup and licence.
- No personal data in packages (paths, user names, capture-device IDs, recordings).
- Updates from the original author, or with their permission; forks need a new `id` and name.
- Content can be removed for licence problems, misleading metadata or abuse.
- Compatibility problems are reported through the entry's `issues` link.
