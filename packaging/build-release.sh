#!/usr/bin/env bash
# Builds LinuXSplit release artifacts for Linux x64 (no publishing):
#   linuxsplit-<version>-linux-x64.tar.gz   portable package (self-contained; install.sh/uninstall.sh for this user)
#   linuxsplit-<version>-x86_64.AppDir/     AppImage directory; packed to .AppImage when appimagetool is available
#   PKGBUILD (Arch, from the portable package), SHA256SUMS, BUILD-INFO.json, SBOM (CycloneDX), RELEASE-NOTES.md
# Usage: packaging/build-release.sh [output-dir]   (run from anywhere; tests are run by CI before this step)
set -euo pipefail
repo=$(cd "$(dirname "$0")/.." && pwd)
out=${1:-$repo/artifacts}
export MSBuildEnableWorkloadResolver=false DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
commit=$(git -C "$repo" rev-parse HEAD 2>/dev/null || echo unknown)
version=$(sed -n 's:.*<VersionPrefix>\(.*\)</VersionPrefix>.*:\1:p' "$repo/Directory.Build.props")
suffix=$(sed -n 's:.*<VersionSuffix>\(.*\)</VersionSuffix>.*:\1:p' "$repo/Directory.Build.props")
[ -n "$suffix" ] && version="$version-$suffix"
name="linuxsplit-$version-linux-x64"
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
rm -rf "$out"
mkdir -p "$out"

echo "== Publishing LinuXSplit $version ($commit), self-contained linux-x64"
# LINUXSPLIT_PUBLISH_ARGS (optional): extra dotnet publish arguments, e.g. local package sources when nuget.org cannot
# be reached ("--source $HOME/.nuget/packages --source /path/to/feed"). Empty by default.
# shellcheck disable=SC2086
dotnet publish "$repo/src/LinuxSplit.Desktop" -c Release -r linux-x64 --self-contained true \
  -p:SourceRevisionId="$commit" -p:ContinuousIntegrationBuild=true -p:DebugType=none -p:GenerateDocumentationFile=false \
  -o "$work/app" -v q ${LINUXSPLIT_PUBLISH_ARGS:-}
# The probe's test-only files are not part of the application.
rm -f "$work/app/"*.pdb
# The developer probe's command-line tool is not shipped (its library is: the ASL compiler and runtime live there).
rm -f "$work/app/LinuxSplit.Probe" "$work/app/LinuxSplit.Probe.runtimeconfig.json" "$work/app/LinuxSplit.Probe.deps.json"
# .NET's optional LTTng tracing plugin needs liblttng-ust, which desktops rarely have; .NET runs normally without it.
rm -f "$work/app/libcoreclrtraceptprovider.so"
"$work/app/linuxsplit" --version | grep -q "$version" || { echo "version mismatch" >&2; exit 1; }

echo "== Portable package"
pkg="$work/$name"
mkdir -p "$pkg/share"
cp -a "$work/app" "$pkg/app"
cp "$repo/packaging/linux/install.sh" "$repo/packaging/linux/uninstall.sh" "$pkg/"
cp "$repo/packaging/linux/io.linuxsplit.LinuXSplit.desktop" "$repo/packaging/linux/io.linuxsplit.LinuXSplit.mime.xml" \
   "$repo/packaging/linux/io.linuxsplit.LinuXSplit.metainfo.xml" "$pkg/share/"
cp "$repo/src/LinuxSplit.Desktop/Assets/linuxsplit.png" "$pkg/share/io.linuxsplit.LinuXSplit.png"
cp "$repo/docs/branding/logo/linuxsplit-icon.svg" "$pkg/share/io.linuxsplit.LinuXSplit.svg"
cp "$repo/THIRD_PARTY_NOTICES.md" "$repo/CHANGELOG.md" "$pkg/"
cp "$repo/LICENSE" "$pkg/"
cp -r "$repo/licenses" "$pkg/licenses"
# Licence and notice files shipped inside the exact bundled package versions (from the NuGet cache).
python3 -I "$repo/packaging/collect-licenses.py" "$work/app/linuxsplit.deps.json" "${NUGET_PACKAGES:-$HOME/.nuget/packages}" "$pkg/licenses"
cp "$repo/packaging/linux/README-PORTABLE.md" "$pkg/README.md"
echo "$version" > "$pkg/VERSION"

echo "== Checking package contents for private data"
"$repo/packaging/check-contents.sh" "$pkg"

tar --sort=name --owner=0 --group=0 --numeric-owner --mtime="@$(git -C "$repo" log -1 --format=%ct 2>/dev/null || date +%s)" \
  -C "$work" -czf "$out/$name.tar.gz" "$name"

echo "== AppImage directory"
appdir="$out/linuxsplit-$version-x86_64.AppDir"
mkdir -p "$appdir/usr/lib/linuxsplit" "$appdir/usr/share/applications" "$appdir/usr/share/icons/hicolor/256x256/apps" "$appdir/usr/share/mime/packages" "$appdir/usr/share/metainfo"
cp -a "$work/app/." "$appdir/usr/lib/linuxsplit/"
cp "$repo/packaging/linux/io.linuxsplit.LinuXSplit.desktop" "$appdir/usr/share/applications/"
cp "$repo/packaging/linux/io.linuxsplit.LinuXSplit.desktop" "$appdir/io.linuxsplit.LinuXSplit.desktop"
cp "$repo/src/LinuxSplit.Desktop/Assets/linuxsplit.png" "$appdir/usr/share/icons/hicolor/256x256/apps/io.linuxsplit.LinuXSplit.png"
cp "$repo/src/LinuxSplit.Desktop/Assets/linuxsplit.png" "$appdir/io.linuxsplit.LinuXSplit.png"
cp "$repo/packaging/linux/io.linuxsplit.LinuXSplit.mime.xml" "$appdir/usr/share/mime/packages/io.linuxsplit.LinuXSplit.xml"
mkdir -p "$appdir/usr/share/licenses/linuxsplit"
cp "$repo/LICENSE" "$repo/THIRD_PARTY_NOTICES.md" "$appdir/usr/share/licenses/linuxsplit/"
cp -r "$pkg/licenses" "$appdir/usr/share/licenses/linuxsplit/third-party"
cp "$repo/packaging/linux/io.linuxsplit.LinuXSplit.metainfo.xml" "$appdir/usr/share/metainfo/"
cat > "$appdir/AppRun" <<'APPRUN'
#!/bin/sh
here=$(dirname "$(readlink -f "$0")")
exec "$here/usr/lib/linuxsplit/linuxsplit" "$@"
APPRUN
chmod +x "$appdir/AppRun"
"$repo/packaging/check-contents.sh" "$appdir"
# Pinned appimagetool and AppImage runtime (packaging/tools.lock), fetched into a user cache and verified every time.
. "$repo/packaging/tools.lock"
tools=${LINUXSPLIT_TOOLS:-$HOME/.cache/linuxsplit-build-tools}
mkdir -p "$tools"
fetch() { # url sha256 file
  [ -f "$3" ] || curl -fsSL --retry 3 -o "$3.part" "$1" && { [ -f "$3" ] || mv "$3.part" "$3"; }
  echo "$2  $3" | sha256sum -c --quiet - || { echo "checksum mismatch for $3" >&2; rm -f "$3"; exit 1; }
}
fetch "$APPIMAGETOOL_URL" "$APPIMAGETOOL_SHA256" "$tools/appimagetool-1.9.1-x86_64.AppImage"
fetch "$APPIMAGE_RUNTIME_URL" "$APPIMAGE_RUNTIME_SHA256" "$tools/runtime-20251108-x86_64"
chmod +x "$tools/appimagetool-1.9.1-x86_64.AppImage"
# APPIMAGE_EXTRACT_AND_RUN: packing needs no FUSE on the build machine. AppStream metadata is validated separately.
ARCH=x86_64 APPIMAGE_EXTRACT_AND_RUN=1 "$tools/appimagetool-1.9.1-x86_64.AppImage" --no-appstream --runtime-file "$tools/runtime-20251108-x86_64" \
  "$appdir" "$out/linuxsplit-$version-x86_64.AppImage" > "$work/appimagetool.log" 2>&1 || { cat "$work/appimagetool.log" >&2; exit 1; }
chmod +x "$out/linuxsplit-$version-x86_64.AppImage"
rm -rf "$appdir"

echo "== Source (GPL: corresponding source for these binaries, from the sanitized public export)"
if [ -f "$repo/packaging/export-public.py" ]; then  # private development repository: sanitized export
  python3 -I "$repo/packaging/export-public.py" "$work/source/linuxsplit-$version" > /dev/null
else  # the public repository is already sanitized: archive its committed tree
  mkdir -p "$work/source/linuxsplit-$version"
  git -C "$repo" archive --format=tar HEAD | tar -x -C "$work/source/linuxsplit-$version"
fi
tar --sort=name --owner=0 --group=0 --numeric-owner --mtime="@$(git -C "$repo" log -1 --format=%ct)" -C "$work/source" -czf "$out/linuxsplit-$version-source.tar.gz" "linuxsplit-$version"

echo "== Arch Linux PKGBUILD"
sha=$(sha256sum "$out/$name.tar.gz" | cut -d' ' -f1)
sed -e "s/@VERSION@/$version/g" -e "s/@PKGVER@/${version//-/}/g" -e "s/@SHA256@/$sha/g" "$repo/packaging/arch/PKGBUILD.in" > "$out/PKGBUILD"

echo "== Build information, SBOM, release notes"
python3 -I "$repo/packaging/release-metadata.py" --repo "$repo" --out "$out" --version "$version" --commit "$commit" --publish "$work/app"

"$repo/packaging/check-contents.sh" "$out" >/dev/null || { echo "release metadata contains private data" >&2; exit 1; }
shopt -s nullglob
(cd "$out" && sha256sum -- *.tar.gz *.AppImage PKGBUILD BUILD-INFO.json sbom.cdx.json RELEASE-NOTES.md > SHA256SUMS)
echo "== Done: $out"
ls -la "$out"
