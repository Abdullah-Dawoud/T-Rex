import sys

from spino_tools import store


def _point_at(tmp_path, monkeypatch):
    monkeypatch.delenv("SPINO_DATA_DIR", raising=False)
    monkeypatch.setenv("APPDATA", str(tmp_path))
    monkeypatch.setenv("XDG_DATA_HOME", str(tmp_path))
    if sys.platform == "win32":
        return tmp_path / "Trex" / "Spino", tmp_path / "Turbino" / "Spino"
    return tmp_path / "trex" / "spino", tmp_path / "turbino" / "spino"


def test_a_fresh_computer_uses_the_trex_folder(tmp_path, monkeypatch):
    current, _ = _point_at(tmp_path, monkeypatch)
    assert store.data_dir() == current
    assert current.is_dir()


def test_what_an_earlier_build_saved_stays_in_use(tmp_path, monkeypatch):
    current, earlier = _point_at(tmp_path, monkeypatch)
    earlier.mkdir(parents=True)
    assert store.data_dir() == earlier
    assert not current.exists()
    current.mkdir(parents=True)
    assert store.data_dir() == current
