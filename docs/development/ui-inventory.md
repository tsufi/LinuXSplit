# Application UI inventory and audit (modern UI milestone, UI-A)

Audit date: 2026-12-11, at `fccd001` (Stage G). Method: every window and common dialog opened with synthetic data in a
virtual KWin session (`LINUXSPLIT_GUI_TEST_ONLY=gallery linuxsplit --gui-test DIR`, temporary configuration) at 100 %
and 150 %. The source was also searched for hard-coded colours, sizes and spacing. Before pictures:
[docs/screenshots/modern-ui/before/](../screenshots/modern-ui/before/); after the milestone (same windows and sizes):
[docs/screenshots/modern-ui/after/](../screenshots/modern-ui/after/).

All windows are built in C# (no XAML views). They share `Ui.cs` helpers and the styles in
`Styles/SplitRingControls.axaml` on top of Fluent's dark theme. The colours come from `Styles/LinuXSplitTheme.axaml`.

## Overall findings

| Area | Finding | Action |
|---|---|---|
| Shared building blocks | Already widely used: `Ui.SecondaryButton` 88×, `Ui.Field` 64×, `Ui.Panel` 19×, `Ui.Header` 9×; the newer windows (Edit Splits, Run History, Settings, Autosplitter Mode, Layout Editor, Community) follow one design. | Keep; consolidate and extend instead of rewriting. |
| Colours | 40 distinct hex literals in windows: `OrangeRed` errors (Settings), `LightGreen`/`Gray` status (Web Displays), a blue info banner (Layout Editor), `Gray` swatch borders, repeated `#141418`, `#050506` and `#0E0E11`. | Semantic tokens (surface, text, border, accent, status); windows use `Ui.*` brushes. |
| Red accent | Fluent's accent was the brand red, so every checked box, the selected list item (full red fill) and many buttons were red. Several windows have two or three solid red buttons. | Checkboxes and selected items use the subtle accent (ember fill, red outline); red stays for the one primary action, focus and selection. |
| Typography | Sizes 10, 11, 12, 14, 16, 20, 24 and 40 in use. Run History's tabs use Fluent's 24 px headline. No heading level between the window title and bold text. | Type scale tokens (title 16, heading 15, body 14, small 12, caption 11); compact tabs. |
| Spacing | Panels 16 px, but spacings 1–22 px (6 and 8 most common), margins `0,10,0,0` and `12`. | Spacing scale (4, 6, 8, 12, 16, 24) with named uses. |
| Dialogs | `Dialogs.Ask/Message` (48 call sites): no heading, no icon, OK and Cancel look identical, destructive actions are the default button (Enter deletes), no way to copy technical details. | One Split Ring dialog: heading and icon, Cancel then the action, destructive actions in red and never the default, copyable details. |
| Destructive actions | Layouts & Backups deletes a layout without asking. Most other destructive actions already confirm. | Confirmation added; destructive buttons styled as such. |
| Empty states | Community has a good one; Web Displays shows a blank list, and Run History's segment list and the Autosplitter settings list are blank too. | Shared `Ui.EmptyState`. |
| Status indicators | Pills with words (Settings, Autosplitter Mode); Web Displays uses a coloured dot and coloured text. | Shared `Ui.StatusBadge` and `Ui.Banner` (word or icon, never colour alone). |
| Focus | Fluent's focus adorner is on (visible); there is no Split Ring focus colour. | Red outline on keyboard focus (`:focus-visible`) plus Fluent's adorner. |
| Effects | None expensive (no shadows, blur or animations in the chrome). | Keep. |

## Windows

Legend: **follows** = already in the target design, polish only · **partial** = mostly, with specific gaps ·
**older** = predates the design and needs restructuring.

| Window | State | Gaps found | Reuse |
|---|---|---|---|
| Timer window and context menu | follows | A nested submenu closed by itself at fractional scales (fixed in UI-B); submenus had square corners; disabled entries were hard to read (#55555F). | Menu structure, icons, hotkey labels and check marks kept. |
| Settings | partial | Navigation used the segmented-control style; no search; "applies immediately" only stated in a code comment; no defaults or reset; `OrangeRed` errors. | Page / Group / Row / Status helpers. |
| Edit Splits | follows | Clear & reset menu items not marked destructive; separator colour hard-coded. | Toolbar, table, summary row. |
| Metadata | partial | Plain form; no header. | — |
| Run History | partial | No Split Ring header; 24 px tabs; segment list blank when empty. | Summary tiles, tables, filters. |
| Clean Sum of Best, Goal comparison, Reset review | partial | Inline `#141418` panels; plain buttons. | Dialog parts. |
| Layout Editor | follows | Full red fill on the selected component; blue info banner; grey swatch borders; Remove and Reset layout not marked destructive; the bottom edge of the panels runs under the button row. | All of it (A–G architecture unchanged). |
| Layouts & Backups | older | Bare form ("Layouts:"), clipped label, buttons touching, full red selection, delete without confirmation. | — (restructured into panels). |
| Autosplitter Mode, Autosplitter Settings | follows | Script panel shared (good); long safety paragraph. | Mode cards, status header. |
| Autosplitter Database | partial | Older list styling. | — |
| No autosplitter found | follows | — | Cards. |
| Visual Autosplitters, Visual Builder, Calibration | partial | Several solid red buttons in one view (Add rule, Start preview); arrow buttons without accessible names. | Rule builder, preview, diagnostics. |
| Community Content | follows | Two red buttons in the top bar; long safety paragraph. | Empty state, filters, details. |
| Web Displays | older | No empty state, coloured text for server status, raw form, dense paragraph of instructions. | — |
| Getting Started | partial | Its own header style (inset). | Cards. |
| About | partial | Plain. | — |
| Common dialogs | older | See Dialogs above. | — |

## Keyboard and accessibility baseline (before)

- Timer menu: keyboard navigation tested (starts at the top, skips disabled entries).
- Layout Editor: 57 Tab stops; contrast checked down to 5.6:1 (Stage F).
- Settings sidebar, dialogs and Web Displays had no accessible names beyond their visible text. Icon-only buttons
  (Visual Builder arrows) had no name.
- No window checks for clipping at minimum size except Edit Splits, Run History and the Layout Editor (GUI tests).
