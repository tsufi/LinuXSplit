#!/usr/bin/env python3
"""Copies licence and notice files shipped inside bundled NuGet packages (exact versions from deps.json)."""
import json
import os
import shutil
import sys

deps, cache, out = sys.argv[1], sys.argv[2], sys.argv[3]
libraries = json.load(open(deps, encoding="utf-8"))["libraries"]
wanted = {  # package id (lower case) -> (file in package, name in the package's licences folder)
    "skiasharp": [("LICENSE.txt", "SkiaSharp-LICENSE.txt")],
    "harfbuzzsharp": [("LICENSE.txt", "HarfBuzzSharp-LICENSE.txt")],
    "microsoft.codeanalysis.common": [("ThirdPartyNotices.rtf", "Roslyn-ThirdPartyNotices.rtf")],
    "runtimepack.microsoft.netcore.app.runtime.linux-x64": [("LICENSE.TXT", "dotnet-runtime-LICENSE.TXT"), ("THIRD-PARTY-NOTICES.TXT", "dotnet-runtime-THIRD-PARTY-NOTICES.TXT")],
}
os.makedirs(out, exist_ok=True)
missing = []
for key in libraries:
    name, _, version = key.partition("/")
    for file, target in wanted.get(name.lower(), []):
        folder = name.lower().removeprefix("runtimepack.")
        source = os.path.join(cache, folder, version, file)
        if os.path.isfile(source):
            shutil.copyfile(source, os.path.join(out, target))
        else:
            missing.append(source)
if missing:
    print("licence files not found (add them before release):", *missing, sep="\n  ", file=sys.stderr)
    sys.exit(1)
print(f"licences: copied notices for {len(wanted)} components")
