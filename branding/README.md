# iDevice Studio brand

**Mark:** the iD monogram, a D whose counter is a lowercase i ("iDevice" in one sign). The i's stem is a device, its
dot the island. Wordmark: "iDevice Studio" in Inter Display SemiBold, converted to outlines (OFL-1.1 allows this).

![Mark and lockup](presentation/slide-03.png)

## Files

| File | Use |
|---|---|
| `mark.svg` | Symbol, brand blue, 32 px and up |
| `mark-small.svg` | Small-size cut for 16–24 px (bigger i, built on a 16 px grid) |
| `mark-black.svg`, `mark-small-black.svg` | One colour (print, engraving, stamps) |
| `lockup-horizontal.svg` | Symbol + wordmark on light backgrounds |
| `lockup-horizontal-dark.svg` | On dark backgrounds (`#4DA3FF` + `#F5F5F7`) |
| `lockup-horizontal-white.svg`, `-black.svg` | One colour, reversed / plain |
| `lockup-stacked.svg`, `-black.svg` | Square-ish spaces (social, splash) |
| `app.ico` | Windows icon: 16/20/24 from the small cut, 32/40/48/64/128/256 from the mark (exe, window, installer) |
| `web/` | Favicon (`favicon.ico`, `favicon.svg`), PNG icons, `apple-touch-icon.png`, `site.webmanifest`, `head-snippet.html` |
| `presentation/` | Presentation slides with mockups (domain and names on mockups are placeholders) |
| `build_kit.py` | Rebuilds the masters (needs `fonttools` and the Inter 4.1 release zip) |

## Colours

| Name | HEX | RGB | Use |
|---|---|---|---|
| Brand blue | `#0066CC` | 0 102 204 | Mark on light backgrounds, app accent (light theme) |
| Light blue | `#4DA3FF` | 77 163 255 | Mark on dark backgrounds, app accent (dark theme) |
| Ink | `#1D1D1F` | 29 29 31 | Wordmark on light backgrounds |
| Paper | `#F5F5F7` | 245 245 247 | Wordmark on dark backgrounds |

The same values live in `src/IDeviceStudio.App/Styles/Tokens.axaml`; the sidebar draws the mark from the `LogoMark`
geometry in the accent colour, so it follows the theme.

## Rules

- **Clear space:** at least the width of the i's stem (≈ 1/6 of the mark height) on every side.
- **Minimum size:** mark 16 px (use `mark-small.svg` up to 24 px); horizontal lockup 120 px wide.
- **Backgrounds:** brand blue on white or light grey; light blue or white on dark. On photos only in white with enough
  contrast.
- **Don't:** stretch or rotate, recolour outside the palette, add shadows, outlines or gradients, fill the i, set the
  wordmark in another font, or place the mark next to an Apple logo as if it were an Apple product.

## Notes

- Trademark: no clearance search has been done. Check the DPMA/EUIPO databases and a reverse image search before a
  public launch.
- The i inside the D is a real cut-out (even-odd fill): whatever is behind the mark shows through.
