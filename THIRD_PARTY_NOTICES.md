# Third-Party Notices

LinuXSplit is licensed under the **GNU General Public License v3.0 or later** (GPL-3.0-or-later; see LICENSE).
Copyright (C) 2026 the LinuXSplit contributors. The components below keep their own licences; all are compatible
with GPL-3.0-or-later (review: docs/release/licensing-review.md). Licence texts of bundled components: licenses/.

## Bundled code

| Component | Licence | Use |
|---|---|---|
| [Avalonia](https://github.com/AvaloniaUI/Avalonia) 12.2.1 (`Avalonia`, `.Desktop`, `.Themes.Fluent`, `.Headless`), with its dependencies SkiaSharp and HarfBuzzSharp | MIT (Avalonia, SkiaSharp, HarfBuzzSharp); the bundled native Skia is BSD-3-Clause and HarfBuzz is under the "Old MIT" licence | Desktop UI (Phase 3). `Avalonia.Headless` is used for the UI self-test. |
| [Roslyn](https://github.com/dotnet/roslyn) `Microsoft.CodeAnalysis.CSharp` 5.0.0 (NuGet, with its `Microsoft.CodeAnalysis.Common` dependency) | MIT, (c) .NET Foundation and Contributors | Compiles ASL action bodies (Phase 1.6), as LiveSplit does. |
| Ports of [LiveSplit](https://github.com/LiveSplit/LiveSplit) `LiveSplit.Core` API code in `src/LinuxSplit.Compat` (`ComponentUtil.cs`: `ProcessExtensions` read methods, `DeepPointer`, `MemoryWatcher`, `StringWatcher`, `MemoryWatcherList`, `SignatureScanner`, `SigScanTarget`, `Vector3f`; `LiveSplitModel.cs`: API shapes of `LiveSplitState`, `Time`, `TimerModel`, layout types) and `TimerModel`/`LiveSplitState` timing rules ported to `src/LinuxSplit.Timing/TimerEngine.cs`, and [LiveSplit.ScriptableAutoSplit](https://github.com/LiveSplit/LiveSplit.ScriptableAutoSplit) (`ASLSettings`, `ASLSettingsBuilder`, `ASLSettingsReader`; the ASL compile template in `AslCompiler.cs`) | MIT | Adapted so unmodified ASL scripts compile and behave the same. Write/allocate/thread APIs were replaced by methods that refuse. |
| Ports of [LiveSplit](https://github.com/LiveSplit/LiveSplit) 1.8 (commit 51f8ff1) comparison and history code in `src/LinuxSplit.Timing` (`SumOfSegments.cs`: `SumOfBest`, `SumOfWorst`, `SumOfSegmentsHelper`, `SumOfBest.Clean`; `Comparisons.cs`: `BestSegments`, `BestSplitTimes`, `AverageSegments`, `MedianSegments`/`SegmentPercentile`, `WorstSegments`, `PercentileComparisonGenerator` (Balanced PB), `LatestRun` and `None` comparison generators; `RunMaintenance.cs`: `RunExtensions.ImportSegmentHistory`/`FixSplits`, `AttemptDeletionHelper`; `TimerEngine.cs`: `LiveSplitStateHelper.CheckBestSegment`) and of [livesplit-core](https://github.com/LiveSplit/livesplit-core) (commit 79c90d3) `comparison::goal`, `analysis::SkillCurve`, `analysis::pb_chance`, `analysis::total_playtime`, `component::splits::column` (time and variable columns) and the `analysis::state_helper` functions it uses, and the per-split custom variables of `timing::Timer::split` (`Comparisons.cs`, `PbChance.cs`, `RunHistory.cs`, `TimerEngine.cs`, `src/LinuxSplit.Layout/LayoutSplitColumns.cs`; re-implemented in C#) | MIT (LiveSplit: (c) 2013 Christopher Serr and Sergey Papushin; livesplit-core: MIT OR Apache-2.0, used under MIT, Copyright (c) 2017 Christopher Serr, Sergey Papushin, Cris Hall-Ramos) | Comparisons, Sum of Best, Clean Sum of Best and goal comparisons that give the same results as LiveSplit. |
| [Wasmtime](https://github.com/bytecodealliance/wasmtime-dotnet) .NET bindings `Wasmtime` 50.0.1 (NuGet, with the bundled native `libwasmtime`) | Apache-2.0 WITH LLVM-exception, (c) the Bytecode Alliance and contributors | Runs WebAssembly autosplitters (Phase 5) in the isolated host, with epoch interruption and store limits. |
| The auto-splitting runtime ABI of [livesplit-core](https://github.com/LiveSplit/livesplit-core) `crates/livesplit-auto-splitting` (function names, signatures and semantics re-implemented in C# in `src/LinuxSplit.Probe/Wasm/`; no Rust code is linked) | MIT OR Apache-2.0 (used under MIT), Copyright (c) 2017 Christopher Serr, Sergey Papushin, Cris Hall-Ramos | So existing LiveSplit WebAssembly autosplitters run unmodified. |
| [.NET runtime](https://github.com/dotnet/runtime) 10 (self-contained release packages bundle the runtime: CoreCLR, the base class libraries and their native shims) | MIT, (c) .NET Foundation and Contributors; the runtime's own third-party notices apply (https://github.com/dotnet/runtime/blob/main/THIRD-PARTY-NOTICES.TXT) | Runs LinuXSplit without an installed .NET. |
| [Microsoft.Data.Sqlite.Core](https://github.com/dotnet/efcore) 10.0.16 (NuGet) | MIT, © Microsoft Corporation | ADO.NET access to the experimental splits library (SQLite storage). |
| [SQLitePCLRaw](https://github.com/ericsink/SQLitePCL.raw) 2.1.14 (`SQLitePCLRaw.bundle_e_sqlite3`, `.core`, `.provider.e_sqlite3`, `.lib.e_sqlite3` with the bundled native `libe_sqlite3`) | Apache-2.0, Copyright 2014-2024 SourceGear, LLC | The SQLite native library and its .NET binding, so no system libsqlite3 is needed. |
| [SQLite](https://sqlite.org) (compiled into `libe_sqlite3` by SQLitePCLRaw) | Public domain (https://sqlite.org/copyright.html) | The splits library database engine. |
| [Tmds.DBus.Protocol](https://github.com/tmds/Tmds.DBus) 0.94.1 (via Avalonia.FreeDesktop) | MIT, (c) Tom Deseyn | D-Bus: desktop portals (screen capture, global shortcuts), tray. |
| [MicroCom.Runtime](https://github.com/kekekeks/MicroCom) 0.11.7 (via Avalonia) | MIT | Avalonia platform interop. |
| [Inter](https://github.com/rsms/inter) font, bundled by `Avalonia.Fonts.Inter` 12.2.1 | SIL Open Font License 1.1, (c) The Inter Project Authors | Avalonia's default UI font. |
| `Avalonia.Headless` 12.2.1 | MIT | Shipped for `--self-test` and `--smoke-test` (headless checks); not used for normal operation. |
| [JetBrains Mono](https://github.com/JetBrains/JetBrainsMono) 2.304 (`src/LinuxSplit.Desktop/Assets/Fonts/JetBrainsMono-*.ttf`: Regular, Bold, Italic, BoldItalic) | SIL Open Font License 1.1, Copyright 2020 The JetBrains Mono Project Authors; full text in `src/LinuxSplit.Desktop/Assets/Fonts/JetBrainsMono-OFL.txt` (embedded in the app with the fonts) | Monospaced UI text and the `Lxs.TimeFont` resource; layouts naming "JetBrains Mono" use it. |

LiveSplit and LiveSplit.ScriptableAutoSplit licence (applies to the ported code above):

```
The MIT License (MIT)

Copyright (c) 2013 Christopher Serr and Sergey Papushin

Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated
documentation files (the "Software"), to deal in the Software without restriction, including without limitation the
rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to permit
persons to whom the Software is furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all copies or substantial portions of the
Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE
WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR
COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR
OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.
```

## Compatibility references (not bundled)

| Project | Licence | How it is used |
|---|---|---|
| [LiveSplit.ScriptableAutoSplit](https://github.com/LiveSplit/LiveSplit.ScriptableAutoSplit) | MIT, (c) 2013 Christopher Serr and Sergey Papushin | The ASL grammar and parser semantics were studied to reproduce them. LinuxSplit's parser was written independently; no parser code was copied (see Bundled code for the ported runtime parts). |
| [LiveSplit](https://github.com/LiveSplit/LiveSplit) (LiveSplit.Core `ComponentUtil`) | MIT | Studied for Phase 1.5 semantics; since Phase 1.6 parts are ported (see Bundled code). |
| LiveSplit file formats (.lss, .lsl) and [LiveSplit.AutoSplitters](https://github.com/LiveSplit/LiveSplit.AutoSplitters) database format | MIT (LiveSplit) | Formats re-implemented from LiveSplit's XmlRunFactory/XmlRunSaver/layout settings; no code copied. The database and autosplitter files are downloaded only on user request from their original sources, and their authors' terms apply. |
| [LiveSplit.Sound](https://github.com/LiveSplit/LiveSplit.Sound) (Sound Effects) | No licence file in the repository (checked 2026-12-10) | Its behaviour (which sound each timer event plays, one sound at a time, the .lsl settings format) was studied so LinuXSplit's own Sound Effects (`SoundEffects.cs`, `TimerEngine.SplitOutcomeLocked`) behave the same. No code was copied; NAudio is not used. |
| System audio players: PipeWire `pw-play` (MIT), PulseAudio `paplay` (LGPL-2.1-or-later), ALSA `aplay` (GPL-2.0-or-later) | Their own licences | Not bundled or linked. Sound Effects starts the first one installed as a separate program to play a file. |
| [Irony](https://github.com/IronyProject/Irony) 1.5.3 | MIT | Used only in a local, uncommitted differential-test harness to run the official ASL grammar for comparison. Not a LinuxSplit dependency. |
| [LiveSplit.AutoSplitters](https://github.com/LiveSplit/LiveSplit.AutoSplitters) | Each script under its author's terms | Public ASL scripts were downloaded locally for parser testing only. None are committed or redistributed. |

## Local reference files (git-ignored)

`reference/` and the developer's local LiveSplit components folder hold the Resident Evil Requiem autosplitter by Nikoheart
(`RE9.asl`, `RE9112.asl`, `RE9.Settings.xml`) and the compiled `uhara10` helper assembly. Their licences and
redistribution terms have not been reviewed. They **must not** be committed or distributed until that review is done.
`uhara10` has not been executed or loaded by LinuxSplit. When RE9's `startup` calls `Assembly.Load` on it, LinuxSplit only reads its assembly name and version from the metadata and substitutes its own native implementation (`Asl/Uhara.cs`, Phase 1.7). That implementation was written from the observed API behaviour; no code was copied, and only the member names scripts call are reproduced. It was inspected statically (metadata and IL read with the
.NET BCL's `System.Reflection.Metadata`) to learn its API behaviour; no code from it was copied. It carries
"Copyright © 2025" and no licence information.
