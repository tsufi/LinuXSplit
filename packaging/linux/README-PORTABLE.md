# LinuXSplit portable package (Linux x64)

Self-contained: no .NET SDK or runtime needs to be installed.

- **Run without installing:** `./app/linuxsplit`
- **Install for your user** (application menu, icon, `.lxsva` file type; no root): `./install.sh`
- **Upgrade:** run the new package's `./install.sh`. Your data is kept.
- **Remove:** `~/.local/opt/linuxsplit/uninstall.sh` (add `--purge` to also delete your settings and splits; it asks first).
- **Check the build:** `./app/linuxsplit --version` and `./app/linuxsplit --smoke-test`

Your data lives in `~/.config/linuxsplit` (settings, splits, layouts, statistics, logs) and `~/.local/share/linuxsplit`
(autosplitters, visual autosplitters, themes). The program never changes firewall or system security settings.

System libraries used (present on desktop distributions): glibc, libstdc++, zlib, ICU, OpenSSL, fontconfig, FreeType, libpng, expat, X11 (libX11,
libXext, libXi, libXrandr, libXcursor, libICE, libSM). Optional: xdg-desktop-portal (Wayland global hotkeys and screen
capture) and GStreamer with PipeWire/V4L2 plugins (visual autosplitter capture).

Documentation: docs/installation.md and docs/quick-start.md in the source repository.
