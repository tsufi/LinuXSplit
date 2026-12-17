# Security policy

## Reporting a vulnerability
Please report security problems privately, not in public issues, through GitHub's private vulnerability reporting:
**[Report a vulnerability](https://github.com/tsufi/LinuXSplit/security/advisories/new)** (repository → Security → Report a vulnerability). Only the
maintainers can see the report. There is no public e-mail address. Include the version (`linuxsplit --version`), what an attacker can do, and steps to reproduce.

## Supported versions
Only the latest pre-release receives fixes while LinuXSplit is in alpha.

## Security model (summary)
- **Timer control:** only from this computer by default. LAN access is off by default. The LiveSplit Server and the
  integration API never allow timer control from the network without a token. Web displays are read-only.
- **ASL autosplitters** run in an isolated process with restrictions (no new privileges, seccomp). This is **not a
  complete sandbox**: run trusted scripts only. WebAssembly autosplitters are sandboxed.
- **Web themes** run in a sandboxed frame without network access.
- **Community packages** are verified (https, size, SHA-256, validation) and never executed.
- **Privileges:** LinuXSplit needs no root and never changes firewall, router or system security settings.
- **Practice Mode** cannot be controlled over the network. While it is active, the official timer rejects every
  command from every source, so practice can never change official records.
- **Local data only:** notes, goals, practice history, statistics and logs stay in `~/.config/linuxsplit` on this
  computer. LinuXSplit has no telemetry, accounts, cloud sync or automatic update check.
- **Diagnostics** (Help → Diagnostics…) hide tokens, your home folder, other paths and network addresses before you
  see the report. LinuXSplit never sends it anywhere. Check it before you share it.
- **Hostile files:** damaged or oversized splits, layouts, notes and practice files are refused or skipped. They are
  kept aside rather than overwritten.

Details and open items: [docs/release/security-and-licensing-review.md](docs/release/security-and-licensing-review.md)
and [docs/release/security-review-final-roadmap.md](docs/release/security-review-final-roadmap.md) (2026-12-16).
