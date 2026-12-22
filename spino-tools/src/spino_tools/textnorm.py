"""Name matching that works for spoken Arabic and English."""

from __future__ import annotations

import re
import unicodedata

_DIACRITICS = re.compile("[\u0610-\u061a\u064b-\u065f\u0670\u06d6-\u06ed\u0640]")
_ARABIC_FOLD = str.maketrans({
    "أ": "ا", "إ": "ا", "آ": "ا", "ٱ": "ا",
    "ى": "ي", "ئ": "ي", "ؤ": "و", "ة": "ه",
})
_SPACES = re.compile(r"\s+")


def normalize(text: str) -> str:
    """Lower-case, without Arabic diacritics or tatweel, with common letter variants folded."""
    if not text:
        return ""
    text = unicodedata.normalize("NFKC", text)
    text = _DIACRITICS.sub("", text).translate(_ARABIC_FOLD).casefold()
    return _SPACES.sub(" ", text).strip()
