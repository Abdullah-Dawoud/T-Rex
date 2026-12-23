"""Which window Spino's hands work in, against a small stand-in for Windows: no real window is touched."""

import sys
import time

import pytest

from spino_tools import control, live

pytestmark = pytest.mark.skipif(sys.platform != "win32", reason="Windows")


class Desk(control.WindowsInput):
    """windows: number -> (title, process), front first."""

    def __init__(self, windows):
        super().__init__()
        self.open, self.quiet = dict(windows), 60.0
        self.front = next(iter(windows))

    def alive(self, hwnd):
        return hwnd in self.open

    def foreground_handle(self):
        return self.front

    def _each_window(self):
        return iter([self.front, *(w for w in self.open if w != self.front)] if self.front in self.open else list(self.open))

    def _app_window(self, hwnd):
        return hwnd in self.open

    def _top_app_window(self):
        return next(iter(self.open), 0)

    def _root(self, hwnd):
        return hwnd

    _root_owner = _root

    def _pid(self, hwnd):
        return self.open.get(hwnd, ("", 0))[1]

    def _title_of(self, hwnd):
        return self.open.get(hwnd, ("", 0))[0]

    def program_of(self, hwnd):
        return "program" + str(self._pid(hwnd))

    def same_window(self, a, b):
        return a == b

    def idle_seconds(self):
        return self.quiet

    def activate(self, hwnd, as_work=True):
        self.front = hwnd
        return True


@pytest.fixture
def desk(monkeypatch):
    monkeypatch.setattr(live, "_requested", lambda: False)
    return Desk({1: ("Word", 10), 2: ("Notes", 20)})


def test_spinos_window_stays_its_own_while_the_person_goes_elsewhere(desk):
    desk.set_work(1)
    desk.open[3], desk.front, desk.quiet = ("Game", 30), 3, 0.0
    assert desk.work_handle() == 1 and desk.gone() == ""


def test_nothing_is_typed_when_spinos_window_has_closed(desk):
    desk.set_work(1)
    del desk.open[1]
    desk.front = 2
    with pytest.raises(RuntimeError, match="Word"):
        control.Hands(desk).still_there()
    desk.set_work(2)
    control.Hands(desk).still_there()


def test_a_window_its_program_opened_takes_the_place_of_a_closed_one(desk):
    desk.set_work(1)
    desk.open[4] = ("Word - letter", 10)
    del desk.open[1]
    desk.front = 2
    assert desk.work_handle() == 4 and desk.gone() == ""


def test_a_send_on_the_side_leaves_every_window_as_it_was(desk):
    desk.set_work(1)
    desk.front = 2
    with desk.aside():
        desk.set_work(2)
        desk.open[5], desk.front = ("WhatsApp", 50), 5
        desk.set_work(5)
    assert desk.work_handle() == 1 and desk.front == 2


def test_the_keyboard_is_taken_only_in_a_pause_of_the_persons_typing():
    class Typing:
        until = time.monotonic() + 0.3

        def idle_seconds(self):
            return 0.0

        def keys_touched(self):
            return time.monotonic() < self.until

        def sleep(self, seconds):
            time.sleep(seconds)
    began = time.monotonic()
    control.let_type(Typing())
    assert 0.6 < time.monotonic() - began < 1.5


def test_a_number_never_means_another_control():
    class Shown:
        def __init__(self, *elements):
            self.elements_now = elements

        def elements(self, limit):
            return [dict(e) for e in self.elements_now]

        def foreground_title(self):
            return "Window"

        def sleep(self, seconds):
            pass
    one, two = ({"name": "OK", "type": "Button", "center": [10, y], "key": (y,)} for y in (10, 20))
    hands = control.Hands(Shown(one, two))
    second = control.remember_elements(hands.io.elements(9))[1]["id"]
    hands.io.elements_now = (two,)
    assert control.find_fresh(hands, None, second, 0)["key"] == (20,)
    hands.io.elements_now = ({**one, "name": "Delete"},)
    with pytest.raises(control.NotThere):
        control.find_fresh(hands, None, second, 0)


def test_shortcuts_with_a_comma_or_a_plus():
    assert control.key_presses("ctrl+,") == [[0x11, 0xBC]] and len(control.key_presses("ctrl++")) == 1
    assert len(control.key_presses("down, down, enter")) == 3
