"""WhatsApp's own window (the desktop app), worked through its controls: finds a person's chat, opens it, writes in it and reads it.

Nothing here waits a fixed time: every step goes on the moment the window shows that the one before it is done. It never depends on the
language WhatsApp is in: the search field, the rows and the message field are told by where they are and how they are built, and a
right-to-left WhatsApp is read as in a mirror. A chat is taken for open only when its own heading says so, so text never lands in another
person's chat, and what the person had typed there themself comes back with the result, never lost.
"""

from __future__ import annotations

import contextlib
import functools
import re
import sys
import time
import unicodedata
from dataclasses import dataclass
from typing import Any, Callable

from . import apps, control, live
from .textnorm import normalize

_UNSEEN = re.compile(r"[\s\u200b-\u200f\u202a-\u202e\u2060-\u2069\ufe00-\ufe0f]+")
_CLOCK = re.compile(r"(\d{1,2}[:.]\d{2}(\s*([ap]\.?\s?m\.?|ص|م))?|\d{1,4}[/.\-]\d{1,2}[/.\-]\d{1,4})\W*$", re.I)
_YESTERDAY = ("yesterday", "أمس", "ayer", "ontem", "hier", "gestern", "ieri", "вчера", "вчора", "dün", "dünən", "kemarin", "semalam", "hôm qua",
              "เมื่อวาน", "昨天", "昨日", "어제", "אתמול", "دیروز", "گزشتہ کل", "कल", "बीता हुआ कल", "গতকাল", "gisteren", "wczoraj", "včera", "tegnap",
              "i går", "igår", "eilen", "χθες", "kahapon", "jana", "gister")


def squash(text: str) -> str:
    """A name by its letters and digits alone: "عبد الله" and "عبدالله" are one name, and so are "Mona" and "Mona ❤". A name of nothing but
    signs stays as it is."""
    plain = _UNSEEN.sub("", normalize(text))
    return "".join(c for c in plain if unicodedata.category(c)[0] in "LNM") or plain


@functools.lru_cache(maxsize=1)
def _days() -> frozenset[str]:
    """The days as a chat list says them beside a chat ("Yesterday", "الثلاثاء"), in every language Windows knows."""
    names = set(_YESTERDAY)
    if sys.platform == "win32":
        import ctypes
        from ctypes import wintypes

        kernel, text = ctypes.WinDLL("kernel32"), ctypes.create_unicode_buffer(80)

        @ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.LPWSTR, wintypes.DWORD, wintypes.LPARAM)
        def each(language, _flags, _):  # type: ignore[no-untyped-def]
            for day in range(0x2A, 0x31):  # LOCALE_SDAYNAME1 to 7
                if kernel.GetLocaleInfoEx(language, day, text, 80):
                    names.add(text.value)
            return True

        kernel.EnumSystemLocalesEx(each, 0, 0, None)
    return frozenset(normalize(name) for name in names)


class NotFound(LookupError):
    """No chat for this name; `choices` holds the ones that came near."""

    def __init__(self, message: str, choices: list[str] | None = None) -> None:
        super().__init__(message)
        self.choices = choices or []


@dataclass
class Row:
    """A chat in the list: what its first line says (the name, then the time or the day), and where to press it."""

    line: str
    at: tuple[int, int]

    def name(self) -> str:
        """The line without its time or day. A contact with no chat yet has neither."""
        if cut := _CLOCK.sub("", self.line).strip():
            if cut != self.line:
                return cut
        words = self.line.split()
        for many in (3, 2, 1):
            if len(words) > many and normalize(" ".join(words[-many:])) in _days():
                return " ".join(words[:-many])
        return self.line

    def names(self) -> list[str]:
        """What the name may be when the day is said in words that aren't known: the line without its last one to three words."""
        words = self.line.split()
        return [" ".join(words[:len(words) - cut]) for cut in range(0, 4) if len(words) > cut]

    def is_called(self, name: str) -> bool:
        return squash(name) == squash(self.name())

    def may_be_called(self, name: str) -> bool:
        return squash(name) in {squash(n) for n in self.names()}


def _fitting(rows: list[Row], name: str) -> list[Row]:
    """The chats with this very name; one that only begins with it ("Ahmed Ali" for "Ahmed") is somebody else as long as there is one."""
    plain = normalize(name)
    return ([r for r in rows if normalize(r.name()) == plain] or [r for r in rows if r.is_called(name)]
            or [r for r in rows if r.may_be_called(name)])


class _Mirrored:
    """A control of a right-to-left page as a mirror shows it, so the rules about places are the same for both directions."""

    __slots__ = ("node", "box")

    def __init__(self, node: Any, both_edges: int) -> None:
        left, up, right, down = node.box
        self.node, self.box = node, (both_edges - right, up, both_edges - left, down)

    def __getattr__(self, name: str) -> Any:
        return getattr(self.node, name)


_right_to_left = False  # how WhatsApp's page was last seen to lie; it says so only while its list of chats shows


class Window:
    def __init__(self, hands: Any) -> None:
        self.hands = hands
        self.io = hands.io

    # ── what it shows ──

    def _page(self) -> list[Any]:
        """The page's controls, those of a right-to-left page as in a mirror: the chats at the left, the open chat at the right."""
        global _right_to_left
        page = [n for n in self.io.nodes(full=True) if n.in_page or n.kind == "Document"]
        if not page:
            return page
        left, _, right, _ = page[0].box
        if (chats := self._list(page)) is not None:
            before, after = chats.box[0] - left, right - chats.box[2]
            if max(before, after) > (right - left) * 0.3:
                _right_to_left = before > after
        return [_Mirrored(n, left + right) for n in page] if _right_to_left else page

    @staticmethod
    def _list(page: list[Any]) -> Any:
        return next((n for n in page if n.kind in ("DataGrid", "Table", "List")), None)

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

    def _rows(self, page: list[Any]) -> list[Row]:
        """The chats listed now. A row with a picture before its name is a chat; headings and found messages have none."""
        grid = self._list(page)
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
            if node.box[0] - current.box[0] > (current.box[3] - current.box[1]) * 0.7:
                left, up, right, down = getattr(node, "node", node).box  # where it really is
                if top < (up + down) // 2 < bottom - 6:
                    rows.append(Row(node.name, ((left + right) // 2, (up + down) // 2)))
                current = None
        return rows

    @staticmethod
    def _heading(page: list[Any], message: Any) -> tuple[Any, str]:
        """(the open chat's heading, the name in it). The heading is a wide button at the top of the chat's side; the name is the first
        line on it, in several parts when there are small pictures in it."""
        if message is None:
            return None, ""
        top, bottom = page[0].box[1], page[0].box[3]
        heading: Any = None
        first: Any = None
        parts: list[str] = []
        for node in page:
            left, up, right, down = node.box
            if up > top + (bottom - top) * 0.2 or right < message.box[0] - 130:
                continue
            if node.kind == "Button" and right - left > (down - up) * 1.2 and left < message.box[0] and right > message.box[0] - 60:
                if first is not None:
                    break
                heading = node
            elif heading is None or not node.name or left < heading.box[0] or right > heading.box[2] + 2 or down > heading.box[3]:
                continue
            elif first is None:
                if node.kind == "Text":
                    first = node
                    parts.append(node.name)
            elif first.box[1] < (up + down) // 2 < first.box[3] and (node.kind == "Text" or node.kind == "Image" and not any(c.isalnum() for c in node.name)):
                parts.append(node.name)
        return heading if parts else None, " ".join(parts)

    def _title(self, page: list[Any], message: Any) -> str:
        """The name in the open chat's heading."""
        return self._heading(page, message)[1]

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

    def _searched(self, page: list[Any]) -> bool:
        """Whether the list shows what a search found: it then begins with a heading, a row without a picture."""
        grid = self._list(page)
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

    def _opened(self, row: Row, before: str, seconds: float) -> str:
        """The open chat's name once it is the one this row is about, or "". The heading there was before the press counts only when it is
        the row's very name; and a row whose day isn't known ("Ahmed Ali ...") isn't "Ahmed" while another one in the list is."""
        def ready(page: list[Any]) -> str:
            title = self._title(page, self._fields(page)[1])
            if not title:
                return ""
            if row.is_called(title):
                return title
            if title == before or not row.may_be_called(title) or any(r.may_be_called(title) for r in self._rows(page) if r.line != row.line):
                return ""
            return title
        return self._until(ready, seconds) or ""

    def _open_first(self, row: Row) -> str:
        """Opens the first thing a search found, by Enter in the search field."""
        page = self._page()
        search, message = self._fields(page)
        if search is not None:
            before = self._title(page, message)
            with self.hands.own_keyboard():
                search.focus()
                self.hands.keys("enter")
            if title := self._opened(row, before, 1.5):
                return title
        return self._open_row(row)

    def _open_row(self, row: Row) -> str:
        """Presses a chat in the list; its heading's name once it is open."""
        for _ in range(2):
            place: Any = None
            page: list[Any] = []
            for _ in range(20):  # the list may still be moving: it is pressed where it stands still
                page = self._page()
                now = next((r for r in self._rows(page) if r.line == row.line), None)
                if now is not None and place is not None and now.at == place.at:
                    break
                place = now
                self.io.sleep(0.03)
            if place is None:
                break
            before = self._title(page, self._fields(page)[1])
            clicked = self.hands.click(place.at)
            if not clicked.get("ok"):
                raise RuntimeError(str(clicked.get("error") or "The chat couldn't be pressed."))
            if title := self._opened(row, before, 1.5):
                return title
        raise RuntimeError(f"The chat '{row.name()}' didn't open.")

    def open_known(self, title: str) -> bool:
        """The chat with exactly this name when it is open or in the list now: no search needed."""
        page = self._page()
        wanted = squash(title)
        if wanted and squash(self._title(page, self._fields(page)[1])) == wanted:
            return True
        rows = _fitting(self._rows(page), title) if wanted else []
        if len(rows) != 1:
            return False
        try:
            return squash(self._open_row(rows[0])) == wanted
        except live.Stopped:
            raise
        except RuntimeError:
            return False  # searched for instead

    def has_username(self, username: str) -> bool:
        """Whether the open chat's own details give this very username."""
        page = self._page()
        heading, _ = self._heading(page, self._fields(page)[1])
        if heading is None or not heading.press():
            return False
        wanted = "@" + username.lower().lstrip("@")

        def names(page: list[Any]) -> list[str]:
            return [n.name.strip().lower() for n in page if n.kind == "Text" and re.fullmatch(r"@[\w.]+", n.name.strip())]
        # The details of the chat before may still be showing: another username counts only when it stays.
        begun = steady = time.monotonic()
        last: list[str] = []
        while True:
            live.check()
            shown, now = names(self._page()), time.monotonic()
            if shown != last:
                last, steady = shown, now
            if wanted in shown or now - begun > 2.5 or shown and now - steady > 0.6:
                break
            self.io.sleep(0.03)
        with self.hands.own_keyboard():
            self.hands.keys("esc")
        self._until(lambda page: not names(page), 0.8)
        return wanted in last

    def open_username(self, username: str) -> str:
        """The chat of a WhatsApp username, which WhatsApp's own search lists first; its details must give that very username."""
        rows = self._search(username)
        for number, row in enumerate(rows[:3]):
            try:
                title = self._open_row(row) if number else self._open_first(row)
            except live.Stopped:
                raise
            except RuntimeError:
                continue
            if self.has_username(username):
                self._clear_search()
                self._until(lambda page: self._fields(page)[1], 1.5)
                return title
        self._clear_search()
        raise NotFound(f"WhatsApp shows no chat that says it is the username '{username}'.", [r.name() for r in rows[:3]])

    def open_name(self, name: str) -> str:
        """The chat of someone who isn't a saved contact, by the name WhatsApp knows them by."""
        wanted = squash(name)
        if self.open_known(name):
            return self.open_title()
        rows = self._search(name)
        near = _fitting(rows, name) or [r for r in rows if wanted in squash(r.name())]
        if len(near) == 1:
            title = self._open_first(near[0]) if near[0] is rows[0] else self._open_row(near[0])
            self._clear_search()
            return title
        self._clear_search()
        choices = list(dict.fromkeys(r.name() for r in near or rows))[:6]
        if not choices:
            raise NotFound(f"No saved contact and no WhatsApp chat called '{name}'.")
        if near and len(choices) == 1:
            raise NotFound(f"{len(near)} WhatsApp chats are called '{choices[0]}'. Only their number tells them apart: save the right one with it "
                           "(contact_save), then this finds the chat every time.")
        raise NotFound(f"More than one chat fits '{name}'." if near else f"No chat is called '{name}'; these came near.", choices)

    def open_link(self, link: str, text: str = "", known: str = "") -> str:
        """Opens a number's chat through WhatsApp's own link, which also brings text into its message field: the only sure way to a number,
        since two chats may have one name. The chat's name, or "" when its heading can't be read. known: the name it had last time."""
        page = self._page()
        message = self._fields(page)[1]
        before = self._title(page, message)
        if text and message is not None and self._same(message.value, text):
            self._clear(message)  # Spino's own earlier draft: the text that comes now must be told from it
        control.let_type(self.io)  # WhatsApp comes to the front by itself for a link
        apps._need_platform().start(link)
        begun = steady = time.monotonic()
        last: Any = None
        while True:
            live.check()
            page = self._page()
            message = self._fields(page)[1]
            title, here = self._title(page, message), message is not None and bool(text) and self._same(message.value, text)
            now, again = time.monotonic(), (title, here) == last
            if not again:
                last, steady = (title, here), now
            if text and here and (title and again or now - steady > 1.0):
                return title
            if not text and again and title:
                # The same heading as before: that chat was open already, or the link hasn't done anything yet.
                if title != before or now - begun > (0.8 if known and squash(title) == squash(known) else 2.0):
                    return title
            if not text and not title and message is not None and now - steady > 3.0:
                return ""
            if now - begun > 12.0:
                if title and title != before:
                    return title  # it is there, only without the text
                raise RuntimeError("WhatsApp opened no chat for that number.")
            self.io.sleep(0.03)

    # ── writing, sending, reading ──

    @staticmethod
    def _same(held: str, text: str) -> bool:
        return _UNSEEN.sub("", held) == _UNSEEN.sub("", text)

    def write(self, text: str, title: str) -> str:
        """Puts the text in the message field of the open chat, which must still be this one, and sees that it is there. What the field held
        before, when that was something else."""
        def writable(page: list[Any]) -> Any:
            field = self._fields(page)[1]
            return (page, field) if field is not None else None
        page, field = self._until(writable, 3.0) or ([], None)
        if field is None:
            raise RuntimeError("The chat has no message field; you may not be able to write in it.")
        if self._title(page, field) != title:
            raise RuntimeError("Another chat came up meanwhile, so nothing was written.")
        if self._same(field.value, text):
            return ""

        def there(page: list[Any]) -> bool:
            now = self._fields(page)[1]
            return now is not None and self._same(now.value, text)
        with self.hands.own_keyboard():
            field.focus()
            self.hands.keys("ctrl+a")
            if not apps.paste_text(text, lambda: self._until(there, 2.0)):
                apps.type_text(" ".join(text.splitlines()))  # a line break typed as a key would send the message
        if not self._until(there, 2.0):
            raise RuntimeError("The text didn't get into the message field.")
        return field.value.strip()

    def _clear(self, field: Any) -> None:
        with self.hands.own_keyboard():
            field.focus()
            self.hands.keys("ctrl+a")
            self.hands.keys("delete")
        if not self._until(lambda page: (f := self._fields(page)[1]) is None or not f.value.strip(), 1.0):
            raise RuntimeError("The message field couldn't be cleared, so nothing was written.")

    def send(self, title: str, text: str) -> None:
        """Sends what is in the message field, only when it is this text in this chat. The window Spino works in meanwhile, and the one the
        person has in front, stay what they were."""
        aside = getattr(self.io, "aside", None)
        with aside() if aside is not None else contextlib.nullcontext():
            if not self.io.focus("whatsapp"):
                raise RuntimeError("WhatsApp isn't open any more, so nothing was sent.")
            page = self._page()
            field = self._fields(page)[1]
            if field is None or self._title(page, field) != title or not self._same(field.value, text):
                raise RuntimeError("The chat or the text changed since, so nothing was sent. Write the message again.")
            with self.hands.own_keyboard():
                field.focus()
                self.hands.keys("enter")
            if not self._until(lambda p: (f := self._fields(p)[1]) is not None and not f.value.strip(), 2.0):
                raise RuntimeError("Enter was pressed but the text is still there; look at the chat.")

    def sends_at(self, at: tuple[int, int]) -> bool:
        """Whether a press at this place of the screen would send what is typed: beside the message field, past its end."""
        page = self._page()
        field = self._fields(page)[1]
        if field is None:
            return False
        left, up, right, down = field.box
        x = page[0].box[0] + page[0].box[2] - at[0] if isinstance(field, _Mirrored) else at[0]
        reach = min(40, down - up)
        return x >= right and up - reach <= at[1] <= down + reach

    def messages(self, count: int) -> list[dict]:
        """The latest messages the open chat shows, oldest first."""
        last: list[dict] = []

        def ready(page: list[Any]) -> bool:  # they come in a moment after the heading does
            nonlocal last
            before, last = last, self._messages(page)
            return bool(last) and last == before
        self._until(ready, 1.2)
        return last[-count:]

    def _messages(self, page: list[Any]) -> list[dict]:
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
        return out

