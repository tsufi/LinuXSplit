# External integrations

LinuXSplit can be used by speedrunning tools, stream bots and other applications in two ways:
- the **LiveSplit Server**, compatible with tools written for LiveSplit;
- the **integration API**, LinuXSplit's own versioned JSON/WebSocket interface.

Both are **off by default** and listen on **this computer only**; set them up in Settings → External integrations.
They are separate from Web Displays, which stay read-only and sandboxed.

Every timer command from either interface goes through the same command pipeline as hotkeys. LinuXSplit has one
timer engine; integrations never run their own timer. Commands appear in events with the source `Remote`.

## LiveSplit Server (port 16834)
LiveSplit's "Start TCP Server" protocol. Each command is one line ending in `\n` or `\r\n`.
- Queries get one reply line ending in `\r\n`.
- Actions get no reply, like in LiveSplit.
- Unknown commands and malformed arguments are ignored.

| Commands | Needs |
|---|---|
| `starttimer`, `startorsplit`, `split`, `unsplit`, `skipsplit`, `pause`, `resume`, `reset` | control |
| `initgametime`, `setgametime <time>`, `setloadingtimes <time>`, `pausegametime`, `unpausegametime` | control |
| `setcomparison <name>` (Personal Best, Best Segments), `switchto realtime\|gametime` | control |
| `getcurrenttime`, `getcurrentrealtime`, `getcurrentgametime`, `getlastsplittime`, `getcomparisonsplittime [comparison]` | read |
| `getdelta [comparison]`, `getfinaltime [comparison]`, `getbestpossibletime`, `getpredictedtime [comparison]` | read |
| `getsplitindex`, `getcurrentsplitname`, `getprevioussplitname`, `getcurrenttimerphase`, `getattemptcount`, `getcompletedcount`, `ping` | read |
| `auth <token>` (LinuXSplit extension) | – |

Answer formats:
- Times look like LiveSplit's display: `9.50`, `1:02.50`, `1:00:00.00`; `-` when there is none.
- Deltas: `+0.50` / `−0.50` (U+2212 minus).
- `getsplitindex` is `-1` when the timer is not running.
- `getcurrenttimerphase` is one of `NotRunning`, `Running`, `Paused` or `Ended`.

Not supported (no reply):
- `setsplitname`, `setcurrentsplitname` (LinuXSplit does not let tools edit splits files);
- custom variables;
- LiveSplit's WebSocket variant of the server.

**Permissions**
- **Clients on this computer** get the configured permission without a token: Control by default, because LiveSplit
  tools cannot authenticate. It can be set to Read or None.
- **LAN access** must be switched on explicitly (with a confirmation).
  - LAN clients get **read-only** access at most (or none) until they send `auth <token>`.
  - Timer control from the network **always** needs the token, even if the settings file says otherwise.
- **Legacy tools on another computer** that cannot send `auth` can only read. To control the timer from another
  computer, use a tool that can send `auth <token>` first, or the integration API.
- **Abuse protection:**
  - Refused commands get no reply and are counted in the client list.
  - 5 wrong tokens close the connection; 10 lock the address out for a minute.
  - Lines over 4096 characters close the connection.
  - At most 32 clients.

## Integration API (version 1, port 27458)
`http://127.0.0.1:27458/api/v1`. All answers are JSON.

| Request | Needs | Answer |
|---|---|---|
| `GET /api/v1` | – | `v`, `instance`, your `permission`, endpoints |
| `GET /api/v1/state[?splits=1]` | read | the timer state (below); with `splits=1` also every split |
| `GET /api/v1/stats` | read | today's run statistics |
| `GET /api/v1/events?since=<id>` | read | recent events after `<id>` (an unknown id gives all kept events, up to 256) |
| `GET /api/v1/ws[?since=<id>]` | read | WebSocket, see below |
| `POST /api/v1/control` `{"command":"split"}` | control | `{"command","outcome":"Applied\|Ignored\|Rejected","reason"}` |

Control commands:
- `start`, `split`, `startorsplit`, `undo`, `skip`, `reset`;
- `pause`, `resume`, `togglepause`;
- `nextcomparison`, `previouscomparison`;
- `timingmethod` with `"value":"realtime"` or `"gametime"`.

**Tokens:** `Authorization: Bearer <token>` or `?token=<token>`. Settings → External integrations shows a read token
and a control token.
- Clients on this computer may read without a token (configurable). Control always needs the control token.
- LAN clients need a token for everything.
- Requests from web pages (with an `Origin` header) always need a token, so a website cannot read the timer through
  your browser.
- Wrong tokens are answered with 403 and locked out after 10 tries.

**State** (`GET /state`, and `{"type":"state"}` on the WebSocket):
```json
{ "v": 1, "game": "Resident Evil Requiem", "category": "Any%", "phase": "Running", "timingMethod": "RealTime",
  "comparison": "Personal Best", "realMs": 10500, "gameMs": null, "timeMs": 10500,
  "splitIndex": 1, "splitCount": 3, "splitName": "Lab", "progress": 0.3333, "deltaMs": 1000,
  "comparisonFinalMs": 30000, "personalBestMs": 30000, "sumOfBestMs": 27000, "attemptCount": 8, "finishedRuns": 2,
  "basis": { "monotonicMs": 1010500, "wallClockUnixMs": 1796400000000, "realRunning": true, "gameRunning": false },
  "stats": { "day": "2026-12-03", "rollover": "06:00",
             "run": { "attempts": 5, "resets": 4, "completed": 1, "personalBests": 0, "golds": 2,
                      "lastResetSplitIndex": 1, "lastResetSplitName": "Lab", "lastResetAt": "2026-12-03T23:41:00+02:00",
                      "playtimeMs": 192000, "practiceAttempts": 3, "practiceCompleted": 1, "practiceMs": 41000 },
             "allGames": { "...": "the same counts over every game and category today" } } }
```
- `progress` is the share of splits done (1 when finished).
- `practice…` counts Practice Mode tries, kept apart from the official `attempts`. While practising, `phase` stays
  the official timer's (`NotRunning`); practice times are not published, and no API or server command can control
  practice.
- `deltaMs` is the delta to the comparison: live once behind, otherwise the last split's.
- Times are milliseconds; `null` means none. A running time can be animated as `realMs + (elapsed since you
  received it)`.

**Events** (`{"type":"event"}`):
```json
{ "type": "event", "id": "3fa94c1d-42", "seq": 42, "kind": "Split", "at": "2026-12-03T23:40:12.5+02:00",
  "source": "Manual", "splitIndex": 0, "splitName": "Hall", "realMs": 9500, "gameMs": null,
  "game": "Resident Evil Requiem", "category": "Any%" }
```
- Kinds: `Start`, `Split`, `Finish`, `Reset`, `Gold`, `PersonalBest`, `UndoSplit`, `SkipSplit`, `Pause`, `Resume`.
- `splitIndex` is the split the event is about:
  - the completed one for Split, Finish and PersonalBest;
  - the skipped one for SkipSplit;
  - the reopened one for UndoSplit;
  - the one the run was reset on for Reset.
- **`id` is stable and unique:** `<instance>-<sequence>`, where the instance changes with every start of LinuXSplit.
  Every client sees the same id for the same event. Store the last id and send it as `since` after a reconnect to
  get what you missed, without duplicates.

**WebSocket** (`/api/v1/ws`):
- **On connect:** `{"type":"hello","v":1,"instance","permission"}`, then the full state, then missed events if
  `since` was given.
- **Afterwards:** every event followed by the new state, plus the state every 5 seconds.
- **Client messages:**
  - `{"type":"ping"}` → `{"type":"pong"}`;
  - `{"type":"state"}` → the state with splits;
  - `{"type":"control","command":"split","id":1}` (needs the control token at connect) → `{"type":"result","id":1,...}`.

  Anything else gets `{"type":"error"}`.
- **Limits:** messages over 4 KB close the connection; more than 100 messages in 10 s close it too.

## Run statistics
Daily attempts, resets (runs reset before finishing), completed runs, PBs, golds and the last reset split:
- **Counted once,** inside LinuXSplit, from the timer's own events, and saved immediately (`run-statistics.json` in
  the configuration folder). OBS refreshes, several displays, several bots and restarts therefore all see the same
  numbers.
- **The day starts** at the rollover time, local time (Settings → Run statistics, default **06:00**), so a session
  that goes past midnight counts as one day.
- **Where to read them:** `/api/v1/stats`, the `stats` field of the state, and in web themes `LinuXSplit.stats` and
  `LinuXSplit.onStats(fn)`.

## Example clients
- [examples/livesplit_server_client.py](integrations/examples/livesplit_server_client.py): LiveSplit Server queries
  and `auth`.
- [examples/integration_api_client.py](integrations/examples/integration_api_client.py): state, statistics, and events
  with resume by id (polling; Python standard library only).

Quick check from a shell: `printf 'getcurrenttimerphase\r\n' | nc -q1 127.0.0.1 16834`.

Stream bots can use the integration API (recommended: events with ids plus
statistics) or the LiveSplit Server.
