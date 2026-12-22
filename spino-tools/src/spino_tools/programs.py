"""Programs that are on the disk but not in the Start menu (a portable app, one unpacked from a zip, one another app brought along),
by the name of their file. The likely folders are read in the background once a day and the list is kept, so finding one is instant.
"""

from __future__ import annotations

import os
import re
import sys
import threading
import time
from collections import deque
from pathlib import Path

from . import installed, store
from .textnorm import normalize

_FILE = "programs-list.json"
_FRESH = 24 * 3600.0
MAX_DEPTH, MAX_FOLDERS, MAX_SECONDS = 7, 60_000, 60.0
# Folders that hold parts of programs, not programs; and files that aren't the app itself.
_SKIP = re.compile(r"^(\..*|\$.*|node_modules|site-packages|__pycache__|temp|tmp|cache|caches|packages|package cache|windows|programdata|"
                   r"system volume information|recovery|windowsapps|common files|obj|venv|onedrivetemp|installer|crashpad|scripts)$", re.I)
_NOT_APPS = re.compile(r"unins|setup|install|updat|crash|helper|report|service|redist|vc_?redist|elevat|_proxy|broker|agent\d*$|cli$", re.I)

_lock = threading.Lock()
_paths: list[str] = []
_read_at = 0.0
_reading: threading.Thread | None = None


def _roots() -> list[Path]:
    env, home = os.environ, Path(os.environ.get("USERPROFILE") or Path.home())
    local = Path(env.get("LOCALAPPDATA") or home / "AppData" / "Local")
    roots = [Path(env[name]) for name in ("ProgramFiles", "ProgramFiles(x86)") if env.get(name)]
    roots += [local / "Programs", home / "Desktop", home / "Downloads", home / "Documents", home / "OneDrive", local]
    try:  # C:\Tools, C:\Games, another drive's folders
        import string

        for letter in string.ascii_uppercase:
            drive = Path(f"{letter}:\\")
            if letter not in "AB" and drive.exists():
                roots += [Path(e.path) for e in os.scandir(drive) if e.is_dir(follow_symlinks=False) and not _SKIP.match(e.name)
                          and e.name.lower() not in ("users", "program files", "program files (x86)")]
    except OSError:
        pass
    return roots


def scan(roots: list[Path] | None = None) -> list[str]:
    """The program files under the likely folders, nearest first."""
    queue, seen, found, until = deque((str(r), 0) for r in (roots if roots is not None else _roots())), set(), [], time.monotonic() + MAX_SECONDS
    while queue and len(seen) < MAX_FOLDERS and time.monotonic() < until:
        folder, depth = queue.popleft()
        if folder.lower() in seen:
            continue
        seen.add(folder.lower())
        try:
            with os.scandir(folder) as entries:
                for entry in entries:
                    if entry.name.lower().endswith(".exe"):
                        if not _NOT_APPS.search(entry.name[:-4]):
                            found.append(entry.path)
                    elif depth < MAX_DEPTH and not _SKIP.match(entry.name) and entry.is_dir(follow_symlinks=False):
                        queue.append((entry.path, depth + 1))
        except OSError:
            continue
        time.sleep(0)  # never in the way of what Spino is doing
    return found


def _refresh() -> None:
    global _paths, _read_at
    found = scan()
    with _lock:
        _paths, _read_at = found, time.time()
    try:
        store.write_json(_FILE, {"at": _read_at, "paths": found})
    except OSError:
        pass


def warm(force: bool = False) -> None:
    global _paths, _read_at, _reading
    if not _paths:
        kept = store.read_json(_FILE, {})
        if isinstance(kept, dict) and isinstance(kept.get("paths"), list):
            with _lock:
                _paths, _read_at = [str(p) for p in kept["paths"]], float(kept.get("at") or 0)
    old = time.time() - _read_at > (60 if force else _FRESH)
    if sys.platform == "win32" and (not _paths or old) and (_reading is None or not _reading.is_alive()):
        _reading = threading.Thread(target=_refresh, name="programs", daemon=True)
        _reading.start()


def _best(name: str) -> str | None:
    wanted = normalize(name)
    wanted = installed.SAID.get(wanted) or wanted
    if len(wanted) < 2:
        return None
    said = installed.sounds(wanted) if installed._ARABIC.search(wanted) else ""
    with _lock:
        paths = list(_paths)
    scored = []
    for path in paths:
        stem = os.path.basename(path)[:-4]
        score = max(installed._score(wanted, said, stem), installed._score(wanted, said, re.sub(r"[-_. ]?(x?64|x86|win\w*|[\d.]+)$", "", stem, flags=re.I)))
        if score in (45, 48, 50) or score >= 70:
            scored.append((score, -path.count("\\"), path))
    # The surest name first, then the newest version of it (its folder says it), then the shortest way to it.
    return next((p for _, _, p in sorted(scored, key=lambda s: (s[0], _version(s[2]), s[1]), reverse=True) if os.path.isfile(p)), None)


def _version(path: str) -> tuple[int, ...]:
    numbers = re.findall(r"\d+(?:\.\d+)+", path)
    return tuple(int(n) for n in numbers[-1].split(".")) if numbers else ()


def find(name: str) -> str | None:
    """The program file of an app by its said name, or None."""
    warm()
    if (path := _best(name)) is not None:
        return path
    warm(force=True)  # new since the list was made
    if _reading is not None:
        until = time.monotonic() + 12
        while _reading.is_alive() and time.monotonic() < until:
            time.sleep(0.05)
    return _best(name)
