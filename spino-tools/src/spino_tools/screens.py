"""The person's screens: true pixels on every one of them, and plain words for where each lies.

Windows gives a program that doesn't ask for it scaled, made-up positions on screens with different scaling, and the choice is made
once for the whole program. So `true_pixels` runs before any other library can choose (uiautomation and Pillow both do).
"""

from __future__ import annotations

import sys
from typing import Iterable

Box = tuple[int, int, int, int]


def true_pixels() -> bool:
    """Makes this program per-monitor aware (v2), so grabs, clicks, strokes and control positions agree on every screen."""
    if sys.platform != "win32":
        return True
    import ctypes

    user32 = ctypes.WinDLL("user32")
    per_monitor_v2 = ctypes.c_void_p(-4)
    try:
        user32.SetProcessDpiAwarenessContext.argtypes = [ctypes.c_void_p]
        user32.SetThreadDpiAwarenessContext.argtypes = [ctypes.c_void_p]
        user32.SetThreadDpiAwarenessContext.restype = ctypes.c_void_p
        user32.GetThreadDpiAwarenessContext.restype = ctypes.c_void_p
        user32.AreDpiAwarenessContextsEqual.argtypes = [ctypes.c_void_p, ctypes.c_void_p]
        user32.SetProcessDpiAwarenessContext(per_monitor_v2)
        if not user32.AreDpiAwarenessContextsEqual(user32.GetThreadDpiAwarenessContext(), per_monitor_v2):
            user32.SetThreadDpiAwarenessContext(per_monitor_v2)  # something chose first: at least this thread is right
        return bool(user32.AreDpiAwarenessContextsEqual(user32.GetThreadDpiAwarenessContext(), per_monitor_v2))
    except (AttributeError, OSError):  # before Windows 10 1703
        return False


def where(box: Iterable[int], main: Iterable[int]) -> str:
    """Where a screen lies: "above the main screen", "to the left of the main screen", "above and to the right of the main screen"…"""
    left, top, right, bottom = box
    m_left, m_top, m_right, m_bottom = main
    up = "above" if bottom <= m_top else "below" if top >= m_bottom else ""
    side = "to the left" if right <= m_left else "to the right" if left >= m_right else ""
    return " and ".join(part for part in (up, side) if part) + (" of" if side else "" if up else "over") + " the main screen"


def describe(found: list[dict]) -> list[dict]:
    """The screens numbered for the person: the main one is 1, the others follow from left to right."""
    known = [s for s in found if isinstance(s, dict) and len(s.get("box") or ()) == 4]
    if not known:
        return []
    main = next((s for s in known if s.get("primary")), known[0])
    others = sorted((s for s in known if s is not main), key=lambda s: (s["box"][0], s["box"][1]))
    listed = []
    for number, screen in enumerate([main, *others], 1):
        box = list(screen["box"])
        entry = {"screen": number, "box": box, "size": f"{box[2] - box[0]}x{box[3] - box[1]}",
                 "where": "main screen" if screen is main else where(box, main["box"])}
        if screen.get("work"):
            entry["work"] = list(screen["work"])
        listed.append(entry)
    return listed


def at(point: tuple[int, int], listed: list[dict]) -> int | None:
    """The number of the screen a point is on."""
    return next((s["screen"] for s in listed if s["box"][0] <= point[0] < s["box"][2] and s["box"][1] <= point[1] < s["box"][3]), None)


def of(box: Iterable[int] | None, listed: list[dict]) -> int | None:
    """The number of the screen that holds most of a window."""
    if not box:
        return None
    left, top, right, bottom = box

    def shared(screen: dict) -> int:
        b = screen["box"]
        return max(0, min(right, b[2]) - max(left, b[0])) * max(0, min(bottom, b[3]) - max(top, b[1]))

    best = max(listed, key=shared, default=None)
    return best["screen"] if best and shared(best) else None
