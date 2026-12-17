#!/usr/bin/env python3
"""Writes BUILD-INFO.json, sbom.cdx.json (CycloneDX 1.5) and RELEASE-NOTES.md for a LinuXSplit release build.

Standard library only. Inputs: the repository (CHANGELOG.md, Directory.Build.props) and the publish folder
(linuxsplit.deps.json lists every managed package; native libraries are listed from the folder).
"""
import argparse
import datetime
import hashlib
import json
import os
import re
import subprocess

parser = argparse.ArgumentParser()
for arg in ("--repo", "--out", "--version", "--commit", "--publish"):
    parser.add_argument(arg, required=True)
a = parser.parse_args()


def run(*cmd):
    try:
        return subprocess.run(cmd, capture_output=True, text=True, timeout=30, env={**os.environ, "MSBuildEnableWorkloadResolver": "false"}).stdout.strip()
    except (OSError, subprocess.TimeoutExpired):
        return ""


commit_time = run("git", "-C", a.repo, "log", "-1", "--format=%cI") or datetime.datetime.now(datetime.timezone.utc).isoformat()
deps = json.load(open(os.path.join(a.publish, "linuxsplit.deps.json"), encoding="utf-8"))
packages = []
for key, info in sorted(deps.get("libraries", {}).items()):
    name, _, version = key.partition("/")
    if info.get("type") in ("package", "runtimepack"):
        packages.append((name, version))
runtime = next((v for n, v in packages if n.lower().startswith("runtimepack.microsoft.netcore.app")), "")
natives = sorted(f for f in os.listdir(a.publish) if f.endswith(".so"))

info = {
    "name": "LinuXSplit",
    "version": a.version,
    "commit": a.commit,
    "commitTime": commit_time,
    "target": "linux-x64, self-contained",
    "dotnetSdk": run("dotnet", "--version"),
    "dotnetRuntime": runtime,
    "managedPackages": len(packages),
    "nativeLibraries": natives,
}
json.dump(info, open(os.path.join(a.out, "BUILD-INFO.json"), "w", encoding="utf-8"), indent=2)


def sha256(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


components = [{"type": "library", "name": n, "version": v, "purl": f"pkg:nuget/{n}@{v}"} for n, v in packages]
components += [{"type": "file", "name": f, "hashes": [{"alg": "SHA-256", "content": sha256(os.path.join(a.publish, f))}]} for f in natives]
sbom = {
    "bomFormat": "CycloneDX", "specVersion": "1.5", "version": 1,
    "metadata": {"timestamp": commit_time, "component": {"type": "application", "name": "LinuXSplit", "version": a.version}},
    "components": components,
}
json.dump(sbom, open(os.path.join(a.out, "sbom.cdx.json"), "w", encoding="utf-8"), indent=2)

changelog = open(os.path.join(a.repo, "CHANGELOG.md"), encoding="utf-8").read()
match = re.search(r"^## (?:\[?" + re.escape(a.version) + r"\]?|Unreleased)\b.*?$(.*?)(?=^## |\Z)", changelog, re.S | re.M)
notes = match.group(1).strip() if match else "See CHANGELOG.md."
with open(os.path.join(a.out, "RELEASE-NOTES.md"), "w", encoding="utf-8") as f:
    summary = os.path.join(a.repo, "docs", "release", f"notes-{a.version}.md")
    f.write(f"# LinuXSplit {a.version}\n\nPre-release build from commit {a.commit[:12]} ({commit_time}).\n\n")
    if os.path.exists(summary):  # curated summary for this version, then the full changelog
        f.write(open(summary, encoding="utf-8").read().strip() + "\n\n## Full changelog\n\n")
    else:
        f.write("Packages: portable tar.gz (install.sh / uninstall.sh), AppImage, Arch PKGBUILD, and the source archive (GPL-3.0-or-later). Checksums in SHA256SUMS.\n\n")
    f.write(notes + "\n")
print(f"metadata: {len(packages)} packages, {len(natives)} native libraries")
