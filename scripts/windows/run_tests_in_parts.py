# Copyright (C) 2026 Cory Joseph
# SPDX-License-Identifier: AGPL-3.0-or-later

"""Runs one `dotnet test` command as several test processes, from one build,
and proves that together they ran every test it would have run.

  python -I run_tests_in_parts.py PARTS FILTER RESULTS dotnet test PROJECT [OPTION...]

PARTS (unit-test-parts.json) says which class runs in which part, one process
for each. The part without names runs every class the others don't name. A part
whose "desktop" is "job" runs on this script's desktop, the only one that can
have the foreground; one whose desktop is "own" runs through on_own_desktop.py.

As many parts run at once as the machine has "processors" for, one at least.
They start in the file's order, each when there is room for it.

Each part writes its log, its results and its dumps into RESULTS/<part>, and
its log is printed when it ends. The exit code is 1 when a part's command
failed, when a listed test has no result or has one from two parts, or when a
test on a desktop of its own skipped or was refused a menu: its class belongs
in the part on the job's desktop.
"""

from __future__ import annotations

import collections
import ctypes
import json
import os
import re
import subprocess
import sys
import time
from pathlib import Path
from xml.etree import ElementTree


def set_kill_on_close(job: ctypes.c_void_p, on: bool) -> None:
    limits = (ctypes.c_uint32 * 36)()  # a JOBOBJECT_EXTENDED_LIMIT_INFORMATION, whose LimitFlags are the fifth
    limits[4] = 0x2000 if on else 0  # JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
    if not ctypes.windll.kernel32.SetInformationJobObject(job, 9, limits, ctypes.sizeof(limits)):
        raise ctypes.WinError()


def method(test: str) -> str:
    """A test's name without a theory row's arguments."""
    return re.split(r"[(<]", test, maxsplit=1)[0].strip()


def as_listed(result: str) -> str:
    """A result's name as the list writes it: a character past U+FFFF is itself there, and its two halves (\\ud83d\\uddc2) here."""
    return re.sub(r"\\u(d[89ab]..)\\u(d[c-f]..)", lambda halves: bytes.fromhex(halves[1] + halves[2]).decode("utf-16-be"), result)


def main(argv: list[str]) -> int:
    if len(argv) < 5:
        print(__doc__, file=sys.stderr)
        return 2
    sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    plan, wanted, results, command = json.loads(Path(argv[1]).read_text(encoding="utf-8")), argv[2], Path(argv[3]).resolve(), argv[4:]

    # Everything this script starts is in one job object with it, which ends them all if it ends early, however it ends.
    kernel32 = ctypes.windll.kernel32
    kernel32.CreateJobObjectW.restype = kernel32.GetCurrentProcess.restype = ctypes.c_void_p
    job = ctypes.c_void_p(kernel32.CreateJobObjectW(None, None))
    set_kill_on_close(job, True)
    if not kernel32.AssignProcessToJobObject(job, ctypes.c_void_p(kernel32.GetCurrentProcess())):
        raise ctypes.WinError()

    listing = subprocess.run([*command, "--filter", wanted, "--list-tests"], stdout=subprocess.PIPE, encoding="utf-8", errors="replace")
    lines = listing.stdout.partition("The following Tests are available:")[2].split("\n")
    listed = collections.Counter(line.strip() for line in lines if line.startswith("    "))
    if listing.returncode or not listed:
        print(listing.stdout)
        print(f"::error::no test was listed for {wanted} (exit {listing.returncode}), so none ran")
        return 1

    def terms(operator: str, names: list[str], joint: str) -> str:
        return joint.join(f"FullyQualifiedName{operator}{plan['namespace']}.{name}." for name in names)

    named = [name for part in plan["parts"] for name in part.get("names", [])]

    def start(part: dict) -> tuple:
        folder = results / part["name"]
        folder.mkdir(parents=True, exist_ok=True)
        trx = folder / f"slate-windows-app-{part['name']}.trx"
        trx.unlink(missing_ok=True)
        mine = terms("~", part["names"], "|") if part.get("names") else terms("!~", named, "&")
        own = part["desktop"] == "own"
        host = [sys.executable, "-I", str(Path(__file__).with_name("on_own_desktop.py")), f"slate-tests-{os.getpid()}-{part['name']}"]
        environment = dict(os.environ)
        if "SLATE_STA_DUMP_DIR" in environment:  # exit-watch.log has one name for every process
            environment["SLATE_STA_DUMP_DIR"] = str(folder)
        with open(folder / "test.log", "wb") as log:
            process = subprocess.Popen(
                [*(host if own else []), *command, "--filter", f"({wanted})&({mine})", "--logger", f"trx;LogFileName={trx.name}",
                 "--results-directory", str(folder)],
                stdin=subprocess.DEVNULL, stdout=log, stderr=subprocess.STDOUT, env=environment, creationflags=subprocess.CREATE_NO_WINDOW)
        return part["name"], own, process, trx, time.monotonic()

    waiting, running = list(plan["parts"]), []
    at_once = min(len(waiting), max(1, os.cpu_count() // plan["processors"]))
    print(f"{at_once} of {len(waiting)} parts at once, on {os.cpu_count()} processors", flush=True)
    ran, results_of, problems = collections.Counter(), collections.Counter(), []

    def problem(what: str, tests: list[str]) -> None:
        if tests:
            problems.append(f"{what}: {', '.join(sorted(tests)[:20])}{f' and {len(tests) - 20} more' if len(tests) > 20 else ''}")

    while waiting or running:
        while waiting and len(running) < at_once:
            running.append(start(waiting.pop(0)))
        time.sleep(0.5)
        for entry in [entry for entry in running if entry[2].poll() is not None]:
            running.remove(entry)
            name, own, process, trx, began = entry
            print(trx.with_name("test.log").read_text(encoding="utf-8", errors="replace"))
            try:
                rows = list(ElementTree.parse(trx).iterfind(".//{*}UnitTestResult")) if trx.exists() else []
            except (ElementTree.ParseError, OSError) as failure:  # the other parts still run to their end
                rows = []
                problems.append(f"part {name} left results that cannot be read: {failure}")
            skipped = [row.get("testName") for row in rows if row.get("outcome") == "NotExecuted"]
            print(f"part {name}: exit {process.returncode}, {len(rows)} results, {len(skipped)} skipped, "
                  f"{(time.monotonic() - began) / 60:.1f} min", flush=True)
            if process.returncode:
                problems.append(f"part {name} exited {process.returncode}; its log is above")
            if own:
                problem(f"part {name} has a desktop of its own, and these tests need the job's",
                        skipped + [row.get("testName") for row in rows if "DESKTOP REFUSED" in "".join(row.itertext())])
            # By its id each test counts once: one that ran twice can't stand in for one that did not run.
            tests = list({row.get("testId"): row.get("testName") for row in rows}.values())
            counts = collections.Counter(map(method, tests))
            problem(f"part {name} ran tests another part ran too", [test for test in counts if test in ran])
            ran.update(counts)
            results_of.update(map(as_listed, tests))
    # Every part has ended by itself. What a test left behind stays, for guard-device-state.ps1 to find.
    set_kill_on_close(job, False)

    def count(test: str) -> int:
        if test.endswith("\u00b7\u00b7\u00b7"):  # the list cuts a long name short
            return sum(results_of[result] for result in results_of if result.startswith(test[:-3]))
        if test == method(test):  # a theory can be one line of the list and a result for each row
            return ran[test]
        return results_of[test]

    problem("these listed tests have fewer results than the list has lines", [test for test in listed if count(test) < listed[test]])
    for what in problems:
        print(f"::error::{what}")
    if not problems:
        print(f"each of the {listed.total()} listed tests ran, in one part only")
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
