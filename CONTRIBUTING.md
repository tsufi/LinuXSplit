# Contributing to LinuXSplit

Thank you for helping. LinuXSplit is a speedrun timer with LiveSplit compatibility; correctness of timing and safety
for users' data come first.

## Before you start
- Read [docs/architecture.md](docs/architecture.md): one authoritative timer engine (`LinuxSplit.Timing`); displays,
  integrations and autosplitters only send commands through its pipeline.
- Discuss larger changes in an issue first.
- The architecture is cross-platform. Keep platform specifics behind interfaces, and do not describe features as
  working on platforms where they have not been verified.

## Building and testing
```sh
dotnet build src/LinuxSplit.Desktop -c Release
dotnet run --project src/LinuxSplit.Probe -c Release -- self-test         # every automated test group
dotnet run --project src/LinuxSplit.Desktop -c Release -- --self-test     # headless UI tests
packaging/build-release.sh                                              # release packages (optional)
```
All tests must pass. Add tests for behaviour you change.
- Tests use temporary folders and never the user's configuration.
- Tests never contact the desktop (no real global shortcuts, no screen capture) and never the internet.
- Automated tests are not evidence for real hardware, desktop or OBS behaviour; such checks go into the manual
  checklists in `docs/`.

## Pull requests
- One topic per pull request; describe what changed and how you tested it (template provided).
- Update CHANGELOG.md (Unreleased) and the relevant docs.
- No secrets, personal paths, private addresses or real user data in code, tests, fixtures or screenshots.
- Third-party code, fonts, images, autosplitters, themes or layouts only with a compatible licence, recorded in
  THIRD_PARTY_NOTICES.md. Do not add other people's autosplitters to the repository.

## Reporting bugs
Use the bug report template. Include:
- `linuxsplit --version`;
- your distribution and desktop (Wayland or X11);
- steps to reproduce;
- the relevant part of `~/.config/linuxsplit/logs/linuxsplit.log`.

Remove tokens, display URLs and personal paths from anything you share. Security issues: see SECURITY.md.

## Community content
Visual autosplitters, themes and layouts for community indexes: [docs/community/authoring.md](docs/community/authoring.md).
