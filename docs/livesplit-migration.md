# Moving from LiveSplit

| LiveSplit | In LinuXSplit |
|---|---|
| Splits `.lss` | Open directly (timer menu → Splits → Open Splits…). PB, golds, attempt and segment history, custom comparisons, icons, metadata, offset and autosplitter settings are read; unknown elements are kept and written back. Saving writes `.lss` LiveSplit can read. Edit Splits… edits names, subsplit groups, PB and segment times, best segments, custom comparisons and icons ([splits-editor.md](splits-editor.md)). |
| Layouts `.lsl` | Open directly (timer menu → Layout → Open Layout…). Components, fonts (with fallbacks for Windows fonts), colours, sizes, gradients, icons, subsplits and the section timer are converted; the import report lists approximations. Export writes `.lsl` again, keeping untouched and unknown settings exactly ([layout-compatibility.md](layout-compatibility.md)). |
| ASL autosplitters `.asl` | Run unmodified in an isolated host process (Legacy ASL mode). Components the script loads (e.g. helper DLLs) are not loaded; common helpers are re-implemented where possible. |
| Auto Splitting Runtime `.wasm` | Run in the WebAssembly mode (sandboxed). |
| LiveSplit's autosplitter database | Searchable from Autosplitters → Autosplitter Database…; installs need your approval. Component (`.dll`) autosplitters are not supported. |
| Hotkeys | Settings → Hotkeys: LiveSplit's numpad defaults for global hotkeys. |
| LiveSplit Server | Compatible server on port 16834 (off by default; Settings → External integrations). |
| Layout components | Title, Splits, Subsplits, Timer, Detailed Timer, Graph, Previous Segment, Sum of Best, Delta, Comparison Time, Possible Time Save, Run Prediction (Current Pace), Total Playtime, Current Comparison, Counter, Hotkey Indicator, Text, Blank Space, Separator, Manual Game Time, Sound Effects. Others (e.g. World Record) are kept as placeholders and written back on export. |

Layouts from any LiveSplit version are read the way that version wrote them (older ones used other names for the
fonts and the background gradient) and are saved back in the current LiveSplit format. Settings LinuXSplit does not
know are kept in the file.

Not carried over: third-party component DLLs. Sound Effects keep their settings (choose the output device again in
the Layout Editor; Windows device numbers do not apply), but
Windows sound file paths must be chosen again (the import report lists them). Custom variable split
columns show values only from the splits file and WebAssembly autosplitters. Nothing is
dropped silently: the import reports list it.
