"""Routines: a named list of Spino tool steps, run with one command ("شغّل روتين الصبح").

The server only stores and returns routines. The Spino client runs the steps one by
one through its normal tool path, so every step keeps its own confirmation; nothing
here executes a step. Steps may only use Spino's safe tools: no force-closing, no
deleting, and no other routine.

Text in a step may refer to an earlier step's result with {{memory.TOOL_NAME}}, as in
the graduation project.
"""

from __future__ import annotations

from . import store

FILE = "routines.json"
MAX_STEPS = 30

# Filled in by server.py with the names of the tools a routine may use.
ALLOWED_STEP_TOOLS: set[str] = set()


def _load() -> dict:
    data = store.read_json(FILE, {})
    return data if isinstance(data, dict) else {}


def names() -> list[dict]:
    return [{"name": name, "description": value.get("description", ""), "steps": len(value.get("steps", []))}
            for name, value in sorted(_load().items()) if isinstance(value, dict)]


def get(name: str) -> dict:
    routine = _load().get(name)
    if not isinstance(routine, dict):
        raise ValueError(f"No routine called '{name}'.")
    return {"name": name, **routine}


def validate_steps(steps: list) -> list[dict]:
    if not isinstance(steps, list) or not steps:
        raise ValueError("A routine needs at least one step.")
    if len(steps) > MAX_STEPS:
        raise ValueError(f"A routine can have at most {MAX_STEPS} steps.")
    clean = []
    for index, step in enumerate(steps, 1):
        # A step may be just a sentence, the way the person says it ("open Chrome on YouTube"): Spino works it out when the
        # routine runs, like any request.
        if isinstance(step, str):
            if not step.strip():
                raise ValueError(f"Step {index} is empty.")
            step = {"tool": "words", "args": {"text": step.strip()}}
        if not isinstance(step, dict) or not isinstance(step.get("tool"), str) or not isinstance(step.get("args", {}), dict):
            raise ValueError(f"Step {index} must look like {{\"tool\": name, \"args\": {{...}}}}.")
        if step["tool"] not in ALLOWED_STEP_TOOLS:
            raise ValueError(f"Step {index} uses '{step['tool']}', which a routine can't use. Allowed: "
                             + ", ".join(sorted(ALLOWED_STEP_TOOLS)))
        clean.append({"tool": step["tool"], "args": dict(step.get("args", {}))})
    return clean


def save(name: str, description: str, steps: list) -> dict:
    name = (name or "").strip()
    if not name or len(name) > 80:
        raise ValueError("Give the routine a name of 1 to 80 characters.")
    routines = _load()
    routines[name] = {"description": (description or "").strip(), "steps": validate_steps(steps)}
    store.write_json(FILE, routines)
    return {"name": name, **routines[name]}


def delete(name: str) -> bool:
    routines = _load()
    if name not in routines:
        return False
    del routines[name]
    store.write_json(FILE, routines)
    return True
