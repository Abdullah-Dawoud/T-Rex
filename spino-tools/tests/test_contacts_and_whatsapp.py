import json
import urllib.parse

import pytest

from spino_tools import contacts, whatsapp


def test_contacts_live_in_the_app_data_folder(data_dir):
    contacts.save("Test Person", aliases=["تست"], whatsapp=["+20 100 000 0000"])
    stored = json.loads((data_dir / "contacts.json").read_text(encoding="utf-8"))
    assert stored["contacts"][0]["full_name"] == "Test Person"


def test_nickname_match_ignores_diacritics_and_letter_variants():
    contacts.save("Test Person", aliases=["مامَا", "أحمد الشغل"])
    assert contacts.find("ماما")[0]["full_name"] == "Test Person"
    assert contacts.find("احمد الشغل")[0]["full_name"] == "Test Person"


def test_exact_match_wins_over_partial():
    contacts.save("Ali")
    contacts.save("Ali Hassan")
    assert [c["full_name"] for c in contacts.find("ali")] == ["Ali"]


def test_default_number_is_used():
    saved = contacts.save("P", whatsapp=[{"value": "+201000000001"}, {"value": "+201000000002", "default": True}])
    assert contacts.summary(saved)["whatsapp"] == "+201000000002"


def test_update_and_delete():
    saved = contacts.save("Old")
    contacts.save("New", contact_id=saved["id"])
    assert contacts.find("new") and not contacts.find("old")
    assert contacts.delete(saved["id"]) and not contacts.delete(saved["id"])


@pytest.mark.parametrize("raw,expected", [("+20 100 123 4567", "201001234567"), ("0020-100-123-4567", "201001234567")])
def test_international_numbers(raw, expected):
    assert whatsapp.international_number(raw) == expected


def test_local_number_needs_a_country_code(monkeypatch):
    with pytest.raises(ValueError):
        whatsapp.international_number("01001234567")
    monkeypatch.setenv("SPINO_DEFAULT_COUNTRY_CODE", "20")
    assert whatsapp.international_number("01001234567") == "201001234567"


def test_draft_opens_the_chat_and_never_sends(fake_windows):
    contacts.save("Test Person", aliases=["ماما"], whatsapp=["+201001234567"])
    result = whatsapp.draft_message("ماما", "جاي في السكة & هكلمك")
    assert result["ok"] and result["sent"] is False
    assert len(fake_windows.started) == 1
    link = fake_windows.started[0]
    parsed = urllib.parse.urlparse(link)
    query = urllib.parse.parse_qs(parsed.query)
    assert parsed.scheme == "whatsapp" and query["phone"] == ["201001234567"]
    assert query["text"] == ["جاي في السكة & هكلمك"]


def test_ambiguous_contact_asks_which_one(fake_windows):
    contacts.save("Ahmed One", aliases=["ahmed"])
    contacts.save("Ahmed Two", aliases=["ahmed"])
    result = whatsapp.draft_message("ahmed", "hi")
    assert result["needs_choice"] and len(result["candidates"]) == 2
    assert fake_windows.started == []


def test_unknown_contact_opens_nothing(fake_windows):
    assert not whatsapp.draft_message("nobody", "hi")["ok"]
    assert fake_windows.started == []


def test_a_contact_saved_by_whatsapp_username_gets_a_draft_found_by_search(fake_windows, monkeypatch):
    from spino_tools import control

    class Keys:
        def __init__(self):
            self.pressed = []

        def bring(self, app, wait=8.0):
            return True

        def keys(self, shortcut):
            self.pressed.append(shortcut)
            return {"ok": True}

        class io:
            @staticmethod
            def sleep(seconds):
                pass

    hands = Keys()
    monkeypatch.setattr(control, "hands", lambda: hands)
    contacts.save("Sara Ahmed", aliases=["سارة"], usernames=["@sara.a"])
    found = contacts.find("سارة")
    assert len(found) == 1 and found[0]["usernames"] == ["sara.a"]
    result = whatsapp.draft_message("سارة", "هكلمك بالليل")
    assert result["ok"] and result["sent"] is False and result["via"] == "username"
    assert hands.pressed == ["ctrl+f", "down", "enter"]
    assert fake_windows.typed == ["sara.a", "هكلمك بالليل"]
    assert fake_windows.enters == 0  # never sent


def test_a_bad_username_is_refused():
    assert whatsapp.draft_by_username("X", "a\nb", "hi")["ok"] is False
