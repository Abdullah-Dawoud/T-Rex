"""WhatsApp's window worked through its controls, against a small stand-in for it: nothing here touches a real WhatsApp."""

import urllib.parse
from types import SimpleNamespace

import pytest

from spino_tools import apps, contacts, server, whatsapp, whatsapp_window

PEOPLE = {"Sara Ahmed": "sara.a", "Sara Work": "sara_w", "Amr": "3mr", "Mona": "mona1"}


class Node:
    def __init__(self, app, kind, name, box, depth, value="", act=None):
        self.app, self.kind, self.name, self.box, self.depth, self.value, self.act = app, kind, name, box, depth, value, act
        self.in_page, self.parent, self.children = True, None, 0
        self.field = "message" if box[0] >= 400 else kind

    def press(self):
        self.act() if self.act else None
        return True

    def focus(self):
        self.app.focused = self.field
        return True


class FakeWhatsApp:
    """A page 1000 wide: the chats at the left, the open chat at the right."""

    mirrored = False  # an Arabic WhatsApp: the chats at the right

    def __init__(self, results=None):
        self.query, self.open, self.text, self.focused, self.details, self.sent = "", "", "", "", False, []
        self.results = results or {}
        self.by_number = {"201001234567": "Mona"}

    def listed(self):
        return self.results.get(self.query, [n for n in PEOPLE if self.query.lower() in n.lower()]) if self.query else list(PEOPLE)

    def rows(self):
        return [(name, 160 + 100 * i + (60 if self.query else 0)) for i, name in enumerate(self.listed())]

    def nodes(self, full=False):
        n = [Node(self, "Document", "WhatsApp", (0, 0, 1000, 800), 1),
             Node(self, "Edit", "", (60, 80, 300, 110), 3, self.query),
             Node(self, "Button", "end", (305, 75, 340, 115), 3, act=lambda: setattr(self, "query", "")),
             Node(self, "DataGrid", "list", (0, 150, 400, 5000), 3)]
        if self.query:
            n += [Node(self, "DataItem", "Chats", (0, 150, 400, 210), 4), Node(self, "Text", "Chats", (20, 160, 380, 190), 5)]
        for name, y in self.rows():
            n += [Node(self, "DataItem", f"{name} Yesterday hi", (0, y, 400, y + 90), 4),
                  Node(self, "DataItem", f"{name} Yesterday", (110, y + 10, 380, y + 40), 6)]
        if self.open:
            n += [Node(self, "Button", f"Info {self.open}", (410, 0, 700, 80), 3, act=lambda: setattr(self, "details", True)),
                  Node(self, "Text", self.open, (480, 20, 600, 50), 3),
                  Node(self, "Edit", "Type", (520, 740, 900, 770), 3, self.text + "\n")]
        if self.details:
            n.append(Node(self, "Text", "@" + PEOPLE.get(self.open, "nobody"), (700, 300, 800, 320), 4))
        for node in n if self.mirrored else []:
            left, up, right, down = node.box
            node.box = (1000 - right, up, 1000 - left, down)
        return n

    def work_handle(self):
        return 1

    def program_of(self, window):
        return "whatsapp.root"

    def foreground_title(self):
        return "WhatsApp"

    def elements(self, limit):
        return []

    # the hands
    def focus(self, app):
        return True

    def sleep(self, seconds):
        pass


@pytest.fixture
def app(monkeypatch, fake_windows):
    fake = FakeWhatsApp()

    class Hands:
        io = fake

        def _in_panel(self):
            return False

        def still_there(self):
            pass

        def own_keyboard(self):
            import contextlib
            return contextlib.nullcontext()

        def click(self, at):
            assert (at[0] > 600) == fake.mirrored
            fake.open = next(name for name, y in fake.rows() if y < at[1] < y + 90)
            fake.text = ""
            return {"ok": True}

        def keys(self, shortcut):
            if shortcut == "enter" and fake.focused == "message":
                fake.sent.append((fake.open, fake.text))
                fake.text = ""
            elif shortcut == "enter" and fake.listed():
                fake.open, fake.text = fake.listed()[0], ""
            elif shortcut == "delete":
                fake.text = ""
            elif shortcut == "esc":
                fake.details = False
            return {"ok": True}

    def put(text, until=None):
        if fake.focused == "message":
            fake.text = text
        else:
            fake.query = text
        return True

    def start(link):
        query = urllib.parse.parse_qs(urllib.parse.urlparse(link).query)
        if query["phone"][0] in fake.by_number:
            fake.open = fake.by_number[query["phone"][0]]
            fake.text = query.get("text", [fake.text])[0]

    monkeypatch.setattr(whatsapp_window, "_right_to_left", False)
    monkeypatch.setattr(server.control, "hands", Hands)
    monkeypatch.setattr(whatsapp, "_window", lambda: whatsapp_window.Window(Hands()))
    monkeypatch.setattr(apps, "paste_text", put)
    monkeypatch.setattr(apps, "type_text", put)
    monkeypatch.setattr(fake_windows, "start", start)
    return fake


def test_a_saved_username_is_used_as_saved_and_its_chat_checked(app):
    contacts.save("sara", aliases=["سارة"], usernames=["sara_w"])
    app.results["sara_w"] = ["Sara Ahmed", "Sara Work"]  # someone else comes first
    result = whatsapp.draft_message("سارة", "line one\nline two")
    assert result["ok"] and result["to"] == "sara" and result["chat"] == "Sara Work" and not result["sent"]
    assert app.open == "Sara Work" and app.text == "line one\nline two" and app.sent == []


def test_a_saved_number_never_takes_the_chat_that_was_open_before(app):
    contacts.save("mom", whatsapp=["+201001234567"])
    app.open = "Amr"
    assert whatsapp.draft_message("mom", "hi")["chat"] == "Mona"
    app.open, app.text = "Amr", "hi"
    whatsapp.store.write_json(whatsapp.CHATS, {})
    assert whatsapp.draft_message("mom", "hi")["chat"] == "Mona" and app.open == "Mona"


def test_a_name_that_is_not_saved_is_found_in_whatsapp(app):
    contacts.save("Someone", whatsapp=["+201001234567"])
    result = whatsapp.draft_message("amr", "hello")
    assert result["ok"] and not result["saved_contact"] and app.open == "Amr" and app.text == "hello"


def test_two_chats_that_fit_are_asked_about_and_nothing_is_written(app):
    result = whatsapp.draft_message("sara", "hello")
    assert result["needs_choice"] and result["chats"] == ["Sara Ahmed", "Sara Work"] and app.text == ""


def test_sending_needs_the_same_chat_and_text(app):
    app.results["3mr"] = ["Amr"]
    contacts.save("amr", usernames=["3mr"])
    asked = server.whatsapp_draft("amr", "hello")["needs_confirmation"]
    assert asked["text"] == "hello" and app.sent == []
    app.open = "Mona"
    assert not server.spino_confirm_send(**asked)["ok"] and app.sent == []
    app.open = "Amr"
    assert not server.spino_confirm_send(asked["to"], "hello you")["ok"] and not server.spino_confirm_send("Mona", "hello")["ok"] and app.sent == []
    assert server.spino_confirm_send(**asked)["sent"] and app.sent == [("Amr", "hello")]


def test_a_newer_draft_says_that_the_earlier_one_was_never_sent(app):
    first = server.whatsapp_draft("amr", "one")["needs_confirmation"]
    second = server.whatsapp_draft("mona", "two")
    assert "Amr" in second["not_sent"]
    assert not server.spino_confirm_send(**first)["ok"] and app.sent == []


def test_nothing_but_the_yes_sends_the_drafted_message(app):
    server.whatsapp_draft("amr", "hello")
    assert "card" in server.press_keys("enter")["error"] and "card" in server.press_keys("tab space")["error"]
    assert "card" in server.type_text("more\n")["error"]
    assert "card" in server.mouse_click(950, 755)["error"] and "card" in server.mouse_drag(950, 755, 960, 755)["error"]
    assert not server._would_send((700, 300)) and app.sent == [] and app.text == "hello"
    app.mirrored = True
    assert "card" in server.mouse_click(50, 755)["error"] and not server._would_send((950, 755))
    server.spino_cancel_send()
    assert not server._would_send()


def test_an_arabic_whatsapp_is_worked_as_in_a_mirror(app):
    app.mirrored, app.open = True, "Sara Ahmed"
    result = whatsapp.draft_message("Sara Work", "hello")
    assert result["ok"] and app.open == "Sara Work" and app.text == "hello"


def test_what_the_person_had_typed_comes_back(app):
    app.open, app.text = "Amr", "my own words"
    result = whatsapp.draft_message("amr", "hello")
    assert app.text == "hello" and result["was_typed_there"] == "my own words"


def test_reading_a_chat_leaves_what_is_typed_in_it(app):
    contacts.save("mom", whatsapp=["+201001234567"])
    app.open, app.text = "Amr", "my own words"
    assert whatsapp.read_chat("mom")["chat"] == "Mona" and app.text == "my own words"


def test_a_username_no_chat_confirms_is_never_written_to(app):
    contacts.save("sara", usernames=["sara_z"])
    app.results["sara_z"] = ["Sara Ahmed", "Sara Work"]
    result = whatsapp.draft_message("sara", "hello")
    assert not result["ok"] and result["chats"] == ["Sara Ahmed", "Sara Work"] and app.text == ""


def test_a_chats_name_is_told_from_its_time_and_signs():
    row = lambda line: whatsapp_window.Row(line, (0, 0))  # noqa: E731
    assert row("Ahmed Ali 12:33 am").name() == row("Ahmed Ali 12/12/2026").name() == row("Ahmed Ali Yesterday").name() == "Ahmed Ali"
    assert row("أحمد علي ١٢:٣٣ م").name() == row("أحمد علي أمس").name() == "أحمد علي"
    assert row("Mona ❤ 10:05").is_called("Mona") and not row("Ahmed Ali 10:05").is_called("Ahmed")
    assert [r.line for r in whatsapp_window._fitting([row("Ahmed Ali 10:05"), row("Ahmed 9:00")], "Ahmed")] == ["Ahmed 9:00"]


def test_a_draft_inside_a_chain_still_waits_for_the_yes(app):
    result = server.do_steps([{"do": "whatsapp_draft", "contact": "amr", "text": "hey"}])
    assert result["needs_confirmation"]["text"] == "hey" and app.sent == []


def test_names_that_only_look_alike_are_other_people():
    contacts.save("عمرو")
    contacts.save("abdalla", aliases=["عبدالله"])
    assert contacts.find("عمر") == [] and contacts.find("amr") == []
    assert contacts.find("عبد الله")[0]["full_name"] == "abdalla"
