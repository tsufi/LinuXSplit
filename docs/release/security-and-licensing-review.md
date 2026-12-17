# Security and licensing review (Phase 14, 2026-12-03)

Status of each area, what was checked, and what is still open. "Verified" means checked by code review and automated
tests; real-desktop and hardware behaviour is tracked separately in the manual checklists.

## Licensing
| Item | Status |
|---|---|
| **Project licence** | *At this review:* open; no LICENSE file. *Resolved in Phase 14.5:* GPL-3.0-or-later (LICENSE, docs/release/licensing-review.md). |
| Third-party code and packages | Listed in THIRD_PARTY_NOTICES.md: Avalonia, SkiaSharp, HarfBuzzSharp, MicroCom, Tmds.DBus (MIT); Roslyn (MIT); Wasmtime (Apache-2.0 WITH LLVM-exception); the .NET runtime (MIT, with its own third-party notices); ported LiveSplit code (MIT, licence text included); livesplit-core ABI re-implementation (MIT). All permit redistribution with notices. The SBOM (`sbom.cdx.json`) lists every bundled package and native library. |
| Fonts | JetBrains Mono (OFL 1.1, licence file embedded) and Inter via Avalonia (OFL 1.1). Redistribution allowed with the licence. |
| Icons and branding | The Split Ring icons and logos are the project's own (docs/branding/BRAND.md). They follow the project licence once chosen. |
| Autosplitters, layouts, themes | None from third parties are bundled or redistributed. The RE9 autosplitter and `uhara10` used during development stay local and git-ignored; the database client downloads scripts from their original sources on request only. Test fixtures are synthetic. |
| Contributor Covenant | CODE_OF_CONDUCT.md is adapted from Contributor Covenant 2.1 (CC BY 4.0), with attribution. |

## Security
| Area | Status |
|---|---|
| **ASL autosplitters** | Run in a separate host process (the same binary started as `asl-host`) with `no_new_privs` and a seccomp filter; game memory is only read. **This is isolation with restrictions, not a complete security sandbox**: ASL scripts are C# code compiled with Roslyn, and a malicious script may still do harmful things within what the host allows. Only run ASL scripts you trust; downloaded scripts need explicit approval (by content hash). |
| WASM autosplitters | Wasmtime with fuel/epoch limits and memory limits, only the auto-splitting ABI is provided; file access only when the user grants it per module. Stronger isolation than ASL; still treat unknown modules with care. |
| Visual autosplitters (`.lxsva`) | Declarative (rules and images), validated on import (paths, sizes, ZIP bombs, schema, checksums); never activated automatically; capture needs explicit consent. |
| Web themes | Run in a sandboxed iframe on a separate origin with a strict Content-Security-Policy (no network, no parent access), read-only API. |
| Community packages | https only (http only on loopback), exact size and SHA-256, existing validators, explicit approval, backups before updates, nothing executed. Trust ends at the index: whoever controls an index controls its checksums. Signed indexes are not implemented. |
| Network services | All off by default and localhost only. Web Displays: read-only, unguessable display tokens. LiveSplit Server: LAN read-only unless `auth <token>`; no unauthenticated control from the LAN. Integration API: tokens for LAN and for web pages, control always needs the control token, lockout after repeated wrong tokens, Host checks against DNS rebinding. |
| Secrets | Tokens are stored in `~/.config/linuxsplit/settings.json` (file mode follows the user's umask; not encrypted). They are excluded from configuration exports and never logged. Packages are checked for tokens, user files and private addresses before release (packaging/check-contents.sh). |
| Desktop integration | Global hotkeys only through the desktop portal or X11 grabs (no keyboard devices, no root). Firewall commands are shown, never run. Launcher and autostart are written only on request, user level only. |
| Dependencies | `dotnet list package --vulnerable --include-transitive`: no known vulnerabilities (2026-12-03; rechecked 2026-12-11 in Stage G, no dependency changes since). Re-check before every release (the release pipeline should add this check). |
| Stage G changes | Image folder watching (FileSystemWatcher on the folders of images the layout uses; at most 16 folders and 256 files; no file contents read beyond the existing image loading). Browser image addresses gain a version number only (no new endpoints). The benchmark (`--benchmark`) uses temporary data and a stand-in sound player in its temporary folder. No new network access, processes or permissions in the application. ASL hosting is still not a complete sandbox. |
| Crash data | Logs stay local (`~/.config/linuxsplit/logs`); nothing is sent anywhere. |

## Open items
1. ~~Choose the project licence.~~ Resolved: GPL-3.0-or-later (docs/release/licensing-review.md). The copyright
   holder wording, the security contact and the public identity remain owner decisions.
2. ASL hosting is not a complete sandbox (documented; a stronger sandbox, e.g. a separate user namespace, is future work).
3. Index signatures for community content (before a public index).
4. Tokens are stored unencrypted in the settings file; consider the desktop's secret service later.
5. ~~Add the vulnerability check to the pipeline.~~ The NuGet audit runs in CI on every push.
6. The public repository starts with a fresh history (development history stays private).

Later review: [security-review-final-roadmap.md](security-review-final-roadmap.md) (2026-12-16).
