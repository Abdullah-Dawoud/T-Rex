"""Spino projects: a named piece of the person's life or work ("Job hunt", "Graduation project") with the folders that belong to it
(a CV, certificates, applications) and notes Spino keeps on it.

When a job needs the person's own details (a form to fill from their CV, a cover letter, a project's facts), Spino looks in the
project's folders instead of asking them. Only files inside a project's folders can be read, and only to read: nothing here
changes, moves or sends a file. Kept in projects.json in Spino's data folder.
"""

from __future__ import annotations

import os
import re
import time
import zipfile
from pathlib import Path

from . import store
from .textnorm import normalize

FILE = "projects.json"
READABLE = {".txt", ".md", ".csv", ".json", ".docx", ".pdf", ".html", ".htm", ".rtf", ".xml", ".yaml", ".yml", ".ini", ".log"}
MAX_PROJECTS = 50
MAX_FOLDERS = 10


def _all() -> dict:
    data = store.read_json(FILE, {})
    return data if isinstance(data, dict) else {}


def _key(name: str) -> str:
    return " ".join(normalize(name or "").split())


def list_projects() -> list[dict]:
    return [{"name": p.get("name", k), "folders": p.get("folders", []), "files": p.get("files", []), "notes": p.get("notes", "")[:300]}
            for k, p in _all().items()]


def _find_key(data: dict, name: str) -> str | None:
    """The key of a project by its name: T-Rex's folders (made in the app) may be stored under a key of their own."""
    key = _key(name)
    if key in data:
        return key
    for k, p in data.items():
        if isinstance(p, dict) and _key(p.get("name", "")) == key:
            return k
    for k, p in data.items():
        if key and (key in k or k in key or key in _key(p.get("name", "") if isinstance(p, dict) else "")):
            return k
    return None


def get(name: str) -> dict | None:
    data = _all()
    found = _find_key(data, name)
    return data[found] if found else None


def save(name: str, folders: list[str] | None = None, notes: str | None = None, add_notes: str | None = None) -> dict:
    name = (name or "").strip()
    if not name or len(name) > 80:
        raise ValueError("Give the project a short name.")
    data = _all()
    found = _find_key(data, name)
    key = found if found and _key(data[found].get("name", "")) == _key(name) else _key(name)
    project = data.get(key) or {"name": name, "folders": [], "notes": "", "created": time.strftime("%Y-%m-%d")}
    if folders is not None:
        kept: list[str] = []
        for folder in folders[:MAX_FOLDERS]:
            path = Path(os.path.expandvars(os.path.expanduser(str(folder).strip()))).resolve()
            if not path.is_dir():
                raise ValueError(f"There's no folder at {folder}.")
            kept.append(str(path))
        project["folders"] = kept
    if notes is not None:
        project["notes"] = notes.strip()[:8000]
    if add_notes:
        project["notes"] = (project.get("notes", "") + "\n" + add_notes.strip()).strip()[-8000:]
    if key not in data and len(data) >= MAX_PROJECTS:
        raise ValueError(f"There are already {MAX_PROJECTS} projects; remove one first.")
    data[key] = project
    store.write_json(FILE, data)
    return project


def delete(name: str) -> bool:
    data = _all()
    key = _find_key(data, name)
    if key is None or _key(data[key].get("name", key)) != _key(name):
        return False
    del data[key]
    store.write_json(FILE, data)
    return True


def _projects(name: str | None) -> list[dict]:
    return [p for p in ([get(name)] if name else list(_all().values())) if isinstance(p, dict)]


def _folders(name: str | None) -> list[Path]:
    return [Path(f) for p in _projects(name) for f in p.get("folders", []) if Path(f).is_dir()]


def _files(name: str | None) -> list[Path]:
    """Single files a project points to (a CV added in T-Rex's Spino folder)."""
    return [Path(f) for p in _projects(name) for f in p.get("files", []) if Path(f).is_file()]


def files(name: str | None = None, limit: int = 200) -> list[dict]:
    """The readable files in a project's folders (or every project's), newest first, a few folders deep."""
    found: list[tuple[float, Path]] = []
    for single in _files(name):
        if single.suffix.lower() in READABLE:
            try:
                found.append((single.stat().st_mtime, single))
            except OSError:
                pass
    for root in _folders(name):
        base_depth = len(root.parts)
        for folder, subfolders, names in os.walk(root):
            if len(Path(folder).parts) - base_depth >= 4:
                subfolders[:] = []
            subfolders[:] = [s for s in subfolders if not s.startswith(".")]
            for file in names:
                path = Path(folder) / file
                if path.suffix.lower() in READABLE:
                    try:
                        found.append((path.stat().st_mtime, path))
                    except OSError:
                        continue
            if len(found) > 4000:
                break
    found.sort(reverse=True)
    return [{"path": str(p), "name": p.name, "modified": time.strftime("%Y-%m-%d", time.localtime(m))} for m, p in found[:limit]]


def allowed(path: str) -> Path:
    """A file may be read only when it is inside one of the projects' folders."""
    target = Path(os.path.expandvars(os.path.expanduser(path))).resolve()
    if any(target == single.resolve() for single in _files(None)):
        return target
    for root in _folders(None):
        if target == root or root in target.parents:
            return target
    raise ValueError("That file isn't in any project's folders. Add its folder to a project first (project_save).")


def text_of(path: Path, limit: int = 200_000) -> str:
    suffix = path.suffix.lower()
    if suffix == ".docx":
        with zipfile.ZipFile(path) as archive:
            xml = archive.read("word/document.xml").decode("utf-8", "replace")
        xml = re.sub(r"</w:p>", "\n", xml)
        xml = re.sub(r"<w:tab/>", "\t", xml)
        return re.sub(r"<[^>]+>", "", xml)[:limit]
    if suffix == ".pdf":
        try:
            from pypdf import PdfReader  # type: ignore[import-not-found]
        except ImportError as exc:
            raise ValueError("Reading PDF files needs the pypdf package; open the PDF and use read_screen_text instead.") from exc
        reader = PdfReader(str(path))
        out: list[str] = []
        for page in reader.pages[:40]:
            out.append(page.extract_text() or "")
            if sum(map(len, out)) > limit:
                break
        return "\n".join(out)[:limit]
    if suffix in (".html", ".htm", ".xml"):
        raw = path.read_text(encoding="utf-8", errors="replace")[: limit * 2]
        return re.sub(r"\s+\n", "\n", re.sub(r"<[^>]+>", " ", raw))[:limit]
    return path.read_text(encoding="utf-8", errors="replace")[:limit]


def read(path: str, max_chars: int = 12000) -> dict:
    target = allowed(path)
    if not target.is_file():
        raise ValueError("There's no file there.")
    if target.suffix.lower() not in READABLE:
        raise ValueError(f"Can't read {target.suffix} files; readable: {', '.join(sorted(READABLE))}.")
    text = text_of(target)
    return {"path": str(target), "text": text[:max_chars], "cut": len(text) > max_chars}


def search(query: str, name: str | None = None, limit: int = 8) -> list[dict]:
    """Files whose name or text has the query's words, each with the lines around the best match."""
    words = [w for w in normalize(query or "").split() if len(w) > 1]
    if not words:
        raise ValueError("Say what to look for.")
    hits: list[tuple[int, dict]] = []
    for entry in files(name, 400):
        path = Path(entry["path"])
        score = sum(3 for w in words if w in normalize(path.name))
        snippet = ""
        try:
            text = text_of(path, 120_000)
        except (OSError, ValueError, KeyError, zipfile.BadZipFile):
            text = ""
        lowered = normalize(text)
        found = [lowered.find(w) for w in words if w in lowered]
        score += len(found)
        if found:
            at = min(found)
            # normalize() keeps the text's length close enough to point at the same place in the original.
            snippet = " ".join(text[max(0, at - 200): at + 400].split())
        if score:
            hits.append((score, {**entry, "snippet": snippet}))
    hits.sort(key=lambda h: -h[0])
    return [h[1] for h in hits[:limit]]
