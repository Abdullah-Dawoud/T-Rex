"""Spino's long memory of the person: short facts they told it ("my brother is Ahmed", "I like dark themes", "my CV is in
Documents\\CV"), kept across chats and days, the way agent memory layers such as mem0 do it, but local and plain: memory.json in
Spino's data folder, which the person can read and edit. Found again by the words they share with what is asked.
"""

from __future__ import annotations

import time

from . import store
from .textnorm import normalize

FILE = "memory.json"
MAX_FACTS = 500


def _facts() -> list[dict]:
    data = store.read_json(FILE, [])
    return data if isinstance(data, list) else []


def remember(fact: str) -> dict:
    fact = " ".join((fact or "").split())
    if not fact or len(fact) > 400:
        raise ValueError("Give one short fact (up to 400 characters).")
    facts = _facts()
    key = normalize(fact)
    for item in facts:
        if normalize(item.get("fact", "")) == key:
            return item
    item = {"id": max((f.get("id", 0) for f in facts), default=0) + 1, "fact": fact, "at": time.strftime("%Y-%m-%d")}
    facts.append(item)
    store.write_json(FILE, facts[-MAX_FACTS:])
    return item


def recall(query: str = "", limit: int = 15) -> list[dict]:
    """Facts that share words with the query, best first; the newest ones when the query is empty."""
    facts = _facts()
    words = {w for w in normalize(query or "").split() if len(w) > 1}
    if not words:
        return facts[-limit:][::-1]
    scored = []
    for item in facts:
        text = normalize(item.get("fact", ""))
        score = sum(1 for w in words if w in text)
        if score:
            scored.append((score, item.get("id", 0), item))
    scored.sort(key=lambda s: (-s[0], -s[1]))
    return [s[2] for s in scored[:limit]]


def forget(fact_id: int) -> bool:
    facts = _facts()
    kept = [f for f in facts if f.get("id") != fact_id]
    if len(kept) == len(facts):
        return False
    store.write_json(FILE, kept)
    return True
