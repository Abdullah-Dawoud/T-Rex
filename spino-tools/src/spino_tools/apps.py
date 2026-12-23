"""Open and close apps, folders and web pages on Windows.

Safety rules (fixes over the graduation project's open_program / close_program):
- Only an app *name* is accepted: no paths, no command-line arguments, no shell characters.
  The old tool split "name args" and started it, which let a model run any command.
- Scripts and installers (.bat, .cmd, .ps1, .vbs, .js, .msi, ...) are never started.
- URI schemes are limited to a short allowlist (whatsapp, spotify, ms-settings, ...).
- Web pages must be http or https.
- Closing is graceful by default (the app may ask to save); force-closing is a separate
  tool that clients must treat as destructive. System processes are never closed.
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
import time
from pathlib import Path
from typing import Any, Callable, Protocol
from urllib.parse import urlparse

from . import blender, live, store
from .textnorm import normalize

# Spoken names, Arabic and English, to the program Windows knows.
KNOWN_APPS: dict[str, str] = {
    "notepad": "notepad.exe", "المفكره": "notepad.exe", "نوت باد": "notepad.exe",
    "calculator": "calc.exe", "الاله الحاسبه": "calc.exe", "الحاسبه": "calc.exe",
    "chrome": "chrome.exe", "google chrome": "chrome.exe", "كروم": "chrome.exe", "جوجل كروم": "chrome.exe",
    "edge": "msedge.exe", "microsoft edge": "msedge.exe", "ايدج": "msedge.exe",
    "explorer": "explorer.exe", "file explorer": "explorer.exe", "مستكشف الملفات": "explorer.exe",
    "word": "winword.exe", "وورد": "winword.exe",
    "excel": "excel.exe", "اكسل": "excel.exe",
    "powerpoint": "powerpnt.exe", "باور بوينت": "powerpnt.exe",
    "paint": "mspaint.exe", "الرسام": "mspaint.exe", "بينت": "mspaint.exe",
    "task manager": "taskmgr.exe", "مدير المهام": "taskmgr.exe",
}

# Apps that open through their own URI scheme (Store apps such as WhatsApp have no fixed .exe path).
URI_APPS: dict[str, str] = {
    "whatsapp": "whatsapp:", "واتساب": "whatsapp:", "واتس": "whatsapp:",
    "spotify": "spotify:", "سبوتيفاي": "spotify:",
    "settings": "ms-settings:", "الاعدادات": "ms-settings:",
    "camera": "microsoft.windows.camera:", "الكاميرا": "microsoft.windows.camera:",
}

# The process each URI app runs as, for closing it.
URI_PROCESSES: dict[str, str] = {"whatsapp:": "whatsapp", "spotify:": "spotify", "ms-settings:": "systemsettings",
                                 "microsoft.windows.camera:": "windowscamera"}

# Programs whose windows belong to a process of another name.
PROCESSES: dict[str, tuple[str, ...]] = {"calc": ("calculator", "calculatorapp", "win32calc"), "whatsapp": ("whatsapp.root",),
                                         "taskmgr": ("taskmgr",)}

KNOWN_FOLDERS: dict[str, str] = {
    "desktop": "Desktop", "سطح المكتب": "Desktop", "الديسكتوب": "Desktop", "ديسكتوب": "Desktop",
    "downloads": "Downloads", "التنزيلات": "Downloads", "الداونلود": "Downloads",
    "documents": "Documents", "المستندات": "Documents",
    "pictures": "Pictures", "الصور": "Pictures",
    "videos": "Videos", "الفيديوهات": "Videos",
    "music": "Music", "الموسيقي": "Music",
}

BLOCKED_EXTENSIONS = {".bat", ".cmd", ".ps1", ".psm1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh", ".msi", ".msp",
                      ".scr", ".com", ".pif", ".hta", ".reg", ".cpl", ".jar"}

CRITICAL_PROCESSES = {"explorer.exe", "svchost.exe", "csrss.exe", "winlogon.exe", "smss.exe", "services.exe", "lsass.exe",
                      "system", "system idle process", "registry", "wininit.exe", "lsm.exe", "spoolsv.exe", "dwm.exe",
                      "conhost.exe", "taskhostw.exe", "sihost.exe", "fontdrvhost.exe", "taskmgr.exe", "msmpeng.exe"}

# Set by control.py: told that Spino itself has just typed something; and asked before a paste for what waits until it was taken.
sent: Callable[[], None] | None = None
taking: Callable[[], Callable[[], Any]] | None = None

_SAFE_NAME = re.compile(r"^[\w .+\-\u0600-\u06FF]{1,64}$")


class Platform(Protocol):
    def start(self, target: str) -> None: ...
    def find_program(self, exe_or_name: str) -> str | None: ...
    def running(self, base_name: str) -> list[str]: ...
    def close(self, image: str, force: bool) -> tuple[bool, str]: ...
    def home(self) -> Path: ...
    def foreground_process(self) -> str: ...
    def press_enter(self) -> None: ...
    def type_text(self, text: str) -> None: ...

    def start_with(self, program: str, argument: str) -> None: ...


class WindowsPlatform:
    """The real Windows calls. Not used on other systems."""

    def start(self, target: str) -> None:
        os.startfile(target)  # type: ignore[attr-defined]  # no shell, no arguments

    def start_with(self, program: str, argument: str) -> None:
        # One argument, passed as a list: no shell reads it. A running browser hands it to its open window as a new tab.
        subprocess.Popen([program, argument], creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0), close_fds=True)

    def home(self) -> Path:
        return Path(os.environ.get("USERPROFILE") or Path.home())

    def find_program(self, exe_or_name: str) -> str | None:
        """What starts an app: its entry in the Start menu (Store apps too), else its program file."""
        from . import installed

        base = exe_or_name[:-4] if exe_or_name.lower().endswith(".exe") else exe_or_name
        found = installed.find(base)
        if found:
            return found[1] if "://" in found[1] else "shell:AppsFolder\\" + found[1]
        from . import programs

        return self.find_exe(base + ".exe") or programs.find(base)

    def nearest(self, name: str) -> list[str]:
        from . import installed

        return installed.nearest(name)

    def find_exe(self, exe: str) -> str | None:
        """The program file itself, for starting it with an address. Never a shortcut: Windows can't run a .lnk as a program
        ("not a valid Win32 application"), which is what every page opened in a named browser failed on."""
        import shutil
        import winreg  # type: ignore[import-not-found]

        roots = (winreg.HKEY_CURRENT_USER, winreg.HKEY_LOCAL_MACHINE)

        def value(root: int, key: str) -> str:
            try:
                with winreg.OpenKey(root, key) as opened:
                    return str(winreg.QueryValueEx(opened, "")[0] or "")
            except OSError:
                return ""

        def program(text: str) -> str | None:
            text = os.path.expandvars(text.strip())
            path = text.split('"')[1] if text.startswith('"') and text.count('"') > 1 else text
            return path if path.lower().endswith(".exe") and os.path.isfile(path) else None

        for root in roots:
            if path := program(value(root, r"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths" + "\\" + exe)):
                return path
        if (on_path := shutil.which(exe)) and on_path.lower().endswith(".exe"):
            return on_path
        for root in roots:  # browsers register themselves here
            try:
                with winreg.OpenKey(root, r"SOFTWARE\Clients\StartMenuInternet") as clients:
                    for i in range(winreg.QueryInfoKey(clients)[0]):
                        path = program(value(clients, winreg.EnumKey(clients, i) + r"\shell\open\command"))
                        if path and Path(path).name.lower() in (exe.lower(), "launcher.exe" if exe.lower() == "opera.exe" else ""):
                            return path
            except OSError:
                continue
        alias = Path(os.environ.get("LOCALAPPDATA", "")) / "Microsoft" / "WindowsApps" / exe
        return str(alias) if os.environ.get("LOCALAPPDATA") and alias.exists() else None

    def running(self, base_name: str) -> list[str]:
        output = subprocess.run(["tasklist", "/FO", "CSV", "/NH"], capture_output=True, text=True,
                                creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0), check=False).stdout
        wanted = base_name.lower()
        found = set()
        for line in output.splitlines():
            image = line.split('","')[0].strip('"').lower() if line else ""
            stem = image[:-4] if image.endswith(".exe") else image
            if stem == wanted or stem.startswith(wanted + ".") or stem.startswith(wanted + "-"):
                found.add(image)
        return sorted(found)

    def foreground_process(self) -> str:
        """The program name (like 'whatsapp.exe') of the window that has the keyboard."""
        import ctypes
        from ctypes import wintypes

        user32, kernel32 = ctypes.windll.user32, ctypes.windll.kernel32  # type: ignore[attr-defined]
        pid = wintypes.DWORD()
        user32.GetWindowThreadProcessId(user32.GetForegroundWindow(), ctypes.byref(pid))
        handle = kernel32.OpenProcess(0x1000, False, pid.value)  # PROCESS_QUERY_LIMITED_INFORMATION
        if not handle:
            return ""
        try:
            size = wintypes.DWORD(1024)
            buffer = ctypes.create_unicode_buffer(size.value)
            if not kernel32.QueryFullProcessImageNameW(handle, 0, buffer, ctypes.byref(size)):
                return ""
            return Path(buffer.value).name.lower()
        finally:
            kernel32.CloseHandle(handle)

    def _send(self, inputs: list) -> None:
        import ctypes

        array = (_INPUT * len(inputs))(*inputs)
        ctypes.windll.user32.SendInput(len(inputs), array, ctypes.sizeof(_INPUT))  # type: ignore[attr-defined]
        if sent is not None:
            sent()

    def press_enter(self) -> None:
        self._send([_key(0x0D, 0, False), _key(0x0D, 0, True)])

    def type_text(self, text: str) -> None:
        # Long text is pasted (one Ctrl+V instead of thousands of key presses), and the person's clipboard is put back afterwards.
        if len(text) > 300 and self._paste(text):
            return
        events = []
        raw = text.encode("utf-16-le")
        codes = [int.from_bytes(raw[i:i + 2], "little") for i in range(0, len(raw), 2)]
        for code in codes:
            events += [_key(0, code, False, unicode=True), _key(0, code, True, unicode=True)]
        self._send(events)

    def _paste(self, text: str, until: Callable[[], Any] | None = None) -> bool:
        """Pastes text; the person's clipboard comes back once `until` (or a look at the window) says it was taken. False only when nothing
        was pasted: after the keys are sent it is never typed as well."""
        from . import clipboard

        pasted = False
        try:
            with clipboard.lent(clipboard.text_formats(text)):
                until = until or (taking() if taking is not None else lambda: time.sleep(0.25))
                self._send([_key(0x11, 0, False), _key(0x56, 0, False), _key(0x56, 0, True), _key(0x11, 0, True)])  # Ctrl+V
                pasted = True
                try:
                    until()
                except (RuntimeError, OSError):  # stopped, or it can't be seen: the window still gets a moment to take it
                    time.sleep(0.25)
                    live.check()
        except RuntimeError as exc:
            if isinstance(exc, live.Stopped):
                raise
        return pasted

    def close(self, image: str, force: bool) -> tuple[bool, str]:
        command = ["taskkill", "/IM", image] + (["/F"] if force else [])
        result = subprocess.run(command, capture_output=True, text=True,
                                creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0), check=False)
        return result.returncode == 0, (result.stdout or result.stderr).strip()


if sys.platform == "win32":
    import ctypes as _ctypes
    from ctypes import wintypes as _wintypes

    class _KEYBDINPUT(_ctypes.Structure):
        _fields_ = [("wVk", _wintypes.WORD), ("wScan", _wintypes.WORD), ("dwFlags", _wintypes.DWORD),
                    ("time", _wintypes.DWORD), ("dwExtraInfo", _ctypes.c_size_t)]

    class _MOUSEINPUT(_ctypes.Structure):
        _fields_ = [("dx", _wintypes.LONG), ("dy", _wintypes.LONG), ("mouseData", _wintypes.DWORD),
                    ("dwFlags", _wintypes.DWORD), ("time", _wintypes.DWORD), ("dwExtraInfo", _ctypes.c_size_t)]

    class _UNION(_ctypes.Union):
        _fields_ = [("ki", _KEYBDINPUT), ("mi", _MOUSEINPUT)]

    class _INPUT(_ctypes.Structure):
        _fields_ = [("type", _wintypes.DWORD), ("u", _UNION)]

    def _key(vk: int, scan: int, up: bool, unicode: bool = False) -> "_INPUT":
        flags = (0x0004 if unicode else 0) | (0x0002 if up else 0)  # KEYEVENTF_UNICODE, KEYEVENTF_KEYUP
        event = _INPUT(type=1)  # INPUT_KEYBOARD
        event.u.ki = _KEYBDINPUT(wVk=vk, wScan=scan, dwFlags=flags, time=0, dwExtraInfo=0)
        return event

def _this_system() -> Platform | None:
    if sys.platform == "win32":
        return WindowsPlatform()
    from . import unix
    return unix.platform_for_this_system()


platform: Platform | None = _this_system()

# Critical system processes on macOS and Linux too: never closed.
CRITICAL_PROCESSES |= {"finder", "dock", "systemuiserver", "windowserver", "loginwindow", "launchd", "kernel_task", "systemd",
                       "init", "xorg", "xwayland", "gnome-shell", "plasmashell", "kwin_x11", "kwin_wayland", "dbus-daemon"}


def _need_platform() -> Platform:
    if platform is None:
        raise RuntimeError("Opening and closing apps works on Windows only.")
    return platform


def _clean_name(name: str) -> str:
    name = (name or "").strip()
    if (not _SAFE_NAME.fullmatch(name) or "/" in name or "\\" in name or ".." in name
            or any(part.startswith("-") for part in name.split())):
        raise ValueError("Give the app's name only, like 'chrome' or 'واتساب', with no path, arguments or symbols.")
    return name


def app_key(name: str) -> str:
    """The spoken name, normalized, with a leading "ال" or "the" dropped when that is how the app is known ("البينت")."""
    key = normalize(name)
    # "برنامج الرسام", "the paint app", "chrome browser": the word for "app" around the name isn't part of it.
    if key.startswith("the ") and key not in KNOWN_APPS: key = key[4:].strip()
    for word in ("برنامج ", "تطبيق ", "ابلكيشن ", "app ", "the app ", "program "):
        if key.startswith(word) and len(key) > len(word): key = key[len(word):].strip()
    for word in (" app", " program", " browser", " برنامج", " تطبيق"):
        if key.endswith(word) and len(key) > len(word) and key[:-len(word)].strip() in KNOWN_APPS: key = key[:-len(word)].strip()
    for article in ("ال", "the "):
        bare = key[len(article):].strip()
        if key.startswith(article) and key not in KNOWN_APPS and key not in URI_APPS and (bare in KNOWN_APPS or bare in URI_APPS):
            return bare
    return key


def open_app(name: str) -> dict:
    plat = _need_platform()
    name = _clean_name(name)
    key = app_key(name)
    if key not in KNOWN_APPS and key not in URI_APPS and ("ال" + key in KNOWN_APPS or "ال" + key in URI_APPS):
        key = "ال" + key
    if key in URI_APPS:
        plat.start(URI_APPS[key])
        return {"ok": True, "opened": name, "via": "uri"}
    # Started with Spino's helper in it, so Spino can build in it live. The one in the Start menu can't be given anything to start with.
    if isinstance(plat, WindowsPlatform) and blender.is_blender(name) and (path := blender.program()):
        blender.start(path)
        return {"ok": True, "opened": "blender", "via": "program", "next": ("By hand, as the person chose: press_keys f3, type_text the command (Add Cube, Shade Smooth), press_keys enter; then "
                         "\"g x 2 enter\" moves, \"s 1.5 enter\" scales, \"r z 45 enter\" turns it. Many of these in one do_steps."
                         if store.by_hand() else "Work in it with blender_python.")}
    known = KNOWN_APPS.get(key)
    if getattr(plat, "kind", "windows") == "windows":
        target = known or plat.find_program(name)
        allowed = {".exe", ".lnk"}
    else:
        # Windows program names in the table mean nothing here: the app is looked up by the name said, then by the program's.
        target = plat.find_program(key) or plat.find_program(name) or (known and plat.find_program(Path(known).stem))
        allowed = {".app", ".desktop"}
    if not target:
        near = getattr(plat, "nearest", None)
        nearest = near(name) if near is not None else []
        return {"ok": False, "error": f"Couldn't find an app called '{name}' on this computer.",
                **({"nearest": nearest, "retry": "open one of nearest if it is the one meant"} if nearest else {})}
    suffix = "" if target.lower().startswith(("shell:appsfolder\\", "steam:")) else Path(target).suffix.lower()
    if suffix in BLOCKED_EXTENSIONS or (suffix and suffix not in allowed):
        return {"ok": False, "error": f"'{name}' points to a {suffix} file, which Spino doesn't start."}
    plat.start(target)
    return {"ok": True, "opened": name, "via": "program"}


def open_folder(name: str) -> dict:
    plat = _need_platform()
    folder = KNOWN_FOLDERS.get(normalize(_clean_name(name)))
    if not folder:
        return {"ok": False, "error": "Spino opens these folders: " + ", ".join(sorted({v for v in KNOWN_FOLDERS.values()}))}
    path = plat.home() / folder
    plat.start(str(path))
    return {"ok": True, "opened": folder}


def open_url(url: str) -> dict:
    plat = _need_platform()
    parsed = urlparse((url or "").strip())
    if re.fullmatch(r"ms-settings:[a-z0-9-]*", (url or "").strip()):  # a page of Windows Settings
        plat.start(url.strip())
        return {"ok": True, "opened": url.strip()}
    if parsed.scheme not in {"http", "https"} or not parsed.netloc or any(c in url for c in "\r\n\t "):
        return {"ok": False, "error": "Only http and https web addresses can be opened."}
    plat.start(url.strip())
    return {"ok": True, "opened": url.strip()}


BROWSERS = {"chrome": "chrome.exe", "كروم": "chrome.exe", "google chrome": "chrome.exe", "جوجل كروم": "chrome.exe",
            "edge": "msedge.exe", "ايدج": "msedge.exe", "microsoft edge": "msedge.exe", "firefox": "firefox.exe", "فايرفوكس": "firefox.exe",
            "brave": "brave.exe", "بريف": "brave.exe", "opera": "opera.exe", "اوبرا": "opera.exe", "vivaldi": "vivaldi.exe"}


def open_url_in(url: str, browser: str) -> dict:
    """Opens a web address in the named browser. A browser that is already open gets a new tab in its window, not a second copy."""
    plat = _need_platform()
    parsed = urlparse((url or "").strip())
    if parsed.scheme not in {"http", "https"} or not parsed.netloc or any(c in url for c in "\r\n\t "):
        return {"ok": False, "error": "Only http and https web addresses can be opened."}
    exe = BROWSERS.get(normalize(browser or ""))
    program = getattr(plat, "find_exe", plat.find_program)(exe) if exe else None
    if not program:
        result = open_url(url)
        return {**result, "note": f"'{browser}' wasn't found, so it opened in the default browser."} if result.get("ok") else result
    plat.start_with(program, url.strip())
    return {"ok": True, "opened": url.strip(), "browser": exe[:-4]}


def _image_for(name: str) -> str:
    key = app_key(name)
    exe = KNOWN_APPS.get(key)
    if exe:
        return exe[:-4]
    if key in URI_APPS:
        return URI_PROCESSES[URI_APPS[key]]
    return name[:-4] if name.lower().endswith(".exe") else name


def close_app(name: str, force: bool = False) -> dict:
    plat = _need_platform()
    base = _image_for(_clean_name(name))
    images = plat.running(base)
    if not images:
        return {"ok": False, "error": f"'{name}' isn't running."}
    closed, refused, failed = [], [], []
    for image in images:
        if image.lower() in CRITICAL_PROCESSES:
            refused.append(image)
            continue
        ok, message = plat.close(image, force)
        (closed if ok else failed).append(image if ok else f"{image}: {message}")
    result = {"ok": bool(closed), "closed": closed, "forced": force}
    if refused:
        result["refused_system_processes"] = refused
    if failed:
        result["failed"] = failed
    return result


def paste_text(text: str, until: Callable[[], Any] | None = None) -> bool:
    """Puts text in the field with the keyboard in one go, the person's clipboard kept. False where the system can't. until: waits for the
    field to hold it."""
    paste = getattr(_need_platform(), "_paste", None)
    return bool(paste is not None and paste(text, until))


def type_text(text: str) -> dict:
    """Types text into the window that has the keyboard, as if typed on the keyboard."""
    plat = _need_platform()
    if not text:
        return {"ok": False, "error": "Nothing to type."}
    if len(text) > 200_000:
        return {"ok": False, "error": "That's too much text to type at once; write it to a file with write_file instead."}
    plat.type_text(text)
    return {"ok": True, "typed": len(text), "into": plat.foreground_process()}
