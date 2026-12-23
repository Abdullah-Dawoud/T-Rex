"""The text of a file, read directly and out of sight: PDF, Word, PowerPoint, Excel, OpenDocument, RTF, web pages, tables, code and
any plain text. Nothing is ever opened on the screen for it.

Office files are zip archives of XML, so they are read with Python alone; PDFs with pypdf (pure Python). What was read is kept in
memory by the file's path, size and time, so the same file isn't read twice.
"""

from __future__ import annotations

import codecs
import datetime
import html
import re
import time
import zipfile
from collections import OrderedDict
from pathlib import Path
from typing import Callable
from xml.etree import ElementTree as ET

from . import live

DOCUMENTS = {".pdf", ".docx", ".docm", ".dotx", ".pptx", ".pptm", ".ppsx", ".xlsx", ".xlsm", ".odt", ".ods", ".odp", ".rtf"}
PLAIN = {".txt", ".md", ".markdown", ".csv", ".tsv", ".json", ".jsonl", ".html", ".htm", ".xhtml", ".xml", ".yaml", ".yml", ".toml", ".ini",
         ".cfg", ".conf", ".log", ".tex", ".srt", ".vtt", ".ics", ".vcf", ".eml", ".svg", ".sql", ".py", ".ipynb", ".js", ".mjs", ".ts", ".tsx",
         ".jsx", ".css", ".scss", ".java", ".kt", ".c", ".h", ".cpp", ".hpp", ".cc", ".cs", ".go", ".rs", ".rb", ".php", ".swift", ".dart",
         ".r", ".m", ".lua", ".sh", ".ps1", ".bat", ".cmd", ".vue", ".gradle", ".properties"}
PICTURES = {".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp", ".tif", ".tiff", ".ico"}
READABLE = DOCUMENTS | PLAIN
MOST = 200_000  # characters kept of one file
_BIGGEST = 80 * 1024 * 1024
_KEPT = 64

_cache: "OrderedDict[tuple[str, int, int], str]" = OrderedDict()
_begun: dict[tuple[str, int, int], list[str]] = {}  # the pages read so far of a long PDF, whose reading was put off


class NoText(ValueError):
    """There is no text to read in the file; the message says why."""


class Later(NoText):
    """There was no time to read it to its end now; the next time goes on from there."""


def text_of(path: Path, limit: int = MOST, until: float | None = None) -> str:
    """The file's text (kept from the last time when the file hasn't changed). ValueError in plain words when it has none. until: when
    (time.monotonic) reading a long PDF is put off."""
    info = path.stat()
    key = (str(path).lower(), info.st_size, info.st_mtime_ns)
    if key in _cache:
        _cache.move_to_end(key)
        return _cache[key][:limit]
    if info.st_size > _BIGGEST:
        raise NoText(f"{path.name} is too large to read ({info.st_size // 1_048_576} MB).")
    suffix = path.suffix.lower()
    reader = _READERS.get(suffix, _plain)
    try:
        text = _pdf(path, until, _begun.setdefault(key, [])) if reader is _pdf else reader(path)
        _begun.pop(key, None)
    except (NoText, live.Stopped, OSError) as exc:
        if not isinstance(exc, (Later, live.Stopped)):
            _begun.pop(key, None)
        raise
    except Exception:  # noqa: BLE001 - whatever a damaged file makes its reader say
        _begun.pop(key, None)
        raise NoText(f"{path.name} is damaged, locked with a password, or not really a {suffix} file, so its text can't be read.") from None
    text = text.encode("utf-16", "surrogatepass").decode("utf-16", "replace")  # half letters, which no answer can hold
    text = re.sub(r"[ \t\xa0]+\n", "\n", text.replace("\r\n", "\n").replace("\r", "\n"))
    text = re.sub(r"\n{3,}", "\n\n", text).strip()[:MOST]
    _cache[key] = text
    while len(_cache) > _KEPT:
        _cache.popitem(last=False)
    return text[:limit]


def picture_facts(path: Path) -> dict:
    """What a picture file is: there is no text in it to read."""
    from PIL import Image

    try:
        with Image.open(path) as image:
            return {"picture": True, "format": image.format, "size": list(image.size), "text": "",
                    "note": "This is a picture, with no text in the file to read."}
    except (OSError, ValueError):
        raise NoText(f"{path.name} isn't a picture that can be read.") from None


# ── plain text and web pages ──

def _decode(data: bytes, cut: bool = False) -> str:
    """cut: the file goes on, so its last letter may be only begun."""
    if data.startswith((b"\xff\xfe", b"\xfe\xff")):
        return data.decode("utf-16", "replace")
    try:
        return codecs.getincrementaldecoder("utf-8-sig")().decode(data, not cut)
    except UnicodeDecodeError:
        pass
    # Older Arabic files are in the Arabic Windows code page: letters there, accented Latin noise in the Western one.
    arabic = data.decode("cp1256", "replace")
    letters = len(re.findall("[\u0600-\u06ff]", arabic))
    return arabic if letters > len(data) * 0.15 else data.decode("cp1252", "replace")


def _plain(path: Path) -> str:
    with path.open("rb") as file:
        data = file.read(MOST * 4)
    if b"\0" in data[:4096] and not data.startswith((b"\xff\xfe", b"\xfe\xff")):
        raise NoText(f"{path.name} isn't a text file: a {path.suffix or 'program'} file has no text to read.")
    return _decode(data, len(data) == MOST * 4)


def _web(path: Path) -> str:
    text = re.sub(r"(?is)<(script|style|head|noscript|template)\b.*?</\1\s*>|<!--.*?-->", " ", _plain(path))
    text = re.sub(r"(?i)<br\b[^>]*>|</(p|div|li|tr|h[1-6]|section|article|table|ul|ol|header|footer)\s*>", "\n", text)
    text = re.sub(r"(?i)</t[dh]\s*>", "\t", text)
    return re.sub(r"[ \f\v]{2,}", " ", html.unescape(re.sub(r"<[^>]+>", " ", text)))


_RTF = re.compile(r"\\([a-z]{1,32})(-?\d{1,10})?[ ]?|\\'([0-9a-f]{2})|\\([^a-z])|([{}])|[\r\n]+|(.)", re.I | re.S)
_RTF_SKIP = {"fonttbl", "colortbl", "stylesheet", "info", "pict", "object", "themedata", "header", "footer", "generator", "listtable",
             "listoverridetable", "rsidtbl", "xmlnstbl", "datastore", "latentstyles", "fldinst", "colorschememapping"}


def _rtf(path: Path) -> str:
    source = path.read_bytes()[: 20 * 1024 * 1024].decode("latin-1")
    page = re.search(r"\\ansicpg(\d+)", source)
    code = f"cp{page.group(1)}" if page else "cp1252"
    out: list[str] = []
    stack: list[tuple[bool, int]] = []
    skip, after, left = False, 1, 0
    for word, number, byte, symbol, brace, char in _RTF.findall(source):
        if brace == "{":
            stack.append((skip, after))
        elif brace == "}":
            if stack:
                skip, after = stack.pop()
        elif symbol:
            if symbol == "*":
                skip = True
            elif not skip and symbol in "\\{}~_-":
                out.append({"~": " ", "_": "-", "-": ""}.get(symbol, symbol))
        elif word:
            if word in _RTF_SKIP:
                skip = True
            elif skip:
                continue
            elif word == "uc":
                after = int(number or 1)
            elif word == "u" and number:
                out.append(chr(int(number) % 65536))
                left = after
            elif word in ("par", "line", "sect", "page", "row"):
                out.append("\n")
            elif word in ("tab", "cell"):
                out.append("\t")
        elif byte or char:
            if left:
                left -= 1  # the plain stand-in after a \u letter
            elif not skip:
                try:
                    out.append(bytes([int(byte, 16)]).decode(code, "replace") if byte else char)
                except LookupError:
                    out.append(char)
    return "".join(out)


# ── PDF ──

def _pdf(path: Path, until: float | None = None, out: list[str] | None = None) -> str:
    out = [] if out is None else out
    try:
        from pypdf import PdfReader
        from pypdf.errors import PyPdfError
    except ImportError:
        raise NoText("PDF reading isn't installed yet: run spino-tools\\install.ps1 (or start-trex.ps1), then read it again.") from None
    import logging

    logging.getLogger("pypdf").setLevel(logging.ERROR)
    try:
        reader = PdfReader(str(path))
        if reader.is_encrypted and not reader.decrypt(""):
            raise NoText(f"{path.name} is locked with a password, so its text can't be read.")
        size, many = sum(map(len, out)), min(200, len(reader.pages))
        while len(out) < many and size <= MOST:
            live.check()
            if until is not None and time.monotonic() > until:
                raise Later(f"{path.name} is long and not read to its end yet; project_read it.")
            out.append(reader.pages[len(out)].extract_text() or "")
            size += len(out[-1])
    except (NoText, live.Stopped):
        raise
    except (PyPdfError, ValueError, KeyError, TypeError, AttributeError, IndexError, RecursionError, NotImplementedError) as exc:
        raise NoText(f"{path.name} can't be read as a PDF ({type(exc).__name__}).") from None
    text = "\n".join(out)
    if not text.strip():
        raise NoText(f"{path.name} has no text in it: its {len(reader.pages)} page(s) are pictures (a scan).")
    return text


# ── Office and OpenDocument files ──

def _name(element: ET.Element) -> str:
    return element.tag.rsplit("}", 1)[-1] if isinstance(element.tag, str) else ""


def _words(element: ET.Element, out: list[str]) -> None:
    """The text below an element of a Word or PowerPoint part, with its line ends, tabs and table cells."""
    for child in element:
        name = _name(child)
        if name == "t":
            out.append(child.text or "")
        elif name in ("tab", "br", "cr"):
            out.append("\t" if name == "tab" else "\n")
        elif name in ("Fallback", "instrText", "delText", "pPr", "rPr"):  # Fallback repeats a text box for old versions
            continue
        else:
            _words(child, out)
            if name == "p":
                out.append("\n")
            elif name == "tc":
                while out and out[-1] == "\n":
                    out.pop()
                out.append("\t")
            elif name == "tr":
                out.append("\n")


def _numbered(names: list[str], pattern: str) -> list[str]:
    found = [(int(m.group(1) or 0), n) for n in names if (m := re.fullmatch(pattern, n))]
    return [n for _, n in sorted(found)]


def _word(path: Path) -> str:
    with zipfile.ZipFile(path) as archive:
        names = archive.namelist()
        out: list[str] = []
        # A CV often keeps the phone and address in the page header.
        for part in [*_numbered(names, r"word/header(\d*)\.xml"), "word/document.xml", *_numbered(names, r"word/footer(\d*)\.xml"),
                     *_numbered(names, r"word/footnotes(\d*)\.xml")]:
            _words(ET.fromstring(archive.read(part)), out)
            out.append("\n")
    return "".join(out)


def _slides(path: Path) -> str:
    with zipfile.ZipFile(path) as archive:
        names = archive.namelist()
        slides = _numbered(names, r"ppt/slides/slide(\d+)\.xml")
        if not slides:
            raise KeyError("slides")
        out: list[str] = []
        for number, part in enumerate(slides, 1):
            out.append(f"Slide {number}\n")
            _words(ET.fromstring(archive.read(part)), out)
            notes = part.replace("slides/slide", "notesSlides/notesSlide")
            if notes in names:
                said: list[str] = []
                _words(ET.fromstring(archive.read(notes)), said)
                if "".join(said).strip():
                    out += ["Notes: ", *said]
            out.append("\n")
    return "".join(out)


def _sheets(path: Path) -> str:
    with zipfile.ZipFile(path) as archive:
        names = set(archive.namelist())

        def part(name: str) -> ET.Element | None:
            return ET.fromstring(archive.read(name)) if name in names else None

        shared: list[str] = []
        if (table := part("xl/sharedStrings.xml")) is not None:
            shared = ["".join(t.text or "" for t in item.iter() if _name(t) == "t") for item in table if _name(item) == "si"]
        dates = _date_styles(part("xl/styles.xml"))
        related = part("xl/_rels/workbook.xml.rels")
        links = {r.get("Id"): r.get("Target", "") for r in related} if related is not None else {}
        out: list[str] = []
        size = 0
        for sheet in ET.fromstring(archive.read("xl/workbook.xml")).iter():
            if _name(sheet) != "sheet":
                continue
            target = links.get(next((v for k, v in sheet.attrib.items() if k.endswith("}id")), ""), "").lstrip("/")
            page = part(target if target.startswith("xl/") else "xl/" + target)
            if page is None:
                continue
            out.append(f"Sheet {sheet.get('name', '')}")
            for row in page.iter():
                if _name(row) != "row":
                    continue
                cells: list[str] = []
                for cell in row:
                    column = _column(cell.get("r") or "")
                    while column and len(cells) < column - 1 and len(cells) < 200:
                        cells.append("")
                    cells.append(_cell(cell, shared, dates))
                line = "\t".join(cells).rstrip()
                if line:
                    out.append(line)
                    size += len(line)
                if size > MOST:
                    return "\n".join(out)
            out.append("")
    return "\n".join(out)


def _column(reference: str) -> int:
    number = 0
    for letter in re.match(r"[A-Z]*", reference).group():  # type: ignore[union-attr]
        number = number * 26 + ord(letter) - 64
    return number


def _date_styles(styles: ET.Element | None) -> set[int]:
    """Which cell styles show their number as a date."""
    if styles is None:
        return set()
    own = {int(f.get("numFmtId", 0)): f.get("formatCode", "") for f in styles.iter() if _name(f) == "numFmt"}
    formats = next((x for x in styles if _name(x) == "cellXfs"), None)

    def is_date(number: int) -> bool:
        code = re.sub(r'"[^"]*"|\[[^\]]*\]|\\.', "", own.get(number, ""))
        return 14 <= number <= 22 or bool(re.search(r"[yd]", code, re.I))

    return {i for i, x in enumerate(formats if formats is not None else []) if is_date(int(x.get("numFmtId", 0)))}


def _cell(cell: ET.Element, shared: list[str], dates: set[int]) -> str:
    kind = cell.get("t")
    if kind == "inlineStr":
        return "".join(t.text or "" for t in cell.iter() if _name(t) == "t")
    value = next((v.text or "" for v in cell if _name(v) == "v"), "")
    if not value:
        return ""
    if kind == "s":
        return shared[int(value)] if value.isdigit() and int(value) < len(shared) else ""
    if kind == "b":
        return "yes" if value == "1" else "no"
    if kind in ("str", "e", "d"):
        return value
    try:
        number = float(value)
        if int(cell.get("s") or 0) in dates and 0 < number < 2_958_466:
            when = datetime.datetime(1899, 12, 30) + datetime.timedelta(days=number)
            return when.strftime("%Y-%m-%d" if number == int(number) else "%Y-%m-%d %H:%M")
        return f"{number:.10g}"
    except ValueError:
        return value


def _open_document(path: Path) -> str:
    with zipfile.ZipFile(path) as archive:
        root = ET.fromstring(archive.read("content.xml"))
    out: list[str] = []

    def walk(element: ET.Element) -> None:
        name = _name(element)
        out.append({"tab": "\t", "line-break": "\n", "s": " "}.get(name, "") + (element.text or ""))
        for child in element:
            walk(child)
            out.append(child.tail or "")
        out.append({"p": "\n", "h": "\n", "table-row": "\n", "page": "\n"}.get(name, ""))
        if name == "table-cell":
            while out and out[-1] in ("\n", ""):
                out.pop()
            out.append("\t")

    for body in root:
        if _name(body) == "body":
            walk(body)
    return "".join(out)


def _old_office(path: Path) -> str:
    raise NoText(f"{path.name} is in the old {path.suffix} format, whose text can't be read here; a copy saved as "
                 f"{path.suffix}x or PDF can.")


_READERS: dict[str, Callable[[Path], str]] = {
    ".pdf": _pdf, ".rtf": _rtf, **dict.fromkeys((".docx", ".docm", ".dotx"), _word), **dict.fromkeys((".pptx", ".pptm", ".ppsx"), _slides),
    **dict.fromkeys((".xlsx", ".xlsm"), _sheets), **dict.fromkeys((".odt", ".ods", ".odp"), _open_document),
    **dict.fromkeys((".html", ".htm", ".xhtml", ".xml", ".svg"), _web), **dict.fromkeys((".doc", ".xls", ".ppt"), _old_office)}


def forget() -> None:
    """For tests: nothing is kept."""
    _cache.clear()
    _begun.clear()
