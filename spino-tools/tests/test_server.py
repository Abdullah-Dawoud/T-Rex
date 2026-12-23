"""Security properties of the server as a whole."""

import inspect
import json
import os
import subprocess
import sys
from pathlib import Path

import pytest

from spino_tools import identity, server

SRC = Path(server.__file__).parent


def tools():
    return {tool.name: tool for tool in server.mcp._tool_manager.list_tools()}


def test_every_tool_says_whether_it_is_destructive():
    for name, tool in tools().items():
        assert tool.annotations is not None, name
        assert tool.annotations.destructiveHint is not None, name


def test_tools_that_remove_or_force_are_marked_destructive():
    for name in ["force_close_app", "contact_delete", "planner_remove", "planner_clear_done", "routine_delete"]:
        assert tools()[name].annotations.destructiveHint, name


def test_no_tool_takes_a_password_or_secret():
    for name, tool in tools().items():
        params = set(tool.parameters.get("properties", {}))
        assert not {p for p in params if any(w in p.lower() for w in ("password", "secret", "token", "api_key"))}, name


def test_no_tool_sends_mail_and_the_one_terminal_is_guarded():
    # The person asked for a hidden terminal (speed): run_command is the only one, and it refuses what harms the system and waits for
    # their yes before deleting or sending.
    names = set(tools()) - {"spino_confirm_send", "spino_cancel_send"}
    assert not {n for n in names if any(w in n for w in ("email", "shell", "powershell", "send"))}
    assert {n for n in names if "command" in n} == {"run_command"}
    assert "Ask the person first" in server.run_command("Remove-Item notes.txt")["error"]


def test_the_only_sending_tool_is_destructive_so_clients_ask():
    assert tools()["spino_confirm_send"].annotations.destructiveHint


def test_source_has_no_network_listener_or_shell():
    for path in SRC.rglob("*.py"):
        text = path.read_text(encoding="utf-8")
        for banned in ("0.0.0.0", "uvicorn", "FastAPI", "shell=True", "os.system(", "streamable-http", "\"sse\""):
            assert banned not in text, f"{banned} in {path.name}"


def test_only_stdio_transport_is_accepted(capsys):
    assert server.main(["--transport", "sse"]) == 2
    assert server.main(["--transport", "streamable-http"]) == 2
    assert "stdio only" in capsys.readouterr().err


def test_nothing_is_ready_made():
    # No fixed greeting, no command phrases, no ready drawings: the model decides every word and every action.
    assert "greeting_ar" not in server.spino_identity() and server.spino_identity()["call_me"] == "Spino"
    names = set(tools())
    assert not {"spino_command", "draw_shape"} & names
    assert not hasattr(identity, "GREETING_AR")


def test_server_answers_over_stdio(tmp_path):
    """Starts the real server, lists its tools over MCP stdio, and stops it."""
    requests = [
        {"jsonrpc": "2.0", "id": 1, "method": "initialize",
         "params": {"protocolVersion": "2025-06-18", "capabilities": {}, "clientInfo": {"name": "test", "version": "0"}}},
        {"jsonrpc": "2.0", "method": "notifications/initialized"},
        {"jsonrpc": "2.0", "id": 2, "method": "tools/list"},
    ]
    env = {**os.environ, "SPINO_DATA_DIR": str(tmp_path), "PYTHONPATH": str(SRC.parent)}
    process = subprocess.Popen([sys.executable, "-m", "spino_tools"], stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                               stderr=subprocess.DEVNULL, text=True, encoding="utf-8", env=env)
    try:
        for request in requests:
            process.stdin.write(json.dumps(request) + "\n")
        process.stdin.flush()
        listed = None
        for line in process.stdout:  # the server answers in order; stop at the tools/list reply
            reply = json.loads(line)
            if reply.get("id") == 2:
                listed = reply["result"]["tools"]
                break
    finally:
        process.stdin.close()
        process.wait(timeout=30)
    assert listed is not None
    assert {"open_app", "whatsapp_draft", "contact_find", "routine_get", "draw_strokes"} <= {t["name"] for t in listed}


def test_a_whatsapp_draft_waits_for_the_persons_yes(monkeypatch):
    monkeypatch.setattr(server.whatsapp, "draft_message", lambda contact, text: {"ok": True, "to": "Mom", "opened": True})
    result = server.whatsapp_draft("mom", "on my way")
    assert result["needs_confirmation"] == {"to": "Mom", "text": "on my way"}
    assert server.spino_cancel_send() == {"ok": True, "cancelled": True}
    assert server.spino_confirm_send("Mom", "on my way")["sent"] is False      # nothing left to send
