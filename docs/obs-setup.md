# OBS setup (single PC and dual PC)

## Single PC
1. Timer menu → Web Displays… → Start the server.
2. Add a display: a built-in layout (Classic, Minimal, Transparent OBS timer, Full splits, Horizontal bar), your
   active layout, or a custom theme. Choose an update rate (60/30/15 FPS or Seconds only) and Transparent if wanted.
3. Copy the display URL → OBS → Sources → + → Browser → paste the URL; set the width and height of the display.

The display reconnects by itself when LinuXSplit restarts. Displays are read-only: they cannot control the timer.

## Dual PC (separate streaming PC)
1. Web Displays → Allow LAN access (confirm).
2. Settings → Web Displays → Dual-PC streaming: allow TCP ports 27455–27456 for the streaming PC with the shown
   firewall command (you run it; LinuXSplit never changes the firewall). See [lan-setup.md](lan-setup.md).
3. Use the display's LAN URL in OBS on the streaming PC. The status changes to **Verified** once it loads.

Dual-PC operation has been tested without noticeable delay.

## Known OBS issues (open)
- Transparency over gameplay may look opaque in OBS although browser tests pass (workaround: a pure green
  background with OBS Color Key).
- Update rates in OBS need verification (workaround: the Browser Source's custom frame rate).
- Long-running CPU/GPU use is not measured yet.

Add `?diag=1` to a display URL to see what OBS's browser does
([web-displays.md](web-displays.md#investigating-obs-open-issues)).
