# Quick start

1. **Start LinuXSplit.** A new configuration opens **Getting Started**: optional cards for importing your LiveSplit
   files, choosing an autosplitter, hotkeys, OBS and backups. Close it any time; it is in the timer menu
   (right-click the timer) → Help → Getting Started.
2. **Time a run right away.** Space starts and splits, R resets, U undoes, K skips, P pauses (in-window hotkeys,
   Settings → Hotkeys).
3. **Bring your LiveSplit files.**
   - Splits: timer menu → Splits → Open Splits… (`.lss`; PBs, golds, history and comparisons are kept).
     Edit them with Splits → Edit Splits… ([splits-editor.md](splits-editor.md)).
   - Layout: timer menu → Layout → Open Layout… (`.lsl`). The import report lists anything approximated.
   - Details: [livesplit-migration.md](livesplit-migration.md).
4. **Choose how splits happen.** Timer menu → Autosplitter Mode…:
   - **Automatic** picks a compatible autosplitter for the game;
   - **Legacy ASL** runs LiveSplit `.asl` scripts unmodified in an isolated process;
   - **WebAssembly** runs sandboxed `.wasm` autosplitters;
   - **Visual** recognises the game picture (built in the Visual Autosplitter Builder; capture needs your permission);
   - **Manual** uses hotkeys only.

   Find scripts with Autosplitter Database…; downloaded scripts are used only after you approve them.
   See [autosplitters.md](autosplitters.md).
5. **Global hotkeys** (work while the game has focus): Settings → Hotkeys → Use global hotkeys. KDE Plasma asks
   once. Defaults: NumPad1 split, NumPad3 reset, NumPad8 undo, NumPad2 skip. See [desktop-integration.md](desktop-integration.md).
6. **OBS:** timer menu → Streaming & Integrations → Web Displays (OBS)… → Start, add a display, copy its URL into an OBS Browser Source. For a second
   streaming PC see [obs-setup.md](obs-setup.md).
7. **Layouts:** timer menu → Layout → Layout Editor… (live preview; Cancel restores). Layouts & Backups… keeps versions.
8. **Community content** (optional): timer menu → Community → Community Content… → Sources… → add an index you trust.
9. **Back up:** timer menu → Configuration → Export Configuration… (settings, layouts, hotkeys; no tokens or machine paths).

Problems: [troubleshooting.md](troubleshooting.md) and the log at `~/.config/linuxsplit/logs/linuxsplit.log`.
