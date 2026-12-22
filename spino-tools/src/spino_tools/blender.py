"""Blender, live: Spino starts it with a small helper of its own (blender_bridge.py) and sends it Python, which the helper runs in the
open window one statement at a time, so the person watches the model come together. Code goes through a folder in Spino's own data;
no port is opened.
"""

from __future__ import annotations

import json
import os
import re
import subprocess
import time
import uuid
from pathlib import Path

from . import live, programs, store
from .textnorm import normalize

# The code is for Blender's own work. Files, programs and the internet go through run_command, which asks the person where it must.
_ELSEWHERE = re.compile(r"\b(subprocess|shutil|ctypes|socket|urllib|requests|winreg|importlib|__import__|webbrowser)\b"
                        r"|\bos\s*\.\s*(system|popen|remove|unlink|rmdir|removedirs|rename|replace|startfile|exec\w*|spawn\w*|kill)\b|\.unlink\(|\.rmdir\(")
NAMES = {"blender", "بلندر", "البلندر", "بليندر", "البليندر"}
START_SECONDS, RUN_SECONDS = 60.0, 90.0


def is_blender(name: str) -> bool:
    return normalize(name) in {normalize(n) for n in NAMES}


def program() -> str | None:
    return programs.find("blender")


def _box() -> Path:
    box = store.data_dir() / "blender"
    box.mkdir(parents=True, exist_ok=True)
    return box


def connected() -> bool:
    """Whether a Blender with the helper is open: the helper touches its file twice a second (a long step may hold it up)."""
    try:
        ready = _box() / "ready"
        pid = int(ready.read_text() or 0)
        return time.time() - ready.stat().st_mtime < 3 or _runs(pid)
    except (OSError, ValueError):
        return False


def _runs(pid: int) -> bool:
    if os.name != "nt" or pid <= 0:
        return False
    import ctypes

    kernel = ctypes.WinDLL("kernel32")
    kernel.OpenProcess.restype = ctypes.c_void_p
    handle = kernel.OpenProcess(0x1000, False, pid)
    if not handle:
        return False
    code, size, name = ctypes.c_ulong(), ctypes.c_ulong(1024), ctypes.create_unicode_buffer(1024)
    kernel.GetExitCodeProcess(ctypes.c_void_p(handle), ctypes.byref(code))
    kernel.QueryFullProcessImageNameW(ctypes.c_void_p(handle), 0, name, ctypes.byref(size))
    kernel.CloseHandle(ctypes.c_void_p(handle))
    return code.value == 259 and "blender" in name.value.lower()


def start(path: str) -> None:
    box = _box()
    for old in box.iterdir():
        old.unlink(missing_ok=True)
    environment = {**os.environ, "SPINO_BLENDER_BOX": str(box)}
    for name in ("PYTHONPATH", "PYTHONHOME", "SPINO_SIGNALS"):  # Blender has a Python of its own
        environment.pop(name, None)
    subprocess.Popen([path, "--python", str(Path(__file__).with_name("blender_bridge.py"))], env=environment, cwd=str(Path.home()),
                     stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, close_fds=True,
                     creationflags=getattr(subprocess, "DETACHED_PROCESS", 0) | getattr(subprocess, "CREATE_NEW_PROCESS_GROUP", 0))


def run(code: str) -> dict:
    """Runs Python in the connected Blender and says what came of it."""
    if not (code or "").strip():
        raise ValueError("Give the Python to run.")
    if _ELSEWHERE.search(code):
        raise ValueError("blender_python is for Blender's own work; files, programs and the internet go through run_command.")
    box, until = _box(), time.monotonic() + START_SECONDS
    while not (box / "ready").exists():
        live.check()
        if time.monotonic() > until:
            return {"ok": False, "error": "Blender didn't get ready in time."}
        time.sleep(0.05)
    name = uuid.uuid4().hex[:12]
    (box / f"{name}.tmp").write_text(code, encoding="utf-8")
    os.replace(box / f"{name}.tmp", box / f"{name}.run")
    answer, until = box / f"{name}.done", time.monotonic() + RUN_SECONDS
    try:
        while not answer.exists():
            live.check()
            if not connected():
                return {"ok": False, "error": "Blender was closed."}
            if time.monotonic() > until:
                return {"ok": True, "still_running": True, "note": "Blender is still working on it; the next code runs after it."}
            time.sleep(0.02)
    except live.Stopped:
        (box / "stop").write_text("")
        raise
    for _ in range(20):
        try:
            result = json.loads(answer.read_text(encoding="utf-8"))
            answer.unlink(missing_ok=True)
            return result
        except (OSError, ValueError):
            time.sleep(0.02)
    return {"ok": False, "error": "Blender's answer couldn't be read."}
