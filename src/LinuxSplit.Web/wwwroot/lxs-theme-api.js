// LinuXSplit theme API v1 (read-only). Include with <script src="/api/v1/lxs.js"></script> in a theme.
//   LinuXSplit.onSnapshot(fn)   fn(snapshot) after every authoritative update (see docs/web-displays.md)
//   LinuXSplit.onEvent(fn)      fn(event) for new timer events: Start, Split, UndoSplit, SkipSplit, Pause, Resume,
//                               Reset, Finish, Gold, PersonalBest, ... (event.kind)
//   LinuXSplit.onConnection(fn) fn(connected) when the display loses or regains LinuXSplit
//   LinuXSplit.now()            { phase, realMs, gameMs, timeMs } interpolated from the timing basis
//   LinuXSplit.format(ms, decimals)  "1:23.45"
//   LinuXSplit.fps              the display's update rate: 60, 30, 15, or 1 for "Seconds only"
//   LinuXSplit.secondsOnly      true for "Seconds only" (timers then show no decimals)
//   LinuXSplit.formatTimer(ms, decimals)  like format, but without decimals when secondsOnly
//   LinuXSplit.onFrame(fn)      fn(now()) at the display's update rate while time runs (once per second, just after
//                               each displayed second, for Seconds only), and once after every snapshot or reconnect.
//                               Stops while the timer is stopped/paused or disconnected. Returns a function that
//                               unsubscribes. Use it instead of your own requestAnimationFrame/setInterval loop.
//   LinuXSplit.options          the display's theme options (strings)
//   LinuXSplit.stats            today's run statistics (or null when turned off):
//                               { day, rollover, run: { attempts, resets, completed, personalBests, golds,
//                               lastResetSplitIndex, lastResetSplitName, lastResetAt }, allGames: { … } }.
//                               Counted once in LinuXSplit, so refreshes and several displays show the same numbers.
//   LinuXSplit.onStats(fn)      fn(stats) whenever the statistics change (and once on subscribing)
// Themes cannot control the timer, read files or reach the network.
(() => {
  "use strict";
  const snapshotHandlers = [], eventHandlers = [], connectionHandlers = [];
  const frameHandlers = [], statsHandlers = [];
  let statsKey = "";
  let snap = null, offset = 0, clientDelta = 0, lastEvent = 0, connected = true;
  let loopFps = 0, loopTimer = 0, loopRaf = 0, nextFrameAt = 0;
  function format(ms, decimals = 2) {
    if (ms === null || ms === undefined) return "-";
    const neg = ms < 0, t = Math.abs(ms), total = Math.floor(t / 1000);
    const h = Math.floor(total / 3600), m = Math.floor(total / 60) % 60, s = total % 60;
    const frac = decimals > 0 ? "." + String(Math.floor((t % 1000) / Math.pow(10, 3 - decimals))).padStart(decimals, "0") : "";
    const sign = neg ? "−" : "";
    if (h >= 1) return `${sign}${h}:${String(m).padStart(2, "0")}:${String(s).padStart(2, "0")}${frac}`;
    if (m >= 1) return `${sign}${m}:${String(s).padStart(2, "0")}${frac}`;
    return `${sign}${s}${frac}`;
  }
  function now() {
    if (!snap) return { phase: "NotRunning", realMs: null, gameMs: null, timeMs: null };
    const b = snap.timer.basis;
    const elapsed = (performance.now() + clientDelta + offset) - b.monotonicMs;
    const realMs = b.realMs === null ? null : b.realMs + (b.realRunning ? elapsed : 0);
    const gameMs = b.gameMs === null ? null : b.gameMs + (b.gameRunning ? elapsed : 0);
    return { phase: snap.timer.phase, realMs, gameMs, timeMs: snap.timer.method === "GameTime" ? gameMs : realMs };
  }
  function fps() { const f = snap && snap.display.fps; return f >= 60 ? 60 : f >= 30 ? 30 : f >= 15 ? 15 : f >= 1 ? 1 : 30; }
  function formatTimer(ms, decimals = 2) { return format(ms, fps() === 1 ? 0 : decimals); }

  // One redraw loop at the display's rate (same rules as the built-in display renderer).
  function draw() {
    if (!frameHandlers.length) return;
    const t = now();
    frameHandlers.slice().forEach(f => { try { f(t); } catch (x) { console.error(x); } });
  }
  function untilNextSecond() {
    const b = snap.timer.basis, t = now();
    let wait = 1000;
    for (const [v, on] of [[t.realMs, b.realRunning], [t.gameMs, b.gameRunning]]) {
      if (!on || v === null) continue;
      const into = ((v % 1000) + 1000) % 1000;
      wait = Math.min(wait, v >= 0 ? 1000 - into : (into === 0 ? 1000 : into));
    }
    return wait + 2;
  }
  function tick() {
    draw();
    if (loopFps === 1) loopTimer = setTimeout(tick, untilNextSecond());
    else { const ms = 1000 / loopFps, n = performance.now(); loopTimer = setTimeout(tick, (Math.round(n / ms) + 1) * ms - n); }
  }
  function frame(ts) {
    loopRaf = requestAnimationFrame(frame);
    if (ts < nextFrameAt - 2) return;
    nextFrameAt = Math.max(nextFrameAt + 1000 / 60, ts + 1000 / 120);
    draw();
  }
  function schedule(restart) {
    const running = !!snap && connected && frameHandlers.length > 0 && (snap.timer.basis.realRunning || snap.timer.basis.gameRunning);
    const rate = running ? fps() : 0;
    if (rate === loopFps && !(restart && rate === 1)) return;
    clearTimeout(loopTimer); cancelAnimationFrame(loopRaf); loopTimer = loopRaf = 0; loopFps = rate;
    if (!rate) return;
    if (rate === 60) { nextFrameAt = 0; loopRaf = requestAnimationFrame(frame); } else tick();
  }

  window.addEventListener("message", e => {
    if (e.source !== window.parent || !e.data || e.data.lxs !== 1) return;
    const m = e.data;
    if (m.type === "snapshot" && m.snapshot && m.snapshot.state) {
      snap = m.snapshot;
      offset = m.offset;
      clientDelta = m.clientNow - performance.now(); // parent and frame clocks share an origin time in practice
      for (const ev of snap.state.recentEvents || []) {
        if (ev.sequence > lastEvent) { lastEvent = ev.sequence; eventHandlers.forEach(f => { try { f(ev); } catch (x) { console.error(x); } }); }
      }
      snapshotHandlers.forEach(f => { try { f(snap); } catch (x) { console.error(x); } });
      const key = JSON.stringify(snap.stats || null);
      if (key !== statsKey) { statsKey = key; statsHandlers.forEach(f => { try { f(snap.stats || null); } catch (x) { console.error(x); } }); }
      draw();
      schedule(true);
    } else if (m.type === "clock") {
      offset = m.offset;
      clientDelta = m.clientNow - performance.now();
    } else if (m.type === "connection") {
      connected = !!m.connected;
      if (connected) draw();
      schedule();
      connectionHandlers.forEach(f => { try { f(!!m.connected); } catch (x) { console.error(x); } });
    }
  });
  window.LinuXSplit = Object.freeze({
    apiVersion: 1,
    onSnapshot: f => { snapshotHandlers.push(f); if (snap) f(snap); },
    onEvent: f => { eventHandlers.push(f); },
    onConnection: f => { connectionHandlers.push(f); },
    now, format, formatTimer,
    get fps() { return fps(); },
    get secondsOnly() { return fps() === 1; },
    onFrame: f => {
      frameHandlers.push(f);
      if (snap) { try { f(now()); } catch (x) { console.error(x); } }
      schedule();
      return () => { const i = frameHandlers.indexOf(f); if (i >= 0) frameHandlers.splice(i, 1); schedule(); };
    },
    get options() { return snap ? Object.freeze({ ...snap.display.options }) : {}; },
    get stats() { return snap && snap.stats ? JSON.parse(JSON.stringify(snap.stats)) : null; },
    onStats: f => { statsHandlers.push(f); if (snap) { try { f(snap.stats || null); } catch (x) { console.error(x); } } },
  });
  // Tell the display page this document's colour scheme (meta tag or CSS), so it can match it on the frame.
  function colorScheme() {
    const meta = document.querySelector('meta[name="color-scheme"]');
    const css = getComputedStyle(document.documentElement).colorScheme;
    return (css && css !== "normal" ? css : meta && meta.content) || "normal";
  }
  function ready() { window.parent.postMessage({ lxs: 1, type: "ready", colorScheme: colorScheme() }, "*"); }
  if (document.readyState === "loading") document.addEventListener("DOMContentLoaded", ready); else ready();
})();
