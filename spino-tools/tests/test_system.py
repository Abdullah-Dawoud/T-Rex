import sys

import pytest

from spino_tools import apps, control, server, system


@pytest.mark.parametrize("asked, now, expected", [("40", 10, 40), ("40%", 10, 40), ("+10", 95, 100), ("-10", 5, 0), ("+ 5", 50, 55)])
def test_a_level_is_a_number_or_a_change(asked, now, expected):
    assert system.level(asked, now) == expected


def test_what_is_not_a_level_or_a_known_setting_is_said_plainly():
    with pytest.raises(ValueError):
        system.level("loud", 10)
    with pytest.raises(ValueError):
        system.switch("maybe")
    answer = server.computer_setting("firewall", "off")
    assert not answer["ok"] and "volume" in answer["error"]


@pytest.mark.skipif(sys.platform != "win32", reason="Windows settings")
def test_reading_dark_mode_changes_nothing():
    assert server.computer_setting("dark mode")["dark_mode"] in ("on", "off")


def test_keys_are_pressed_in_order_and_characters_without_a_key_are_typed():
    vk = control._VK
    assert control.key_presses("ctrl + shift + s") == [[vk["ctrl"], vk["shift"], vk["s"]]]
    assert control.key_presses("down down enter") == [[vk["down"]], [vk["down"]], [vk["enter"]]]
    assert control.key_presses("2 5 * 4 enter") == [[vk["2"]], [vk["5"]], "*", [vk["4"]], [vk["enter"]]]
    assert control.key_presses("5+5") == ["5+5"]
    assert control.key_presses("+") == ["+"]
    for refused in ("win+r", "ctrl + alt + delete", "", "ctrl+hello"):
        with pytest.raises(ValueError):
            control.key_presses(refused)


@pytest.mark.skipif(sys.platform != "win32", reason="Windows only")
def test_windows_are_read_on_any_thread():
    """The thread that loads the parts isn't the one that reads: each one that reads is made ready."""
    import threading

    from spino_tools import uia

    failed = []

    def read():
        try:
            uia._client = None
            uia._start()
        except Exception as exc:  # noqa: BLE001
            failed.append(exc)

    for _ in range(3):
        thread = threading.Thread(target=read)
        thread.start()
        thread.join()
    uia._client = None
    assert failed == []


def test_a_page_of_windows_settings_opens_and_other_addresses_do_not(monkeypatch):
    started = []

    class Platform:
        def start(self, target):
            started.append(target)

    monkeypatch.setattr(apps, "platform", Platform())
    assert apps.open_url("ms-settings:bluetooth")["ok"]
    assert not apps.open_url("ms-settings:x\" & calc")["ok"]
    assert not apps.open_url("file:///C:/Windows")["ok"]
    assert started == ["ms-settings:bluetooth"]


@pytest.mark.parametrize("asks", [True, False])
def test_an_app_that_asks_before_closing_is_not_called_closed(monkeypatch, asks):
    dialog = {"title": "Editor", "says": "Save the changes?", "buttons": ["Save", "Don't save", "Cancel"]}

    class Io:
        windows = [7, 7] if asks else [7, 0]

        def find_window(self, app):
            return self.windows.pop(0) if self.windows else 0

        def closing_dialog(self, app):
            return dialog if asks and len(self.windows) < 1 else None

    class Hands:
        io = Io()

    monkeypatch.setattr(control, "hands", lambda: Hands())
    monkeypatch.setattr(apps, "close_app", lambda name, force: {"ok": True, "closed": ["editor.exe"], "forced": False})
    result = server.close_app("editor")
    assert result["ok"] is not asks
    assert result.get("dialog") == (dialog if asks else None) and bool(result.get("still_open")) is asks


def test_an_app_inside_windows_own_frame_is_closed_by_its_window(monkeypatch):
    class Io:
        def close_window(self, app):
            return "Calculator" if app == "Calculator" else ""

    class Hands:
        io = Io()

    monkeypatch.setattr(control, "hands", lambda: Hands())
    monkeypatch.setattr(apps, "close_app", lambda name, force: {"ok": False, "error": f"'{name}' isn't running."})
    assert server.close_app("Calculator") == {"ok": True, "closed": ["Calculator"]}
    assert not server.close_app("Nothing")["ok"]
