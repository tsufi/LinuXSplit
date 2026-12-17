# Manual checklist: Phase 13 (desktop and streaming integration)

Only new functionality. Mark each row PASS, FAIL (with a note) or NOT TESTED.

**Automated tests only cover what runs headless.** They do not show:
- real global hotkeys on your desktop (KDE's portal dialog, X11 grabs);
- the tray, autostart after login, or always-on-top and pass-through under KWin;
- OBS, or a second PC.

Those rows below are the real test.

Use a **separate test installation** for rows that change settings, so your real configuration is untouched:
```
XDG_DATA_HOME=/tmp/lxs-p13-data XDG_CACHE_HOME=/tmp/lxs-p13-cache ./src/LinuxSplit.Desktop/bin/Release/net10.0/linuxsplit --config /tmp/lxs-p13-config
```
Rows that use the launcher, autostart or global shortcuts affect your user account. Each row says how to undo it.

**Results (user, 2026-12-03): 26 of 40 passed.** Global hotkeys 2/9 (desktop launcher installation; enabling global
hotkeys), desktop integration 10/10, external integrations 8/8, run statistics 4/4, LAN 2/4 (addresses and ports;
firewall command generation), OBS 0/5. Unconfirmed rows stay open.

## Global hotkeys (KDE Plasma Wayland)
| # | Steps | Expected | Result |
|---|---|---|---|
| H.1 | Settings → Desktop → Install launcher. Settings → Hotkeys → Use global hotkeys. | Plasma shows a dialog listing the LinuXSplit shortcuts (NumPad1 Start/Split, …). After confirming, the status shows **Active** and the keys Plasma assigned. | Partly: launcher installation and enabling global hotkeys PASS (user, 2026-12-03); the dialog, Active status and assigned keys not confirmed yet |
| H.2 | Focus another window (the game or a text editor) and press NumPad1, NumPad8, NumPad2, NumPad3. | Start/split, undo, skip and reset work without the timer focused. Each press acts once. | |
| H.3 | Hold NumPad1 for two seconds. | One split only. | |
| H.4 | Bind Toggle Global Hotkeys (e.g. Ctrl+F9), Apply, press it, then NumPad1. | NumPad1 does nothing; the toggle key switches the hotkeys back on. | |
| H.5 | Bind Ctrl+Shift+F5 to Reset, Apply. | Works with the modifiers; F5 alone does nothing. | |
| H.6 | Bind the same key to two actions. | Settings report the conflict; neither action is registered. | |
| H.7 | Decline Plasma's dialog (turn global hotkeys off and on, then cancel). | The status says **Denied** with an explanation; in-window hotkeys still work. | |
| H.8 | System Settings → Shortcuts → LinuXSplit: change a key. | The new key works. Settings → Hotkeys shows Plasma's key after Apply. | |
| H.9 | *(X11 session, if available)* Use global hotkeys. | Works without a dialog; a key used by another app is reported. | |

Undo: turn global hotkeys off. In System Settings → Shortcuts, remove LinuXSplit's entries if you want.

## Desktop integration
| # | Steps | Expected | Result |
|---|---|---|---|
| D.1 | Move the timer, quit, start again. | Same position (KWin, XWayland). | PASS (user, 2026-12-03) |
| D.2 | With two monitors: put the timer on the second one, quit, disconnect it, start. | The timer opens on the remaining monitor, fully visible. | PASS (user, 2026-12-03) |
| D.3 | Settings → Desktop → Show a tray icon; Minimise to the tray; minimise the timer. | It disappears into the tray. Clicking the tray icon brings it back. The tray menu's Start/Split, Reset and Quit work. | PASS (user, 2026-12-03) |
| D.4 | Start minimised, restart. | LinuXSplit starts minimised (or in the tray). | PASS (user, 2026-12-03) |
| D.5 | Start LinuXSplit when I log in; log out and in. Then turn it off. | It starts after login. Turning it off removes `~/.config/autostart/io.linuxsplit.LinuXSplit.desktop`. | PASS (user, 2026-12-03) |
| D.6 | Install launcher. | LinuXSplit appears in the application menu with its icon; the task switcher shows the icon. Remove launcher removes it. | PASS (user, 2026-12-03) |
| D.7 | Toggle Always On Top hotkey (bind it first). | The timer goes above/below other windows immediately. | PASS (user, 2026-12-03) |
| D.8 | Layout with mouse pass-through (Layout Editor → Layout settings) while the timer runs, game focused. | Clicks over the timer reach the game. Pausing or focusing the timer makes it clickable again. | PASS (user, 2026-12-03) |
| D.9 | `kill <pid>` (SIGTERM) while running with unsaved splits; start again. | LinuXSplit closes normally (settings saved). Nothing is lost; no "did not shut down cleanly" note. | PASS (user, 2026-12-03) |
| D.10 | `kill -9 <pid>`, start again. | The log notes the unclean shutdown; unsaved splits are restored from recovery.lss. | PASS (user, 2026-12-03) |

## External integrations
| # | Steps | Expected | Result |
|---|---|---|---|
| I.1 | Settings → External integrations → Enable the LiveSplit Server. `printf 'getcurrenttimerphase\r\n' \| nc -q1 127.0.0.1 16834` | `NotRunning`; the client appears in the list. | PASS (user, 2026-12-03) |
| I.2 | `docs/integrations/examples/livesplit_server_client.py` while you run. | Phase, split, time and delta follow the timer. | PASS (user, 2026-12-03) |
| I.3 | A LiveSplit tool you use (if any) against 127.0.0.1:16834. | It works as with LiveSplit (start, split, queries). | PASS (user, 2026-12-03) |
| I.4 | From another PC with LAN access on (confirm the dialog; allow the port): `nc <ip> 16834`, `split`; then `auth <token>`, `split`. | Without the token: no effect (counted as refused). With the token: it splits. | PASS (user, 2026-12-03) |
| I.5 | Enable the integration API. Run `docs/integrations/examples/integration_api_client.py`. Start, split, reset. | Each event is printed once with its id; the statistics show your attempts. | PASS (user, 2026-12-03) |
| I.6 | Restart LinuXSplit while the client runs. | The client reconnects; no event is printed twice. | PASS (user, 2026-12-03) |
| I.7 | `curl -X POST -d '{"command":"split"}' http://127.0.0.1:27458/api/v1/control`, then with `-H 'Authorization: Bearer <control token>'`. | 401 without the token; with it the timer splits. | PASS (user, 2026-12-03) |
| I.8 | *(a stream bot)* Use the integration API. | Run info, events and daily statistics match LinuXSplit. | PASS (user, 2026-12-03) |

## Run statistics
| # | Steps | Expected | Result |
|---|---|---|---|
| S.1 | Do three attempts: reset one midway, finish one, reset one after finishing. | Settings → Run statistics: 3 attempts, 1 reset (with the split it was reset on), 1 completed. | PASS (user, 2026-12-03) |
| S.2 | Open two displays with a theme that shows `LinuXSplit.stats`; refresh OBS. | Both show the same numbers; refreshing does not change them. | PASS (user, 2026-12-03) |
| S.3 | Restart LinuXSplit. | The numbers stay. | PASS (user, 2026-12-03) |
| S.4 | Play past midnight (or set the rollover to a minute ahead). | The day changes at the rollover time, not at midnight. | PASS (user, 2026-12-03) |

## LAN setup
| # | Steps | Expected | Result |
|---|---|---|---|
| L.1 | Settings → Web Displays: ports, addresses, firewall. | Ports 27455/27456 (or yours), your LAN address, ufw/firewalld detected correctly. | PASS (user, 2026-12-03: correct addresses and ports) |
| L.2 | Copy the command for the streaming PC's address; run it yourself. | The rule is added. LinuXSplit changed nothing itself. | Command generation PASS (user, 2026-12-03); running the command and its effect not reported yet |
| L.3 | Load a display on the streaming PC. | The status changes from **Listening** to **Verified** with that address. | |
| L.4 | Follow docs/lan-setup.md with the firewall rule removed. | The troubleshooting table explains the symptom. | |

## OBS (still open; the automated tests do not reproduce these)
| # | Steps | Expected | Result |
|---|---|---|---|
| O.1 | Transparent display over gameplay in OBS, with `?diag=1` on the URL. Try with Browser Source Hardware Acceleration on and off. | Note the diagnostics (backgrounds, browser version) and whether gameplay shows through. | |
| O.2 | Built-in layout at 60/30/15 FPS and Seconds only, with `?diag=1`. | Note redraws/s inside OBS for each rate, with the Browser Source's custom frame rate on and off. | |
| O.3 | Custom theme (e.g. Red Neon overlay) at different rates, with `?diag=1`. | As O.2. | |
| O.4 | Leave OBS running for an hour with a display. | Note the browser process CPU/GPU at the start and after an hour. | |
| O.5 | A theme showing `LinuXSplit.stats`. | Statistics update after resets and finishes. | |
