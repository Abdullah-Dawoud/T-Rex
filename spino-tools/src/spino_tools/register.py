"""Adds spino-tools to the AI apps on this computer, so any of them can use Spino.

    spino-tools-register --clients claude,cursor,codex            # register
    spino-tools-register --clients claude,cursor,codex --dry-run  # only show what would change
    spino-tools-register --clients claude --remove                # take it out again

Each app's config file is backed up next to itself before it changes, and only the
"spino" entry is added or replaced; everything else in the file is kept as it was.
"""

from __future__ import annotations

import argparse
import json
import os
import re
import shutil
import sys
import time
from pathlib import Path

SERVER_NAME = "spino"


def launch_command() -> tuple[str, list[str]]:
    """How an app should start spino-tools: this same Python, as a module."""
    return sys.executable, ["-m", "spino_tools"]


def config_paths(home: Path | None = None, appdata: Path | None = None) -> dict[str, Path]:
    home = home or Path.home()
    if appdata is None:
        appdata = Path(os.environ["APPDATA"]) if os.environ.get("APPDATA") else (
            home / "Library" / "Application Support" if sys.platform == "darwin" else home / ".config")
    return {
        "claude": appdata / "Claude" / "claude_desktop_config.json",
        "cursor": home / ".cursor" / "mcp.json",
        "codex": home / ".codex" / "config.toml",
    }


def _backup(path: Path) -> Path | None:
    if not path.exists():
        return None
    backup = path.with_name(path.name + f".bak-trex-{time.strftime('%Y%m%d-%H%M%S')}")
    shutil.copy2(path, backup)
    return backup


def update_json_config(path: Path, command: str, args: list[str], remove: bool = False) -> str:
    """The new text of a JSON config with mcpServers.spino added, replaced or removed."""
    data: dict = {}
    if path.exists() and path.read_text(encoding="utf-8").strip():
        data = json.loads(path.read_text(encoding="utf-8"))
        if not isinstance(data, dict):
            raise ValueError(f"{path} is not a JSON object; left unchanged.")
    servers = data.setdefault("mcpServers", {})
    if not isinstance(servers, dict):
        raise ValueError(f"mcpServers in {path} is not an object; left unchanged.")
    if remove:
        servers.pop(SERVER_NAME, None)
    else:
        servers[SERVER_NAME] = {"command": command, "args": args}
    return json.dumps(data, indent=2, ensure_ascii=False) + "\n"


_TOML_SECTION = re.compile(r"(?ms)^\[mcp_servers\.spino\]\s*$.*?(?=^\[|\Z)")


def _toml_string(value: str) -> str:
    return '"' + value.replace("\\", "\\\\").replace('"', '\\"') + '"'


def update_toml_config(path: Path, command: str, args: list[str], remove: bool = False) -> str:
    """The new text of Codex's config.toml with [mcp_servers.spino] added, replaced or removed."""
    text = path.read_text(encoding="utf-8") if path.exists() else ""
    text = _TOML_SECTION.sub("", text).rstrip() + ("\n" if text.strip() else "")
    if not remove:
        block = (f"\n[mcp_servers.{SERVER_NAME}]\n"
                 f"command = {_toml_string(command)}\n"
                 f"args = [{', '.join(_toml_string(a) for a in args)}]\n")
        text = text + block if text else block.lstrip("\n")
    try:
        import tomllib

        tomllib.loads(text)
    except ModuleNotFoundError:  # Python 3.10 and older: no checker, the text is still well-formed
        pass
    return text


def register(clients: list[str], dry_run: bool = False, remove: bool = False,
             paths: dict[str, Path] | None = None) -> list[str]:
    paths = paths or config_paths()
    command, args = launch_command()
    report = []
    for client in clients:
        if client not in paths:
            report.append(f"{client}: unknown app (use claude, cursor or codex)")
            continue
        path = paths[client]
        try:
            new = (update_toml_config if path.suffix == ".toml" else update_json_config)(path, command, args, remove)
        except (ValueError, json.JSONDecodeError) as exc:
            report.append(f"{client}: {exc}")
            continue
        if dry_run:
            report.append(f"{client}: would write {path}")
            continue
        path.parent.mkdir(parents=True, exist_ok=True)
        backup = _backup(path)
        path.write_text(new, encoding="utf-8")
        report.append(f"{client}: {'removed from' if remove else 'added to'} {path}" + (f" (backup: {backup.name})" if backup else ""))
    return report


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(prog="spino-tools-register", description="Let your AI apps use Spino's tools.")
    parser.add_argument("--clients", default="claude,cursor,codex", help="Comma-separated: claude, cursor, codex")
    parser.add_argument("--dry-run", action="store_true")
    parser.add_argument("--remove", action="store_true")
    args = parser.parse_args(argv)
    clients = [c.strip().lower() for c in args.clients.split(",") if c.strip()]
    for line in register(clients, dry_run=args.dry_run, remove=args.remove):
        print(line)
    print("Restart the apps you registered so they load Spino.")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
