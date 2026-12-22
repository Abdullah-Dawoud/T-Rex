"""Windows' component interfaces (UI Automation, sound, the Start menu), ready on the thread that uses them.

comtypes readies only the thread that first imports it. With part of Spino loading in the background that was at times the wrong one, and
every window then read as empty.
"""

import threading

_thread = threading.local()


def ready() -> None:
    if not getattr(_thread, "ready", False):
        import comtypes

        comtypes.CoInitialize()
        _thread.ready = True
