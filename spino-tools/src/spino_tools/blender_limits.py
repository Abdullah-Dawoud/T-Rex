"""What Python sent to Blender may reach: Blender itself and a little arithmetic. Files, programs and the internet stay with run_command,
which asks the person where it must. Used on both sides: before the code is sent, and inside Blender, where it runs (so nothing of
Spino's is imported here)."""

import ast
import builtins
import types

MODULES = ("bpy", "bmesh", "mathutils", "bpy_extras", "gpu", "gpu_extras", "math", "cmath", "random", "colorsys", "itertools", "functools",
           "collections", "statistics", "string", "re", "time", "datetime", "typing", "dataclasses", "enum", "copy", "fractions")
_WHOLE = ("bpy", "bmesh", "mathutils", "bpy_extras", "gpu", "gpu_extras")
_FROM_BUILTINS = ("open", "exec", "eval", "compile", "input", "breakpoint", "vars", "help", "exit", "quit")
# Blender's own ways to run a file or a program, or to open an address.
_NAMES = {"run_script", "python_file_run", "execfile", "url_open", "url_open_preset", "path_open", "addon_install", "package_install",
          "package_install_files", "driver_namespace", "load_scripts", "modules_from_path", "console"}
_PLAIN = {"__init__", "__name__", "__doc__", "__str__", "__repr__", "__len__", "__iter__", "__next__", "__call__", "__eq__", "__lt__", "__hash__",
          "__add__", "__sub__", "__mul__", "__getitem__", "__setitem__", "__contains__", "__enter__", "__exit__", "__post_init__", "__file__",
          "__version__", "__annotations__"}
WHY = "blender_python is for Blender's own work; files, programs and the internet go through run_command."


def _refused(name):
    return name in _NAMES or name.startswith("_") and name not in _PLAIN


def problem(tree):
    """Why code may not run, or ""."""
    for node in ast.walk(tree):
        if isinstance(node, ast.Import):
            wanted = [alias.name for alias in node.names]
        elif isinstance(node, ast.ImportFrom):
            wanted = [node.module or "?"]
            if any(_refused(alias.name) for alias in node.names):
                return f"Line {node.lineno}: {WHY}"
        elif isinstance(node, ast.Attribute):
            own = isinstance(node.value, ast.Name) and node.value.id in ("self", "cls")
            if _refused(node.attr) and not (own and not node.attr.startswith("__")):
                return f"Line {node.lineno}: '.{node.attr}' can't be used here. {WHY}"
            continue
        elif isinstance(node, ast.Name) and (node.id in _FROM_BUILTINS and isinstance(node.ctx, ast.Load) or node.id in ("__import__", "__builtins__")):
            return f"Line {node.lineno}: '{node.id}' can't be used here. {WHY}"
        else:
            continue
        for name in wanted:
            if name.split(".")[0] not in MODULES:
                return f"Line {node.lineno}: '{name}' isn't there; these are: {', '.join(MODULES)}. {WHY}"
    return ""


def own_builtins():
    """The built-in functions the code gets."""
    kept = {name: value for name, value in vars(builtins).items() if name not in _FROM_BUILTINS}
    shown = {}

    def bring(name, globals=None, locals=None, fromlist=(), level=0):
        first = name.split(".")[0]
        if level or first not in MODULES:
            raise ImportError(f"'{name}' isn't there. {WHY}")
        module = builtins.__import__(name, None, None, fromlist, 0)
        if first in _WHOLE:
            return module
        if name not in shown:  # without the modules it uses itself (random has os in it)
            shown[name] = types.ModuleType(module.__name__)
            for key in getattr(module, "__all__", None) or dir(module):
                value = getattr(module, key, None)
                if not key.startswith("_") and not isinstance(value, types.ModuleType):
                    setattr(shown[name], key, value)
        return shown[name]

    def named(what):
        def call(thing, name, *rest):
            if _refused(str(name)):
                raise AttributeError(f"'{name}' can't be used here. {WHY}")
            return what(thing, name, *rest)
        return call

    kept.update({"__import__": bring, **{name: named(getattr(builtins, name)) for name in ("getattr", "setattr", "hasattr", "delattr")}})
    return kept
