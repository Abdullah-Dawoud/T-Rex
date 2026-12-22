import json
import sys

import pytest

from spino_tools import register


@pytest.fixture
def paths(tmp_path):
    return register.config_paths(home=tmp_path / "home", appdata=tmp_path / "appdata")


def test_registers_in_new_files(paths):
    register.register(["claude", "cursor", "codex"], paths=paths)
    for client in ("claude", "cursor"):
        data = json.loads(paths[client].read_text(encoding="utf-8"))
        assert data["mcpServers"]["spino"] == {"command": sys.executable, "args": ["-m", "spino_tools"]}
    codex = paths["codex"].read_text(encoding="utf-8")
    assert "[mcp_servers.spino]" in codex and 'args = ["-m", "spino_tools"]' in codex


def test_keeps_everything_else_and_backs_up(paths):
    paths["claude"].parent.mkdir(parents=True)
    paths["claude"].write_text(json.dumps({"mcpServers": {"other": {"command": "x"}}, "theme": "dark"}), encoding="utf-8")
    report = register.register(["claude"], paths=paths)
    data = json.loads(paths["claude"].read_text(encoding="utf-8"))
    assert data["theme"] == "dark" and "other" in data["mcpServers"] and "spino" in data["mcpServers"]
    assert "backup" in report[0]
    assert list(paths["claude"].parent.glob("*.bak-trex-*"))


def test_codex_section_is_replaced_not_duplicated(paths):
    paths["codex"].parent.mkdir(parents=True)
    paths["codex"].write_text('model = "o4"\n\n[mcp_servers.spino]\ncommand = "old"\nargs = []\n\n[mcp_servers.other]\ncommand = "y"\n',
                              encoding="utf-8")
    register.register(["codex"], paths=paths)
    text = paths["codex"].read_text(encoding="utf-8")
    assert text.count("[mcp_servers.spino]") == 1 and '"old"' not in text
    assert 'model = "o4"' in text and "[mcp_servers.other]" in text
    import tomllib

    assert tomllib.loads(text)["mcp_servers"]["spino"]["args"] == ["-m", "spino_tools"]


def test_windows_paths_are_escaped_in_toml(tmp_path):
    text = register.update_toml_config(tmp_path / "none.toml", r"C:\Users\me\venv\Scripts\python.exe", ["-m", "spino_tools"])
    import tomllib

    assert tomllib.loads(text)["mcp_servers"]["spino"]["command"] == r"C:\Users\me\venv\Scripts\python.exe"


def test_remove_and_dry_run(paths):
    register.register(["cursor"], paths=paths)
    register.register(["cursor"], paths=paths, remove=True)
    assert "spino" not in json.loads(paths["cursor"].read_text(encoding="utf-8"))["mcpServers"]
    assert "would write" in register.register(["claude"], paths=paths, dry_run=True)[0]
    assert not paths["claude"].exists()


def test_a_broken_config_is_left_alone(paths):
    paths["cursor"].parent.mkdir(parents=True)
    paths["cursor"].write_text("[1, 2]", encoding="utf-8")
    assert "left unchanged" in register.register(["cursor"], paths=paths)[0]
    assert paths["cursor"].read_text(encoding="utf-8") == "[1, 2]"
