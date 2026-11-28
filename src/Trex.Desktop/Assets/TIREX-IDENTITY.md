# T-Rex identity assets

The T-Rex geometric tyrannosaur head is original artwork created for this repository. It uses no third-party logo or icon font.

`tirex-geometry.json` is the single editable geometry used by `scripts/New-TirexLogo.ps1` for SVG, raster and ICO generation. The SVGs remain editable vector deliverables. `tirex.svg` is the neutral primary mark; `tirex-dark.svg` and `tirex-light.svg` provide contrast variants. `tirex-mono.svg` uses transparent eye/mouth cutouts and `currentColor`.

Eight transparent PNG sizes (16, 24, 32, 48, 64, 128, 256 and 512 pixels) are generated for each palette. `tirex.ico` contains seven Windows icon sizes through 256. All colors are black, white or gray. Original angular geometry forms a sloped brow, long snout and open jaw. Regeneration uses existing Windows System.Drawing facilities, with no downloaded asset or runtime.

Regenerate derivatives on Windows with `scripts/New-TirexLogo.ps1`. Replace these files with designer-provided artwork later while retaining the asset names. Runtime code does not construct the logo or depend on a designer service.

Legacy T-Rex assets remain for existing packaging compatibility; they are not the new desktop identity. Installer rebranding remains deferred until a release is explicitly authorized.
