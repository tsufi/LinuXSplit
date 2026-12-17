# Autosplitters

LinuXSplit runs exactly one autosplitter engine at a time (Autosplitter Mode…). Switching releases the previous one
completely; a different engine never starts during a run.

| Mode | What it runs | Trust and isolation |
|---|---|---|
| **Automatic** | Picks a compatible installed autosplitter for the game (ASL, WASM or Visual), else Manual. | As below. |
| **Legacy ASL** | LiveSplit `.asl` scripts, unmodified (Roslyn compiles their C# code). Reads game memory (Proton/Wine and native games). | Runs in a separate process with no new privileges and a seccomp filter, and only reads memory. **This is isolation with restrictions, not a complete security sandbox**: ASL scripts are code. Only run scripts you trust; downloaded scripts need your approval (by content hash). |
| **WebAssembly** | Auto Splitting Runtime `.wasm` modules (livesplit-core ABI). | Sandboxed by Wasmtime with time and memory limits; no file access unless you grant it per module. |
| **Visual** | `.lxsva` visual autosplitters: rules that compare regions of the game picture with reference images. No game memory access. | Declarative (no code). Capture starts only after you allow it; Wayland asks through the desktop portal. |
| **Manual** | Hotkeys and menu only. | – |

- Settings of ASL and WASM autosplitters are remembered per script.
- **Compatibility:** ASL support follows LiveSplit's grammar and runtime (memory watchers, signature scanning,
  settings). Scripts that call LiveSplit internals beyond the documented ASL API, or load component DLLs, may not
  work; the log names what failed. Real-world coverage is tracked in the release verification milestone.
- **Visual autosplitter authoring:** [visual-autosplitters.md](visual-autosplitters.md) (builder, calibration,
  capture cards, sharing as `.lxsva`).
