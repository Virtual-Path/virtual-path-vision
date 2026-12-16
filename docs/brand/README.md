# Visual identity

Brand kit for Virtual Path Vision. Generated with the Sigilgen generator (aperture mark,
`engine: abstract`, `mode: aperture`) and rendered through the Sigilgen MCP `render_scene` tool as
editable `.scene.json` documents. Every SVG is flat vector geometry and every PNG is a 1024 px
transparent preview.

## The mark

An optical shutter — seven faceted aperture blades ring a central lens core, with two blades picked out
in the application accent blue. It reads as a camera iris for the machine-vision workspace and as a
portal for "path". The open gap between core and blades lets the surface colour show through, which
keeps the mark light at small sizes, and the blue blades give it direction without a gradient or a
shadow.

## Files

| File | Use |
| --- | --- |
| `logo.svg` / `logo.png` | Primary mark on light surfaces (docs, print, light UI) |
| `logo-dark.svg` / `logo-dark.png` | Mark on dark surfaces (dark UI, dark README themes) |
| `icon.svg` / `icon.png` | Rounded-square app icon tile (ink tile, light + blue mark) |
| `wordmark.svg` / `wordmark.png` | Horizontal lockup with the name, for light surfaces |
| `wordmark-dark.svg` / `wordmark-dark.png` | Horizontal lockup for dark surfaces |
| `*.scene.json` | Editable Sigilgen scene document for each asset (open in the studio or pass to `render_scene`) |

The two READMEs use the square aperture icon followed by a plain H1 title, keeping the header compact
and easy to read in both light and dark themes.

## Colours

| Role | Hex | Where |
| --- | --- | --- |
| Accent — path blue | `#0A84FF` | Two aperture blades; accent in both themes |
| Ink | `#1C1C1E` | Remaining blades, lens core, app tile, light-theme type |
| Light | `#F5F5F7` | Blades, core and type on dark surfaces and on the app tile |

Inner transparency is intentional: on either background the ring of the lens opening picks up the
surface colour, so the mark sits cleanly on light and dark grounds without a background box.

## Typography

The wordmark asset remains an optional all-caps lockup (`VIRTUAL PATH VISION`, Inter Bold 700 with open tracking, compiled to outlines). For the READMEs and app chrome, use the simpler title-case `Virtual Path Vision` in the UI font so the brand stays clean and does not compete with page content.

## Regenerating

The scenes are plain JSON. Change a fill, layout or title in any `*.scene.json` and call
`render_scene` through the Sigilgen MCP server with an `outputDir`; it rewrites the matching `.svg`,
`.scene.json` and `.png` in place.
