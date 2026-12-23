"""Spino's own hidden terminal and direct file writing: the fastest way for everything a command does better than clicks (making,
moving, renaming or finding files and folders, many files at once, system details, a program started with an argument, a
conversion with an installed tool, git, winget).

The person asked for this. It runs with their rights, so it is kept to what they would want:

- No window ever shows (PowerShell started hidden); what it prints shows live in T-Rex's Terminal, and a long command goes on by itself
  while Spino works on. When the person stops Spino, every command still running ends with it (jobs.py).
- Commands that wreck the system or a drive, turn off protection, add accounts, run code downloaded from the internet or read stored
  passwords and keys are refused outright, whatever the wording.
- A command that deletes, overwrites in bulk or sends something runs only with confirmed=true, which the model may set only after
  the person said yes to that exact step.
- write_file keeps a copy of a file it replaces (in Spino's data folder, backups\\), so an edit can be undone.
"""

from __future__ import annotations

import os
import re
import shutil
import sys
import time
from pathlib import Path

from . import jobs, store

# Never run, whatever the context: system-wide damage, disabled protection, new accounts, code fetched and run, stored secrets.
REFUSED = [
    (r"\bformat(\.com)?\s+[a-z]:", "formatting a drive"),
    (r"\b(format-volume|clear-disk|initialize-disk|remove-partition|diskpart|bcdedit|bootrec)\b", "changing disks or how Windows starts"),
    (r"\b(shutdown(\.exe)?|stop-computer|restart-computer|logoff)\b", "shutting down or restarting the computer"),
    (r"\b(vssadmin|wbadmin)\b.*\bdelete\b|\bshadowcopy\b.*\bdelete\b|\bcipher\s+/w\b", "deleting backups or wiping a drive"),
    (r"\breg(\.exe)?\s+delete\s+hklm|remove-item\s+.*hklm:", "deleting system settings"),
    (r"(set-mppreference|add-mppreference)|netsh\s+advfirewall\s+set\b.*\boff\b|\bset-netfirewallprofile\b",
     "turning off virus or firewall protection"),
    (r"\bnet\s+(user|localgroup)\b.*\s/add\b|\bnew-localuser\b|\badd-localgroupmember\b", "adding accounts or admin rights"),
    (r"\b(iex|invoke-expression)\b.*\b(iwr|irm|invoke-webrequest|invoke-restmethod|downloadstring|curl|wget)\b"
     r"|\b(iwr|irm|invoke-webrequest|invoke-restmethod|curl|wget)\b.*\|\s*(iex|invoke-expression|sh|bash|cmd|powershell|pwsh)\b",
     "running code straight from the internet"),
    (r"login\s+data|\\cookies\b|\bid_rsa\b|\bid_ed25519\b|\.aws[\\/]credentials|\bcmdkey\b|\bmimikatz\b|\blsass\b|"
     r"convertfrom-securestring|get-storedcredential|\bvaultcmd\b", "reading stored passwords, cookies or keys"),
    (r"\b(takeown|icacls)\b.*\\windows\b|set-executionpolicy\s+.*-scope\s+localmachine", "changing system permissions"),
    (r"(remove-item|\brm\b|\bri\b|\bdel\b|\berase\b|\brd\b|\brmdir\b)[^|;]*\s[\"']?([a-z]:[\\/]*(\*[.*]*)?[\"']?(\s|$)|[a-z]:[\\/]+(windows|program files|programdata|users[\\/]*(\*[.*]*)?[\"']?(\s|$)))",
     "deleting a drive, Windows, programs or every user's folders"),
]

# Run only with confirmed=true (after the person's yes): deleting, overwriting in bulk, sending, installing or removing programs.
NEEDS_YES = [
    (r"\b(remove-item|rm|ri|del|erase|rd|rmdir|clear-content|clc|clear-recyclebin)\b|\.delete\(|::delete\w*\(", "deletes files"),
    (r"\brobocopy\b.*\s/(mir|purge|mov|move)\b", "deletes files that are only on one side"),
    (r"\b(send-mailmessage)\b", "sends something"),
    (r"\bwinget\s+(uninstall|remove)\b|\buninstall-package\b", "removes a program"),
    (r"\bgit\s+(push|reset\s+--hard|clean\s+-[a-z]*f)", "changes a repository irreversibly or publishes it"),
    (r"\b(stop-process|spps|kill|taskkill)\b|\.kill\(", "closes programs without saving"),
]

MAX_OUTPUT = 8000


# Files that hold keys, passwords or a browser's sign-ins: not for the model, by a command or directly.
_SECRET = re.compile(r"[\\/]\.ssh[\\/]id_[^\\/]*(?<!\.pub)$|[\\/]\.aws[\\/]credentials$|[\\/](login data|cookies|key4\.db|logins\.json)$", re.I)

LONGEST = 45.0  # seconds one call waits: whoever called gives a call up that answers nothing for long


def home() -> Path:
    return Path(os.environ.get("USERPROFILE") or Path.home()).resolve()


def check(command: str, confirmed: bool) -> str:
    """Why a command may not run now ("" when it may)."""
    text = (command or "").lower()
    for pattern, what in REFUSED:
        if re.search(pattern, text):
            return f"Refused: that command would be {what}. Spino never does that."
    if not confirmed:
        for pattern, what in NEEDS_YES:
            if re.search(pattern, text):
                return f"This command {what}. Ask the person first; run it again with confirmed=true only after their yes."
    return ""


def _shell(command: str) -> list[str]:
    if sys.platform == "win32":
        program = shutil.which("pwsh") or shutil.which("powershell") or "powershell"
        # UTF-8 output, so Arabic file names come back readable.
        prefix = "[Console]::OutputEncoding=[Text.Encoding]::UTF8; $ProgressPreference='SilentlyContinue'; "
        return [program, "-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", prefix + command]
    return ["bash", "-c", command]


def run(command: str = "", folder: str | None = None, timeout: float = 20, confirmed: bool = False, job: int | None = None,
        stop: bool = False) -> dict:
    """Runs a command and waits up to `timeout` seconds. One that takes longer goes on by itself: its number comes back, to look at it
    again (job) or stop it (job and stop)."""
    seconds = max(0.5, min(LONGEST, float(timeout)))
    if job is not None:
        running = jobs.get(int(job))
        if running is None:
            raise ValueError(f"There is no command number {job}.")
        if stop:
            running.kill()
            return {"ok": True, "stopped": True, "job": running.id}
        running.wait(seconds)
        return _said(running)
    command = (command or "").strip()
    if not command or len(command) > 20000:
        raise ValueError("Give one command (or a few joined with ;).")
    problem = check(command, confirmed)
    if problem:
        return {"ok": False, "error": problem}
    where = Path(os.path.expandvars(os.path.expanduser(folder))) if folder else home()
    if not where.is_dir():
        raise ValueError(f"There's no folder at {where}.")
    started = jobs.Command(_shell(command), command, str(where))
    started.wait(seconds)
    return _said(started)


def finish(result: dict, seconds: float) -> dict:
    """The result of a command that was still running, once it has ended or after `seconds`: with everything it printed, and ok only when
    it ended well. Any other result as it is."""
    if not result.get("still_running") or (running := jobs.get(int(result.get("job") or 0))) is None:
        return result
    running.wait(max(0.0, seconds))
    later = _said(running)
    if later.get("still_running"):
        later["output"] = (result.get("output", "") + later.get("output", ""))[-MAX_OUTPUT:]
        if not later["output"]:
            del later["output"]
    return later


def _said(command: jobs.Command) -> dict:
    """What a command printed since it was last looked at, and how it ended or that it still runs."""
    out, err, code = command.out, command.err, command.process.returncode
    if command.running:
        result: dict = {"ok": True, "still_running": True, "job": command.id,
                        "note": "It goes on by itself. Go on with other steps; run_command with this job shows more of it, with stop=true ends it."}
        fresh = out[command.read:] if len(out) >= command.read else out
        command.read = len(out)
        out = fresh
    else:
        result = {"ok": code == 0, "exit_code": code, "seconds": round(command.ended - command.started, 2)}
        if command.stopped:
            result["stopped"] = True
    if out.strip():
        result["output"] = out[-MAX_OUTPUT:] if len(out) > MAX_OUTPUT else out
        if len(out) > MAX_OUTPUT:
            result["output_cut"] = f"only the last {MAX_OUTPUT} of {len(out)} characters"
    if err.strip():
        result["errors"] = err[-3000:]
    return result


def _own_path(path: str) -> Path:
    target = Path(os.path.expandvars(os.path.expanduser((path or "").strip().strip('"')))).resolve()
    root = home()
    if not (target == root or root in target.parents):
        raise ValueError("Spino writes and reads files only inside your own folders.")
    return target


def write_file(path: str, text: str, append: bool = False) -> dict:
    target = _own_path(path)
    if not isinstance(text, str):
        raise ValueError("Give the file's text as text.")
    if len(text) > 5_000_000:
        raise ValueError("That's more than 5 MB of text.")
    data = text.encode("utf-8", "replace")  # before the file is touched
    target.parent.mkdir(parents=True, exist_ok=True)
    backup = None
    if target.exists() and not append:
        if not target.is_file():
            raise ValueError("There's a folder with that name.")
        folder = store.data_dir() / "backups"
        folder.mkdir(parents=True, exist_ok=True)
        backup = folder / f"{time.strftime('%Y%m%d-%H%M%S')}-{target.name}"
        shutil.copy2(target, backup)
    with target.open("ab" if append else "wb") as handle:
        handle.write(data)
    result = {"ok": True, "path": str(target), "characters": len(text)}
    if backup:
        result["earlier_copy"] = str(backup)
    return result


def read_file(path: str, max_chars: int = 20000) -> dict:
    target = _own_path(path)
    if _SECRET.search(str(target)):
        raise ValueError("Refused: that file holds keys or passwords. Spino never reads those.")
    if not target.is_file():
        raise ValueError(f"There's no file at {target}.")
    if target.stat().st_size > 20_000_000:
        raise ValueError("That file is too big to read whole; use run_command to look into it.")
    text = target.read_text(encoding="utf-8", errors="replace")
    return {"ok": True, "path": str(target), "text": text[:max_chars], "cut": len(text) > max_chars, "characters": len(text)}
