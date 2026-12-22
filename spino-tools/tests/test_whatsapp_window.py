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

    def press(self):
        self.act() if self.act else None
        return True

    def focus(self):
        self.app.focused = self.kind if self.box[0] < 400 else "message"
        return True


class FakeWhatsApp:
    """A page 1000 wide: the chats at the left, the open chat at the right."""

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
            n.append(Node(self, "Text", "@" + PEOPLE[self.open], (700, 300, 800, 320), 4))
        return n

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

        def own_keyboard(self):
            import contextlib
            return contextlib.nullcontext()

        def click(self, at):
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

    def put(text):
        if fake.focused == "message":
            fake.text = text
        else:
            fake.query = text
        return True

    def start(link):
        query = urllib.parse.parse_qs(urllib.parse.urlparse(link).query)
        if query["phone"][0] in fake.by_number:
            fake.open, fake.text = fake.by_number[query["phone"][0]], query["text"][0]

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
    assert not server.spino_confirm_send()["ok"] and app.sent == []
    app.open = "Amr"
    assert server.spino_confirm_send()["sent"] and app.sent == [("Amr", "hello")]


def test_a_draft_inside_a_chain_still_waits_for_the_yes(app):
    result = server.do_steps([{"do": "whatsapp_draft", "contact": "amr", "text": "hey"}])
    assert result["needs_confirmation"]["text"] == "hey" and app.sent == []


def test_names_that_only_look_alike_are_other_people():
    contacts.save("عمرو")
    contacts.save("abdalla", aliases=["عبدالله"])
    assert contacts.find("عمر") == [] and contacts.find("amr") == []
    assert contacts.find("عبد الله")[0]["full_name"] == "abdalla"
