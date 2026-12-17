# Manual checklist: UI and usability polish

Mark each row PASS, FAIL (with a note) or NOT TESTED.

**What is already automated** (headless self-test, plus `--gui-test` in an isolated virtual KDE session at 1×, 1.5×
and 2× scale):
- menu structure and that every command is reachable;
- enabled states in every timer phase;
- checkmarks and hotkey labels;
- keyboard navigation;
- windows opened by each command;
- nested submenus staying open with a running timer and autosplitter events;
- menus staying on screen in a screen corner.

**What only you can check:** the look and feel on your desktop, your monitors and scaling, real mouse hover, and
real global hotkeys.

Use a separate test configuration for rows that change settings:
```
XDG_DATA_HOME=/tmp/lxs-ui-data XDG_CACHE_HOME=/tmp/lxs-ui-cache linuxsplit --config /tmp/lxs-ui-config
```
Before-and-after pictures of the menu: [docs/screenshots/menu/](screenshots/menu/).

## Timer menu
| # | Steps | Expected | Result |
|---|---|---|---|
| U.1 | Right-click the timer. | Timer controls at the top, then Timing, Splits, Layout, Autosplitters, Streaming & Integrations, Community, then Configuration, Settings…, Help and Exit. | |
| U.2 | Look at the timer controls with the timer stopped, running, paused and finished. | Only commands that would do something are enabled; disabled ones are clearly dimmer (text, icon and key). | |
| U.3 | Your hotkeys (Settings → Hotkeys). | Each timer control shows its key. With global hotkeys on, the global key is shown; the tooltip names both. | |
| U.4 | Timing → Timing Method, and Timing → Comparison. | The active choice has a red check. Changing it (menu or hotkey) moves the check. | |
| U.5 | Open every submenu and its nested submenu (Timing Method, Comparison, Recent Splits, Recent Layouts). | Each opens beside its entry; nothing flickers; hovering inside keeps it open. | |
| U.6 | Start a run (or let the autosplitter run), then open Splits → Recent Splits and keep the mouse on it for 10 seconds. | It stays open without flickering. Recent files and Edit/New/Open Splits are disabled during the run. | |
| U.7 | Recent Splits and Recent Layouts with several files. | File names are shown; hovering shows the full path. Choosing one opens it (splits only while the timer is stopped). | |
| U.8 | Keyboard: open the menu (right-click or the Menu key), then Down, Down, Right, Left, Up, Enter, Escape. | Down starts at the first available entry and skips disabled ones. Right opens a submenu, Left closes it, Escape closes the menu. | |
| U.9 | Move the timer to each screen edge and corner (and to a second monitor) and open submenus. | Menus and submenus stay fully on screen (they open towards free space). | |
| U.10 | With desktop scaling 125 %, 150 % or 200 % (if you use one). | Text is sharp; nothing is clipped; submenus are aligned. | |
| U.11 | Streaming & Integrations → LiveSplit Server…, Integration API…, Run Statistics…. | Settings opens on External integrations (both) and on Run statistics. | |
| U.12 | Community → Import Community Package… with a `.lxsva` file. | Visual Autosplitters opens with the import preview; nothing is activated. | |
| U.13 | Help → Documentation, Troubleshooting. | The guides open in your default Markdown or text application. | |
| U.14 | Help → About LinuXSplit → Licence, Third-party notices. | Version, licence summary; the buttons open the files. Escape or Close closes it. | |
| U.15 | Every other entry once (Edit Splits…, Layout Editor…, Layouts & Backups…, Autosplitter Mode…, Autosplitter Settings…, Visual Autosplitters…, Autosplitter Database…, Web Displays (OBS)…, Community Content…, Export/Import Configuration…, Settings…, Getting Started…). | Each opens the same window as before the reorganisation. | |

## Windows and tray
| # | Steps | Expected | Result |
|---|---|---|---|
| W.1 | Open Autosplitter Settings, Autosplitter Mode, Getting Started. | Window titles and headings match the menu names. The Mode window shows the game once, in its header. | |
| W.2 | Autosplitter Settings: make the window narrow. | The settings description wraps; nothing is hidden behind Expand all / Collapse all. | |
| W.3 | Make Edit Splits, Autosplitter Database, Layouts & Backups and Getting Started as small as possible. | They stop at a usable minimum size. | |
| W.4 | Tray icon (Settings → Desktop) → its menu while stopped and while running. | Show / Hide Timer, Start / Split, Pause / Resume, Reset (disabled when unavailable), Settings…, Exit LinuXSplit. | |

## Unchanged (spot check)
| # | Steps | Expected | Result |
|---|---|---|---|
| X.1 | Your usual layouts and splits. | The timer looks exactly as before; saved layouts are unchanged. | |
| X.2 | A run with your autosplitter and web display. | Splitting, load removal and the OBS display behave as before. | |

## Modern UI (application-wide design system, 2026-12-12)
Automated checks (desktop self-test, gallery and GUI matrix in a virtual KWin) passed; these rows are for the real
desktop and are not yet done.
| # | Steps | Expected | Result |
|---|---|---|---|
| M.1 | At your usual display scale (and 125 %/175 % if you can), open the timer menu → Timing → Active Comparison, keep the mouse on the submenu and start, split and switch comparison with hotkeys. | The submenu stays open; nothing flickers. | |
| M.2 | Open every window from the menu once (Settings, Edit Splits, Run History, Layout Editor, Layouts & Backups, Autosplitter Settings and Mode, Visual Autosplitters, Community Content, Web Displays, Getting Started, About). | Same dark Split Ring style everywhere; headings, panels and footer buttons line up; nothing is clipped. | |
| M.3 | Settings: type "redraw", then "simple sum" in the search box; press Enter on a result. | Matching sections stay bright, others dim; Enter opens the section and shows the setting. | |
| M.4 | Settings → General → Reset to defaults…, then Cancel; then again and confirm. | Cancel changes nothing; confirming resets only that section (redraw rate 30). | |
| M.5 | Delete something with a confirmation (a layout in Layouts & Backups, a display in Web Displays) and press Enter in the question. | Enter chooses Cancel; nothing is deleted. The red button deletes. | |
| M.6 | Web Displays: look at a display's URL, then press Show. | The token is hidden as dots until Show is pressed. | |
| M.7 | Keyboard only: Tab through Settings, Edit Splits and a confirmation question. | Every button and field is reached; the focused one has a red outline. | |
| M.8 | With a screen reader (Orca), move over icon-only buttons (Web Displays Show, Visual Builder up/down). | Each has a spoken name. | |
| M.9 | At 1366×768 with 150 % or more, open splits whose game has no autosplitter. | "No autosplitter found" fits on screen; its options scroll; Continue and Cancel are visible. | |
| M.10 | Your usual layouts and splits after the update. | The timer and saved layouts look exactly as before; settings are unchanged. | |
