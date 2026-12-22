from spino_tools import uia


class SlowToggle:
    """A web page's box: its state changes a few looks after it was toggled."""

    def __init__(self, delay, states=2):
        self.state, self.pending, self.delay, self.states, self.presses = 0, 0, delay, states, 0

    @property
    def CurrentToggleState(self):
        if self.pending:
            self.pending -= 1
            if not self.pending:
                self.state = (self.state + 1) % self.states
        return self.state

    def Toggle(self):
        self.presses += 1
        self.pending = self.delay


def test_a_box_that_answers_late_is_ticked_once(monkeypatch):
    toggle = SlowToggle(delay=4)
    monkeypatch.setattr(uia.Node, "_pattern", lambda self, *_: toggle)
    assert uia.Node.__new__(uia.Node).tick(True)
    assert toggle.presses == 1 and toggle.state == 1


def test_a_box_already_right_is_left_alone(monkeypatch):
    toggle = SlowToggle(delay=1)
    monkeypatch.setattr(uia.Node, "_pattern", lambda self, *_: toggle)
    assert uia.Node.__new__(uia.Node).tick(False)
    assert toggle.presses == 0
