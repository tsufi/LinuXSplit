#!/bin/sh
# LinuXSplit portable package: install for the current user (no root). Re-running it upgrades in place.
# Installs to ~/.local/opt/linuxsplit, links ~/.local/bin/linuxsplit, and adds the launcher, icon and the .lxsva file
# type for this user. Your settings, splits and layouts (in ~/.config/linuxsplit and ~/.local/share/linuxsplit) are
# never touched. Nothing system-wide is changed; no firewall or security settings are modified.
set -eu
here=$(cd "$(dirname "$0")" && pwd)
data=${XDG_DATA_HOME:-$HOME/.local/share}
prefix=${LINUXSPLIT_PREFIX:-$HOME/.local/opt/linuxsplit}
bin=${LINUXSPLIT_BIN:-$HOME/.local/bin}
if [ ! -x "$here/app/linuxsplit" ]; then echo "app/linuxsplit not found next to install.sh" >&2; exit 1; fi
mkdir -p "$prefix" "$bin" "$data/applications" "$data/icons/hicolor/256x256/apps" "$data/icons/hicolor/scalable/apps" "$data/mime/packages" "$data/metainfo"
# Replace the program files only (an upgrade keeps no stale files; user data lives elsewhere).
rm -rf "$prefix.new"
cp -a "$here/app" "$prefix.new"
rm -rf "$prefix.old"
if [ -d "$prefix/app" ]; then mv "$prefix/app" "$prefix.old"; fi
mkdir -p "$prefix"
mv "$prefix.new" "$prefix/app"
rm -rf "$prefix.old"
cp "$here/VERSION" "$here/LICENSE" "$here/THIRD_PARTY_NOTICES.md" "$prefix/"
rm -rf "$prefix/licenses"; cp -r "$here/licenses" "$prefix/licenses"
cp "$here/uninstall.sh" "$prefix/uninstall.sh"
ln -sf "$prefix/app/linuxsplit" "$bin/linuxsplit"
sed "s|^Exec=linuxsplit|Exec=\"$prefix/app/linuxsplit\"|" "$here/share/io.linuxsplit.LinuXSplit.desktop" > "$data/applications/io.linuxsplit.LinuXSplit.desktop"
cp "$here/share/io.linuxsplit.LinuXSplit.png" "$data/icons/hicolor/256x256/apps/"
cp "$here/share/io.linuxsplit.LinuXSplit.svg" "$data/icons/hicolor/scalable/apps/"
cp "$here/share/io.linuxsplit.LinuXSplit.mime.xml" "$data/mime/packages/io.linuxsplit.LinuXSplit.xml"
cp "$here/share/io.linuxsplit.LinuXSplit.metainfo.xml" "$data/metainfo/"
command -v update-mime-database >/dev/null && update-mime-database "$data/mime" >/dev/null 2>&1 || true
command -v update-desktop-database >/dev/null && update-desktop-database "$data/applications" >/dev/null 2>&1 || true
command -v gtk-update-icon-cache >/dev/null && gtk-update-icon-cache -q -t "$data/icons/hicolor" >/dev/null 2>&1 || true
echo "LinuXSplit $(cat "$here/VERSION") installed to $prefix (command: $bin/linuxsplit)."
case ":$PATH:" in *":$bin:"*) ;; *) echo "Note: $bin is not in your PATH; start LinuXSplit from the application menu or add it." ;; esac
