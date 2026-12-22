"""WhatsApp's own window (the desktop app), worked through its controls: finds a person's chat, opens it, writes in it and reads it.

Nothing here waits a fixed time: every step goes on the moment the window shows that the one before it is done. It never depends on the
language WhatsApp is in: the search field, the rows and the message field are told by where they are and how they are built. A chat is
taken for open only when its own heading says so, so text never lands in another person's chat.
"""

from __future__ import annotations

import re
import time
from dataclasses import dataclass
from typing import Any, Callable

from . import apps, live
from .textnorm import normalize

_GAPS = re.compile(r"[\s\-_.’'\u200e\u200f\u202a-\u202e\u2066-\u2069]+")


def squash(text: str) -> str:
    """A name without spaces, dashes and direction marks: "عبد الله" and "عبدالله" are one name."""
    return _GAPS.sub("", normalize(text))


class NotFound(LookupError):
    """No chat for this name; `choices` holds the ones that came near."""

    def __init__(self, message: str, choices: list[str] | None = None) -> None:
        super().__init__(message)
        self.choices = choices or []


@dataclass
class Row:
    """A chat in the list: what its first line says (the name, then the time), and where to press it."""

    line: str
    at: tuple[int, int]

    def names(self) -> list[str]:
        """The line without its time, which may be one to three words ("Yesterday", "12:33 am")."""
        words = self.line.split()
        return [" ".join(words[:len(words) - cut]) for cut in range(0, 4) if len(words) > cut]

    def name(self) -> str:
        words = self.line.split()
        if len(words) > 2 and re.fullmatch(r"\W*(am|pm|ص|م)\W*", words[-1], re.I):
            return " ".join(words[:-2])
        return " ".join(words[:-1]) if len(words) > 1 else self.line


class Window:
    def __init__(self, hands: Any) -> None:
        self.hands = hands
        self.io = hands.io

    # ── what it shows ──

    def _page(self) -> list[Any]:
        return [n for n in self.io.nodes(full=True) if n.in_page or n.kind == "Document"]

    @staticmethod
    def _fields(page: list[Any]) -> tuple[Any, Any]:
        """(the chat search, the message field of the open chat); None for one that isn't there."""
        edits = [n for n in page if n.kind == "Edit" and n.box[2] - n.box[0] > 20]
        if not edits or not page:
            return None, None
        top, bottom = page[0].box[1], page[0].box[3]
        low = [n for n in edits if n.box[1] > top + (bottom - top) * 0.55]
        message = max(low, key=lambda n: n.box[1]) if low else None
        rest = [n for n in edits if n is not message and n.box[1] < top + (bottom - top) * 0.45]
        search = min(rest, key=lambda n: n.box[0]) if rest else None
        if search is not None and message is not None and search.box[0] >= message.box[0]:
            search = None  # the search inside a chat, not the one for chats
        return search, message

    @staticmethod
    def _rows(page: list[Any]) -> list[Row]:
        """The chats listed now. A row with a picture before its name is a chat; headings and found messages have none."""
        grid = next((n for n in page if n.kind in ("DataGrid", "Table", "List")), None)
        if grid is None:
            return []
        rows: list[Row] = []
        top, bottom = page[0].box[1], page[0].box[3]
        current: Any = None
        for node in page[page.index(grid) + 1:]:
            if node.depth <= grid.depth:
                break
            if node.kind not in ("DataItem", "ListItem", "Text"):
                continue
            if node.depth == grid.depth + 1:
                current = node
                continue
            if current is None or not node.name:
                continue
            height = current.box[3] - current.box[1]
            indent = min(node.box[0] - current.box[0], current.box[2] - node.box[2] if node.box[0] - current.box[0] < 8 else 10 ** 6)
            if indent > height * 0.7:
                middle = (node.box[1] + node.box[3]) // 2
                if top < middle < bottom - 6:
                    rows.append(Row(node.name, ((node.box[0] + node.box[2]) // 2, middle)))
                current = None
        return rows

    @staticmethod
    def _title(page: list[Any], message: Any) -> str:
        """The name in the open chat's heading."""
        if message is None:
            return ""
        top, bottom = page[0].box[1], page[0].box[3]
        # The heading is a wide button at the top of the chat's side, with the name as the first text on it.
        heading: Any = None
        for node in page:
            left, up, right, down = node.box
            if up > top + (bottom - top) * 0.2 or right < message.box[0] - 130:
                continue
            if node.kind == "Button" and right - left > (down - up) * 1.6 and left < message.box[0] and right > message.box[0]:
                heading = node
            elif heading is not None and node.kind == "Text" and node.name and left >= heading.box[0] and right <= heading.box[2] + 2 and down <= heading.box[3]:
                return node.name
        return ""

    def open_title(self) -> str:
        page = self._page()
        return self._title(page, self._fields(page)[1])

    def _until(self, ready: Callable[[list[Any]], Any], seconds: float) -> Any:
        deadline = time.monotonic() + seconds
        while True:
            live.check()
            page = self._page()
            found = ready(page) if page else None
            if found:
                return found
            if time.monotonic() >= deadline:
                return None
            self.io.sleep(0.03)

    # ── finding and opening ──

    def show(self) -> None:
        """WhatsApp in front with its page loaded."""
        if not self.io.focus("whatsapp"):
            opened = apps.open_app("whatsapp")
            if not opened.get("ok"):
                raise RuntimeError("WhatsApp didn't open: " + str(opened.get("error", "")))
            self.hands.bring("whatsapp", wait=12.0)
        if not self._until(lambda page: self._fields(page)[0] or self._fields(page)[1], 15.0):
            raise RuntimeError("WhatsApp is open but shows no chats; it may be loading or need signing in on its own screen.")

    @staticmethod
    def _searched(page: list[Any]) -> bool:
        """Whether the list shows what a search found: it then begins with a heading, a row without a picture."""
        grid = next((n for n in page if n.kind in ("DataGrid", "Table", "List")), None)
        if grid is None:
            return False
        below = page[page.index(grid) + 1:][:2]
        return len(below) == 2 and below[0].depth == grid.depth + 1 and below[1].kind == "Text" and below[1].name == below[0].name

    def _search(self, words: str) -> list[Row]:
        field = self._fields(self._page())[0]
        if field is None:
            with self.hands.own_keyboard():
                self.hands.keys("esc")
            field = self._until(lambda page: self._fields(page)[0], 1.5)
            if field is None:
                raise RuntimeError("WhatsApp's chat search isn't on the screen.")
        if field.value.strip():  # an earlier search: its results would be taken for this one's
            self._clear_search()
            self._until(lambda page: not self._searched(page), 1.5)
        before = {r.line for r in self._rows(self._page())}
        with self.hands.own_keyboard():
            field.focus()
            self.hands.keys("ctrl+a")
            apps.type_text(words)
        # The earlier list stays a moment under the results' heading, then goes, then the results come: they count once the first one
        # is new, or once they stand still for longer than the earlier list ever stays.
        begun = steady = time.monotonic()
        last: list[str] = []
        while True:
            live.check()
            page = self._page()
            now, rows = time.monotonic(), self._rows(page)
            lines = [r.line for r in rows]
            if not self._searched(page):
                before.update(lines)
                steady = now
            if lines != last:
                last, steady = lines, now
            still = now - steady
            if rows and still > (0.1 if before and lines[0] not in before else 0.5):
                return rows
            if now - begun > (2.5 if not rows else 4.0):
                return rows if self._searched(page) else []
            self.io.sleep(0.03)

    def _clear_search(self) -> None:
        """The whole list of chats back, as the person had it: the small button at the end of the search field."""
        page = self._page()
        field = self._fields(page)[0]
        if field is None:
            return
        left, up, right, down = field.box
        end = next((n for n in page if n.kind == "Button" and 0 <= n.box[0] - right < 30 and n.box[1] <= (up + down) // 2 <= n.box[3]), None)
        if end is not None:
            end.press()

    def _opened(self, line: str, seconds: float) -> str:
        """The open chat's name once it is the one this row is about, or ""."""
        wanted = squash(line)

        def ready(page: list[Any]) -> str:
            title = self._title(page, self._fields(page)[1])
            return title if title and squash(title) in wanted else ""
        return self._until(ready, seconds) or ""

    def _open_first(self, row: Row) -> str:
        """Opens the first thing a search found, by Enter in the search field."""
        field = self._fields(self._page())[0]
        if field is not None:
            with self.hands.own_keyboard():
                field.focus()
                self.hands.keys("enter")
            if title := self._opened(row.line, 1.5):
                return title
        return self._open_row(row)

    def _open_row(self, row: Row) -> str:
        """Presses a chat in the list; its heading's name once it is open."""
        for _ in range(2):
            place: Any = None
            for _ in range(20):  # the list may still be moving: it is pressed where it stands still
                now = next((r for r in self._rows(self._page()) if r.line == row.line), None)
                if now is not None and place is not None and now.at == place.at:
                    break
                place = now
                self.io.sleep(0.03)
            if place is None:
                break
            clicked = self.hands.click(place.at)
            if not clicked.get("ok"):
                raise RuntimeError(str(clicked.get("error") or "The chat couldn't be pressed."))
            if title := self._opened(row.line, 1.5):
                return title
        raise RuntimeError(f"The chat '{row.name()}' didn't open.")

    def open_known(self, title: str) -> bool:
        """The chat with exactly this name when it is open or in the list now: no search needed."""
        page = self._page()
        wanted = squash(title)
        if wanted and squash(self._title(page, self._fields(page)[1])) == wanted:
            return True
        rows = [r for r in self._rows(page) if wanted in {squash(n) for n in r.names()}]
        if len(rows) != 1:
            return False
        try:
            return squash(self._open_row(rows[0])) == wanted
        except RuntimeError:
            return False  # searched for instead

    def _has_username(self, username: str) -> bool | None:
        """Whether the open chat's own details give this username; None when they can't be read."""
        page = self._page()
        message = self._fields(page)[1]
        title = self._title(page, message)
        top, bottom = page[0].box[1], page[0].box[3]
        heading = next((n for n in page if n.kind == "Button" and title and title in n.name and n.box[1] < top + (bottom - top) * 0.2
                        and n.box[2] > message.box[0] - 130), None) if message is not None else None
        if heading is None or not heading.press():
            return None
        wanted = "@" + username.lower().lstrip("@")

        def names(page: list[Any]) -> list[str]:
            return [n.name.strip().lower() for n in page if n.kind == "Text" and re.fullmatch(r"@[\w.]+", n.name.strip())]
        # The details of the chat before may still be showing: another username counts only when it stays.
        found = bool(self._until(lambda page: wanted in names(page), 1.2))
        other = not found and bool(names(self._page()))
        with self.hands.own_keyboard():
            self.hands.keys("esc")
        self._until(lambda page: not names(page), 0.8)
        return True if found else False if other else None

    def open_username(self, username: str) -> str:
        """The chat of a WhatsApp username, which WhatsApp's own search lists first; its details must give that very username."""
        rows = self._search(username)
        tried = 0
        for row in rows[:3]:
            title = self._open_first(row) if not tried else self._open_row(row)
            tried += 1
            if self._has_username(username) is not False:
                self._clear_search()
                self._until(lambda page: self._fields(page)[1], 1.5)
                return title
        self._clear_search()
        raise NotFound(f"WhatsApp finds nobody with the username '{username}'.")

    def open_name(self, name: str) -> str:
        """The chat of someone who isn't a saved contact, by the name WhatsApp knows them by."""
        wanted = squash(name)
        if self.open_known(name):
            return self.open_title()
        rows = self._search(name)
        exact = [r for r in rows if wanted in {squash(n) for n in r.names()}]
        near = exact or [r for r in rows if wanted in squash(r.line)]
        if len(near) == 1:
            title = self._open_first(near[0]) if near[0] is rows[0] else self._open_row(near[0])
            self._clear_search()
            return title
        self._clear_search()
        choices = list(dict.fromkeys(r.name() for r in near or rows))[:6]
        if not choices:
            raise NotFound(f"No saved contact and no WhatsApp chat called '{name}'.")
        raise NotFound(f"More than one chat fits '{name}'." if near else f"No chat is called '{name}'; these came near.", choices)

    # ── writing, sending, reading ──

    @staticmethod
    def _same(held: str, text: str) -> bool:
        return "".join(held.split()) == "".join(text.split())

    def write(self, text: str) -> None:
        """Puts the text in the open chat's message field, and sees that it is there."""
        field = self._until(lambda page: self._fields(page)[1], 3.0)
        if field is not None and self._same(field.value, text):
            return
        if field is None:
            raise RuntimeError("The chat has no message field; you may not be able to write in it.")
        with self.hands.own_keyboard():
            field.focus()
            self.hands.keys("ctrl+a")
            if not apps.paste_text(text):
                apps.type_text(" ".join(text.splitlines()))  # a line break typed as a key would send the message
        if not self._until(lambda page: (f := self._fields(page)[1]) is not None and self._same(f.value, text), 2.0):
            raise RuntimeError("The text didn't get into the message field.")

    def empty(self) -> None:
        """Clears the open chat's message field, when a chat is open and something is in it."""
        field = self._fields(self._page())[1]
        if field is None or not field.value.strip():
            return
        with self.hands.own_keyboard():
            field.focus()
            self.hands.keys("ctrl+a")
            self.hands.keys("delete")
        self._until(lambda page: (f := self._fields(page)[1]) is None or not f.value.strip(), 1.0)

    def wait_for_text(self, text: str, seconds: float) -> str:
        """The chat's name once its message field holds this text (what WhatsApp's own link brings)."""
        def ready(page: list[Any]) -> str:
            field = self._fields(page)[1]
            return self._title(page, field) if field is not None and self._same(field.value, text) else ""
        return self._until(ready, seconds) or ""

    def send(self, title: str, text: str) -> None:
        """Sends what is in the message field, only when it is this text in this chat."""
        if not self.io.focus("whatsapp"):
            raise RuntimeError("WhatsApp isn't open any more, so nothing was sent.")
        page = self._page()
        field = self._fields(page)[1]
        if field is None or squash(self._title(page, field)) != squash(title) or not self._same(field.value, text):
            raise RuntimeError("The chat or the text changed since, so nothing was sent. Write the message again.")
        with self.hands.own_keyboard():
            field.focus()
            self.hands.keys("enter")
        if not self._until(lambda p: (f := self._fields(p)[1]) is not None and not f.value.strip(), 2.0):
            raise RuntimeError("Enter was pressed but the text is still there; look at the chat.")

    def messages(self, count: int) -> list[dict]:
        """The latest messages the open chat shows, oldest first."""
        page = self._page()
        field = self._fields(page)[1]
        if field is None:
            return []
        top = page[0].box[1] + (page[0].box[3] - page[0].box[1]) * 0.12
        left, right = field.box[0] - 130, page[0].box[2]
        found: list[dict] = []
        row: Any = None
        for node in page:
            if node.box[0] < left - 2 or node.box[1] < top or node.box[3] > field.box[1] + 2:
                continue
            if node.kind in ("DataItem", "ListItem") and node.box[2] - node.box[0] > (right - left) * 0.8:
                row = {"mine": False, "words": [], "parts": []}
                found.append(row)
            elif row is not None and node.name:
                if node.kind == "Image" and re.match(r"(wds-ic|msg)-", node.name):
                    row["mine"] = True  # the ticks under what the person sent themself
                elif node.kind in ("Text", "Hyperlink"):
                    row["words"].append(node.name)
                elif node.kind == "Button":
                    row["parts"].append(node.name)
        out = []
        for entry in found:
            said: list[str] = []
            for words in entry["words"] or entry["parts"][:2]:
                if not any(words in earlier for earlier in said):
                    said.append(words)
            if said:
                out.append({"from": "me" if entry["mine"] else "them", "text": " ".join(said)[:600]})
        return out[-count:]
