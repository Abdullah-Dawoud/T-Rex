import json
import math

import pytest
from PIL import Image, ImageDraw

from spino_tools import control, server


class FakeInput:
    """Records what the real mouse and keyboard would do."""

    def __init__(self, window=(100, 50, 1100, 850), image=None, apps=("mspaint",)):
        self.position = (0, 0)
        self.events: list[tuple] = []
        self.window = window
        self.image = image
        self.apps = set(apps)
        self.front = ""
        self.not_open_yet: set[str] = set()
        self.controls = [{"id": 1, "name": "Save", "type": "Button", "center": [300, 70]},
                         {"id": 2, "name": "Brushes", "type": "Button", "center": [420, 70]}]

    def move(self, x, y):
        self.position = (x, y)
        self.events.append(("move", x, y))

    def button(self, which, down):
        self.events.append(("down" if down else "up", which, *self.position))

    def wheel(self, clicks):
        self.events.append(("wheel", clicks))

    def key(self, vk, down):
        self.events.append(("key", vk, down))

    def cursor(self):
        return self.position

    def foreground_box(self):
        return self.window

    def foreground_title(self):
        return self.front or "Untitled - Paint"

    def grab(self, box):
        return self.image

    def sleep(self, seconds):
        pass

    def focus(self, app):
        is_paint = control.normalize(app) in {"paint", "mspaint", "بينت", "البينت", "الرسام"}
        if is_paint and "mspaint" in self.not_open_yet:
            self.not_open_yet.discard("mspaint")   # the first look finds it closed; once started, its window is there
            return False
        if is_paint and "mspaint" in self.apps:
            self.front = "Paint"
            return True
        return False

    def elements(self, limit):
        return self.controls[:limit]

    def drawn(self):
        """The points visited while the left button was down."""
        points, down = [], False
        for event in self.events:
            if event[0] == "down" and event[1] == "left":
                down = True
                points.append(event[2:])
            elif event[0] == "up" and event[1] == "left":
                down = False
            elif event[0] == "move" and down:
                points.append(event[1:])
        return points


def paint_like(width=1000, height=800, canvas=(40, 160, 640, 560)):
    """A grey app window with a toolbar and a white page, like Paint."""
    image = Image.new("RGB", (width, height), (230, 230, 230))
    draw = ImageDraw.Draw(image)
    draw.rectangle((0, 0, width, 120), fill=(250, 250, 250))  # a light toolbar: white-ish but full of icons
    for x in range(10, width, 40):
        draw.rectangle((x, 30, x + 20, 90), fill=(60, 60, 60))
    draw.rectangle(canvas, fill=(255, 255, 255))
    return image


@pytest.fixture
def fake_hands():
    fake = FakeInput(image=paint_like())
    control.use(fake)
    yield fake
    control.use(None)


def test_the_largest_white_box_is_found():
    grid = [[False] * 10 for _ in range(8)]
    for y in range(2, 7):
        for x in range(1, 8):
            grid[y][x] = True
    grid[0][0] = grid[0][1] = True
    assert control.largest_white_box(grid) == (1, 2, 8, 7)
    assert control.largest_white_box([]) is None


def test_the_canvas_is_found_inside_the_window(fake_hands):
    left, top, right, bottom = control.find_canvas(fake_hands)
    # canvas (40,160)-(640,560) in a window at (100,50): about (140,210)-(740,610), within one cell
    assert abs(left - 140) <= 6 and abs(top - 210) <= 6 and abs(right - 740) <= 12 and abs(bottom - 610) <= 12


CIRCLE = [[[round(500 + 500 * math.cos(i / 36 * math.pi)), round(500 + 500 * math.sin(i / 36 * math.pi))] for i in range(73)]]


def test_a_circle_is_drawn_round_on_the_canvas(fake_hands):
    result = json.loads(json.dumps(server.draw_strokes(CIRCLE, "paint")))
    assert result["ok"] and result["strokes"] == 1
    points = fake_hands.drawn()
    assert len(points) > 60
    xs, ys = [p[0] for p in points], [p[1] for p in points]
    cx, cy = (min(xs) + max(xs)) / 2, (min(ys) + max(ys)) / 2
    radii = [((x - cx) ** 2 + (y - cy) ** 2) ** 0.5 for x, y in points]
    assert max(radii) - min(radii) < 6  # round
    left, top, right, bottom = result["area"]
    assert left <= min(xs) and max(xs) <= right and top <= min(ys) and max(ys) <= bottom  # on the page, not the toolbar
    assert abs(cx - (left + right) / 2) < 3 and abs(cy - (top + bottom) / 2) < 3  # centred


def test_free_strokes_are_scaled_into_the_canvas(fake_hands):
    result = server.draw_strokes([[[0, 0], [1000, 0], [1000, 1000]], [[500, 500], [600, 600]]])
    assert result["ok"] and result["strokes"] == 2
    assert server.draw_strokes([])["ok"] is False


def test_without_a_white_page_it_draws_in_the_middle_of_the_window():
    fake = FakeInput(image=Image.new("RGB", (1000, 800), (40, 40, 40)))
    control.use(fake)
    try:
        assert server.draw_strokes([[[0, 0], [1000, 0], [1000, 1000], [0, 1000], [0, 0]]])["area"] == [
            100 + 1000 // 6, 50 + 800 // 4, 1100 - 1000 // 6, 850 - 800 // 8]
    finally:
        control.use(None)


def test_an_app_that_never_opens_is_reported(fake_hands, fake_windows, monkeypatch):
    monkeypatch.setattr(control.time, "monotonic", iter(range(0, 1000, 5)).__next__)
    result = server.draw_strokes(CIRCLE, app="calculator")  # started (by its name), but no window comes
    assert result["ok"] is False and "no window" in result["error"] and len(fake_windows.started) == 1


def test_keys_are_pressed_and_released_in_order(fake_hands):
    assert server.press_keys("ctrl+s")["ok"]
    assert fake_hands.events == [("key", 0x11, True), ("key", 0x53, True), ("key", 0x53, False), ("key", 0x11, False)]


@pytest.mark.parametrize("shortcut", ["win+r", "Win+R", "ctrl+shift+esc", "win+x"])
def test_shortcuts_that_open_a_command_prompt_are_refused(fake_hands, shortcut):
    assert server.press_keys(shortcut)["ok"] is False
    assert not fake_hands.events


def test_a_control_is_clicked_by_name_with_the_real_mouse(fake_hands):
    listed = server.window_controls()
    assert listed["ok"] and [c["name"] for c in listed["controls"]] == ["Save", "Brushes"]
    result = server.click_control("save")
    assert result["ok"] and result["control"] == "Save"
    assert ("down", "left", 300, 70) in fake_hands.events
    assert server.click_control("Print")["ok"] is False


def test_a_control_that_isnt_there_is_never_guessed_and_the_nearest_names_come_back(fake_hands, monkeypatch):
    clock = iter(range(0, 1000))
    monkeypatch.setattr(control.time, "monotonic", lambda: next(clock))
    result = server.click_control("Brush")
    # A partial name still finds the one control it fits.
    assert result["ok"] and result["control"] == "Brushes"
    before = len(fake_hands.events)
    missing = server.click_control("Saving options")
    assert missing["ok"] is False and "Save" in missing["nearest"]
    assert len(fake_hands.events) == before   # nothing was clicked


def test_every_action_says_what_is_in_front_after_it(fake_hands):
    result = server.press_keys("ctrl+s")
    assert result["ok"] and "front" in result


def test_clicks_drags_and_scroll(fake_hands):
    assert server.mouse_click(10, 20, "right")["ok"]
    assert ("down", "right", 10, 20) in fake_hands.events
    assert server.mouse_click(10, 20, "side")["ok"] is False
    assert server.mouse_drag(0, 0, 50, 50)["ok"]
    assert server.scroll(3) == {"ok": True, "scrolled": 3}


# ── sharing the mouse with the person ──

class PersonMovesMouse(FakeInput):
    """The person grabs the mouse after Spino has moved it a few times."""

    def __init__(self, after=5, **kw):
        super().__init__(**kw)
        self.after = after

    def move(self, x, y):
        super().move(x, y)
        moves = sum(1 for e in self.events if e[0] == "move")
        if moves == self.after:
            self.position = (5, 5)  # the person's hand, somewhere else


def test_where_only_the_real_mouse_works_spino_lets_go_when_the_person_moves_it_and_then_finishes():
    fake = PersonMovesMouse(image=paint_like())
    fake.position = (700, 700)
    control.use(fake)
    try:
        result = server.draw_strokes(CIRCLE)
        assert result["ok"] is True and result["used_your_mouse"] is True
        # It let go the moment the person's hand moved, then drew the whole circle in one go.
        downs, ups = (sum(1 for e in fake.events if e[0] == kind) for kind in ("down", "up"))
        assert downs == ups <= 2
        assert len(fake.drawn()) > 60
        # And the cursor stays where the person put it, not where Spino found it at first.
        assert fake.position == (5, 5)
    finally:
        control.use(None)


class NeverLetsGo(FakeInput):
    """The person holds a mouse button the whole time."""

    def held(self):
        return True


def test_a_button_the_person_holds_is_never_fought(monkeypatch):
    clock = iter(range(0, 100000, 3))
    monkeypatch.setattr(control.time, "monotonic", lambda: next(clock))
    fake = NeverLetsGo(image=paint_like())
    control.use(fake)
    try:
        result = server.mouse_click(400, 400)
        assert result["ok"] is False and result["paused"] is True
        assert not any(e[0] == "down" for e in fake.events)
    finally:
        control.use(None)


def test_switching_windows_mid_click_makes_spino_wait_then_click(fake_hands):
    calls = {"n": 0}
    original = fake_hands.foreground_title

    def title():
        calls["n"] += 1
        return original() if calls["n"] < 3 else "Something else"

    fake_hands.foreground_title = title
    result = server.mouse_click(400, 400)
    assert result["ok"] is True
    assert sum(1 for e in fake_hands.events if e[0] == "down") == 1


def test_the_cursor_goes_back_where_the_person_left_it(fake_hands):
    fake_hands.position = (123, 456)
    assert server.mouse_click(400, 300)["ok"]
    assert fake_hands.position == (123, 456)
    assert ("down", "left", 400, 300) in fake_hands.events


class PostsToWindows(FakeInput):
    """An app that takes Spino's own mouse messages, so the person's cursor never moves."""

    def __init__(self, **kw):
        super().__init__(**kw)

    def grab(self, box):
        return self.image.copy() if self.image is not None else None

    def invoke(self, name):
        return name.lower() == "save"


class OwnMouse(PostsToWindows):
    """An app that takes Spino's own clicks and strokes (sent to its window), and draws them on its page."""

    def __init__(self, takes=True, **kw):
        super().__init__(**kw)
        self.takes = takes
        self.posted: list[tuple] = []

    def grab(self, box):
        return self.image.crop(box)  # the window sits at the screen's corner here

    def post_click(self, x, y, button="left", double=False):
        self.posted.append(("click", x, y))
        if self.takes:
            ImageDraw.Draw(self.image).rectangle([x - 120, y - 120, x - 100, y - 100], fill="black")
        return True

    def post_stroke(self, points):
        self.posted.append(("stroke", len(points)))
        if self.takes:
            ImageDraw.Draw(self.image).line([(x, y) for x, y in points], fill="black", width=3)
        return True


def test_a_click_goes_to_spinos_window_without_the_persons_mouse():
    fake = OwnMouse(image=paint_like())
    fake.window = (0, 0, 1000, 800)
    fake.position = (900, 900)
    control.use(fake)
    try:
        result = server.mouse_click(400, 300)
        assert result["ok"] and result["used_your_mouse"] is False
        assert fake.posted == [("click", 400, 300)]
        assert not [e for e in fake.events if e[0] in ("move", "down")]
        assert fake.position == (900, 900)
    finally:
        control.use(None)


def test_an_app_that_ignores_spinos_own_click_gets_the_real_mouse_once():
    fake = OwnMouse(takes=False, image=paint_like())
    fake.position = (900, 900)
    control.use(fake)
    try:
        result = server.mouse_click(400, 300)
        assert result["ok"] and result["used_your_mouse"] is True
        assert sum(1 for e in fake.events if e[0] == "down") == 1
        assert fake.position == (900, 900)
    finally:
        control.use(None)


def test_a_drawing_goes_to_spinos_window_without_the_persons_mouse():
    fake = OwnMouse(image=paint_like())
    fake.window = (0, 0, 1000, 800)
    fake.position = (900, 900)
    control.use(fake)
    try:
        result = server.draw_strokes(CIRCLE)
        assert result["ok"] and result["used_your_mouse"] is False
        assert fake.posted and fake.posted[0][0] == "stroke"
        assert not fake.drawn()
    finally:
        control.use(None)


def test_keys_go_to_spinos_window_and_the_persons_window_comes_back(fake_hands):
    fake_hands.work = 7
    fake_hands.front_handle = 9
    fake_hands.activated = []
    fake_hands.work_handle = lambda: fake_hands.work
    fake_hands.foreground_handle = lambda: fake_hands.front_handle

    def activate(hwnd, as_work=True):
        fake_hands.activated.append(hwnd)
        fake_hands.front_handle = hwnd
        return True

    fake_hands.activate = activate
    assert server.press_keys("ctrl+s")["ok"]
    assert fake_hands.activated == [7, 9]
    assert [e for e in fake_hands.events if e[0] == "key"]


def test_drawing_moves_the_real_mouse_along_each_stroke(fake_hands):
    fake_hands.position = (5, 5)
    result = server.draw_strokes(CIRCLE)
    assert result["ok"] and result["used_your_mouse"] is True
    assert len(fake_hands.drawn()) > 60                # the pointer itself went along the stroke with the button down
    assert fake_hands.position == (5, 5)               # and was given back where the person left it


def test_a_button_is_pressed_through_the_window_before_any_mouse_is_used():
    fake = PostsToWindows(image=paint_like())
    control.use(fake)
    try:
        result = server.click_control("save")
        assert result["ok"] and result["used_your_mouse"] is False and result["at"] == [300, 70]
        assert not any(e[0] == "down" for e in fake.events)
    finally:
        control.use(None)


def test_spino_waits_for_paint_to_finish_opening_before_drawing(fake_hands, monkeypatch):
    seen = iter([None, None, (40, 160, 640, 560), (41, 160, 640, 560)])
    monkeypatch.setattr(control, "find_canvas", lambda io: next(seen, (41, 160, 640, 560)))
    sleeps = []
    fake_hands.sleep = sleeps.append
    box = control.hands().drawing_area("paint")
    assert box == (41, 160, 640, 560)
    assert len(sleeps) >= 3 and max(sleeps) <= 0.05  # it looked again and again, quickly, before it trusted the page


def test_a_paint_that_never_shows_a_page_is_reported_not_drawn_on(fake_hands, monkeypatch):
    monkeypatch.setattr(control, "find_canvas", lambda io: None)
    clock = iter(range(0, 1000))
    monkeypatch.setattr(control.time, "monotonic", lambda: next(clock))
    result = server.draw_strokes(CIRCLE, app="paint")
    assert result["ok"] is False and "isn't ready" in result["error"]
    assert not fake_hands.drawn()


# ── knowing what is open ──

def test_an_app_that_is_already_open_comes_to_the_front_instead_of_opening_again(fake_hands, fake_windows):
    result = server.open_app("paint")
    assert result["ok"] and result["already_open"] is True
    assert fake_windows.started == [] and fake_hands.front == "Paint"


def test_a_site_in_a_named_browser_opens_as_a_tab_there(fake_hands, fake_windows):
    fake_windows.programs["chrome.exe"] = r"C:\Program Files\Google\Chrome\Application\chrome.exe"
    result = server.open_url("https://www.youtube.com", browser="chrome")
    assert result["ok"]
    assert fake_windows.started == [r"C:\Program Files\Google\Chrome\Application\chrome.exe https://www.youtube.com"]
    assert server.open_url("https://github.com", browser="chrome")["browser"] == "chrome"
    assert server.open_url("https://github.com", browser="opera")["ok"]          # not installed: the default browser
    assert fake_windows.started[-1] == "https://github.com"


def test_the_screen_state_lists_the_front_window_other_windows_and_controls(fake_hands):
    fake_hands.windows = lambda limit: [{"title": "Untitled - Paint", "app": "mspaint", "minimized": False},
                                        {"title": "YouTube - Google Chrome", "app": "chrome", "minimized": False}]
    state = server.screen_state()
    assert state["ok"] and state["front"] == {"title": "Untitled - Paint", "app": "mspaint"}
    assert [w["app"] for w in state["windows"]] == ["mspaint", "chrome"]
    assert [c["name"] for c in state["controls"]] == ["Save", "Brushes"]


def test_the_screen_state_marks_the_control_chosen_now(fake_hands):
    fake_hands.controls = [{"id": 1, "name": "One", "type": "Button", "center": [300, 70]},
                           {"id": 2, "name": "Two", "type": "Button", "center": [420, 70], "selected": True}]
    controls = server.screen_state()["controls"]
    assert "selected" not in controls[0]
    assert controls[1]["selected"] is True


def test_a_window_is_maximized_minimized_or_restored(fake_hands):
    shown = []
    fake_hands.show = lambda state: shown.append(state) or True
    assert server.window_size("Maximize")["ok"]
    assert server.window_size("minimize")["ok"]
    assert shown == ["maximize", "minimize"]
    assert server.window_size("bigger")["ok"] is False


def test_without_a_window_call_the_systems_shortcut_is_pressed(fake_hands):
    result = server.window_size("maximize")
    assert result["ok"] and result["by"]
    assert any(event[0] == "key" for event in fake_hands.events)


def test_the_window_text_is_read_for_the_model(fake_hands):
    fake_hands.text = lambda limit: "Inbox\nMeeting moved to Monday"[:limit]
    result = server.read_screen_text()
    assert result["ok"] and "Meeting moved" in result["text"] and result["window"]


def test_a_window_with_no_text_says_so(fake_hands):
    fake_hands.text = lambda limit: ""
    result = server.read_screen_text()
    assert result["ok"] is False and result["error"]


def test_one_call_clicks_a_control_and_then_the_item_that_opens_from_it(fake_hands):
    fake_hands.controls.append({"id": 3, "name": "Size", "type": "Button", "center": [500, 70]})
    pressed = []

    def invoke(name):
        pressed.append(name)
        if name == "Size":   # the list opens: its items appear
            fake_hands.controls.append({"id": 4, "name": "8 px", "type": "ListItem", "center": [500, 200]})
        return True

    fake_hands.invoke = invoke
    result = server.click_control("Size", then=["8 px"])
    assert result["ok"] and result["clicked"] == ["Size", "8 px"]
    assert pressed == ["Size", "8 px"]


def test_a_control_is_set_to_a_value_in_one_step(fake_hands):
    fake_hands.controls.append({"id": 3, "name": "Width", "type": "Edit", "center": [600, 70]})
    fake_hands.set_value = lambda name, value: name == "Width" and value == "12"
    result = server.set_control("Width", "12")
    assert result["ok"] and result["used_your_mouse"] is False
    # Where the app can't set it directly: clicked, everything selected, the value typed.
    fake_hands.set_value = lambda name, value: False
    typed = []
    import spino_tools.apps as apps_module
    original = apps_module.type_text
    apps_module.type_text = lambda text: typed.append(text) or {"ok": True, "typed": text}
    try:
        result = server.set_control("Width", "20")
    finally:
        apps_module.type_text = original
    assert result["ok"] and typed == ["20"] and result["used_your_mouse"] is True
