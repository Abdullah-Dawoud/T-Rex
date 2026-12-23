"""Turns the frames of tests/Trex.Desktop.Tests/ReadmeFrames.cs into the pictures of the README (docs/images).

    python tools/readme-pictures.py <folder with the frames>      needs Pillow
"""

import sys
from pathlib import Path

from PIL import Image, ImageChops, ImageDraw, ImageFilter

OUT = Path(__file__).resolve().parent.parent / "docs" / "images"
SHOTS = {"team-graph-dark": "graph.png", "team-usage-dark": "usage.png", "tools-blue": "tools.png", "spino-send-dark": "spino.png",
         "spino-settings-dark": "spino-settings.png"}
STRIP = 64  # the empty strip where the system draws the window's buttons, at twice the size


def window(path: Path, width: int, radius: int = 18) -> Image.Image:
    """A frame without its empty strip, as wide as asked, with round corners and a thin edge."""
    picture = Image.open(path).convert("RGB")
    picture = picture.crop((0, STRIP, picture.width, picture.height))
    picture = picture.resize((width, round(picture.height * width / picture.width)), Image.LANCZOS).convert("RGBA")
    big = Image.new("L", (picture.width * 4, picture.height * 4), 0)
    ImageDraw.Draw(big).rounded_rectangle((0, 0, big.width - 1, big.height - 1), radius * 4, fill=255)
    picture.putalpha(big.resize(picture.size, Image.LANCZOS))
    ImageDraw.Draw(picture).rounded_rectangle((0, 0, picture.width - 1, picture.height - 1), radius, outline=(128, 140, 170, 110), width=2)
    return picture


def backdrop(size: tuple[int, int]) -> Image.Image:
    """A quiet dark colour wash: blue on one side, Spino's green on the other."""
    base = Image.new("RGB", size, (9, 12, 22))
    for (x, y, r), colour in (((0.12, 0.1, 0.55), (70, 92, 220)), ((0.92, 0.95, 0.5), (24, 150, 140))):
        glow = Image.new("L", size, 0)
        cx, cy, radius = x * size[0], y * size[1], r * size[0]
        ImageDraw.Draw(glow).ellipse((cx - radius, cy - radius * 0.7, cx + radius, cy + radius * 0.7), fill=120)
        base = Image.composite(Image.new("RGB", size, colour), base, glow.filter(ImageFilter.GaussianBlur(size[0] // 9)))
    return base.convert("RGBA")


def shadow(canvas: Image.Image, item: Image.Image, at: tuple[int, int], strength: int) -> None:
    alpha = Image.new("L", canvas.size, 0)
    alpha.paste(item.getchannel("A").point(lambda v: v * strength // 255), (at[0], at[1] + 18))
    canvas.alpha_composite(Image.merge("RGBA", (*Image.new("RGB", canvas.size, (0, 0, 0)).split(), alpha.filter(ImageFilter.GaussianBlur(26)))))
    canvas.alpha_composite(item, at)


def floating(path: Path, width: int) -> Image.Image:
    """Spino's small window without the black around it."""
    picture = Image.open(path).convert("RGB")
    box = ImageChops.difference(picture, Image.new("RGB", picture.size, (0, 0, 0))).convert("L").point(lambda v: 255 if v > 14 else 0).getbbox()
    picture = picture.crop(box)
    picture = picture.resize((width, round(picture.height * width / picture.width)), Image.LANCZOS).convert("RGBA")
    mask = Image.new("L", (picture.width * 4, picture.height * 4), 0)
    ImageDraw.Draw(mask).rounded_rectangle((8, 8, mask.width - 9, mask.height - 9), round(22 / 380 * width * 4), fill=255)
    picture.putalpha(mask.resize(picture.size, Image.LANCZOS))
    return picture


def save(picture: Image.Image, name: str) -> None:
    picture = picture.convert("RGB")
    if name != "hero.png":  # the colour wash behind the first picture needs more than 256 colours
        picture = picture.quantize(256, method=Image.Quantize.MEDIANCUT, dither=Image.Dither.NONE)
    picture.save(OUT / name, optimize=True)
    print(name, picture.size, (OUT / name).stat().st_size // 1024, "KB")


def main(frames: Path) -> None:
    canvas = backdrop((1800, 1130))
    shadow(canvas, window(frames / "team-dark.png", 1560), (120, 70), 190)
    small = floating(frames / "spino-window-dark.png", 560)
    shadow(canvas, small, (1800 - 560 - 50, 1130 - small.height - 40), 220)
    save(canvas, "hero.png")
    for shot, name in SHOTS.items():
        picture = Image.open(frames / f"{shot}.png").convert("RGB")
        picture = picture.crop((0, STRIP, picture.width, picture.height))
        if name == "spino-settings.png":  # only the part about how Spino runs
            picture = picture.crop((740, 515, 2540, 1605))
        save(picture.resize((1600, round(picture.height * 1600 / picture.width)), Image.LANCZOS), name)


if __name__ == "__main__":
    main(Path(sys.argv[1]))
