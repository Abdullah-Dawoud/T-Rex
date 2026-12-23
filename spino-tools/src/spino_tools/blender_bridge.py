"""Runs inside Blender (started by blender.py): takes Python from Spino's folder and runs it in the open window, statement by
statement at full speed, with the view redrawn many times a second. Not imported by Spino itself."""

import ast
import contextlib
import importlib.util
import io
import json
import os
import time
import traceback

import bpy

BOX = os.environ["SPINO_BLENDER_BOX"]
_spec = importlib.util.spec_from_file_location("spino_blender_limits", os.path.join(os.path.dirname(os.path.abspath(__file__)), "blender_limits.py"))
limits = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(limits)
TURN = 0.05  # seconds of work before Blender gets to redraw and to answer the person
_space = {}
_job = None
_beat = 0.0
_was_dirty = bpy.context.preferences.is_dirty
_splash = bpy.context.preferences.view.show_splash
bpy.context.preferences.view.show_splash = False  # it would lie over the work; put back as it was below


def _fresh_space():
    import bmesh
    import mathutils

    own = limits.own_builtins()
    _space.update({"__name__": "__main__", "__builtins__": own, "bpy": bpy, "bmesh": bmesh, "math": own["__import__"]("math"),
                   "random": own["__import__"]("random"), "mathutils": mathutils,
                   "Vector": mathutils.Vector, "Euler": mathutils.Euler, "Matrix": mathutils.Matrix, "Color": mathutils.Color})


def _view():
    """The window, 3D view and region the code works in (most operators need one)."""
    for window in bpy.context.window_manager.windows:
        areas = sorted((a for a in window.screen.areas if a.type == "VIEW_3D"), key=lambda a: -a.width * a.height)
        if areas:
            return {"window": window, "area": areas[0], "region": next(r for r in areas[0].regions if r.type == "WINDOW")}
    return None


class _Job:
    def __init__(self, name, code):
        self.name, self.code, self.output, self.done, self.error = name, code, io.StringIO(), 0, ""
        self.objects = set(bpy.data.objects.keys())
        try:
            tree = ast.parse(code)
            self.steps, self.error = tree.body, limits.problem(tree)
        except SyntaxError as exc:
            self.steps, self.error = [], f"SyntaxError on line {exc.lineno}: {exc.msg}"

    def step(self):
        """The next statement. False when there is none left."""
        if self.error or self.done >= len(self.steps):
            return False
        node = self.steps[self.done]
        view, text = _view(), ast.unparse(node)
        # Opening a file replaces the window the code works in, so that runs without one held.
        held = view if view and not any(word in text for word in ("open_mainfile", "read_homefile", "read_factory", "quit_blender")) else None
        last = isinstance(node, ast.Expr) and self.done == len(self.steps) - 1
        try:
            with contextlib.redirect_stdout(self.output), (bpy.context.temp_override(**held) if held else contextlib.nullcontext()):
                if last:
                    value = eval(compile(ast.Expression(node.value), "<spino>", "eval"), _space)
                    if value is not None and not isinstance(value, set):
                        print(repr(value)[:2000])
                else:
                    exec(compile(ast.Module([node], []), "<spino>", "exec"), _space)
        except Exception as exc:
            lines = [f.lineno for f in traceback.extract_tb(exc.__traceback__) if f.filename == "<spino>"]
            self.error = f"{type(exc).__name__}: {exc} (line {lines[0] if lines else node.lineno}: {self.code.splitlines()[(lines[0] if lines else node.lineno) - 1].strip()[:160]})"
            return False
        self.done += 1
        return True

    def look(self):
        """What was just made stays in sight."""
        names = set(bpy.data.objects.keys())
        if names - self.objects and (view := _view()):
            try:
                with bpy.context.temp_override(**view):
                    if view["area"].spaces.active.region_3d.view_perspective != "CAMERA":
                        bpy.ops.view3d.view_all(center=False)
            except Exception:
                pass
        for window in bpy.context.window_manager.windows:
            for area in window.screen.areas:
                area.tag_redraw()

    def finish(self, stopped=False):
        self.look()
        result = {"ok": not self.error and not stopped, "statements_done": self.done, "of": len(self.steps)}
        if stopped:
            result["stopped"] = True
        if self.error:
            result["error"] = self.error
            result["note"] = "What came before that line is done and stays; send only the rest, put right."
        if said := self.output.getvalue().strip():
            result["output"] = said[-4000:]
        result["objects"] = [{"name": o.name, "type": o.type, "at": [round(v, 2) for v in o.location], "size": [round(v, 2) for v in o.dimensions]}
                             for o in list(bpy.context.scene.objects)[-40:]]
        result["file"] = bpy.data.filepath
        path = os.path.join(BOX, self.name)
        with open(path + ".out", "w", encoding="utf-8") as out:
            json.dump(result, out, ensure_ascii=False)
        os.replace(path + ".out", path + ".done")


def _take(name):
    try:
        os.unlink(os.path.join(BOX, name))
        return True
    except OSError:
        return False


def _tick():
    global _job, _beat
    try:
        if time.monotonic() - _beat > 0.5:
            _beat = time.monotonic()
            with open(os.path.join(BOX, "ready"), "w") as ready:
                ready.write(str(os.getpid()))
        if _job is not None:
            if _take("stop"):
                _job.finish(stopped=True)
                _job = None
            else:
                until = time.monotonic() + TURN
                while _job.step():
                    if time.monotonic() > until:
                        return 0.0
                _job.finish()
                _job = None
        waiting = sorted((e for e in os.scandir(BOX) if e.name.endswith(".run")), key=lambda e: e.stat().st_mtime)
        if waiting:
            with open(waiting[0].path, encoding="utf-8") as code:
                text = code.read()
            _take(waiting[0].name)
            _take("stop")
            _job = _Job(waiting[0].name[:-4], text)
            return 0.0
    except Exception:
        traceback.print_exc()
        _job = None
    return 0.05


def _settle():
    bpy.context.preferences.view.show_splash = _splash
    bpy.context.preferences.is_dirty = _was_dirty


_fresh_space()
bpy.app.timers.register(_tick, first_interval=0.1, persistent=True)
bpy.app.timers.register(_settle, first_interval=2.0, persistent=True)
