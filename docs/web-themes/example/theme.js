// Example theme (API v1, read-only). Draws the timer at the display's update rate (60/30/15 FPS or Seconds only)
// from the authoritative timing basis; LinuXSplit.onFrame stops drawing while the timer is stopped or disconnected.
const time = document.getElementById("time"), split = document.getElementById("split");
LinuXSplit.onSnapshot(s => {
  const i = s.state.currentSplitIndex, seg = s.state.segments[i];
  split.textContent = seg ? seg.name : s.timer.phase;
  time.style.color = LinuXSplit.options.accent || "";
});
LinuXSplit.onEvent(e => {
  if (e.kind === "Gold") { document.body.classList.add("gold"); setTimeout(() => document.body.classList.remove("gold"), 1500); }
});
LinuXSplit.onConnection(ok => document.body.classList.toggle("offline", !ok));
LinuXSplit.onFrame(now => {
  const text = LinuXSplit.formatTimer(now.timeMs, 2); // no decimals for Seconds only
  if (time.textContent !== text) time.textContent = text; // skip DOM writes that change nothing
});
