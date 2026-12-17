# Submitting content

1. **Make the package** (LinuXSplit's authoring guide, docs/community/authoring.md):
   - visual autosplitters: Visual Autosplitters → Export…;
   - themes: a ZIP with `manifest.json` at the top;
   - layouts: a `.layout.json`.
2. **Add the files:** `packages/<id>-<version>.<ext>`, and optional `previews/*.png`.
3. **Get the size and checksum:** `linuxsplit --community-hash packages/<file>`.
4. **Add the entry to `index.json`:**
   - `id` (stable forever), `type`, `name`, `version`, `author`, `license`, `description`;
   - `games`, `categories`, `platforms`, `captureMethods`;
   - `requires`, `download`, `previews`, `homepage`, `issues`.
5. **Validate:** `linuxsplit --community-validate .` must report 0 problems. Install it once in LinuXSplit from your
   fork (Sources → add the folder or raw URL) and test it in a real run.
6. **Open a pull request** with:
   - the validation output;
   - what the content does;
   - the game, category and setup you tested it with (PC or console, capture method);
   - the licence;
   - the source of any images or fonts.
