# Installation and removal

LinuXSplit release packages are self-contained: they include the .NET runtime and every library LinuXSplit needs, so
no .NET SDK or runtime must be installed. Nothing needs root to run, and no package changes firewall or security
settings.

> Packages are on the [Releases page](https://github.com/tsufi/LinuXSplit/releases) (0.1.0-alpha.1 is a testing
> pre-release). The same packages can be built locally with `packaging/build-release.sh`.

## Which package?
| Package | Best for | Installs |
|---|---|---|
| Portable `linuxsplit-<version>-linux-x64.tar.gz` | Any distribution; no root | For your user (`install.sh`), or run in place |
| AppImage `linuxsplit-<version>-x86_64.AppImage` | One file, any distribution (needs FUSE, or see the fallback) | Nothing (run it); optional desktop integration by your AppImage tools |
| Arch Linux `PKGBUILD` (`linuxsplit-bin`) | Arch, CachyOS, Manjaro, EndeavourOS | System-wide with pacman (`/opt/linuxsplit`) |

Verify downloads with the `SHA256SUMS` file: `sha256sum -c SHA256SUMS --ignore-missing`. Every release also has the
complete source code (`linuxsplit-<version>-source.tar.gz`), as the GPL requires.

## Portable package
```sh
tar -xzf linuxsplit-<version>-linux-x64.tar.gz
cd linuxsplit-<version>-linux-x64
./app/linuxsplit            # run without installing, or:
./install.sh                # install for your user: ~/.local/opt/linuxsplit, menu entry, icon, .lxsva file type
```
- **Upgrade:** run the new package's `install.sh`; the program files are replaced, your data is kept.
- **Remove:** `~/.local/opt/linuxsplit/uninstall.sh`. Your settings and splits are kept; `uninstall.sh --purge` also
  deletes them, after asking.

## AppImage
```sh
chmod +x linuxsplit-<version>-x86_64.AppImage
./linuxsplit-<version>-x86_64.AppImage
```
- **FUSE:** AppImages mount themselves with FUSE. The AppImage runtime is self-contained, so you only need the kernel's
  FUSE module (`/dev/fuse`) and `fusermount3` (package `fuse3` on most distributions; `fuse` on some). Desktop
  distributions usually have both.
- **Without FUSE** (containers, some minimal or locked-down systems), use one of:
  - `./linuxsplit-<version>-x86_64.AppImage --appimage-extract-and-run`, or `APPIMAGE_EXTRACT_AND_RUN=1 ./linuxsplit-…AppImage`;
  - `./linuxsplit-<version>-x86_64.AppImage --appimage-extract`, then run `squashfs-root/AppRun`.
- **Desktop integration** (menu entry, icon, `.lxsva` files) is not added by the AppImage itself. Use your AppImage
  tool (e.g. Gear Lever or AppImageLauncher), or the portable package's `install.sh`.
- **Remove it** by deleting the file. Your data stays in your home folder (see below).

## Arch Linux
Put `PKGBUILD` and the portable `tar.gz` in one folder and run `makepkg -si`. Remove with `sudo pacman -R linuxsplit-bin`.
(An AUR package may follow later; it is not submitted.)

## System libraries
Desktop distributions already have them: glibc, libstdc++, zlib, ICU, OpenSSL, fontconfig, FreeType, libpng, expat, and X11 client libraries
(libX11, libXext, libXi, libXrandr, libXcursor, libICE, libSM). LinuXSplit runs under X11 and, on Wayland desktops,
through XWayland.

Optional:
- `xdg-desktop-portal` with your desktop's backend (e.g. `xdg-desktop-portal-kde`): global hotkeys on Wayland and
  screen/window capture for visual autosplitters.
- GStreamer with PipeWire and V4L2 plugins (`gst-plugin-pipewire`, `gst-plugins-good`): capture for visual
  autosplitters (screens, windows, capture cards, webcams).

## Your data
| What | Where |
|---|---|
| Settings, splits, layouts, statistics, logs, backups | `~/.config/linuxsplit` |
| Installed autosplitters, visual autosplitters, web themes, caches | `~/.local/share/linuxsplit`, `~/.cache/linuxsplit` |

Upgrading never deletes these. Make a backup any time with the timer menu → Configuration → Export Configuration (tokens and
machine-specific paths are left out) or by copying the folders.

## Check an installation
```sh
linuxsplit --version       # version, commit, runtime
linuxsplit --smoke-test    # quick self-check with a temporary configuration (no window opens)
```
