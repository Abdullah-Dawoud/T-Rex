"""Spino projects: a named piece of the person's life or work ("Job hunt", "Graduation project") with the folders that belong to it
(a CV, certificates, applications) and notes Spino keeps on it.

When a job needs the person's own details (a form to fill from their CV, a cover letter, a project's facts), Spino looks in the
project's files instead of asking them. Only files a project points to can be read, and only to read, out of sight (documents.py):
nothing here opens, changes, moves or sends a file. Kept in projects.json in Spino's data folder.
"""

from __future__ import annotations

import difflib
import os
import time
from pathlib import Path

from . import documents, live, store
from .textnorm import normalize

FILE = "projects.json"
READABLE = documents.READABLE | documents.PICTURES
_NOT_THEIRS = {"node_modules", "__pycache__", "bin", "obj", "venv", "dist", "build", "target"}  # made by tools, not by the person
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


def _references(name: str | None) -> list[Path]:
    """What a project points to, folders and single files alike (T-Rex keeps them in two lists)."""
    return [Path(str(r)) for p in _projects(name) for key in ("files", "folders") for r in (p.get(key) or []) if r]


def _walk(name: str | None) -> list[tuple[float, Path]]:
    """Every file of a project (or of all of them) that can be read, newest first, a few folders deep."""
    found: dict[Path, float] = {}

    def add(path: Path) -> None:
        if path.suffix.lower() in READABLE and not path.name.startswith("~$"):  # ~$: Office's own lock file
            try:
                found[path] = path.stat().st_mtime
            except OSError:
                pass

    for reference in _references(name):
        if reference.is_file():
            add(reference)
        elif reference.is_dir():
            base_depth = len(reference.parts)
            for folder, subfolders, names in os.walk(reference):
                deep = len(Path(folder).parts) - base_depth >= 4
                subfolders[:] = [] if deep else [s for s in subfolders if not s.startswith(".") and s.lower() not in _NOT_THEIRS]
                for file in names:
                    add(Path(folder) / file)
                if len(found) > 4000:
                    break
    return sorted(((when, path) for path, when in found.items()), key=lambda f: -f[0])


def _entry(modified: float, path: Path) -> dict:
    return {"path": str(path), "name": path.name, "modified": time.strftime("%Y-%m-%d", time.localtime(modified))}


def files(name: str | None = None, limit: int = 200) -> list[dict]:
    """The readable files of a project (or every project's), newest first. `name` may also be one of the files."""
    if name and not _find_exactly(name):
        exact = _named(name, close=False)
        if exact or get(name) is None:
            return [_entry(path.stat().st_mtime, path) for path in (exact or _named(name))[:limit]]
    return [_entry(modified, path) for modified, path in _walk(name)[:limit]]


def allowed(path: str) -> Path:
    """A file may be read only when it is one a project points to, or inside one of the projects' folders."""
    target = Path(os.path.expandvars(os.path.expanduser(path.strip().strip('"')))).resolve()
    for reference in _references(None):
        root = reference.resolve()
        if target == root or root in target.parents and root.is_dir():
            return target
    raise ValueError("That file isn't in any project's folders. Add its folder to a project first (project_save).")


def _named(said: str, close: bool = True) -> list[Path]:
    """The project files meant by a path or a file's name (with or without its ending, or close to it), best first."""
    said = said.strip().strip('"')
    if not said:
        return []
    if "\\" in said or "/" in said or Path(said).is_absolute():
        target = allowed(said)
        if not target.exists():
            raise ValueError(f"There's no file at {target}.")
        return [path for _, path in _walk(None) if target in path.parents] if target.is_dir() else [target]
    wanted, everything = normalize(said), [path for _, path in _walk(None)]
    for fits in (lambda p: normalize(p.name) == wanted, lambda p: normalize(p.stem) == wanted, lambda p: close and wanted in normalize(p.name)):
        if found := [p for p in everything if fits(p)]:
            return found
    if not close:
        return []
    alike = set(difflib.get_close_matches(wanted, {normalize(p.stem) for p in everything}, n=1, cutoff=0.75))
    return [p for p in everything if normalize(p.stem) in alike]


def text_of(path: Path, limit: int = documents.MOST, until: float | None = None) -> str:
    return documents.text_of(path, limit, until)


def _only_online(path: Path) -> bool:
    """A OneDrive file that isn't on this computer: reading it would first download it."""
    return bool(getattr(path.stat(), "st_file_attributes", 0) & 0x400000)


def read(path: str, max_chars: int = 12000) -> dict:
    """The text of one file, by its path or name; a project's name gives the text of all its files."""
    if _find_exactly(path):
        return context(path, max_chars)
    found = _named(path)
    if not found and get(path):
        return context(path, max_chars)
    if not found:
        names = [p.name for _, p in _walk(None)]
        near = difflib.get_close_matches(path, names, n=5, cutoff=0.3) or names[:20]
        raise ValueError(f"No project has a file called '{path}'." + (f" The files are: {', '.join(near)}." if near else " The projects have no files yet."))
    target = found[0]
    if target.suffix.lower() in documents.PICTURES:
        return {"path": str(target), **documents.picture_facts(target)}
    text = text_of(target)
    return {"path": str(target), "text": text[:max_chars], "cut": len(text) > max_chars}


def _find_exactly(name: str) -> bool:
    data = _all()
    found = _find_key(data, name)
    return found is not None and _key(name) in (found, _key(data[found].get("name", "")))


def context(name: str, max_chars: int = 24000, seconds: float = 12.0) -> dict:
    """The text of everything a project points to, in one piece, newest file first, within max_chars: a short file whole, and the room
    that is left shared fairly by the long ones."""
    project = get(name)
    if project is None:
        known = [p["name"] for p in list_projects()]
        raise ValueError(f"There's no project called '{name}'." + (f" The projects are: {', '.join(known)}." if known else ""))
    deadline = time.monotonic() + seconds
    listed, texts = [], []
    walked = _walk(project.get("name", name))
    for modified, path in walked:
        entry = {"name": path.name, "path": str(path)}
        listed.append(entry)
        live.check()
        if len(texts) >= 60 or time.monotonic() > deadline:
            entry["note"] = "not read here; project_read it"
            continue
        try:
            if _only_online(path):
                entry["note"] = "only online, not on this computer; project_read it"
                continue
            if path.suffix.lower() in documents.PICTURES:
                facts = documents.picture_facts(path)
                entry["note"] = f"picture, {facts['format']} {facts['size'][0]}x{facts['size'][1]}"
                continue
            text = text_of(path, until=deadline)
        except (ValueError, OSError) as exc:
            entry["note"] = str(exc)
            continue
        if text:
            texts.append((entry, path, modified, text))
    room = max(0, max_chars - sum(len(entry["name"]) + 24 for entry, *_ in texts))
    share: dict[int, int] = {}
    # The shortest take what they need first; the rest is split evenly between those still waiting.
    for left, index in enumerate(sorted(range(len(texts)), key=lambda i: len(texts[i][3]))):
        share[index] = min(len(texts[index][3]), room // (len(texts) - left))
        room -= share[index]
    parts = []
    for index, (entry, path, modified, text) in enumerate(texts):
        if share[index] < len(text):
            entry["cut"] = True
        if share[index]:
            parts.append(f"## {path.name} ({time.strftime('%Y-%m-%d', time.localtime(modified))})\n{text[:share[index]]}")
    whole = "\n\n".join(parts)
    return {"project": project.get("name", name), "notes": project.get("notes", ""), "files": listed[:200], "text": whole[:max_chars],
            "cut": any(e.get("cut") for e in listed) or len(whole) > max_chars}


def search(query: str, name: str | None = None, limit: int = 8, seconds: float = 12.0) -> list[dict]:
    """Files whose name or text has the query's words, each with the lines around the best match. `name`: a project, or one file."""
    words = [w for w in normalize(query or "").split() if len(w) > 1]
    if not words:
        raise ValueError("Say what to look for.")
    deadline = time.monotonic() + seconds
    hits: list[tuple[int, dict]] = []
    for entry in files(name, 400):
        live.check()
        path = Path(entry["path"])
        score = sum(3 for w in words if w in normalize(path.name))
        snippet = ""
        try:
            text = "" if path.suffix.lower() in documents.PICTURES or time.monotonic() > deadline else text_of(path, until=deadline)
        except (OSError, ValueError):
            text = ""
        # Line by line, so the place found is the place shown (the folded text can be shorter than the original).
        lines = text.split("\n")
        folded = [normalize(line) for line in lines]
        counts = [sum(w in line for w in words) for line in folded]
        score += sum(any(w in line for line in folded) for w in words)
        if any(counts):
            best = counts.index(max(counts))
            around = " ".join(" ".join(lines[max(0, best - 2): best + 6]).split())
            snippet = around if len(around) <= 600 else " ".join(lines[best].split())[:600]
        if score:
            hits.append((score, {**entry, "snippet": snippet}))
    hits.sort(key=lambda h: -h[0])
    return [h[1] for h in hits[:limit]]
