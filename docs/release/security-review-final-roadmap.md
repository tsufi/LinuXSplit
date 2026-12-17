# Security and privacy review: final development roadmap (2026-12-16)

Scope: everything added since the Phase 14 review (docs/release/security-and-licensing-review.md):
- DB-J large-file and on-demand storage;
- Run Analytics queries and charts;
- notes, goals, profiles and attempt notes;
- Switch Splits, Session Summary, Diagnostics;
- the new hotkeys;
- Practice Mode;
- the soak tooling.

Method: code review of every new or changed file, synthetic hostile inputs (probe group `hostile-files`), the
existing security tests and a scan of the tracked files. This is an engineering review, not an external audit.

## Summary
- **No new network listener and no new remote command.** Practice cannot be controlled over the network. The stats
  JSON gains four counters, and no new paths or content.
- **No new process, privilege, download or execution path.** No telemetry, accounts or cloud features were added.
- **New local data** (notes, goals, practice history) stays in the configuration folder, and only on this computer.
- **Fixed during the review:**
  - the notes-and-goals file is now size-capped when read (64 MiB);
  - all notes together are now limited when saving (8,000,000 characters), so a saved file always stays below that
    cap;
  - a practice history above 256 MiB is reported instead of read into memory.

## Findings by area

| Area | Risk considered | Result |
|---|---|---|
| Practice Mode isolation | Practice changing official records; another source starting the official timer during practice | The engine hold rejects all attempt-changing commands from manual, ASL, WASM, visual and remote sources. It can only be set while the timer is stopped, and the check and the set happen under the engine lock. Desktop self-test with both backends; mutation-checked |
| Practice remote control | A new unauthenticated control capability | None: practice has no server or API command, and the LiveSplit Server/API reach only the held official engine |
| Notes and goals files (`runs/*.json`) | Oversized, deeply nested, wrong-typed or foreign files; overwriting user data | The size cap is checked before reading; System.Text.Json's depth limit (64) applies. A damaged file is renamed aside, never deleted or overwritten. A file for other splits is refused. Copying to a new place never overwrites. `hostile-files`, `companions` |
| Practice history (`practice/*.jsonl`) | Oversized lines or files, impossible values, torn writes | Lines over 1 MiB, invalid ranges, mismatched arrays, nesting and binary are skipped and counted; the file is never rewritten when read; a file over 256 MiB is reported; appends use one write plus fsync. `hostile-files`, `practice` |
| Analytics SQL | Injection; reading while a save runs | Every value is a bound parameter; only fixed column names (`rt`/`gt`) and fixed table names are interpolated. Reads use a separate read-only connection in one read transaction (snapshot), retried on a revision change. Probe `analytics` (snapshot isolation) |
| Diagnostics report | Leaking tokens, home paths, addresses or user names | Tokens from settings, the home folder, other absolute paths, IPv4/IPv6 (except loopback) and `/d/<token>/` URLs are replaced. Addresses are included only on request; the report is shown before it is copied or saved and never sent. Probe `diagnostics`; desktop self-test (home folder absent). **Not redacted:** game, category and segment names, layout names and log text that is not a path, address or token. These are shown to the user for review |
| Switch Splits, Session Summary | Paths in UI | Paths appear only in the user's own windows, as in Open Splits; the timer window and web displays show none (documented under streamer privacy) |
| Hotkeys | Changed defaults capturing keys | The 9 new actions are unbound by default; existing bindings are unchanged |
| Soak tooling | Measuring with forced GC or trimming | Removed: samples are taken as the process runs. Forced collection is an explicit diagnostic option (`LINUXSPLIT_SOAK_FORCE_GC=1`), off for the recorded results |
| Large `.lss` files (DB-J) | XML entity expansion, oversized files | DTD prohibited, no resolver, element and record budgets, 8 GiB limit (DB-J review; probe `storage`) |
| File permissions | Notes containing personal text | Written with the user's umask, like `settings.json`; not encrypted. Documented |
| Dependencies | Known vulnerabilities | No dependency changes in this roadmap. The NuGet vulnerability audit runs in CI on every push (green on #156) |
| Repository contents | Secrets, personal data | Tracked files scanned for private keys, tokens, cloud keys, the owner's e-mail and internal addresses. Only the private-pattern list of the export script itself and a local manual-testing note reference internal paths; both are excluded or sanitized by the sanitized public export |

## Found while preparing the public-alpha candidate (phase 7)
- docs/development/stability-db-a.md contained the test machine's LAN addresses, interface names and public IPv6
  prefixes from the 2026-12-12 network diagnosis. They were not caught by the export's patterns, because those
  patterns cover the known internal host, user and paths only. They are now replaced by placeholders and
  documentation prefixes. The local private-pattern list now includes them, so an export fails if they reappear.
  The private repository's history still contains them; it is not rewritten without approval (the public
  repository starts with a fresh history).

## Open items (carried forward; none blocks an alpha, all need owner decisions or later work)
1. The security contact address in SECURITY.md (owner decision).
2. ASL hosting is isolation with restrictions, not a complete sandbox (documented).
3. Community index signatures before any public index.
4. Tokens and notes are stored unencrypted (the secret service could be considered later).
5. Repository history contains internal references; history is not rewritten without approval.
