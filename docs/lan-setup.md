# LAN setup and troubleshooting (dual-PC streaming)

Use this to show LinuXSplit's web displays in OBS on a second computer (the streaming PC). Tested by the user on
2026-12-02: dual-PC OBS works without noticeable delay once TCP 27455–27456 are allowed for the streaming PC.

LinuXSplit **never** changes firewall or router settings, never asks for administrator rights, and never sets up port
forwarding. It shows you what to run; you decide.

## Steps
1. **Web Displays:** Start the server and turn on **Allow LAN access** (you are asked to confirm).
2. **Settings → Web Displays → Dual-PC streaming:** it shows:
   - the **ports**: displays on the server port (default 27455), themes on that port + 1 (27456);
   - **this computer's addresses** (e.g. 192.168.1.100);
   - the **firewalls found** (ufw, firewalld, nftables) and whether they are active.
3. Enter the streaming PC's address (e.g. `192.168.1.50`) or your local network (`192.168.1.0/24`), choose your
   firewall, and copy the command. Run it in a terminal; it uses `sudo`:
   ```
   sudo ufw allow from 192.168.1.50 to any port 27455:27456 proto tcp comment 'LinuXSplit web displays'
   sudo firewall-cmd --permanent --add-rich-rule='rule family="ipv4" source address="192.168.1.50" port port="27455-27456" protocol="tcp" accept'
   sudo firewall-cmd --reload
   ```
   - nftables rules depend on your ruleset (the command assumes the common `inet filter` table).
   - Windows Firewall guidance is included for LinuXSplit on Windows in the future.
4. Web Displays → copy a display's **LAN URL** (`http://192.168.1.100:27455/d/<token>/`) → in OBS on the streaming
   PC: Sources → + → Browser → URL.
5. Back in Settings, the status changes from **Listening** (the server accepts LAN connections) to **Verified**: a
   display was really loaded from the other computer, with its address and time. *Listening* alone does not prove that
   the firewall lets the other PC in.

The LiveSplit Server (16834) and the integration API (27458) have their own LAN switches. Include their ports only if
you enabled their LAN access; their control from the network always needs a token.

## Troubleshooting
| Symptom | Check |
|---|---|
| OBS shows "Unable to connect" / blank | Is the status **Listening**? (LAN access on.) Can the streaming PC reach the address: `curl http://192.168.1.100:27455/` should print a short text. |
| curl times out | The firewall drops it. `sudo ufw status` / `sudo firewall-cmd --list-all`: is the rule there for the right address? Is the streaming PC's address the one you allowed (DHCP may change it; consider allowing the network)? |
| curl: connection refused | The server is not listening on the LAN, or another port is set. Check Web Displays. |
| The page loads but the theme area stays empty | Port 27456 (themes) is blocked: allow both ports. |
| Status stays **Listening** | No display was loaded from another computer yet. Refresh the Browser Source in OBS. |
| Works, then stops after a while | The LinuXSplit PC's address changed (DHCP). Give it a fixed address in your router, or update the URL. |
| Transparency or update rate look wrong in OBS | Add `?diag=1` to the display URL (for testing only) to see what OBS's browser does. See docs/web-displays.md. |

Router port forwarding is **not** needed and not recommended: displays are for your local network only.
