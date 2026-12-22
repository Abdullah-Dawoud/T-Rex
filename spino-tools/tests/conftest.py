from __future__ import annotations

from pathlib import Path

import pytest

from spino_tools import apps, playbooks


@pytest.fixture(autouse=True)
def data_dir(tmp_path, monkeypatch):
    """Every test gets an empty app-data folder; nothing touches the real one."""
    folder = tmp_path / "spino-data"
    monkeypatch.setenv("SPINO_DATA_DIR", str(folder))
    monkeypatch.delenv("SPINO_DEFAULT_COUNTRY_CODE", raising=False)
    playbooks.reset()
    return folder


class FakePlatform:
    """Stands in for Windows: records what would be started or closed."""

    def __init__(self):
        self.started: list[str] = []
        self.closed: list[tuple[str, bool]] = []
        self.programs: dict[str, str] = {}
        self.processes: dict[str, list[str]] = {}
        self.front = "explorer.exe"
        self.enters = 0
        self.typed: list[str] = []

    def start(self, target: str) -> None:
        self.started.append(target)

    def start_with(self, program: str, argument: str) -> None:
        self.started.append(program + " " + argument)

    def find_program(self, exe_or_name: str) -> str | None:
        return self.programs.get(exe_or_name.lower())

    def running(self, base_name: str) -> list[str]:
        return self.processes.get(base_name.lower(), [])

    def close(self, image: str, force: bool) -> tuple[bool, str]:
        self.closed.append((image, force))
        return True, "closed"

    def home(self) -> Path:
        return Path("C:/Users/someone")

    def foreground_process(self) -> str:
        return self.front

    def press_enter(self) -> None:
        self.enters += 1

    def type_text(self, text: str) -> None:
        self.typed.append(text)


@pytest.fixture
def fake_windows(monkeypatch):
    fake = FakePlatform()
    monkeypatch.setattr(apps, "platform", fake)
    return fake


@pytest.fixture(autouse=True)
def nothing_real_is_started(request, monkeypatch):
    """No test opens or closes a program of the person running it (tests/test_windows_real.py uses its own window)."""
    if "test_windows_real" not in request.node.nodeid and apps.platform is not None:
        def refuse(*args, **kwargs):
            raise AssertionError(f"a test would really start or close {args[1:]}; use the fake_windows fixture")

        for name in ("start", "start_with", "close", "type_text", "press_enter"):
            monkeypatch.setattr(type(apps.platform), name, refuse)


@pytest.fixture(autouse=True)
def no_real_whatsapp(monkeypatch):
    """No test ever works in the WhatsApp that is open on this computer."""
    from spino_tools import whatsapp

    monkeypatch.setattr(whatsapp, "_window", lambda: None)
