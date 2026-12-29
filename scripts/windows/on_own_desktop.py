# Copyright (C) 2026 Cory Joseph
# SPDX-License-Identifier: AGPL-3.0-or-later

"""Runs a command on a Win32 desktop made for it, and exits with its exit code.

  python -I on_own_desktop.py DESKTOP COMMAND [ARGUMENT...]

run_tests_in_parts.py starts one of these for each part of the unit suite that
needs no foreground: windows on two desktops can't take it from each other.

In a signed-in user's session, the desktop gets text services before the
command starts. Without them, giving a window the keyboard focus waits there: 23
facts of GridLandingTests took 48 s on a made desktop, and 6 s with them
(2026-12-28). InitLocalMsCtfMonitor starts them on the calling thread's desktop,
and UninitLocalMsCtfMonitor has to come before that thread ends. COM and the
message loop are how it was measured; the function's documentation asks for
neither.

In session 0, where services run and no user signs in, it is the other way
round, and the desktop gets none. The Namespace runner is a service there: the
same 23 facts took 43 s with text services and 1 s without, as on the job's own
desktop, which has none either (Windows Server 2022, 2026-12-29).
"""

from __future__ import annotations

import ctypes
import msvcrt
import subprocess
import sys
from ctypes import wintypes


class StartupInfo(ctypes.Structure):
    _fields_ = [
        ("size", wintypes.DWORD), ("reserved", wintypes.LPWSTR), ("desktop", wintypes.LPWSTR), ("title", wintypes.LPWSTR),
        *((name, wintypes.DWORD) for name in ("x", "y", "width", "height", "columns", "rows", "fill", "flags")),
        ("show", wintypes.WORD), ("reserved_size", wintypes.WORD), ("reserved_bytes", ctypes.c_void_p),
        ("input", wintypes.HANDLE), ("output", wintypes.HANDLE), ("error", wintypes.HANDLE),
    ]


class ProcessInformation(ctypes.Structure):
    _fields_ = [("process", wintypes.HANDLE), ("thread", wintypes.HANDLE), ("pid", wintypes.DWORD), ("thread_id", wintypes.DWORD)]


def need(held: object, call: str, code: int | None = None) -> None:
    if not held:
        code = ctypes.get_last_error() if code is None else code
        sys.exit(f"::error::{call} gave 0x{code & 0xFFFFFFFF:08X}, so nothing ran on a desktop of its own")


def main(argv: list[str]) -> int:
    if len(argv) < 3:
        print(__doc__, file=sys.stderr)
        return 2
    user32 = ctypes.WinDLL("user32", use_last_error=True)
    kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)
    user32.CreateDesktopW.restype = user32.GetProcessWindowStation.restype = wintypes.HANDLE

    # By its window station's name: a runner that is a service has another one than WinSta0.
    station = ctypes.create_unicode_buffer(256)
    need(user32.GetUserObjectInformationW(wintypes.HANDLE(user32.GetProcessWindowStation()), 2, station, 512, None),
         "GetUserObjectInformationW")
    desktop = user32.CreateDesktopW(argv[1], None, None, 0, 0x10000000, None)  # GENERIC_ALL
    need(desktop, "CreateDesktopW")
    need(user32.SetThreadDesktop(wintypes.HANDLE(desktop)), "SetThreadDesktop")

    result = ctypes.WinDLL("ole32").CoInitialize(None)
    need(result >= 0, "CoInitialize", result)
    session = wintypes.DWORD()
    need(kernel32.ProcessIdToSessionId(kernel32.GetCurrentProcessId(), ctypes.byref(session)), "ProcessIdToSessionId")
    text_services = ctypes.WinDLL("msctfmonitor") if session.value else None
    if text_services:
        result = text_services.InitLocalMsCtfMonitor(2)  # ILMCM_LANGUAGEBAROFF
        need(result >= 0, "InitLocalMsCtfMonitor", result)
    print(f"text services {'started' if text_services else 'left out'} on the desktop {argv[1]}, in session {session.value}", flush=True)
    try:
        startup = StartupInfo(size=ctypes.sizeof(StartupInfo), desktop=f"{station.value}\\{argv[1]}", flags=0x100,  # STARTF_USESTDHANDLES
                              output=msvcrt.get_osfhandle(1), error=msvcrt.get_osfhandle(2))
        started = ProcessInformation()
        need(kernel32.CreateProcessW(None, ctypes.create_unicode_buffer(subprocess.list2cmdline(argv[2:])), None, None, True,
                                     0x08000000,  # CREATE_NO_WINDOW
                                     None, None, ctypes.byref(startup), ctypes.byref(started)), "CreateProcessW")
        process, message, code = wintypes.HANDLE(started.process), wintypes.MSG(), wintypes.LONG()
        # 1 means a message came: QS_ALLINPUT, with no time limit. The step has one.
        while user32.MsgWaitForMultipleObjects(1, ctypes.byref(process), False, 0xFFFFFFFF, 0x4FF) == 1:
            while user32.PeekMessageW(ctypes.byref(message), None, 0, 0, 1):
                user32.TranslateMessage(ctypes.byref(message))
                user32.DispatchMessageW(ctypes.byref(message))
        need(kernel32.GetExitCodeProcess(process, ctypes.byref(code)), "GetExitCodeProcess")
        return code.value
    finally:
        if text_services:
            text_services.UninitLocalMsCtfMonitor()


if __name__ == "__main__":
    sys.exit(main(sys.argv))
