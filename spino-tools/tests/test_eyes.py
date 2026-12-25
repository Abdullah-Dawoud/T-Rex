"""Clicking on what an app draws itself: the words on the screen and exactly where they are."""

import json
import subprocess
import sys
import time

import pytest

from spino_tools import control, eyes, server

windows = pytest.mark.skipif(sys.platform != "win32" or not eyes.available(), reason="Windows with its text recognition")


def word(text, left, top=10, width=None):
    return text, (left, top, left + (width or 8 * len(text)), top + 14)


def test_the_entries_of_a_menu_bar_are_not_one_button():
    seen = eyes.phrases([word("File", 10), word("Edit", 60), word("Render", 110), word("Save", 300), word("As", 337)])
    assert [p.text for p in seen] == ["File", "Edit", "Render", "Save As"]
    assert seen[1].center == (76, 17)


def test_a_word_is_found_where_it_is_and_never_another_one():
    seen = eyes.phrases([word("Create", 10), word("new", 63), word("Wall", 92), word("Walls", 300), word("0K", 500)])
    assert eyes.find("wall", seen)[0].box == (92, 10, 124, 24)  # the word itself, not the middle of the sentence
    assert eyes.find("OK", seen)[0].text == "0K"  # drawn alike
    assert eyes.find("Door", seen) == [] and eyes.find("Wal", seen) == [] and eyes.find("", seen) == []
    assert eyes.find("Create new Wal1", seen)[0].text == "Create new Wall"


class Drawn:
    """An app that names one button and draws the rest."""

    busy = False

    def __init__(self, written, named=(), dialog=None):
        self.words, self.named, self.shown = written, named, dialog

    def elements(self, limit):
        return [{"name": n, "type": "Button", "center": [5, 5]} for n in self.named]

    def written_elements(self, name):
        return [{"name": p.text, "type": control.WORDS, "center": list(p.center), "node": 0, "id": 0} for p in eyes.find(name, self.words)]

    def dialog(self):
        return self.shown

    def foreground_title(self):
        return "Drawn"

    def sleep(self, seconds):
        time.sleep(seconds)


def test_the_exact_word_on_the_screen_beats_a_name_that_only_holds_its_letters():
    hands = control.Hands(Drawn(eyes.phrases([word("Line", 200)]), ["Timeline"]))
    assert control.find_fresh(hands, "Line", None, 0)["center"] == [216, 17]
    assert control.find_fresh(hands, "Timeline", None, 0)["center"] == [5, 5]


def test_a_word_in_two_places_is_asked_about_and_then_clicked_by_its_number():
    hands = control.Hands(Drawn(eyes.phrases([word("Apply", 10), word("Apply", 400)])))
    with pytest.raises(control.NotThere, match="2 places") as raised:
        control.find_fresh(hands, "Apply", None, 0)
    second = raised.value.nearest[1]
    assert control.find_fresh(hands, None, second["control_id"], 0)["center"] == second["at"] == [420, 17]


def test_a_dialog_in_the_way_is_named_with_its_buttons():
    warning = {"title": "Warning", "says": "Walls overlap.", "buttons": ["OK", "Cancel"]}
    with pytest.raises(control.NotThere, match="Warning") as raised:
        control.find_fresh(control.Hands(Drawn([], dialog=warning)), "Door", None, 0)
    assert raised.value.nearest == ["OK", "Cancel"] and server._not_there(raised.value)["dialog"] == warning


def test_the_nearest_whole_word_is_meant():
    pool = [{"name": "Timeline"}, {"name": "Draw a line here"}, {"name": "Save As...\tCtrl+Shift+S"}]
    assert control.find_element("line", None, pool)["name"] == "Draw a line here"
    assert control.find_element("save as", None, pool)["name"].startswith("Save As")


# ── a real window that names nothing, like Blender's or a drawing's own view ──

APP = r'''
import ctypes, json, sys, tkinter as tk
ctypes.windll.shcore.SetProcessDpiAwareness(2)
out, places, says = sys.argv[1], {}, []
root = tk.Tk(); root.title("spino-eyes-test"); root.geometry("900x500+140+90")
canvas = tk.Canvas(root, bg="#2d2d2d", highlightthickness=0); canvas.pack(fill="both", expand=True)
labels = ["Architecture", "Structure", "Annotate", "Collaborate", "Manage", "Floor Plans", "Level 1", "Level 2", "Realistic", "Hidden Line", "Edit Type", "Question"]
for i, label in enumerate(labels):
    x, y = 90 + 210 * (i % 4), 80 + 140 * (i // 4)
    item = canvas.create_text(x, y, text=label, fill="#e0e0e0", font=("Segoe UI", -13))
    places[label] = canvas.bbox(item)
def note(): open(out, "w").write(json.dumps(says))
def click(e):
    hit = next((l for l, b in places.items() if b[0] <= e.x <= b[2] and b[1] <= e.y <= b[3]), "nothing")
    says.append(hit); canvas.itemconfigure("all", fill="#e0e0e0"); canvas.create_rectangle(e.x - 40, e.y + 14, e.x + 40, e.y + 34, fill="#%06x" % (0x207020 + len(says) * 0x1234), outline="")
    note()
    if hit == "Question":
        root.after(50, lambda: (says.append("answer %d" % ctypes.windll.user32.MessageBoxW(int(root.frame(), 16), "Two walls overlap.", "Warning about walls", 1)), note()))
canvas.bind("<Button-1>", click)
root.attributes("-topmost", True); root.after(100, lambda: (root.lift(), root.focus_force()))
note(); root.after(40000, root.destroy); root.mainloop()
'''


@windows
def test_words_a_window_draws_itself_are_clicked_exactly(tmp_path):
    script, out = tmp_path / "drawn.py", tmp_path / "says.json"
    script.write_text(APP)
    control.use(None)
    app = subprocess.Popen([sys.executable, str(script), str(out)])

    def said(count):
        until = time.monotonic() + 3
        while time.monotonic() < until and len(json.loads(out.read_text() or "[]")) < count:
            time.sleep(0.05)
        return json.loads(out.read_text())

    try:
        io, until = control.hands().io, time.monotonic() + 10
        while not (window := next((w for w in io.app_windows() if io._title_of(w) == "spino-eyes-test"), 0)):
            assert time.monotonic() < until, "the test window never came up"
            time.sleep(0.05)
        io.set_work(window)
        time.sleep(0.4)
        wanted = ["Architecture", "Level 2", "Hidden Line", "Edit Type", "Level 1"]
        for number, label in enumerate(wanted, 1):
            result = server.click_control(label, look=False)
            assert result["ok"], result
            assert said(number) == wanted[:number]
        # The same through a picture of the window: the place in the picture is the place on the screen.
        seen = server.window_picture()
        assert seen["ok"] and seen["picture"]["data"]
        x, y = io.written_elements("Manage")[0]["center"]
        box, (width, height) = server._pictured["box"], seen["size"]
        assert server.mouse_click(round((x - box[0]) * width / (box[2] - box[0])), round((y - box[1]) * height / (box[3] - box[1])), in_picture=True, look=False)["ok"]
        assert said(6)[-1] == "Manage"
        assert not server.mouse_click(5000, 5, in_picture=True)["ok"]
        # A warning comes up: it is told with its buttons, nothing behind it is clicked, and one click answers it.
        server.click_control("Question", look=False)
        time.sleep(0.5)
        blocked = server.click_control("Realistic")
        assert not blocked["ok"] and blocked["dialog"]["title"] == "Warning about walls"
        assert "overlap" in blocked["dialog"]["says"] and "OK" in blocked["dialog"]["buttons"]
        assert server.click_control("OK", look=False)["ok"]
        assert said(8)[-1] == "answer 1"
    finally:
        app.kill()
        control.use(None)
