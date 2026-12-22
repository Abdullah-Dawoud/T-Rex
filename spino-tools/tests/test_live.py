"""Commands that go on by themselves and end when Spino is stopped, steps done in one call, and programs found on the disk."""

import sys
import threading
import time

import pytest

from spino_tools import blender, live, programs, server, shell

windows = pytest.mark.skipif(sys.platform != "win32", reason="Windows")


@windows
def test_a_long_command_goes_on_and_stop_ends_it():
    live.begin()
    first = shell.run('"one"; Start-Sleep 60', timeout=1.5)
    assert first["still_running"] and "one" in first["output"]
    assert shell.run(job=first["job"], stop=True)["stopped"]
    time.sleep(0.5)
    assert "still_running" not in shell.run(job=first["job"], timeout=1)


@windows
def test_stopping_spino_ends_the_command_it_waits_for_at_once():
    threading.Timer(1.0, live.stop).start()
    started = time.monotonic()
    result = live.guarded(shell.run)("Start-Sleep 60", timeout=60)
    assert result["stopped"] and time.monotonic() - started < 3


def test_steps_stop_at_the_one_that_fails(monkeypatch):
    live.begin()
    monkeypatch.setattr(server, "_observed", lambda result, look=False, wait=0.0: {**result, "front": "Paint"})
    monkeypatch.setattr(server, "press_keys", lambda shortcut, look=True: {"ok": shortcut != "bad", "error": "no such key"} if shortcut == "bad" else {"ok": True})
    result = server.do_steps([{"do": "press_keys", "shortcut": "enter"}, {"do": "press_keys", "shortcut": "bad"}, {"do": "press_keys", "shortcut": "tab"}])
    assert result["ok"] is False and result["not_done"] == ["press_keys"] and "Step 2" in result["error"] and result["front"] == "Paint"
    assert "can't be a step" in server.do_steps([{"do": "spino_confirm_send"}])["error"]
    assert server.do_steps([{"do": "run_command", "command": "rm a.txt"}])["ok"] is False


def test_a_window_that_cannot_be_waited_for_never_undoes_a_step(monkeypatch):
    def nothing():
        raise RuntimeError("no hands on this system")
    live.begin()
    monkeypatch.setattr(server, "_observed", lambda result, look=False, wait=0.0: result)
    monkeypatch.setattr(server, "press_keys", lambda shortcut, look=True: {"ok": True})
    monkeypatch.setattr(server.control, "hands", nothing)
    result = server.do_steps([{"do": "press_keys", "shortcut": "enter"}, {"do": "press_keys", "shortcut": "tab"}])
    assert result["ok"] is True and [step["do"] for step in result["steps"]] == ["press_keys", "press_keys"]


def test_steps_wait_when_the_person_speaks(monkeypatch):
    monkeypatch.setattr(server, "press_keys", lambda shortcut, look=True: (live._spoke.set(), {"ok": True})[1])
    live.begin()
    try:
        assert server.do_steps([{"do": "press_keys", "shortcut": "enter"}, {"do": "press_keys", "shortcut": "tab"}])["not_done"] == ["press_keys"]
    finally:
        live.begin()


def test_a_program_unpacked_anywhere_is_found_by_its_name(tmp_path, monkeypatch):
    for path in ("tools/blender-4.2.1/blender.exe", "tools/blender-4.5.13/blender.exe", "tools/blender-4.5.13/uninstall.exe", "temp/blender-5.0/blender.exe"):
        (tmp_path / path).parent.mkdir(parents=True, exist_ok=True)
        (tmp_path / path).write_bytes(b"")
    monkeypatch.setattr(programs, "_paths", programs.scan([tmp_path]))
    assert len(programs._paths) == 2
    assert "4.5.13" in programs._best("blender") and "4.5.13" in programs._best("بلندر")
    assert programs._best("photoshop") is None


def test_blender_code_stays_in_blender():
    with pytest.raises(ValueError, match="run_command"):
        blender.run("import shutil; shutil.rmtree('x')")
