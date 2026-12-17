# LinuXSplit brand guide

## Name
- User-facing: **LinuXSplit** (capital X and S) in docs, window titles, releases and graphics.
- Code: repository paths, namespaces and file names stay `LinuxSplit.*`; the icon / binary id is `linuxsplit`.

## Mark: Split Ring
A stopwatch face broken into uneven segments, one per split. The hand points into a gap: the moment you split.

| File | Use |
|---|---|
| `logo/linuxsplit-icon.*` | App icon look (mark on dark tile) |
| `logo/linuxsplit-mark-glow.*` | Mark alone on dark backgrounds, hero sizes |
| `logo/linuxsplit-mark-flat.*` | Mark alone, small or print, no glow |
| `logo/linuxsplit-lockup-*.*` | Mark + wordmark (dark, transparent, light, stacked) |
| `logo/linuxsplit-wordmark.*` | Wordmark only |

- The wordmark is custom monoline lettering, delivered as outlines. Don't retype it in a font.
- **X** and **S** are always Neon Red; the rest is Text (dark bg) or near-black `#0B0B0E` (light bg).
- On light backgrounds use the darker red `#E5102A` (the light lockup already does).
- Clear space around the mark: at least the height of the crown (the small bar on top) × 2.
- Glow only at 64 px and up. Below that, use the flat icons (already tuned for 48 / 32 / 16 px).
- Don't: rotate the mark, recolour the segments individually, add a gradient fill, put it on a busy photo, or close the ring's gaps.

## Colour
| Token | Hex | Use |
|---|---|---|
| Void | `#050506` | App background |
| Panel | `#0E0E11` | Cards, rows |
| Line | `#22222A` | Borders, dividers |
| Ember | `#3A0F16` | Active split row, unlit segments |
| Neon Red | `#FF2A3D` | Brand, focus rings, “behind” |
| Hot Core | `#FFC2C8` | Thin highlight inside neon strokes |
| Text | `#F2F2F5` | Primary text |
| Muted | `#8E8E99` | Labels, metadata |
| Ahead | `#3DFFA0` | Ahead of comparison |
| Gold | `#FFD23F` | Gold split / best segment |

Red is both the brand colour and the LiveSplit convention for “behind”. Keep it readable: in the app chrome, red is only for the logo, focus rings and the active split; the running timer is white until it has a comparison.

Neon recipe (CSS): `text-shadow: 0 0 6px #FF2A3D, 0 0 18px #FF2A3D, 0 0 36px rgba(255,42,61,.45);`

## Type
- Wordmark: custom (outlined, in the logo files).
- UI: Inter.
- Times and numbers: JetBrains Mono (tabular figures). Falls back to DejaVu Sans Mono.
- Optional display font for headings on web layouts: Chakra Petch (OFL, Google Fonts).

## Icons
- UI icons: `assets/icons/ui/` — 24 px grid, 2 px round stroke, `currentColor`.
- Timer actions use the brand red only for Start and Split; everything else follows the text colour.
