"""macOS and Linux: the same tools, chosen by the system Spino runs on."""
from pathlib import Path

from spino_tools import control, unix


def test_every_shortcut_key_has_a_name_on_linux_and_mac():
    for shortcut in ("ctrl+s", "ctrl+z", "alt+f4", "enter", "esc", "tab", "f5", "shift+tab", "ctrl+plus"):
        for code in control.parse_shortcut(shortcut):
            name = unix.key_name(code)
            assert name in unix._MAC_KEYS
            assert unix._linux_keycode(name) > 0


def test_ctrl_shortcuts_use_command_on_a_mac():
    assert unix._MAC_KEYS["ctrl"] == 55            # Command
    assert unix._MAC_FLAGS[55] == 1 << 20


def test_linux_apps_are_found_by_the_name_people_use(tmp_path, monkeypatch):
    (tmp_path / "org.gnome.TextEditor.desktop").write_text("[Desktop Entry]\nName=Text Editor\nGenericName=Notes\nExec=gnome-text-editor\n")
    (tmp_path / "hidden.desktop").write_text("[Desktop Entry]\nName=Text Editor Helper\nNoDisplay=true\n")
    monkeypatch.setattr(unix, "_desktop_entries", lambda: sorted(tmp_path.glob("*.desktop")))
    found = unix.LinuxPlatform().find_program("text editor")
    assert found and Path(found).name == "org.gnome.TextEditor.desktop"
    assert unix.LinuxPlatform().kind == "linux" and unix.MacPlatform().kind == "mac"
