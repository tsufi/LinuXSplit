# Troubleshooting

First look at the log: `~/.config/linuxsplit/logs/linuxsplit.log` (also shown in the Autosplitter window). It starts
each session with the version. `linuxsplit --smoke-test` checks an installation without touching your data.

| Problem | What to check |
|---|---|
| LinuXSplit does not start | Run `linuxsplit` from a terminal and read the error. `linuxsplit --version` and `--smoke-test` show whether the installation is complete. Missing system libraries are listed in docs/installation.md. |
| "did not shut down cleanly" in the log | The previous session crashed or was killed. Unsaved splits were restored from `recovery.lss` (library splits: the recovery journal) if there were any. An attempt that was still running is not recovered. |
| An ASL autosplitter does not attach | Autosplitter window: process name, version detection and errors are shown. The game must be running; Proton games appear under their Windows executable name. Scripts that load LiveSplit component DLLs may not work. |
| Global hotkeys do nothing | Settings → Hotkeys shows the status. On KDE Plasma install the launcher (Settings → Desktop) and enable global hotkeys again; confirm Plasma's dialog. A key used by another application is reported. |
| Visual autosplitter does not trigger | Visual Autosplitter Builder → dry run shows similarity per rule; recalibrate the capture area. Capture needs your permission (Wayland portal). |
| OBS display blank from another PC | docs/lan-setup.md (firewall, ports 27455–27456, Listening vs Verified). |
| OBS display not transparent / wrong rate | Known open issues; add `?diag=1` to the URL and see docs/web-displays.md. |
| A LiveSplit layout looks different | The import report lists approximations; fonts fall back to similar fonts if the Windows font is missing (install e.g. Liberation, Noto or DejaVu fonts). |
| Settings broken after an experiment | Layouts & Backups restores layouts; Import Configuration restores an exported configuration. Deleting `~/.config/linuxsplit/settings.json` resets settings (splits and layouts stay). |
| Reporting a bug | See CONTRIBUTING.md: version (`linuxsplit --version`), the log, steps, and your desktop/distribution. Remove tokens and personal paths from anything you share. |
