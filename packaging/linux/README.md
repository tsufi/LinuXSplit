# Linux packaging assets (LinuXSplit)

Ready for packaging (Phase 14); nothing installs them yet. The binary and window class are `linuxsplit`
(`AssemblyName` of `src/LinuxSplit.Desktop`), matching `Exec=` and `StartupWMClass=` in the desktop entry.

| File | Install to |
|---|---|
| `icons/hicolor/**` | `/usr/share/icons/hicolor/` (keep the tree), then `gtk-update-icon-cache -f -t /usr/share/icons/hicolor` |
| `linuxsplit.desktop` | `/usr/share/applications/` |
| `linuxsplit-mime.xml` | `/usr/share/mime/packages/linuxsplit.xml`, then `update-mime-database /usr/share/mime` |

AppImage: put `linuxsplit.desktop` and `icons/hicolor/256x256/apps/linuxsplit.png` (as `linuxsplit.png`) at the
AppDir root.

MIME types: `application/x-linuxsplit-lxsva` (visual autosplitter packages, `.lxsva`) and
`application/x-linuxsplit-lxsconfig` (configuration packages, `.lxsconfig`).

Validate: `desktop-file-validate packaging/linux/linuxsplit.desktop`, `xmllint --noout packaging/linux/linuxsplit-mime.xml`.
