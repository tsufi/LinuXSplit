# Licences of bundled components

LinuXSplit is licensed under the GNU General Public License, version 3 or (at your option) any later version
(GPL-3.0-or-later; see LICENSE). Bundled third-party components keep their own licences:

| File | Covers |
|---|---|
| MIT-components.txt | Avalonia, SkiaSharp, HarfBuzzSharp, MicroCom, Tmds.DBus, Roslyn, Microsoft.Data.Sqlite, the .NET runtime, ported LiveSplit code, the livesplit-core ABI |
| Apache-2.0.txt | Wasmtime (Apache-2.0 WITH LLVM-exception; the LLVM exception only adds permissions); SQLitePCLRaw 2.1.14 (Apache-2.0, Copyright 2014-2024 SourceGear, LLC), whose bundled native library contains SQLite (public domain) |
| OFL-1.1-JetBrainsMono.txt | JetBrains Mono (SIL Open Font License 1.1); the same licence covers the Inter font bundled by Avalonia.Fonts.Inter, Copyright (c) 2016 The Inter Project Authors (https://github.com/rsms/inter) |
| *-LICENSE*, *ThirdPartyNotices*, *THIRD-PARTY-NOTICES* | Added by the release build from the exact package versions bundled: SkiaSharp, HarfBuzzSharp, the .NET runtime, Roslyn |

Details and the compatibility review: THIRD_PARTY_NOTICES.md and docs/release/licensing-review.md.
