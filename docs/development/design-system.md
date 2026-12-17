# Split Ring design system

The look of LinuXSplit's own windows: Settings, editors, autosplitter and community windows, dialogs and the timer's
menus. It does **not** apply to timer layouts or web display themes. Those draw their own colours and fonts, which the
user chooses, and the application never overrides them.

Files:
- `src/LinuxSplit.Desktop/Styles/LinuXSplitTheme.axaml`: tokens (colours, radii, font sizes, control heights), and the
  Fluent resources they override.
- `src/LinuxSplit.Desktop/Styles/SplitRingControls.axaml`: control styles, selected by classes.
- `src/LinuxSplit.Desktop/Ui.cs`: building blocks for windows written in C# (`Ui.Panel`, `Ui.Banner`, …), semantic
  brushes (`Ui.Error`, `Ui.Brush("Lxs.…")`) and spacing (`Ui.Space`).
- Brand: [docs/branding/BRAND.md](../branding/BRAND.md). Audit: [ui-inventory.md](ui-inventory.md).

Principles: LiveSplit's functionality, not its look. Compact desktop windows, not a web dashboard. Static visuals
only: no animations, shadows or blur in the chrome. Red marks the one thing that matters on a screen.

## Colours

Always use a token. Never put a hex value in a window. New code uses the semantic keys; the brand keys
(`Lxs.VoidColor`, `Lxs.NeonRedColor`, …) remain for compatibility.

| Token | Value | Use |
|---|---|---|
| `Lxs.Surface.App` | #050506 | Window background, input fields |
| `Lxs.Surface.Sunken` | #0A0A0C | Tables, logs, window header and footer |
| `Lxs.Surface.Panel` | #0E0E11 | Panels, cards, navigation |
| `Lxs.Surface.Elevated` | #16161B | Buttons, menus, tooltips |
| `Lxs.Surface.Hover` / `Pressed` | #1E1E24 / #26262E | Pointer over / pressed |
| `Lxs.Text.Primary` | #F2F2F5 | Text, values |
| `Lxs.Text.Secondary` | #B5B5BF | Explanations, dialog body |
| `Lxs.Text.Muted` | #8E8E99 | Labels, notes, captions (≥ 5.6:1 on every surface) |
| `Lxs.Text.Disabled` | #5E5E69 | Unavailable menu entries only. Disabled buttons keep muted text (5.6:1) on a sunken surface, so their label stays readable |
| `Lxs.Border.Default` / `Strong` / `Separator` | #22222A / #3A3A46 / #1A1A20 | Panel edges / input outlines, hover / dividers |
| `Lxs.Accent.Default` | #FF2A3D | Primary button, focus outline, selected edge, Split Ring |
| `Lxs.Accent.Hover` / `Pressed` | #FF4D5D / #D91F31 | Primary button states |
| `Lxs.Accent.Subtle` / `SubtleHover` | #3A0F16 / #4A1420 | Selected item, checked box (ember) |
| `Lxs.Accent.Text` | #FF8A95 | Red text on dark (links, outline pills) |
| `Lxs.Status.Success` / `Warning` / `Error` / `Info` | #3DFFA0 / #FFD23F / #FF5A6A / #9CC3F5 | Status text, pills and icons |
| `Lxs.Status.*Subtle` | dark tints | Banner backgrounds |
| `Lxs.Preview` | #E0B45309 | Layout Editor live preview on the timer window (orange, unlike any status) |

Rules:
- **Red is rare.** At most one solid red (primary) button per view: the main action (Save, Install, Load & Start).
  Checked boxes and selected rows use the subtle accent. Destructive actions are red *outlined*, so they never look like
  the main action.
- **Status is never colour alone.** A status always has a word (`Running`, `Error`) or an icon (`StatusOk`,
  `StatusWarning`, `StatusError`, `StatusInfo`). Green = success, amber = warning or waiting, red = error or
  destructive, blue-grey = information, grey = off or neutral.
- **Contrast.** Text and status colours reach 4.5:1 on every surface, and so does text on banners (self-test
  "design:").

## Typography

Interface font: the platform's default (Fluent; Inter where installed). Times and numbers in the chrome:
JetBrains Mono (bundled, tabular figures), via `Lxs.TimeFont`, the `mono` class or `Branding.MonoFont`. Timer fonts are
the layout's choice and are configured separately.

| Style | Size | Class / helper | Use |
|---|---|---|---|
| Window title | 16 bold | `title`, `Ui.Title` | Window header, Settings page |
| Heading | 15 semibold | `heading`, `Ui.Heading` | Dialog heading, tabs |
| Section | 14 bold | `section`, `Ui.Section` | Panel titles |
| Body | 14 | — | Default text, controls |
| Secondary | 14 | `secondary` | Explanations |
| Small / label | 12 muted | `label`, `muted`, `Ui.Label`, `Ui.MutedText` | Form labels, notes, table headers |
| Caption | 11 muted | `caption` | Units, hints |
| Validation | 12 | `error`, `warning`, `success`, `Ui.ErrorText` | Messages under inputs |
| Times | 12–14 mono | `mono` | Times, logs, tokens |
| Tooltip | 12 | (automatic) | |

## Spacing, shapes and sizes

`Ui.Space`: 4 · 6 · 8 · 12 · 16 · 24. Named uses: window padding 16, panel padding 16 (12 for `panel compact`), gap
between sections 14, form rows 10, button groups 8, toolbars 6.

Radii (`Lxs.Radius.*`): small 4 (checkboxes, swatches), control 6 (buttons, inputs, list items), panel 10 (panels,
cards, menus, tables). Borders are 1 px. Controls are 32 px high (`Lxs.Control.Height`); compact toolbars use 28.

## Controls

| Need | Use |
|---|---|
| Main action | `Ui.Primary("Save")` (one per view) |
| Other actions | `new Button` (filled) or `Ui.SecondaryButton` (outlined, next to a primary) |
| Destructive action | `Ui.DangerButton("Delete…")`, always behind a confirmation (`Dialogs.Ask`) |
| Icon-only action | `Ui.IconButton(icon, name)`: the name becomes its tooltip and accessible name |
| Minor inline action | `class link` (for example a field's "Reset") |
| Editor toolbars | `class tool`, separators `Ui.ToolbarSeparator()` |
| Choice of 2–4 modes | `Ui.Segments(...)` + `Ui.Select` |
| Navigation list | `class nav` buttons (Settings sidebar) |
| Option cards | `Ui.Card` |
| Search | `Ui.SearchBox(placeholder)` (magnifier, clear button, Escape clears) |
| Validation | `Ui.SetInvalid(input, bool, message)` + `Ui.ErrorText()` / `Ui.SetError` |
| Inline feedback | `Ui.Banner(Ui.Kind.Warning, text, actions…)`; change it in place with `Ui.SetBanner` |
| Empty list or page | `Ui.EmptyState(icon, title, text, action)` |
| Status | `Ui.StatusBadge(kind, word)` or `Ui.Pill` |
| Bottom buttons | `Ui.Footer(left, buttons…)`: Cancel, then the main action on the right |
| Question / message | `Dialogs.Ask` / `Dialogs.Message` (below) |

Checkboxes, combo boxes, numeric inputs, sliders, date pickers, tabs, expanders, list boxes, scrollbars, progress bars,
menus and tooltips are styled globally; no class is needed. Every interactive control has default, hover, pressed,
focus, selected (where it applies), disabled and invalid states.

## Dialogs and notifications

- `Dialogs.Ask(owner, title, text, ok, cancel, destructive?, details?)`:
  - layout: a heading with an icon, a selectable explanation, an optional "Technical details" section with Copy, and
    a footer with Cancel then the action;
  - questions whose action is Delete, Remove, Reset, Discard, Overwrite, Clear, Roll back or Replace (or
    `destructive: true`) get a red outlined action, and **Cancel is the default button**, so Enter never destroys
    anything;
  - Escape always cancels.
- `Dialogs.Message(owner, title, text, details?)`: titles that report a failure ("… failed", "Cannot …") get the error
  icon.
- Minor information is not a dialog. Use a banner in the window, or the status text in the footer.
- Notifications never take focus from a game. The timer window shows nothing modal while a run is in progress, except
  the existing reset question.

## Icons

The Split Ring icon set only (`assets/icons/ui/*.svg`, generated into `Assets/Icons/LinuXSplitIcons.axaml` as
`Icon.<Name>`): a 24 px grid, a 2 px round stroke and the text colour. Shown at 16 px in lists and menus, 18–20 px in
buttons, and 22 px in tiles. An icon goes with a label, or is an `Ui.IconButton` with a name. No other icon packs.

## Window layout

- A tool window gets the Split Ring header (`Ui.Header`, applied automatically to framed windows), 16 px padding,
  content in panels and a footer for its main buttons.
- Choose minimum sizes so nothing clips at 1366×768 at 125 %. Content scrolls before it clips; don't fix clipping by
  making windows larger.
- Destructive actions sit apart from ordinary ones (right end of a toolbar, a separate menu, or footer left).

## Accessibility

- Keyboard: every action reachable with Tab, arrows, Enter and Escape. Menus start at the top. Dialogs focus the
  safe button.
- Visible focus: red outline (`:focus-visible`) plus Fluent's focus adorner.
- Names: icon buttons, search fields, lists and banners have automation names (`AutomationProperties.Name`).
- Contrast: see Colours. Never colour alone.
- Tooltips explain unfamiliar actions and are shown on disabled items where the reason matters.

## Appearance modes (decision: deferred)

Only the dark Split Ring appearance ships. Light, high-contrast and reduced-transparency modes were evaluated for this
milestone and deferred, because none of them can be done cleanly yet:
- the colours are tokens, but some windows still build brushes in code (`Ui.Brush` caches them once), so switching
  needs a refresh path for every open window, or a restart;
- the branding palette (`Branding.Palette`) and the Split Ring icons are designed for a dark background; a light mode
  needs the owner's decision on light versions of the brand colours;
- a separate setting would need a migration rule so that it never touches timer layouts or exported web display
  themes.
High contrast is partly covered: every text and status colour meets 4.5:1 on every surface (checked by the desktop
self-test). The application follows no system theme today; the timer window and layouts never depend on the
application appearance.

## Performance

Shared styles and cached brushes (`Ui.Brush` caches each lookup). Lists and tables are virtualised (`VirtualTable`,
`SplitsTable`). Status changes update controls in place (`Ui.SetBanner`, menu refresh) instead of rebuilding them. No
animations, no blur or shadows in the chrome, and hidden pages are not built. Appearance settings never recreate the
timer window or touch timer layouts.
