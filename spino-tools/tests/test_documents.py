import zipfile

import pytest
from PIL import Image

from spino_tools import documents, projects, server, store


def _zip(path, parts):
    with zipfile.ZipFile(path, "w") as archive:
        for name, text in parts.items():
            archive.writestr(name, text)
    return path


def _pdf(path, words):
    """A one-page PDF with these words, or with none (what a scan looks like)."""
    from pypdf import PdfWriter
    from pypdf.generic import DecodedStreamObject, DictionaryObject, NameObject

    writer = PdfWriter()
    page = writer.add_blank_page(300, 300)
    if words:
        font = DictionaryObject({NameObject("/Type"): NameObject("/Font"), NameObject("/Subtype"): NameObject("/Type1"),
                                 NameObject("/BaseFont"): NameObject("/Helvetica")})
        page[NameObject("/Resources")] = DictionaryObject({NameObject("/Font"): DictionaryObject({NameObject("/F1"): font})})
        content = DecodedStreamObject()
        content.set_data(f"BT /F1 12 Tf 20 200 Td ({words}) Tj ET".encode())
        page[NameObject("/Contents")] = writer._add_object(content)
    writer.write(str(path))
    return path


def _make(folder):
    w = 'xmlns:w="w"'
    a = 'xmlns:a="a" xmlns:p="p"'
    _pdf(folder / "cv.pdf", "Phone 0100 555 1234")
    _zip(folder / "letter.docx", {"word/document.xml": f"<w:document {w}><w:body><w:p><w:r><w:t>Dear team</w:t></w:r></w:p>"
         "<w:tbl><w:tr><w:tc><w:p><w:r><w:t>Skill</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>Python</w:t></w:r></w:p></w:tc></w:tr></w:tbl>"
         "</w:body></w:document>", "word/header1.xml": f"<w:hdr {w}><w:p><w:r><w:t>Top address</w:t></w:r></w:p></w:hdr>"})
    _zip(folder / "talk.pptx", {f"ppt/slides/slide{n}.xml": f"<p:sld {a}><a:p><a:r><a:t>Idea {n}</a:t></a:r></a:p></p:sld>" for n in (1, 2, 10)})
    _zip(folder / "costs.xlsx", {
        "xl/workbook.xml": '<workbook xmlns:r="r"><sheets><sheet name="Budget" r:id="rId1"/></sheets></workbook>',
        "xl/_rels/workbook.xml.rels": '<Relationships><Relationship Id="rId1" Target="worksheets/sheet1.xml"/></Relationships>',
        "xl/sharedStrings.xml": "<sst><si><t>Rent</t></si></sst>",
        "xl/styles.xml": '<styleSheet><cellXfs><xf numFmtId="0"/><xf numFmtId="14"/></cellXfs></styleSheet>',
        "xl/worksheets/sheet1.xml": '<worksheet><sheetData><row><c r="A1" t="s"><v>0</v></c><c r="C1"><v>1250.5</v></c>'
                                    '<c r="D1" s="1"><v>45658</v></c></row></sheetData></worksheet>'})
    (folder / "page.html").write_text("<style>x{}</style><p>Fish &amp; chips</p><script>no()</script>", encoding="utf-8")
    (folder / "old.txt").write_bytes("مرحبا يا صديقي".encode("cp1256"))
    (folder / "memo.rtf").write_bytes(rb"{\rtf1\ansi\ansicpg1252{\fonttbl{\f0 Arial;}}\f0 Caf\'e9 \u1605?\par Line two}")
    Image.new("RGB", (30, 20), "red").save(folder / "photo.png")


def test_every_kind_of_file_is_read(tmp_path):
    _make(tmp_path)
    read = lambda name: documents.text_of(tmp_path / name)  # noqa: E731
    assert "Phone 0100 555 1234" in read("cv.pdf")
    letter = read("letter.docx")
    assert letter.startswith("Top address") and "Dear team" in letter and "Skill\tPython" in letter
    slides = read("talk.pptx")
    assert slides.index("Idea 2") < slides.index("Idea 10")
    assert "Sheet Budget" in read("costs.xlsx") and "Rent\t\t1250.5\t2025-01-01" in read("costs.xlsx")
    assert read("page.html") == "Fish & chips"
    assert read("old.txt") == "مرحبا يا صديقي"
    assert "Café م" in read("memo.rtf") and "Line two" in read("memo.rtf") and "Arial" not in read("memo.rtf")


def test_what_cannot_be_read_says_why_and_never_to_open_it_on_screen(tmp_path):
    (tmp_path / "broken.docx").write_bytes(b"not a zip")
    (tmp_path / "broken.pdf").write_bytes(b"not a pdf")
    _pdf(tmp_path / "scan.pdf", "")
    (tmp_path / "old.doc").write_bytes(b"\xd0\xcf\x11\xe0")
    for name, says in (("broken.docx", "damaged"), ("broken.pdf", "PDF"), ("scan.pdf", "scan"), ("old.doc", "old .doc format")):
        with pytest.raises(ValueError) as wrong:
            documents.text_of(tmp_path / name)
        assert says in str(wrong.value) and "screen" not in str(wrong.value) and "open" not in str(wrong.value).lower()


def test_a_changed_file_is_read_again_and_an_unchanged_one_is_not(tmp_path, monkeypatch):
    documents.forget()
    file, reads = tmp_path / "a.txt", []
    original = documents._plain
    monkeypatch.setattr(documents, "_plain", lambda path: reads.append(1) or original(path))
    file.write_text("one", encoding="utf-8")
    assert documents.text_of(file) == documents.text_of(file) == "one" and len(reads) == 1
    file.write_text("three", encoding="utf-8")
    assert documents.text_of(file) == "three" and len(reads) == 2


@pytest.fixture
def folder_and_file(tmp_path):
    """A project as T-Rex keeps it: a folder in one list and a single file in the other."""
    folder, single = tmp_path / "docs", tmp_path / "single.txt"
    folder.mkdir()
    _make(folder)
    (folder / "node_modules").mkdir()
    (folder / "node_modules" / "readme.md").write_text("library", encoding="utf-8")
    single.write_text("The deadline is Sunday", encoding="utf-8")
    store.write_json("projects.json", {"k1": {"name": "Job hunt", "folders": [str(folder)], "files": [str(single)], "notes": "n"}})
    return folder


def test_folders_and_single_files_are_listed_searched_and_read(folder_and_file):
    names = {f["name"] for f in server.project_files("Job hunt")["files"]}
    assert {"single.txt", "cv.pdf", "talk.pptx", "costs.xlsx", "photo.png"} <= names and "readme.md" not in names
    assert server.project_search("deadline", "Job hunt")["found"][0]["name"] == "single.txt"
    assert server.project_search("phone")["found"][0]["name"] == "cv.pdf"
    # A file's name, its name without the ending, its path and a project's name all work.
    for said in ("cv.pdf", "cv", str(folder_and_file / "cv.pdf")):
        assert "0100 555 1234" in server.project_read(said)["text"]
        assert [f["name"] for f in server.project_files(said)["files"]] == ["cv.pdf"]
    assert "Dear team" in server.project_read("job hunt")["text"]
    picture = server.project_read("photo.png")
    assert picture["ok"] and picture["size"] == [30, 20] and picture["note"]
    missing = server.project_read("salary table")
    assert missing["ok"] is False and "cv.pdf" in missing["error"]


def test_the_whole_project_comes_in_one_call_within_its_budget(folder_and_file):
    (folder_and_file / "long.txt").write_text("word " * 5000, encoding="utf-8")
    result = server.project_context("Job hunt", 6000)
    assert result["ok"] and len(result["text"]) <= 6000 and result["cut"] is True
    # The short files are whole; only the long one is cut.
    assert all(words in result["text"] for words in ("0100 555 1234", "deadline is Sunday", "Dear team", "Fish & chips"))
    assert [f["name"] for f in result["files"] if f.get("cut")] == ["long.txt"]
    assert "30x20" in next(f["note"] for f in result["files"] if f["name"] == "photo.png")
    assert server.project_context("nothing")["ok"] is False


def test_the_newest_file_comes_first(tmp_path):
    import os

    folder = tmp_path / "files"
    folder.mkdir()
    for age, name in ((300, "old.txt"), (10, "new.txt"), (100, "middle.txt")):
        (folder / name).write_text(name, encoding="utf-8")
        os.utime(folder / name, (1_700_000_000 - age,) * 2)
    projects.save("P", folders=[str(folder)])
    assert [f["name"] for f in projects.files("P")] == ["new.txt", "middle.txt", "old.txt"]
    text = projects.context("P")["text"]
    assert text.index("new.txt") < text.index("middle.txt") < text.index("old.txt")


def test_a_long_arabic_file_is_read_as_what_it_is(tmp_path):
    for extra in range(3):
        file = tmp_path / f"{extra}.txt"
        file.write_bytes(b"a" * extra + "سلام ".encode() * 120_000)
        assert "سلام سلام" in documents.text_of(file)
    (tmp_path / "old.txt").write_bytes("caf\xe9".encode("cp1252"))
    assert documents.text_of(tmp_path / "old.txt") == "café"


def test_whatever_a_damaged_file_does_is_said_plainly(tmp_path, monkeypatch):
    import zlib

    def broken(path):
        raise zlib.error("bad")
    monkeypatch.setitem(documents._READERS, ".docx", broken)
    (tmp_path / "a.docx").write_bytes(b"x")
    with pytest.raises(documents.NoText, match="damaged"):
        documents.text_of(tmp_path / "a.docx")
    (tmp_path / "a.rtf").write_bytes(rb"{\rtf1 hi \u-10179?\u-8704? \u-10179?}")
    text = documents.text_of(tmp_path / "a.rtf")
    assert "\U0001f600" in text and text.encode("utf-8")


def test_a_long_pdf_is_read_on_from_where_it_was_left(tmp_path, monkeypatch):
    import time
    import types
    import sys

    seen = []

    class Page:
        def __init__(self, number):
            self.number = number

        def extract_text(self):
            seen.append(self.number)
            time.sleep(0.02)
            return f"page {self.number}"
    pypdf = types.ModuleType("pypdf")
    pypdf.PdfReader = lambda path: types.SimpleNamespace(is_encrypted=False, pages=[Page(n) for n in range(6)])
    errors = types.ModuleType("pypdf.errors")
    errors.PyPdfError = RuntimeError
    monkeypatch.setitem(sys.modules, "pypdf", pypdf)
    monkeypatch.setitem(sys.modules, "pypdf.errors", errors)
    (tmp_path / "a.pdf").write_bytes(b"x")
    with pytest.raises(documents.Later):
        documents.text_of(tmp_path / "a.pdf", until=time.monotonic() + 0.03)
    assert documents.text_of(tmp_path / "a.pdf").split("\n") == [f"page {n}" for n in range(6)] and seen == list(range(6))
