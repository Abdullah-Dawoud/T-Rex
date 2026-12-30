"""Runs only on Windows (the CI Windows runner): the real Windows calls, with nothing faked."""

import sys

import pytest

pytestmark = pytest.mark.skipif(sys.platform != "win32", reason="Windows only")


def test_real_platform_is_used_on_windows():
    from spino_tools import apps

    assert isinstance(apps.platform, apps.WindowsPlatform)


def test_finds_a_program_that_ships_with_windows():
    from spino_tools import apps

    found = apps.platform.find_program("notepad")
    assert found and (found.startswith("shell:AppsFolder") or found.lower().endswith(".exe"))


def test_a_browser_is_found_as_a_program_file_never_as_a_shortcut():
    from spino_tools import apps

    for exe in set(apps.BROWSERS.values()):
        found = apps.platform.find_exe(exe)
        assert found is None or found.lower().endswith(".exe")


def test_lists_running_programs():
    from spino_tools import apps

    assert apps.platform.running("svchost")


def test_reads_the_foreground_window_without_failing():
    from spino_tools import apps

    assert isinstance(apps.platform.foreground_process(), str)


def test_input_structures_have_the_size_windows_expects():
    import ctypes

    from spino_tools import apps

    assert ctypes.sizeof(apps._INPUT) == (40 if ctypes.sizeof(ctypes.c_void_p) == 8 else 28)


CANVAS_APP = r'''
import ctypes
ctypes.windll.shcore.SetProcessDpiAwareness(2)  # its positions are real screen pixels, on a scaled screen too
import json, sys, tkinter as tk
out = sys.argv[1]
root = tk.Tk()
root.title("spino-draw-test")
root.geometry("900x700+120+80")
root.configure(bg="#3c3c3c")
canvas = tk.Canvas(root, bg="white", highlightthickness=0, width=600, height=420)
canvas.place(x=150, y=160)
points = []
def draw(e):
    points.append([e.x_root, e.y_root])
    canvas.create_oval(e.x - 1, e.y - 1, e.x + 1, e.y + 1, fill="black")
canvas.bind("<Button-1>", draw)
canvas.bind("<B1-Motion>", draw)
canvas.bind("<ButtonRelease-1>", lambda e: open(out, "w").write(json.dumps(points)))
root.attributes("-topmost", True)
root.after(200, lambda: (root.lift(), root.focus_force()))
root.after(20000, root.destroy)
root.mainloop()
'''


def test_draws_a_real_circle_without_the_persons_mouse(tmp_path):
    """End to end on a real desktop: a white canvas window records what Spino's own pointer drew."""
    import json
    import subprocess
    import time

    from spino_tools import control, server

    script = tmp_path / "canvas.py"
    script.write_text(CANVAS_APP)
    out = tmp_path / "points.json"
    app = subprocess.Popen([sys.executable, str(script), str(out)])
    try:
        deadline = time.monotonic() + 10
        io = control.hands().io
        while time.monotonic() < deadline and not io.focus("spino-draw-test"):
            time.sleep(0.2)
        if io.foreground_title() != "spino-draw-test":
            pytest.skip("this desktop doesn't let a test window come to the front")
        mouse = io.cursor()
        result = server.draw_strokes([{"circle": [500, 500, 300]}])
        assert result["ok"], result
        if not result["used_your_mouse"]:
            deadline = time.monotonic() + 2
            while time.monotonic() < deadline and io.cursor() != mouse:
                time.sleep(0.02)
            assert io.cursor() == mouse
        deadline = time.monotonic() + 5
        while time.monotonic() < deadline and not out.exists():
            time.sleep(0.1)
        points = json.loads(out.read_text())
        assert len(points) > 40, result
        xs, ys = [p[0] for p in points], [p[1] for p in points]
        cx, cy = (min(xs) + max(xs)) / 2, (min(ys) + max(ys)) / 2
        radii = [((x - cx) ** 2 + (y - cy) ** 2) ** 0.5 for x, y in points]
        assert max(radii) - min(radii) < 0.15 * max(radii), (min(radii), max(radii))
        left, top, right, bottom = result["area"]
        assert left <= min(xs) and max(xs) <= right and top <= min(ys) and max(ys) <= bottom
    finally:
        app.kill()
        control.use(None)


def test_lists_the_controls_of_a_real_window():
    from spino_tools import server

    result = server.window_controls(20)
    assert result["ok"], result
    assert isinstance(result["controls"], list)


CLOSING_APP = r"""
import tkinter as tk
from tkinter import messagebox
root = tk.Tk()
root.title("spino-close-test")
root.geometry("400x200+120+80")
def closing():
    if messagebox.askyesno("spino-close-test", "Leave without saving?"):
        root.destroy()
root.protocol("WM_DELETE_WINDOW", closing)
root.after(20000, root.destroy)
root.mainloop()
"""


def test_an_app_that_asks_before_closing_is_reported_open_with_its_question(tmp_path):
    import subprocess
    import time

    from spino_tools import control, server

    script = tmp_path / "closing.py"
    script.write_text(CLOSING_APP)
    app = subprocess.Popen([sys.executable, str(script)])
    try:
        io = control.hands().io
        deadline = time.monotonic() + 10
        while not io.find_window("spino-close-test") and time.monotonic() < deadline:
            time.sleep(0.1)
        result = server.close_app("spino-close-test")
        assert not result["ok"] and result["still_open"], result
        assert "Leave without saving?" in result["dialog"]["says"] and len(result["dialog"]["buttons"]) >= 2, result
    finally:
        app.kill()
