"""Filling forms in one step: any app's, and web pages in the browser.

A form is read once through the system's accessibility layer (text boxes, drop-downs, check boxes, radio buttons, with their labels
and what they hold now), the model says what goes where in its own words ("First name": "Abdullah", "Country": "Egypt"), and every
field is set directly, without the mouse or typing key by key. That is many times faster than clicking each field, and works while
the window is on another screen or behind the person's own window.

Never filled: password fields (the person types those). Nothing is submitted here: the model presses the form's button itself once
the fields are right, and asks the person first when the form applies, pays or sends something for them.
"""

from __future__ import annotations

import difflib

from .textnorm import normalize

TRUE_WORDS = {"yes", "true", "1", "on", "checked", "tick", "نعم", "اه", "ايوه", "أيوه", "صح", "اختار"}


def _words(text: str) -> str:
    return " ".join(normalize(text or "").replace("*", " ").replace(":", " ").split())


def match(fields: list[dict], key: str) -> dict | None:
    """The field `key` means: its id ("#3"), its exact label, a label that contains it (or that it contains), or the closest label."""
    key = (key or "").strip()
    if key.startswith("#") and key[1:].isdigit():
        return next((f for f in fields if f.get("id") == int(key[1:])), None)
    wanted = _words(key)
    if not wanted:
        return None
    named = [f for f in fields if f.get("kind") != "radio"]
    for f in named:
        if _words(f.get("name", "")) == wanted:
            return f
    for f in named:
        name = _words(f.get("name", ""))
        if name and (wanted in name or name in wanted):
            return f
    labels = {_words(f.get("name", "")): f for f in named if f.get("name")}
    close = difflib.get_close_matches(wanted, list(labels), n=1, cutoff=0.6)
    return labels[close[0]] if close else None


def _radio(fields: list[dict], key: str, value: str) -> dict | None:
    """A radio button: the group is named by `key` and the choice by `value` ("Gender": "Male"), or the button itself by `key`."""
    radios = [f for f in fields if f.get("kind") == "radio"]
    group, choice = _words(key), _words(value)
    in_group = [f for f in radios if group and (group in _words(f.get("group", "")) or _words(f.get("group", "")) in group)] or radios
    for f in in_group:
        if _words(f.get("name", "")) == choice:
            return f
    for f in in_group:
        if choice and choice in _words(f.get("name", "")):
            return f
    if _words(value) in TRUE_WORDS:
        return next((f for f in radios if _words(f.get("name", "")) == group), None)
    return None


def plan(fields: list[dict], values: dict[str, str]) -> tuple[list[tuple[dict, str]], dict[str, str]]:
    """Which field each value goes to. Returns (field, value) pairs, and the keys left over with why."""
    pairs: list[tuple[dict, str]] = []
    left: dict[str, str] = {}
    used: set[int] = set()
    for key, value in values.items():
        value = "" if value is None else str(value)
        field = match(fields, key)
        if field is None or field.get("id") in used:
            field = _radio(fields, key, value)
        if field is None:
            left[key] = "no field like that on the form"
            continue
        if field.get("password"):
            left[key] = "a password field: the person types that themselves"
            continue
        used.add(field.get("id"))
        pairs.append((field, value))
    return pairs, left


def wants_checked(value: str) -> bool:
    return _words(value) in TRUE_WORDS
