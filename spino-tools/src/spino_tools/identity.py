"""Facts about Spino (its names), for the app. Spino's words are always the model's own: no fixed greeting lives here."""

FULL_NAME = "Spinosaur"
SHORT_NAME = "Spino"
PRODUCT = "T-Rex"
WAKE_WORD = "Spino"


def describe() -> dict:
    return {"name": FULL_NAME, "call_me": SHORT_NAME, "part_of": PRODUCT, "wake_word": WAKE_WORD}
