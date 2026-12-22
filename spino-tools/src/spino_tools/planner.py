"""A small daily planner: tasks due today or overdue, add, complete, rename, defer, remove."""

from __future__ import annotations

import time
from datetime import date, timedelta

from . import store

FILE = "daily_planner.json"


def _today() -> str:
    return date.today().isoformat()


def _load() -> list[dict]:
    data = store.read_json(FILE, {"today_tasks": []})
    tasks = data.get("today_tasks", []) if isinstance(data, dict) else []
    return [t for t in tasks if isinstance(t, dict)]


def _save(tasks: list[dict]) -> None:
    store.write_json(FILE, {"today_tasks": tasks})


def due(tasks: list[dict] | None = None) -> list[dict]:
    """Tasks scheduled for today or earlier (overdue). Future tasks are left out."""
    tasks = _load() if tasks is None else tasks
    today = _today()
    return [t for t in tasks if t.get("scheduled_date", today) <= today]


def _find(tasks: list[dict], task_id: int) -> dict:
    for task in tasks:
        if task.get("id") == task_id:
            return task
    raise ValueError(f"No task with id {task_id}")


def add(texts: list[str]) -> list[dict]:
    tasks = _load()
    added = []
    for text in texts:
        if not isinstance(text, str) or not text.strip():
            continue
        task = {
            "id": max((t.get("id", 0) for t in tasks), default=0) + 1,
            "task": text.strip(),
            "status": "pending",
            "scheduled_date": _today(),
            "created_at": time.strftime("%Y-%m-%dT%H:%M:%S"),
        }
        tasks.append(task)
        added.append(task)
    if not added:
        raise ValueError("No task text given")
    _save(tasks)
    return added


def complete(task_id: int) -> dict:
    tasks = _load()
    task = _find(tasks, task_id)
    task["status"] = "done"
    _save(tasks)
    return task


def rename(task_id: int, new_text: str) -> dict:
    if not new_text or not new_text.strip():
        raise ValueError("new_text is required")
    tasks = _load()
    task = _find(tasks, task_id)
    task["task"] = new_text.strip()
    _save(tasks)
    return task


def defer(task_id: int, days: int = 1) -> dict:
    days = days if isinstance(days, int) and days > 0 else 1
    tasks = _load()
    task = _find(tasks, task_id)
    task["scheduled_date"] = (date.today() + timedelta(days=days)).isoformat()
    _save(tasks)
    return task


def remove(task_id: int) -> None:
    tasks = _load()
    _find(tasks, task_id)
    _save([t for t in tasks if t.get("id") != task_id])


def clear_done() -> int:
    tasks = _load()
    kept = [t for t in tasks if t.get("status") != "done"]
    _save(kept)
    return len(tasks) - len(kept)
