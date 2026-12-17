# LinuXSplit architecture

## Components

| Project | Role |
|---|---|
| `LinuxSplit.Timing` | The **one authoritative timer engine** (`TimerEngine`), run model, display state. Every autosplitter sends commands to it (`CommandSource`: Manual, Asl, Wasm, Visual, Remote); only the active autosplitter's commands are accepted. |
| `LinuxSplit.Layout` | Layouts, LiveSplit `.lss`/`.lsl` import/export, subsplits, configuration, LiveSplit autosplitter database client, Autosplitter Mode resolution. No UI. |
| `LinuxSplit.Compat` + `LinuxSplit.Probe/Asl` | Legacy ASL runtime: LiveSplit API surface for scripts, parser, Roslyn compilation, isolated read-only host process. |
| `LinuxSplit.Probe/Wasm` | WebAssembly auto-splitting runtime (LiveSplit's `env.*` ABI + WASI preview 1) on Wasmtime, in the isolated host. |
| `LinuxSplit.Visual` | Visual autosplitters: profiles and assets, recognition, rule engine, capture sources, `.lxsva` packages. |
| `LinuxSplit.Web` | Display server for browser/OBS displays and sandboxed themes (read-only). |
| `LinuxSplit.Integration` | Phase 13: global hotkey model and service (backends in the desktop), run statistics, LiveSplit Server (TCP), integration API (HTTP/WebSocket), window placement rules, LAN/firewall assistance. No UI. Every command goes through `ITimerHost` into the one timer engine as `CommandSource.Remote`. |
| `LinuxSplit.Community` | Optional community content (Phase 12): static versioned index, download policy and verification, offline cache, catalogue filters, installation through the existing `.lxsva`, theme and layout validators. No UI and no third-party packages. |
| `LinuxSplit.Desktop` | Avalonia application, Mode Manager (`AppController.Modes.cs`), platform integration (portal capture, hotkeys, files). |

Engines are independent: the Mode Manager starts at most one (ASL, WASM or Visual), stops the previous one
completely, and never switches during a run. A new engine plugs in by adding an `AutosplitterEngine` value, a
`CommandSource`, a start/stop pair in the controller and a resolver rule; the Mode Manager's transition logic
(serialised, pending during runs, release on switch) does not change.

## External compatibility layer (LiveSplit)

LinuXSplit stays a C# application with its own timer engine. Compatibility with LiveSplit is a set of
**versioned adapters** at the edges, each replaceable on its own:

| Adapter | Upstream contract | Where |
|---|---|---|
| ASL scripts | LiveSplit Classic ASL grammar and component API (frozen, legacy) | `Probe/Asl`, `Compat` |
| WASM auto splitters | livesplit-core `livesplit-auto-splitting` runtime ABI (`env.*` host functions, settings widgets, WASI preview 1) as used by the `asr` crate | `Probe/Wasm/WasmRuntime.cs`, `WasmSettings.cs` |
| Splits files | LiveSplit `.lss` (1.7.0 + legacy) | `Layout/Lss.cs` |
| Layouts | LiveSplit `.lsl`: import with LiveSplit's window scale, fonts (units, styles, fallbacks), colours and component settings; export merged into the original XML (unchanged and unknown settings kept). Support matrix: [layout-compatibility.md](layout-compatibility.md) | `Layout/Lsl.cs`, `Layout/FontFallbacks.cs`, `Layout/IconCache.cs` |
| Autosplitter database | `LiveSplit.AutoSplitters.xml` (`AutoSplitter`, `Games`, `URLs`, `Type`, …) | `Layout/AutosplitterDatabase.cs` |

Rules for adapters:
- Each adapter records which upstream version/commit it was checked against and reports unsupported features
  (unknown host imports, components, XML elements) instead of failing silently.
- Parsers and database providers never depend on the timer engine's internals, and a new provider (e.g. a future
  database format) is added beside the existing one, not instead of it.
- Legacy ASL support is kept for as long as users have ASL scripts.

## Rust interoperability (evaluation only)

livesplit-core is Apache-2.0/MIT and offers a C API (`livesplit-core-capi`) with bindings including C#. Possible
uses: comparing timing behaviour in tests, or reusing a parser for a new upstream format. Any integration must run
through the C API or an isolated native bridge, be evaluated for licence, security (native code in-process),
performance and packaging first, and **never** introduce a second authoritative timer: upstream code may parse or
compute, but LinuXSplit's `TimerEngine` stays the only timer.

## Layout rendering pipeline
`LayoutEvaluator` (pure, in `LinuxSplit.Layout`) turns a layout and a timer snapshot into rows of cells. Fonts are
resolved per cell (family, size, bold, italic), and colours follow LiveSplit's rules: four delta states, golds, and
the rainbow. Cells carry gradients, decimal scales and live times; rows carry heights, gradient highlights and icon
files. The native renderer (`Desktop/LayoutView`) and the browser renderer (`Web/DisplaySnapshot` and
`wwwroot/display.js`) only draw these rows, so both show the same thing. Icons come from the splits file through
`IconCache`, which writes extracted image files to the configuration folder's cache. Custom web themes do not use
this pipeline; they receive the snapshot through the theme API.

## Community content (Phase 12)

`LinuxSplit.Community` adds no second import path. An index entry is downloaded by `CommunityClient`: it checks the
URL policy, the exact size and the SHA-256, and the result is a temporary file. `CommunityInstaller.Inspect` then
runs the type's own validator (`Lxsva.Read`, `ThemeStore.Inspect`, `LayoutDocument.FromJson`). After the user
approves, `Install` uses the stores' existing transactional writes and backups (`Lxsva.Install`,
`ThemeStore.Import(backup: true)`, `ConfigStore.SaveLayout`). Installs are recorded in `community-installed.json`
for update and rollback states. Nothing in this path touches the timer engine, the active mode or layout, or capture
consent. The index format is static JSON, so hosting can be any https file host or a local folder; the format is
in docs/community/index-format.md.

## External integrations (Phase 13)
`AppController` implements `ITimerHost` around its single `TimerEngine`. The LiveSplit Server and the integration
API call `ITimerHost.Execute`, which is `Engine.Execute(command, CommandSource.Remote)`; there is no second timer.
The engine accepts Remote commands like manual input, with its own repeat guard. Autosplitter sources are still
gated by the active autosplitter.

Permissions are decided by each server before a command reaches the engine:
- local clients get a configurable default;
- LAN clients get read-only access at most;
- control from the LAN needs a token;
- web pages (Origin) need a token.

Statistics are counted from engine events in `RunStatistics` and passed to:
- the integration API;
- display snapshots, through `IDisplaySource.Statistics`.

Web Displays remain read-only and keep their sandbox.

Global hotkeys:
- `GlobalHotkeyService` (platform-neutral) picks an `IGlobalHotkeyBackend`:
  - Wayland: the XDG portal;
  - X11 sessions: XGrabKey;
  - Windows: RegisterHotKey, later.
- It de-duplicates key events with `HotkeyDispatcher` and calls `AppController.RunHotkeyAction`.

