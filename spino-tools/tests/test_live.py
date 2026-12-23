"""Commands that go on by themselves and end when Spino is stopped, steps done in one call, and programs found on the disk."""

import sys
import threading
import time

import pytest

from spino_tools import blender, blender_limits, jobs, live, programs, server, shell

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


def test_blender_code_reaches_nothing_but_blender():
    import ast

    problem = lambda code: blender_limits.problem(ast.parse(code))  # noqa: E731
    for code in ("from os import system", "import os as o", "open('a', 'w')", "f = open", "import http.client", "import random\nrandom._os.remove('a')",
                 "().__class__.__base__.__subclasses__()", "bpy.ops.wm.url_open(url='x')", "from random import _os", "__builtins__['open']"):
        assert "run_command" in problem(code), code
    assert problem("import bpy, math\nfrom mathutils import Vector\nfor socket in node.inputs:\n    socket.default_value = 1\n"
                   "class A:\n    def __init__(self):\n        self._x = 1\nbpy.ops.wm.save_mainfile()") == ""
    space = {"__builtins__": blender_limits.own_builtins()}
    exec("import random, math\nfrom collections import Counter\nx = random.random() + math.pi\nclass B: pass", space)
    assert space["x"] > 3
    for code in ("getattr(random, '_' + 'os')", "random.os", "math.sys", "__import__('os')"):
        with pytest.raises((AttributeError, ImportError)):
            exec(code, space)


@windows
def test_a_step_after_a_command_waits_until_that_has_ended(monkeypatch):
    live.begin()
    monkeypatch.setattr(server, "_observed", lambda result, look=False, wait=0.0: result)
    result = server.do_steps([{"do": "run_command", "command": '"one"; Start-Sleep 2; "two"', "timeout_seconds": 1}, {"do": "run_command", "command": '"three"'}])
    assert result["ok"] and [s["output"].split() for s in result["steps"]] == [["one", "two"], ["three"]]
    result = server.do_steps([{"do": "run_command", "command": "Start-Sleep 2; exit 3", "timeout_seconds": 1}, {"do": "run_command", "command": '"three"'}])
    assert not result["ok"] and result["not_done"] == ["run_command"]
    monkeypatch.setattr(shell, "LONGEST", 1.5)
    result = server.do_steps([{"do": "run_command", "command": "Start-Sleep 30", "timeout_seconds": 1}, {"do": "run_command", "command": '"three"'}])
    assert result["ok"] and result["not_done"] == ["run_command"] and "still running" in result["note"]
    shell.run(job=result["steps"][0]["job"], stop=True)


def test_a_step_gets_only_arguments_that_are_right_for_it(monkeypatch, tmp_path):
    live.begin()
    pressed = []
    monkeypatch.setattr(server, "_observed", lambda result, look=False, wait=0.0: result)
    monkeypatch.setattr(server, "press_keys", lambda shortcut, look=True: pressed.append(shortcut) or {"ok": True})
    monkeypatch.setattr(server, "click_control", lambda name=None, control_id=None, double=False, then=None, look=True: pressed.append(then) or {"ok": True})
    server.do_steps([{"do": "press_keys", "shortcut": ["ctrl+s", "enter"]}, {"do": "click_control", "name": "File", "then": "Save as"}])
    assert pressed == ["ctrl+s enter", ["Save as"]]
    assert server._arguments("write_file", {"path": "a", "text": {"a": 1}})["text"] == '{\n  "a": 1\n}'
    assert "true or false" in server.do_steps([{"do": "run_command", "command": "rm a", "confirmed": "false"}])["error"]
    assert server.do_steps([{"do": "mouse_click", "x": "left", "y": 2}])["ok"] is False and server.do_steps(["enter"])["ok"] is False
    monkeypatch.setattr(server, "press_keys", lambda shortcut, look=True: {}["x"])
    assert server.do_steps([{"do": "press_keys", "shortcut": "enter"}])["ok"] is False


def test_what_deletes_asks_and_keys_are_never_read(tmp_path, monkeypatch):
    for command in (r"robocopy C:\a D:\b /MIR", r"robocopy a b /move", "ri folder -Recurse", "$_.Delete()", "[IO.Directory]::Delete('a')", "kill -Name winword",
                    "spps -Name a"):
        assert "Ask the person" in shell.check(command, False) and shell.check(command, True) == "", command
    for command in (r"ri C:\Windows -Recurse", r"Remove-Item C:\* -Recurse", "rm C:/", "del C:/Users/*"):
        assert "Refused" in shell.check(command, True), command
    assert shell.check(r"robocopy C:\a D:\b /E", False) == "" and shell.check("rm C:/work/a.txt", True) == ""
    monkeypatch.setattr(shell, "home", lambda: tmp_path.resolve())
    (tmp_path / ".ssh").mkdir()
    for name in ("id_rsa", "id_rsa.pub"):
        (tmp_path / ".ssh" / name).write_text("key")
    with pytest.raises(ValueError, match="Refused"):
        shell.read_file(str(tmp_path / ".ssh" / "id_rsa"))
    assert shell.read_file(str(tmp_path / ".ssh" / "id_rsa.pub"))["text"] == "key"
    with pytest.raises(ValueError):
        shell.write_file(str(tmp_path / ".ssh" / "id_rsa.pub"), {"a": 1})
    assert shell.read_file(str(tmp_path / ".ssh" / "id_rsa.pub"))["text"] == "key"


@windows
def test_a_program_with_a_window_outlives_the_command_that_opened_it(monkeypatch):
    live.begin()
    # The window is only said to be there: the first child stands for the program, its own child for one of its pages.
    page = f"& '{sys._base_executable}' -c \"import subprocess,sys,time; p=subprocess.Popen([sys.executable,'-c','import time; time.sleep(30)']); print(p.pid, flush=True); time.sleep(30)\""
    started = shell.run(page, timeout=4)
    command = jobs.get(started["job"])
    inner = int(started["output"].split()[0])
    program = jobs._parents()[inner]
    monkeypatch.setattr(jobs, "_with_windows", lambda: {program})
    command.kill()
    command.wait(3)
    members = set(command.tree.members())
    try:
        assert not command.running and {inner, program} <= members and command.process.pid not in members
    finally:
        monkeypatch.setattr(jobs, "_with_windows", lambda: set())
        command.tree.kill_hidden()
    time.sleep(0.3)
    assert not {inner, program} & set(jobs._parents())
