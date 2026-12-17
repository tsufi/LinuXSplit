# Licensing review: GPL-3.0-or-later (Phase 14.5, 2026-12-03)

**Result: compatible.** LinuXSplit can be licensed under GPL-3.0-or-later. No incompatible dependency or code was
found. Three items need the owner's confirmation (below); none of them blocks the licence choice. This review is
an engineering review, not legal advice.

## Bundled dependencies (release packages)
| Component | Licence | With GPL-3.0-or-later | Obligations met by |
|---|---|---|---|
| Avalonia 12.2.1 (incl. X11, Skia, HarfBuzz, FreeDesktop, Fluent, Headless, Fonts.Inter) | MIT | Compatible | licenses/MIT-components.txt |
| SkiaSharp 3.119.4 (+ native libSkiaSharp: Skia BSD-3-Clause and libraries listed by SkiaSharp) | MIT; natives permissive | Compatible | SkiaSharp-LICENSE.txt (copied at build time), link to SkiaSharp's notices |
| HarfBuzzSharp 8.3.1.3 (+ native HarfBuzz) | MIT; HarfBuzz "Old MIT" | Compatible | HarfBuzzSharp-LICENSE.txt |
| MicroCom.Runtime 0.11.7, Tmds.DBus.Protocol 0.94.1 | MIT | Compatible | MIT-components.txt |
| Roslyn (Microsoft.CodeAnalysis.CSharp/Common 5.0.0) | MIT | Compatible | MIT-components.txt, Roslyn-ThirdPartyNotices.rtf |
| .NET runtime 10 (self-contained) | MIT (+ its third-party notices, all permissive) | Compatible | dotnet-runtime-LICENSE.TXT and dotnet-runtime-THIRD-PARTY-NOTICES.TXT |
| Wasmtime 50.0.1 (+ native libwasmtime) | Apache-2.0 WITH LLVM-exception | Compatible with GPLv3 (Apache-2.0 is GPLv3-compatible; the exception only adds permissions). Not compatible with GPLv2-only, which is not used. The package ships no NOTICE file. | licenses/Apache-2.0.txt |
| Microsoft.Data.Sqlite.Core 10.0.16 (experimental splits library) | MIT | Compatible | MIT-components.txt |
| SQLitePCLRaw 2.1.14 (bundle_e_sqlite3, core, provider, lib with native libe_sqlite3) | Apache-2.0 | Compatible with GPLv3. The packages ship no NOTICE file. | licenses/Apache-2.0.txt |
| SQLite 3.x (inside libe_sqlite3) | Public domain | Compatible (no conditions) | Notice in THIRD_PARTY_NOTICES.md |
| JetBrains Mono 2.304, Inter (via Avalonia.Fonts.Inter) | SIL OFL 1.1 | Allowed: OFL fonts may be bundled with any software; the fonts stay under OFL | licenses/OFL-1.1-JetBrainsMono.txt (same licence for Inter, notice in licenses/README.md) |

## Source code
| Code | Origin | Result |
|---|---|---|
| LinuXSplit's own code | Written for this project | Licensed GPL-3.0-or-later by the project owner |
| Ported LiveSplit / LiveSplit.ScriptableAutoSplit API code and timing rules | MIT (licence text kept in THIRD_PARTY_NOTICES.md) | Compatible; notice preserved |
| livesplit-core auto-splitting ABI | Re-implemented from the MIT OR Apache-2.0 crate (no Rust code linked) | Compatible |
| `Asl/Uhara.cs` (Uhara 10 helper re-implementation) | Written from observed API behaviour; the original `uhara10` assembly (no licence information, "Copyright © 2025") was inspected statically, no code copied, only member names scripts call reproduced | **Owner to confirm** (see below) |
| Example theme, layouts, fixtures, test data | Written for this project; synthetic | Covered by the project licence |
| Code of conduct | Adapted from Contributor Covenant 2.1 (CC BY 4.0, attributed) | Documentation; attribution kept |

## Assets
| Asset | Result |
|---|---|
| Split Ring logo, icons, wordmark, social images (docs/branding, assets/icons, Desktop/Assets) | Supplied as the project's own branding. **Owner to confirm** they hold the rights to license them (under the GPL, or separately as trademarks/branding). |
| Chakra Petch (optional display font named in BRAND.md) | Not bundled. |
| Screenshots (docs/screenshots) | Generated from test data by the project. |

## Runtime downloads (not redistributed)
- ASL scripts, WASM modules and LiveSplit's autosplitter database are downloaded on the user's request from their
  original sources. Their authors' terms apply; LinuXSplit does not redistribute them.
- **Running** an ASL or WASM autosplitter under LinuXSplit is "use", not redistribution, so the GPL does not
  require them to be GPL.
- The development-only RE9 autosplitter and `uhara10` stay local and are never committed or packaged.

## GPL obligations for releases
- Every binary release must be accompanied by the corresponding source. The release build produces a source archive
  (`linuxsplit-<version>-source.tar.gz`) from the sanitized public export, next to the packages.
- LICENSE, THIRD_PARTY_NOTICES.md and licenses/ ship in every package (portable, AppImage, Arch:
  /usr/share/licenses/linuxsplit-bin/).
- Package metadata: PKGBUILD `license=('GPL-3.0-or-later')`, AppStream `<project_license>GPL-3.0-or-later</project_license>`,
  `PackageLicenseExpression` in Directory.Build.props.

## Owner decisions (2026-12-17)
1. **Licence:** GPL-3.0-or-later confirmed. Third-party notices (THIRD_PARTY_NOTICES.md, licenses/) are kept.
2. **Copyright holder line:** "the LinuXSplit contributors". Public author identity: the GitHub account `tsufi`,
   with GitHub's no-reply commit address.
3. **Split Ring branding:** the owner holds the rights. The logo, icons, wordmark and social images are licensed
   with the project. Asset check: every file is vector shapes only (no embedded raster images, no text elements, no
   fonts, no external references, no authoring or generator metadata), or a PNG rendered from those vectors. They
   were added in one commit as the project's own branding.
4. **Contacts:** no public e-mail address. Security and conduct reports go through GitHub's private vulnerability
   reporting (enabled when the repository becomes public).
5. **Uhara compatibility:** kept (see below).

## Uhara 10 compatibility: provenance review (2026-12-17)
`src/LinuxSplit.Probe/Asl/Uhara.cs` (363 lines) lets ASL scripts that load the Uhara 10 helper run under
LinuXSplit. The original helper (by Rumii, a closed .NET assembly with no licence information, "Copyright © 2025")
is **not** distributed and is never loaded or executed. When a script asks for it, LinuXSplit reads only the
assembly's name and version and answers with this re-implementation.

How it was written: from the behaviour scripts rely on and from **static inspection** of the original's IL (method
names, signatures and what they do). No IL, decompiled source or resources were copied. This is an interoperability
re-implementation, not a clean-room one: the same people inspected the original and wrote the replacement.

Independent check of the result against the original binary:
- **Identifiers:** 67 of the original's 2,981 metadata names also occur in `Uhara.cs`. All are .NET framework names,
  LiveSplit's own MIT API (`DeepPointer`, `MemoryWatcher`, `StringWatcher`, `ReadStringType`) or the members that
  scripts call (for example `CreateFromXml`, `PtrResolver`, `ScanRel`, `DerefBytes`).
- **String literals:** 6 of the original's 840 strings occur. They are the API names `Resolver`, `Setting` and
  `ToolTip`, the XPath `//Setting` of the settings format scripts pass in, the log prefix `[UHARA] ` and the
  message `[UHARA] Trying to print null`, kept so that script logs read the same.
- **No byte signatures, data tables or resources** from the original are in the file.
- **Not distributed:** the git history has never contained a `.dll`, `.exe` or `.so`. The original helper and the
  RE9 scripts used during development stay outside the repository (`reference/` is git-ignored) and are not in any
  package. Tests only use the names "RE9" and "RE9112".

**Remaining concern (for the owner, not legal advice):** the original has no licence, so all rights stay with its
author. Re-implementing an API for interoperability, without copying code, is widely treated as permissible (for
example the EU Software Directive's interoperability provisions). It is still not a clean-room implementation. If the
original author objects, `Uhara.cs` can be removed in a later release. Scripts that need Uhara would then stop with an
"unsupported helper" error (as other helper versions already do); other autosplitters would not be affected.

Recommended later: SPDX headers (`SPDX-License-Identifier: GPL-3.0-or-later`) in source files.
