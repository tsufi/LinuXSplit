# LiveSplit layout compatibility

LinuXSplit imports LiveSplit layouts (`.lsl`, Layout → Import) into its own Classic Layout System, and exports
them again (Layout → Export). LiveSplit component DLLs are never loaded: components are recognised by name, and
their settings are read from the XML. The import report lists everything that is converted, approximated or
unsupported.

Representative test layouts: [layout-fixtures/](layout-fixtures/). They are LiveSplit 1.6.1 layouts built like
real Resident Evil layouts: splits with column labels, and subsplits with a section timer.

## Sizes and fonts
- **Scale.** LiveSplit scales the whole layout so its components fill the window height. Import applies the same
  scale, so fonts, row heights, icons and the timer get the pixel sizes LiveSplit shows. The report names the scale.
  Example: a 573 px window with 616 units of components gives 0.93, and a 16 px text font becomes 14.9 px.
- **Fonts.** The text, times and timer fonts are imported separately, with their size, unit (pixels or points),
  bold and italic. Title fonts (Override Title Font) become the component's own font.
  - Names, labels and the title use the text font.
  - Split times, deltas and values use the times font.
  - The timer uses the timer font.
  - LiveSplit 1.8 per-component overrides (FontOverrides) become the component's own text, times and timer fonts. A
    Timer or Detailed Timer with its own timer font is sized from that font, as LiveSplit sizes it.
  - The Text component's right-text font (Font2) becomes its own right-text font; without it both texts use the
    component's text font.
- **Timer size.** The timer's digits are sized like LiveSplit's: the timer font scaled by the timer height, limited
  by the width. The decimals are DecimalsSize ÷ 50 of the digits (0.7 by default).
- **Fallbacks.** If a font is not installed, similar fonts are used. In the Layout Editor, the font's tooltip lists
  them.

  | Font | Fallbacks (first installed wins) |
  |---|---|
  | Segoe UI | Selawik, Noto Sans, Open Sans, DejaVu Sans, Liberation Sans |
  | Tahoma, Verdana | DejaVu Sans, Verdana, Noto Sans, Liberation Sans |
  | Arial, Helvetica | Liberation Sans, Arimo, Noto Sans, DejaVu Sans |
  | Times New Roman | Liberation Serif, Tinos, Times, Noto Serif, DejaVu Serif |
  | Century Gothic | URW Gothic, TeX Gyre Adventor, Avant Garde, Questrial, Noto Sans, DejaVu Sans |
  | Calibri / Cambria | Carlito / Caladea, then Noto and Liberation fonts |
  | Courier New, Consolas, Lucida Console | Liberation Mono, Cousine, Inconsolata, Noto Sans Mono, DejaVu Sans Mono |

  More: Georgia, Trebuchet MS, Comic Sans MS and Impact ([FontFallbacks.cs](../src/LinuxSplit.Layout/FontFallbacks.cs)).
  On Linux, the Liberation, DejaVu and Noto font packages cover most layouts.

## Supported settings

| Area | LiveSplit setting | LinuXSplit |
|---|---|---|
| Layout | Text, times and timer fonts | Layout settings → Font family/size/bold/italic, Times font, Timer font |
| | Ahead gaining, ahead losing, behind gaining, behind losing colours | Ahead / Ahead losing / Behind gaining / Behind colour. Rules as in LiveSplit: compared with the previous split's delta |
| | Best segment colour, Show Best Segments | Gold colour, Show best segments |
| | UseRainbowColor | Use rainbow color: best segments cycle hues in 10° steps every 100 ms, mixed with white |
| | DropShadows, ShadowsColor | Drop shadows, Shadow color: the text is drawn in the shadow colour 1 px and 2 px down and right |
| | TextOutlineColor | Text outline color: an outline of 2.1 + 0.055 × font size px around all text, as in LiveSplit (transparent = none) |
| | Opacity (window opacity) | Opacity: the whole layout (desktop and browser displays) |
| | BackgroundImage, ImageOpacity | Background image: Fill (LiveSplit's crop to fill), plus Fit, Stretch, Center and Tile, with an alignment; the image opacity |
| | AlwaysOnTop | Always on top: Always (from the file), Never, or Use app setting |
| | MousePassThroughWhileRunning | Mouse pass through while running (see Desktop behaviour) |
| Title | Game, category, attempt count, ShowFinishedRunsCount | Finished runs count as LiveSplit: finished attempts in the history, plus the current run once finished. Both on gives "finished/attempts" |
| | DisplayGameIcon | Show game icon (the splits file's game icon) |
| | SingleLine, TextAlignment | Single line (off = game and category on two lines), Alignment (Auto centres unless an icon is shown) |
| | ShowVariables, ShowPlatform, ShowRegion | Appended to the category: "No intro (FP/Both, PC)". Values already in the category are not repeated |
| | Override Title Font / Colour | The component's own font and text colour |
| Splits | SplitHeight, IconSize, DisplayIcons | Row height, Icon size, Show icons (segment icons; rows without an icon keep the space) |
| | ShowColumnLabels, Columns (name, type, comparison, timing method) | Show column labels; Columns: custom columns in LiveSplit's order (the first is the rightmost), each with its own comparison and timing method. The six LiveSplit types are presets of livesplit-core's start/update/trigger settings; other combinations export as the nearest type. Custom variable columns show the splits file's custom variables and WebAssembly autosplitter variables |
| | SplitTimesAccuracy, DeltasAccuracy, DropDecimals | Split time decimals, Delta decimals, Delta drop decimals; segment times use the split time accuracy, as in LiveSplit 1.8 |
| | Display2Rows | Two rows: the name, then the columns below it |
| | OverrideTimesColor (before/current/after), OverrideDeltasColor | Before / Current / After times color, Deltas color (the live delta in custom columns) |
| | Current split top/bottom colours and gradient | Current split color / color 2 |
| Subsplits | Columns, ShowColumnLabels, accuracies, DropDecimals, Display2Rows, times/deltas colours | As for Splits (the same column engine). A collapsed section shows whole-section values: its last split's time and delta, the section's segment time and segment delta |
| | Section timer, colour, gradient, accuracy | Section timer: the live time of the active section on its heading. A finished section shows its time |
| | Header times, accuracy, comparison | Headings show the section's delta once finished, else its comparison time, as in LiveSplit |
| | Header top/bottom colours, gradient, text/times colours | Header color / color 2, Header text color, Header times color |
| | ShowSectionIcon, ShowIconSectionSplit, DisplayIcons, IconSize | Section icons on headings and collapsed rows; segment icons |
| | ShowSubsplits, CurrentSectionOnly, ShowHeader, IndentSubsplits | Always show subsplits, Only current section, Show header, Indent |
| Timer | TimerFormat (or DigitsFormat + Accuracy) | Decimals (0–3) and Format: Automatic `1` (15.23 → 1:25.43 → 1:25:43.82), Minutes `0:01` (0:15.23), Hours `0:00:01` (0:00:15.23). Leading-zero variants (`01`, `00:01`, `00:00:01`) show without the leading zero (reported) |
| | TimerHeight, DecimalsSize | Height; Small decimals and Decimals scale (DecimalsSize ÷ 50; 50 or more = same size) |
| | ShowGradient | Show gradient: LiveSplit's lighter-top, darker-bottom colours, opaque like LiveSplit |
| | CenterTimer | Center |
| | OverrideSplitColors, TimerColor | Override color, Color |
| Detailed Timer | Height, SegmentTimerSizeRatio, TimerFormat, SegmentTimerFormat, SegmentTimesAccuracy, DecimalsSize, SegmentTimerDecimalsSize, TimerShowGradient, SegmentTimerShowGradient, OverrideTimerColors, TimerColor, SegmentTimerColor | Timer and segment timer, sized from their part of the height |
| | Comparison, Comparison2, HideComparison1, HideComparison, segment label/time/split name fonts and colours, ShowSplitName, TimingMethod | Same settings. DisplayIcon is reported (segment icons are not shown yet) |
| Graph | Height, Width, LiveGraph, FlipGraph, Comparison, ShowBestSegments, every colour (and the pre-1.5 PartialFillColor/CompleteFillColor) | Same settings; the layout scale counts the graph's two 1 px lines |
| Possible Time Save | Comparison, TotalTimeSave, Accuracy, DropDecimals | Possible Time Save / Total Possible Time Save |
| Run Prediction | Comparison, Accuracy | Current Pace (named Best Possible Time, Worst Possible Time or Predicted Time for those comparisons) |
| Total Playtime | ShowTotalHours | Same; days (`2d 3:04:05`) or total hours |
| Current Comparison, Blank Space | SpaceHeight | Converted |
| Hotkey Indicator | HotkeysOnColor, HotkeysOffColor, IndicatorHeight, IndicatorWidth | Same; "on" means global hotkeys are enabled and not paused |
| Counter | CounterText, InitialValue, Increment, OverrideTextColor, CounterTextColor | Same. IncrementKey, DecrementKey and ResetKey are reported: bind Counter: increase / decrease / reset in Settings → Hotkeys |
| Other | Comparison Time, Manual Game Time, Previous Segment, Sum of Best, Delta, Text, separators | Converted; one-row components keep LiveSplit's height through padding |
| Info components | OverrideTextColor, TextColor; OverrideTimeColor, TimeColor | Text colour (the label); Value color |
| Sound Effects | Sound files and volume of each event, GeneralVolume, OutputDevice | Sound Effects: the same events and choice of sound; files are played with the system's player. Path lists and the old single-path form are read; edits are written back |
| | Display2Rows (Previous Segment, Sum of Best, Delta, Comparison Time, Possible Time Save, Current Pace, Total Playtime, Current Comparison, Text) | Two rows: the label on the first row (left), the value below (right), as LiveSplit. Label align and Value align change the two rows' alignment (LinuXSplit only) |

Icons are read from the splits file (LiveSplit stores them as embedded images). They are extracted once into the
configuration folder's `cache/icons`, and the splits file itself is never changed.

## Timer precision and format
Each Timer component has its own settings (Layout Editor → Timer):
- **Decimals:** 0, 1, 2 or 3. Times are truncated to the shown decimals, as LiveSplit does. Formatting only
  affects the display: recorded times, splits and the timer itself keep full precision.
- **Format:**
  - Automatic: 15.23, then 1:25.43, then 1:25:43.82.
  - Minutes: always 0:15.23.
  - Hours: always 0:00:15.23.

  Negative times (start offsets) show a "−" sign: −0:05.00. Before a run starts, the timer shows the run's start
  offset, as in LiveSplit.
- **Small decimals and Decimals scale:** decimals drawn smaller than the digits (0.2–1 of their size).
- **Override decimals color and Decimals color:** an own colour for the decimals. When off, they use the timer
  colour (ahead/behind, paused or the override colour). With the timer gradient on, the decimals get the gradient of
  their own colour.

Defaults keep the previous look: 2 decimals, automatic format, decimals the same size and colour. Layouts saved
before Small decimals existed keep their smaller decimals. Browser displays use the same formatting. A display set
to **Seconds only** hides the decimals on that display only; the saved layout is not changed.

LiveSplit has no separate decimals colour. Export writes the timer colour there and mentions it in the export
notes.

## Component backgrounds and colours
| LiveSplit setting | LinuXSplit |
|---|---|
| Background type Alternating (Splits, Subsplits) | Alternating: rows alternate the two colours (LiveSplit's `Alternating`) |
| Timer and Detailed Timer backgrounds "with delta color" (plain, vertical, horizontal) | Delta colour backgrounds: the timer colour with half saturation and a quarter of the brightness, as in LiveSplit (plain: 7/12 alpha; gradients: from 1/6 to full) |
| OverrideTimeColor / TimeColor of Previous Segment, Sum of Best, Text and other information components | Value color |
| Subsplits OverrideSubsplitColor, SubsplitTopColor/BottomColor, SubsplitGradient | Subsplit color / color 2 (subsplit row background) |

LinuXSplit-only settings (Layout Editor; kept in the saved layout, not written to LiveSplit files): per-component
opacity, border, minimum height, vertical alignment and horizontal width; per-component times font, shadow and
outline colours; layout border, padding, component spacing, content inset and cell spacing; image fit and alignment.

## Compatibility matrix (Stage F audit, 2026-12-11)
Audited against the source of LiveSplit 1.8.37 (`LiveSplit/LiveSplit` main at `51f8ff1`, MIT) and its component
repositories (Subsplits `d2b0b9e`, Splits `20bbf92`, DetailedTimer `a163093`, Sound `feffe1b`, PreviousSegment,
Text, CurrentComparison, ComparisonTime at their default branches of 2026-12-11), plus livesplit-core `79c90d3`
(MIT/Apache-2.0). The component repositories have no licence file: their behaviour was studied, no code was copied.
Ported code comes only from LiveSplit and livesplit-core and is credited in THIRD_PARTY_NOTICES.md.

✅ fully compatible · 🎨 functionally compatible, drawn differently · 🟡 partially compatible · ❌ unsupported ·
➕ LinuXSplit only

| Area | Status | Notes |
|---|---|---|
| Component calculations: deltas, split/segment times, possible time save, prediction, sum of best, previous segment | ✅ | Ported from LiveSplit 1.8 and livesplit-core; comparison generators checked by a differential test |
| Comparisons and timing methods (per component and per column) | ✅ | Columns, Subsplits headings, Comparison Time and the Detailed Timer each use their own comparison and timing method |
| Column configurations (six LiveSplit types, livesplit-core combinations) | ✅ | Splits and Subsplits share one column engine |
| Custom variables | ✅ | Splits-file variables and WebAssembly autosplitter variables; values stored per split |
| Subsplits: sections, expansion, collapsed values, heading times, section timer | ✅ | Heading comparison, timing method and name toggle (F.1); headings never show a negative live delta, as in LiveSplit |
| Subsplits: HideSubsplits, MinimumMajorSplits | 🟡 | HideSubsplits approximated; MinimumMajorSplits kept for export only |
| Detailed Timer | 🟡 | Timers, comparisons and split name; the segment icon is not drawn |
| Graph | 🎨 | Same calculations and colours; anti-aliasing and line joins differ |
| Information components (two rows, alignments, colours) | 🎨 | Two-row heights follow LiveSplit's 0.9 × (label line + value line) (F.1); single rows are 25 units where LiveSplit draws 31 (kept so existing layouts keep their look) |
| Sound Effects | 🟡 | All fourteen events and their choice rules; the output device is chosen per computer (System default or a PipeWire/PulseAudio/ALSA output); aplay cannot apply the volume (see Sound Effects in layout-editor.md) |
| Horizontal layouts | 🎨 | Information components always use two rows there, as in LiveSplit (F.1); widths are shared equally unless set |
| Fonts | 🎨 | Families, sizes, bold/italic and fallbacks; glyph rendering is Skia, not GDI+ |
| Per-component fonts (1.8 FontOverrides; Text's Font1 and Font2) | ✅ | Text, times and timer font overrides import and export (FontOverrides for 1.8, Font1/Font2 for the Text component); a component's own timer font sizes its timer as in LiveSplit |
| Layouts from older LiveSplit versions | ✅ | Read as LiveSplit reads them: before 1.3 MainFont/SplitNamesFont and one background colour (black = transparent), before 1.6.1 BackgroundGradient; exported in the 1.6.1 format (fixtures 1.2, 1.5, 1.6.1, 1.8) |
| Colours, gradients, delta-coloured timer backgrounds, alternating rows | ✅ | Horizontal row gradients are drawn vertically (🟡) |
| Background images, image opacity and image blur | ✅ | Blur: Gaussian, ImageBlur × 10 image pixels, edges not faded (LiveSplit's display-scale factor is not applied); browser displays show the app's blurred copy |
| Transparency (layout opacity) | ✅ | Whole-window opacity as in LiveSplit; per-component opacity ➕ |
| Text outlines and shadows | 🎨 | Same colours and widths; outlines are cached glyph geometry |
| Layout dimensions and scaling | 🎨 | LiveSplit's scale-to-height rule; component heights from LiveSplit's own sizes |
| Timing precision and formats | ✅ | 100 ns times; LiveSplit's accuracy, digits and drop-decimals rules |
| World Record, Video, racing and third-party components | ❌ | Kept as placeholders and exported unchanged |
| Automatic abbreviations | ❌ | Names are shortened with an ellipsis instead |
| Borders, spacing, padding, image fit and alignment, per-component fonts/opacity, Layout Editor sections and reset | ➕ | Saved in LinuXSplit layouts; not written to LiveSplit files |
| Current Timing Method component, LiveSplit One's PB Chance | ➕ | Native components |

## Approximated or unsupported (listed in the import report)
- Automatic abbreviations.
- Subsplits: HideSubsplits (approximated), MinimumMajorSplits.
- Delta-coloured backgrounds on components other than the timers (a plain background is used).
- Horizontal gradients on rows (drawn vertically).
- Decimals larger than the digits (DecimalsSize above 50).
- The Detailed Timer's segment icon.
- Components without a LinuXSplit equivalent (World Record, Video and third-party components). These are kept as
  placeholders, and export writes them back unchanged.
- Sound Effects: LiveSplit's output device number (a Windows device; kept for export, not used: the output device is
  chosen per computer in the Layout Editor) and sound files that do not exist on this computer (listed; choose them
  again in the Layout Editor).

## Export
- **Imported layouts.** Export merges your changes into the original LiveSplit XML:
  - A setting is written only when it differs from what the original file imports as.
  - Untouched and unknown settings, fonts and images stay byte-identical. Exporting an unchanged layout reproduces
    the file.
  - The window height is adjusted when the components change, so LiveSplit keeps the same scale.
- **Native layouts.** They export with LiveSplit equivalents of all supported settings, including fonts (written in
  LiveSplit's font format).

## Desktop behaviour
- **Always on top** (a LiveSplit layout setting): a layout can keep the timer on top (Always), never (Never), or
  follow Settings → Always on top.
  - Linux: X11 window managers and KDE Plasma (X11 and Wayland, where LinuXSplit runs through XWayland) honour it.
  - Windows: supported.
- **Mouse pass-through while running:** clicks go to the window below while the timer runs and another window is
  active, as in LiveSplit. Clicking or focusing the timer window turns it off, and so does stopping the timer.
  - X11 and XWayland: an empty X input shape, the standard X11 mechanism.
  - Windows: WS_EX_TRANSPARENT, as LiveSplit does.
  - macOS and native Wayland backends: not supported. The timer stays clickable, and the log says so once.
  - Whether a Wayland compositor passes clicks through XWayland windows depends on the compositor. Check
    [MANUAL_TESTING_LAYOUT_COMPAT.md](MANUAL_TESTING_LAYOUT_COMPAT.md) on your desktop.

## Browser displays
Built-in browser displays and timer layouts shown in a browser render with the same features: fonts with
fallbacks, shadows, gradient timers, small decimals, rainbow golds (a CSS animation only on cells showing a gold),
icons and the section timer. Icons are served by the display server like layout background images. Custom HTML
themes are not restyled: they keep their own design and the read-only theme API.
