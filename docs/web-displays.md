# Web displays, OBS overlays and web themes (Phase 7)

LinuXSplit can show its timer in browsers: OBS browser sources, a second monitor, a phone, or a second
(streaming) PC. There is one timer: the desktop app's engine. Browsers only display it.

## Quick start (OBS on the same PC)
1. Right-click the timer → **Streaming & Integrations → Web Displays (OBS)…** → **Start server**.
2. **New display**. Choose a layout (your timer's layout, a saved layout, a Split Ring layout or an imported
   theme), tick **Transparent background** for overlays, choose the update rate.
3. **Copy URL**. In OBS: Sources → + → Browser → paste the URL; set the width/height to the display's size.
   The URL field hides the secret part as dots (so it does not show up in screenshots or streams); **Show** reveals
   it. Copy URL always copies the full URL.

**Duplicate** makes a copy of the selected display with its own URL. **Remove…** and **New URL…** ask first,
because the old URL stops working in OBS.

## Two PCs (gaming PC + streaming PC)
1. On the gaming PC: Web Displays → tick **Allow other devices on my network (LAN)** and confirm.
2. Use the LAN URL (shown in the URL field) in OBS on the streaming PC.
3. The gaming PC keeps autosplitting and timing; the streaming PC only receives display data. LinuXSplit never
   changes firewalls or routers: if a firewall blocks the port (default 27455, themes 27456), open it yourself
   for your local network only. Do not forward these ports to the internet.

## Behaviour
- Displays reconnect on their own (LinuXSplit or OBS restarts) and receive the full state immediately.
- If no message arrives for 3 seconds (heartbeats come every second), the display dims, shows
  **Disconnected** and stops the running digits instead of counting on.
- Update rates: see [Update rate](#update-rate-fps) below.
- Unsupported pieces of a layout (e.g. LiveSplit components that LinuXSplit does not support, or the Manual
  Game Time input, which is read-only in browsers) are listed under **Compatibility** in Web Displays.

## Update rate (FPS)
The **Update rate** of a display sets how often the running timer digits are redrawn in the browser:
- **60 FPS**: on animation frames, at most 60 a second (also on 120/144 Hz monitors).
- **30 FPS** / **15 FPS**: evenly spaced redraws.
- **Seconds only**: one redraw just after each displayed second begins; timers show no decimals.

Details:
- Changes apply immediately to displays that are already open (OBS keeps the page open); no reload is needed.
- Nothing is redrawn while the timer is stopped, paused, finished or disconnected. Redrawing resumes on its own.
- Accuracy does not depend on the rate. Every redraw computes the time from LinuXSplit's authoritative timing basis.
  A lower rate only shows fewer intermediate values; it never delays or shifts the time, and splits are never
  "rounded" to a frame.
- Lower rates use less browser CPU. Seconds only uses the least.

Other frame rates are separate from this setting:
- **OBS Browser Source FPS.** OBS renders the browser source at its own rate: the OBS video FPS, or the source's
  **Use custom frame rate** value. That is the most you can see on stream. A 60 FPS display in a 30 FPS source looks
  like 30 FPS. Compare rates in a normal browser window, or set the source's frame rate to 60.
- **CSS animations and video in a theme.** Transitions, `@keyframes` and videos run at the browser's own rate. They
  are not limited by the update rate.
- **Theme scripts with their own timers.** A theme loop using `requestAnimationFrame` or `setInterval` ignores the
  update rate. Use `LinuXSplit.onFrame` instead (see below).


## Protocol (version 1, read-only)
- `GET /d/{token}/` — the display page (renderer, first snapshot inlined).
- `WS /d/{token}/ws` — messages from LinuXSplit:
  - `{"type":"snapshot","v":1,"seq":…,"now":…,"display":{…},"timer":{phase,method,basis},"layout":{…},"state":{…}}`
    after every timer event and, while running, when visible content changes (at most every 250 ms).
  - `{"type":"hb","now":…}` every second.
  - `{"type":"error",…}` if a client sends anything but `hello`/`ping`; after three such messages the socket
    closes. There are no control commands.
- `timer.basis`: `monotonicMs`, `realMs`, `realRunning`, `gameMs`, `gameRunning`, `gameTimePaused`. Time now =
  `realMs + (serverNow − monotonicMs)` while running. Clients estimate `serverNow` from `now` fields.
- `state` is the engine's `TimerDisplayState` (schema 1): phase, timing method, comparison, run (game, category,
  attempt count, offset, and since the layout compatibility update `finishedRuns`, `platform`, `region`,
  `variables`), current split
  index, segments (split times, PB, best segment, comparison, delta, segment time, gold), sum of best, recent
  events (Start, Split, UndoSplit, SkipSplit, Pause, Resume, Reset, Finish, Gold, PersonalBest, …).
- `layout` (`kind: "layout"`): the evaluated layout (same model as the desktop renderer): components with rows
  and cells (`t` text, `c` colour, `a` alignment, `s` size, `b` bold, `r` role). Optional cell fields:
  - `f` font stack, `i` italic;
  - `c2` gradient bottom colour, `ds` decimals scale, `rb` rainbow;
  - live times: `g` game time, `d` decimals, `o` offset in ms (the shown value is time − `o`), `fm` units (`m`
    always minutes, `h` always hours, absent = automatic). A display set to Seconds only shows no decimals, whatever
    `d` says;
  - `dc` / `dc2`: the decimals' own colour (and gradient bottom).

  Rows can add `h2` (highlight gradient), `is` (icon size) and `icon` (image URL). The layout adds `shadow` (CSS
  text-shadow). All added fields are optional (protocol version 1). `kind: "theme"` points to the theme's entry
  file.

## Layout features in browser displays
Timer layouts shown in a browser (Active layout, saved layouts and the built-in Split Ring layouts) use the same
evaluator as the desktop. They show:
- fonts with fallbacks for Windows fonts, LiveSplit drop shadows and text outlines;
- layout and component opacity, borders, spacing, alternating and delta-coloured backgrounds, background images
  with their fit mode (decoded once by the browser; drawn on a separate layer);
- gradient timers with smaller decimals;
- the four delta colours, and rainbow golds (a CSS animation only on cells showing a gold);
- segment, section and game icons, served through `/d/{token}/img/{n}` like background images;
- the subsplit section timer, animated from the timing basis like the main timer at the display's update rate.

Custom HTML themes are never restyled. Details: [layout-compatibility.md](layout-compatibility.md).

## Web themes (custom HTML, CSS and JavaScript)
Developer guide: [web-themes/DEVELOPING.md](web-themes/DEVELOPING.md). Community themes can be installed from
**Community Content** ([community/README.md](community/README.md)); they go through the same validation and sandbox.
Importing a theme with the same name as an installed one replaces it, after a backup.

A theme is a `.zip` with `manifest.json` (see `docs/web-themes/example`):
```json
{ "lxsTheme": 1, "name": "My Theme", "entry": "index.html", "options": [{ "key": "accent", "label": "Accent", "default": "#ff2a3d" }] }
```
Include the API with `<script src="/api/v1/lxs.js"></script>`:
- `LinuXSplit.onSnapshot(fn)`, `LinuXSplit.onEvent(fn)` (new events: `Gold`, `PersonalBest`, `Split`, …),
  `LinuXSplit.onConnection(fn)`
- `LinuXSplit.now()` → `{ phase, realMs, gameMs, timeMs }` (interpolated), `LinuXSplit.format(ms, decimals)`
- `LinuXSplit.options` (the display's option values; strings)
- `LinuXSplit.fps` (the display's update rate: `60`, `30`, `15`, or `1` for Seconds only),
  `LinuXSplit.secondsOnly`, `LinuXSplit.formatTimer(ms, decimals)` (no decimals with Seconds only)
- `LinuXSplit.onFrame(fn)`: calls `fn(now)` at the display's update rate while time runs. With Seconds only, it calls
  once just after each displayed second. It also calls once after every snapshot and on reconnect, so stopped values
  are drawn. It stops while the timer is not running or LinuXSplit is disconnected, and follows rate changes live.
  It returns a function that unsubscribes.

FPS-aware timer drawing (as in `docs/web-themes/example/theme.js`):
```js
LinuXSplit.onFrame(now => {
  const text = LinuXSplit.formatTimer(now.timeMs, 2);   // "1:23.45", or "1:23" with Seconds only
  if (time.textContent !== text) time.textContent = text; // skip DOM writes that change nothing
});
```
Older themes with their own `requestAnimationFrame` or `setInterval` loop still work, but they ignore the update rate
and keep running while the timer is stopped.
Use relative paths for images, fonts and sounds inside the package.

### Transparency (OBS)

With **Transparent background** on, the display page (both `<html>` and `<body>`) and the theme frame are
transparent. Whatever the theme leaves transparent stays transparent in OBS, and semi-transparent colours keep their
alpha. To get this, keep `html` and `body` without a background in your theme (as `docs/web-themes/example` does).
With the setting off, the display's dark background shows behind the theme. The setting applies immediately, even
while OBS keeps the page open.

A theme may declare a colour scheme (`<meta name="color-scheme" content="dark">` or CSS `color-scheme`). The theme API
script reports it, and the display page uses the same scheme for the frame. Without that, Chromium (and OBS's browser
source) paint an opaque backdrop behind a frame whose colour scheme differs from the page. Themes must include
`/api/v1/lxs.js` for this, as they already do to receive timer data.

`docs/web-themes/alpha-test` is a test theme with opaque, 50% and fully transparent regions. The automated test
renders it through the real display page in a headless Chromium-based browser and checks the PNG alpha values. The
developer command `LinuxSplit.Probe browser-shot <local display URL> out.png` takes the same kind of screenshot.

### Limits and validation
Up to 20 MiB and 500 files, 5 MiB per file. File names: letters, digits, `_`, `-`, `.`; no hidden files,
`..`, absolute paths or backslashes. Allowed types: HTML, CSS, JS, JSON, text, PNG/JPEG/GIF/WebP/SVG/ICO,
WOFF/WOFF2/TTF/OTF, MP3/OGG/WAV, WebM/MP4. Nothing in a theme is ever executed by LinuXSplit itself.

## Security
- The server is **off by default** and listens on **localhost only** unless LAN is allowed (with a warning).
  In localhost mode, requests with other host names are refused (DNS rebinding).
- Display URLs contain a 128-bit secret. They are **read-only**: no request can start, split or reset the timer
  (timer control stays with hotkeys and the app; LiveSplit Server-style control is Phase 13).
  **New URL** revokes a URL and disconnects it; removing or disabling a display does the same.
- WebSockets must come from the display page's own origin.
- Themes are untrusted: served from a separate port (separate origin), in an iframe with `sandbox="allow-scripts"`
  and a CSP with `connect-src 'none'` (no network, no WebSocket), `default-src 'self'`, and
  `frame-ancestors` limited to the display page. They only receive read-only data by `postMessage` and cannot
  reach files, processes, the timer or other displays.
- **Limitations**: traffic is plain HTTP (no TLS) — on a LAN anyone who can see the traffic or knows a URL can
  watch the timer. Use LAN access only on trusted networks. Exported configurations do not contain display URLs.

## Statistics in snapshots
Every snapshot has a `stats` field (or `null` when statistics are off): today's attempts, resets, completed runs,
PBs, golds and the last reset split, for the current run and for all games. Themes read it with `LinuXSplit.stats`
and `LinuXSplit.onStats(fn)`. See [web-themes/DEVELOPING.md](web-themes/DEVELOPING.md) and
[integrations.md](integrations.md).

## Investigating OBS (open issues)
Three real-world OBS observations are **still open**:
- gameplay transparency appearing opaque;
- update rates in OBS;
- long-running browser CPU/GPU use.

Headless browser tests pass, but they do not reproduce OBS, so none of these is considered fixed. To collect data
inside OBS:
1. Add `?diag=1` to the display URL in the Browser Source (only while testing). A small box shows:
   - redraws per second of the timer;
   - animation frames per second;
   - the update rate;
   - OBS's browser version;
   - the computed backgrounds of `html`, `body` and the layout root (all should be `rgba(0, 0, 0, 0)` with
     Transparent on);
   - the colour scheme.
2. LinuXSplit's log records the user agent of every OBS Browser Source that loads a display.
3. Things to compare:
   - **Browser Source options:** "Custom frame rate", "Shutdown source when not visible", "Refresh browser when
     scene becomes active".
   - **OBS settings:** Settings → Advanced → "Browser Source Hardware Acceleration".
   - **Scene setup:** the source's blending mode, and whether a filter (e.g. Color Key) is applied.
   - **Built-in layouts versus themes:** the `alpha-test` theme in `docs/web-themes/alpha-test` shows opaque, 50% and
     transparent areas.
4. **Long-running use:** watch the OBS browser process in a system monitor over an hour, at 60/30/15 FPS and Seconds
   only.

Hypotheses to check (not confirmed):
- OBS's Linux browser source composites differently with hardware acceleration on or off.
- OBS's own frame rate caps what a display can show.
- Scene filters change the alpha.

Results go into docs/MANUAL_TESTING_PHASE13.md (O.1–O.4).

