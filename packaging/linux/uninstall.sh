#!/bin/sh
# Removes the LinuXSplit program installed by install.sh for this user.
# Your settings, splits, layouts and statistics are kept unless you pass --purge (asks first).
set -eu
data=${XDG_DATA_HOME:-$HOME/.local/share}
config=${XDG_CONFIG_HOME:-$HOME/.config}
prefix=${LINUXSPLIT_PREFIX:-$HOME/.local/opt/linuxsplit}
bin=${LINUXSPLIT_BIN:-$HOME/.local/bin}
[ -L "$bin/linuxsplit" ] && rm -f "$bin/linuxsplit"
rm -f "$data/applications/io.linuxsplit.LinuXSplit.desktop" "$data/icons/hicolor/256x256/apps/io.linuxsplit.LinuXSplit.png" \
      "$data/icons/hicolor/scalable/apps/io.linuxsplit.LinuXSplit.svg" "$data/mime/packages/io.linuxsplit.LinuXSplit.xml" \
      "$data/metainfo/io.linuxsplit.LinuXSplit.metainfo.xml"
command -v update-mime-database >/dev/null && update-mime-database "$data/mime" >/dev/null 2>&1 || true
command -v update-desktop-database >/dev/null && update-desktop-database "$data/applications" >/dev/null 2>&1 || true
case "$prefix" in */linuxsplit) rm -rf "$prefix" ;; *) echo "Not removing unexpected prefix $prefix" >&2 ;; esac
echo "LinuXSplit removed. Your data is kept in $config/linuxsplit and $data/linuxsplit."
if [ "${1:-}" = "--purge" ]; then
  printf "Also delete your settings, splits, layouts and statistics in %s? [y/N] " "$config/linuxsplit"
  read -r answer
  if [ "$answer" = "y" ] || [ "$answer" = "Y" ]; then rm -rf "$config/linuxsplit"; echo "Deleted."; fi
fi
