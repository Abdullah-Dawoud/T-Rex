"""A window's controls through UI Automation, read in one call.

Asking an app for each control's name, type and place one by one crosses into that app's process thousands of times (seconds for an
ordinary window). Here the whole window comes over at once with everything Spino needs already in it (a cache request), so a look
takes some tens of milliseconds, and each control keeps the reference it is pressed or set through.

Windows only; comtypes comes with the uiautomation package.
"""

from __future__ import annotations

import time
from typing import Any, Iterator

from . import com

# Property ids.
_KIND, _NAME, _BOX, _OFFSCREEN = 30003, 30005, 30001, 30022
_AUTOMATION_ID, _HELP, _PASSWORD, _REQUIRED = 30011, 30013, 30019, 30025
_VALUE, _READ_ONLY, _TOGGLE, _SELECTED, _STATE = 30045, 30046, 30086, 30079, 30096
_RUNTIME = 30000  # the number the system itself knows a control by, its own for as long as it is there
_LOOK = (_KIND, _NAME, _BOX, _OFFSCREEN, _TOGGLE, _SELECTED, _STATE, _RUNTIME)
_FULL = _LOOK + (_AUTOMATION_ID, _HELP, _PASSWORD, _REQUIRED, _VALUE, _READ_ONLY)

# Pattern ids.
_INVOKE, _SELECTION_ITEM, _TOGGLES, _EXPAND, _RANGE, _VALUES, _LEGACY, _TEXT = 10000, 10010, 10015, 10005, 10003, 10002, 10018, 10014
_TIMED_OUT = -2146233083 & 0xFFFFFFFF  # UIA_E_TIMEOUT: a button that opened a dialog and hasn't come back

KINDS = {50000: "Button", 50001: "Calendar", 50002: "CheckBox", 50003: "ComboBox", 50004: "Edit", 50005: "Hyperlink", 50006: "Image",
         50007: "ListItem", 50008: "List", 50009: "Menu", 50010: "MenuBar", 50011: "MenuItem", 50012: "ProgressBar",
         50013: "RadioButton", 50014: "ScrollBar", 50015: "Slider", 50016: "Spinner", 50017: "StatusBar", 50018: "Tab",
         50019: "TabItem", 50020: "Text", 50021: "ToolBar", 50022: "ToolTip", 50023: "Tree", 50024: "TreeItem", 50025: "Custom",
         50026: "Group", 50027: "Thumb", 50028: "DataGrid", 50029: "DataItem", 50030: "Document", 50031: "SplitButton", 50032: "Window",
         50033: "Pane", 50034: "Header", 50035: "HeaderItem", 50036: "Table", 50037: "TitleBar", 50038: "Separator"}

_client: Any = None
_api: Any = None


def _start() -> tuple[Any, Any]:
    """The system's UI Automation client and its interface module (made once)."""
    global _client, _api
    com.ready()
    if _client is None:
        import comtypes.client

        try:
            from comtypes.gen import UIAutomationClient as api
        except ImportError:
            comtypes.client.GetModule("UIAutomationCore.dll")
            from comtypes.gen import UIAutomationClient as api
        try:
            client = comtypes.client.CreateObject(api.CUIAutomation8, interface=api.IUIAutomation2)
            client.AutoSetFocus = 0  # pressing or setting a control never takes the keyboard from the person
            client.ConnectionTimeout = 1500
            client.TransactionTimeout = 2000
        except (AttributeError, OSError):
            client = comtypes.client.CreateObject(api.CUIAutomation, interface=api.IUIAutomation)
        _client, _api = client, api
    return _client, _api


class Node:
    """One control, as it was when the window was read."""

    __slots__ = ("element", "kind", "name", "box", "offscreen", "depth", "in_page", "parent", "children", "_full", "_called")

    def __init__(self, element: Any, depth: int, parent: "Node | None", full: bool) -> None:
        self.element, self.depth, self.parent, self._full = element, depth, parent, full
        self.kind = KINDS.get(element.CachedControlType, "Custom")
        self.name = self._called = (element.CachedName or "").strip()
        rect = element.CachedBoundingRectangle
        self.box = (rect.left, rect.top, rect.right, rect.bottom)
        self.offscreen = bool(element.CachedIsOffscreen)
        self.in_page = parent is not None and (parent.in_page or parent.kind == "Document")
        self.children = 0

    @property
    def center(self) -> tuple[int, int]:
        return (self.box[0] + self.box[2]) // 2, (self.box[1] + self.box[3]) // 2

    def _cached(self, property_id: int) -> Any:
        try:
            return self.element.GetCachedPropertyValue(property_id)
        except (OSError, ValueError):  # comtypes.COMError is an OSError here
            return None
        except Exception:  # noqa: BLE001
            return None

    @property
    def key(self) -> tuple[int, ...] | None:
        """What tells it from every other control, also from one of the same name. None when the system doesn't say."""
        number = self._cached(_RUNTIME)
        return tuple(number) if number else None

    @property
    def chosen(self) -> bool:
        """The selected tool, tab or item, or a pressed toggle."""
        if self._cached(_TOGGLE) == 1 or self._cached(_SELECTED) is True:
            return True
        # Older apps (Paint's tools) say it only through the earlier accessibility interface: pressed or checked.
        return self.kind in ("Button", "SplitButton", "MenuItem", "ListItem") and bool((self._cached(_STATE) or 0) & 0x18)

    @property
    def value(self) -> str:
        return str(self._cached(_VALUE) or "") if self._full else ""

    @property
    def password(self) -> bool:
        return self._cached(_PASSWORD) is True

    @property
    def required(self) -> bool:
        return self._cached(_REQUIRED) is True

    @property
    def label(self) -> str:
        """What the control is called: its name, else its help text, else the app's own id for it."""
        if self.name:
            return self.name
        for property_id in (_HELP, _AUTOMATION_ID):
            text = str(self._cached(property_id) or "").strip()
            if text:
                return text
        return ""

    # ── acting on it ──

    def _pattern(self, pattern_id: int, interface: str) -> Any:
        try:
            found = self.element.GetCurrentPattern(pattern_id)
            return found.QueryInterface(getattr(_api, interface)) if found else None
        except Exception:  # noqa: BLE001 - an app without the pattern, or one that closed
            return None

    def press(self) -> bool:
        """Presses, selects, ticks or opens it through the app itself, without any pointer. False when the app offers no way."""
        for pattern_id, interface, act in (
                (_INVOKE, "IUIAutomationInvokePattern", lambda p: p.Invoke()),
                (_SELECTION_ITEM, "IUIAutomationSelectionItemPattern", lambda p: p.Select()),
                (_TOGGLES, "IUIAutomationTogglePattern", lambda p: p.Toggle()),
                (_EXPAND, "IUIAutomationExpandCollapsePattern", lambda p: p.Expand())):
            pattern = self._pattern(pattern_id, interface)
            if pattern is None:
                continue
            try:
                act(pattern)
                return True
            except Exception as exc:  # noqa: BLE001
                if (getattr(exc, "hresult", 0) or 0) & 0xFFFFFFFF == _TIMED_OUT:
                    return True  # pressed: the app is busy with what it opened
        if self.kind in ("Edit", "Document"):
            return False  # its default action does nothing; it needs a click to take the keyboard
        legacy = self._pattern(_LEGACY, "IUIAutomationLegacyIAccessiblePattern")
        try:
            if legacy is not None and legacy.CurrentDefaultAction:
                legacy.DoDefaultAction()
                return True
        except Exception:  # noqa: BLE001
            pass
        return False

    def presses(self) -> bool:
        """Whether the app itself offers to press it, as a button."""
        return self._pattern(_INVOKE, "IUIAutomationInvokePattern") is not None

    def focus(self) -> bool:
        """Gives it the keyboard within its window, without a click."""
        try:
            self.element.SetFocus()
            return True
        except Exception:  # noqa: BLE001
            return False

    def ticked(self) -> bool | None:
        toggle = self._pattern(_TOGGLES, "IUIAutomationTogglePattern")
        try:
            return None if toggle is None else toggle.CurrentToggleState == 1
        except Exception:  # noqa: BLE001
            return None

    def tick(self, on: bool) -> bool:
        toggle = self._pattern(_TOGGLES, "IUIAutomationTogglePattern")
        if toggle is None:
            return False
        try:
            for _ in range(2):  # a three-state box may need two
                before = toggle.CurrentToggleState
                if (before == 1) == on:
                    return True
                toggle.Toggle()
                # A web page answers a moment later: toggling again before it did would undo the tick.
                deadline = time.monotonic() + 0.6
                while toggle.CurrentToggleState == before and time.monotonic() < deadline:
                    time.sleep(0.02)
            return (toggle.CurrentToggleState == 1) == on
        except Exception:  # noqa: BLE001
            return False

    def select(self) -> bool:
        pattern = self._pattern(_SELECTION_ITEM, "IUIAutomationSelectionItemPattern")
        if pattern is None:
            return False
        try:
            pattern.Select()
            return True
        except Exception:  # noqa: BLE001
            return False

    def open(self, on: bool = True) -> bool:
        pattern = self._pattern(_EXPAND, "IUIAutomationExpandCollapsePattern")
        try:
            if pattern is None:
                return False
            pattern.Expand() if on else pattern.Collapse()
            return True
        except Exception:  # noqa: BLE001
            return False

    def set_number(self, number: float) -> bool:
        pattern = self._pattern(_RANGE, "IUIAutomationRangeValuePattern")
        try:
            if pattern is None or pattern.CurrentIsReadOnly:
                return False
            pattern.SetValue(max(pattern.CurrentMinimum, min(pattern.CurrentMaximum, number)))
            return True
        except Exception:  # noqa: BLE001
            return False

    def set_text(self, text: str) -> bool:
        pattern = self._pattern(_VALUES, "IUIAutomationValuePattern")
        try:
            if pattern is None or pattern.CurrentIsReadOnly:
                return False
            pattern.SetValue(text)
            return True
        except Exception:  # noqa: BLE001
            return False

    def value_now(self) -> str:
        """What it holds at this moment ("" when it doesn't say)."""
        pattern = self._pattern(_VALUES, "IUIAutomationValuePattern")
        try:
            return str(pattern.CurrentValue or "") if pattern is not None else ""
        except Exception:  # noqa: BLE001
            return ""

    def text(self, limit: int) -> str:
        """The text it holds (a page, a document, an editor), in one read."""
        pattern = self._pattern(_TEXT, "IUIAutomationTextPattern")
        try:
            return (pattern.DocumentRange.GetText(limit) or "") if pattern is not None else ""
        except Exception:  # noqa: BLE001
            return ""

    def same(self) -> bool:
        """Whether it is still there under the same name."""
        try:
            return (self.element.CurrentName or "").strip() == self._called
        except Exception:  # noqa: BLE001
            return False


def _request(full: bool, scope: int, visible_only: bool) -> Any:
    client, _ = _start()
    request = client.CreateCacheRequest()
    for property_id in (_FULL if full else _LOOK):
        request.AddProperty(property_id)
    request.TreeScope = scope
    if visible_only:
        request.TreeFilter = client.CreateAndCondition(client.ControlViewCondition, client.CreatePropertyCondition(_OFFSCREEN, False))
    else:
        request.TreeFilter = client.ControlViewCondition
    return request


def _children(element: Any) -> list[Any]:
    found = element.GetCachedChildren()
    return [found.GetElement(i) for i in range(found.Length)] if found else []


class Silent(OSError):
    """The window's program is busy and answers nothing now."""


def answers(hwnd: int, milliseconds: int = 300) -> bool:
    """Whether a window's program is taking messages now. One that is working (or stuck) would hold every question about its controls
    for seconds, and answer none."""
    import ctypes
    from ctypes import wintypes

    user32 = ctypes.windll.user32  # type: ignore[attr-defined]
    if user32.IsHungAppWindow(wintypes.HWND(hwnd)):
        return False
    answer = ctypes.c_size_t()
    return bool(user32.SendMessageTimeoutW(wintypes.HWND(hwnd), 0, 0, 0, 2, milliseconds, ctypes.byref(answer)))  # WM_NULL, SMTO_ABORTIFHUNG


def read(hwnd: int, full: bool = False, visible_only: bool = True, seconds: float = 2.5, most: int = 12000) -> Iterator[Node]:
    """Every control of a window, a parent before its children, in the order the app lists them. `full` also reads what fields hold,
    and visible_only leaves out what is scrolled away or hidden. Silent when the program is busy: asked once more later, it answers."""
    client, _ = _start()
    if not answers(hwnd):
        raise Silent("The app is busy and doesn't answer now.")
    begun = time.monotonic()
    deadline = begun + seconds
    for again in range(3):
        try:
            top = client.ElementFromHandle(hwnd)
            if not top:
                return
            try:
                root, whole = top.BuildUpdatedCache(_request(full, 7, visible_only)), True  # the element, its children and all below
            except Exception:  # noqa: BLE001 - a very large or half-frozen window: level by level, until the time is up
                root, whole = top.BuildUpdatedCache(_request(full, 3, visible_only)), False
            break
        except Exception as exc:  # noqa: BLE001 - a window that is just changing (a browser rebuilding its page) answers a moment later
            if again == 2 or time.monotonic() - begun > 1.0:  # it isn't changing, it doesn't answer: asking again only waits again
                raise OSError(f"The window doesn't show its controls now ({type(exc).__name__}).") from None
            time.sleep(0.04)
    step = None if whole else _request(full, 3, visible_only)
    first = Node(root, 0, None, full)
    stack = [(child, 1, first) for child in reversed(_children(root))]
    count = 0
    while stack and count < most:
        element, depth, parent = stack.pop()
        if not whole:
            if time.monotonic() > deadline:
                return
            try:
                element = element.BuildUpdatedCache(step)
            except Exception:  # noqa: BLE001
                continue
        node = Node(element, depth, parent, full)
        below = _children(element)
        node.children = len(below)
        parent.children = max(parent.children, 1)
        count += 1
        yield node
        stack += [(child, depth + 1, node) for child in reversed(below)]


def warm() -> None:
    """Loads the client ahead of the first look."""
    try:
        _start()
    except Exception:  # noqa: BLE001 - without it, the first look says what is missing
        pass
