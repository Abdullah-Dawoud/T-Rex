"""Where Spino keeps the person's data, and safe JSON reads and writes.

Personal data (contacts, planner, routines) lives in the person's app-data folder,
never in the source tree, so it cannot be committed by accident:

- Windows: %APPDATA%\\Trex\\Spino (an existing Turbino\\Spino from an earlier build is kept in use)
- elsewhere: $XDG_DATA_HOME/trex/spino (default ~/.local/share/trex/spino)

SPINO_DATA_DIR overrides the folder (tests use it).
"""

from __future__ import annotations

import json
import os
import sys
import tempfile
import threading
from pathlib import Path
from typing import Any

_lock = threading.RLock()


def data_dir() -> Path:
    override = os.environ.get("SPINO_DATA_DIR")
    if override:
        base = Path(override)
    else:
        if sys.platform == "win32":
            root = Path(os.environ.get("APPDATA") or Path.home() / "AppData" / "Roaming")
            base, earlier = root / "Trex" / "Spino", root / "Turbino" / "Spino"
        else:
            root = Path(os.environ.get("XDG_DATA_HOME") or Path.home() / ".local" / "share")
            base, earlier = root / "trex" / "spino", root / "turbino" / "spino"
        # The folder an earlier build used stays in use until the new one exists, so nothing the person saved is lost
        # (T-Rex picks the same way).
        if not base.exists() and earlier.is_dir():
            base = earlier
    base.mkdir(parents=True, exist_ok=True)
    return base


def read_json(name: str, default: Any) -> Any:
    path = data_dir() / name
    with _lock:
        if not path.exists():
            return default
        try:
            with path.open("r", encoding="utf-8") as handle:
                return json.load(handle)
        except (OSError, json.JSONDecodeError):
            # A damaged file is left in place for the person to inspect; callers get the default.
            return default


def write_json(name: str, value: Any) -> None:
    folder = data_dir()
    path = folder / name
    with _lock:
        fd, temp = tempfile.mkstemp(prefix=name + ".", suffix=".tmp", dir=folder)
        try:
            with os.fdopen(fd, "w", encoding="utf-8") as handle:
                json.dump(value, handle, indent=2, ensure_ascii=False)
            os.replace(temp, path)
        except BaseException:
            if os.path.exists(temp):
                os.unlink(temp)
            raise


_by_hand: tuple[float, bool] = (-1.0, False)


def by_hand() -> bool:
    """Whether the person chose to watch Spino work with its pointer and the keyboard, instead of the quickest way behind the scenes.
    T-Rex writes it (work-style.json) the moment the setting changes."""
    global _by_hand
    path = data_dir() / "work-style.json"
    try:
        changed = path.stat().st_mtime
    except OSError:
        return False
    if changed != _by_hand[0]:
        kept = read_json(path.name, {})
        _by_hand = changed, isinstance(kept, dict) and kept.get("by_hand") is True
    return _by_hand[1]
