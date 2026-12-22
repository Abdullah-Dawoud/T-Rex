"""The computer's own settings that people ask for by voice, changed or read in one step: sound, microphone, screen brightness, dark mode.
Everything else in Windows is a command (shell.py) or a page of the Settings app."""

from __future__ import annotations

import re
import sys
from typing import Any

from . import com

NAMES = ("volume", "mute", "microphone", "brightness", "dark_mode")
_ON, _OFF = {"on", "yes", "true", "1"}, {"off", "no", "false", "0"}


def level(value: str, now: int) -> int:
    """A level as asked: "40", "40%", "+10", "-10"."""
    match = re.fullmatch(r"\s*([+-]?)\s*(\d{1,3})\s*%?\s*", str(value))
    if match is None:
        raise ValueError("Give a level from 0 to 100, or a change like +10 or -10.")
    amount = int(match[2])
    return max(0, min(100, now + amount if match[1] == "+" else now - amount if match[1] == "-" else amount))


def switch(value: str) -> bool:
    text = str(value).strip().lower()
    if text in _ON:
        return True
    if text in _OFF:
        return False
    raise ValueError("Say on or off.")


def setting(name: str, value: str | None = None) -> dict:
    """Reads a setting, or changes it and says what it is now."""
    key = (name or "").strip().lower().replace(" ", "_").replace("-", "_")
    if key not in NAMES:
        raise ValueError("Settings here: " + ", ".join(NAMES) + ". For another one use run_command, or open Windows Settings.")
    if sys.platform != "win32":
        raise RuntimeError("This works on Windows for now.")
    com.ready()
    if key == "volume":
        sound = _endpoint(0)
        if value is not None:
            wanted = level(value, _percent(sound))
            sound.SetMasterVolumeLevelScalar(wanted / 100, None)
            if wanted > 0:
                sound.SetMute(0, None)
        return {"volume": _percent(sound), "muted": bool(sound.GetMute())}
    if key == "mute":
        sound = _endpoint(0)
        if value is not None:
            sound.SetMute(int(switch(value)), None)
        return {"muted": bool(sound.GetMute()), "volume": _percent(sound)}
    if key == "microphone":
        microphone = _endpoint(1)
        if value is not None:
            microphone.SetMute(int(not switch(value)), None)
        return {"microphone": "off" if microphone.GetMute() else "on", "level": _percent(microphone)}
    return _brightness(value) if key == "brightness" else _dark_mode(value)


def _percent(sound: Any) -> int:
    return round(sound.GetMasterVolumeLevelScalar() * 100)


_interfaces: Any = None


def _audio() -> Any:
    """Windows' sound interfaces, described once."""
    global _interfaces
    if _interfaces is not None:
        return _interfaces
    from ctypes import POINTER, c_float, c_int, c_uint32, c_void_p

    from comtypes import COMMETHOD, GUID, HRESULT, IUnknown

    def skipped(name: str) -> Any:  # a method that isn't called: only its place in the interface matters
        return COMMETHOD([], HRESULT, name)

    class Volume(IUnknown):
        _iid_ = GUID("{5CDF2C82-841E-4546-9722-0CF74078229A}")
        _methods_ = [
            skipped("RegisterControlChangeNotify"), skipped("UnregisterControlChangeNotify"), skipped("GetChannelCount"),
            skipped("SetMasterVolumeLevel"),
            COMMETHOD([], HRESULT, "SetMasterVolumeLevelScalar", (["in"], c_float, "level"), (["in"], POINTER(GUID), "context")),
            skipped("GetMasterVolumeLevel"),
            COMMETHOD([], HRESULT, "GetMasterVolumeLevelScalar", (["out", "retval"], POINTER(c_float), "level")),
            skipped("SetChannelVolumeLevel"), skipped("SetChannelVolumeLevelScalar"), skipped("GetChannelVolumeLevel"),
            skipped("GetChannelVolumeLevelScalar"),
            COMMETHOD([], HRESULT, "SetMute", (["in"], c_int, "mute"), (["in"], POINTER(GUID), "context")),
            COMMETHOD([], HRESULT, "GetMute", (["out", "retval"], POINTER(c_int), "mute")),
        ]

    class Device(IUnknown):
        _iid_ = GUID("{D666063F-1587-4E43-81F1-B948E807363F}")
        _methods_ = [COMMETHOD([], HRESULT, "Activate", (["in"], POINTER(GUID), "iid"), (["in"], c_uint32, "context"),
                               (["in"], c_void_p, "parameters"), (["out", "retval"], POINTER(POINTER(IUnknown)), "interface"))]

    class Devices(IUnknown):
        _iid_ = GUID("{A95664D2-9614-4F35-A746-DE8DB63617E6}")
        _methods_ = [skipped("EnumAudioEndpoints"),
                     COMMETHOD([], HRESULT, "GetDefaultAudioEndpoint", (["in"], c_int, "flow"), (["in"], c_int, "role"),
                               (["out", "retval"], POINTER(POINTER(Device)), "device"))]

    _interfaces = (Volume, Devices)
    return _interfaces


def _endpoint(flow: int) -> Any:
    """The speakers (0) or the microphone (1) in use."""
    import comtypes
    from comtypes import COMError, GUID

    volume, devices = _audio()
    try:
        found = comtypes.CoCreateInstance(GUID("{BCDE0395-E52F-467C-8E3D-C4579291692E}"), devices, comtypes.CLSCTX_ALL)
        return found.GetDefaultAudioEndpoint(flow, 1).Activate(volume._iid_, comtypes.CLSCTX_ALL, None).QueryInterface(volume)
    except (COMError, OSError) as exc:
        raise RuntimeError("Windows has no " + ("microphone" if flow else "speakers") + " in use right now.") from exc


def _brightness(value: str | None) -> dict:
    import comtypes.client
    from comtypes import COMError

    try:
        wmi = comtypes.client.CoGetObject("winmgmts:\\\\.\\root\\wmi", dynamic=True)
        now = next(int(m.Properties_("CurrentBrightness").Value) for m in wmi.ExecQuery("SELECT * FROM WmiMonitorBrightness"))
        if value is None:
            return {"brightness": now}
        wanted = level(value, now)
        for screen in wmi.ExecQuery("SELECT * FROM WmiMonitorBrightnessMethods"):
            asked = screen.Methods_("WmiSetBrightness").InParameters.SpawnInstance_()
            asked.Properties_("Timeout").Value = 1
            asked.Properties_("Brightness").Value = wanted
            screen.ExecMethod_("WmiSetBrightness", asked)
        return {"brightness": wanted}
    except (COMError, OSError, StopIteration, NameError, AttributeError) as exc:
        raise RuntimeError("This screen's brightness can only be changed with its own buttons (an outside monitor).") from exc


_THEME = r"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"


def _dark_mode(value: str | None) -> dict:
    import ctypes
    import winreg  # type: ignore[import-not-found]

    if value is not None:
        light = int(not switch(value))
        with winreg.CreateKey(winreg.HKEY_CURRENT_USER, _THEME) as key:  # type: ignore[attr-defined]
            for name in ("AppsUseLightTheme", "SystemUsesLightTheme"):
                winreg.SetValueEx(key, name, 0, winreg.REG_DWORD, light)  # type: ignore[attr-defined]
        # Tells the open windows, so they change now.
        ctypes.windll.user32.SendMessageTimeoutW(0xFFFF, 0x001A, 0, "ImmersiveColorSet", 2, 200, None)  # type: ignore[attr-defined]
    try:
        with winreg.OpenKey(winreg.HKEY_CURRENT_USER, _THEME) as key:  # type: ignore[attr-defined]
            return {"dark_mode": "off" if winreg.QueryValueEx(key, "AppsUseLightTheme")[0] else "on"}  # type: ignore[attr-defined]
    except OSError:
        return {"dark_mode": "off"}
