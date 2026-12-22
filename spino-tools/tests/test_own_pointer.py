"""Spino's own pointer: nothing of the person's mouse is touched unless both other ways are impossible."""

import pytest
from PIL import ImageDraw

from spino_tools import control, server
from test_control import FakeInput, paint_like


class FakePen:
    available = True

    def __init__(self, window):
        self.window, self.taps, self.strokes = window, [], []

    def tap(self, at, right=False, double=False):
        self.taps.append(at)
        self.window.show("pen", [at])
        return True

    def stroke(self, points, pace=0.0):
        self.strokes.append(points)
        self.window.show("pen", points)
        return True


class OwnWindow(FakeInput):
    """A window that takes some ways of pointing and not others, and shows ink where one lands."""

    def __init__(self, takes, kind="App|Surface"):
        super().__init__(image=paint_like())
        self.takes, self.kind, self.pen, self.posted = takes, kind, FakePen(self), []

    def show(self, way, points):
        if way in self.takes:
            left, top = self.window[:2]
            for x, y in points:
                ImageDraw.Draw(self.image).rectangle((x - left - 3, y - top - 3, x - left + 3, y - top + 3), fill="black")

    def grab(self, box):
        left, top = self.window[:2]
        return self.image.crop((box[0] - left, box[1] - top, box[2] - left, box[3] - top))

    def surface(self, at):
        return self.kind

    def post_click(self, x, y, button="left", double=False):
        self.posted.append((x, y))
        self.show("window", [(x, y)])
        return True

    def post_stroke(self, points):
        self.posted.append(points)
        self.show("window", points)
        return True


@pytest.fixture
def window():
    def make(*takes, **kw):
        fake = OwnWindow(takes, **kw)
        control.use(fake)
        return fake

    yield make
    control.use(None)


def test_a_click_goes_straight_to_the_window(window):
    fake = window("window")
    result = server.mouse_click(400, 300)
    assert result["ok"] and result["used_your_mouse"] is False and result["at"] == [400, 300]
    assert fake.events == [] and fake.pen.taps == []


def test_a_window_deaf_to_messages_is_clicked_with_the_pen_and_remembered(window):
    fake = window("pen", kind="Deaf|Surface")
    assert server.mouse_click(400, 300)["by"] == "pen"
    assert len(fake.posted) == 1
    assert server.mouse_click(500, 300)["by"] == "pen"
    assert len(fake.posted) == 1  # what worked is tried first the next time
    assert not any(e[0] in ("move", "down") for e in fake.events)


def test_a_click_that_shows_nothing_says_so_and_still_leaves_the_mouse(window):
    fake = window()
    result = server.mouse_click(400, 300)
    assert result["used_your_mouse"] is False and result["note"]
    assert not any(e[0] == "move" for e in fake.events)


def test_the_real_mouse_is_put_back_at_once_where_nothing_else_exists():
    fake = FakeInput(image=paint_like())
    fake.position = (700, 700)
    waits = []
    fake.sleep = waits.append
    control.use(fake)
    try:
        result = server.mouse_click(400, 300, look=False)
    finally:
        control.use(None)
    assert result["used_your_mouse"] is True and fake.position == (700, 700)
    # There, click and back: no glide, and only milliseconds of waiting.
    assert [e for e in fake.events if e[0] == "move"] == [("move", 400, 300), ("move", 700, 700)]
    assert sum(waits) < 0.1


def test_look_brings_the_controls_after_the_action(window):
    window("window")
    server._given.update(window="", names=set())
    result = server.mouse_click(400, 300)
    assert result["screen"] == [{"id": 1, "name": "Save", "type": "Button", "at": [300, 70]},
                                {"id": 2, "name": "Brushes", "type": "Button", "at": [420, 70]}]
    assert not {"screen", "screen_changes"} & set(server.mouse_click(400, 300, look=False))
    assert server.press_keys("ctrl+s")["screen_changes"] == "none"  # only what is new since the last look


def test_shapes_and_points_are_drawn_in_one_call(window):
    fake = window("window")
    result = server.draw_strokes([{"circle": [500, 500, 200]}, {"rect": [100, 100, 200, 200]}, {"line": [0, 0, 1000, 1000]},
                                  {"ellipse": [500, 500, 300, 100]}, {"path": "M0 0 C100 0 200 100 300 300 Z"}, [[0, 0], [10, 10]]])
    assert result["ok"] and result["used_your_mouse"] is False and result["strokes"] == 6 and len(fake.posted) == 6
    assert server.draw_strokes([[0, 0], [500, 500]])["ok"]  # one bare list of points is one stroke
    wrong = server.draw_strokes([{"circle": [500, 500]}])
    assert wrong["ok"] is False and "circle" in wrong["error"]


def test_a_picture_falls_back_to_its_outlines_where_nothing_can_be_pasted(window):
    fake = window("window")
    result = server.draw_picture('<svg viewBox="0 0 10 10"><rect x="1" y="1" width="8" height="8" fill="red"/></svg>')
    assert result["ok"] and result["used_your_mouse"] is False and fake.posted


@pytest.mark.parametrize("svg, says", [("", "SVG"), ("<svg><rect></svg>", "line"), ("<svg viewBox='0 0 1 1'></svg>", "")])
def test_a_mistake_in_the_svg_is_said_and_nothing_is_touched(window, svg, says):
    fake = window("window")
    result = server.draw_picture(svg)
    assert result["ok"] is False and says.lower() in result["error"].lower() and not fake.posted and not fake.events


def test_a_window_moves_to_another_screen_by_number(window):
    fake = window("window")
    moved = []
    fake.to_screen = lambda number: moved.append(number) or True
    assert server.window_size(screen=2)["on_screen"] == 2
    fake.show = lambda state: True  # the window call, not the ink
    both = server.window_size("maximize", screen=1)
    assert both["window"] == "maximize" and both["on_screen"] == 1 and moved == [2, 1]
    assert server.window_size()["ok"] is False


def test_the_schemas_say_only_what_a_model_needs():
    tools = {t.name: t for t in server.mcp._tool_manager.list_tools()}
    assert sum(len(t.description) for t in tools.values()) < 7600
    for tool in tools.values():
        assert "title" not in tool.parameters and "null" not in str(tool.parameters), tool.name
        assert all(isinstance(p, dict) for p in tool.parameters["properties"].values())
    assert "items" in tools["draw_strokes"].parameters["properties"]["strokes"]


def test_a_click_that_shows_elsewhere_in_the_window_is_not_done_twice(window):
    fake = window("window", "pen")
    fake.show = lambda way, points: ImageDraw.Draw(fake.image).rectangle((700, 600, 760, 660), fill="black")  # a display far from the button
    result = server.mouse_click(400, 300)
    assert result["by"] == "window" and "note" not in result and fake.pen.taps == []


class Opening(OwnWindow):
    """A desktop where the person's window comes forward by itself while the app that was asked for is still starting."""

    def __init__(self):
        super().__init__(("window",))
        self.open, self.looks, self.work, self.real = {1: "Their browser"}, 0, 1, 1

    def app_windows(self):
        self.looks += 1
        if self.looks > 6:
            self.open[7] = "Untitled - Notepad"
        return list(self.open)

    def find_window(self, name):
        return 7 if name.lower() == "notepad" and 7 in self.open else 0

    def foreground_handle(self):
        return self.real

    def activate(self, hwnd, own=True):
        self.real = hwnd
        return True

    def set_work(self, hwnd):
        self.work = hwnd

    def foreground_title(self):
        return self.open[self.work]


def test_opening_an_app_never_takes_over_a_window_that_was_already_there(fake_windows):
    fake = Opening()
    control.use(fake)
    try:
        result = server.open_app("notepad")
    finally:
        control.use(None)
    assert result["verified"] and result["front"] == "Untitled - Notepad" and fake.work == 7


def test_the_brush_shown_under_the_persons_cursor_does_not_cut_the_page(window):
    fake = window("window")
    clean = control.find_canvas(fake)
    ImageDraw.Draw(fake.image).rectangle((180, 380, 184, 384), fill="black")
    assert control.find_canvas(fake) == clean
