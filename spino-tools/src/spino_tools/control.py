"""Spino's hands: its own pointer, the keyboard, drawing, and the buttons of the window in front.

- Mouse: click, double-click, right-click, drag, scroll, with a pointer of Spino's own: messages straight to its window, or a pen the
  system makes for it (pen.py). The person's cursor stays theirs; only where an app takes neither is it borrowed for some milliseconds.
- Keys: shortcuts like "ctrl+s" (a few that open a command prompt or the power menu are refused).
- Drawing: strokes the model works out itself (nothing ready-made), or a small SVG it wrote, painted and pasted (picture.py), inside
  the drawing area of the window in front. The drawing area is found as the largest plain white region of the window, so a drawing
  lands on the page and not on a toolbar.
- Window controls: the buttons, menus, tabs and fields of the window in front, by name, read in one call and pressed through the
  system's accessibility layer (uia.py).
- Bringing an app's window to the front and waiting for it after it was opened, on the screen the person wants.

The Windows calls live in WindowsInput; tests use a fake with the same methods.
"""

from __future__ import annotations

import difflib
import math
import re
import sys
import time
from contextlib import contextmanager
from dataclasses import dataclass
from typing import Any, Callable, Iterable, Iterator, Protocol

from . import pixels, screens, shapes, store
from .textnorm import normalize

# Before any library that comes with Windows calls of its own can choose scaled positions for the whole program.
screens.true_pixels()

Point = tuple[int, int]
Box = tuple[int, int, int, int]  # left, top, right, bottom


class Input(Protocol):
    def move(self, x: int, y: int) -> None: ...
    def button(self, which: str, down: bool) -> None: ...
    def wheel(self, clicks: int) -> None: ...
    def key(self, vk: int, down: bool) -> None: ...
    def cursor(self) -> Point: ...
    def foreground_box(self) -> Box | None: ...
    def foreground_title(self) -> str: ...
    def grab(self, box: Box) -> Any: ...
    def sleep(self, seconds: float) -> None: ...
    def focus(self, app: str) -> bool: ...
    def elements(self, limit: int) -> list[dict]: ...


# ── keys ────────────────────────────────────────────────────────────────

_VK: dict[str, int] = {
    "ctrl": 0x11, "control": 0x11, "alt": 0x12, "shift": 0x10, "win": 0x5B, "windows": 0x5B,
    "enter": 0x0D, "return": 0x0D, "esc": 0x1B, "escape": 0x1B, "tab": 0x09, "space": 0x20, "backspace": 0x08,
    "delete": 0x2E, "del": 0x2E, "insert": 0x2D, "home": 0x24, "end": 0x23, "pageup": 0x21, "pagedown": 0x22,
    "up": 0x26, "down": 0x28, "left": 0x25, "right": 0x27, "printscreen": 0x2C,
    "volumeup": 0xAF, "volumedown": 0xAE, "mute": 0xAD, "playpause": 0xB3, "next": 0xB0, "previous": 0xB1,
    **{f"f{n}": 0x6F + n for n in range(1, 13)},
    **{chr(c): c - 32 for c in range(ord("a"), ord("z") + 1)},
    **{str(d): 0x30 + d for d in range(10)},
    "+": 0xBB, "plus": 0xBB, "-": 0xBD, "minus": 0xBD, "=": 0xBB, ".": 0xBE, ",": 0xBC, "/": 0xBF,
}
_MODIFIERS = {0x11, 0x12, 0x10, 0x5B}
# Shortcuts that open a place to run commands or the power/admin menus: never pressed by Spino.
REFUSED_SHORTCUTS = {"win+r", "win+x", "ctrl+shift+esc", "ctrl+alt+delete", "ctrl+alt+del", "win+l"}


def parse_shortcut(shortcut: str) -> list[int]:
    names = [part.strip().lower() for part in (shortcut or "").replace(" ", "").split("+") if part.strip()]
    if not names:
        raise ValueError("Say which keys, like 'ctrl+s' or 'enter'.")
    if "+".join(n if n not in {"control", "windows", "escape", "del"} else {"control": "ctrl", "windows": "win", "escape": "esc",
                                                                       "del": "delete"}[n] for n in names) in REFUSED_SHORTCUTS:
        raise ValueError(f"Spino doesn't press {shortcut}.")
    codes = []
    for name in names:
        if name not in _VK:
            raise ValueError(f"Unknown key '{name}'.")
        codes.append(_VK[name])
    if len([c for c in codes if c not in _MODIFIERS]) > 1:
        raise ValueError("Press one key at a time, with modifiers like ctrl or shift.")
    return codes


def key_presses(keys: str) -> list[list[int] | str]:
    """What to press, in order: "ctrl+s" is one shortcut, "down down enter" three keys. A character no key is known for ("*") is typed."""
    presses: list[list[int] | str] = []
    # "ctrl + s" is one shortcut; a plus standing alone ("2 + 2") is the character.
    joined = re.sub(r"(?i)\b(ctrl|control|alt|shift|win|windows)\s*\+\s*", r"\1+", (keys or "").strip())
    for part in re.split(r"[\s,]+", joined) if joined != "," else [","]:
        if not part:
            continue
        names = [name for name in part.split("+") if name]
        if re.fullmatch(r"-?\d+(\.\d+)?", part) and len(part) > 1 or len(part) == 1 and part.lower() not in _VK or part in "+*" or len(names) > 1 and all(len(name) == 1 for name in names):
            presses.append(part)  # characters to type: "*", "+", "5+5"
        else:
            presses.append(parse_shortcut(part))
    if not presses:
        raise ValueError("Say which keys, like 'ctrl+s' or 'enter'.")
    if len(presses) > 60:
        raise ValueError("That is a lot of keys: use type_text for text.")
    return presses


# A drawing is a list of strokes; a stroke is a list of points in a 0..1 box (x right, y down).
Stroke = list[tuple[float, float]]


# ── finding the drawing area ────────────────────────────────────────────

def largest_white_box(pixels: list[list[bool]]) -> tuple[int, int, int, int] | None:
    """Largest all-True rectangle in a grid (row-major), as (left, top, right, bottom) cell indices, inclusive-exclusive."""
    if not pixels or not pixels[0]:
        return None
    width = len(pixels[0])
    heights = [0] * width
    best, best_area = None, 0
    for row, line in enumerate(pixels):
        for col in range(width):
            heights[col] = heights[col] + 1 if line[col] else 0
        stack: list[int] = []
        for col in range(width + 1):
            height = heights[col] if col < width else 0
            while stack and heights[stack[-1]] >= height:
                top = stack.pop()
                left = stack[-1] + 1 if stack else 0
                area = heights[top] * (col - left)
                if area > best_area:
                    best_area, best = area, (left, row - heights[top] + 1, col, row + 1)
            stack.append(col)
    return best


def _fill_specks(grid: list[list[bool]], most: int = 9) -> None:
    """Counts a tiny mark on white as white: the brush an app shows under the person's cursor must not cut the page in two."""
    height, width = len(grid), len(grid[0]) if grid else 0
    seen: set[tuple[int, int]] = set()
    for y in range(height):
        for x in range(width):
            if grid[y][x] or (x, y) in seen:
                continue
            mark, waiting, touches_edge = [], [(x, y)], False
            seen.add((x, y))
            while waiting:
                cx, cy = waiting.pop()
                mark.append((cx, cy))
                for nx, ny in ((cx - 1, cy), (cx + 1, cy), (cx, cy - 1), (cx, cy + 1)):
                    if not (0 <= nx < width and 0 <= ny < height):
                        touches_edge = True
                    elif not grid[ny][nx] and (nx, ny) not in seen:
                        seen.add((nx, ny))
                        waiting.append((nx, ny))
            if len(mark) <= most and not touches_edge:
                for mx, my in mark:
                    grid[my][mx] = True


def find_canvas(io: Input, cell: int = 6) -> Box | None:
    """The largest plain white area of the window in front, in screen pixels; None if there is no clear one."""
    window = io.foreground_box()
    if not window:
        return None
    image = io.grab(window)
    if image is None:
        return None
    width, height = image.size
    small = image.convert("L").resize((max(1, width // cell), max(1, height // cell)))
    w, h = small.size
    data = small.tobytes()
    # Pure white only: a light toolbar (#F9F9F9) is not a page.
    grid = [[data[y * w + x] >= 253 for x in range(w)] for y in range(h)]
    _fill_specks(grid)
    found = largest_white_box(grid)
    if not found:
        return None
    left, top, right, bottom = found
    if (right - left) * cell < 120 or (bottom - top) * cell < 90:
        return None
    return (window[0] + left * cell, window[1] + top * cell, window[0] + right * cell, window[1] + bottom * cell)


def place(strokes: list[Stroke], box: Box, size: float = 0.6, keep_ratio: bool = True) -> list[list[Point]]:
    """Fits normalized strokes into the middle of `box`, taking `size` of its smaller side."""
    left, top, right, bottom = box
    width, height = right - left, bottom - top
    size = min(0.95, max(0.1, size))
    side_x = side_y = min(width, height) * size
    if not keep_ratio:
        side_x, side_y = width * size, height * size
    x0, y0 = left + (width - side_x) / 2, top + (height - side_y) / 2
    return [[(round(x0 + x * side_x), round(y0 + y * side_y)) for x, y in stroke] for stroke in strokes]


def _densify(stroke: list[Point], step: float = 6.0) -> list[Point]:
    """Adds points along long segments, so apps that join only nearby points still draw a smooth line."""
    out: list[Point] = []
    for (x1, y1), (x2, y2) in zip(stroke, stroke[1:]):
        count = max(1, int(math.hypot(x2 - x1, y2 - y1) / step))
        out += [(round(x1 + (x2 - x1) * i / count), round(y1 + (y2 - y1) * i / count)) for i in range(count)]
    return out + stroke[-1:]


# ── actions ─────────────────────────────────────────────────────────────

class PersonTookOver(RuntimeError):
    """The person moved the mouse or switched windows while Spino was drawing with the one cursor: Spino lets go at once, waits a
    moment, and goes on."""


PAUSED = ("You kept using the mouse, so I waited and stopped there. Say \"go on\" when you're done and I'll carry on. "
          "(كنت بتستخدم الماوس فاستنيتك ووقفت هنا. قولّي \"كمّل\" لما تخلص وهكمّل.)")
NOTHING_CHANGED = "Nothing changed there. If the click was ignored, click again: the next way is used."
STEP = 0.02  # how often the screen is looked at while waiting for something to happen

# Which way each kind of window takes a click or a stroke ("window": messages straight to it, "pen": Spino's own pen), learned the
# first time and kept, so later ones go straight there. The names are program/window class, like "mspaint/MSPaintView".
_WAYS_FILE = "pointer-ways.json"
# Windows drawn by the newer Windows frameworks take no messages from outside: straight to the pen.
_PEN_FIRST = ("/windows.ui.", "/applicationframe", "/microsoft.ui.", "/xaml_")
# These were seen to take messages; anything that is slow to show its answer is then not pressed twice.
_WINDOW_FIRST = ("/chrome_", "/mspaint", "/edit", "/richedit", "/button")
_ways: dict[str, str] | None = None
_misses: dict[str, int] = {}
_tried: dict[str, Any] = {}  # the last click nothing came of, and the ways it was tried


def _known_ways() -> dict[str, str]:
    global _ways
    if _ways is None:
        saved = store.read_json(_WAYS_FILE, {})
        _ways = {str(k): str(v) for k, v in saved.items()} if isinstance(saved, dict) else {}
    return _ways


def _keep_way(key: str, way: str | None) -> None:
    ways = _known_ways()
    _misses.pop(key, None)
    if ways.get(key) == way:
        return
    if way is None:
        ways.pop(key, None)
    else:
        ways[key] = way
    try:
        store.write_json(_WAYS_FILE, dict(list(ways.items())[-300:]))
    except OSError:
        pass  # it is learned again next time


@dataclass
class Hands:
    io: Input
    _expected: Point | None = None
    _front: str | None = None

    # ── Spino's own pointer, beside the person's ──
    # Spino works in a window of its own (the one it opened or brought up), on whichever screen that window is, while the person goes
    # on with theirs. A control is pressed through the app itself; a position is clicked by messages straight to the window, else with
    # Spino's own pen (pen.py). Neither moves, holds or waits for the person's mouse. Only where both are impossible is the cursor
    # borrowed: there, click and back within a few milliseconds, never while the person holds a button.

    def _window(self) -> str:
        """Which window is in front: its handle where the system gives one, else its title without the unsaved-changes mark. A title
        that changes by itself (Paint's '*' once the picture changes, a page that loads) is the same window, not the person taking over."""
        handle = getattr(self.io, "foreground_handle", None)
        if handle is not None:
            try:
                return f"#{handle()}"
            except (OSError, RuntimeError):
                pass
        return self.io.foreground_title().lstrip("*● ").strip()

    def _begin(self) -> Point:
        self._expected = None
        self._front = self._window()
        return self.io.cursor()

    def _check(self) -> None:
        if self._expected is not None:
            x, y = self.io.cursor()
            if abs(x - self._expected[0]) > 4 or abs(y - self._expected[1]) > 4:
                raise PersonTookOver(PAUSED)
        if self._front is not None and self._window() != self._front:
            raise PersonTookOver(PAUSED)

    def _move(self, x: int, y: int) -> None:
        self._check()
        self.io.move(x, y)
        self._expected = (x, y)

    def _end(self, home: Point) -> None:
        """Puts the cursor back where the person left it (not when they took it: then it is theirs where it is)."""
        try:
            if self._expected is not None and home != self._expected:
                self.io.move(*home)
        finally:
            self._expected = None
            self._front = None

    def wait_free(self, most: float = 1.5) -> bool:
        """Waits while the person holds a mouse button or a key down (never for their hand to be still). False if they kept holding."""
        held = getattr(self.io, "held", None)
        if held is None:
            return True
        deadline, free = time.monotonic() + most, 0
        while free < 2:
            free = 0 if held() else free + 1
            if free < 2:
                if not free and time.monotonic() >= deadline:
                    return False
                self.io.sleep(STEP)
        return True

    def _person_busy(self) -> bool:
        """Whether the person was using the mouse or keyboard in the last seconds (then their window gets the keyboard back)."""
        idle = getattr(self.io, "idle_seconds", None)
        try:
            return idle is None or idle() < 5.0
        except (OSError, RuntimeError):
            return True

    @contextmanager
    def own_keyboard(self) -> Iterator[None]:
        """Keys reach only the window in front. When that is another window, Spino brings its own (or the dialog it opened) forward for
        them, and hands the keyboard back if the person was using theirs."""
        work = getattr(self.io, "work_handle", None)
        activate = getattr(self.io, "activate", None)
        front_of = getattr(self.io, "foreground_handle", None)
        target = work() if work is not None else 0
        front = front_of() if front_of is not None else 0
        same = getattr(self.io, "same_app", None)
        if not target or activate is None or target == front or (same is not None and same(target, front)):
            yield
            return
        self.wait_free()
        busy = self._person_busy()
        if not activate(target):
            title = self.io.foreground_title()
            raise RuntimeError(f"Windows didn't let '{title or 'my window'}' come forward; focus_app it, then do this again.")
        try:
            yield
        finally:
            alive = getattr(self.io, "alive", None)
            if front and busy and (alive is None or alive(front)):
                self.io.sleep(0.05)
                activate(front, False)

    def over_canvas(self) -> None:
        """Working by hand in Blender, whose keys go to whatever part of it the cursor is over: the cursor is put over its 3D view."""
        if not store.by_hand() or getattr(self.io, "program_of", None) is None or self.io.program_of(self.io.work_handle()) != "blender":
            return
        window = self.io.foreground_box()
        if not window:
            return
        x, y = self.io.cursor()
        width, height = window[2] - window[0], window[3] - window[1]
        view = (window[0] + width // 10, window[1] + height // 6, window[0] + width * 7 // 10, window[1] + height * 3 // 4)
        if not (view[0] < x < view[2] and view[1] < y < view[3]):
            self.io.move((view[0] + view[2]) // 2, (view[1] + view[3]) // 2)
            self.io.sleep(0.05)

    def _uncover(self, at: Point) -> None:
        uncover = getattr(self.io, "uncover", None)
        if uncover is not None:
            try:
                uncover(at[0], at[1])
            except (OSError, RuntimeError):
                pass

    def _landed(self, before: Any, box: Box, check: Callable[[Any, Any], bool] | None, wait: float, title: str,
                window: Box | None = None, whole: Any = None) -> str:
        """Looks every few milliseconds, up to `wait` seconds, whether something changed: "here", or "elsewhere" in the window (when its
        earlier picture is given); "" for nothing. Ends the moment something did."""
        deadline = time.monotonic() + wait
        for _ in range(int(wait / STEP) + 1):
            self.io.sleep(STEP)
            after = self.io.grab(box)
            if check is None and self.io.foreground_title() != title:
                return "here"
            if _changed(before, after) and (check is None or check(before, after)):
                return "here"
            if window and whole is not None and pixels.changed(whole, self.io.grab(window), 200):
                return "elsewhere"
            if time.monotonic() >= deadline:
                break
        return ""

    def _own_way(self, what: str, at: Point, box: Box, ways: dict[str, Callable[[], bool]],
                 check: Callable[[Any, Any], bool] | None = None) -> tuple[str, bool]:
        """Does something at `at` with Spino's own pointer: the way this kind of window is known to take, else each in turn until the
        screen shows it landed. Returns the way that was used last ("" for none) and whether it was seen to land."""
        surface = getattr(self.io, "surface", None)
        kind = surface(at) if surface is not None else ""
        key = f"{what}:{kind}" if kind else ""
        known = _known_ways().get(key) or next((way for way, marks in (("pen", _PEN_FIRST), ("window", _WINDOW_FIRST))
                                                if any(mark in kind.lower() for mark in marks)), "")
        spot = f"{what}:{at}"
        window = self.io.foreground_box() if check is None else None
        tried = _tried["ways"] if _tried.get("spot") == spot and time.monotonic() - _tried["at"] < 30 else set()
        used = ""
        for way in sorted(ways, key=lambda w: w != known):
            if way in tried:
                continue
            before, title = self.io.grab(box), self.io.foreground_title()
            whole = self.io.grab(window) if window else None
            if before is None or not ways[way]():
                continue
            used = way
            tried.add(way)
            landed = self._landed(before, box, check, 0.25 if way == known else 0.35, title, window, whole)
            if landed == "here":
                if key:
                    _keep_way(key, way)
                _tried.clear()
                return way, True
            if landed:
                # Something changed elsewhere in the window (a display, a list): it landed, and must not be done twice. A moving page
                # looks the same, so when the same spot is clicked again after a message, the pen has its turn.
                if way == "pen":
                    tried.discard(way)
                    if key:
                        _keep_way(key, way)
                _tried.update({"spot": spot, "at": time.monotonic(), "ways": tried})
                return way, True
            if way == known and check is None:  # it takes this way: there was simply nothing to see
                _misses[key] = _misses.get(key, 0) + 1
                if _misses[key] >= 4:
                    _keep_way(key, None)
                break
        _tried.update({"spot": spot, "at": time.monotonic(), "ways": tried})
        return used, False

    def _pen(self, act: Callable[[Any], bool], at: Point) -> Callable[[], bool] | None:
        """An action with Spino's pen, or None where there is no pen."""
        pen = getattr(self.io, "pen", None)
        if pen is None or not pen.available:
            return None
        in_mine = getattr(self.io, "on_top_at", None)

        def go() -> bool:
            if not self.wait_free():
                return False
            if in_mine is not None and not in_mine(*at):  # another window lies over it: the pen would press that one
                activate, work = getattr(self.io, "activate", None), getattr(self.io, "work_handle", None)
                if activate is None or work is None or not activate(work()) or not in_mine(*at):
                    return False
            noted = getattr(self.io, "own_input", None)
            try:
                return act(pen)
            finally:
                if noted is not None:
                    noted()

        return go

    @contextmanager
    def _their_window(self) -> Iterator[None]:
        """A pen tap brings Spino's window forward; a person busy in another one gets the keyboard back."""
        front_of, activate = getattr(self.io, "foreground_handle", None), getattr(self.io, "activate", None)
        front = front_of() if front_of is not None else 0
        busy = bool(front) and self._person_busy()
        try:
            yield
        finally:
            if front and busy and activate is not None and front_of is not None and front_of() != front:
                same, work = getattr(self.io, "same_app", None), getattr(self.io, "work_handle", None)
                if same is not None and work is not None and not same(front, work()) and self.io.alive(front):
                    activate(front, False)

    def _with_mouse(self, act: Callable[[], None]) -> bool:
        """The last resort: `act` with the real cursor, in Spino's own window, and the cursor put back at once. A button the person holds
        is never fought: it waits for it. False when they never let go."""
        for _ in range(4):
            if not self.wait_free(3.0):
                return False
            try:
                with self.own_keyboard():
                    home = self._begin()
                    try:
                        act()
                        return True
                    except PersonTookOver:
                        self._expected = None
                        self.io.sleep(0.4)
                    finally:
                        self._end(home)
            except RuntimeError:
                continue
        return False

    def click(self, at: Point, button: str = "left", double: bool = False) -> dict:
        result = {"ok": True, "clicked": list(at), "button": button, "double": double}
        post = getattr(self.io, "post_click", None)
        ways: dict[str, Callable[[], bool]] = {}
        if post is not None:
            self._uncover(at)
            ways["window"] = lambda: bool(post(at[0], at[1], button, double))
        pen = self._pen(lambda p: p.tap(at, button == "right", double), at) if button != "middle" else None
        if pen is not None:
            ways["pen"] = pen
        if ways:
            with self._their_window():
                way, seen = self._own_way(f"{button}-click", at, _around(at), ways)
            if seen or way == "pen" or (way and "pen" in ways):
                return {**result, "used_your_mouse": False, "by": way, **({} if seen else {"note": NOTHING_CHANGED})}
        _tried.clear()

        def press() -> None:
            self._move(*at)
            for again in range(2 if double else 1):
                if again:
                    self.io.sleep(0.04)
                self.io.button(button, True)
                self.io.sleep(0.01)
                self.io.button(button, False)
            self.io.sleep(0.015)  # the app reads where the pointer is as it takes the click

        if not self._with_mouse(press):
            return {"ok": False, "paused": True, "error": PAUSED}
        return {**result, "used_your_mouse": True, "by": "mouse"}

    def stroke(self, points: list[Point], pause: float = 0.002) -> None:
        """One stroke with the real cursor (the last resort)."""
        if not points:
            return
        self._move(*points[0])
        self.io.button("left", True)
        self.io.sleep(0.015)
        try:
            for point in _densify(points):
                self._move(*point)
                self.io.sleep(pause)
        finally:
            self.io.sleep(0.015)
            self.io.button("left", False)
            self.io.sleep(0.015)

    def _stroke_ways(self, points: list[Point]) -> dict[str, Callable[[], bool]]:
        post = getattr(self.io, "post_stroke", None)
        ways: dict[str, Callable[[], bool]] = {}
        if post is not None:
            ways["window"] = lambda: bool(post(points))
        pen = self._pen(lambda p: p.stroke(points), points[0])
        if pen is not None:
            ways["pen"] = pen
        return ways

    def drag(self, start: Point, end: Point) -> dict:
        result = {"ok": True, "from": list(start), "to": list(end)}
        ways = self._stroke_ways(_densify([start, end], 12.0))
        if ways:
            self._uncover(start)
            box = (min(start[0], end[0]) - 60, min(start[1], end[1]) - 60, max(start[0], end[0]) + 60, max(start[1], end[1]) + 60)
            with self._their_window():
                way, seen = self._own_way("drag", start, box, ways)
            if seen or (way and "pen" in ways):
                return {**result, "used_your_mouse": False, "by": way, **({} if seen else {"note": NOTHING_CHANGED})}
        _tried.clear()
        if not self._with_mouse(lambda: self.stroke([start, end], pause=0.004)):
            return {"ok": False, "paused": True, "error": PAUSED}
        return {**result, "used_your_mouse": True, "by": "mouse"}

    def scroll(self, clicks: int) -> dict:
        """Scrolls Spino's window: sent to it directly where the app takes that, else with the cursor over it for a moment."""
        clicks = max(-30, min(30, clicks))
        window = self.io.foreground_box()
        post = getattr(self.io, "post_wheel", None)
        middle = ((window[0] + window[2]) // 2, (window[1] + window[3]) // 2) if window else (0, 0)
        if window and post is not None:
            self._uncover(middle)
            way, seen = self._own_way("scroll", middle, window, {"window": lambda: bool(post(middle[0], middle[1], clicks))})
            if seen or way and _known_ways().get(f"scroll:{self.io.surface(middle)}" if hasattr(self.io, "surface") else "") == way:
                return {"ok": True, "scrolled": clicks, "used_your_mouse": False, **({} if seen else {"note": "Nothing moved: this may be the end."})}
        _tried.clear()
        if window and getattr(self.io, "work_handle", None) is not None:
            def turn() -> None:
                self._move(*middle)
                self.io.wheel(clicks)
                self.io.sleep(0.03)

            if not self._with_mouse(turn):
                return {"ok": False, "paused": True, "error": PAUSED}
            return {"ok": True, "scrolled": clicks, "used_your_mouse": True}
        self.io.wheel(clicks)
        return {"ok": True, "scrolled": clicks}

    def keys(self, shortcut: str) -> dict:
        from . import apps

        presses = key_presses(shortcut)
        with self.own_keyboard():
            self.over_canvas()
            for at, codes in enumerate(presses):
                if at:
                    self.io.sleep(0.03)
                if isinstance(codes, str):
                    as_keys = getattr(self.io, "type_as_keys", None)
                    if as_keys is None or not as_keys(codes):
                        apps.type_text(codes)
                    continue
                for code in codes:
                    self.io.key(code, True)
                for code in reversed(codes):
                    self.io.key(code, False)
        return {"ok": True, "pressed": shortcut}

    # ── drawing ──

    def ready_canvas(self, wait: float = 12.0) -> Box | None:
        """Waits until the window in front shows a drawing page that stays put (an app still opening shows nothing, or keeps moving)."""
        deadline = time.monotonic() + wait
        last: Box | None = None
        while True:
            canvas = find_canvas(self.io)
            if canvas and last and all(abs(a - b) <= 4 for a, b in zip(canvas, last)):
                return canvas
            last = canvas
            if time.monotonic() >= deadline:
                return canvas
            self.io.sleep(0.05)

    def drawing_area(self, app: str | None = None) -> Box:
        if app:
            self.bring(app)
        window = self.io.foreground_box()
        if window:  # the page is found by looking at it, so nothing may lie over any part of the window
            for across in (1, 3, 5):
                for down in (1, 3, 5):
                    self._uncover((window[0] + (window[2] - window[0]) * across // 6, window[1] + (window[3] - window[1]) * down // 6))
        if app:
            canvas = _whole_page(self.io, self.ready_canvas())
            if canvas:
                return canvas
            raise RuntimeError(f"'{app}' is open but its drawing page isn't ready yet. Try again in a moment.")
        canvas = _whole_page(self.io, find_canvas(self.io))
        if canvas:
            return canvas
        if not window:
            raise RuntimeError("There's no window in front to draw in.")
        left, top, right, bottom = window
        # No white page found: the middle of the window, below where toolbars usually are.
        return (left + (right - left) // 6, top + (bottom - top) // 4, right - (right - left) // 6, bottom - (bottom - top) // 8)

    def draw(self, strokes: list[Stroke], box: Box, size: float = 0.6, keep_ratio: bool = True) -> dict:
        """Draws in `box` with Spino's own pointer. Where the app takes neither messages nor a pen, with the real mouse, which is given
        back where it was afterwards."""
        return self._draw(place(strokes, box, size, keep_ratio), box)

    def _draw(self, placed: list[list[Point]], box: Box) -> dict:
        every = [p for stroke in placed for p in stroke]
        xs, ys = [p[0] for p in every], [p[1] for p in every]
        # Where Spino's own cursor goes on screen, for the app to show it (at most 120 points).
        path = [list(p) for p in every[:: math.ceil(len(every) / 120)]]
        result = {"ok": True, "strokes": len(placed), "area": list(box), "bounds": [min(xs), min(ys), max(xs), max(ys)], "path": path}
        # The longest stroke goes first: it is the surest to see on the page.
        placed = sorted(placed, key=lambda s: -sum(math.dist(a, b) for a, b in zip(s, s[1:])))
        first = _densify(placed[0])
        ways = self._stroke_ways(first)
        if ways:
            self._uncover(first[0])
            with self._their_window():
                way, seen = self._own_way("stroke", first[0], box, ways, lambda a, b: _on_place(a, b, placed[0], box))
                if seen:
                    for points in placed[1:]:
                        self._stroke_ways(_densify(points))[way]()
                    self.io.sleep(0.05)
                    return {**result, "used_your_mouse": False, "by": way}
            _tried.clear()
            if way == "pen":
                return {"ok": False, "error": "Nothing appeared on the page. Choose a drawing tool first (a pencil or brush, not select or fill), then draw again."}
        remaining = list(placed)

        def rest() -> None:
            while remaining:
                self.stroke(remaining[0])
                remaining.pop(0)  # a stroke the person interrupted is drawn again whole, over itself

        if not self._with_mouse(rest) or remaining:
            return {"ok": False, "paused": True, "error": PAUSED, "strokes_left": len(remaining)}
        return {**result, "used_your_mouse": True, "by": "mouse"}

    def draw_picture(self, svg: shapes.Svg, box: Box, x: float = 500, y: float = 500, size: float = 85) -> dict:
        """Puts a painted SVG on the page in `box`: pasted in one go where the app takes pictures, else its outlines as strokes.
        x, y is its middle on the page (0-1000), size its share of the page in percent."""
        left, top, right, bottom = box
        width, height = right - left, bottom - top
        share = min(100.0, max(5.0, size)) / 100
        wide = min(width * share, height * share * svg.ratio)
        wide, high = max(8, round(wide)), max(8, round(wide / svg.ratio))
        # Its middle where it was asked for, moved in when it would hang over the page's edge.
        corner = (left + round(min(max(0, width * x / 1000 - wide / 2), max(0, width - wide))),
                  top + round(min(max(0, height * y / 1000 - high / 2), max(0, height - high))))
        target = (corner[0], corner[1], corner[0] + wide, corner[1] + high)
        result = {"ok": True, "area": list(box), "bounds": list(target), "at": [(target[0] + target[2]) // 2, (target[1] + target[3]) // 2]}
        note = ""
        paste = getattr(self.io, "paste_picture", None)
        if store.by_hand():
            note = "Drawn by hand, as the person chose: only the outlines. Colour them with the app's own colours and fill tool."
        elif paste is not None:
            try:
                how = paste(self, svg, box, target)
                if how:
                    return {**result, **how, "used_your_mouse": False}
                note = "This app took no pasted picture, so only the outlines were drawn."
            except ImportError:
                note = "The picture painter isn't installed (run spino-tools install.ps1), so only the outlines were drawn."
        else:
            note = "Pasting pictures isn't available on this system, so only the outlines were drawn."
        scale_x, scale_y = wide / svg.box[2], high / svg.box[3]
        placed = [[(min(right - 1, max(left, round(corner[0] + (px - svg.box[0]) * scale_x))),
                    min(bottom - 1, max(top, round(corner[1] + (py - svg.box[1]) * scale_y)))) for px, py in s] for s in svg.outlines]
        if not placed:
            return {"ok": False, "error": "This app takes no pasted picture, and words alone have no outline to draw; use its own text tool."}
        drawn = self._draw(placed, box)
        return {**drawn, "note": note} if drawn.get("ok") else drawn

    def bring(self, app: str, wait: float = 8.0) -> bool:
        deadline = time.monotonic() + wait
        while True:
            if self.io.focus(app):
                return True
            if time.monotonic() >= deadline:
                raise RuntimeError(f"'{app}' has no window open.")
            self.io.sleep(0.05)


_changed = pixels.changed

# The page last seen in a window, for when it is no longer all white: what was drawn on it would leave only a corner of it "the page".
_pages: dict[Any, tuple[Box, Box]] = {}


def _whole_page(io: Input, found: Box | None) -> Box | None:
    handle, window = getattr(io, "work_handle", None), io.foreground_box()
    if handle is None or window is None:
        return found
    key = handle()
    seen = _pages.get(key)
    if seen and seen[0] == window:
        page = seen[1]
        if found is None:
            return page
        if min(found[2], page[2]) > max(found[0], page[0]) and min(found[3], page[3]) > max(found[1], page[1]):
            # Both looks are at one page: what is drawn on it now, or lay over it then, hid a part from each.
            found = (min(found[0], page[0]), min(found[1], page[1]), max(found[2], page[2]), max(found[3], page[3]))
    if found:
        _pages[key] = (window, found)
    return found


def _around(at: Point, reach: int = 140) -> Box:
    return (at[0] - reach, at[1] - reach, at[0] + reach, at[1] + reach)


def _on_place(before: Any, after: Any, stroke: list[Point], box: Box, slack: int = 40) -> bool:
    """True when what changed on the page lies where the stroke was meant to go (an app that took Spino's own mouse messages but
    drew toward the real cursor instead is caught here)."""
    marks = pixels.difference(before, after)
    where = marks.getbbox() if marks is not None else None
    if where is None:
        return False
    xs, ys = [p[0] - box[0] for p in stroke], [p[1] - box[1] for p in stroke]
    return (where[0] >= min(xs) - slack and where[1] >= min(ys) - slack
            and where[2] <= max(xs) + slack and where[3] <= max(ys) + slack)


# ── UI Automation helpers ───────────────────────────────────────────────

_last_elements: list[dict] = []


class NotThere(ValueError):
    """The control asked for isn't in the window in front; carries what is there that comes closest."""

    def __init__(self, message: str, window: str, nearest: list[str]):
        super().__init__(message)
        self.window = window
        self.nearest = nearest


def find_fresh(hands: "Hands", name: str | None, control_id: int | None, wait: float = 2.5) -> dict:
    """The control to act on, from a fresh read of the window in front, waiting up to `wait` seconds for one that is still appearing.
    An id from an earlier list is matched by that control's name and type in the fresh read (ids change as windows change)."""
    if control_id is not None and name is None:
        earlier = next((e for e in _last_elements if e.get("id") == control_id), None)
        if earlier is None:
            raise ValueError(f"No control with id {control_id}; list the window's controls again.")
        name = earlier.get("name") or ""
        kind = earlier.get("type")
    else:
        kind = None
    deadline = time.monotonic() + max(0.0, wait)
    while True:
        fresh = remember_elements(hands.io.elements(300))
        pool = [e for e in fresh if kind is None or e.get("type") == kind] or fresh
        try:
            return find_element(name, None, pool)
        except ValueError:
            if time.monotonic() >= deadline:
                names = [e.get("name", "") for e in fresh if e.get("name")]
                nearest = difflib.get_close_matches(name or "", names, n=8, cutoff=0.3) or names[:8]
                window = ""
                try:
                    window = hands.io.foreground_title() or ""
                except Exception:  # noqa: BLE001
                    pass
                raise NotThere(f"No control called '{name}' in the window in front ({window or 'unknown'}).", window, nearest) from None
            hands.io.sleep(0.05)


def remember_elements(elements: list[dict]) -> list[dict]:
    _last_elements[:] = elements
    return elements


def find_element(name: str | None = None, element_id: int | None = None, elements: Iterable[dict] | None = None) -> dict:
    pool = list(elements if elements is not None else _last_elements)
    if element_id is not None:
        for element in pool:
            if element.get("id") == element_id:
                return element
        raise ValueError(f"No control with id {element_id}; list the window's controls again.")
    wanted = normalize(name or "")
    if not wanted:
        raise ValueError("Say which control, by its name or id.")
    exact = [e for e in pool if normalize(e.get("name", "")) == wanted]
    if exact:
        return exact[0]
    partial = [e for e in pool if wanted in normalize(e.get("name", ""))]
    if len(partial) == 1 or partial:
        return sorted(partial, key=lambda e: len(e.get("name", "")))[0]
    raise ValueError(f"No control called '{name}' in the window in front.")


# ── Windows ─────────────────────────────────────────────────────────────

_CLICKABLE = {"Button", "MenuItem", "TabItem", "ListItem", "Hyperlink", "CheckBox", "RadioButton", "Edit", "ComboBox", "TreeItem",
              "SplitButton", "MenuBar", "Document", "Slider", "DataItem", "Spinner"}


class WindowsInput:
    """Real mouse, keyboard, screen and UI Automation calls (Windows only)."""

    def __init__(self) -> None:
        import ctypes

        screens.true_pixels()  # physical pixels everywhere, so screen grabs, cursor and clicks agree on every screen
        self._user32 = ctypes.windll.user32  # type: ignore[attr-defined]
        self._pen_made: Any = None
        self._own_tick = 0
        self._person_tick = 0
        self._nodes: dict[int, Any] = {}
        self._field_nodes: dict[int, Any] = {}
        self._woken: set[int] = set()

    # ── the person's own mouse and keyboard ──

    def own_input(self) -> None:
        """Notes that the last input was Spino's, so it isn't taken for the person's."""
        import ctypes

        self._own_tick = int(ctypes.windll.kernel32.GetTickCount())  # type: ignore[attr-defined]

    def _send_mouse(self, flags: int, dx: int = 0, dy: int = 0, data: int = 0) -> None:
        import ctypes
        from .apps import _INPUT, _MOUSEINPUT  # type: ignore[attr-defined]

        event = _INPUT(type=0)
        event.u.mi = _MOUSEINPUT(dx=dx, dy=dy, mouseData=data & 0xFFFFFFFF, dwFlags=flags, time=0, dwExtraInfo=0)
        self._user32.SendInput(1, ctypes.byref(event), ctypes.sizeof(_INPUT))
        self.own_input()

    def move(self, x: int, y: int) -> None:
        self._user32.SetCursorPos(int(x), int(y))  # exact on every screen, whatever their scaling
        self._send_mouse(0x0001)  # an app under it hears that the pointer arrived

    def button(self, which: str, down: bool) -> None:
        flags = {"left": (0x0002, 0x0004), "right": (0x0008, 0x0010), "middle": (0x0020, 0x0040)}[which]
        self._send_mouse(flags[0] if down else flags[1])

    def wheel(self, clicks: int) -> None:
        self._send_mouse(0x0800, data=-120 * clicks)  # positive clicks scroll down

    def taken(self, pause: float = 0.05) -> None:
        """Waits until Spino's window has worked through what it was sent."""
        import ctypes

        work, answer = self.work_handle(), ctypes.c_size_t()
        for again in range(2):
            if work:
                self._user32.SendMessageTimeoutW(work, 0, 0, 0, 2, 1000, ctypes.byref(answer))  # WM_NULL, SMTO_ABORTIFHUNG
            if not again:
                time.sleep(pause)

    def type_as_keys(self, text: str) -> bool:
        """Types with the keyboard's own keys, for a program that hears no other kind of text (Blender). False for every other one, and
        for text its keyboard has no keys for."""
        import ctypes

        work = self.work_handle()
        if not work or len(text) > 200 or self.program_of(work) != "blender":
            return False
        english = 0x04090409
        self._user32.VkKeyScanExW.argtypes = [ctypes.c_wchar, ctypes.c_void_p]
        self._user32.VkKeyScanExW.restype = ctypes.c_short
        codes = [self._user32.VkKeyScanExW(char, english) for char in text]
        if any(code == -1 or (code >> 8) & 6 for code in codes):
            return False
        self._user32.PostMessageW(work, 0x0050, 0, english)  # WM_INPUTLANGCHANGEREQUEST: the letters come out in English
        for code in codes:
            shift = (code >> 8) & 1
            if shift:
                self.key(0x10, True)
            self.key(code & 0xFF, True)
            self.key(code & 0xFF, False)
            if shift:
                self.key(0x10, False)
            time.sleep(0.004)
        return True

    def key(self, vk: int, down: bool) -> None:
        import ctypes
        from .apps import _INPUT, _key  # type: ignore[attr-defined]

        event = _key(vk, 0, not down)
        self._user32.SendInput(1, ctypes.byref(event), ctypes.sizeof(_INPUT))
        self.own_input()

    def cursor(self) -> Point:
        import ctypes
        from ctypes import wintypes

        point = wintypes.POINT()
        self._user32.GetCursorPos(ctypes.byref(point))
        return point.x, point.y

    def held(self) -> bool:
        """Whether a mouse button or a key is down now."""
        state = self._user32.GetAsyncKeyState
        return any(state(vk) & 0x8000 for vk in (*range(0x01, 0x07), *range(0x08, 0x5E), *range(0x60, 0x88), *range(0xA0, 0xA6), *range(0xBA, 0xDF)))

    @property
    def pen(self) -> Any:
        """Spino's own pointer (pen.py), made the first time it is needed."""
        if self._pen_made is None:
            from .pen import Pen

            self._pen_made = Pen()
        return self._pen_made

    # ── Spino's own window ──
    # Spino acts in one window: the app it opened or brought up, else the one in front when it began. It keeps it while it works, even
    # while the person uses another window or another screen; "the window in front" in every tool means this one. After a quiet spell
    # (no Spino action for WORK_KEEP seconds) it takes whatever the person has in front again. T-Rex's own windows never count.

    WORK_KEEP = 20.0
    _SHELL = {"Shell_TrayWnd", "Shell_SecondaryTrayWnd", "Progman", "WorkerW", "Windows.UI.Core.CoreWindow"}

    def _pid(self, hwnd: int) -> int:
        import ctypes
        from ctypes import wintypes

        pid = wintypes.DWORD()
        self._user32.GetWindowThreadProcessId(hwnd, ctypes.byref(pid))
        return int(pid.value)

    def _own(self) -> set[int]:
        import os

        if not hasattr(self, "_own_pids"):
            self._own_pids = {os.getpid(), os.getppid()}
        return self._own_pids

    def alive(self, hwnd: int) -> bool:
        return bool(hwnd) and bool(self._user32.IsWindow(hwnd)) and bool(self._user32.IsWindowVisible(hwnd))

    def same_app(self, a: int, b: int) -> bool:
        return bool(a and b) and self._pid(a) == self._pid(b)

    def _root(self, hwnd: int) -> int:
        return int(self._user32.GetAncestor(hwnd, 2) or hwnd) if hwnd else 0  # GA_ROOT

    def _class(self, hwnd: int) -> str:
        import ctypes

        buffer = ctypes.create_unicode_buffer(128)
        self._user32.GetClassNameW(hwnd, buffer, 128)
        return buffer.value

    def _app_window(self, hwnd: int) -> bool:
        return (self.alive(hwnd) and self._user32.GetWindowTextLengthW(hwnd) > 0 and self._class(hwnd) not in self._SHELL
                and self._pid(hwnd) not in self._own() and not self._cloaked(hwnd)
                and not self._title_of(hwnd).startswith("Spino voice")  # T-Rex's own unseen voice window
                # Blender shows a console of its own for a moment as it starts: its real window comes after.
                and not (self._class(hwnd) == "ConsoleWindowClass" and self.program_of(hwnd) == "blender"))

    def _cloaked(self, hwnd: int) -> bool:
        """A window Windows keeps but doesn't show (a suspended Store app, one on another virtual desktop)."""
        import ctypes
        from ctypes import wintypes

        value = wintypes.DWORD()
        try:
            ctypes.windll.dwmapi.DwmGetWindowAttribute(wintypes.HWND(hwnd), 14, ctypes.byref(value), 4)  # type: ignore[attr-defined]
        except (AttributeError, OSError):
            return False
        return bool(value.value)

    def _each_window(self) -> Iterator[int]:
        """Every top window, front first."""
        import ctypes
        from ctypes import wintypes

        found: list[int] = []

        @ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HWND, wintypes.LPARAM)
        def each(hwnd, _):  # type: ignore[no-untyped-def]
            found.append(int(hwnd))
            return True

        self._user32.EnumWindows(each, 0)
        return iter(found)

    def app_windows(self) -> list[int]:
        """The open app windows (not dialogs of another window, not T-Rex's own), front first."""
        return [h for h in self._each_window() if self._app_window(h) and not self._user32.GetWindow(h, 4)]

    def browser_windows(self) -> dict[int, str]:
        """The open browser windows and their titles (a title changes when another tab or page is shown)."""
        from .apps import BROWSERS

        programs = {exe.removesuffix(".exe") for exe in BROWSERS.values()}
        return {h: self._title_of(h) for h in self.app_windows() if self.program_of(h) in programs}

    def _top_app_window(self) -> int:
        """The front-most app window that isn't T-Rex's own (when the person spoke to Spino from T-Rex, that is what they mean)."""
        return next((h for h in self._each_window()
                     if self._app_window(h) and not self._user32.GetWindow(h, 4) and not self._user32.IsIconic(h)), 0)

    def work_handle(self) -> int:
        """The window Spino is working in now (0 when there is no app window at all)."""
        now = time.monotonic()
        work = getattr(self, "_work", 0)
        if work and self.alive(work) and now - getattr(self, "_work_at", 0.0) < self.WORK_KEEP:
            self._work_at = now
            return work
        front = self._root(int(self._user32.GetForegroundWindow() or 0))
        self._work = front if self._app_window(front) else self._top_app_window()
        self._work_at = now
        return self._work

    def set_work(self, hwnd: int) -> None:
        self._work = self._root(int(hwnd or 0))
        self._work_at = time.monotonic()

    def adopt_front(self) -> None:
        """The window now in front (an app Spino just opened) becomes Spino's window."""
        front = self._root(int(self._user32.GetForegroundWindow() or 0))
        if self._app_window(front):
            self.set_work(front)

    def _box_of(self, hwnd: int) -> Box | None:
        """Where a window is, as it looks: without the see-through edges Windows adds around it for resizing."""
        import ctypes
        from ctypes import wintypes

        rect = wintypes.RECT()
        if not hwnd:
            return None
        try:
            seen = ctypes.windll.dwmapi.DwmGetWindowAttribute(wintypes.HWND(hwnd), 9, ctypes.byref(rect), ctypes.sizeof(rect)) == 0  # type: ignore[attr-defined]
        except (AttributeError, OSError):
            seen = False
        if (not seen or rect.right <= rect.left) and not self._user32.GetWindowRect(hwnd, ctypes.byref(rect)):
            return None
        return rect.left, rect.top, rect.right, rect.bottom

    def _title_of(self, hwnd: int) -> str:
        import ctypes

        buffer = ctypes.create_unicode_buffer(512)
        self._user32.GetWindowTextW(hwnd, buffer, 512)
        return buffer.value

    def foreground_box(self) -> Box | None:
        """Where Spino's window is, on whichever screen."""
        return self._box_of(self.work_handle() or int(self._user32.GetForegroundWindow() or 0))

    def foreground_handle(self) -> int:
        """The window that really has the keyboard now (the person's, when they are working in another one)."""
        return int(self._user32.GetForegroundWindow() or 0)

    def real_title(self) -> str:
        return self._title_of(self.foreground_handle())

    def idle_seconds(self) -> float:
        """How long since the person last touched the mouse or keyboard (Spino's own input doesn't count)."""
        import ctypes
        from ctypes import wintypes

        class _LAST(ctypes.Structure):
            _fields_ = [("cbSize", wintypes.UINT), ("dwTime", wintypes.DWORD)]

        info = _LAST()
        info.cbSize = ctypes.sizeof(_LAST)
        if not self._user32.GetLastInputInfo(ctypes.byref(info)):
            return 1.0
        if not self._own_tick or abs(int(info.dwTime) - self._own_tick) > 60:
            self._person_tick = int(info.dwTime)
        if not self._person_tick:
            return 60.0
        return max(0.0, ((ctypes.windll.kernel32.GetTickCount() - self._person_tick) & 0xFFFFFFFF) / 1000.0)  # type: ignore[attr-defined]

    def activate(self, hwnd: int, as_work: bool = True) -> bool:
        """Brings a window (or the dialog it has open) to the front with the keyboard. The person's own window is given back the
        same way afterwards, without becoming Spino's."""
        import ctypes

        if not self.alive(hwnd):
            return False
        target = int(self._user32.GetLastActivePopup(hwnd) or hwnd) if as_work else hwnd
        if self._user32.IsIconic(target):
            self._user32.ShowWindow(target, 9)  # SW_RESTORE

        def there(wait: float) -> bool:
            # The switch happens in the other program's own time: looking at once took a done switch for a refused one.
            deadline = time.monotonic() + wait
            while not self.same_app(int(self._user32.GetForegroundWindow() or 0), target):
                if time.monotonic() >= deadline:
                    return False
                time.sleep(0.005)
            return True

        def plain() -> None:
            self._send_mouse(0)  # an empty input of Spino's own: Windows lets the program that had the last input change windows
            self._user32.SetForegroundWindow(target)

        def joined() -> None:
            front = self._user32.GetForegroundWindow()
            mine = ctypes.windll.kernel32.GetCurrentThreadId()  # type: ignore[attr-defined]
            theirs = self._user32.GetWindowThreadProcessId(front, None) if front else 0
            attached = bool(theirs and theirs != mine and self._user32.AttachThreadInput(mine, theirs, True))
            try:
                self._user32.BringWindowToTop(target)
                self._user32.SetForegroundWindow(target)
            finally:
                if attached:
                    self._user32.AttachThreadInput(mine, theirs, False)

        def again() -> None:
            self._user32.ShowWindow(target, 6)
            self._user32.ShowWindow(target, 9)  # minimized and restored: Windows puts it in front itself

        if self._user32.GetForegroundWindow() == target:
            return True
        for way, wait in ((plain, 0.15), (joined, 0.25), (lambda: self._user32.SwitchToThisWindow(target, True), 0.25), (again, 0.5)):
            way()
            if there(wait):
                return True
        return False

    def _touch_keyboard(self, hwnd: int) -> bool:
        return self._class(hwnd) in ("ApplicationFrameWindow", "Windows.UI.Core.CoreWindow", "IPTip_Main_Window") and \
            self.program_of(hwnd).startswith(("textinputhost", "tabtip"))

    def on_top_at(self, x: int, y: int) -> bool:
        """Whether Spino's window is what shows at that point."""
        from ctypes import wintypes

        work = self.work_handle()
        over = self._root(int(self._user32.WindowFromPoint(wintypes.POINT(x, y)) or 0))
        if over and over != work and self._touch_keyboard(over):
            # Windows brings its touch keyboard up after a pen pressed a text field, over whatever is there: it is put away.
            self._user32.PostMessageW(over, 0x0112, 0xF060, 0)  # WM_SYSCOMMAND, SC_CLOSE
            deadline = time.monotonic() + 0.5
            while over and over != work and self._touch_keyboard(over) and time.monotonic() < deadline:
                time.sleep(0.01)
                over = self._root(int(self._user32.WindowFromPoint(wintypes.POINT(x, y)) or 0))
        return bool(work and over and (over == work or self.same_app(over, work)))

    def uncover(self, x: int, y: int) -> None:
        """Raises Spino's window above one the person put over it, without taking the keyboard from them."""
        import ctypes

        work = self.work_handle()
        if not work:
            return
        if self._user32.IsIconic(work):
            self._user32.ShowWindow(work, 4)  # SW_SHOWNOACTIVATE
        if self.on_top_at(x, y):
            return
        # Windows may keep a window that isn't in use below the one in front: lifted over all and let down again, it stays above it.
        for order in (0, -1, -2):  # HWND_TOP, HWND_TOPMOST, HWND_NOTOPMOST
            if order == -2 or not self.on_top_at(x, y):
                self._user32.SetWindowPos(work, ctypes.c_void_p(order), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010)  # NOSIZE | NOMOVE | NOACTIVATE
            else:
                break
        time.sleep(0.05)  # on the screen from the next frame on: a look before that still shows what lay over it

    # ── Spino's own mouse: messages straight to its window, the person's cursor untouched ──

    def _child_at(self, root: int, x: int, y: int) -> int:
        import ctypes
        from ctypes import wintypes

        find = self._user32.ChildWindowFromPointEx
        find.argtypes = [wintypes.HWND, wintypes.POINT, wintypes.UINT]
        find.restype = wintypes.HWND
        hwnd = root
        for _ in range(12):
            point = wintypes.POINT(x, y)
            self._user32.ScreenToClient(hwnd, ctypes.byref(point))
            child = find(hwnd, point, 0x0001 | 0x0002 | 0x0004)  # skip invisible, disabled, transparent
            if not child or int(child) == hwnd:
                break
            hwnd = int(child)
        return hwnd

    def surface(self, at: Point) -> str:
        """What kind of window is at a point of Spino's window: its program and window class."""
        work = self._inside_work(*at)
        return f"{self._process_name(work)}/{self._class(self._child_at(work, *at))}" if work else ""

    def _client(self, hwnd: int, x: int, y: int) -> int:
        """Screen pixels as the window's own mouse-message position (scaled for an app that doesn't know about screen scaling)."""
        import ctypes
        from ctypes import wintypes

        point = wintypes.POINT(x, y)
        self._user32.ScreenToClient(hwnd, ctypes.byref(point))
        cx, cy = point.x, point.y
        try:
            awareness = self._user32.GetAwarenessFromDpiAwarenessContext(self._user32.GetWindowDpiAwarenessContext(hwnd))
            if awareness == 0:
                dpi_x, dpi_y = wintypes.UINT(96), wintypes.UINT(96)
                monitor = self._user32.MonitorFromWindow(hwnd, 2)
                ctypes.windll.shcore.GetDpiForMonitor(monitor, 0, ctypes.byref(dpi_x), ctypes.byref(dpi_y))  # type: ignore[attr-defined]
                cx, cy = round(cx * 96 / max(96, dpi_x.value)), round(cy * 96 / max(96, dpi_y.value))
        except (AttributeError, OSError):
            pass
        return ((cy & 0xFFFF) << 16) | (cx & 0xFFFF)

    def _inside_work(self, x: int, y: int) -> int:
        work = self.work_handle()
        box = self._box_of(work)
        if not box or not (box[0] <= x < box[2] and box[1] <= y < box[3]):
            return 0
        return work

    def post_click(self, x: int, y: int, button: str = "left", double: bool = False) -> bool:
        work = self._inside_work(x, y)
        if not work:
            return False
        down, up, dbl, flag = {"left": (0x0201, 0x0202, 0x0203, 0x1), "right": (0x0204, 0x0205, 0x0206, 0x2),
                               "middle": (0x0207, 0x0208, 0x0209, 0x10)}[button]
        target = self._child_at(work, x, y)
        where = self._client(target, x, y)
        post = self._user32.PostMessageW
        post(target, 0x0200, 0, where)  # WM_MOUSEMOVE: the app sees the pointer arrive first
        post(target, down, flag, where)
        post(target, up, 0, where)
        if double:
            post(target, dbl, flag, where)
            post(target, up, 0, where)
        return True

    def post_stroke(self, points: list[Point]) -> bool:
        if not points:
            return False
        work = self._inside_work(*points[0])
        if not work:
            return False
        target = self._child_at(work, *points[0])
        post = self._user32.PostMessageW
        post(target, 0x0200, 0, self._client(target, *points[0]))
        post(target, 0x0201, 0x1, self._client(target, *points[0]))
        for i, point in enumerate(points[1:], 1):
            post(target, 0x0200, 0x1, self._client(target, *point))  # WM_MOUSEMOVE with the left button held
            if i % 250 == 0:
                time.sleep(0.005)  # let the app draw as it goes: its queue holds a few thousand messages
        post(target, 0x0202, 0, self._client(target, *points[-1]))
        return True

    def post_wheel(self, x: int, y: int, clicks: int) -> bool:
        work = self._inside_work(x, y)
        if not work:
            return False
        target = self._child_at(work, x, y)
        delta = (-120 * clicks) & 0xFFFF
        self._user32.PostMessageW(target, 0x020A, delta << 16, ((y & 0xFFFF) << 16) | (x & 0xFFFF))  # WM_MOUSEWHEEL, screen position
        return True

    def screens(self) -> list[dict]:
        """Every monitor, in screen pixels (a second screen can sit left of or above the first, at negative positions)."""
        import ctypes
        from ctypes import wintypes

        found: list[dict] = []

        class _INFO(ctypes.Structure):
            _fields_ = [("cbSize", wintypes.DWORD), ("rcMonitor", wintypes.RECT), ("rcWork", wintypes.RECT), ("dwFlags", wintypes.DWORD)]

        callback_type = ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HMONITOR, wintypes.HDC, ctypes.POINTER(wintypes.RECT), wintypes.LPARAM)

        def each(monitor, _dc, _rect, _data):  # type: ignore[no-untyped-def]
            info = _INFO()
            info.cbSize = ctypes.sizeof(_INFO)
            if self._user32.GetMonitorInfoW(wintypes.HMONITOR(monitor), ctypes.byref(info)):
                r, w = info.rcMonitor, info.rcWork
                found.append({"box": [r.left, r.top, r.right, r.bottom], "work": [w.left, w.top, w.right, w.bottom],
                              "primary": bool(info.dwFlags & 1)})
            return True

        self._user32.EnumDisplayMonitors(None, None, callback_type(each), 0)
        return found

    def to_screen(self, number: int) -> bool:
        """Moves Spino's window to a screen by its number (as `screens.describe` numbers them), maximized again if it was."""
        import ctypes
        from ctypes import wintypes

        listed = screens.describe(self.screens())
        goal = next((s for s in listed if s["screen"] == number), None)
        if goal is None:
            raise ValueError(f"There's no screen {number}; the screens are " + ", ".join(f"{s['screen']} ({s['where']})" for s in listed) + ".")
        hwnd = self.work_handle() or self.foreground_handle()
        if not hwnd:
            return False
        maximized = bool(self._user32.IsZoomed(hwnd))
        if screens.of(self._box_of(hwnd), listed) == number and not self._user32.IsIconic(hwnd):
            return True
        if maximized or self._user32.IsIconic(hwnd):
            self._user32.ShowWindow(hwnd, 9)
        rect = wintypes.RECT()
        self._user32.GetWindowRect(hwnd, ctypes.byref(rect))
        old = next((s for s in listed if s["screen"] == screens.of((rect.left, rect.top, rect.right, rect.bottom), listed)), listed[0])
        a, b = old.get("work", old["box"]), goal.get("work", goal["box"])
        # The same place on the new screen: as far from its edges, in proportion, as it was on the old one.
        across = min(1.0, max(0.0, (rect.left - a[0]) / max(1, a[2] - a[0] - (rect.right - rect.left))))
        down = min(1.0, max(0.0, (rect.top - a[1]) / max(1, a[3] - a[1] - (rect.bottom - rect.top))))
        for _ in range(2):  # an app may resize itself for the new screen's scaling as it arrives: placed once more, it fits
            self._user32.GetWindowRect(hwnd, ctypes.byref(rect))
            width, height = min(rect.right - rect.left, b[2] - b[0]), min(rect.bottom - rect.top, b[3] - b[1])
            self._user32.SetWindowPos(hwnd, 0, round(b[0] + (b[2] - b[0] - width) * across), round(b[1] + (b[3] - b[1] - height) * down),
                                      width, height, 0x0004 | 0x0010)  # NOZORDER | NOACTIVATE
            time.sleep(0.03)
        if maximized:
            self._user32.ShowWindow(hwnd, 3)
        return screens.of(self._box_of(hwnd), listed) == number

    def foreground_title(self) -> str:
        """The title of Spino's window."""
        return self._title_of(self.work_handle() or self.foreground_handle())

    def grab(self, box: Box) -> Any:
        try:
            return pixels.grab(box)
        except (ImportError, OSError):
            return None

    def sleep(self, seconds: float) -> None:
        time.sleep(max(0.0, seconds))

    def paste_picture(self, hands: "Hands", svg: "shapes.Svg", box: Box, target: Box) -> dict | None:
        """Paints the SVG and pastes it onto the page, where `target` says. None when the app took no picture. The person's clipboard
        comes back whole, the picture is let go of (deselected), and the tool that was chosen is chosen again."""
        from . import clipboard, picture, uia

        work = self.work_handle()
        is_paint = self._process_name(work) == "mspaint"
        nodes = list(uia.read(work)) if is_paint else []
        # Page pixels per screen pixel: Paint's own zoom, and the size Windows shows a window at on a screen with another scaling.
        zoom = next((int(m.group(1)) for n in nodes if n.kind == "Text" and (m := re.fullmatch(r"\W*(\d{2,4})\s*%\W*", n.name))), 100)
        scale = self._stretch(work) * 100 / zoom
        size = max(1, round((target[2] - target[0]) * scale)), max(1, round((target[3] - target[1]) * scale))
        image = picture.paint(svg, *size)
        sheet = image
        before = self.grab(box)
        blank = is_paint and before is not None and before.convert("L").getextrema()[0] >= 250
        if blank:  # an empty page: the picture comes with its margin, so it lands in its place at once
            corner = round((target[0] - box[0]) * scale), round((target[1] - box[1]) * scale)
            sheet = picture.on_white(image, (corner[0] + size[0], corner[1] + size[1]), corner)
        elif is_paint and before is not None:  # Paint pastes a full rectangle: what is already drawn there goes under the picture
            place = tuple(target[i] - box[i % 2] for i in range(4))
            sheet = image = picture.on_page(image, before.crop(place))
        paper = picture.on_white(sheet) if sheet is image else sheet
        with clipboard.lent(clipboard.picture_formats(paper, sheet)), hands.own_keyboard():
            title = self.foreground_title()
            hands.keys("ctrl+v")
            if not hands._landed(before, box, lambda a, b: pixels.changed(a, b, 60), 2.0, title):
                return None
            if is_paint:
                if not blank:  # pasted at the page's corner: carried to its place
                    half = (target[2] - target[0]) // 2, (target[3] - target[1]) // 2
                    self.post_stroke(_densify([(box[0] + half[0], box[1] + half[1]), (target[0] + half[0], target[1] + half[1])], 40.0))
                    time.sleep(0.03)
                hands.keys("esc")
        want = picture.on_white(image)
        alike, deadline = 0.0, time.monotonic() + (0.6 if is_paint else 0.0)
        while True:
            shown = self.grab(target)
            alike = max(alike, picture.likeness(want, shown)) if shown is not None else alike
            if alike >= 0.93 or time.monotonic() >= deadline:
                break
            time.sleep(STEP)
        if is_paint:
            self._choose_again(nodes)
            return {"by": "paste", "match": round(alike, 2),
                    **({} if alike >= 0.85 else {"note": "It is on the page but doesn't look as painted; look at the page (it may be scrolled or zoomed)."})}
        marks = pixels.difference(before, self.grab(box))
        where = marks.getbbox() if marks is not None else None
        return {"by": "paste", **({"bounds": [box[0] + where[0], box[1] + where[1], box[0] + where[2], box[1] + where[3]]} if where else {})}

    def _choose_again(self, before: list[Any]) -> None:
        """Chooses the tool that was chosen before again (pasting leaves Paint with its selection tool, and says so only a moment
        later, so it isn't asked)."""
        for node in before:
            if node.chosen and node.kind in ("Button", "SplitButton", "ListItem"):
                node.press()

    def _stretch(self, hwnd: int) -> float:
        """How many of its own pixels a window draws per screen pixel: 1, unless Windows scales its picture because the app doesn't
        follow each screen's scaling."""
        import ctypes
        from ctypes import wintypes

        try:
            awareness = self._user32.GetAwarenessFromDpiAwarenessContext(ctypes.c_void_p(self._user32.GetWindowDpiAwarenessContext(hwnd)))
            if awareness == 2:
                return 1.0
            across, down = wintypes.UINT(96), wintypes.UINT(96)
            ctypes.windll.shcore.GetDpiForMonitor(wintypes.HMONITOR(self._user32.MonitorFromWindow(hwnd, 2)), 0, ctypes.byref(across), ctypes.byref(down))  # type: ignore[attr-defined]
            return (self._user32.GetDpiForSystem() if awareness == 1 else 96) / max(1, across.value)
        except (AttributeError, OSError):
            return 1.0

    def _process_name(self, hwnd: int) -> str:
        import ctypes
        from ctypes import wintypes

        kernel32 = ctypes.windll.kernel32  # type: ignore[attr-defined]
        pid = wintypes.DWORD()
        self._user32.GetWindowThreadProcessId(hwnd, ctypes.byref(pid))
        handle = kernel32.OpenProcess(0x1000, False, pid.value)
        if not handle:
            return ""
        try:
            size = wintypes.DWORD(1024)
            buffer = ctypes.create_unicode_buffer(size.value)
            if not kernel32.QueryFullProcessImageNameW(handle, 0, buffer, ctypes.byref(size)):
                return ""
            return buffer.value.rsplit("\\", 1)[-1].lower().removesuffix(".exe")
        finally:
            kernel32.CloseHandle(handle)

    def program_of(self, hwnd: int) -> str:
        """The program of a window; for a Store app, the app inside the frame Windows draws around it."""
        name = self._process_name(hwnd)
        if name != "applicationframehost":
            return name
        inside = int(self._user32.FindWindowExW(hwnd, None, "Windows.UI.Core.CoreWindow", None) or 0)
        return (self._process_name(inside) if inside else "") or name

    def windows(self, limit: int = 30) -> list[dict]:
        """The visible app windows, front first: each one's title, program name and place."""
        found: list[dict] = []
        for hwnd in self._each_window():
            if len(found) >= limit:
                break
            if not self._user32.IsWindowVisible(hwnd) or self._user32.GetWindowTextLengthW(hwnd) == 0 or self._user32.GetWindow(hwnd, 4):
                continue  # GW_OWNER: a dialog or tool window of another window
            title = self._title_of(hwnd).strip()
            if not title or self._class(hwnd) in self._SHELL or self._cloaked(hwnd):
                continue
            minimized = bool(self._user32.IsIconic(hwnd))
            found.append({"title": title, "app": self.program_of(hwnd), "minimized": minimized, "box": None if minimized else self._box_of(hwnd)})
        return found

    def find_window(self, app: str) -> int:
        """The newest window of an app, by its program (like 'mspaint'), or by the app's name as its title says it."""
        from .apps import KNOWN_APPS, PROCESSES, URI_APPS, URI_PROCESSES, app_key

        key = app_key(app)
        image = (KNOWN_APPS.get(key) or URI_PROCESSES.get(URI_APPS.get(key, ""), "") or app).lower().removesuffix(".exe")
        wanted = {image, *PROCESSES.get(image, ())}
        names = {normalize(app), key}
        by_title = 0
        for hwnd in self._each_window():
            if not self._app_window(hwnd):
                continue
            if self.program_of(hwnd) in wanted:
                return hwnd
            title = normalize(self._title_of(hwnd))
            if not by_title and (title in names or re.split(r" [-–—|] ", title)[-1] in names):
                by_title = hwnd
        return by_title

    def close_window(self, app: str) -> str:
        """Asks an app's window to close (as its X does) and says its title, or "" when it has none. For the apps that run inside
        Windows' own frame (Calculator, Settings, Photos), whose program isn't named after them."""
        hwnd = self.find_window(app)
        if not hwnd:
            return ""
        title = self._title_of(hwnd)
        self._user32.PostMessageW(hwnd, 0x0010, 0, 0)  # WM_CLOSE
        for _ in range(40):
            if not self.alive(hwnd) or self._cloaked(hwnd):
                return title
            time.sleep(0.025)
        return title

    def focus(self, app: str) -> bool:
        """Brings the newest visible window of `app` (process name, like 'mspaint' or 'chrome') to the front."""
        hwnd = self.find_window(app)
        if not hwnd:
            return False
        self.set_work(hwnd)  # it is Spino's window from now on, on whichever screen it is
        return self.activate(hwnd, False)

    # ── controls, through the app itself (uia.py) ──

    def _tops(self) -> list[int]:
        """Spino's window and that app's open popups beside it (a dropdown, a menu, a dialog): what a person sees of the app now.
        A list that opens from a button lives in a window of its own; those sit above the window, so they come first."""
        work = self.work_handle() or self.foreground_handle()
        if not work:
            return []
        pid, above = self._pid(work), []
        for hwnd in self._each_window():
            if len(above) >= 5:
                break
            if hwnd == work or not self._user32.IsWindowVisible(hwnd) or self._pid(hwnd) in self._own():
                continue
            popup = self._class(hwnd) in ("#32768", "Xaml_WindowedPopupClass", "Popup", "ComboLBox", "Net UI Tool Window")
            ours = self._pid(hwnd) == pid
            # Another main window of the same program (a second browser window) isn't part of this one.
            if (popup and (ours or self._class(hwnd) != "Net UI Tool Window")) or (ours and self._user32.GetWindow(hwnd, 4)
                                                                                  and self._root_owner(hwnd) == self._root_owner(work)):
                box = self._box_of(hwnd)
                if box and box[2] - box[0] > 8 and box[3] - box[1] > 8 and not self._cloaked(hwnd):
                    above.append(hwnd)
        return [*above, work]

    def _root_owner(self, hwnd: int) -> int:
        return int(self._user32.GetAncestor(hwnd, 3) or hwnd)  # GA_ROOTOWNER

    def _parts(self, top: int) -> list[int]:
        """The windows to read for a top window: itself, except where Windows' own frame holds a web page (WhatsApp and other Store
        apps). Asking that frame for everything in it hangs for five seconds and brings nothing; the page itself, a window inside,
        answers in some milliseconds."""
        if self._class(top) != "WinUIDesktopWin32WindowClass":
            return [top]
        import ctypes
        from ctypes import wintypes

        pages: list[int] = []
        frame: list[int] = []

        def each(hwnd: int, _: int) -> bool:
            if self._user32.IsWindowVisible(hwnd):
                kind = self._class(hwnd)
                if kind.startswith("Chrome_WidgetWin"):
                    pages.append(hwnd)
                elif kind == "ReunionWindowingCaptionControls":
                    frame.append(hwnd)
            return True

        self._user32.EnumChildWindows(wintypes.HWND(top), ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HWND, wintypes.LPARAM)(each), 0)
        return [*pages, *frame] if pages else [top]

    def _read(self, full: bool = False, visible_only: bool = True) -> list[Any]:
        """Every control of what the app shows now."""
        from . import uia

        found: list[Any] = []
        for hwnd in (part for top in self._tops() for part in self._parts(top)):
            try:
                nodes = list(uia.read(hwnd, full, visible_only))
                if hwnd not in self._woken and self._class(hwnd).startswith(("Chrome_WidgetWin", "MozillaWindow")):
                    # A browser (or an app made like one) names its page's parts only once somebody asks: the first look waits for them.
                    self._woken.add(hwnd)
                    deadline = time.monotonic() + 1.2
                    while not any(n.in_page for n in nodes) and time.monotonic() < deadline:
                        time.sleep(0.04)
                        nodes = list(uia.read(hwnd, full, visible_only))
                found += nodes
            except OSError:  # a window that closed or doesn't answer: what the others show still counts
                continue
        return found

    def nodes(self, full: bool = False) -> list[Any]:
        """Every control Spino's window shows now, as uia.py gives them."""
        return self._read(full)

    def elements(self, limit: int) -> list[dict]:
        # A browser's own buttons (tabs, back, extensions) come before the page in the tree; the page's controls are what a job
        # needs, so they are listed first: everything inside a document (a web page, an editor's page) ahead of the rest.
        page: list[Any] = []
        other: list[Any] = []
        for node in self._read():
            if node.kind not in _CLICKABLE or node.offscreen:
                continue
            if not node.name:
                if node.kind != "Edit":
                    continue
                node.name = "text field"  # a field the app gave no name is still one to write in
            if node.box[2] - node.box[0] <= 2 or node.box[3] - node.box[1] <= 2:
                continue
            (page if node.in_page else other).append(node)
        found = (page + other)[:limit]
        self._nodes = dict(enumerate(found, 1))
        listed = []
        for number, node in self._nodes.items():
            entry = {"name": node.name[:80], "type": node.kind, "center": list(node.center)}
            if node.chosen:
                entry["selected"] = True
            entry["id"] = number
            listed.append(entry)
        return listed

    def press_element(self, element: dict) -> bool:
        """Presses a control from the last look through the app itself, without any pointer. False when it can't."""
        node = self._node(element)
        if node is None:
            return False
        if node.in_page and node.kind in ("DataItem", "ListItem", "TreeItem", "Document") and not node.presses():
            return False  # a page's row says it was chosen while nothing happens: only a real press opens it
        return node.press()

    def _node(self, element: dict) -> Any:
        """The control itself; found again when the app rebuilt its window since (a page does that at any moment)."""
        node = self._nodes.get(element.get("id", 0))
        if node is None or node.name[:80] != element.get("name"):
            return None
        if node.same():
            return node
        return next((n for n in self._read() if n.kind == node.kind and n.name == node.name), None)

    def set_element(self, element: dict, value: str) -> bool:
        """Sets a control from the last look directly (a slider or a number box to a number, a field to text, a list box to one of its
        items). False when it can't be set."""
        node = self._node(element)
        if node is None:
            return False
        if node.kind in ("CheckBox", "Button") and str(value).strip().lower() in ("on", "off", "yes", "no", "true", "false"):
            return node.tick(str(value).strip().lower() in ("on", "yes", "true"))
        try:
            number = float(str(value).strip().rstrip("%").split()[0].rstrip("px"))
        except (ValueError, IndexError):
            number = None
        if number is not None and node.set_number(number):
            return True
        if node.kind == "ComboBox" and self._choose(node, value):
            return True
        return node.set_text(str(value))

    def _choose(self, box: Any, value: str) -> bool:
        """Picks a drop-down's item by its text (an exact match first, then one that starts with it)."""
        wanted = normalize(str(value))
        opened = box.open()
        deadline = time.monotonic() + 0.8
        while True:
            items = [n for n in self._read(visible_only=False) if n.kind == "ListItem"]
            pick = next((n for n in items if normalize(n.name) == wanted), None) or \
                next((n for n in items if wanted and normalize(n.name).startswith(wanted)), None)
            if pick is not None or time.monotonic() >= deadline:
                break
            time.sleep(0.03)
        done = pick is not None and pick.select()
        if opened:
            box.open(False)
        if done and box.value_now():  # a page may take the choice a moment later, or let it go as the list closes: seen, or chosen again
            chosen = normalize(pick.name)
            deadline = time.monotonic() + 0.4
            while normalize(box.value_now()) != chosen:
                if time.monotonic() >= deadline:
                    return False
                time.sleep(0.03)
                pick.select()
        return done

    _FIELD_KINDS = {"Edit": "text", "ComboBox": "choice", "CheckBox": "checkbox", "RadioButton": "radio"}

    def fields(self, limit: int = 80) -> list[dict]:
        """The form fields of Spino's window: label, kind, what they hold now, whether they must be filled."""
        found: list[dict] = []
        self._field_nodes = {}
        for node in self._read(full=True, visible_only=False):
            if node.kind not in self._FIELD_KINDS:
                continue
            if len(found) >= limit:
                break
            kind = self._FIELD_KINDS[node.kind]
            entry: dict = {"id": len(found) + 1, "name": node.label[:80], "kind": kind}
            if node.password:
                entry["password"] = True
            elif kind in ("text", "choice"):
                entry["value"] = node.value[:200]
            if kind in ("checkbox", "radio"):
                entry["checked"] = node.chosen
            if kind == "radio":
                entry["group"] = (node.parent.name if node.parent is not None else "")[:80]
            if node.required:
                entry["required"] = True
            if node.offscreen:
                entry["below"] = True  # further down the page: still filled without scrolling
            self._field_nodes[entry["id"]] = node
            found.append(entry)
        return found

    def fill_fields(self, pairs: list[tuple[dict, str]]) -> dict[int, str]:
        """Sets each (field, value) found by fields(): text straight in, a list to its item, a box ticked or not, a radio chosen.
        Returns, per field id, "ok" or why not."""
        from . import forms

        done: dict[int, str] = {}
        for field, value in pairs:
            index, kind = field["id"], field["kind"]
            node = self._field_nodes.get(index)
            if node is None or (node.name and not node.same()):
                done[index] = "the form changed while filling; look at it again"
                continue
            try:
                if kind == "checkbox":
                    ok = node.tick(forms.wants_checked(value))
                elif kind == "radio":
                    ok = node.select()
                else:
                    ok = (kind == "choice" and self._choose(node, value)) or node.set_text(value)
                done[index] = "ok" if ok else "couldn't set it; click it and type"
            except Exception as exc:  # noqa: BLE001 - one stubborn field never stops the rest
                done[index] = f"couldn't set it ({type(exc).__name__}); click it and type"
        return done

    _NOT_WORDS = {"Window", "Pane", "ScrollBar", "TitleBar", "Image", "Thumb", "Separator"}

    def text(self, limit: int) -> str:
        """The readable text of the window in front (page and document text, list rows, labels, field values) through UI Automation."""
        lines: list[str] = []
        seen: set[str] = set()
        size = 0
        for node in self._read(full=True):
            if size >= limit:
                break
            words = node.name
            if node.kind in ("Edit", "Document") and not node.password:
                # What an editor or a document holds; a web page's own text comes from its parts.
                held = node.value if node.kind == "Edit" else ""
                if not held.strip() and node.children < 2:
                    held = node.text(limit - size)
                words = held.strip() or (words if node.kind == "Edit" else "")
            if not words or node.kind in self._NOT_WORDS or words in seen:
                continue
            seen.add(words)
            lines.append(words)
            size += len(words) + 1
        return "\n".join(lines)[:limit]

    def show(self, state: str) -> bool:
        """Maximizes, minimizes or restores the window in front. False when there is none."""
        hwnd = self.work_handle() or self.foreground_handle()
        if not hwnd:
            return False
        self._user32.ShowWindow(hwnd, {"maximize": 3, "minimize": 6, "restore": 9}[state])
        return True


_io: Input | None = None


def hands() -> Hands:
    global _io
    if _io is None:
        if sys.platform == "win32":
            _io = WindowsInput()
        else:
            from . import unix
            _io = unix.input_for_this_system()
    return Hands(_io)


def use(io: Input | None) -> None:
    """For tests: put a fake in place of the real mouse and keyboard, with nothing learned yet."""
    global _io, _ways
    _io, _ways = io, None
    for kept in (_misses, _tried, _pages):
        kept.clear()
