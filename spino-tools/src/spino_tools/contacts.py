"""The person's contacts, with nicknames ("ماما", "Ahmed work").

Stored as contacts.json in the app-data folder (see store.py). Each contact:
{"id", "full_name", "aliases": [], "phones": [], "whatsapp": [], "usernames": [], "emails": [], "notes"}.
"usernames" are WhatsApp usernames, for people saved without a number.
A phone, WhatsApp number or email is either a string or {"value": ..., "default": true}.
"""

from __future__ import annotations

import uuid
from typing import Any

from . import store
from .textnorm import normalize

FILE = "contacts.json"
_LIST_FIELDS = ("aliases", "phones", "whatsapp", "usernames", "emails")


def load() -> list[dict]:
    data = store.read_json(FILE, {"contacts": []})
    contacts = data.get("contacts", []) if isinstance(data, dict) else []
    return [c for c in contacts if isinstance(c, dict)]


def _save(contacts: list[dict]) -> None:
    store.write_json(FILE, {"contacts": contacts})


def _names(contact: dict) -> list[str]:
    return [normalize(n) for n in [contact.get("full_name", ""), *contact.get("aliases", [])] if isinstance(n, str) and n.strip()]


def find(query: str) -> list[dict]:
    """Exact name or nickname matches first; only when there are none, partial matches."""
    wanted = normalize(query)
    if not wanted:
        return []
    contacts = load()
    exact = [c for c in contacts if wanted in _names(c)]
    if exact:
        return exact
    return [c for c in contacts if any(wanted in name or (len(name) > 2 and name in wanted) for name in _names(c))]


def default_value(items: Any) -> str | None:
    """The entry marked default, else the first one."""
    if not isinstance(items, list) or not items:
        return None
    first = None
    for item in items:
        value = item.get("value") if isinstance(item, dict) else item
        if not isinstance(value, str) or not value.strip():
            continue
        if first is None:
            first = value.strip()
        if isinstance(item, dict) and item.get("default"):
            return value.strip()
    return first


def save(full_name: str, aliases: list[str] | None = None, phones: list[str] | None = None,
         whatsapp: list[str] | None = None, emails: list[str] | None = None, notes: str = "",
         contact_id: str | None = None, usernames: list[str] | None = None) -> dict:
    """Adds a contact, or replaces the one with contact_id."""
    if not full_name or not full_name.strip():
        raise ValueError("full_name is required")
    contact = {
        "id": contact_id or f"contact_{uuid.uuid4().hex[:8]}",
        "full_name": full_name.strip(),
        "aliases": [a.strip() for a in aliases or [] if isinstance(a, str) and a.strip()],
        "phones": list(phones or []),
        "whatsapp": list(whatsapp or []),
        "usernames": [u.strip().lstrip("@") for u in usernames or [] if isinstance(u, str) and u.strip()],
        "emails": list(emails or []),
        "notes": notes or "",
    }
    contacts = load()
    if contact_id:
        for index, existing in enumerate(contacts):
            if existing.get("id") == contact_id:
                contacts[index] = contact
                _save(contacts)
                return contact
        raise ValueError(f"No contact with id {contact_id}")
    contacts.append(contact)
    _save(contacts)
    return contact


def delete(contact_id: str) -> bool:
    contacts = load()
    kept = [c for c in contacts if c.get("id") != contact_id]
    if len(kept) == len(contacts):
        return False
    _save(kept)
    return True


def summary(contact: dict) -> dict:
    """What a tool reply shows: the name and the default ways to reach them, not the whole record."""
    return {
        "id": contact.get("id"),
        "full_name": contact.get("full_name"),
        "aliases": contact.get("aliases", []),
        "phone": default_value(contact.get("phones")),
        "whatsapp": default_value(contact.get("whatsapp")) or default_value(contact.get("phones")),
        "username": default_value(contact.get("usernames")),
        "email": default_value(contact.get("emails")),
    }
