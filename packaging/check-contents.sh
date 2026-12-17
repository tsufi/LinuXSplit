#!/usr/bin/env bash
# Fails if a package directory contains personal or development-only data: user configuration, tokens, splits,
# LAN addresses, internal infrastructure, home paths, test fixtures or source control files.
set -euo pipefail
dir=$1
bad=0
fail() { echo "PACKAGE CHECK FAILED: $1" >&2; bad=1; }
# Files that must never be shipped.
while IFS= read -r f; do fail "unexpected file $f"; done < <(find "$dir" \( -name '*.lss' -o -name 'settings.json' -o -name 'run-statistics.json' \
  -o -name 'community-installed.json' -o -name '*.lxsconfig' -o -name '.git' -o -name '*.pdb' -o -name 'session.lock' -o -name '*.log' \
  -o -path '*/layout-fixtures/*' -o -path '*/verification/*' -o -path '*/reference/*' \) -print)
# Text content that must never be shipped. Generic patterns here; personal ones (user names, project paths, internal
# hosts) go in packaging/private-patterns.txt, one extended regex per line (git-ignored, never committed).
patterns=('/home/[a-z]' '192\.168\.[0-9]+\.[0-9]+' '10\.[0-9]+\.[0-9]+\.[0-9]+:' '/mnt/[A-Za-z]' 'BEGIN (RSA |OPENSSH |EC )?PRIVATE KEY' '(control|read)Token": ?"[A-Za-z0-9_-]{8}')
private="$(dirname "$0")/private-patterns.txt"
if [ -f "$private" ]; then while IFS= read -r p; do [ -n "$p" ] && patterns+=("$p"); done < "$private"; fi
# The example addresses of the installed LAN guide (docs/lan-setup.md) are allowed; any other address still fails.
allowed=':192\.168\.1\.(0|50|100)$'
for p in "${patterns[@]}"; do
  hits=$(grep -rIoE --exclude='*.dll' "$p" "$dir" 2>/dev/null | grep -vE "$allowed" || true)
  if [ -n "$hits" ]; then fail "text matching '$p' in: $(echo "$hits" | cut -d: -f1 | sort -u | head -3 | tr '\n' ' ')"; fi
done
# LinuXSplit's own assemblies (deterministic builds map source paths to /_/) must not contain build paths.
if grep -rlaE '/home/[a-z][a-z0-9_-]*/|/mnt/[A-Za-z]' "$dir" --include='LinuxSplit*.dll' --include='linuxsplit.dll' >/dev/null 2>&1; then fail "build paths inside: $(grep -rlaE '/home/[a-z][a-z0-9_-]*/|/mnt/[A-Za-z]' "$dir" --include='LinuxSplit*.dll' --include='linuxsplit.dll' | head -3 | tr '\n' ' ')"; fi
[ $bad -eq 0 ] && echo "package check passed: $dir"
exit $bad
