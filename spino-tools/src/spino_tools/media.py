"""Video and picture jobs done directly on the file, the way an expert would: exact, quick, and without clicking through an editor.

- Video: cut a part out (from one time to another), with ffmpeg when it is on this computer. The cut is copied without re-encoding
  where the times allow, so it takes a second even for a long video.
- Pictures: resize, crop, rotate, flip, brighten, add contrast, black-and-white, sharpen, blur, change the format, with Pillow.

The result is always a new file next to the original ("name (cut).mp4", "name (edited).png"); the original is never changed or
deleted. Only files in the person's own folders are used. ffmpeg is run as a program with a fixed list of arguments, never through
a shell.
"""

from __future__ import annotations

import os
import re
import shutil
import subprocess
import sys
from pathlib import Path

VIDEO = {".mp4", ".mov", ".mkv", ".avi", ".webm", ".m4v", ".wmv", ".mp3", ".wav", ".m4a", ".aac", ".flac", ".ogg"}
PICTURE = {".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp", ".tif", ".tiff"}


def _home() -> Path:
    return Path(os.environ.get("USERPROFILE") or Path.home()).resolve()


def own_file(path: str, kinds: set[str]) -> Path:
    """A file of the person's (under their home folder) of one of `kinds`."""
    target = Path(os.path.expandvars(os.path.expanduser((path or "").strip().strip('"')))).resolve()
    home = _home()
    if not (target == home or home in target.parents):
        raise ValueError("Only files in your own folders can be edited.")
    if not target.is_file():
        raise ValueError(f"There's no file at {target}.")
    if target.suffix.lower() not in kinds:
        raise ValueError(f"{target.suffix or 'That'} files can't be edited here.")
    return target


def new_name(original: Path, tag: str, suffix: str | None = None) -> Path:
    """'clip (cut).mp4', then 'clip (cut 2).mp4' and so on: never over an existing file."""
    suffix = suffix or original.suffix
    candidate = original.with_name(f"{original.stem} ({tag}){suffix}")
    n = 2
    while candidate.exists():
        candidate = original.with_name(f"{original.stem} ({tag} {n}){suffix}")
        n += 1
    return candidate


def seconds(when: str | float | int) -> float:
    """'1:05', '00:01:05.5', '65', '65s', '1m5s' → seconds."""
    if isinstance(when, (int, float)):
        value = float(when)
    else:
        text = str(when).strip().lower().replace(",", ".")
        if match := re.fullmatch(r"(?:(\d+)h)?\s*(?:(\d+)m)?\s*(?:(\d+(?:\.\d+)?)s)?", text):
            if any(match.groups()):
                h, m, s = (float(g) if g else 0.0 for g in match.groups())
                return h * 3600 + m * 60 + s
        parts = text.split(":")
        if not 1 <= len(parts) <= 3 or not all(re.fullmatch(r"\d+(?:\.\d+)?", p) for p in parts):
            raise ValueError(f"'{when}' isn't a time; say it like 1:05 or 65.")
        value = 0.0
        for part in parts:
            value = value * 60 + float(part)
    if value < 0:
        raise ValueError("A time can't be negative.")
    return value


def find_ffmpeg() -> str | None:
    found = shutil.which("ffmpeg")
    if found:
        return found
    if sys.platform == "win32":
        local = Path(os.environ.get("LOCALAPPDATA", ""))
        for pattern in ("Microsoft/WinGet/Packages/*FFmpeg*/**/bin/ffmpeg.exe", "Programs/ffmpeg/bin/ffmpeg.exe"):
            for hit in local.glob(pattern):
                return str(hit)
        for hit in Path(os.environ.get("ProgramFiles", r"C:\Program Files")).glob("ffmpeg*/bin/ffmpeg.exe"):
            return str(hit)
        if Path(r"C:\ffmpeg\bin\ffmpeg.exe").is_file():
            return r"C:\ffmpeg\bin\ffmpeg.exe"
    return None


def trim(path: str, start: str, end: str, exact: bool = False) -> dict:
    source = own_file(path, VIDEO)
    begin, finish = seconds(start), seconds(end)
    if finish <= begin:
        raise ValueError("The end has to come after the start.")
    ffmpeg = find_ffmpeg()
    if not ffmpeg:
        return {"ok": False, "error": "ffmpeg isn't on this computer, so the video can't be cut directly. Open it in Clipchamp (it "
                "comes with Windows) and trim it there, or ask the person to install ffmpeg (winget install ffmpeg)."}
    target = new_name(source, "cut")
    command = [ffmpeg, "-hide_banner", "-loglevel", "error", "-y", "-ss", f"{begin:.3f}", "-i", str(source), "-t", f"{finish - begin:.3f}"]
    # Copying the streams is instant but starts at the nearest key frame; exact re-encodes for a frame-exact cut.
    command += ["-c:v", "libx264", "-preset", "veryfast", "-crf", "18", "-c:a", "aac"] if exact else ["-c", "copy", "-avoid_negative_ts", "make_zero"]
    command.append(str(target))
    done = subprocess.run(command, capture_output=True, text=True, timeout=1800, check=False,
                          creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))
    if done.returncode != 0 or not target.exists():
        if target.exists():
            target.unlink()
        return {"ok": False, "error": "ffmpeg couldn't cut it: " + (done.stderr or "").strip()[-300:]}
    return {"ok": True, "saved": str(target), "from": begin, "to": finish, "exact": exact}


def edit_picture(path: str, steps: list[dict], save_as: str | None = None) -> dict:
    from PIL import Image, ImageEnhance, ImageFilter, ImageOps

    source = own_file(path, PICTURE)
    image = Image.open(source)
    image.load()
    done: list[str] = []
    for step in steps[:20]:
        what = str(step.get("do", "")).strip().lower()
        if what == "resize":
            width, height = step.get("width"), step.get("height")
            if not width and not height:
                raise ValueError("resize needs a width or a height.")
            ratio = image.width / image.height
            size = (int(width or round(int(height) * ratio)), int(height or round(int(width) / ratio)))
            image = image.resize(size, Image.LANCZOS)
        elif what == "crop":
            box = step.get("box")
            if not (isinstance(box, list) and len(box) == 4):
                raise ValueError("crop needs box: [left, top, right, bottom] in pixels.")
            image = image.crop(tuple(int(v) for v in box))
        elif what == "rotate":
            image = image.rotate(-float(step.get("degrees", 90)), expand=True)
        elif what == "flip":
            image = ImageOps.mirror(image) if step.get("direction", "horizontal") == "horizontal" else ImageOps.flip(image)
        elif what in ("brightness", "contrast", "color", "sharpness"):
            enhancer = {"brightness": ImageEnhance.Brightness, "contrast": ImageEnhance.Contrast, "color": ImageEnhance.Color,
                        "sharpness": ImageEnhance.Sharpness}[what]
            image = enhancer(image.convert("RGB") if image.mode not in ("RGB", "RGBA") else image).enhance(float(step.get("amount", 1.2)))
        elif what in ("grayscale", "black and white"):
            image = ImageOps.grayscale(image)
        elif what == "blur":
            image = image.filter(ImageFilter.GaussianBlur(float(step.get("amount", 2))))
        elif what == "autocontrast":
            image = ImageOps.autocontrast(image.convert("RGB"))
        else:
            raise ValueError(f"Unknown step '{what}': resize, crop, rotate, flip, brightness, contrast, color, sharpness, grayscale, "
                             "blur, autocontrast.")
        done.append(what)
    suffix = None
    if save_as:
        suffix = "." + save_as.lower().lstrip(".")
        if suffix not in PICTURE:
            raise ValueError("save_as is a picture format: png, jpg, webp, bmp, gif, tiff.")
    target = new_name(source, "edited", suffix)
    if target.suffix.lower() in (".jpg", ".jpeg") and image.mode in ("RGBA", "P", "LA"):
        image = image.convert("RGB")
    image.save(target)
    return {"ok": True, "saved": str(target), "size": list(image.size), "done": done}
