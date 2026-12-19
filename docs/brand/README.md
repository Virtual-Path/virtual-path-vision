# Visual identity

Brand kit for Virtual Path Vision. The emblem is an inverted triangle carrying a measured topographic
contour field, with one contour level highlighted in the application's path blue. Every asset is
rendered through the Sigilgen MCP `render_scene` tool as an editable `.scene.json` document.
Every SVG is flat vector geometry, each logo PNG is a 1024 px preview, and the social card is
1280 × 640.

## The mark

The mark reads like a survey sheet for a vision system: a warm paper triangle on ink black, drawn as
a closed contour map of three terrain peaks, framed by a hairline outer triangle and top-edge tick
gaps. One selected contour level is set in `#0A84FF`, the same blue as the application accent, so
the elevation line doubles as the tracked path through the field. The poster lets the full triangle
finish above the wordmark instead of cropping its apex, then sets the name in a wide expanded black
sans with a larger tracked `VISION` descriptor, a single accent node and the
`MACHINE VISION  INSPECTION  TRACKING` footer. Tiny corner labels are left out so every remaining
line stays legible at the 280 px README size. The composition is deliberately non-circular: it is a
plate of technical drawing, not a seal.

## Files

| File | Use |
| --- | --- |
| `logo-dark.svg` / `logo-dark.png` | Primary logo on dark surfaces: ink field, paper triangle and blue contour highlights |
| `logo.svg` / `logo.png` | Inverted light-surface copy: paper field, ink triangle and paper contour lines, same blue highlights |
| `icon.svg` / `icon.png` | Rounded-square app tile: ink tile, paper triangle and a simplified four-level contour field with one blue contour |
| `wordmark.svg` / `wordmark.png` | Horizontal lockup on light surfaces: icon tile, `VIRTUAL PATH`, blue node and `VISION` |
| `wordmark-dark.svg` / `wordmark-dark.png` | Horizontal lockup on dark surfaces: paper type over the same tile |
| `social-preview.png` | 1280 × 640 GitHub social preview card (upload under **Settings → General → Social preview**) |
| `*.scene.json` | Editable Sigilgen scene document for each asset (open in the studio or pass to `render_scene`) |

`icon.ico` in `VirtualPathVision/Resources/Brand/` is rebuilt from `icon.png` at 16, 24, 32, 48, 64,
128 and 256 px.

The READMEs use the square poster logo (`logo.png` / `logo-dark.png`) as the hero image.

## Colours

| Role | Hex | Where |
| --- | --- | --- |
| Ink | `#0A0B0D` | Dark field, contours, light-theme wordmark type, app tile |
| Paper | `#F2F0E9` | Triangle field, contour lines, dark-theme wordmark type |
| Path blue | `#0A84FF` | Highlighted contour levels, accent nodes |
| Annotation | `#8D9198` / `#9A9EA6` | Corner labels and microcopy on the dark logo |

## Typography

The logo, icon and wordmark use outlines compiled from the generator's brain: Archivo Expanded Black
for the name, Inter SemiBold for the descriptor and IBM Plex Mono for the technical labels. Nothing
here relies on a system font.

The desktop app embeds static instances of the same two faces in `VirtualPathVision/Resources/Fonts/`
(`ArchivoExpandedBlack.ttf` and `InterSemiBold.ttf`, with their SIL Open Font License texts) and uses
them for the sidebar brand lockup beside the app icon; the lockup collapses to the icon alone when the
sidebar is collapsed.

## Regenerating

The scenes are plain JSON. Change a fill, layout or title in any `*.scene.json` and call `render_scene`
through the Sigilgen MCP server with an `outputDir`; it rewrites the matching `.svg`, `.scene.json`
and `.png` in place. The application copies in `VirtualPathVision/Resources/Brand/` carry the SVG,
PNG and ICO outputs only.
