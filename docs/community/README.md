# Community content

LinuXSplit can browse and install community **visual autosplitters** (`.lxsva`), **web themes** and **timer
layouts** from community indexes. This is optional and off by default. Everything else in LinuXSplit works
without it, offline and without an account.

- Using it: this page.
- Index format for maintainers: [index-format.md](index-format.md).
- Creating and submitting content: [authoring.md](authoring.md).
- Developing web themes: [../web-themes/DEVELOPING.md](../web-themes/DEVELOPING.md).

> There is **no official public LinuXSplit index yet**. Hosting, moderation and submission rules are decided before
> the public release (ROADMAP.md, Phase 12). Until then, use a local folder (for example
> `docs/community/example-index`) or an index someone you trust gives you.

## Using the Community Content window
Open it from the timer's right-click menu: **Community → Community Content…**

1. **Sources…** → add an index: an `https://` address of an `index.json`, or a local folder containing one.
   `http://` is only accepted for this computer.
2. **Refresh** downloads the indexes. Nothing is downloaded before you select it, and nothing about you is sent.
3. Search, and filter by type, game, category and state (installed, updates, not installed, incompatible).
4. Select an item to see its author, version, licence, games, compatibility, size, checksum, source and preview.
5. **Install** (or **Update to …**) downloads the package, checks its size and SHA-256 checksum, and validates it
   like a local import. You then see what will be installed and what it replaces, and you approve or cancel.
6. Updates back up the installed version first. **Roll back** restores the version before the last update.

What happens after installing:
- **Visual autosplitter**: added to Visual Autosplitters but **not activated**, and no capture starts. Choose a
  capture source, calibrate and select "Use for this game" when you are ready. Updates keep your calibration and
  capture settings.
- **Web theme**: available in Web Displays. It runs only in the display's sandboxed browser frame, with read-only
  timer data and no network access. A theme with the same name is replaced, with a backup made first.
- **Layout**: added to your layouts. It is not switched to automatically, and your own layouts are never
  overwritten: a layout with the same name is installed under a new name. Background image paths are removed.

Offline: the last downloaded index stays browsable, with a note saying it is a cached copy. Installed content
always keeps working.

## Trust and security limitations
- Community content is made by other people. LinuXSplit verifies that each download is exactly the file the index
  lists, and validates it (file types, paths, sizes, formats, image data). It **cannot** verify that the content
  works well, that the author is who they claim to be, or that the index itself is trustworthy: whoever controls
  the index controls the checksums. Only add indexes you trust.
- Installing never runs a program. Packages are declarative (rules, images, settings, web files). Web theme
  JavaScript runs only in the browser display, sandboxed, with read-only timer data and no network. It is never run
  by LinuXSplit itself.
- ASL and WASM autosplitters are not distributed through community indexes. They come from the LiveSplit
  autosplitter database, with its own approval step.
- Licences are shown as the index states them. Respect them when you modify or share content.
