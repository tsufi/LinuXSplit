// LinuXSplit browser display (protocol v1). Read-only: renders snapshots from the authoritative timer engine and
// animates timer digits locally from the timing basis. It never computes run state itself.
(() => {
  "use strict";
  const boot = JSON.parse(document.getElementById("lxs-boot").textContent);
  const root = document.getElementById("lxs-root");
  const status = document.getElementById("lxs-status");
  let snap = null, samples = [], offset = 0, lastMessage = performance.now(), stale = false;
  let timerCells = [], structure = "", theme = null, themeReady = false;

  // Same output as LinuxSplit.Layout.TimeFormat.Timer: truncated to the shown decimals (display only); digits
  // "m" always shows minutes (0:15.23), "h" always hours (0:00:15.23), otherwise automatic.
  function format(ms, decimals, digits) {
    if (ms === null || ms === undefined) return "-";
    const neg = ms < 0, t = Math.abs(ms), totalSeconds = Math.floor(t / 1000);
    const h = Math.floor(totalSeconds / 3600), m = Math.floor(totalSeconds / 60) % 60, s = totalSeconds % 60;
    let frac = "";
    if (decimals > 0) frac = "." + String(Math.floor((t % 1000) / Math.pow(10, 3 - decimals))).padStart(decimals, "0");
    const sign = neg ? "−" : "";
    if (h >= 1 || digits === "h") return `${sign}${h}:${String(m).padStart(2, "0")}:${String(s).padStart(2, "0")}${frac}`;
    if (m >= 1 || totalSeconds >= 60 || digits === "m") return `${sign}${m}:${String(s).padStart(2, "0")}${frac}`;
    return `${sign}${s}${frac}`;
  }

  // Server clock offset: serverNow - clientNow, minus network delay. The largest recent sample has the least delay.
  function sample(serverNow) {
    samples.push(serverNow - performance.now());
    if (samples.length > 20) samples.shift();
    offset = Math.max(...samples);
    lastMessage = performance.now();
    setStale(false);
  }

  function times() {
    const b = snap.timer.basis;
    const elapsed = (performance.now() + offset) - b.monotonicMs;
    return {
      real: b.realMs === null ? null : b.realMs + (b.realRunning ? elapsed : 0),
      game: b.gameMs === null ? null : b.gameMs + (b.gameRunning ? elapsed : 0),
    };
  }

  function setStale(value) {
    if (stale === value) return;
    stale = value;
    document.documentElement.classList.toggle("lxs-stale", value);
    status.hidden = !value;
    if (theme && themeReady) theme.contentWindow.postMessage({ lxs: 1, type: "connection", connected: !value }, "*");
  }

  function applyDisplay(d) {
    const scale = d.scale || 1;
    root.style.transform = scale !== 1 ? `scale(${scale})` : "";
    if (d.width > 0) root.style.width = (d.width / scale) + "px"; else root.style.width = (100 / scale) + "vw";
    if (d.height > 0) root.style.height = (d.height / scale) + "px"; else root.style.height = (100 / scale) + "vh";
  }

  function structureKey(layout) {
    return layout.direction + "|" + layout.components.map(c => c.rows.map(r =>
      (r.is > 0 ? "i" : "") + (r.gr ? "g" : "") + (r.dt ? "t" : "") + r.cells.map(x => x.ds || x.dc ? "d" : "c").join("") + (r.sep ? "s" : "")).join(",")).join("/");
  }

  function cellClass(cell) {
    return "lxs-cell " + cell.a + (cell.r === "timer" ? " timer" : "") + (cell.c2 ? " gradient" : "") + (cell.rb ? " rainbow" : "");
  }

  // "1px 1px 0 c, 2px 2px 0 c" → two drop-shadow filters (text-shadow does not work on gradient-filled text).
  function shadowFilter(shadow) {
    return shadow.split(/,(?![^(]*\))/).map(x => `drop-shadow(${x.trim()})`).join(" ");
  }

  // Sets a cell's text; split cells get the digits and the decimals (from the last ".") separately.
  function setText(e, text, split) {
    if (!split) { if (e.textContent !== text) e.textContent = text; return; }
    const dot = text.lastIndexOf(".");
    const big = dot > 0 ? text.slice(0, dot) : text, small = dot > 0 ? text.slice(dot) : "";
    if (e.firstChild.textContent !== big) e.firstChild.textContent = big;
    if (e.lastChild.textContent !== small) e.lastChild.textContent = small;
  }

  // Builds the DOM once per structure; later snapshots only update texts and styles that changed.
  function render(s) {
    applyDisplay(s.display);
    // Follow the Transparent setting live (OBS keeps the page open when it is changed).
    document.documentElement.classList.toggle("lxs-transparent", !!s.display.transparent);
    document.body.classList.toggle("lxs-transparent", !!s.display.transparent);
    const layout = s.layout;
    if (layout.kind === "theme") { renderTheme(s); return; }
    if (theme) { theme.remove(); theme = null; themeReady = false; }
    root.className = layout.direction === "horizontal" ? "horizontal" : "";
    const font = s.display.font || layout.font;
    if (root.style.fontFamily !== font) root.style.fontFamily = font;
    root.style.background = s.display.transparent ? "transparent" : (layout.background || "");
    set(root.style, "textShadow", "");
    // Layout styling: opacity, border, padding, spacing between components, insets and column spacing.
    root.style.setProperty("--lxs-op", layout.opacity < 1 ? String(layout.opacity) : "1");
    set(root.style, "border", layout.border || "");
    set(root.style, "padding", layout.pad ? layout.pad + "px" : "");
    set(root.style, "gap", layout.gap ? layout.gap + "px" : "");
    const cellGap = layout.cellGap ?? 8, inset = layout.inset ?? 6;
    root.style.setProperty("--lxs-cellpad", (cellGap / 2) + "px");
    image(root, layout.img);
    const key = structureKey(layout);
    if (key !== structure) {
      structure = key;
      root.textContent = "";
      for (const comp of layout.components) {
        const c = document.createElement("div");
        c.className = "lxs-comp";
        for (const row of comp.rows) {
          const r = document.createElement("div");
          r.className = "lxs-row";
          if (row.is > 0) { const icon = document.createElement("span"); icon.className = "lxs-icon"; r.appendChild(icon); }
          if (row.gr) { r.className = "lxs-row lxs-graph"; r.appendChild(document.createElementNS(SVG, "svg")); }
          if (row.dt) r.className = "lxs-row lxs-detailed";
          for (const cell of row.cells) {
            const e = document.createElement("span");
            // Smaller decimals (LiveSplit timers): digits and decimals in two spans on one baseline.
            if (cell.ds || cell.dc) { e.appendChild(document.createElement("span")); e.appendChild(document.createElement("span")); }
            r.appendChild(e);
          }
          c.appendChild(r);
        }
        root.appendChild(c);
      }
    }
    timerCells = [];
    layout.components.forEach((comp, ci) => {
      const c = root.children[ci];
      c.classList.toggle("fill", !!comp.fill);
      set(c.style, "background", comp.background || "");
      set(c.style, "padding", `${comp.padding}px ${Math.max(0, inset - cellGap / 2)}px`);
      image(c, comp.img);
      set(c.style, "textShadow", comp.sh || "none");
      set(c.style, "opacity", comp.op ? String(comp.op) : "");
      set(c.style, "border", comp.bd || "");
      set(c.style, "minHeight", comp.mh ? comp.mh + "px" : "");
      set(c.style, "justifyContent", comp.va || "");
      set(c.style, "flex", comp.hw ? `0 0 ${comp.hw}px` : "");
      comp.rows.forEach((row, ri) => {
        const r = c.children[ri];
        set(r.style, "height", row.height + "px");
        // The highlight over the row's own background (alternating or subsplit rows); solid colours as one-colour gradients so they layer.
        const layers = [];
        if (row.h) layers.push(`linear-gradient(to bottom, ${row.h}, ${row.h2 || row.h})`);
        if (row.f) layers.push(row.f.startsWith("linear") ? row.f : `linear-gradient(${row.f}, ${row.f})`);
        set(r.style, "background", layers.length === 1 && !row.h2 && row.h && !row.f ? row.h : layers.join(", "));
        set(r.style, "paddingLeft", (row.indent || 0) + "px");
        if (row.gr) { drawGraph(r.firstChild, row.gr); return; }
        // Detailed Timer: the upper part, then the two comparison lines (0 px when hidden) beside the segment timer.
        if (row.dt) set(r.style, "gridTemplateRows", `${row.dt[0]}px ${row.dt[1]}px ${row.dt[2]}px`);
        const first = row.is > 0 ? 1 : 0;
        if (first) {
          const icon = r.children[0];
          set(icon.style, "width", row.is + "px");
          set(icon.style, "height", row.is + "px");
          set(icon.style, "backgroundImage", row.icon ? `url("${row.icon}")` : "");
          set(icon.style, "alignSelf", row.is > row.height ? "flex-start" : "center");
        }
        row.cells.forEach((cell, k) => {
          const e = r.children[k + first];
          const cls = cellClass(cell);
          if (e.className !== cls) e.className = cls;
          // Gradient text (LiveSplit timer gradient): the colours fill the glyphs; the shadow becomes a filter.
          set(e.style, "color", cell.c2 ? "transparent" : cell.c);
          set(e.style, "backgroundImage", cell.c2 ? `linear-gradient(to bottom, ${cell.c}, ${cell.c2})` : "");
          set(e.style, "filter", cell.c2 && comp.sh ? shadowFilter(comp.sh) : "");
          // LiveSplit's text outline: a stroke under the glyphs, 2.1 px + 5.5 % of the text size wide.
          set(e.style, "webkitTextStroke", comp.ol ? `${(2.1 + cell.s * 0.055).toFixed(2)}px ${comp.ol}` : "");
          set(e.style, "paintOrder", comp.ol ? "stroke fill" : "");
          set(e.style, "textShadow", cell.c2 ? "none" : "");
          set(e.style, "fontSize", cell.s + "px");
          set(e.style, "fontWeight", cell.b ? "700" : "400");
          set(e.style, "fontStyle", cell.i ? "italic" : "");
          set(e.style, "fontFamily", cell.f || "");
          const split = !!(cell.ds || cell.dc);
          if (split) {
            const small = e.lastChild;
            set(small.style, "fontSize", (cell.s * (cell.ds || 1)) + "px");
            // Own decimals colour (optionally a gradient); otherwise the cell's colour or gradient shows through.
            set(small.style, "color", cell.dc ? (cell.dc2 ? "transparent" : cell.dc) : "");
            set(small.style, "backgroundImage", cell.dc2 ? `linear-gradient(to bottom, ${cell.dc}, ${cell.dc2})` : "");
            if (small.className !== (cell.dc2 ? "gradient" : "")) small.className = cell.dc2 ? "gradient" : "";
          }
          if (cell.g !== undefined) timerCells.push({ e, g: cell.g, d: cell.d, o: cell.o || 0, fm: cell.fm || "", ds: split, fallback: cell.t });
          else setText(e, cell.t, split);
        });
      });
    });
    drawTimers();
  }

  function set(style, prop, value) { if (style[prop] !== value) style[prop] = value; }

  // A background image on its own layer (::before), so its opacity does not fade the colour or the content.
  function image(e, img) {
    const key = img ? JSON.stringify(img) : "";
    if (e._img === key) return;
    e._img = key;
    e.classList.toggle("lxs-img", !!img);
    e.classList.toggle("lxs-blur", !!img && img.b > 0);
    if (!img) return;
    e.style.setProperty("--lxs-img", `url("${img.u}")`);
    e.style.setProperty("--lxs-img-size", img.sz);
    e.style.setProperty("--lxs-img-pos", img.p);
    e.style.setProperty("--lxs-img-repeat", img.r);
    e.style.setProperty("--lxs-img-op", String(img.o));
    e.style.setProperty("--lxs-img-blur", "0px");
    if (img.b > 0) blurImage(e, img, key);
  }

  // LiveSplit's image blur is measured in pixels of the source image: once the image's own size is known, convert it
  // to the size it is drawn at (cover, contain, stretched or original size). The blurred layer is drawn once by the
  // browser (it does not change while the timer runs).
  const naturalSizes = new Map();
  function blurImage(e, img, key) {
    const apply = size => {
      if (e._img !== key || !size) return;
      const w = e.clientWidth || 1, h = e.clientHeight || 1, sx = w / size[0], sy = h / size[1];
      const scale = img.sz === "cover" ? Math.max(sx, sy) : img.sz === "contain" ? Math.min(sx, sy) : img.sz === "100% 100%" ? (sx + sy) / 2 : 1;
      e.style.setProperty("--lxs-img-blur", `${Math.round(img.b * scale * 100) / 100}px`);
    };
    if (naturalSizes.has(img.u)) return apply(naturalSizes.get(img.u));
    const probe = new Image();
    probe.onload = () => { naturalSizes.set(img.u, [probe.naturalWidth, probe.naturalHeight]); apply(naturalSizes.get(img.u)); };
    probe.src = img.u;
  }

  // Pace graph (LiveSplit's Graph): geometry comes from the server, drawn as SVG. The SVG is rebuilt only when the
  // graph changes (the server rounds positions, so a running timer does not change it every frame).
  const SVG = "http://www.w3.org/2000/svg";
  function drawGraph(svg, g) {
    const key = JSON.stringify(g);
    if (svg._key === key) return;
    svg._key = key;
    svg.setAttribute("viewBox", `0 0 ${g.w} ${g.h}`);
    svg.setAttribute("preserveAspectRatio", "none");
    svg.setAttribute("width", "100%");
    svg.setAttribute("height", g.h);
    const parts = [
      `<rect x="0" y="0" width="${g.w}" height="${Math.max(0, g.m)}" fill="${g.b}"/>`,
      `<rect x="0" y="${g.m}" width="${g.w}" height="${Math.max(0, g.h - g.m)}" fill="${g.a}"/>`,
    ];
    for (const x of g.gx) parts.push(`<line x1="${x}" y1="0" x2="${x}" y2="${g.h}" stroke="${g.gc}" stroke-width="${g.gw}"/>`);
    for (const y of g.gy) parts.push(`<line x1="0" y1="${y}" x2="${g.w}" y2="${y}" stroke="${g.gc}" stroke-width="${g.gw}"/>`);
    for (const f of g.f) parts.push(`<polygon points="${f.p}" fill="${f.c}"/>`);
    for (const [x1, y1, x2, y2, c, dot] of g.l) {
      for (let k = 1; k <= 3; k++) parts.push(`<line x1="${x1 + 1}" y1="${y1 + k * g.sd}" x2="${x2 + 1}" y2="${y2 + k * g.sd}" stroke="${g.s}" stroke-width="${g.lw}" stroke-linecap="round"/>`);
      parts.push(`<line x1="${x1}" y1="${y1}" x2="${x2}" y2="${y2}" stroke="${c}" stroke-width="${g.lw}" stroke-linecap="round"/>`);
      if (!dot) continue;
      for (let k = 1; k <= 3; k++) parts.push(`<circle cx="${x1 + 1}" cy="${y1 + k * g.sd}" r="2.5" fill="${g.s}"/>`);
      parts.push(`<circle cx="${x1}" cy="${y1}" r="2.5" fill="${c}"/>`);
    }
    svg.innerHTML = parts.join("");
  }

  function drawTimers() {
    if (!snap || stale) return;
    const t = times();
    const secondsOnly = rate() === 1;
    for (const cell of timerCells) {
      const value = cell.g ? t.game : t.real;
      // Seconds only (a display setting) hides the decimals; the saved layout keeps its precision.
      const text = value === null ? cell.fallback : format(value - cell.o, secondsOnly ? 0 : cell.d, cell.fm);
      setText(cell.e, text, cell.ds);
    }
  }

  // Redraw loop: only while time runs and the connection is live, at the display's rate. 60 FPS follows animation
  // frames (capped at 60 a second on faster monitors); 30 and 15 FPS use evenly spaced timers; Seconds only redraws
  // just after each displayed second of the running time begins. Exactly one loop exists at a time: heartbeats and
  // snapshots never add a second one. The time itself always comes from the timing basis, never from frame counts.
  let loopFps = 0, loopTimer = 0, loopRaf = 0, nextFrameAt = 0;
  function rate() { const f = snap && snap.display.fps; return f >= 60 ? 60 : f >= 30 ? 30 : f >= 15 ? 15 : f >= 1 ? 1 : 30; }
  function stopLoop() { clearTimeout(loopTimer); cancelAnimationFrame(loopRaf); loopTimer = loopRaf = 0; loopFps = 0; }

  // Milliseconds until a running clock shows its next whole second (values are truncated toward zero).
  function untilNextSecond() {
    const t = times(), b = snap.timer.basis;
    let wait = 1000;
    for (const [v, on] of [[t.real, b.realRunning], [t.game, b.gameRunning]]) {
      if (!on || v === null) continue;
      const into = ((v % 1000) + 1000) % 1000;
      wait = Math.min(wait, v >= 0 ? 1000 - into : (into === 0 ? 1000 : into));
    }
    return wait + 2;
  }

  function tick() {
    drawTimers();
    if (loopFps === 1) loopTimer = setTimeout(tick, untilNextSecond());
    else { const ms = 1000 / loopFps, now = performance.now(); loopTimer = setTimeout(tick, (Math.round(now / ms) + 1) * ms - now); } // next slot, never twice per slot
  }

  function frame(ts) {
    loopRaf = requestAnimationFrame(frame);
    if (ts < nextFrameAt - 2) return; // faster monitor: skip until the next 1/60 s
    nextFrameAt = Math.max(nextFrameAt + 1000 / 60, ts + 1000 / 120); // resynchronises after a stall
    drawTimers();
  }

  // restart: re-align the loop (a snapshot can change the timing basis, e.g. after a split or resume).
  function schedule(restart) {
    // A hidden page (background tab, minimised window) draws nothing; it redraws at once when shown again.
    const running = !!snap && !stale && !document.hidden && timerCells.length > 0 && (snap.timer.basis.realRunning || snap.timer.basis.gameRunning);
    const fps = running ? rate() : 0;
    if (fps === loopFps && !(restart && fps === 1)) return;
    stopLoop();
    if (!fps) return;
    loopFps = fps;
    if (fps === 60) { nextFrameAt = 0; loopRaf = requestAnimationFrame(frame); }
    else tick();
  }

  document.addEventListener("visibilitychange", () => { if (!document.hidden) drawTimers(); schedule(true); });

  // Custom themes run in a sandboxed iframe on a separate origin and only receive messages.
  function renderTheme(s) {
    root.textContent = "";
    structure = "";
    timerCells = [];
    const src = boot.themeOrigin + s.layout.entry;
    if (!theme || theme.dataset.src !== src) {
      if (theme) theme.remove();
      theme = document.createElement("iframe");
      theme.className = "lxs-theme";
      theme.setAttribute("sandbox", "allow-scripts");
      theme.setAttribute("referrerpolicy", "no-referrer");
      theme.dataset.src = src;
      theme.src = src;
      themeReady = false;
      document.body.appendChild(theme);
    }
    postTheme();
  }

  function postTheme() {
    if (!theme || !themeReady || !snap) return;
    theme.contentWindow.postMessage({ lxs: 1, type: "snapshot", snapshot: snap, offset: offset, clientNow: performance.now() }, "*");
  }

  window.addEventListener("message", e => {
    // Only the theme frame may talk to this page, and only to say it is ready.
    if (!theme || e.source !== theme.contentWindow || !e.data || e.data.lxs !== 1 || e.data.type !== "ready") return;
    // Match the theme's colour scheme (validated: keywords only), so the browser does not paint an opaque backdrop
    // behind the frame; transparent theme areas then stay transparent in OBS.
    const scheme = typeof e.data.colorScheme === "string" && /^(normal|light|dark|only|\s)+$/.test(e.data.colorScheme) ? e.data.colorScheme : "normal";
    theme.style.colorScheme = scheme;
    themeReady = true;
    postTheme();
  });

  function onSnapshot(s) {
    sample(s.now);
    snap = s;
    render(s);
    postTheme();
    schedule(true);
  }

  let socket = null, backoff = 500;
  function connect() {
    const url = (location.protocol === "https:" ? "wss://" : "ws://") + location.host + boot.ws;
    socket = new WebSocket(url);
    socket.onopen = () => { backoff = 500; socket.send(JSON.stringify({ type: "hello", v: 1 })); };
    socket.onmessage = ev => {
      let m;
      try { m = JSON.parse(ev.data); } catch { return; }
      if (m.type === "snapshot") onSnapshot(m);
      else if (m.type === "hb" || m.type === "pong") { sample(m.now); if (theme && themeReady) theme.contentWindow.postMessage({ lxs: 1, type: "clock", offset, clientNow: performance.now() }, "*"); schedule(); }
    };
    socket.onclose = () => { socket = null; setTimeout(connect, backoff); backoff = Math.min(backoff * 2, 5000); };
    socket.onerror = () => { try { socket.close(); } catch { } };
  }

  // No message for 3 s (heartbeats come every second): show "Disconnected" and stop the running digits.
  setInterval(() => {
    if (performance.now() - lastMessage > 3000) { setStale(true); schedule(); }
  }, 500);

  // Diagnostics for real OBS problems (open the display URL with ?diag=1): what OBS's embedded browser really does.
  // Shows measured timer redraws per second, animation frames per second, the browser version, and the computed
  // backgrounds of html/body/root (transparency). Display-only; nothing is sent anywhere.
  if (/[?&]diag=1\b/.test(location.search)) {
    const box = document.createElement("div");
    box.id = "lxs-diag";
    box.style.cssText = "position:fixed;right:4px;bottom:4px;z-index:20;font:11px monospace;color:#fff;background:rgba(0,0,0,.75);padding:4px 6px;white-space:pre;pointer-events:none";
    document.body.appendChild(box);
    let redraws = 0, frames = 0;
    new MutationObserver(m => { redraws += m.length; }).observe(root, { subtree: true, characterData: true, childList: true });
    (function count() { frames++; requestAnimationFrame(count); })();
    setInterval(() => {
      const bg = el => getComputedStyle(el).backgroundColor;
      const ua = navigator.userAgent.match(/(OBS[^ ]*|Chrome\/[0-9.]+)/g) || [navigator.userAgent];
      box.textContent = `redraws/s ${redraws}  rAF/s ${frames}  rate ${rate()}\n${ua.join(" ")}\nhtml ${bg(document.documentElement)} body ${bg(document.body)} root ${bg(root)}\n` +
        `transparent ${!!(snap && snap.display.transparent)}  scheme ${getComputedStyle(document.documentElement).colorScheme}`;
      redraws = 0; frames = 0;
    }, 1000);
  }

  // Read-only, for automated parity tests with the desktop formatter.
  Object.defineProperty(window, "lxsFormat", { value: format });

  if (boot.snapshot && boot.snapshot.layout) onSnapshot(boot.snapshot);
  connect();
})();
