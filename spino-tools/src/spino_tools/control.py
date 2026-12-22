"""Spino's hands: the real mouse and keyboard, drawing, and the buttons of the window in front.

Everything moves the real cursor at a speed a person can follow, so the person sees what Spino does.

- Mouse: move, click, double-click, right-click, drag along a path, scroll.
- Keys: shortcuts like "ctrl+s" (a few that open a command prompt or the power menu are refused).
- Drawing: strokes the model works out itself (nothing ready-made), inside the drawing area of the window in front.
  The drawing area is found as the largest plain white region of the window, so a drawing lands on the page and not
  on a toolbar.
- Window controls: the buttons, menus, tabs and fields of the window in front, by name, through the system's
  accessibility layer; a control is pressed at its centre.
- Bringing an app's window to the front and waiting for it after it was opened.

The Windows calls live in WindowsInput; tests use a fake with the same methods.
"""

from __future__ import annotations

import difflib

import math
import sys
import time
from contextlib import contextmanager
from dataclasses import dataclass
from typing import Any, Callable, Iterable, Iterator, Protocol

from .textnorm import normalize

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
    """The person moved the mouse or switched windows while Spino had the one cursor: Spino lets go at once, waits for them to be
    done, and goes on."""


PAUSED = ("You kept using the mouse, so I waited and stopped there. Say \"go on\" when you're done and I'll carry on. "
          "(كنت بتستخدم الماوس فاستنيتك ووقفت هنا. قولّي \"كمّل\" لما تخلص وهكمّل.)")


@dataclass
class Hands:
    io: Input
    speed: float = 1.0  # 1 = a pace a person can follow
    _expected: Point | None = None
    _front: str | None = None

    # ── Spino's own hands, and sharing the one mouse with the person ──
    # Spino works in a window of its own (the one it opened or brought up), on whichever screen that window is, while the person goes
    # on with theirs. It presses controls through the accessibility layer and sends its clicks and strokes straight to its window,
    # without the cursor. Only when an app ignores those does it borrow the real mouse: it waits until the person's hand is still,
    # does the click quickly, and puts the cursor back. If the person grabs the mouse or switches windows in the middle, Spino lets go
    # at once, waits for them to finish, brings its window back and goes on; only End (or the floating window) stops it.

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

    def wait_quiet(self, most: float = 10.0) -> None:
        """Waits until the person's mouse is still and they aren't typing (at most `most` seconds), so Spino's turn with the one
        cursor or keyboard never fights theirs."""
        idle = getattr(self.io, "idle_seconds", None)
        deadline = time.monotonic() + most
        last = self.io.cursor()
        while True:
            self.io.sleep(0.15)
            now = self.io.cursor()
            try:
                still = idle() if idle is not None else 1.0
            except (OSError, RuntimeError):
                still = 1.0
            if (now == last and still >= 0.45) or time.monotonic() >= deadline:
                return
            last = now

    @contextmanager
    def own_keyboard(self) -> Iterator[None]:
        """Keys and real-mouse clicks reach only the window in front. When the person is in another window, Spino waits for them to
        pause, brings its own window (or the dialog it opened) forward, acts, and hands the person's window back."""
        work = getattr(self.io, "work_handle", None)
        activate = getattr(self.io, "activate", None)
        front_of = getattr(self.io, "foreground_handle", None)
        target = work() if work is not None else 0
        front = front_of() if front_of is not None else 0
        same = getattr(self.io, "same_app", None)
        if not target or activate is None or target == front or (same is not None and same(target, front)):
            yield
            return
        self.wait_quiet()
        if not activate(target):
            raise RuntimeError("Couldn't bring the window I'm working in forward to act in it; try again in a moment.")
        try:
            yield
        finally:
            alive = getattr(self.io, "alive", None)
            if front and (alive is None or alive(front)):
                self.io.sleep(0.05)
                activate(front, False)

    def _uncover(self, at: Point) -> None:
        uncover = getattr(self.io, "uncover", None)
        if uncover is not None:
            try:
                uncover(at[0], at[1])
            except (OSError, RuntimeError):
                pass

    def _in_background(self, send: Callable[[], bool], box: Box, landed: Callable[[Any, Any], bool] | None = None) -> bool:
        """Sends an action straight to Spino's window (no cursor) and checks on screen that it did something; False when the app
        ignored it, so the real mouse can do it instead."""
        before = self.io.grab(box)
        if before is None:
            return False
        if not send():
            return False
        for _ in range(4):
            self.io.sleep(0.12)
            after = self.io.grab(box)
            if _changed(before, after):
                return landed(before, after) if landed is not None else True
        return False

    def _with_mouse(self, act: Callable[[], None]) -> bool:
        """Does `act` with the real cursor: when the person is still, in Spino's own window. If they take the mouse or switch windows
        in the middle, it waits for them and does it again, up to four times. False when they never let go."""
        for _ in range(4):
            self.wait_quiet()
            try:
                with self.own_keyboard():
                    home = self._begin()
                    try:
                        act()
                        return True
                    except PersonTookOver:
                        self._expected = None
                    finally:
                        self._end(home)
            except RuntimeError:
                continue
        return False

    def glide(self, to: Point, duration: float = 0.12) -> None:
        start = self.io.cursor()
        steps = max(1, int(duration * 60 / self.speed))
        for i in range(1, steps + 1):
            t = i / steps
            ease = t * t * (3 - 2 * t)
            self._move(round(start[0] + (to[0] - start[0]) * ease), round(start[1] + (to[1] - start[1]) * ease))
            self.io.sleep(duration / steps / self.speed)

    def click(self, at: Point, button: str = "left", double: bool = False) -> dict:
        post = getattr(self.io, "post_click", None)
        if post is not None:
            self._uncover(at)
            if self._in_background(lambda: bool(post(at[0], at[1], button, double)), _around(at)):
                return {"ok": True, "clicked": list(at), "button": button, "double": double, "used_your_mouse": False}

        def press() -> None:
            self.glide(at)
            for _ in range(2 if double else 1):
                self._check()
                self.io.button(button, True)
                self.io.sleep(0.02)
                self.io.button(button, False)
                self.io.sleep(0.05)

        if not self._with_mouse(press):
            return {"ok": False, "paused": True, "error": PAUSED}
        return {"ok": True, "clicked": list(at), "button": button, "double": double, "used_your_mouse": True}

    def stroke(self, points: list[Point], pause: float = 0.004) -> None:
        if not points:
            return
        self.glide(points[0])
        self.io.button("left", True)
        self.io.sleep(0.03)
        try:
            for point in _densify(points):
                self._move(*point)
                self.io.sleep(pause / self.speed)
        finally:
            self.io.sleep(0.03)
            self.io.button("left", False)
            self.io.sleep(0.04)

    def drag(self, start: Point, end: Point) -> dict:
        post = getattr(self.io, "post_stroke", None)
        if post is not None:
            self._uncover(start)
            box = (min(start[0], end[0]) - 60, min(start[1], end[1]) - 60, max(start[0], end[0]) + 60, max(start[1], end[1]) + 60)
            if self._in_background(lambda: bool(post(_densify([start, end], 12.0))), box):
                return {"ok": True, "from": list(start), "to": list(end), "used_your_mouse": False}
        if not self._with_mouse(lambda: self.stroke([start, end], pause=0.01)):
            return {"ok": False, "paused": True, "error": PAUSED}
        return {"ok": True, "from": list(start), "to": list(end), "used_your_mouse": True}

    def scroll(self, clicks: int) -> dict:
        """Scrolls Spino's window: sent to it directly where the app takes that, else with the cursor over it for a moment."""
        clicks = max(-30, min(30, clicks))
        window = self.io.foreground_box()
        post = getattr(self.io, "post_wheel", None)
        if window and post is not None:
            middle = ((window[0] + window[2]) // 2, (window[1] + window[3]) // 2)
            if self._in_background(lambda: bool(post(middle[0], middle[1], clicks)), window):
                return {"ok": True, "scrolled": clicks, "used_your_mouse": False}
        if window and getattr(self.io, "work_handle", None) is not None:
            middle = ((window[0] + window[2]) // 2, (window[1] + window[3]) // 2)

            def turn() -> None:
                self._move(*middle)
                self.io.wheel(clicks)
                self.io.sleep(0.05)

            if not self._with_mouse(turn):
                return {"ok": False, "paused": True, "error": PAUSED}
            return {"ok": True, "scrolled": clicks, "used_your_mouse": True}
        self.io.wheel(clicks)
        return {"ok": True, "scrolled": clicks}

    def keys(self, shortcut: str) -> dict:
        codes = parse_shortcut(shortcut)
        with self.own_keyboard():
            for code in codes:
                self.io.key(code, True)
            for code in reversed(codes):
                self.io.key(code, False)
        return {"ok": True, "pressed": shortcut}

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
            self.io.sleep(0.3)

    def drawing_area(self, app: str | None = None) -> Box:
        if app:
            self.bring(app)
            canvas = self.ready_canvas()
            if canvas:
                return canvas
            raise RuntimeError(f"'{app}' is open but its drawing page isn't ready yet. Try again in a moment.")
        canvas = find_canvas(self.io)
        if canvas:
            return canvas
        window = self.io.foreground_box()
        if not window:
            raise RuntimeError("There's no window in front to draw in.")
        left, top, right, bottom = window
        # No white page found: the middle of the window, below where toolbars usually are.
        return (left + (right - left) // 6, top + (bottom - top) // 4, right - (right - left) // 6, bottom - (bottom - top) // 8)

    def draw(self, strokes: list[Stroke], box: Box, size: float = 0.6, keep_ratio: bool = True) -> dict:
        """Draws in `box` with the real mouse: the pointer moves along each stroke as it is drawn, so what the person sees is the
        drawing happening. It gives the mouse back where it was afterwards."""
        placed = place(strokes, box, size, keep_ratio)
        xs = [p[0] for s in placed for p in s]
        ys = [p[1] for s in placed for p in s]
        # Where Spino's own cursor goes on screen, for the app to show it (at most 120 points).
        every = [p for stroke in placed for p in stroke]
        path = [list(p) for p in every[:: max(1, len(every) // 120)]]
        result = {"ok": True, "strokes": len(placed), "area": list(box), "bounds": [min(xs), min(ys), max(xs), max(ys)], "path": path}
        post = getattr(self.io, "post_stroke", None)
        if post is not None and placed:
            self._uncover(placed[0][0])
            first = _densify(placed[0])
            if self._in_background(lambda: bool(post(first)), box, lambda a, b: _landed(a, b, placed[0], box)):
                for points in placed[1:]:
                    post(_densify(points))
                    self.io.sleep(0.01)
                self.io.sleep(0.1)
                return {**result, "used_your_mouse": False}
        remaining = list(placed)

        def strokes() -> None:
            while remaining:
                self.stroke(remaining[0])
                remaining.pop(0)  # a stroke the person interrupted is drawn again whole, over itself

        if not self._with_mouse(strokes) or remaining:
            return {"ok": False, "paused": True, "error": PAUSED, "strokes_left": len(remaining)}
        return {**result, "used_your_mouse": True}

    def bring(self, app: str, wait: float = 8.0) -> bool:
        deadline = time.monotonic() + wait
        while True:
            if self.io.focus(app):
                self.io.sleep(0.25)  # let the window finish drawing before acting on it
                return True
            if time.monotonic() >= deadline:
                raise RuntimeError(f"'{app}' has no window open.")
            self.io.sleep(0.2)


def _changed(before: Any, after: Any) -> bool:
    """True when the two screen grabs differ in more than a few pixels."""
    if before is None or after is None:
        return False
    try:
        from PIL import ImageChops

        diff = ImageChops.difference(before.convert("L"), after.convert("L")).point(lambda v: 255 if v > 40 else 0)
        return sum(diff.histogram()[255:]) > 30
    except (ImportError, ValueError, OSError):
        return False


def _around(at: Point, reach: int = 140) -> Box:
    return (at[0] - reach, at[1] - reach, at[0] + reach, at[1] + reach)


def _landed(before: Any, after: Any, stroke: list[Point], box: Box, slack: int = 40) -> bool:
    """True when what changed on the page lies where the stroke was meant to go (an app that took Spino's own mouse messages but
    drew toward the real cursor instead is caught here)."""
    try:
        from PIL import ImageChops

        changed = ImageChops.difference(before.convert("L"), after.convert("L")).point(lambda v: 255 if v > 40 else 0).getbbox()
    except (ImportError, ValueError, OSError):
        return False
    if changed is None:
        return False
    xs, ys = [p[0] - box[0] for p in stroke], [p[1] - box[1] for p in stroke]
    return (changed[0] >= min(xs) - slack and changed[1] >= min(ys) - slack
            and changed[2] <= max(xs) + slack and changed[3] <= max(ys) + slack)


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
            hands.io.sleep(0.25)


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

_CLICKABLE = {"ButtonControl", "MenuItemControl", "TabItemControl", "ListItemControl", "HyperlinkControl", "CheckBoxControl",
              "RadioButtonControl", "EditControl", "ComboBoxControl", "TreeItemControl", "SplitButtonControl", "MenuBarControl",
              "DocumentControl", "SliderControl", "DataItemControl", "SpinnerControl"}


class WindowsInput:
    """Real mouse, keyboard, screen and UI Automation calls (Windows only)."""

    def __init__(self) -> None:
        import ctypes

        self._user32 = ctypes.windll.user32  # type: ignore[attr-defined]
        try:  # physical pixels everywhere, so screen grabs, cursor and clicks agree on high-DPI screens
            self._user32.SetProcessDpiAwarenessContext(ctypes.c_void_p(-4))
        except (AttributeError, OSError):
            pass

    def _send_mouse(self, flags: int, dx: int = 0, dy: int = 0, data: int = 0) -> None:
        import ctypes
        from .apps import _INPUT, _MOUSEINPUT  # type: ignore[attr-defined]

        event = _INPUT(type=0)
        event.u.mi = _MOUSEINPUT(dx=dx, dy=dy, mouseData=data & 0xFFFFFFFF, dwFlags=flags, time=0, dwExtraInfo=0)
        self._user32.SendInput(1, ctypes.byref(event), ctypes.sizeof(_INPUT))

    def move(self, x: int, y: int) -> None:
        left, top = self._user32.GetSystemMetrics(76), self._user32.GetSystemMetrics(77)
        width, height = max(1, self._user32.GetSystemMetrics(78) - 1), max(1, self._user32.GetSystemMetrics(79) - 1)
        nx, ny = round((x - left) * 65535 / width), round((y - top) * 65535 / height)
        self._send_mouse(0x0001 | 0x8000 | 0x4000, nx, ny)  # MOVE | ABSOLUTE | VIRTUALDESK

    def button(self, which: str, down: bool) -> None:
        flags = {"left": (0x0002, 0x0004), "right": (0x0008, 0x0010), "middle": (0x0020, 0x0040)}[which]
        self._send_mouse(flags[0] if down else flags[1])

    def wheel(self, clicks: int) -> None:
        self._send_mouse(0x0800, data=-120 * clicks)  # positive clicks scroll down

    def key(self, vk: int, down: bool) -> None:
        import ctypes
        from .apps import _INPUT, _key  # type: ignore[attr-defined]

        event = _key(vk, 0, not down)
        self._user32.SendInput(1, ctypes.byref(event), ctypes.sizeof(_INPUT))

    def cursor(self) -> Point:
        import ctypes
        from ctypes import wintypes

        point = wintypes.POINT()
        self._user32.GetCursorPos(ctypes.byref(point))
        return point.x, point.y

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
                and self._pid(hwnd) not in self._own())

    def _top_app_window(self) -> int:
        """The front-most app window that isn't T-Rex's own (when the person spoke to Spino from T-Rex, that is what they mean)."""
        import ctypes
        from ctypes import wintypes

        found: list[int] = []

        @ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HWND, wintypes.LPARAM)
        def each(hwnd, _):  # type: ignore[no-untyped-def]
            if self._app_window(hwnd) and not self._user32.GetWindow(hwnd, 4) and not self._user32.IsIconic(hwnd):
                found.append(int(hwnd))
                return False
            return True

        self._user32.EnumWindows(each, 0)
        return found[0] if found else 0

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
        import ctypes
        from ctypes import wintypes

        rect = wintypes.RECT()
        if not hwnd or not self._user32.GetWindowRect(hwnd, ctypes.byref(rect)):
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
        """How long since the person last touched the mouse or keyboard."""
        import ctypes
        from ctypes import wintypes

        class _LAST(ctypes.Structure):
            _fields_ = [("cbSize", wintypes.UINT), ("dwTime", wintypes.DWORD)]

        info = _LAST()
        info.cbSize = ctypes.sizeof(_LAST)
        if not self._user32.GetLastInputInfo(ctypes.byref(info)):
            return 1.0
        return max(0.0, ((ctypes.windll.kernel32.GetTickCount() - info.dwTime) & 0xFFFFFFFF) / 1000.0)  # type: ignore[attr-defined]

    def activate(self, hwnd: int, as_work: bool = True) -> bool:
        """Brings a window (or the dialog it has open) to the front with the keyboard. The person's own window is given back the
        same way afterwards, without becoming Spino's."""
        import ctypes

        if not self.alive(hwnd):
            return False
        target = int(self._user32.GetLastActivePopup(hwnd) or hwnd) if as_work else hwnd
        if self._user32.IsIconic(target):
            self._user32.ShowWindow(target, 9)  # SW_RESTORE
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
        if not self.same_app(int(self._user32.GetForegroundWindow() or 0), target):
            # Windows lets only the program with the keyboard hand it over; a tap of Alt allows the switch.
            self.key(0x12, True)
            self.key(0x12, False)
            self._user32.SetForegroundWindow(target)
        return self.same_app(int(self._user32.GetForegroundWindow() or 0), target)

    def uncover(self, x: int, y: int) -> None:
        """Raises Spino's window above one the person put over it, without taking the keyboard from them."""
        import ctypes
        from ctypes import wintypes

        work = self.work_handle()
        if not work:
            return
        over = self._root(int(self._user32.WindowFromPoint(wintypes.POINT(x, y)) or 0))
        if over and over != work and not self.same_app(over, work):
            self._user32.SetWindowPos(work, 0, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010)  # HWND_TOP, NOSIZE|NOMOVE|NOACTIVATE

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
            if i % 25 == 0:
                time.sleep(0.008)  # let the app draw as it goes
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
            if self._user32.GetMonitorInfoW(monitor, ctypes.byref(info)):
                r = info.rcMonitor
                found.append({"box": [r.left, r.top, r.right, r.bottom], "primary": bool(info.dwFlags & 1)})
            return True

        self._user32.EnumDisplayMonitors(None, None, callback_type(each), 0)
        return found

    def foreground_title(self) -> str:
        """The title of Spino's window."""
        return self._title_of(self.work_handle() or self.foreground_handle())

    def grab(self, box: Box) -> Any:
        try:
            from PIL import ImageGrab
        except ImportError:
            return None
        try:
            return ImageGrab.grab(bbox=box, all_screens=True)
        except OSError:
            return None

    def sleep(self, seconds: float) -> None:
        time.sleep(max(0.0, seconds))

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

    def windows(self, limit: int = 30) -> list[dict]:
        """The visible app windows, front first: each one's title and program name."""
        import ctypes
        from ctypes import wintypes

        found: list[dict] = []

        @ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HWND, wintypes.LPARAM)
        def each(hwnd, _):  # type: ignore[no-untyped-def]
            if len(found) >= limit:
                return False
            if not self._user32.IsWindowVisible(hwnd) or self._user32.GetWindowTextLengthW(hwnd) == 0:
                return True
            if self._user32.GetWindow(hwnd, 4):  # GW_OWNER: a dialog or tool window of another window
                return True
            buffer = ctypes.create_unicode_buffer(256)
            self._user32.GetWindowTextW(hwnd, buffer, 256)
            title = buffer.value.strip()
            if title in {"Program Manager", "Windows Input Experience"}:
                return True
            found.append({"title": title, "app": self._process_name(hwnd), "minimized": bool(self._user32.IsIconic(hwnd))})
            return True

        self._user32.EnumWindows(each, 0)
        return found

    def focus(self, app: str) -> bool:
        """Brings the newest visible window of `app` (process name, like 'mspaint' or 'chrome') to the front."""
        import ctypes
        from ctypes import wintypes

        from .apps import KNOWN_APPS, URI_APPS, URI_PROCESSES, app_key

        key = app_key(app)
        image = KNOWN_APPS.get(key) or URI_PROCESSES.get(URI_APPS.get(key, ""), "") or app
        wanted = image.lower().removesuffix(".exe")
        wanted_names = {wanted}
        found: list[int] = []
        kernel32 = ctypes.windll.kernel32  # type: ignore[attr-defined]

        @ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HWND, wintypes.LPARAM)
        def each(hwnd, _):  # type: ignore[no-untyped-def]
            if not self._user32.IsWindowVisible(hwnd) or self._user32.GetWindowTextLengthW(hwnd) == 0:
                return True
            pid = wintypes.DWORD()
            self._user32.GetWindowThreadProcessId(hwnd, ctypes.byref(pid))
            handle = kernel32.OpenProcess(0x1000, False, pid.value)
            if handle:
                size = wintypes.DWORD(1024)
                buffer = ctypes.create_unicode_buffer(size.value)
                if kernel32.QueryFullProcessImageNameW(handle, 0, buffer, ctypes.byref(size)):
                    name = buffer.value.rsplit("\\", 1)[-1].lower().removesuffix(".exe")
                    if name in wanted_names:
                        found.append(hwnd)
                kernel32.CloseHandle(handle)
            return True

        self._user32.EnumWindows(each, 0)
        if not found:
            return False
        hwnd = found[0]
        self.set_work(hwnd)  # it is Spino's window from now on, on whichever screen it is
        return self.activate(hwnd, False)

    def _window_control(self) -> Any:
        import uiautomation as auto  # type: ignore[import-not-found]

        work = self.work_handle()
        window = auto.ControlFromHandle(work) if work else auto.GetForegroundControl()
        if window is None:
            return None
        return window.GetTopLevelControl() or window

    def _tops(self) -> list[Any]:
        """Spino's window and that app's open popups beside it (a dropdown, a menu, a flyout): what a person sees of the app now.
        A list that opens from a button lives in a window of its own, so a search of the main window alone never found its items."""
        import uiautomation as auto  # type: ignore[import-not-found]

        top = self._window_control()
        if top is None:
            return []
        tops = [top]
        try:
            pid = top.ProcessId
            for other in auto.GetRootControl().GetChildren():
                if len(tops) >= 6:
                    break
                if other.NativeWindowHandle == top.NativeWindowHandle or other.IsOffscreen:
                    continue
                if other.ProcessId == pid or other.ClassName in ("#32768", "Xaml_WindowedPopupClass", "Popup"):
                    tops.insert(0, other)  # a popup sits above the window: its controls come first
        except Exception:  # noqa: BLE001 - without the popups, the window in front still counts
            pass
        return tops

    def _walk(self, depth: int):
        import uiautomation as auto  # type: ignore[import-not-found]

        for top in self._tops():
            yield from auto.WalkControl(top, includeTop=False, maxDepth=depth)

    def invoke(self, name: str) -> bool:
        """Presses a control of the window in front through UI Automation, without the mouse. False when it can't."""
        wanted = name.strip().lower()
        deadline = time.monotonic() + 2.5
        for control, _ in self._walk(45):
            if time.monotonic() > deadline:
                return False
            if (control.Name or "").strip().lower() != wanted or control.IsOffscreen:
                continue
            for pattern in ("GetInvokePattern", "GetSelectionItemPattern", "GetTogglePattern", "GetExpandCollapsePattern"):
                try:
                    getter = getattr(control, pattern, None)
                    found = getter() if getter else None
                    if not found:
                        continue
                    if pattern == "GetInvokePattern":
                        found.Invoke()
                    elif pattern == "GetSelectionItemPattern":
                        found.Select()
                    elif pattern == "GetTogglePattern":
                        found.Toggle()
                    else:
                        found.Expand()
                    return True
                except Exception:  # noqa: BLE001 - an app that refuses a pattern just means "use the mouse"
                    continue
            return False
        return False

    def set_value(self, name: str, value: str) -> bool:
        """Sets a control's value directly (a slider or a number box to a number, a field to text, a list box to one of its items)
        through UI Automation. False when the control or a way to set it isn't there."""
        wanted = name.strip().lower()
        deadline = time.monotonic() + 2.5
        for control, _ in self._walk(45):
            if time.monotonic() > deadline:
                return False
            if (control.Name or "").strip().lower() != wanted or control.IsOffscreen:
                continue
            try:
                number = float(str(value).strip().rstrip("%").split()[0].rstrip("px"))
            except (ValueError, IndexError):
                number = None
            try:
                if number is not None and (rng := control.GetRangeValuePattern()) is not None:
                    rng.SetValue(max(rng.Minimum, min(rng.Maximum, number)))
                    return True
            except Exception:  # noqa: BLE001
                pass
            try:
                if control.ControlTypeName == "ComboBoxControl":
                    try:
                        control.GetExpandCollapsePattern().Expand()
                    except Exception:  # noqa: BLE001
                        pass
                    text = str(value).strip().lower()
                    for item, _ in self._walk(8):
                        if item.ControlTypeName == "ListItemControl" and (item.Name or "").strip().lower() == text:
                            item.GetSelectionItemPattern().Select()
                            return True
            except Exception:  # noqa: BLE001
                pass
            try:
                if (pattern := control.GetValuePattern()) is not None and not pattern.IsReadOnly:
                    pattern.SetValue(str(value))
                    return True
            except Exception:  # noqa: BLE001
                pass
            return False
        return False

    _FIELD_KINDS = {"EditControl": "text", "ComboBoxControl": "choice", "CheckBoxControl": "checkbox", "RadioButtonControl": "radio"}

    def _form_walk(self, seconds: float):
        """Every field of Spino's window, deep enough for a web page in a browser (its form sits many levels down)."""
        import uiautomation as auto  # type: ignore[import-not-found]

        deadline = time.monotonic() + seconds
        for top in self._tops():
            for control, _ in auto.WalkControl(top, includeTop=False, maxDepth=60):
                if time.monotonic() > deadline:
                    return
                if control.ControlTypeName in self._FIELD_KINDS:
                    yield control

    @staticmethod
    def _label(control: Any) -> str:
        for read in (lambda: control.Name, lambda: control.GetLegacyIAccessiblePattern().Name, lambda: control.HelpText,
                     lambda: control.AutomationId):
            try:
                text = (read() or "").strip()
                if text:
                    return text
            except Exception:  # noqa: BLE001
                continue
        return ""

    def fields(self, limit: int = 80) -> list[dict]:
        """The form fields of Spino's window: label, kind, what they hold now, whether they must be filled."""
        found: list[dict] = []
        for control in self._form_walk(5.0):
            if len(found) >= limit:
                break
            kind = self._FIELD_KINDS[control.ControlTypeName]
            entry: dict = {"id": len(found) + 1, "name": self._label(control)[:80], "kind": kind}
            try:
                if getattr(control, "IsPassword", False):
                    entry["password"] = True
            except Exception:  # noqa: BLE001
                pass
            try:
                if kind in ("text", "choice") and not entry.get("password"):
                    entry["value"] = (control.GetValuePattern().Value or "")[:200]
            except Exception:  # noqa: BLE001
                pass
            if kind in ("checkbox", "radio"):
                entry["checked"] = _is_selected(control)
            if kind == "radio":
                try:
                    entry["group"] = (control.GetParentControl().Name or "")[:80]
                except Exception:  # noqa: BLE001
                    pass
            try:
                if control.IsRequiredForForm:
                    entry["required"] = True
            except Exception:  # noqa: BLE001
                pass
            if control.IsOffscreen:
                entry["below"] = True  # further down the page: still filled without scrolling
            found.append(entry)
        return found

    def fill_fields(self, pairs: list[tuple[dict, str]]) -> dict[int, str]:
        """Sets each (field, value) found by fields(): text straight in, a list to its item, a box ticked or not, a radio chosen.
        Returns, per field id, "ok" or why not."""
        from . import forms

        todo = {pair[0]["id"]: pair for pair in pairs}
        done: dict[int, str] = {}
        index = 0
        for control in self._form_walk(12.0):
            index += 1
            if index not in todo:
                continue
            field, value = todo.pop(index)
            if self._label(control)[:80] != field.get("name", ""):
                done[index] = "the form changed while filling; look at it again"
                continue
            try:
                kind = field["kind"]
                if kind == "checkbox":
                    toggle = control.GetTogglePattern()
                    for _ in range(2):
                        if (int(toggle.ToggleState) == 1) == forms.wants_checked(value):
                            break
                        toggle.Toggle()
                elif kind == "radio":
                    control.GetSelectionItemPattern().Select()
                elif kind == "choice" and self._choose(control, value):
                    pass
                else:
                    pattern = control.GetValuePattern()
                    if pattern.IsReadOnly:
                        raise RuntimeError("read-only")
                    pattern.SetValue(value)
                done[index] = "ok"
            except Exception as exc:  # noqa: BLE001 - one stubborn field never stops the rest
                done[index] = f"couldn't set it ({type(exc).__name__}); click it and type"
            if not todo:
                break
        for index in todo:
            done[index] = "not found on a second look; look at the form again"
        return done

    @staticmethod
    def _choose(control: Any, value: str) -> bool:
        """Picks a drop-down's item by its text (an exact match first, then one that starts with it)."""
        import uiautomation as auto  # type: ignore[import-not-found]

        wanted = normalize(value)
        try:
            control.GetExpandCollapsePattern().Expand()
            time.sleep(0.15)
        except Exception:  # noqa: BLE001
            pass
        items = [c for c, _ in auto.WalkControl(control, includeTop=False, maxDepth=4) if c.ControlTypeName == "ListItemControl"]
        pick = next((c for c in items if normalize(c.Name or "") == wanted), None) or \
            next((c for c in items if normalize(c.Name or "").startswith(wanted)), None)
        if pick is None:
            try:
                control.GetExpandCollapsePattern().Collapse()
            except Exception:  # noqa: BLE001
                pass
            return False
        pick.GetSelectionItemPattern().Select()
        try:
            control.GetExpandCollapsePattern().Collapse()
        except Exception:  # noqa: BLE001
            pass
        return True

    def elements(self, limit: int) -> list[dict]:
        # A browser's own buttons (tabs, back, extensions) come before the page in the tree; the page's controls are what a job
        # needs, so they are listed first: everything inside a document (a web page, an editor's page) ahead of the rest.
        deadline = time.monotonic() + 2.5
        page: list[dict] = []
        other: list[dict] = []
        document_depth: int | None = None
        for control, depth in self._walk(45):
            if time.monotonic() > deadline or len(page) >= limit:
                break
            kind = control.ControlTypeName
            if document_depth is not None and depth <= document_depth:
                document_depth = None
            if kind == "DocumentControl" and document_depth is None:
                document_depth = depth
            if kind not in _CLICKABLE:
                continue
            name = (control.Name or "").strip()
            if not name or control.IsOffscreen:
                continue
            rect = control.BoundingRectangle
            if rect.width() <= 2 or rect.height() <= 2:
                continue
            entry = {"name": name[:80], "type": kind.removesuffix("Control"), "center": [rect.xcenter(), rect.ycenter()]}
            if _is_selected(control):
                entry["selected"] = True
            (page if document_depth is not None and depth > document_depth else other).append(entry)
            if len(other) > limit * 8 and not page:
                break
        found = (page + other)[:limit]
        for number, entry in enumerate(found, 1):
            entry["id"] = number
        return found

    def text(self, limit: int) -> str:
        """The readable text of the window in front (page and document text, list rows, labels, field values) through UI Automation."""
        import uiautomation as auto  # type: ignore[import-not-found]

        top = self._window_control()
        if top is None:
            return ""
        deadline = time.monotonic() + 3.0
        lines: list[str] = []
        seen: set[str] = set()
        size = 0
        for control, _ in auto.WalkControl(top, includeTop=False, maxDepth=40):
            if time.monotonic() > deadline or size >= limit:
                break
            if control.IsOffscreen:
                continue
            kind = control.ControlTypeName
            words = (control.Name or "").strip()
            if kind == "EditControl" or kind == "DocumentControl" and not words:
                try:
                    value = control.GetValuePattern().Value
                    words = (value or words).strip()
                except Exception:  # noqa: BLE001 - a control without a value is read by its name
                    pass
            if not words or kind in {"WindowControl", "PaneControl", "ScrollBarControl", "TitleBarControl", "ImageControl"} or words in seen:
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


def _is_selected(control: Any) -> bool:
    """Whether a control is the one chosen now (a selected tool, tab or item; a pressed toggle), so the current mode can be read."""
    for getter, read in (("GetSelectionItemPattern", lambda p: bool(p.IsSelected)), ("GetTogglePattern", lambda p: int(p.ToggleState) == 1)):
        try:
            pattern = getattr(control, getter)()
            if pattern and read(pattern):
                return True
        except Exception:  # noqa: BLE001 - a control without the pattern is simply not selected
            continue
    return False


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
    """For tests: put a fake in place of the real mouse and keyboard."""
    global _io
    _io = io
