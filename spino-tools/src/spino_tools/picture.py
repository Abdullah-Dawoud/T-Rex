"""A model's small SVG as a finished, coloured picture.

Painting is done by resvg (a complete, exact SVG renderer; one 1.2 MB wheel on Windows, macOS and Linux with nothing else to install):
models use gradients, clips, strokes with joins, groups and text freely, and a renderer of our own would keep getting some of them
wrong. Where the package is missing, the drawing falls back to the outlines as strokes (shapes.Svg.outlines).
"""

from __future__ import annotations

import io
from typing import Any

from .shapes import Svg


def paint(svg: Svg, width: int, height: int) -> Any:
    """The picture as an RGBA image of exactly this size. ImportError when the renderer isn't installed."""
    import resvg_py
    from PIL import Image

    try:
        # Reading every font of the computer takes seconds the first time, so only a picture with words in it does.
        data = resvg_py.svg_to_bytes(svg_string=svg.text, width=max(1, width), height=max(1, height), skip_system_fonts=not svg.has_text)
    except ValueError as exc:
        raise ValueError(f"The SVG can't be painted: {exc}") from None
    image = Image.open(io.BytesIO(bytes(data))).convert("RGBA")
    return image if image.size == (width, height) else image.resize((width, height))


def on_white(image: Any, size: tuple[int, int] | None = None, at: tuple[int, int] = (0, 0)) -> Any:
    """The picture on white paper, `size` large, with its corner at `at`."""
    from PIL import Image

    paper = Image.new("RGB", size or image.size, "white")
    paper.paste(image, at, image)
    return paper


def on_page(image: Any, page: Any) -> Any:
    """The picture over what the page already shows in that place (made as large as the picture when it is shown at another size)."""
    under = page.convert("RGB")
    under = under if under.size == image.size else under.resize(image.size)
    if sum(under.convert("L").histogram()[:250]) <= 24:  # an empty place: a dot there is only the brush the app shows at the cursor
        return on_white(image).convert("RGBA")
    under.paste(image, (0, 0), image)
    return under.convert("RGBA")


def likeness(want: Any, got: Any) -> float:
    """How alike two pictures of the same place are, 0 to 1 (compared small, so anti-aliasing and a pixel's shift don't count)."""
    from PIL import ImageChops, ImageStat

    small = (64, 64)
    difference = ImageChops.difference(want.convert("RGB").resize(small), got.convert("RGB").resize(small))
    return 1.0 - sum(ImageStat.Stat(difference).mean) / 3 / 255
