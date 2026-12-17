# Developing web themes

A web theme is a custom HTML, CSS and JavaScript overlay for LinuXSplit's browser displays (OBS browser sources,
browser windows). It reads the timer through a small read-only API and cannot control the timer.

- Start from [`example/`](example/).
- API and protocol reference: [../web-displays.md](../web-displays.md).
- Sharing through a community index: [../community/authoring.md](../community/authoring.md).

## Structure
```
my-theme/
  manifest.json
  index.html
  style.css
  theme.js
  fonts/…  images/…  sounds/…   (optional)
  LICENSE                        (recommended)
```

`manifest.json`:
```json
{
  "lxsTheme": 1,
  "name": "My Theme",
  "version": "1.0.0",
  "author": "You",
  "description": "What it shows.",
  "entry": "index.html",
  "options": [{ "key": "accent", "label": "Accent colour", "default": "#ff2a3d" }]
}
```
- `lxsTheme` is the theme API version (1).
- `name` also identifies the theme: installing a theme with the same name replaces the installed one, after a
  backup. Keep it stable across versions.
- `options` appear in the Web Display Manager. Their values reach the theme as strings in `LinuXSplit.options`.

`index.html` loads the API before your script:
```html
<!doctype html>
<html><head><meta charset="utf-8"><link rel="stylesheet" href="style.css"></head>
<body>
  <div id="split"></div>
  <div id="time">-</div>
  <script src="/api/v1/lxs.js"></script>
  <script src="theme.js"></script>
</body></html>
```
Use relative paths for your own files. Allowed file types, names and size limits:
[../web-displays.md](../web-displays.md#limits-and-validation).

## The API (version 1, read-only)
| API | Purpose |
|---|---|
| `LinuXSplit.onSnapshot(fn)` | `fn(snapshot)` after every authoritative update: splits, comparisons, deltas, events, display settings. |
| `LinuXSplit.onEvent(fn)` | New timer events: `Start`, `Split`, `UndoSplit`, `SkipSplit`, `Pause`, `Resume`, `Reset`, `Finish`, `Gold`, `PersonalBest`, … (`event.kind`). |
| `LinuXSplit.onConnection(fn)` | `fn(connected)` when the display loses or regains LinuXSplit. |
| `LinuXSplit.now()` | `{ phase, realMs, gameMs, timeMs }`, interpolated from the timing basis. `timeMs` follows the run's timing method. |
| `LinuXSplit.format(ms, decimals)` | `"1:23.45"`: the same format as the timer. |
| `LinuXSplit.formatTimer(ms, decimals)` | Like `format`, but without decimals when the display is set to **Seconds only**. |
| `LinuXSplit.fps` | The display's update rate: `60`, `30`, `15`, or `1` for Seconds only. |
| `LinuXSplit.secondsOnly` | `true` for Seconds only. |
| `LinuXSplit.onFrame(fn)` | Redraw callback at the display's update rate (see below). Returns an unsubscribe function. |
| `LinuXSplit.options` | The display's option values (strings). |
| `LinuXSplit.stats` | Today's run statistics, or `null` when turned off: `{ day, rollover, run: { attempts, resets, completed, personalBests, golds, lastResetSplitIndex, lastResetSplitName, lastResetAt }, allGames: { … } }`. |
| `LinuXSplit.onStats(fn)` | `fn(stats)` when the statistics change (and once when subscribing). |

Snapshot fields (`snapshot.state.segments`, `currentSplitIndex`, `phase`, comparisons, deltas, …) are described
in the protocol section of [../web-displays.md](../web-displays.md).

## Drawing the timer at the right rate (FPS-aware rendering)
Each display has an **Update rate**: 60, 30 or 15 FPS, or Seconds only. It saves CPU and GPU, especially in OBS.
Draw running timers with `LinuXSplit.onFrame`:

```js
const time = document.getElementById("time");
LinuXSplit.onFrame(now => {
  const text = LinuXSplit.formatTimer(now.timeMs, 2);   // "1:23.45", or "1:23" with Seconds only
  if (time.textContent !== text) time.textContent = text; // skip DOM writes that change nothing
});
```

How `onFrame` behaves:
- It is called at the display's rate while the timer runs. With Seconds only, it is called just after each
  displayed second begins.
- It is also called once after every snapshot and on reconnect, so stopped, paused and reset values are drawn.
- It stops completely while the timer is not running or LinuXSplit is disconnected: no idle CPU use.
- Rate changes made in LinuXSplit apply immediately, without reloading.
- The time always comes from LinuXSplit's authoritative timing basis. The rate changes only how often you draw,
  never how accurate the time is.

Avoid your own `requestAnimationFrame` or `setInterval` loops for timer text. They ignore the update rate, keep
running while the timer is stopped, and cost CPU in OBS. Use `onSnapshot` and `onEvent` for things that change only
on events (split names, PB flashes, deltas).

Separate from the update rate:
- **CSS animations, transitions and videos** run at the browser's own frame rate. Keep them short or event-driven
  (for example a gold-split flash). A permanently running animation costs CPU or GPU in OBS even when the timer is
  stopped.
- **OBS Browser Source FPS**: OBS renders the source at its own rate (the OBS video FPS, or "Use custom frame
  rate"). That caps what viewers see. A 60 FPS display in a 30 FPS source looks like 30 FPS.

## Run statistics (complete broadcast layouts)
A theme can be a whole broadcast overlay in one OBS Browser Source: timer, splits, and the session's statistics.
```js
LinuXSplit.onStats(s => {
  if (!s) return;                       // statistics turned off in Settings → Run statistics
  attempts.textContent = s.run.attempts; // today, for this game and category
  resets.textContent = s.run.resets;
  died.textContent = s.run.lastResetSplitName || "-";
});
```
The numbers are counted once by LinuXSplit and saved, so refreshing OBS, several displays and restarts all show the
same values. A statistics day starts at the rollover time (default 06:00). Existing themes need no changes.

## Transparency (OBS)
- Leave `html` and `body` without a background. Whatever you leave transparent stays transparent when the display's
  **Transparent background** is on.
- Semi-transparent colours (`rgba(…)`) keep their alpha.
- If you declare a colour scheme (`<meta name="color-scheme" content="dark">` or CSS `color-scheme`), the API
  reports it so the display can avoid the browser's opaque backdrop. This needs `/api/v1/lxs.js` to be included.
- Details: [../web-displays.md](../web-displays.md#transparency-obs).

## Sandbox (what themes cannot do)
Themes run in a sandboxed iframe on a separate origin with a strict Content-Security-Policy:
- no network access (no `fetch`, WebSocket or external images, fonts or scripts), only files from your package;
- no access to the display page, cookies, storage of other origins, files or processes;
- no timer control: the API is read-only and data arrives through `postMessage`.

Bundle everything your theme needs.

## Testing
1. Zip the folder's contents (`manifest.json` at the top level).
2. Web Displays → import the theme → create a display with it. Open the display URL in a browser, or add it to OBS.
3. Start a run, split, pause and reset. Try 60/30/15 FPS and Seconds only, with Transparent on and off.
4. Reload after changes. In OBS, use "Refresh cache of current page".
5. Optional: validate it as a community package (see [../community/authoring.md](../community/authoring.md)).

`docs/web-themes/alpha-test` is a test theme for transparency checks (opaque, 50% and transparent regions).
