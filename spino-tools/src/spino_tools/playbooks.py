"""App guides: short, expert know-how for the apps Spino works in (the shortcuts and the surest way to do common jobs).

Why guides rather than more tools or long skill files: a guide is a few hundred characters of local text, so it costs no extra
model call and no MCP round trip. It is attached to a tool's result the moment its app comes to the front (once every few
minutes per app), and app_guide gives it on request. The model then uses keyboard shortcuts and the app's own controls instead
of feeling its way around with the mouse.

The person can add or change guides: every *.md file in the "skills" folder inside Spino's data folder is a guide. Its first
line may say which apps it is for ("apps: krita, krita.exe"); without that line the file name is the app. A file with the same
name as a built-in guide replaces it.
"""

from __future__ import annotations

import re
import time
from pathlib import Path

from . import store
from .textnorm import normalize

# Each built-in guide: the names it is known by (process names, words in window titles, what people call it), and the text.
BUILT_IN: dict[str, tuple[tuple[str, ...], str]] = {
    "windows": (("windows", "explorer", "file explorer", "مستكشف الملفات", "الويندوز"), """
Windows: Win opens Start, type an app name and Enter starts it. Win+D desktop, Alt+Tab switch window, Win+Left/Right snap a
window to half the screen, Win+Shift+Left/Right moves the window in front to the other screen, Win+Up maximizes. Win+E File
Explorer; in it Ctrl+L or Alt+D types a path, F2 renames, Ctrl+Shift+N new folder. Win+V clipboard history, Win+Shift+S
screenshot of an area, Win+. emoji. Ctrl+Shift+Esc Task Manager. Several screens: screen_state lists every screen with its box;
a window lives on the screen that holds most of it, and positions there can be negative.
"""),
    "browser": (("chrome", "msedge", "edge", "firefox", "brave", "opera", "google chrome", "microsoft edge", "كروم", "ايدج", "المتصفح"), """
Browser: Ctrl+L (or F6) puts the cursor in the address bar: type a site or a search and Enter. Ctrl+T new tab, Ctrl+W close tab,
Ctrl+Tab / Ctrl+Shift+Tab next / previous tab, Ctrl+1..8 tab by number, Ctrl+Shift+T reopen a closed tab. Ctrl+F find on the page,
Alt+Left back, F5 reload, Ctrl+Plus/Minus zoom, Space or PageDown scroll, Home/End top/bottom. Forms: form_fields reads every field at once and
fill_form fills them all in one call (also on another screen or behind other windows); then check, and press the form's button.
On a page, Tab moves between links and fields and Enter opens; links and buttons are in window_controls by their text, so click_control them by name. Read a page with
read_screen_text before answering about it. For a known site open_url is fastest; to search, open_url with
https://www.google.com/search?q=... (words joined with +). Free tools that need no account: https://threejs.org/editor (3D
modelling), https://3dviewer.net (view 3D files), https://www.photopea.com (images), https://excalidraw.com (diagrams). Tinkercad
and Vectary need a sign-in.
"""),
    "paint": (("mspaint", "paint", "بينت", "البينت", "الرسام"), """
Paint: anything coloured or detailed goes on with ONE draw_picture call (a small SVG); draw_strokes is for lines with the tool and
colour chosen in Paint (points 0-1000 are fitted to the canvas). Ctrl+N new, Ctrl+S save, Ctrl+Z undo, Ctrl+Y redo, Ctrl+A select all, Delete clears the selection, Ctrl+E canvas
size (resize the canvas there, not by dragging), Ctrl+W resize/skew, Ctrl+Plus/Minus zoom, Ctrl+R rulers, Ctrl+G gridlines.
Tools are buttons by name: Pencil, Brushes, Fill with color, Text, Eraser, Color picker, Magnifier, and Shapes (Line, Rectangle,
Oval, ...): click_control the tool first (it shows selected), then draw. A table, chart or labelled
drawing: one draw_picture with rects, lines and text.
"""),
    "word": (("winword", "word", "microsoft word", "وورد", "الوورد"), """
Word: Ctrl+N new document, Ctrl+O open, Ctrl+S save, F12 save as, Ctrl+P print. Type text with type_text; Enter new paragraph,
Shift+Enter new line. Ctrl+B bold, Ctrl+I italic, Ctrl+U underline, Ctrl+E centre, Ctrl+L left, Ctrl+R right, Ctrl+J justify,
Ctrl+Shift+> / < font size, Ctrl+Alt+1/2/3 Heading 1/2/3, Ctrl+Shift+N normal style, Ctrl+Shift+L bullet list. Right-to-left
paragraph: Ctrl+Right Shift; left-to-right: Ctrl+Left Shift. Ctrl+A select all, Ctrl+H find and replace, Ctrl+Enter page break.
A table: Alt then N then T opens Insert Table (or set_control on the ribbon); Tab moves to the next cell and adds a row at the end.
Alt shows ribbon key tips: Alt, H Home, N Insert, P Layout. Prefer typing and shortcuts; the mouse only for what has none.
"""),
    "excel": (("excel", "microsoft excel", "اكسل", "الاكسل"), """
Excel: Ctrl+N new workbook, Ctrl+S save. Ctrl+G or F5 then a cell (A1) jumps there; the Name Box (set_control "Name Box") also
does. Type into the active cell with type_text: Tab moves right, Enter down; type a whole table row by row with Tab between cells
and Enter at the row end. A formula starts with = (=SUM(B2:B10)). Ctrl+T turns the range into a table, Alt+= AutoSum, Ctrl+Shift+L
filter, Ctrl+1 format cells, Ctrl+Space whole column, Shift+Space whole row, Ctrl+Arrow jump to the data's edge, Ctrl+D fill down,
Alt+H O I autofit column width. Alt, N, then a chart key inserts a chart. Sheet right-to-left: Alt, P, then the Sheet Right-to-Left
button. For a planner or study table, type headers first, then rows, then Ctrl+T.
"""),
    "powerpoint": (("powerpnt", "powerpoint", "باوربوينت", "البوربوينت"), """
PowerPoint: Ctrl+N new, Ctrl+M new slide, Ctrl+S save, F5 present from start, Shift+F5 from this slide, Esc ends. In a slide, Tab
moves between placeholders, Enter edits the selected one (type_text then Esc). Ctrl+D duplicate slide, Ctrl+G group, Ctrl+Shift+>
font bigger, Alt, H, L layout, Alt, G themes (Design). Designer ideas: Alt, G, D, then pick. Keep each slide short.
"""),
    "photoshop": (("photoshop", "فوتوشوب", "الفوتوشوب", "photopea", "gimp"), """
In Photoshop itself the quickest and exact way is a script, with no mouse: write the JavaScript (ExtendScript) to a .jsx file with
write_file, then run_command: (New-Object -ComObject Photoshop.Application).DoJavaScriptFile('C:\\path\\job.jsx'). One script opens, makes
layers, types text, filters, resizes and exports; set app.displayDialogs = DialogModes.NO first so that no window waits for an answer.
Illustrator takes scripts the same way (Illustrator.Application). A script that is refused: shortcuts.
Photoshop / Photopea / GIMP (same keys in Photopea): V move, M marquee, L lasso, W magic wand / object selection, C crop, B brush,
E eraser, G gradient/fill, T text, U shapes, I eyedropper, Z zoom, H hand. D default colours, X swap. [ and ] brush size. Ctrl+N new,
Ctrl+O open, Ctrl+S save, Ctrl+Shift+S save as, Ctrl+Alt+Shift+S (Alt+Shift+Ctrl+W) export. Ctrl+J duplicate layer, Ctrl+Shift+N new
layer, Ctrl+E merge down, Ctrl+T free transform (Enter applies), Ctrl+A select all, Ctrl+D deselect, Ctrl+Shift+I invert, Ctrl+Z
undo (Ctrl+Alt+Z steps back in Photoshop), Ctrl+L levels, Ctrl+M curves, Ctrl+U hue/saturation. With no Photoshop installed,
open https://www.photopea.com in the browser: it is free and needs no account.
"""),
    "blender": (("blender", "بلندر", "البلندر"), """
Blender (mouse over the 3D viewport for its keys): Shift+A add object, G move, R rotate, S scale (then X/Y/Z to lock an axis and a
number, Enter), Tab edit/object mode, 1/2/3 vertex/edge/face in edit mode, E extrude, I inset, Ctrl+R loop cut, Ctrl+B bevel, X or
Delete delete, Shift+D duplicate, Ctrl+J join, H hide, Alt+H unhide, Numpad 1/3/7 front/right/top view, Numpad 0 camera,
Numpad . frame selected, Home frame all, Z shading pie, F12 render image, Ctrl+F12 render animation, Ctrl+S save, F3 search any
command by name (fastest way to reach anything). Precise jobs are best done by typing values in the N panel (N toggles it).
"""),
    "revit": (("revit", "ريفيت", "الريفيت"), """
Build and change everything with revit_code (C# inside Revit: exact, no mouse, one Undo step per call); the shortcuts below are only
for when the person wants to watch it done by hand. A villa in a few calls:
1. No project open: NewProject(path), transaction false. Then read what there is: levels, All<WallType>(), Types(OST_Doors), so real names
are used. No door or window types: doc.LoadFamily from the content library folder (app.GetLibraryPaths()).
2. Shell in one call: LevelAt for each storey, outer and inner walls (Wall.Create with P(x,y), joined ends, top set to the next level by
WALL_HEIGHT_TYPE), Floor.Create from CurveLoops, a roof by footprint (set_DefinesSlope, set_SlopeAngle) or a flat Floor.
3. doc.Regenerate(), then openings hosted in the walls: symbol.Activate(), doc.Create.NewFamilyInstance(point, symbol, wall, level,
StructuralType.NonStructural); sill height by INSTANCE_SILL_HEIGHT_PARAM. Rooms, stairs (StairsEditScope, transaction false), furniture.
4. Materials: Material.Create, set Color or AppearanceAssetId, put it on the type (CompoundStructure.SetMaterialId) or doc.Paint.
5. Show3D(DisplayStyle.Realistic) shows it realistic at once, no menus. View3D.CreatePerspective and SetOrientation for a camera view;
doc.ExportImage for a picture. Print counts and read warnings back; look once with window_picture at the end.
By hand, two-letter shortcuts typed in sequence: WA wall, DR door, WN window, CM component, RP reference plane, GR grid,
LL level, DI aligned dimension, TL thin lines, MV move, CO copy, RO rotate, MM mirror, AR array, AL align, TR trim/extend, SL split,
OF offset, PN pin, VG visibility/graphics, VV same, ZA zoom all, ZF zoom fit, WT tile windows, RC repeat last command, Esc Esc
cancels; RL realistic, HL hidden line, SD shaded. Type exact lengths while drawing (the number and Enter). Ctrl+S save, F8 orbit. Use
the Properties palette (set_control by field name) for types and parameters rather than the mouse.
"""),
    "tinkercad": (("tinkercad", "تينكركاد"), """
Tinkercad (browser, needs an account): drag a shape from the right panel onto the work plane, then type sizes in the shape's
size boxes. Keys: Ctrl+D duplicate, Ctrl+G group, Ctrl+Shift+G ungroup, L align, M mirror, H hole, S solid, D drop to plane,
Ctrl+Z undo, F fit view, arrow keys nudge (Shift for bigger steps, Ctrl+Up/Down to raise or lower). If the person has no account
or doesn't want one, offer https://threejs.org/editor or Blender instead and go ahead.
"""),
    "whatsapp": (("whatsapp", "واتساب", "الواتساب", "واتس"), """
WhatsApp Desktop shows few controls to UI Automation, so work by keyboard: Ctrl+N new chat (type a name, wait a moment, Enter opens
the first match), Ctrl+F (or Ctrl+Alt+/) search chats, Ctrl+Shift+] / [ next / previous chat, Esc closes a panel; the message box
has the keyboard when a chat opens, so type_text writes the message. Prefer whatsapp_draft for a saved contact. Never press Enter
to send: the person confirms every message. Read a chat with read_screen_text (and screen_state when it reads little). In WhatsApp
Web (browser) the same keys work.
"""),
    "notepad": (("notepad", "نوت باد", "النوت باد", "المفكرة"), """
Notepad: Ctrl+N new tab, Ctrl+S save, Ctrl+Shift+S save as, Ctrl+F find, Ctrl+H replace, Ctrl+G go to line, F5 date and time,
Ctrl+Plus/Minus zoom, Ctrl+A select all. Text goes in with type_text.
"""),
    "vscode": (("code", "vs code", "visual studio code", "فيجوال ستوديو كود"), """
VS Code / Cursor: Ctrl+Shift+P command palette (fastest way to any command), Ctrl+P open file by name, Ctrl+` terminal, Ctrl+B side
bar, Ctrl+Shift+E explorer, Ctrl+Shift+F search all files, Ctrl+/ toggle comment, Alt+Up/Down move line, Shift+Alt+F format, F2
rename symbol, F12 go to definition, Ctrl+S save. Long coding jobs go to T-Rex with trex_handoff.
"""),
    "video": (("clipchamp", "capcut", "shotcut", "davinci", "resolve", "premiere", "kdenlive", "openshot", "video editor",
               "كليب شامب", "كاب كت", "مونتاج", "محرر الفيديو"), """
Video editing. To cut a part out of a video file, video_trim does it exactly in seconds (no editor needed); then open the new file
to show it. In an editor: drag the file onto the timeline (or the editor's Import / Add media), put the playhead at a time by
clicking the time box and typing it, then split there and delete the unwanted piece. Shortcuts: Space play/pause, Left/Right one
frame, Home/End start/end. Clipchamp (comes with Windows): S splits at the playhead, Delete removes the chosen clip, Ctrl+Z undo,
Export at the top right. CapCut: Ctrl+B split, Q / W delete left / right of the playhead. Shotcut: S split, X ripple-delete, I/O in
and out points. DaVinci Resolve (Edit page): Ctrl+B blade at the playhead, Shift+Delete ripple delete, Ctrl+Shift+, and . to
nudge. Premiere: C razor, Ctrl+K cut at playhead, Q/W ripple trim. Export: Ctrl+E in CapCut and Premiere,
else the Export button.
"""),
    "threejs": (("three.js editor", "threejs", "threejs editor", "3d editor", "ثري دي"), """
3D in the browser: open_url https://threejs.org/editor (no sign-in). Add > a shape (Box, Sphere, Cylinder, Torus...) puts it in
the scene; the Object panel on the right sets position, rotation, scale and name exactly (set_control or click and type), and
Material sets its color. W move, E rotate, R scale with the gizmo; Delete removes the chosen object; Ctrl+Z undo. Build a model
from several shapes with exact numbers rather than dragging. File > Export (GLB/OBJ/STL) saves it. https://3dviewer.net opens a
3D file to look at.
"""),
    "canva": (("canva",), """
Canva: when it is connected in T-Rex (connected_tools shows it), make, change and export designs through it: no page, no mouse. Else in
the browser: https://www.canva.com/search/templates?q=<what it is> finds a template and Customize opens it. Double-click a text to
change it (Ctrl+A, then type). T text, R rectangle, C circle, L line, Ctrl+D duplicate, Ctrl+G group, Ctrl+Z undo, / searches every
action by name. Share > Download exports. It saves by itself. An offer to upgrade: close it and pick something free.
"""),
    "higgsfield": (("higgsfield", "higgs field"), """
Higgsfield (pictures and videos from words): when it is connected in T-Rex (connected_tools shows it), use that: no page, no mouse. Else
in the browser at https://higgsfield.ai: choose image or video and the model first, write the whole prompt in one go (subject, action,
place, light, camera, style), set shape and length, then Generate, once: each press costs credits, so say the cost and ask before a
second one. A video takes minutes: do something else, then look again; don't press twice.
"""),
    "design": (("logo", "inkscape", "figma", "illustrator", "لوجو", "شعار", "تصميم"), """
Logos and designs. Without an account: Photopea (https://www.photopea.com) for a picture or a logo with text and shapes, Inkscape
when installed (vector, Ctrl+Shift+A align, Ctrl+G group, Ctrl+Shift+C object to path, F8 text, F4 rectangle, F5 circle), or
draw_picture in Paint for a simple mark. A good logo: one simple shape or monogram, one or two colors, a clean bold font, lots of
space, readable small; center it on a square canvas (1000x1000). Figma needs a sign-in. Save as PNG (and SVG when the app
can); picture_edit resizes or changes the format of the result.
"""),
}

_PER_APP_SECONDS = 300.0
_given: dict[str, float] = {}


def _folder() -> Path:
    return store.data_dir() / "skills"


def _user_guides() -> dict[str, tuple[tuple[str, ...], str]]:
    found: dict[str, tuple[tuple[str, ...], str]] = {}
    try:
        files = sorted(_folder().glob("*.md"))
    except OSError:
        return found
    for path in files:
        try:
            text = path.read_text(encoding="utf-8").strip()
        except (OSError, UnicodeDecodeError):
            continue
        names: tuple[str, ...] = (path.stem,)
        first, _, rest = text.partition("\n")
        match = re.match(r"(?i)\s*apps\s*:\s*(.+)", first)
        if match:
            names = tuple(name.strip() for name in match.group(1).split(",") if name.strip()) or names
            text = rest.strip()
        if text:
            found[path.stem.lower()] = (names, text[:4000])
    return found


_GENERAL = ("browser", "windows")


def all_guides() -> dict[str, tuple[tuple[str, ...], str]]:
    """The person's guides first, then the built-in ones for single apps, then the general browser and Windows ones, so a page
    in the browser (WhatsApp Web) or an app's window finds its own guide before the general one."""
    user = _user_guides()
    guides = dict(user)
    for key, (names, text) in BUILT_IN.items():
        if key not in user and key not in _GENERAL:
            guides[key] = (names, text.strip())
    for key in _GENERAL:
        if key not in user:
            names, text = BUILT_IN[key]
            guides[key] = (names, text.strip())
    return guides


def _matches(names: tuple[str, ...], words: str) -> bool:
    words = normalize(words)
    for name in names:
        key = normalize(name)
        if key and re.search(r"(?<![\w])" + re.escape(key) + r"(?![\w])", words):
            return True
    return False


def find(app: str) -> tuple[str, str] | None:
    """The guide for an app (by its name, process or window title): (key, text), or None."""
    if not (app or "").strip():
        return None
    guides = all_guides()
    for key, (names, text) in guides.items():
        if _matches(names + (key,), app):
            return key, text
    return None


def for_front(title: str, app: str = "", now: float | None = None) -> dict | None:
    """The guide for the window in front, when it wasn't given in the last few minutes: {"app": key, "guide": text}."""
    found = (find(app) if app else None) or find(title)
    if found is None:
        return None
    key, text = found
    now = time.monotonic() if now is None else now
    if now - _given.get(key, -1e9) < _PER_APP_SECONDS:
        return None
    _given[key] = now
    return {"app": key, "guide": text}


def save(name: str, apps: list[str], text: str) -> dict:
    """Writes the person's own guide (or replaces a built-in one of the same name)."""
    name = re.sub(r"[^\w\- ]", "", (name or "").strip(), flags=re.UNICODE).strip()
    if not name or len(name) > 60:
        raise ValueError("Give the guide a name of 1 to 60 letters.")
    if not (text or "").strip():
        raise ValueError("The guide is empty.")
    folder = _folder()
    folder.mkdir(parents=True, exist_ok=True)
    header = "apps: " + ", ".join(a.strip() for a in (apps or [name]) if a.strip()) + "\n"
    (folder / f"{name}.md").write_text(header + text.strip()[:4000] + "\n", encoding="utf-8")
    _given.pop(name.lower(), None)
    return {"name": name, "apps": apps or [name]}


def reset() -> None:
    """For tests: forget which guides were given."""
    _given.clear()
