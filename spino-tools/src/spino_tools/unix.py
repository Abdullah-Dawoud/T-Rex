"""Spino's hands and app launching on macOS and Linux, behind the same interfaces as Windows (apps.Platform, control.Input).

macOS: Core Graphics events for the mouse and keyboard (through ctypes, no extra package), System Events (AppleScript) for the
window in front and the open windows, `open` for apps and addresses. It needs the Accessibility permission for the app that runs
Spino, which macOS asks for once.

Linux: xdotool on X11 (mouse, keyboard, windows), with wmctrl for the window list when it is installed; on Wayland, ydotool for the
mouse and keyboard where it is set up. AT-SPI (pyatspi) gives the named controls of the window in front when it is installed.
Apps start from their .desktop entries (gtk-launch / gio), addresses with xdg-open.

Every command is a list of arguments: nothing goes through a shell.
"""
from __future__ import annotations

import os
import re
import shutil
import subprocess
import sys
import time
from pathlib import Path
from typing import Any

from .textnorm import normalize

Point = tuple[int, int]
Box = tuple[int, int, int, int]


def _run(args: list[str], timeout: float = 5.0) -> str:
    try:
        return subprocess.run(args, capture_output=True, text=True, timeout=timeout, check=False).stdout.strip()
    except (OSError, subprocess.TimeoutExpired):
        return ""


def _grab(box: Box) -> Any:
    try:
        from PIL import ImageGrab  # type: ignore[import-not-found]
        return ImageGrab.grab(bbox=box)
    except Exception:  # noqa: BLE001 - no screen, no Pillow, no permission: drawing then can't check itself, which is allowed
        return None


# ── key names ───────────────────────────────────────────────────────────
# control.py speaks in Windows key codes; each system gets them by name.

def key_name(vk: int) -> str:
    from .control import _VK
    preferred = {0x11: "ctrl", 0x12: "alt", 0x10: "shift", 0x5B: "win", 0x0D: "enter", 0x1B: "esc", 0x2E: "delete", 0xBB: "plus",
                 0xBD: "minus"}
    if vk in preferred:
        return preferred[vk]
    for name, code in _VK.items():
        if code == vk:
            return name
    raise ValueError(f"Unknown key code {vk}.")


_XDOTOOL_KEYS = {"ctrl": "ctrl", "alt": "alt", "shift": "shift", "win": "super", "enter": "Return", "esc": "Escape", "tab": "Tab",
                 "space": "space", "backspace": "BackSpace", "delete": "Delete", "insert": "Insert", "home": "Home", "end": "End",
                 "pageup": "Prior", "pagedown": "Next", "up": "Up", "down": "Down", "left": "Left", "right": "Right",
                 "printscreen": "Print", "volumeup": "XF86AudioRaiseVolume", "volumedown": "XF86AudioLowerVolume",
                 "mute": "XF86AudioMute", "playpause": "XF86AudioPlay", "next": "XF86AudioNext", "previous": "XF86AudioPrev",
                 "plus": "plus", "minus": "minus", "=": "equal", ".": "period", ",": "comma", "/": "slash"}

# macOS virtual key codes (Carbon kVK_*). Ctrl in a shortcut means Command on a Mac: ctrl+s saves there as cmd+s.
_MAC_KEYS = {"a": 0, "s": 1, "d": 2, "f": 3, "h": 4, "g": 5, "z": 6, "x": 7, "c": 8, "v": 9, "b": 11, "q": 12, "w": 13, "e": 14,
             "r": 15, "y": 16, "t": 17, "1": 18, "2": 19, "3": 20, "4": 21, "6": 22, "5": 23, "=": 24, "plus": 24, "9": 25, "7": 26,
             "minus": 27, "8": 28, "0": 29, "o": 31, "u": 32, "i": 34, "p": 35, "enter": 36, "l": 37, "j": 38, "k": 40, ",": 43,
             "/": 44, "n": 45, "m": 46, ".": 47, "tab": 48, "space": 49, "backspace": 51, "esc": 53, "ctrl": 55, "shift": 56,
             "alt": 58, "win": 59, "f1": 122, "f2": 120, "f3": 99, "f4": 118, "f5": 96, "f6": 97, "f7": 98, "f8": 100, "f9": 101,
             "f10": 109, "f11": 103, "f12": 111, "home": 115, "pageup": 116, "delete": 117, "end": 119, "pagedown": 121,
             "left": 123, "right": 124, "down": 125, "up": 126, "volumeup": 72, "volumedown": 73, "mute": 74}
_MAC_FLAGS = {55: 1 << 20, 56: 1 << 17, 58: 1 << 19, 59: 1 << 18}  # command, shift, option, control


# ── Linux ───────────────────────────────────────────────────────────────

class LinuxInput:
    """xdotool on X11; ydotool (mouse and keys only) on Wayland."""

    def __init__(self) -> None:
        self.x = shutil.which("xdotool") if os.environ.get("DISPLAY") else None
        self.y = shutil.which("ydotool") if not self.x else None
        if not self.x and not self.y:
            raise RuntimeError("Spino needs xdotool (X11) or ydotool (Wayland) to use the mouse and keyboard on Linux. "
                               "Install one with your package manager.")
        self._at: Point = (0, 0)
        self._wmctrl = shutil.which("wmctrl")

    def move(self, x: int, y: int) -> None:
        if self.x:
            _run([self.x, "mousemove", str(int(x)), str(int(y))])
        else:
            _run([self.y, "mousemove", "--absolute", "-x", str(int(x)), "-y", str(int(y))])  # type: ignore[list-item]
        self._at = (int(x), int(y))

    def button(self, which: str, down: bool) -> None:
        number = {"left": 1, "middle": 2, "right": 3}[which]
        if self.x:
            _run([self.x, "mousedown" if down else "mouseup", str(number)])
        else:
            code = {1: 0x00, 2: 0x02, 3: 0x01}[number] | (0x40 if down else 0x80)
            _run([self.y, "click", hex(code)])  # type: ignore[list-item]

    def wheel(self, clicks: int) -> None:
        if self.x:
            _run([self.x, "click", "--repeat", str(abs(clicks)), "4" if clicks > 0 else "5"])
        else:
            _run([self.y, "mousemove", "--wheel", "-x", "0", "-y", str(-clicks)])  # type: ignore[list-item]

    def key(self, vk: int, down: bool) -> None:
        name = key_name(vk)
        if self.x:
            _run([self.x, "keydown" if down else "keyup", _XDOTOOL_KEYS.get(name, name)])
        else:
            _run([self.y, "key", f"{_linux_keycode(name)}:{1 if down else 0}"])  # type: ignore[list-item]

    def type_text(self, text: str) -> None:
        if self.x:
            _run([self.x, "type", "--delay", "8", "--", text], timeout=30)
        else:
            _run([self.y, "type", "--", text], timeout=30)  # type: ignore[list-item]

    def cursor(self) -> Point:
        if not self.x:
            return self._at
        out = _run([self.x, "getmouselocation", "--shell"])
        values = dict(line.split("=", 1) for line in out.splitlines() if "=" in line)
        try:
            return int(values.get("X", 0)), int(values.get("Y", 0))
        except ValueError:
            return self._at

    def _front(self) -> str:
        """The window in front: the active one, or the one with the keyboard where the window manager doesn't say which is active."""
        if not self.x:
            return ""
        return _run([self.x, "getactivewindow"]) or _run([self.x, "getwindowfocus"])

    def foreground_box(self) -> Box | None:
        if not (window := self._front()):
            return None
        out = _run([self.x, "getwindowgeometry", "--shell", window])  # type: ignore[list-item]
        values = dict(line.split("=", 1) for line in out.splitlines() if "=" in line)
        try:
            x, y, w, h = (int(values[k]) for k in ("X", "Y", "WIDTH", "HEIGHT"))
        except (KeyError, ValueError):
            return None
        return (x, y, x + w, y + h)

    def foreground_title(self) -> str:
        return _run([self.x, "getwindowname", window]) if (window := self._front()) else ""  # type: ignore[list-item]

    def foreground_app(self) -> str:
        if not (window := self._front()):
            return ""
        pid = _run([self.x, "getwindowpid", window])  # type: ignore[list-item]
        try:
            return Path(f"/proc/{int(pid)}/comm").read_text().strip().lower()
        except (ValueError, OSError):
            return ""

    def grab(self, box: Box) -> Any:
        return _grab(box)

    def sleep(self, seconds: float) -> None:
        time.sleep(max(0.0, seconds))

    def focus(self, app: str) -> bool:
        if not self.x:
            return False
        for how in ("--class", "--name"):
            found = _run([self.x, "search", "--onlyvisible", how, app]).split()
            if found:
                _run([self.x, "windowactivate", "--sync", found[-1]], timeout=2)
                _run([self.x, "windowraise", found[-1]])
                _run([self.x, "windowfocus", "--sync", found[-1]], timeout=2)
                return True
        return False

    def windows(self, limit: int = 30) -> list[dict]:
        listed: list[dict] = []
        if self._wmctrl:
            for line in _run([self._wmctrl, "-lx"]).splitlines():
                parts = line.split(None, 4)
                if len(parts) >= 5 and parts[1] != "-1":
                    listed.append({"title": parts[4], "app": parts[2].split(".")[-1].lower(), "minimized": False})
        elif self.x:
            for wid in _run([self.x, "search", "--onlyvisible", "--name", "."]).split()[:limit]:
                title = _run([self.x, "getwindowname", wid])
                if title:
                    listed.append({"title": title, "app": "", "minimized": False})
        front = self.foreground_title()
        listed.sort(key=lambda w: w["title"] != front)
        return listed[:limit]

    def text(self, limit: int) -> str:
        """The readable text of the window in front, through AT-SPI when pyatspi is installed (empty otherwise)."""
        try:
            import pyatspi  # type: ignore[import-not-found]
        except ImportError:
            return ""
        lines: list[str] = []
        try:
            desktop = pyatspi.Registry.getDesktop(0)
            active = next((w for app in desktop for w in (app or []) if w and w.getState().contains(pyatspi.STATE_ACTIVE)), None)
            stack = [active] if active is not None else []
            deadline = time.monotonic() + 3.0
            size = 0
            while stack and size < limit and time.monotonic() < deadline:
                node = stack.pop()
                words = (node.name or "").strip()
                try:
                    shown = node.queryText()
                    words = (shown.getText(0, min(shown.characterCount, limit)) or words).strip()
                except NotImplementedError:
                    pass
                except Exception:  # noqa: BLE001 - a node without text is read by its name
                    pass
                if words and words not in lines:
                    lines.append(words)
                    size += len(words) + 1
                stack.extend(reversed([child for child in node if child is not None]))
        except Exception:  # noqa: BLE001 - the accessibility bus can go away mid-read
            pass
        return "\n".join(lines)[:limit]

    def elements(self, limit: int) -> list[dict]:
        """The named controls of the window in front, through AT-SPI when pyatspi is installed."""
        try:
            import pyatspi  # type: ignore[import-not-found]
        except ImportError:
            return []
        found: list[dict] = []
        try:
            desktop = pyatspi.Registry.getDesktop(0)
            active = None
            for app in desktop:
                for window in app or []:
                    if window and window.getState().contains(pyatspi.STATE_ACTIVE):
                        active = window
            if active is None:
                return []
            stack = [active]
            while stack and len(found) < limit:
                node = stack.pop()
                role = node.getRoleName()
                if node.name and role in {"push button", "menu item", "toggle button", "check box", "radio button", "text",
                                          "entry", "link", "page tab", "combo box", "list item"}:
                    ext = node.queryComponent().getExtents(pyatspi.DESKTOP_COORDS)
                    found.append({"id": len(found) + 1, "name": node.name[:80], "type": role.title().replace(" ", ""),
                                  "center": [ext.x + ext.width // 2, ext.y + ext.height // 2]})
                stack.extend(reversed([child for child in node if child is not None]))
        except Exception:  # noqa: BLE001 - accessibility trees from other apps can fail in many ways; then there's simply no list
            return found
        return found


def _linux_keycode(name: str) -> int:
    """Linux input event codes, for ydotool."""
    codes = {"esc": 1, "backspace": 14, "tab": 15, "enter": 28, "ctrl": 29, "shift": 42, "alt": 56, "space": 57, "win": 125,
             "up": 103, "down": 108, "left": 105, "right": 106, "delete": 111, "home": 102, "end": 107, "pageup": 104,
             "pagedown": 109, "minus": 12, "plus": 13, "=": 13, ".": 52, ",": 51, "/": 53}
    row = {c: 16 + i for i, c in enumerate("qwertyuiop")} | {c: 30 + i for i, c in enumerate("asdfghjkl")} | \
          {c: 44 + i for i, c in enumerate("zxcvbnm")} | {str(d): 2 + (d - 1) % 10 for d in range(10)}
    codes |= row | {f"f{n}": 58 + n for n in range(1, 11)} | {"f11": 87, "f12": 88}
    if name not in codes:
        raise ValueError(f"Spino can't press {name} here.")
    return codes[name]


def _desktop_entries() -> list[Path]:
    folders = [Path.home() / ".local/share/applications", Path("/usr/share/applications"), Path("/usr/local/share/applications"),
               Path("/var/lib/flatpak/exports/share/applications"), Path.home() / ".local/share/flatpak/exports/share/applications",
               Path("/var/lib/snapd/desktop/applications")]
    return [entry for folder in folders if folder.is_dir() for entry in sorted(folder.glob("*.desktop"))]


def _entry_names(entry: Path) -> list[str]:
    names = [entry.stem]
    try:
        for line in entry.read_text(errors="replace").splitlines():
            if line.startswith(("Name=", "Name[", "GenericName=", "Keywords=")):
                names.extend(part for part in line.split("=", 1)[1].split(";") if part)
            if line.startswith("NoDisplay=true"):
                return []
    except OSError:
        return []
    return names


class LinuxPlatform:
    """Apps from their .desktop entries; addresses and folders with xdg-open."""

    kind = "linux"

    def __init__(self) -> None:
        self._input: LinuxInput | None = None

    def _hands(self) -> LinuxInput:
        if self._input is None:
            self._input = LinuxInput()
        return self._input

    def start(self, target: str) -> None:
        if target.endswith(".desktop"):
            launcher = shutil.which("gtk-launch")
            command = [launcher, Path(target).stem] if launcher else ["gio", "launch", target]
        elif target.startswith(("http://", "https://")) or os.path.exists(target) and not os.access(target, os.X_OK) or os.path.isdir(target):
            command = ["xdg-open", target]
        else:
            command = [target]
        subprocess.Popen(command, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, start_new_session=True, close_fds=True)

    def start_with(self, program: str, argument: str) -> None:
        if program.endswith(".desktop"):
            launcher = shutil.which("gtk-launch")
            command = [launcher, Path(program).stem, argument] if launcher else ["gio", "launch", program, argument]
        else:
            command = [program, argument]
        subprocess.Popen(command, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, start_new_session=True, close_fds=True)

    def home(self) -> Path:
        return Path.home()

    def find_program(self, exe_or_name: str) -> str | None:
        base = exe_or_name[:-4] if exe_or_name.lower().endswith(".exe") else exe_or_name
        wanted = normalize(base)
        if not wanted:
            return None
        for entry in _desktop_entries():
            if any(wanted == normalize(name) for name in _entry_names(entry)):
                return str(entry)
        for entry in _desktop_entries():
            if any(wanted in normalize(name) for name in _entry_names(entry)):
                return str(entry)
        return shutil.which(base)

    def running(self, base_name: str) -> list[str]:
        out = _run(["pgrep", "-il", base_name])
        return sorted({line.split(None, 1)[1].lower() for line in out.splitlines() if len(line.split(None, 1)) == 2})

    def close(self, image: str, force: bool) -> tuple[bool, str]:
        result = subprocess.run(["pkill"] + (["-KILL"] if force else []) + ["-x", image], capture_output=True, text=True, check=False)
        return result.returncode == 0, (result.stdout or result.stderr).strip()

    def foreground_process(self) -> str:
        try:
            return self._hands().foreground_app()
        except RuntimeError:
            return ""

    def press_enter(self) -> None:
        hands = self._hands()
        hands.key(0x0D, True)
        hands.key(0x0D, False)

    def type_text(self, text: str) -> None:
        self._hands().type_text(text)


# ── macOS ───────────────────────────────────────────────────────────────

def _osascript(script: str, timeout: float = 5.0) -> str:
    return _run(["osascript", "-e", script], timeout)


class MacInput:
    """Core Graphics events for the mouse and keys; System Events for windows. Needs the Accessibility permission."""

    def __init__(self) -> None:
        import ctypes
        import ctypes.util

        path = ctypes.util.find_library("ApplicationServices")
        if not path:
            raise RuntimeError("Spino can't reach macOS's input services here.")
        self.ct = ctypes
        self.cg = ctypes.cdll.LoadLibrary(path)

        class CGPoint(ctypes.Structure):
            _fields_ = [("x", ctypes.c_double), ("y", ctypes.c_double)]

        self.CGPoint = CGPoint
        cg = self.cg
        cg.CGEventCreateMouseEvent.restype = ctypes.c_void_p
        cg.CGEventCreateMouseEvent.argtypes = [ctypes.c_void_p, ctypes.c_uint32, CGPoint, ctypes.c_uint32]
        cg.CGEventCreateKeyboardEvent.restype = ctypes.c_void_p
        cg.CGEventCreateKeyboardEvent.argtypes = [ctypes.c_void_p, ctypes.c_uint16, ctypes.c_bool]
        cg.CGEventCreateScrollWheelEvent.restype = ctypes.c_void_p
        cg.CGEventCreateScrollWheelEvent.argtypes = [ctypes.c_void_p, ctypes.c_uint32, ctypes.c_uint32, ctypes.c_int32]
        cg.CGEventCreate.restype = ctypes.c_void_p
        cg.CGEventCreate.argtypes = [ctypes.c_void_p]
        cg.CGEventGetLocation.restype = CGPoint
        cg.CGEventGetLocation.argtypes = [ctypes.c_void_p]
        cg.CGEventPost.argtypes = [ctypes.c_uint32, ctypes.c_void_p]
        cg.CGEventSetFlags.argtypes = [ctypes.c_void_p, ctypes.c_uint64]
        cg.CGEventKeyboardSetUnicodeString.argtypes = [ctypes.c_void_p, ctypes.c_ulong, ctypes.POINTER(ctypes.c_uint16)]
        cg.CFRelease.argtypes = [ctypes.c_void_p]
        self._held: set[str] = set()
        self._flags = 0

    def _post(self, event: int) -> None:
        if event:
            self.cg.CGEventPost(0, event)  # kCGHIDEventTap
            self.cg.CFRelease(event)

    def move(self, x: int, y: int) -> None:
        kind = 6 if "left" in self._held else 7 if "right" in self._held else 27 if "middle" in self._held else 5  # dragged / moved
        self._post(self.cg.CGEventCreateMouseEvent(None, kind, self.CGPoint(x, y), {"right": 1, "middle": 2}.get(next(iter(self._held), ""), 0)))

    def button(self, which: str, down: bool) -> None:
        kinds = {"left": (1, 2), "right": (3, 4), "middle": (25, 26)}
        x, y = self.cursor()
        (self._held.add if down else self._held.discard)(which)
        self._post(self.cg.CGEventCreateMouseEvent(None, kinds[which][0 if down else 1], self.CGPoint(x, y), {"right": 1, "middle": 2}.get(which, 0)))

    def wheel(self, clicks: int) -> None:
        self._post(self.cg.CGEventCreateScrollWheelEvent(None, 1, 1, int(clicks)))  # kCGScrollEventUnitLine

    def key(self, vk: int, down: bool) -> None:
        name = key_name(vk)
        if name not in _MAC_KEYS:
            raise ValueError(f"Spino can't press {name} on a Mac.")
        code = _MAC_KEYS[name]
        if code in _MAC_FLAGS:
            self._flags = self._flags | _MAC_FLAGS[code] if down else self._flags & ~_MAC_FLAGS[code]
        event = self.cg.CGEventCreateKeyboardEvent(None, code, down)
        if event:
            self.cg.CGEventSetFlags(event, self._flags)
        self._post(event)

    def type_text(self, text: str) -> None:
        for char in text:
            units = char.encode("utf-16-le")
            codes = (self.ct.c_uint16 * (len(units) // 2))(*[int.from_bytes(units[i:i + 2], "little") for i in range(0, len(units), 2)])
            for down in (True, False):
                event = self.cg.CGEventCreateKeyboardEvent(None, 0, down)
                self.cg.CGEventKeyboardSetUnicodeString(event, len(codes), codes)
                self._post(event)
            time.sleep(0.004)

    def cursor(self) -> Point:
        event = self.cg.CGEventCreate(None)
        point = self.cg.CGEventGetLocation(event)
        self.cg.CFRelease(event)
        return int(point.x), int(point.y)

    def foreground_box(self) -> Box | None:
        out = _osascript('tell application "System Events" to tell (first application process whose frontmost is true) to '
                         'get {position, size} of front window')
        numbers = [int(n) for n in re.findall(r"-?\d+", out)]
        if len(numbers) != 4:
            return None
        x, y, w, h = numbers
        return (x, y, x + w, y + h)

    def foreground_title(self) -> str:
        return _osascript('tell application "System Events" to tell (first application process whose frontmost is true) to '
                          'try\nget name of front window\non error\nget name\nend try')

    def foreground_app(self) -> str:
        return _osascript('tell application "System Events" to get name of first application process whose frontmost is true').lower()

    def grab(self, box: Box) -> Any:
        return _grab(box)

    def sleep(self, seconds: float) -> None:
        time.sleep(max(0.0, seconds))

    def focus(self, app: str) -> bool:
        if not re.fullmatch(r"[\w .+\-\u0600-\u06FF]{1,64}", app):
            return False
        names = _osascript('tell application "System Events" to get name of every application process whose background only is false')
        wanted = normalize(app)
        for name in [n.strip() for n in names.split(",") if n.strip()]:
            if wanted in normalize(name):
                result = subprocess.run(["open", "-a", name], capture_output=True, check=False)
                return result.returncode == 0
        return False

    def windows(self, limit: int = 30) -> list[dict]:
        out = _osascript('set out to ""\ntell application "System Events"\nrepeat with p in (every application process whose '
                         'background only is false)\nrepeat with w in (every window of p)\nset out to out & (name of p) & tab & '
                         '(name of w) & linefeed\nend repeat\nend repeat\nend tell\nreturn out', timeout=8)
        listed = []
        for line in out.splitlines():
            if "\t" in line:
                app, title = line.split("\t", 1)
                listed.append({"title": title, "app": app.lower(), "minimized": False})
        front = self.foreground_app()
        listed.sort(key=lambda w: w["app"] != front)
        return listed[:limit]

    def text(self, limit: int) -> str:
        """The readable text of the window in front (static texts and field values), through System Events."""
        out = _osascript('set out to ""\ntell application "System Events" to tell (first application process whose frontmost is true)'
                         ' to tell front window\nrepeat with e in (entire contents)\ntry\nif role of e is in {"AXStaticText", "AXTextArea",'
                         ' "AXTextField", "AXLink", "AXHeading"} then\nset v to value of e\nif v is missing value then set v to name of e\n'
                         'if v is not missing value then set out to out & v & linefeed\nend if\nend try\nend repeat\nend tell\nreturn out',
                         timeout=8)
        return out[:limit]

    def elements(self, limit: int) -> list[dict]:
        """The buttons and fields of the window in front, through System Events (slower than on Windows, but named)."""
        out = _osascript('set out to ""\ntell application "System Events" to tell (first application process whose frontmost is true)'
                         ' to tell front window\nrepeat with e in (every UI element whose role is in {"AXButton", "AXTextField",'
                         ' "AXCheckBox", "AXPopUpButton", "AXRadioButton", "AXLink", "AXMenuButton"})\ntry\nset {px, py} to position'
                         ' of e\nset {sw, sh} to size of e\nset out to out & (role of e) & tab & (name of e) & tab & (px + sw div 2)'
                         ' & tab & (py + sh div 2) & linefeed\nend try\nend repeat\nend tell\nreturn out', timeout=6)
        found = []
        for line in out.splitlines():
            parts = line.split("\t")
            if len(parts) == 4 and parts[1] and parts[1] != "missing value":
                try:
                    found.append({"id": len(found) + 1, "name": parts[1][:80], "type": parts[0].removeprefix("AX"),
                                  "center": [int(float(parts[2])), int(float(parts[3]))]})
                except ValueError:
                    continue
            if len(found) >= limit:
                break
        return found


class MacPlatform:
    """Apps from the Applications folders, opened with `open`."""

    kind = "mac"

    def __init__(self) -> None:
        self._input: MacInput | None = None

    def _hands(self) -> MacInput:
        if self._input is None:
            self._input = MacInput()
        return self._input

    def start(self, target: str) -> None:
        subprocess.Popen(["open", target], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, close_fds=True)

    def start_with(self, program: str, argument: str) -> None:
        subprocess.Popen(["open", "-a", program, argument], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, close_fds=True)

    def home(self) -> Path:
        return Path.home()

    def find_program(self, exe_or_name: str) -> str | None:
        base = exe_or_name[:-4] if exe_or_name.lower().endswith(".exe") else exe_or_name
        wanted = normalize(base)
        if not wanted:
            return None
        folders = [Path("/Applications"), Path("/System/Applications"), Path("/System/Applications/Utilities"),
                   Path("/Applications/Utilities"), Path.home() / "Applications"]
        apps = [app for folder in folders if folder.is_dir() for app in sorted(folder.glob("*.app"))]
        for app in apps:
            if normalize(app.stem) == wanted:
                return str(app)
        for app in apps:
            if wanted in normalize(app.stem):
                return str(app)
        return shutil.which(base)

    def running(self, base_name: str) -> list[str]:
        out = _run(["pgrep", "-il", base_name])
        return sorted({line.split(None, 1)[1].lower() for line in out.splitlines() if len(line.split(None, 1)) == 2})

    def close(self, image: str, force: bool) -> tuple[bool, str]:
        if force:
            result = subprocess.run(["pkill", "-KILL", "-ix", image], capture_output=True, text=True, check=False)
            return result.returncode == 0, (result.stdout or result.stderr).strip()
        if not re.fullmatch(r"[\w .+\-]{1,64}", image):
            return False, "That isn't an app name."
        out = subprocess.run(["osascript", "-e", f'quit app "{image}"'], capture_output=True, text=True, check=False)
        return out.returncode == 0, (out.stdout or out.stderr).strip()

    def foreground_process(self) -> str:
        try:
            return self._hands().foreground_app()
        except RuntimeError:
            return ""

    def press_enter(self) -> None:
        hands = self._hands()
        hands.key(0x0D, True)
        hands.key(0x0D, False)

    def type_text(self, text: str) -> None:
        self._hands().type_text(text)


def platform_for_this_system() -> Any:
    if sys.platform == "darwin":
        return MacPlatform()
    if sys.platform.startswith("linux"):
        return LinuxPlatform()
    return None


def input_for_this_system() -> Any:
    if sys.platform == "darwin":
        return MacInput()
    if sys.platform.startswith("linux"):
        return LinuxInput()
    raise RuntimeError("Spino can't use the mouse and keyboard on this system.")
