"""What goes on while a tool runs: T-Rex is told each step and each line a command prints the moment it happens, and it can stop the
tools at once or say that the person spoke.

Out: one line of JSON per event on the error stream (the tools' answers use the output stream). In: two named Windows events whose
names T-Rex passes in SPINO_SIGNALS. Without T-Rex around it nothing is sent and nothing listened to.
"""

from __future__ import annotations

import functools
import json
import os
import sys
import threading
from typing import Any, Callable

MARK = "\x1eSPINO "
_write = threading.Lock()
_stop, _spoke = threading.Event(), threading.Event()
on_stop: list[Callable[[], None]] = []


class Stopped(RuntimeError):
    """The person stopped Spino."""


def tell(kind: str, **data: Any) -> None:
    if not os.environ.get("SPINO_SIGNALS"):
        return
    line = MARK + json.dumps({"kind": kind, **data}, ensure_ascii=True, default=str) + "\n"
    try:
        with _write:
            sys.stderr.write(line)
            sys.stderr.flush()
    except (OSError, ValueError):
        pass


def begin() -> None:
    """A new call: what was said or stopped before it isn't about it."""
    _stop.clear()
    _spoke.clear()


def check() -> None:
    if _stop.is_set():
        raise Stopped("The person stopped this.")


def spoke() -> bool:
    """The person said something since this call began: a long one hands over at its next step."""
    return _spoke.is_set()


def stop() -> None:
    _stop.set()
    for action in on_stop:
        try:
            action()
        except Exception:  # noqa: BLE001 - one that fails must not keep the others running
            pass


def guarded(tool: Callable[..., Any]) -> Callable[..., Any]:
    @functools.wraps(tool)
    def call(*args: Any, **kwargs: Any) -> Any:
        begin()
        try:
            return tool(*args, **kwargs)
        except Stopped as exc:
            return {"ok": False, "stopped": True, "error": str(exc)}
    return call


def listen() -> None:
    """Waits for T-Rex's two signals beside everything else."""
    name = os.environ.get("SPINO_SIGNALS")
    if not name or sys.platform != "win32":
        return
    import ctypes
    from ctypes import wintypes

    kernel = ctypes.WinDLL("kernel32", use_last_error=True)
    kernel.OpenEventW.restype = wintypes.HANDLE
    kernel.OpenEventW.argtypes = [wintypes.DWORD, wintypes.BOOL, wintypes.LPCWSTR]
    kernel.WaitForMultipleObjects.argtypes = [wintypes.DWORD, ctypes.POINTER(wintypes.HANDLE), wintypes.BOOL, wintypes.DWORD]
    kernel.WaitForMultipleObjects.restype = wintypes.DWORD
    handles = (wintypes.HANDLE * 2)(*(kernel.OpenEventW(0x00100000, False, name + end) for end in ("-stop", "-spoke")))
    if not all(handles):
        return

    def wait() -> None:
        while True:
            which = kernel.WaitForMultipleObjects(2, handles, False, 0xFFFFFFFF)
            if which == 0:
                stop()
            elif which == 1:
                _spoke.set()
            else:
                return

    threading.Thread(target=wait, name="signals", daemon=True).start()
