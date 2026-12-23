"""The clipboard, borrowed for a moment and given back whole.

A picture (or a long text) goes into an app fastest by pasting. The person's own clipboard is kept first, every format of it that can
be kept (text, pictures, files copied in Explorer, rich text, cells), and put back afterwards. What Spino puts there is marked so
Windows leaves it out of the clipboard history and of the clipboard shared with other devices. Windows only.
"""

from __future__ import annotations

import ctypes
import io
import threading
import time
from contextlib import contextmanager
from ctypes import wintypes
from typing import Any, Iterator

_TEXT, _BITMAP, _METAFILE, _DIB, _PALETTE, _ENHANCED, _DIBV5 = 13, 2, 3, 8, 9, 14, 17
# Made again by Windows from the formats that are kept, or living in the program that copied (not a block of memory to copy).
_NOT_KEPT = {_BITMAP, _METAFILE, _PALETTE, 0x80, 0x82, 0x83, 0x8E}
_NOT_KEPT_NAMES = {"DataObject", "Ole Private Data"}
_MOST = 200 * 1024 * 1024
_PRIVATE = ("ExcludeClipboardContentFromMonitorProcessing", "CanIncludeInClipboardHistory", "CanUploadToCloudClipboard")

_ready = False
_user32: Any = None
_kernel32: Any = None
_gdi32: Any = None


def _calls() -> None:
    global _ready, _user32, _kernel32, _gdi32
    if _ready:
        return
    _user32 = ctypes.WinDLL("user32", use_last_error=True)
    _kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)
    _gdi32 = ctypes.WinDLL("gdi32", use_last_error=True)
    pointer = ctypes.c_void_p
    for library, name, result, arguments in (
            (_user32, "OpenClipboard", wintypes.BOOL, [wintypes.HWND]), (_user32, "CloseClipboard", wintypes.BOOL, []),
            (_user32, "EmptyClipboard", wintypes.BOOL, []), (_user32, "EnumClipboardFormats", wintypes.UINT, [wintypes.UINT]),
            (_user32, "GetClipboardData", pointer, [wintypes.UINT]), (_user32, "SetClipboardData", pointer, [wintypes.UINT, pointer]),
            (_user32, "GetClipboardFormatNameW", ctypes.c_int, [wintypes.UINT, wintypes.LPWSTR, ctypes.c_int]),
            (_user32, "RegisterClipboardFormatW", wintypes.UINT, [wintypes.LPCWSTR]),
            (_user32, "GetClipboardSequenceNumber", wintypes.DWORD, []),
            (_kernel32, "GlobalAlloc", pointer, [wintypes.UINT, ctypes.c_size_t]), (_kernel32, "GlobalFree", pointer, [pointer]),
            (_kernel32, "GlobalLock", pointer, [pointer]), (_kernel32, "GlobalUnlock", wintypes.BOOL, [pointer]),
            (_kernel32, "GlobalSize", ctypes.c_size_t, [pointer]),
            (_gdi32, "GetEnhMetaFileBits", wintypes.UINT, [pointer, wintypes.UINT, pointer]),
            (_gdi32, "SetEnhMetaFileBits", pointer, [wintypes.UINT, pointer])):
        call = getattr(library, name)
        call.restype, call.argtypes = result, arguments
    _ready = True


@contextmanager
def _open(wait: float = 0.6) -> Iterator[None]:
    _calls()
    deadline = time.monotonic() + wait
    while not _user32.OpenClipboard(None):
        if time.monotonic() >= deadline:
            raise RuntimeError("Another program is holding the clipboard; try again in a moment.")
        time.sleep(0.01)
    try:
        yield
    finally:
        _user32.CloseClipboard()


def _name(kind: int) -> str:
    buffer = ctypes.create_unicode_buffer(128)
    return buffer.value if _user32.GetClipboardFormatNameW(kind, buffer, 128) else ""


def _bytes(kind: int) -> bytes | None:
    handle = _user32.GetClipboardData(kind)
    if not handle:
        return None
    if kind == _ENHANCED:
        size = _gdi32.GetEnhMetaFileBits(handle, 0, None)
        buffer = ctypes.create_string_buffer(size)
        return buffer.raw if size and _gdi32.GetEnhMetaFileBits(handle, size, buffer) else None
    size = _kernel32.GlobalSize(handle)
    at = _kernel32.GlobalLock(handle) if size else None
    if not at:
        return None
    try:
        return ctypes.string_at(at, size)
    finally:
        _kernel32.GlobalUnlock(handle)


def _put(kind: int, data: bytes) -> bool:
    if kind == _ENHANCED:
        handle = _gdi32.SetEnhMetaFileBits(len(data), data)
        return bool(handle and _user32.SetClipboardData(kind, handle))
    memory = _kernel32.GlobalAlloc(0x0002, max(1, len(data)))  # GMEM_MOVEABLE
    if not memory:
        return False
    at = _kernel32.GlobalLock(memory)
    ctypes.memmove(at, data, len(data))
    _kernel32.GlobalUnlock(memory)
    if _user32.SetClipboardData(kind, memory):
        return True  # it belongs to the clipboard now
    _kernel32.GlobalFree(memory)
    return False


def _quiet() -> None:
    """Marks what is on the clipboard now as not for the history or other devices."""
    for name in _PRIVATE:
        kind = _user32.RegisterClipboardFormatW(name)
        if kind:
            _put(kind, b"\0\0\0\0")


def keep() -> list[tuple[int, bytes]]:
    """Everything on the clipboard that can be put back later, in its order."""
    kept: list[tuple[int, bytes]] = []
    with _open():
        kinds, kind = [], 0
        while kind := _user32.EnumClipboardFormats(kind):
            kinds.append(kind)
        total = 0
        for kind in kinds:
            if kind in _NOT_KEPT or 0x0200 <= kind <= 0x03FF or _name(kind) in _NOT_KEPT_NAMES:
                continue
            if kind == _DIBV5 and _DIB in kinds and kinds.index(_DIB) < kinds.index(_DIBV5):
                continue  # Windows makes one from the other
            data = _bytes(kind)
            if data is None:
                continue
            total += len(data)
            if total > _MOST:
                break
            kept.append((kind, data))
    return kept


def put(formats: list[tuple[int, bytes]], quiet: bool = True) -> int:
    """Puts these on the clipboard instead of what is there; returns its new number."""
    with _open():
        _user32.EmptyClipboard()
        for kind, data in formats:
            _put(kind, data)
        if quiet and formats:
            _quiet()
    return int(_user32.GetClipboardSequenceNumber())


def picture_formats(image: Any, alpha: Any = None) -> list[tuple[int, bytes]]:
    """A picture as the formats apps take: PNG (keeps see-through parts, from `alpha` when given) and a plain bitmap."""
    _calls()
    bitmap, png = io.BytesIO(), io.BytesIO()
    image.convert("RGB").save(bitmap, "BMP")
    (alpha or image).save(png, "PNG", compress_level=1)
    return [(_DIB, bitmap.getvalue()[14:]), (_user32.RegisterClipboardFormatW("PNG"), png.getvalue())]


def text_formats(text: str) -> list[tuple[int, bytes]]:
    return [(_TEXT, (text + "\0").encode("utf-16-le"))]


@contextmanager
def lent(formats: list[tuple[int, bytes]]) -> Iterator[None]:
    """The clipboard holding `formats` inside the block; what the person had comes back after it, unless someone copied something new
    in between (then that is theirs and stays)."""
    global _owed
    _calls()
    owed = _owed
    before = owed[0] if owed and owed[1] == int(_user32.GetClipboardSequenceNumber()) else keep()
    number = put(formats)
    _owed = before, number
    try:
        yield
    finally:
        if not _given_back():  # another program holds it just now: tried again beside the work until it lets go
            threading.Thread(target=_give_back, name="clipboard", daemon=True).start()


# What the person had on the clipboard, and the number of what Spino put there instead, until it is given back.
_owed: tuple[list[tuple[int, bytes]], int] | None = None


def _given_back() -> bool:
    global _owed
    owed = _owed
    if owed and owed[1] == int(_user32.GetClipboardSequenceNumber()):
        try:
            put(owed[0])
        except RuntimeError:
            return False
    if _owed is owed:
        _owed = None
    return True


def _give_back(seconds: float = 30.0) -> None:
    deadline = time.monotonic() + seconds
    while not _given_back() and time.monotonic() < deadline:
        time.sleep(0.1)
