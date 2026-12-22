"""Shapes as points: what a model writes as a circle, a rectangle, a path or a small SVG, turned into strokes a pointer can draw.

- draw_strokes takes {"circle": [cx, cy, r]}, {"ellipse": …}, {"rect": …}, {"line": …} and {"path": "M… C…"} beside point lists.
- draw_picture's SVG is checked here first, so a mistake comes back as one exact sentence the model can act on, and its outlines are
  worked out here for an app that takes no pasted picture.
"""

from __future__ import annotations

import math
import re
import xml.etree.ElementTree as ET
from typing import Any, Iterator

Points = list[tuple[float, float]]
Matrix = tuple[float, float, float, float, float, float]  # a b c d e f, as in SVG
_SAME: Matrix = (1.0, 0.0, 0.0, 1.0, 0.0, 0.0)
_NUMBER = re.compile(r"[-+]?(?:\d+\.?\d*|\.\d+)(?:[eE][-+]?\d+)?")
_GAP = re.compile(r"[\s,]*")
_TAKES = {"M": 2, "L": 2, "H": 1, "V": 1, "C": 6, "S": 4, "Q": 4, "T": 2, "A": 7, "Z": 0}
MAX_SVG = 200_000


# ── paths ───────────────────────────────────────────────────────────────

def _commands(d: str) -> Iterator[tuple[str, list[float]]]:
    """A path's commands with their numbers, each repeat on its own ("L 1 1 2 2" is two lines)."""
    at, letter, first = _GAP.match(d).end(), "", True  # type: ignore[union-attr]
    while at < len(d):
        if d[at].isalpha():
            letter = d[at]
            if letter.upper() not in _TAKES:
                raise ValueError(f"path: unknown command '{letter}' at character {at + 1}")
            at, first = _GAP.match(d, at + 1).end(), True  # type: ignore[union-attr]
            if letter in "Zz":
                yield letter, []
                continue
        elif not letter or letter in "Zz":
            raise ValueError(f"path: a command letter (M, L, C…) is missing at character {at + 1}")
        values: list[float] = []
        need = _TAKES[letter.upper()]
        while len(values) < need:
            if letter in "Aa" and len(values) in (3, 4) and at < len(d) and d[at] in "01":
                values.append(float(d[at]))  # an arc's two flags may be written without a space
                at = _GAP.match(d, at + 1).end()  # type: ignore[union-attr]
                continue
            number = _NUMBER.match(d, at)
            if not number:
                raise ValueError(f"path: '{letter}' needs {need} numbers; found '{d[at:at + 8] or 'the end'}' at character {at + 1}")
            values.append(float(number.group()))
            at = _GAP.match(d, number.end()).end()  # type: ignore[union-attr]
        yield ({"M": "L", "m": "l"}.get(letter, letter) if not first else letter), values
        first = False


def _bezier(points: list[tuple[float, float]], detail: float) -> Points:
    length = sum(math.dist(a, b) for a, b in zip(points, points[1:]))
    steps = max(4, min(60, int(length / detail)))
    out = []
    for i in range(1, steps + 1):
        t, level = i / steps, points
        while len(level) > 1:
            level = [(a[0] + (b[0] - a[0]) * t, a[1] + (b[1] - a[1]) * t) for a, b in zip(level, level[1:])]
        out.append(level[0])
    return out


def _arc(start: tuple[float, float], values: list[float], end: tuple[float, float], detail: float) -> Points:
    rx, ry, turn, large, sweep = abs(values[0]), abs(values[1]), math.radians(values[2]), values[3] != 0, values[4] != 0
    if not rx or not ry or start == end:
        return [end]
    cos, sin = math.cos(turn), math.sin(turn)
    dx, dy = (start[0] - end[0]) / 2, (start[1] - end[1]) / 2
    x, y = cos * dx + sin * dy, -sin * dx + cos * dy
    grow = (x / rx) ** 2 + (y / ry) ** 2
    if grow > 1:
        rx, ry = rx * math.sqrt(grow), ry * math.sqrt(grow)
    under = (rx * y) ** 2 + (ry * x) ** 2
    k = math.sqrt(max(0.0, ((rx * ry) ** 2 - under) / under)) * (-1 if large == sweep else 1)
    cx, cy = k * rx * y / ry, -k * ry * x / rx
    mid = cos * cx - sin * cy + (start[0] + end[0]) / 2, sin * cx + cos * cy + (start[1] + end[1]) / 2
    first = math.atan2((y - cy) / ry, (x - cx) / rx)
    sweep_by = math.atan2((-y - cy) / ry, (-x - cx) / rx) - first
    if sweep and sweep_by < 0:
        sweep_by += 2 * math.pi
    elif not sweep and sweep_by > 0:
        sweep_by -= 2 * math.pi
    steps = max(6, min(90, int(abs(sweep_by) * max(rx, ry) / detail)))
    out = []
    for i in range(1, steps + 1):
        a = first + sweep_by * i / steps
        out.append((mid[0] + rx * math.cos(a) * cos - ry * math.sin(a) * sin, mid[1] + rx * math.cos(a) * sin + ry * math.sin(a) * cos))
    return out


def path(d: str, detail: float = 12.0) -> list[Points]:
    """An SVG path as point lists, one for each part of it. `detail` is about how far apart points on a curve are."""
    parts: list[Points] = []
    at = begin = (0.0, 0.0)
    handle, before = at, ""
    for letter, v in _commands(d or ""):
        kind, relative = letter.upper(), letter.islower()
        if not parts and kind != "M":
            raise ValueError("path: it must start with M (where the pen goes down)")
        ox, oy = at if relative else (0.0, 0.0)
        if kind == "M":
            at = begin = (v[0] + ox, v[1] + oy)
            parts.append([at])
        elif kind == "Z":
            if parts[-1][-1] != begin:
                parts[-1].append(begin)
            at = begin
        else:
            if before == "Z":
                parts.append([at])
            if kind in "LT" or kind in "HV":
                end = {"H": lambda: (v[0] + ox, at[1]), "V": lambda: (at[0], v[0] + oy)}.get(kind, lambda: (v[-2] + ox, v[-1] + oy))()
            else:
                end = (v[-2] + ox, v[-1] + oy)
            mirrored = (2 * at[0] - handle[0], 2 * at[1] - handle[1])
            if kind in "LHV":
                parts[-1].append(end)
            elif kind == "A":
                parts[-1] += _arc(at, v, end, detail)
            else:
                pairs = [(v[i] + ox, v[i + 1] + oy) for i in range(0, len(v), 2)]
                if kind == "S":
                    pairs.insert(0, mirrored if before in "CS" else at)
                elif kind == "T":
                    pairs.insert(0, mirrored if before in "QT" else at)
                parts[-1] += _bezier([at, *pairs], detail)
                handle = pairs[-2]
            at = end
        if kind not in "CSQT":
            handle = at
        before = kind
    if not parts:
        raise ValueError("path: it is empty")
    return parts


def ellipse(cx: float, cy: float, rx: float, ry: float, detail: float = 12.0) -> Points:
    steps = max(16, min(120, int(2 * math.pi * max(rx, ry) / detail)))
    return [(cx + rx * math.cos(2 * math.pi * i / steps), cy + ry * math.sin(2 * math.pi * i / steps)) for i in range(steps + 1)]


def rect(x: float, y: float, w: float, h: float) -> Points:
    return [(x, y), (x + w, y), (x + w, y + h), (x, y + h), (x, y)]


# ── draw_strokes' shapes ────────────────────────────────────────────────

_SHAPES = {"circle": (3, "[cx, cy, r]"), "ellipse": (4, "[cx, cy, rx, ry]"), "rect": (4, "[x, y, width, height]"), "line": (4, "[x1, y1, x2, y2]")}


def strokes_of(item: Any, number: int = 1) -> list[Points]:
    """One entry of draw_strokes as strokes: a list of points, or a shape by name."""
    if isinstance(item, dict):
        out: list[Points] = []
        for name, value in item.items():
            kind = str(name).lower()
            if kind == "path":
                try:
                    out += path(str(value))
                except ValueError as exc:
                    raise ValueError(f"stroke {number}: {exc}") from None
                continue
            if kind == "points":
                out += strokes_of(value, number)
                continue
            if kind not in _SHAPES:
                raise ValueError(f"stroke {number}: '{name}' isn't a shape; use circle, ellipse, rect, line, path or a list of points.")
            count, form = _SHAPES[kind]
            if not isinstance(value, (list, tuple)) or len(value) != count:
                raise ValueError(f"stroke {number}: {kind} takes {form}.")
            v = [float(n) for n in value]
            out.append({"circle": lambda: ellipse(v[0], v[1], v[2], v[2]), "ellipse": lambda: ellipse(*v), "rect": lambda: rect(*v),
                        "line": lambda: [(v[0], v[1]), (v[2], v[3])]}[kind]())
        return out
    if isinstance(item, str):
        return strokes_of({"path": item}, number)
    try:
        points = [(float(p[0]), float(p[1])) for p in item]
    except (TypeError, ValueError, IndexError):
        raise ValueError(f"stroke {number}: give a list of [x, y] points or a shape like {{\"circle\": [500, 500, 200]}}.") from None
    return [points] if len(points) >= 2 else []


# ── a small SVG ─────────────────────────────────────────────────────────

_NO_SHAPES = {"defs", "clipPath", "mask", "symbol", "marker", "pattern", "linearGradient", "radialGradient", "filter", "style", "title",
              "desc", "metadata"}


def _times(m: Matrix, n: Matrix) -> Matrix:
    return (m[0] * n[0] + m[2] * n[1], m[1] * n[0] + m[3] * n[1], m[0] * n[2] + m[2] * n[3], m[1] * n[2] + m[3] * n[3],
            m[0] * n[4] + m[2] * n[5] + m[4], m[1] * n[4] + m[3] * n[5] + m[5])


def transform(text: str) -> Matrix:
    total = _SAME
    left = re.sub(r"(\w+)\s*\(([^)]*)\)", "", text or "").strip(" ,\t\r\n")
    if left:
        raise ValueError(f"transform: can't read '{left[:30]}'")
    for name, inside in re.findall(r"(\w+)\s*\(([^)]*)\)", text or ""):
        v = [float(n) for n in _NUMBER.findall(inside)]
        if name == "matrix" and len(v) == 6:
            step: Matrix = tuple(v)  # type: ignore[assignment]
        elif name == "translate" and len(v) in (1, 2):
            step = (1, 0, 0, 1, v[0], v[1] if len(v) > 1 else 0)
        elif name == "scale" and len(v) in (1, 2):
            step = (v[0], 0, 0, v[-1], 0, 0)
        elif name == "rotate" and len(v) in (1, 3):
            c, s = math.cos(math.radians(v[0])), math.sin(math.radians(v[0]))
            step = (c, s, -s, c, 0, 0)
            if len(v) == 3:
                step = _times(_times((1, 0, 0, 1, v[1], v[2]), step), (1, 0, 0, 1, -v[1], -v[2]))
        elif name in ("skewX", "skewY") and len(v) == 1:
            t = math.tan(math.radians(v[0]))
            step = (1, 0, t, 1, 0, 0) if name == "skewX" else (1, t, 0, 1, 0, 0)
        else:
            raise ValueError(f"transform: '{name}({inside})' isn't right")
        total = _times(total, step)
    return total


def _length(element: ET.Element, name: str, whole: float = 0.0, default: float = 0.0) -> float:
    text = (element.get(name) or "").strip()
    if not text:
        return default
    number = _NUMBER.match(text)
    if not number or text[number.end():].strip() not in ("", "px", "%", "pt", "em"):
        raise ValueError(f"{name}=\"{text}\" isn't a number")
    return float(number.group()) * (whole / 100 if text.endswith("%") else 1)


class Svg:
    """A checked SVG: its text ready to paint, the part of the plane it shows, and its outlines."""

    def __init__(self, text: str) -> None:
        text = (text or "").strip()
        fenced = re.search(r"<svg\b.*</svg\s*>", text, re.S | re.I)
        if fenced:
            text = fenced.group()
        elif not re.match(r"<\w", text):
            raise ValueError("That isn't an SVG: write <svg viewBox=\"0 0 400 400\">…</svg>.")
        elif not re.match(r"<svg\b", text, re.I) and "</svg" not in text:
            text = f"<svg>{text}</svg>"  # just the shapes
        if len(text) > MAX_SVG:
            raise ValueError(f"The SVG is too long ({len(text)} characters, at most {MAX_SVG}).")
        if re.search(r"<!(DOCTYPE|ENTITY)", text, re.I):
            raise ValueError("Leave out DOCTYPE and entities; start with <svg …>.")
        opening = re.match(r"<svg\b[^>]*>", text, re.I)
        if opening and "xmlns=" not in opening.group():
            text = text[:4] + ' xmlns="http://www.w3.org/2000/svg"' + text[4:]
        if "xlink:" in text and "xmlns:xlink" not in text:
            text = text[:4] + ' xmlns:xlink="http://www.w3.org/1999/xlink"' + text[4:]
        try:
            root = ET.fromstring(text)
        except ET.ParseError as exc:
            line, column = getattr(exc, "position", (1, 0))
            lines = text.splitlines() or [""]
            near = lines[min(line, len(lines)) - 1][max(0, column - 30): column + 30]
            raise ValueError(f"The SVG isn't well formed: {str(exc).split(':')[0]} at line {line}, column {column}, near «{near}».") from None
        self._ids = {e.get("id"): e for e in root.iter() if e.get("id")}
        self.outlines: list[Points] = []
        box = [float(n) for n in _NUMBER.findall(root.get("viewBox") or "")]
        width, height = _length(root, "width", 0, 0), _length(root, "height", 0, 0)
        whole = (box[2], box[3]) if len(box) == 4 else (width or 100.0, height or 100.0)
        self._whole = whole
        self._count = 0
        self._walk(root, _SAME, 0, top=True)
        if not self._count:
            raise ValueError("The SVG has no shapes in it: add path, circle, ellipse, rect, line, polyline, polygon or text.")
        if len(box) != 4 or box[2] <= 0 or box[3] <= 0:
            box = [0.0, 0.0, width, height] if width and height else self._bounds()
            if not (width and height):  # sizes that say nothing on their own make way for what the shapes take
                head = re.match(r"<svg\b[^>]*>", text, re.I).group()  # type: ignore[union-attr]
                text = re.sub(r"\s(viewBox|width|height)=(\"[^\"]*\"|'[^']*')", "", head) + text[len(head):]
            text = f'{text[:4]} viewBox="{box[0]:g} {box[1]:g} {box[2]:g} {box[3]:g}"{text[4:]}'
        self.text = text
        self.box = tuple(box)
        self.has_text = any(_tag(e) == "text" for e in root.iter())

    @property
    def ratio(self) -> float:
        """Width over height."""
        return self.box[2] / self.box[3]

    def _bounds(self) -> list[float]:
        xs, ys = [p[0] for s in self.outlines for p in s], [p[1] for s in self.outlines for p in s]
        if not xs:
            return [0.0, 0.0, 100.0, 100.0]
        edge = max(max(xs) - min(xs), max(ys) - min(ys), 1.0) * 0.03
        return [min(xs) - edge, min(ys) - edge, max(xs) - min(xs) + 2 * edge, max(ys) - min(ys) + 2 * edge]

    def _walk(self, element: ET.Element, matrix: Matrix, depth: int, top: bool = False) -> None:
        tag = _tag(element)
        if depth > 40 or (tag in _NO_SHAPES and not top) or "none" == (element.get("display") or ""):
            return
        try:
            if tag == "image" and not (element.get("href") or element.get("{http://www.w3.org/1999/xlink}href") or "").startswith("data:"):
                raise ValueError("outside pictures can't be used; draw it with shapes")
            if element.get("transform"):
                matrix = _times(matrix, transform(element.get("transform") or ""))
            shapes = self._shape(element, tag)
        except ValueError as exc:
            mark = f' id="{element.get("id")}"' if element.get("id") else ""
            raise ValueError(f"<{tag}{mark}> number {self._count + 1}: {exc}") from None
        if shapes is not None:
            self._count += 1
            a, b, c, d, e, f = matrix
            self.outlines += [[(a * x + c * y + e, b * x + d * y + f) for x, y in s] for s in shapes if len(s) > 1]
        if tag == "use":
            href = element.get("href") or element.get("{http://www.w3.org/1999/xlink}href") or ""
            target = self._ids.get(href.lstrip("#"))
            if target is None:
                raise ValueError(f'<use href="{href}">: nothing has that id.')
            moved = _times(matrix, (1, 0, 0, 1, _length(element, "x"), _length(element, "y")))
            if _tag(target) == "symbol":
                for child in target:
                    self._walk(child, moved, depth + 1)
            else:
                self._walk(target, moved, depth + 1)
            return
        for child in element:
            if isinstance(child.tag, str):
                self._walk(child, matrix, depth + 1)

    def _shape(self, e: ET.Element, tag: str) -> list[Points] | None:
        w, h = self._whole
        detail = max(w, h) / 80
        if tag == "path":
            return path(e.get("d") or "", detail)
        if tag == "circle":
            r = _length(e, "r", w)
            return [ellipse(_length(e, "cx", w), _length(e, "cy", h), r, r, detail)]
        if tag == "ellipse":
            return [ellipse(_length(e, "cx", w), _length(e, "cy", h), _length(e, "rx", w), _length(e, "ry", h), detail)]
        if tag == "rect":
            return [rect(_length(e, "x", w), _length(e, "y", h), _length(e, "width", w), _length(e, "height", h))]
        if tag == "line":
            return [[(_length(e, "x1", w), _length(e, "y1", h)), (_length(e, "x2", w), _length(e, "y2", h))]]
        if tag in ("polyline", "polygon"):
            numbers = [float(n) for n in _NUMBER.findall(e.get("points") or "")]
            if len(numbers) < 4 or len(numbers) % 2:
                raise ValueError(f"points needs x,y pairs (it has {len(numbers)} numbers)")
            points = list(zip(numbers[::2], numbers[1::2]))
            return [points + points[:1] if tag == "polygon" else points]
        return [] if tag in ("text", "image") else None


def _tag(element: ET.Element) -> str:
    return element.tag.rsplit("}", 1)[-1] if isinstance(element.tag, str) else ""
