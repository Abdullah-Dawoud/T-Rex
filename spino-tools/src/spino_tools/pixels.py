"""Fast looks at part of the screen, and whether something changed between two of them.

Pillow's own grab copies every screen for each look (60 ms with two screens). Copying only the part asked for takes about 10 ms, so
Spino can see within a frame or two that a click did something. Windows only; elsewhere the systems' own grabs are used.
"""

from __future__ import annotations

import ctypes
from ctypes import wintypes
from typing import Any

Box = tuple[int, int, int, int]

_gdi32: Any = None
_user32: Any = None


def _calls() -> None:
    global _gdi32, _user32
    if _gdi32 is not None:
        return
    gdi32, _user32 = ctypes.WinDLL("gdi32"), ctypes.WinDLL("user32")
    handle, number = ctypes.c_void_p, ctypes.c_int
    for name, result, arguments in (
            ("CreateCompatibleDC", handle, [handle]), ("SelectObject", handle, [handle, handle]),
            ("CreateDIBSection", handle, [handle, handle, wintypes.UINT, handle, handle, wintypes.DWORD]),
            ("BitBlt", wintypes.BOOL, [handle, number, number, number, number, handle, number, number, wintypes.DWORD]),
            ("DeleteObject", wintypes.BOOL, [handle]), ("DeleteDC", wintypes.BOOL, [handle])):
        call = getattr(gdi32, name)
        call.restype, call.argtypes = result, arguments
    _user32.GetDC.restype, _user32.GetDC.argtypes = handle, [handle]
    _user32.ReleaseDC.argtypes = [handle, handle]
    _user32.PrintWindow.restype, _user32.PrintWindow.argtypes = wintypes.BOOL, [handle, handle, wintypes.UINT]
    _gdi32 = gdi32


def window(hwnd: int, box: Box) -> Any:
    """A window's own picture, also of the parts another window lies over. None when it gives none."""
    return grab(box, hwnd)


def grab(box: Box, own: int = 0) -> Any:
    """That part of the screens as an RGB picture (positions may be negative: a screen left of or above the main one). own: the picture
    that window draws of itself instead of what the screen shows there."""
    from PIL import Image

    _calls()
    left, top, right, bottom = box
    width, height = right - left, bottom - top
    if width <= 0 or height <= 0:
        return None
    head = (ctypes.c_uint32 * 10)(40, width, -height & 0xFFFFFFFF, 1 | 32 << 16)  # 32-bit, rows from the top
    bits = ctypes.c_void_p()
    screen = _user32.GetDC(None)
    memory = _gdi32.CreateCompatibleDC(screen)
    bitmap = _gdi32.CreateDIBSection(memory, head, 0, ctypes.byref(bits), None, 0)
    if not bitmap:
        _gdi32.DeleteDC(memory)
        _user32.ReleaseDC(None, screen)
        return None
    before = _gdi32.SelectObject(memory, bitmap)
    try:
        if own:
            if not _user32.PrintWindow(own, memory, 2):  # PW_RENDERFULLCONTENT
                return None
        elif not _gdi32.BitBlt(memory, 0, 0, width, height, screen, left, top, 0x00CC0020):  # SRCCOPY
            return None
        _gdi32.GdiFlush()
        return Image.frombuffer("RGB", (width, height), ctypes.string_at(bits, width * height * 4), "raw", "BGRX", 0, 1)
    finally:
        _gdi32.SelectObject(memory, before)
        _gdi32.DeleteObject(bitmap)
        _gdi32.DeleteDC(memory)
        _user32.ReleaseDC(None, screen)


def difference(before: Any, after: Any) -> Any:
    """Where two looks at the same place differ clearly, as a black and white picture; None when they can't be compared."""
    if before is None or after is None or before.size != after.size:
        return None
    try:
        from PIL import ImageChops

        return ImageChops.difference(before.convert("L"), after.convert("L")).point(lambda v: 255 if v > 40 else 0)
    except (ImportError, ValueError, OSError):
        return None


def changed(before: Any, after: Any, most: int = 36) -> bool:
    """True when more than a few pixels changed (a blinking text cursor alone isn't a change)."""
    marks = difference(before, after)
    return marks is not None and sum(marks.histogram()[255:]) > most
