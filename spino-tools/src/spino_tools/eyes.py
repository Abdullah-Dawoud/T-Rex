"""What is written on the screen, read from its picture by Windows' own text recognition: every word with the exact pixels it is on.

Many programs draw their buttons, menus and drawings themselves and name none of them (Blender, games, a drawing's own view). There a
model could only guess where to click. With the words and where they are, a click lands on the word itself. The whole screen takes 100 to
200 ms, nothing leaves the computer, and nothing is kept.

Windows only; without the winrt packages Spino works as before, by names alone.
"""

from __future__ import annotations

import difflib
import queue
import re
import threading
from typing import Any, NamedTuple

from .textnorm import normalize

Box = tuple[int, int, int, int]


class Phrase(NamedTuple):
    """Words that stand together (a button's label, one entry of a menu bar), and where they are on the screen."""

    text: str
    box: Box
    words: tuple[tuple[str, Box], ...]

    @property
    def center(self) -> tuple[int, int]:
        return (self.box[0] + self.box[2]) // 2, (self.box[1] + self.box[3]) // 2


def around(boxes: list[Box]) -> Box:
    return min(b[0] for b in boxes), min(b[1] for b in boxes), max(b[2] for b in boxes), max(b[3] for b in boxes)


def phrases(words: list[tuple[str, Box]]) -> list[Phrase]:
    """One recognised line cut where the space between two words is wider than a space: the entries of a menu bar are read as one line,
    and a click in the middle of that would hit the wrong one."""
    found: list[list[tuple[str, Box]]] = []
    for word in sorted(words, key=lambda w: w[1][0]):
        last = found[-1][-1][1] if found else None
        height = max(word[1][3] - word[1][1], (last[3] - last[1]) if last else 0, 8)
        if last is None or word[1][0] - last[2] > height * 0.75:
            found.append([])
        found[-1].append(word)
    return [Phrase(" ".join(text for text, _ in part), around([box for _, box in part]), tuple(part)) for part in found]


def find(name: str, seen: list[Phrase]) -> list[Phrase]:
    """Every place where exactly this is written: a whole label first, then a part of one, then one read with a letter wrong."""
    wanted = _plain(name)
    if not wanted:
        return []
    if whole := [p for p in seen if _plain(p.text) == wanted]:
        return whole
    inside: list[Phrase] = []
    for phrase in seen:
        for first in range(len(phrase.words)):
            for last in range(first + 1, len(phrase.words) + 1):
                part = phrase.words[first:last]
                if _plain(" ".join(text for text, _ in part)) == wanted:
                    inside.append(Phrase(" ".join(text for text, _ in part), around([box for _, box in part]), part))
    if inside:
        return inside
    if len(wanted) < 5:  # one wrong letter in a short word is another word
        return []
    return [p for p in seen if difflib.SequenceMatcher(None, _plain(p.text), wanted).ratio() >= 0.88]


_ALIKE = str.maketrans("01l|", "oiii")  # drawn alike, so read one for the other ("0K")


def _plain(text: str) -> str:
    return re.sub(r"[\W_]+", " ", normalize(text).translate(_ALIKE)).strip()


# ── Windows' text recognition ───────────────────────────────────────────
# Its calls answer later (they are asynchronous), so one thread of its own waits for them, whatever loop the caller is in.

_work: queue.Queue = queue.Queue()
_thread: threading.Thread | None = None
_lock = threading.Lock()
_missing = False


def available() -> bool:
    """Whether the screen's words can be read here."""
    global _missing
    if _missing:
        return False
    try:
        from winrt.windows.media.ocr import OcrEngine

        return bool(OcrEngine.available_recognizer_languages)
    except (ImportError, OSError):
        _missing = True
        return False


def read(picture: Any, left: int = 0, top: int = 0, language: str = "", seconds: float = 4.0) -> list[Phrase]:
    """The words of a picture whose corner is at (left, top) on the screen. language: read it in that one ("ar"), else in the person's."""
    global _thread
    if picture is None or not available():
        return []
    with _lock:
        if _thread is None or not _thread.is_alive():
            _thread = threading.Thread(target=_serve, name="spino-eyes", daemon=True)
            _thread.start()
    answer: queue.Queue = queue.Queue(1)
    _work.put((picture, language, answer))
    try:
        lines = answer.get(timeout=seconds)
    except queue.Empty:
        return []
    return [phrase for line in lines
            for phrase in phrases([(text, (left + x0, top + y0, left + x1, top + y1)) for text, (x0, y0, x1, y1) in line])]


def language_of(text: str) -> str:
    """The language to read in to find this text, for a script the person's own may not cover ("" for theirs)."""
    return "ar" if re.search(r"[\u0600-\u06ff]", text or "") else ""


def _serve() -> None:
    import asyncio

    loop = asyncio.new_event_loop()
    while True:
        picture, language, answer = _work.get()
        try:
            answer.put(loop.run_until_complete(_recognise(picture, language)))
        except Exception:  # noqa: BLE001 - nothing read: the names alone have to do
            answer.put([])


_engines: dict[str, Any] = {}
LARGER = 2.0  # small letters are read better a little larger


def _engine(language: str) -> Any:
    from winrt.windows.globalization import Language
    from winrt.windows.media.ocr import OcrEngine

    if language not in _engines:
        chosen = None
        if language:
            tag = next((one.language_tag for one in OcrEngine.available_recognizer_languages if one.language_tag.lower().startswith(language)), "")
            chosen = OcrEngine.try_create_from_language(Language(tag)) if tag else None
        _engines[language] = chosen or OcrEngine.try_create_from_user_profile_languages() or \
            OcrEngine.try_create_from_language(next(iter(OcrEngine.available_recognizer_languages)))
    return _engines[language]


async def _recognise(picture: Any, language: str) -> list[list[tuple[str, Box]]]:
    from winrt.windows.graphics.imaging import BitmapPixelFormat, SoftwareBitmap
    from winrt.windows.media.ocr import OcrEngine
    from winrt.windows.storage.streams import DataWriter

    scale = LARGER if max(picture.size) <= 2600 else 1.0
    scale = min(scale, OcrEngine.max_image_dimension / max(picture.size))
    image = picture if scale == 1.0 else picture.resize((max(1, round(picture.width * scale)), max(1, round(picture.height * scale))))
    writer = DataWriter()
    writer.write_bytes(image.convert("RGBA").tobytes("raw", "BGRA"))
    bitmap = SoftwareBitmap.create_copy_from_buffer(writer.detach_buffer(), BitmapPixelFormat.BGRA8, image.width, image.height)
    result = await _engine(language).recognize_async(bitmap)
    across, down = picture.width / image.width, picture.height / image.height
    return [[(word.text, (round(r.x * across), round(r.y * down), round((r.x + r.width) * across), round((r.y + r.height) * down)))
             for word in line.words if (r := word.bounding_rect)] for line in result.lines]
