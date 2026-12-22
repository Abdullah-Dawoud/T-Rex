"""Every app on this computer by its name: the Start menu's own list, Store apps included (Paint 3D, Calculator, WhatsApp).

Reading the list takes a second or two, so it is read in the background when Spino starts and kept in Spino's data folder; an app is
then found at once. Names are matched the way people say them: whole, partly, in Windows' language, or an English name said in
Arabic letters ("فوتوشوب"). Windows only.
"""

from __future__ import annotations

import difflib
import re
import threading
import time

from . import store
from .textnorm import normalize

_FILE = "apps-list.json"
_FRESH = 6 * 3600.0
# Entries of the Start menu that aren't apps to open: pages, help files, folders, uninstallers, and the box that runs commands.
_NOT_APPS = re.compile(r"^https?:|\.(txt|html?|chm|url|pdf|rtf|md|msc|bat|cmd|ps1|vbs|js|msi|reg|scr|hta)$|RunDialog$", re.I)
_NOT_NAMES = re.compile(r"\buninstall|\bremove\b|إزالة|الغاء تثبيت", re.I)

# Said in Arabic, listed in English.
SAID = {"بينت ثري دي": "paint 3d", "الرسام ثلاثي الابعاد": "paint 3d", "التقويم": "calendar", "النتيجه": "calendar", "البريد": "mail",
        "الخرايط": "maps", "الخريطه": "maps", "الطقس": "weather", "المتجر": "microsoft store", "الساعه": "clock", "المنبه": "clock",
        "الصور": "photos", "لوحه التحكم": "control panel", "مسجل الصوت": "voice recorder", "اداه القص": "snipping tool", "نوت": "notepad", "vs code": "visual studio code", "vscode": "visual studio code"}

_lock = threading.Lock()
_apps: list[tuple[str, str]] = []
_read_at = 0.0
_reading: threading.Thread | None = None


def _from_windows() -> list[tuple[str, str]]:
    """(name, id) of every entry of the Start menu; `shell:AppsFolder\\<id>` starts it."""
    import comtypes
    import comtypes.client

    comtypes.CoInitialize()
    try:
        items = comtypes.client.CreateObject("Shell.Application", dynamic=True).NameSpace("shell:AppsFolder").Items()
        found = []
        for i in range(items.Count):
            item = items.Item(i)
            name, identity = str(item.Name or "").strip(), str(item.Path or "")
            folder = re.match(r"^[A-Za-z]:\\", identity) and not identity.lower().endswith((".exe", ".lnk", ".appref-ms"))
            if name and identity and not folder and not _NOT_APPS.search(identity) and not _NOT_NAMES.search(name):
                found.append((name, identity))
        return found
    finally:
        comtypes.CoUninitialize()


def _refresh() -> None:
    global _apps, _read_at
    try:
        found = _from_windows()
    except Exception:  # noqa: BLE001 - without the list, programs are still found by their files
        return
    if found:
        with _lock:
            _apps, _read_at = found, time.time()
        try:
            store.write_json(_FILE, {"at": _read_at, "apps": found})
        except OSError:
            pass


def warm() -> None:
    """Loads the kept list at once and reads a new one in the background when it is old."""
    global _apps, _read_at, _reading
    if not _apps:
        kept = store.read_json(_FILE, {})
        if isinstance(kept, dict) and isinstance(kept.get("apps"), list):
            with _lock:
                _apps = [(str(a[0]), str(a[1])) for a in kept["apps"] if isinstance(a, list) and len(a) == 2]
                _read_at = float(kept.get("at") or 0)
    if (not _apps or time.time() - _read_at > _FRESH) and (_reading is None or not _reading.is_alive()):
        _reading = threading.Thread(target=_refresh, name="installed-apps", daemon=True)
        _reading.start()


def all_apps(fresh: bool = False) -> list[tuple[str, str]]:
    warm()
    if fresh or not _apps:
        if _reading is not None and _reading.is_alive():
            _reading.join(6.0)
        elif fresh and time.time() - _read_at > 20:
            _refresh()
    with _lock:
        return list(_apps)


# ── matching a said name ──

_SOUNDS = str.maketrans({"ب": "b", "پ": "b", "ت": "t", "ط": "t", "ث": "s", "س": "s", "ص": "s", "ش": "s", "ج": "g", "غ": "g", "گ": "g",
                         "چ": "g", "خ": "k", "ك": "k", "ق": "k", "د": "d", "ض": "d", "ذ": "s", "ز": "s", "ظ": "s", "ر": "r", "ف": "f",
                         "ڤ": "f", "ل": "l", "م": "m", "ن": "n"})
_ARABIC = re.compile("[\u0600-\u06ff]")


def sounds(name: str) -> str:
    """A name by its consonants only, so an English name and the same name in Arabic letters come out alike."""
    text = normalize(name)
    if _ARABIC.search(text):
        out = text.translate(_SOUNDS)
    else:
        out = text
        for letters, sound in (("ph", "f"), ("sh", "s"), ("ch", "s"), ("th", "s"), ("ck", "k"), ("x", "ks"), ("q", "k"), ("c", "k"),
                               ("p", "b"), ("v", "f"), ("j", "g"), ("z", "s")):
            out = out.replace(letters, sound)
    out = re.sub(r"[^bdfgklmnrst ]", "", out)
    return " ".join(re.sub(r"(.)\1+", r"\1", word) for word in out.split())


def _score(wanted: str, said_sounds: str, name: str) -> float:
    have = normalize(name)
    if have == wanted:
        return 100
    words, theirs = wanted.split(), re.findall(r"[^\W_]+", have)
    if have.startswith(wanted + " "):
        return 90
    if words and all(w in theirs for w in words):
        return 80
    if len(have) > 3 and f" {have} " in f" {wanted} ":
        return 70  # "google chrome browser"
    if len(wanted) >= 4 and wanted in have:
        return 60
    if said_sounds:
        spoken = sounds(name)
        if len(said_sounds) >= 2 and spoken == said_sounds:
            return 50
        if len(said_sounds) >= 2 and spoken.startswith(said_sounds + " "):
            return 48
        if len(said_sounds) >= 4 and spoken.replace(" ", "") == said_sounds.replace(" ", ""):
            return 45
    return 0


def find(name: str) -> tuple[str, str] | None:
    """The app meant by a said name: (its name, its id), or None when nothing fits well."""
    wanted = normalize(name)
    wanted = SAID.get(wanted) or SAID.get(wanted.removeprefix("ال")) or wanted
    if not wanted:
        return None
    said_sounds = sounds(wanted) if _ARABIC.search(wanted) else ""
    for fresh in (False, True):  # not in the kept list: it may have been installed since
        best = max(((_score(wanted, said_sounds, n), -len(n), n, i) for n, i in all_apps(fresh)), default=None)
        if best and best[0] > 0:
            return best[2], best[3]
    return None


def nearest(name: str, most: int = 6) -> list[str]:
    """The names that come closest, for when nothing fits."""
    names = list(dict.fromkeys(n for n, _ in all_apps()))
    wanted = normalize(name)
    arabic = bool(_ARABIC.search(wanted))
    said = sounds(wanted) if arabic else wanted
    keyed = [(difflib.SequenceMatcher(None, said, sounds(n) if arabic else normalize(n)).ratio(), n) for n in names]
    return [n for ratio, n in sorted(keyed, key=lambda k: -k[0])[:most] if ratio >= 0.4]
