from spino_tools import control, playbooks, routines, server

from test_control import FakeInput, paint_like


def test_each_app_finds_its_own_guide_before_the_general_ones():
    assert playbooks.find("Untitled - Paint")[0] == "paint"
    assert playbooks.find("mspaint")[0] == "paint"
    assert playbooks.find("البينت")[0] == "paint"
    assert playbooks.find("Document1 - Word")[0] == "word"
    assert playbooks.find("WhatsApp")[0] == "whatsapp"
    # WhatsApp Web in Chrome: the WhatsApp guide, not the browser's.
    assert playbooks.find("WhatsApp - Google Chrome")[0] == "whatsapp"
    assert playbooks.find("YouTube - Google Chrome")[0] == "browser"
    assert playbooks.find("Some unknown app") is None


def test_a_guide_comes_with_results_once_every_few_minutes():
    first = playbooks.for_front("Untitled - Paint", now=1000.0)
    assert first and first["app"] == "paint" and "Ctrl+E" in first["guide"]
    assert playbooks.for_front("Untitled - Paint", now=1100.0) is None
    assert playbooks.for_front("Untitled - Paint", now=1400.0) is not None


def test_the_person_can_add_or_replace_a_guide(data_dir):
    server.app_guide_save("krita", "B brush, E eraser, Ctrl+Shift+N new layer.", ["krita"])
    assert "B brush" in server.app_guide("krita")["guide"]
    (data_dir / "skills").mkdir(exist_ok=True)
    (data_dir / "skills" / "paint.md").write_text("apps: mspaint, paint\nMy own Paint tips.", encoding="utf-8")
    assert server.app_guide("paint")["guide"] == "My own Paint tips."
    assert server.app_guide("nothing-like-it")["ok"] is False


def test_the_screen_state_brings_the_guide_positions_and_screens():
    fake = FakeInput(image=paint_like())
    fake.screens = lambda: [{"box": [0, 0, 1920, 1080], "primary": True}, {"box": [1920, 0, 4480, 1440], "primary": False}]
    control.use(fake)
    try:
        state = server.screen_state()
    finally:
        control.use(None)
    assert state["controls"][0]["at"] == [300, 70]
    assert len(state["screens"]) == 2 and state["front_box"] == [100, 50, 1100, 850]
    # Each says where it lies, in words; "primary" was read by a model as "the only one I may use".
    assert all("primary" not in s for s in state["screens"]) and state["front_screen"] == 1
    assert [(s["screen"], s["where"]) for s in state["screens"]] == [(1, "main screen"), (2, "to the right of the main screen")]
    assert state["cursor_screen"] == 1


def test_a_window_on_the_second_screen_is_named_as_such():
    fake = FakeInput(window=(2000, 100, 3000, 900), image=paint_like())
    fake.screens = lambda: [{"box": [0, 0, 1920, 1080], "primary": True}, {"box": [1920, -300, 4480, 1140], "primary": False}]
    control.use(fake)
    try:
        state = server.screen_state()
    finally:
        control.use(None)
    assert state["front_screen"] == 2
    assert "Ctrl+E" in state["app_guide"]


def test_a_routine_can_be_made_of_plain_sentences():
    saved = server.routine_save("morning", "start the day", ["open Chrome on YouTube", "add gym to today's tasks"])
    assert saved["ok"]
    steps = server.routine_get("morning")["routine"]["steps"]
    assert steps == ["open Chrome on YouTube", "add gym to today's tasks"]
    assert routines.validate_steps([{"tool": "open_app", "args": {"name": "paint"}}])[0]["tool"] == "open_app"


def test_a_title_that_changes_by_itself_is_not_the_person_taking_over():
    fake = FakeInput(image=paint_like())
    titles = iter(["Untitled - Paint"] * 3 + ["*Untitled - Paint"] * 1000)
    fake.foreground_title = lambda: next(titles)
    control.use(fake)
    try:
        result = server.mouse_click(400, 300)
    finally:
        control.use(None)
    assert result["ok"] is True
