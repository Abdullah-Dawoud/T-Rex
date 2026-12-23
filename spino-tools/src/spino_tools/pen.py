"""Spino's own pointer on Windows: a pen of its own, made by the system, beside the person's mouse.

Apps take a pen tap or stroke like a click or a drag, through the very same input path (browsers, Store apps, Office, Paint, games
with a window), so nothing has to be borrowed from the person. Two things were measured on Windows 10 (19045):

- The pen's positions count from the corner of the whole desktop (all screens together), not from the main screen's corner: with a
  second screen above or left of the main one they are shifted.
- An app that only knows a mouse gets mouse messages made from the pen, and those carry the cursor along 5 to 25 ms later. The cursor
  is put back where the person had it as soon as that happens. On a busy computer they come later still: `settle` looks once more.
"""

from __future__ import annotations

import ctypes
import time
from ctypes import wintypes

Point = tuple[int, int]

_PEN = 3
_NO_FEEDBACK = 3
_IN_RANGE, _IN_CONTACT, _DOWN, _UPDATE, _UP = 0x2, 0x4, 0x10000, 0x20000, 0x40000
_BARREL = 0x1  # the pen's side button: a right click
_PRESSURE = 0x1


class _POINTER_INFO(ctypes.Structure):
    _fields_ = [("pointerType", ctypes.c_uint32), ("pointerId", ctypes.c_uint32), ("frameId", ctypes.c_uint32),
                ("pointerFlags", ctypes.c_uint32), ("sourceDevice", ctypes.c_void_p), ("hwndTarget", ctypes.c_void_p),
                ("ptPixelLocation", wintypes.POINT), ("ptHimetricLocation", wintypes.POINT),
                ("ptPixelLocationRaw", wintypes.POINT), ("ptHimetricLocationRaw", wintypes.POINT),
                ("dwTime", wintypes.DWORD), ("historyCount", ctypes.c_uint32), ("InputData", ctypes.c_int32),
                ("dwKeyStates", wintypes.DWORD), ("PerformanceCount", ctypes.c_uint64), ("ButtonChangeType", ctypes.c_int32)]


class _PEN_INFO(ctypes.Structure):
    _fields_ = [("pointerInfo", _POINTER_INFO), ("penFlags", ctypes.c_uint32), ("penMask", ctypes.c_uint32),
                ("pressure", ctypes.c_uint32), ("rotation", ctypes.c_uint32), ("tiltX", ctypes.c_int32), ("tiltY", ctypes.c_int32)]


class _TOUCH_INFO(ctypes.Structure):  # only for the size of the union
    _fields_ = [("pointerInfo", _POINTER_INFO), ("touchFlags", ctypes.c_uint32), ("touchMask", ctypes.c_uint32),
                ("rcContact", wintypes.RECT), ("rcContactRaw", wintypes.RECT), ("orientation", ctypes.c_uint32),
                ("pressure", ctypes.c_uint32)]


class _EITHER(ctypes.Union):
    _fields_ = [("touch", _TOUCH_INFO), ("pen", _PEN_INFO)]


class _POINTER_TYPE_INFO(ctypes.Structure):
    _fields_ = [("type", ctypes.c_uint32), ("either", _EITHER)]


def _near(a: Point, b: Point) -> bool:
    return abs(a[0] - b[0]) <= 3 and abs(a[1] - b[1]) <= 3


class Pen:
    """The pen. `available` is False before Windows 10 1809, or when the system refuses to make one."""

    def __init__(self) -> None:
        self._user32 = ctypes.WinDLL("user32", use_last_error=True)
        self._device = None
        self._carried: tuple[Point, Point, float] | None = None  # where the person's cursor was, where the pen ended, and when
        try:
            self._user32.CreateSyntheticPointerDevice.restype = ctypes.c_void_p
            self._user32.CreateSyntheticPointerDevice.argtypes = [ctypes.c_uint32, ctypes.c_uint32, ctypes.c_uint32]
            self._user32.InjectSyntheticPointerInput.argtypes = [ctypes.c_void_p, ctypes.c_void_p, ctypes.c_uint32]
            self._device = self._user32.CreateSyntheticPointerDevice(_PEN, 1, _NO_FEEDBACK)
        except AttributeError:
            pass

    @property
    def available(self) -> bool:
        return bool(self._device)

    def _send(self, at: Point, flags: int, barrel: bool = False) -> bool:
        info = _POINTER_TYPE_INFO(type=_PEN)
        pen = info.either.pen
        pen.pointerInfo.pointerType = _PEN
        pen.pointerInfo.pointerFlags = flags
        # SM_XVIRTUALSCREEN, SM_YVIRTUALSCREEN: the desktop's corner, which the pen counts from.
        pen.pointerInfo.ptPixelLocation = wintypes.POINT(at[0] - self._user32.GetSystemMetrics(76), at[1] - self._user32.GetSystemMetrics(77))
        pen.penFlags = _BARREL if barrel else 0
        pen.penMask = _PRESSURE
        pen.pressure = 512 if flags & _IN_CONTACT else 0
        return bool(self._user32.InjectSyntheticPointerInput(self._device, ctypes.byref(info), 1))

    def _cursor(self) -> Point:
        point = wintypes.POINT()
        self._user32.GetCursorPos(ctypes.byref(point))
        return point.x, point.y

    def _home(self) -> Point:
        """Where the person has the cursor; where they had it, when the pen's last mouse messages carried it off after that."""
        now = self._cursor()
        if self._carried and time.monotonic() - self._carried[2] < 2 and _near(now, self._carried[1]):
            return self._carried[0]
        return now

    def settle(self, wait: float = 0.0) -> None:
        """Puts the cursor back when it was carried off after the last look, within `wait` seconds."""
        deadline = time.monotonic() + wait
        while self._carried and time.monotonic() - self._carried[2] < 2:
            home, last, _ = self._carried
            if (now := self._cursor()) != home and _near(now, last):
                self._user32.SetCursorPos(*home)
            if time.monotonic() >= deadline:
                return
            time.sleep(0.002)

    def _give_back(self, home: Point, last: Point, wait: float = 0.05) -> None:
        """Puts the cursor back as soon as the pen's mouse messages carried it along. A cursor the person moved meanwhile is theirs."""
        self._carried = home, last, time.monotonic()
        deadline = time.monotonic() + wait
        while True:
            now = self._cursor()
            if now != home and _near(now, last):
                self._user32.SetCursorPos(*home)
                deadline = min(deadline, time.monotonic() + 0.012)  # one more look, for a late message
            if time.monotonic() >= deadline:
                return
            time.sleep(0.001)

    def tap(self, at: Point, right: bool = False, double: bool = False) -> bool:
        if not self.available:
            return False
        home = self._home()
        done = True
        for _ in range(2 if double else 1):
            self._send(at, _IN_RANGE | _UPDATE, right)
            done = self._send(at, _IN_RANGE | _IN_CONTACT | _DOWN, right) and done
            time.sleep(0.008)
            done = self._send(at, _IN_RANGE | _UP, right) and done
        self._send(at, _UPDATE)
        self._give_back(home, at)
        return done

    def stroke(self, points: list[Point], pace: float = 0.001) -> bool:
        if not self.available or not points:
            return False
        home = self._home()
        self._send(points[0], _IN_RANGE | _UPDATE)
        if not self._send(points[0], _IN_RANGE | _IN_CONTACT | _DOWN):
            return False
        try:
            for point in points[1:]:
                self._send(point, _IN_RANGE | _IN_CONTACT | _UPDATE)
                time.sleep(pace)
        finally:
            self._send(points[-1], _IN_RANGE | _UP)
            self._send(points[-1], _UPDATE)
            self._give_back(home, points[-1])
        return True
