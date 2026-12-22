"""WhatsApp drafts for saved contacts.

Spino never sends a message by itself. It opens the WhatsApp chat with the text already
typed in the message box; the person (or Spino's own confirmation step in the app,
after the person says yes) presses send. This replaces the graduation project's
routines that typed the text and pressed Enter with no confirmation.
"""

from __future__ import annotations

import os
import re
from urllib.parse import quote

from . import apps, contacts

_DIGITS = re.compile(r"\D")


def international_number(raw: str, default_country_code: str | None = None) -> str:
    """Digits only, in international form, as WhatsApp's link needs (no +, no leading zeros)."""
    raw = (raw or "").strip()
    if raw.startswith("+"):
        digits = _DIGITS.sub("", raw)
    elif raw.startswith("00"):
        digits = _DIGITS.sub("", raw)[2:]
    else:
        digits = _DIGITS.sub("", raw)
        if digits.startswith("0"):
            code = default_country_code or os.environ.get("SPINO_DEFAULT_COUNTRY_CODE", "")
            if not code.isdigit():
                raise ValueError("This number is in local form. Save it with its country code (like +20...) "
                                 "or set SPINO_DEFAULT_COUNTRY_CODE.")
            digits = code + digits[1:]
    if not 8 <= len(digits) <= 15:
        raise ValueError("That doesn't look like a phone number.")
    return digits


def draft_link(number: str, text: str) -> str:
    return f"whatsapp://send?phone={number}&text={quote(text, safe='')}"


def draft_message(contact: str, text: str) -> dict:
    """Opens the chat with `contact` with `text` typed in. Nothing is sent."""
    if not text or not text.strip():
        return {"ok": False, "error": "The message is empty."}
    if len(text) > 4000:
        return {"ok": False, "error": "The message is too long for one WhatsApp message."}
    matches = contacts.find(contact)
    if not matches:
        return {"ok": False, "error": f"No saved contact called '{contact}'. Add them in Contacts first."}
    if len(matches) > 1:
        return {"ok": False, "needs_choice": True,
                "candidates": [{"id": c.get("id"), "full_name": c.get("full_name")} for c in matches]}
    person = contacts.summary(matches[0])
    if not person["whatsapp"] and person.get("username"):
        return draft_by_username(person["full_name"], person["username"], text.strip())
    if not person["whatsapp"]:
        return {"ok": False, "error": f"{person['full_name']} has no WhatsApp number or username saved."}
    number = international_number(person["whatsapp"])
    plat = apps._need_platform()
    plat.start(draft_link(number, text.strip()))
    return {"ok": True, "sent": False, "to": person["full_name"], "text": text.strip(),
            "note": "The chat is open with the message typed in. Nothing was sent; it goes only when send is pressed."}


def draft_by_username(full_name: str, username: str, text: str) -> dict:
    """For a contact saved by WhatsApp username (no number): opens WhatsApp, finds the chat by searching the username, and types the
    message in its box. Nothing is sent. WhatsApp's own search does the finding, so it works for usernames and saved names alike."""
    from . import control

    username = username.strip()
    if not username or len(username) > 64 or any(c in username for c in "\r\n\t"):
        return {"ok": False, "error": "That username doesn't look right."}
    opened = apps.open_app("whatsapp")
    if not opened.get("ok"):
        return {"ok": False, "error": "WhatsApp didn't open: " + str(opened.get("error", ""))}
    hands = control.hands()
    if not hands.bring("whatsapp", wait=10.0):
        return {"ok": False, "error": "WhatsApp opened but didn't come to the front."}
    hands.keys("ctrl+f")                 # WhatsApp's chat search
    hands.io.sleep(0.4)
    apps.type_text(username)
    hands.io.sleep(1.2)                  # let the search find the chat
    hands.keys("down")
    hands.keys("enter")
    hands.io.sleep(0.8)
    apps.type_text(text)
    return {"ok": True, "sent": False, "to": full_name, "text": text, "via": "username",
            "note": "WhatsApp is open on the chat found by the username, with the message typed in. Nothing was sent; check the chat, then send."}


def press_send() -> dict:
    """Presses Enter in WhatsApp to send the typed-in draft.

    Only for the Spino app to call after the person said yes to that exact draft. It refuses
    unless WhatsApp is the window with the keyboard, so Enter can never land in another app.
    """
    plat = apps._need_platform()
    front = plat.foreground_process()
    if not front.startswith("whatsapp"):
        return {"ok": False, "sent": False,
                "error": "WhatsApp isn't the window in front, so nothing was sent. Open the chat and press send there."}
    plat.press_enter()
    return {"ok": True, "sent": True}
