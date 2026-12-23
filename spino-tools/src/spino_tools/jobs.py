"""The commands of Spino's terminal while they run: each in a Windows job of its own, so stopping one stops everything it started,
with its output passed on line by line."""

from __future__ import annotations

import codecs
import itertools
import os
import subprocess
import sys
import threading
import time

from . import live

_numbers = itertools.count(1)
_all: dict[int, "Command"] = {}
KEEP = 200_000  # characters of output kept per command


class _Tree:
    """Every process a command starts, held together by a Windows job object."""

    def __init__(self, process: subprocess.Popen) -> None:
        self.process, self.handle = process, None
        if sys.platform != "win32":
            return
        import ctypes
        from ctypes import wintypes

        class Basic(ctypes.Structure):
            _fields_ = [("a", ctypes.c_int64), ("b", ctypes.c_int64), ("LimitFlags", wintypes.DWORD), ("c", ctypes.c_size_t),
                        ("d", ctypes.c_size_t), ("e", wintypes.DWORD), ("f", ctypes.c_size_t), ("g", wintypes.DWORD), ("h", wintypes.DWORD)]

        class Extended(ctypes.Structure):
            _fields_ = [("Basic", Basic), ("io", ctypes.c_uint64 * 6), ("m", ctypes.c_size_t * 4)]

        self.kernel = kernel = ctypes.WinDLL("kernel32", use_last_error=True)
        kernel.CreateJobObjectW.restype = wintypes.HANDLE
        kernel.OpenProcess.restype = ctypes.c_void_p
        for name in ("SetInformationJobObject", "AssignProcessToJobObject", "TerminateJobObject", "QueryInformationJobObject", "CloseHandle"):
            getattr(kernel, name).argtypes = None
        handle = kernel.CreateJobObjectW(None, None)
        if not handle:
            return
        self.handle = wintypes.HANDLE(handle)
        self._limits = Extended()
        self._set_limit(0x2000)  # the tree ends with Spino's tools, however those end
        if not kernel.AssignProcessToJobObject(self.handle, wintypes.HANDLE(int(process._handle))):  # type: ignore[attr-defined]
            kernel.CloseHandle(self.handle)
            self.handle = None

    def _set_limit(self, flags: int) -> None:
        import ctypes

        self._limits.Basic.LimitFlags = flags
        self.kernel.SetInformationJobObject(self.handle, 9, ctypes.byref(self._limits), ctypes.sizeof(self._limits))

    def members(self) -> list[int]:
        if self.handle is None:
            return []
        import ctypes
        from ctypes import wintypes

        class Ids(ctypes.Structure):
            _fields_ = [("n", wintypes.DWORD), ("listed", wintypes.DWORD), ("ids", ctypes.c_size_t * 512)]

        ids = Ids()
        self.kernel.QueryInformationJobObject(self.handle, 3, ctypes.byref(ids), ctypes.sizeof(ids), None)
        return [int(ids.ids[i]) for i in range(min(512, ids.listed))]

    def kill(self) -> None:
        """Ends the command and all it started, but for a program it opened a window of: that one may hold the person's work."""
        if self.handle is not None:
            if not self.kill_hidden(self.process.pid):
                self.kernel.TerminateJobObject(self.handle, 1)
        else:
            try:
                self.process.kill()
            except OSError:
                pass

    def let_go(self) -> None:
        """The command itself is done: a program it opened is the person's now and stays open whatever happens to Spino."""
        if self.handle is not None:
            self._set_limit(0)

    def kill_hidden(self, command: int = 0) -> bool:
        """Ends what runs out of sight, and the command's own process; a program with a window stays, with everything it started (a
        browser's pages are processes of their own). Whether there was one."""
        import ctypes

        members, shown = set(self.members()), _with_windows()
        kept = (members & shown) - {command}
        if kept:
            parents = _parents()
            while more := {pid for pid in members - kept - {command} if parents.get(pid) in kept}:
                kept |= more
            self._set_limit(0)  # and stays when Spino's tools end
        for pid in members - kept:
            if handle := self.kernel.OpenProcess(1, False, pid):
                self.kernel.TerminateProcess(ctypes.c_void_p(handle), 1)
                self.kernel.CloseHandle(ctypes.c_void_p(handle))
        return bool(kept)

    def close(self) -> None:
        if self.handle is not None:
            self.kernel.CloseHandle(self.handle)
            self.handle = None


def _parents() -> dict[int, int]:
    """Which process started each one."""
    import ctypes
    from ctypes import wintypes

    class Entry(ctypes.Structure):
        _fields_ = [("size", wintypes.DWORD), ("a", wintypes.DWORD), ("pid", wintypes.DWORD), ("b", ctypes.c_size_t), ("c", wintypes.DWORD),
                    ("d", wintypes.DWORD), ("parent", wintypes.DWORD), ("e", wintypes.LONG), ("f", wintypes.DWORD), ("name", wintypes.WCHAR * 260)]

    kernel, entry, found = ctypes.WinDLL("kernel32"), Entry(), {}
    kernel.CreateToolhelp32Snapshot.restype = ctypes.c_void_p
    every = ctypes.c_void_p(kernel.CreateToolhelp32Snapshot(2, 0))
    entry.size = ctypes.sizeof(Entry)
    more = kernel.Process32FirstW(every, ctypes.byref(entry))
    while more:
        found[entry.pid] = entry.parent
        more = kernel.Process32NextW(every, ctypes.byref(entry))
    kernel.CloseHandle(every)
    return found


def _with_windows() -> set[int]:
    import ctypes
    from ctypes import wintypes

    user, found = ctypes.WinDLL("user32"), set()

    @ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HWND, wintypes.LPARAM)
    def each(hwnd: int, _: int) -> bool:
        if user.IsWindowVisible(wintypes.HWND(hwnd)):
            pid = wintypes.DWORD()
            user.GetWindowThreadProcessId(wintypes.HWND(hwnd), ctypes.byref(pid))
            found.add(pid.value)
        return True

    user.EnumWindows(each, 0)
    return found


class Command:
    def __init__(self, arguments: list[str], text: str, folder: str) -> None:
        self.id, self.text, self.started, self.ended = next(_numbers), text, time.monotonic(), 0.0
        self.out, self.err, self.stopped, self._told = "", "", False, False
        self.read = 0  # how much of the output the model has been given
        # What a command prints is read as it comes; nothing waits for a program that keeps the pipe (an app the command opened).
        self.process = subprocess.Popen(arguments, cwd=folder, stdin=subprocess.DEVNULL, stdout=subprocess.PIPE, stderr=subprocess.PIPE,
                                        bufsize=0, creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))
        self.tree = _Tree(self.process)
        _all[self.id] = self
        live.tell("command", id=self.id, text=text, folder=folder)
        self._readers = [threading.Thread(target=self._read, args=(stream, name), daemon=True)
                         for stream, name in ((self.process.stdout, "out"), (self.process.stderr, "err"))]
        for reader in self._readers:
            reader.start()
        threading.Thread(target=self._finish, daemon=True).start()

    def _read(self, stream, name: str) -> None:
        decoder = codecs.getincrementaldecoder("utf-8")("replace")
        while True:
            try:
                data = os.read(stream.fileno(), 65536)
            except (OSError, ValueError):
                return
            text = decoder.decode(data, final=not data)
            if text:
                setattr(self, name, (getattr(self, name) + text)[-KEEP:])
                if not self._told:
                    live.tell("output", id=self.id, text=text[-20000:])
            if not data:
                return

    def _finish(self) -> None:
        self.process.wait()
        for reader in self._readers:
            reader.join(0.25)
        self._told = True
        self.ended = time.monotonic()
        self.tree.let_go()
        live.tell("ended", id=self.id, code=self.process.returncode, stopped=self.stopped)
        if not self.tree.members():
            self.tree.close()

    @property
    def running(self) -> bool:
        return self.ended == 0.0

    def kill(self) -> None:
        if self.running:
            self.stopped = True
            self.tree.kill()
        else:
            self.tree.kill_hidden()

    def wait(self, seconds: float) -> None:
        """Until it ends, the time is up, or the person says something."""
        until = time.monotonic() + seconds
        while self.running and time.monotonic() < until and not live.spoke():
            live.check()
            time.sleep(0.02)
        live.check()


def get(number: int) -> Command | None:
    return _all.get(number)


def running() -> list[Command]:
    return [c for c in _all.values() if c.running]


def stop_all() -> None:
    for command in list(_all.values()):
        command.kill()


live.on_stop.append(stop_all)
