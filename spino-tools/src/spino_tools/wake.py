"""The wake word: say "Spino" (سبينو) and Spino starts listening, without touching the keyboard.

It runs fully on this computer and sends no audio anywhere: Vosk (Apache-2.0), with its small English model
(about 40 MB), listens with a vocabulary of only the wake phrases, so everything else you say is heard as
"unknown". A Vosk model can only listen for words in its own dictionary, and "spino" may not be one of them, so the
phrases are "spino", "spinosaur" and "spinosaurus" where the model knows them, plus English words that sound like
"سبينو" ("spee no", "spin oh", "spin no"); the ones the model doesn't know are left out, and READY lists the rest.
When it hears a phrase with enough confidence it prints `WAKE` on a line of its own; T-Rex reads that and opens
Spino. It is off until you turn it on in T-Rex's Spino page.

    python -m spino_tools.wake --sensitivity 0.5
    python -m spino_tools.wake --download        # fetch the model once

Lines it prints: READY <phrases>, WAKE, and ERROR <reason>.
"""

from __future__ import annotations

import argparse
import json
import os
import shutil
import sys
import tempfile
import time
import urllib.request
import zipfile
from pathlib import Path
from typing import Callable, Protocol

# Each phrase is the words the recognizer has to hear in a row. The sound-alikes cover a model without "spino".
WAKE_PHRASES: tuple[tuple[str, ...], ...] = (
    ("spino",), ("spinosaur",), ("spinosaurus",), ("spee", "no"), ("spin", "oh"), ("spin", "no"),
)
MODEL_NAME = "vosk-model-small-en-us-0.15"
MODEL_URL = f"https://alphacephei.com/vosk/models/{MODEL_NAME}.zip"
SAMPLE_RATE = 16000
COOLDOWN_SECONDS = 2.0


def models_dir() -> Path:
    base = os.environ.get("LOCALAPPDATA")
    root = Path(base) / "Trex" / "spino-tools" if base else Path.home() / ".local" / "share" / "trex" / "spino-tools"
    return root / "models"


def earlier_models_dir() -> Path:
    """Where an earlier build (named Turbino) downloaded the model."""
    base = os.environ.get("LOCALAPPDATA")
    root = Path(base) / "Turbino" / "spino-tools" if base else Path.home() / ".local" / "share" / "turbino" / "spino-tools"
    return root / "models"


def bundled_models_dir(executable: str | None = None) -> Path:
    """The packaged T-Rex ships the model next to its own Python: spino/python/python.exe and spino/models/."""
    return Path(executable or sys.executable).resolve().parent.parent / "models"


def model_path() -> Path:
    for folder in (bundled_models_dir(), models_dir(), earlier_models_dir()):
        if (folder / MODEL_NAME).is_dir():
            return folder / MODEL_NAME
    return models_dir() / MODEL_NAME


def threshold_for(sensitivity: float) -> float:
    """Sensitivity 0..1 to the confidence a heard word needs: higher sensitivity wakes more easily (and more by mistake)."""
    sensitivity = min(1.0, max(0.0, sensitivity))
    return round(0.95 - 0.45 * sensitivity, 3)  # 0 -> 0.95, 0.5 -> 0.725, 1 -> 0.5


class Recognizer(Protocol):
    def AcceptWaveform(self, data: bytes) -> bool: ...
    def Result(self) -> str: ...
    def PartialResult(self) -> str: ...


class WakeDetector:
    """Feeds audio to a recognizer that only knows the wake words, and says when one was heard clearly enough."""

    def __init__(self, recognizer: Recognizer, sensitivity: float = 0.5, clock: Callable[[], float] = time.monotonic,
                 phrases: tuple[tuple[str, ...], ...] = WAKE_PHRASES):
        self._recognizer = recognizer
        self.threshold = threshold_for(sensitivity)
        self._clock = clock
        self._phrases = phrases
        self._last = -COOLDOWN_SECONDS

    def feed(self, pcm16: bytes) -> bool:
        if not self._recognizer.AcceptWaveform(pcm16):
            return False
        return self.heard(self._recognizer.Result())

    def heard(self, result_json: str) -> bool:
        try:
            result = json.loads(result_json or "{}")
        except json.JSONDecodeError:
            return False
        if not isinstance(result, dict):
            return False
        words = [(str(w.get("word", "")).lower(), _conf(w)) for w in result.get("result") or [] if isinstance(w, dict)]
        if not any(self._matches(words, start) for start in range(len(words))):
            return False
        now = self._clock()
        if now - self._last < COOLDOWN_SECONDS:
            return False
        self._last = now
        return True

    def _matches(self, words: list[tuple[str, float]], start: int) -> bool:
        for phrase in self._phrases:
            heard = words[start:start + len(phrase)]
            if len(heard) == len(phrase) and all(w == p and c >= self.threshold for (w, c), p in zip(heard, phrase)):
                return True
        return False


def _conf(word: dict) -> float:
    try:
        return float(word.get("conf", 0))
    except (TypeError, ValueError):
        return 0.0


def vocabulary(model: Path) -> set[str] | None:
    """The words the model can recognize, from graph/words.txt; None when the model doesn't list them."""
    listing = model / "graph" / "words.txt"
    if not listing.is_file():
        return None
    words = set()
    with listing.open(encoding="utf-8", errors="replace") as lines:
        for line in lines:
            parts = line.split()
            if parts:
                words.add(parts[0].lower())
    return words


def phrases_for(vocab: set[str] | None) -> tuple[tuple[str, ...], ...]:
    """The wake phrases this model can hear: every word of a phrase has to be in its dictionary."""
    if vocab is None:
        return WAKE_PHRASES
    return tuple(phrase for phrase in WAKE_PHRASES if all(word in vocab for word in phrase))


def grammar(phrases: tuple[tuple[str, ...], ...] = WAKE_PHRASES) -> str:
    return json.dumps([*(" ".join(phrase) for phrase in phrases), "[unk]"])


def download_model(url: str = MODEL_URL, target: Path | None = None) -> Path:
    """Downloads and unpacks the model once. Only files inside the model folder are written."""
    target = target or models_dir()
    final = target / MODEL_NAME
    if final.exists():
        return final
    target.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=target) as work:
        archive = Path(work) / "model.zip"
        with urllib.request.urlopen(url, timeout=120) as response, archive.open("wb") as out:  # noqa: S310 (fixed https URL)
            shutil.copyfileobj(response, out)
        with zipfile.ZipFile(archive) as bundle:
            root = Path(work).resolve()
            for member in bundle.infolist():
                destination = (root / member.filename).resolve()
                if root not in destination.parents and destination != root:
                    raise RuntimeError("The model archive has a file outside its folder; it was not unpacked.")
            bundle.extractall(root)
        unpacked = Path(work) / MODEL_NAME
        if not unpacked.is_dir():
            raise RuntimeError("The model archive didn't contain " + MODEL_NAME)
        shutil.move(str(unpacked), str(final))
    return final


def _say(line: str) -> None:
    print(line, flush=True)


def run(sensitivity: float) -> int:
    try:
        import sounddevice
        import vosk
    except ImportError:
        _say("ERROR The wake word needs its parts installed: run spino-tools\\install.ps1 -WakeWord")
        return 2
    if not model_path().exists():
        _say("ERROR The wake word model isn't downloaded: run spino-tools\\install.ps1 -WakeWord")
        return 2
    phrases = phrases_for(vocabulary(model_path()))
    if not phrases:
        _say("ERROR The wake word model can't hear any of the wake phrases")
        return 2
    vosk.SetLogLevel(-1)
    recognizer = vosk.KaldiRecognizer(vosk.Model(str(model_path())), SAMPLE_RATE, grammar(phrases))
    recognizer.SetWords(True)
    detector = WakeDetector(recognizer, sensitivity, phrases=phrases)
    try:
        with sounddevice.RawInputStream(samplerate=SAMPLE_RATE, blocksize=4000, dtype="int16", channels=1) as stream:
            _say("READY " + ", ".join(" ".join(phrase) for phrase in phrases))
            while True:
                data, _overflowed = stream.read(4000)
                if detector.feed(bytes(data)):
                    _say("WAKE")
    except KeyboardInterrupt:
        return 0
    except Exception as exc:  # the microphone went away, or the device failed
        _say("ERROR " + str(exc).replace("\n", " "))
        return 1


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(prog="spino-wake", description="Listen for the wake word \"Spino\".")
    parser.add_argument("--sensitivity", type=float, default=0.5, help="0 (strict) to 1 (wakes easily). Default 0.5.")
    parser.add_argument("--download", action="store_true", help="Download the wake word model and exit.")
    args = parser.parse_args(argv)
    if args.download:
        print(download_model())
        return 0
    return run(args.sensitivity)


if __name__ == "__main__":
    raise SystemExit(main())
