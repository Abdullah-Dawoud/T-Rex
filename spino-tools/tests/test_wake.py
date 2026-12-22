import io
import json
import zipfile

import pytest

from spino_tools import wake


class Recognizer:
    def __init__(self, results):
        self.results = list(results)

    def AcceptWaveform(self, data):
        return bool(self.results)

    def Result(self):
        return json.dumps({"result": self.results.pop(0)})

    def PartialResult(self):
        return "{}"


def word(text, conf):
    return [{"word": text, "conf": conf}]


def test_sensitivity_sets_the_confidence_needed():
    assert wake.threshold_for(0) == 0.95 and wake.threshold_for(1) == 0.5
    assert wake.threshold_for(0.5) == 0.725
    assert wake.threshold_for(5) == 0.5 and wake.threshold_for(-1) == 0.95


def test_wakes_on_a_clear_spino_only():
    clock = iter([10.0, 20.0, 30.0])
    detector = wake.WakeDetector(Recognizer([word("spino", 0.9), word("[unk]", 1.0), word("spino", 0.4), word("spinosaur", 0.99)]),
                                 0.5, clock=lambda: next(clock))
    assert [detector.feed(b"x") for _ in range(4)] == [True, False, False, True]


def test_one_word_wakes_once_not_twice():
    times = iter([10.0, 10.5, 13.0])
    detector = wake.WakeDetector(Recognizer([word("spino", 0.9)] * 3), 0.5, clock=lambda: next(times))
    assert [detector.feed(b"x") for _ in range(3)] == [True, False, True]


def test_a_broken_result_is_ignored():
    assert not wake.WakeDetector(Recognizer([]), 0.5).heard("not json")


def words(*pairs):
    return [{"word": w, "conf": c} for w, c in pairs]


def test_a_sound_alike_phrase_wakes_only_with_every_word_clear():
    clock = iter([10.0, 20.0, 30.0])
    detector = wake.WakeDetector(Recognizer([words(("spin", 0.9), ("oh", 0.8)), words(("spin", 0.9), ("oh", 0.3)),
                                             words(("oh", 0.9), ("spin", 0.9)), words(("[unk]", 1), ("spee", 0.9), ("no", 0.9))]),
                                 0.5, clock=lambda: next(clock))
    assert [detector.feed(b"x") for _ in range(4)] == [True, False, False, True]


def test_odd_results_are_ignored():
    detector = wake.WakeDetector(Recognizer([]), 0.5)
    assert not detector.heard("[]")
    assert not detector.heard(json.dumps({"result": [{"word": "spino", "conf": "high"}, "spino"]}))


def test_the_vocabulary_is_only_the_wake_phrases():
    assert json.loads(wake.grammar()) == ["spino", "spinosaur", "spinosaurus", "spee no", "spin oh", "spin no", "[unk]"]
    assert json.loads(wake.grammar((("spin", "oh"),))) == ["spin oh", "[unk]"]


def test_only_phrases_the_model_knows_are_used(tmp_path):
    assert wake.vocabulary(tmp_path) is None and wake.phrases_for(None) == wake.WAKE_PHRASES
    (tmp_path / "graph").mkdir()
    (tmp_path / "graph" / "words.txt").write_text("<eps> 0\nSPIN 1\noh 2\nno 3\n\n", encoding="utf-8")
    assert wake.phrases_for(wake.vocabulary(tmp_path)) == (("spin", "oh"), ("spin", "no"))
    assert wake.phrases_for({"hello"}) == ()


def test_missing_parts_are_said_plainly(capsys, monkeypatch):
    import builtins

    real = builtins.__import__

    def refuse(name, *args, **kwargs):
        if name in {"vosk", "sounddevice"}:
            raise ImportError(name)
        return real(name, *args, **kwargs)

    monkeypatch.setattr(builtins, "__import__", refuse)
    assert wake.run(0.5) == 2
    assert capsys.readouterr().out.startswith("ERROR ")


def _zip(entries):
    buffer = io.BytesIO()
    with zipfile.ZipFile(buffer, "w") as bundle:
        for name, data in entries.items():
            bundle.writestr(name, data)
    return buffer.getvalue()


class _Response(io.BytesIO):
    def __enter__(self):
        return self

    def __exit__(self, *exc):
        return False


def test_download_unpacks_the_model_folder(tmp_path, monkeypatch):
    archive = _zip({f"{wake.MODEL_NAME}/am/final.mdl": b"m", f"{wake.MODEL_NAME}/conf/model.conf": b"c"})
    monkeypatch.setattr(wake.urllib.request, "urlopen", lambda url, timeout: _Response(archive))
    path = wake.download_model(target=tmp_path)
    assert (path / "am" / "final.mdl").read_bytes() == b"m"
    assert wake.download_model(target=tmp_path) == path  # already there: nothing downloaded again


def test_download_refuses_an_archive_that_writes_outside(tmp_path, monkeypatch):
    archive = _zip({"../evil.txt": b"x", f"{wake.MODEL_NAME}/a": b"y"})
    monkeypatch.setattr(wake.urllib.request, "urlopen", lambda url, timeout: _Response(archive))
    with pytest.raises(RuntimeError):
        wake.download_model(target=tmp_path)
    assert not (tmp_path.parent / "evil.txt").exists()


def test_the_packaged_model_is_found_next_to_the_packaged_python(tmp_path):
    python = tmp_path / "spino" / "python" / "python.exe"
    python.parent.mkdir(parents=True)
    python.write_bytes(b"")
    assert wake.bundled_models_dir(str(python)) == (tmp_path / "spino" / "models").resolve()
