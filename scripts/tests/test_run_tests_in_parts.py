# Copyright (C) 2026 Cory Joseph
# SPDX-License-Identifier: AGPL-3.0-or-later

"""Facts for scripts/windows/run_tests_in_parts.py, on_own_desktop.py and
unit-test-parts.json.

The scripts are started as CI starts them, with a stand-in for `dotnet test`:
a Python program that evaluates the filter it is given over a small suite,
answers `--list-tests`, writes a results file and notes where it ran. Nothing
here builds or runs a Windows test project.
"""

import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile
import time
import unittest

REPO = Path(__file__).resolve().parent.parent.parent
SCRIPT = REPO / "scripts" / "windows" / "run_tests_in_parts.py"
HOST = SCRIPT.with_name("on_own_desktop.py")
PARTS = SCRIPT.with_name("unit-test-parts.json")
if sys.platform != "win32" and os.environ.get("SLATE_REQUIRE_DEVICE_STATE_SCRIPT_TESTS") == "1":
    raise RuntimeError("CI runs these facts on Windows; this runner is not.")

# Its first argument is the suite's file; the rest is what the script passes `dotnet test`.
FAKE = r'''
import ctypes, json, os, re, struct, subprocess, sys, time
from xml.sax.saxutils import quoteattr

sys.stdout.reconfigure(encoding="utf-8")
suite = json.load(open(sys.argv[1], encoding="utf-8"))
arguments = sys.argv[2:]
value = lambda name: arguments[arguments.index(name) + 1]


def chosen(test):
    fields = {"FullyQualifiedName": "Demo.Tests." + test["name"], "kind": test.get("kind", "")}
    def term(match):
        field, operator, wanted = match.groups()
        held = wanted in fields[field] if "~" in operator else wanted == fields[field]
        return str(held != operator.startswith("!"))
    text = re.sub(r"(\w+)(!?[~=])([\w.+]+)", term, value("--filter"))
    return eval(text.replace("&", " and ").replace("|", " or "))


picked = [test for test in suite["tests"] if chosen(test)]
rows = lambda test: [f"(text: \"{test.get('text', 'a.b(c)')}\", row: {row})" for row in range(test["rows"])] if "rows" in test else [""]
# As VSTest does: the list cuts a long name short, and the results spell a character past U+FFFF as its two halves.
in_the_list = lambda name: name if len(name) <= 440 else name[:437] + "\u00b7" * 3
in_the_results = lambda name: re.sub("[\U00010000-\U0010ffff]", lambda one: "\\u%04x\\u%04x" % struct.unpack("<2H", one[0].encode("utf-16-le")), name)
if "--list-tests" in arguments:
    print("The following Tests are available:")
    for test in picked:
        for row in [""] if test.get("is one line") else rows(test):
            print(in_the_list("    Demo.Tests." + test["name"] + row))
    if suite.get("listing never ends"):
        with open(os.path.join(os.path.dirname(sys.argv[1]), "listing.pid"), "w") as out:
            out.write(f"{os.getpid()} ")
        time.sleep(120)
    sys.exit(suite.get("listing exits", 0))

folder = value("--results-directory")
user = ctypes.WinDLL("user32")
user.GetThreadDesktop.restype = ctypes.c_void_p
desktop = ctypes.create_unicode_buffer(256)
user.GetUserObjectInformationW(ctypes.c_void_p(user.GetThreadDesktop(ctypes.WinDLL("kernel32").GetCurrentThreadId())), 2, desktop, 512, None)
note = {"pid": os.getpid(), "desktop": desktop.value, "dumps": os.environ.get("SLATE_STA_DUMP_DIR"), "arguments": arguments,
        "tests": [test["name"] for test in picked], "began": time.time()}
part = os.path.basename(folder)
if suite.get("leaves a process behind") == part:
    note["left"] = subprocess.Popen([sys.executable, "-c", "import time; time.sleep(60)"], stdin=subprocess.DEVNULL,
                                    stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL).pid
journal = os.path.join(os.path.dirname(sys.argv[1]), f"ran-{part}.json")


def write_note():
    with open(journal + ".tmp", "w", encoding="utf-8") as out:
        json.dump(note, out)
    os.replace(journal + ".tmp", journal)


write_note()
time.sleep(suite.get("seconds", 0) if suite.get("cuts its results") != part else 0)
results, failed = "", False
for test in picked + [test for test in suite["tests"] if test.get("runs everywhere") and test not in picked]:
    for row in [rows(test)[row] for row in test["rows given"]] if "rows given" in test else rows(test):
        outcome = test.get("outcome", "Passed")
        failed |= outcome == "Failed"
        print(f"  {outcome} Demo.Tests.{test['name']}{row}")
        # A test has one id however often it runs, and so has a theory that is one test with a result for each row.
        identity = test["name"] + ("" if test.get("is one line") else row)
        results += (f'<UnitTestResult testId={quoteattr(identity)} testName={quoteattr(in_the_results("Demo.Tests." + test["name"] + row))} outcome="{outcome}">'
                    f'<Output><StdOut>{test.get("says", "")}</StdOut></Output></UnitTestResult>')
if suite.get("writes no results") != part:
    with open(os.path.join(folder, value("--logger").split("LogFileName=")[1]), "w", encoding="utf-8") as out:
        whole = f'<TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010"><Results>{results}</Results></TestRun>'
        out.write(whole[:len(whole) // 2] if suite.get("cuts its results") == part else whole)
note["ended"] = time.time()
write_note()
sys.exit(1 if failed else 0)
'''

THREE_PARTS = {"namespace": "Demo.Tests", "processors": 1, "parts": [
    {"name": "windows", "desktop": "job"},
    {"name": "reads", "desktop": "own", "names": ["Reads", "ClipboardTests"]},
    {"name": "models", "desktop": "own", "names": ["ModelTests"]},
]}
NAMES = [part["name"] for part in THREE_PARTS["parts"]]

SUITE = [
    {"name": "MenuTests.Opens"},
    {"name": "Reads.SourceReads.Holds", "rows": 3},
    {"name": "ClipboardTests.Holds"},
    {"name": "ModelTests.Loads"},
    {"name": "ModelTestsOfAnotherKind.Loads"},
    {"name": "ModelTests.IsMeasured", "kind": "benchmark"},
]


def is_running(pid: int) -> bool:
    return f'"{pid}"' in subprocess.run(["tasklist", "/FI", f"PID eq {pid}", "/NH", "/FO", "CSV"], capture_output=True, text=True).stdout


@unittest.skipUnless(sys.platform == "win32", "the scripts are for Windows")
class RunTestsInPartsTests(unittest.TestCase):
    def setUp(self) -> None:
        # A space in the path: every argument that carries it must arrive whole.
        self.temp = Path(tempfile.mkdtemp(prefix="tests in parts ")).resolve()
        self.addCleanup(shutil.rmtree, self.temp, ignore_errors=True)
        self.results = self.temp / "results"
        (self.temp / "fake.py").write_text(FAKE, encoding="utf-8")

    def command(self, extra: list, wanted: str = "kind!=benchmark", processors: int = 1, **suite) -> list[str]:
        (self.temp / "suite.json").write_text(json.dumps({"tests": [*SUITE, *extra], **suite}), encoding="utf-8")
        (self.temp / "parts.json").write_text(json.dumps({**THREE_PARTS, "processors": processors}), encoding="utf-8")
        return [sys.executable, "-I", str(SCRIPT), str(self.temp / "parts.json"), wanted, str(self.results),
                sys.executable, str(self.temp / "fake.py"), str(self.temp / "suite.json"), "--configuration", "Release"]

    def run_parts(self, exits: int, *extra: dict, **suite) -> str:
        run = subprocess.run(self.command(list(extra), **suite), capture_output=True, encoding="utf-8", errors="replace",
                             env={**os.environ, "SLATE_STA_DUMP_DIR": str(self.results)}, timeout=180)
        self.assertEqual(run.returncode, exits, run.stdout + run.stderr)
        return run.stdout

    def notes(self) -> dict:
        return {name: json.loads((self.temp / f"ran-{name}.json").read_text(encoding="utf-8")) for name in NAMES}

    def test_a_class_runs_in_the_part_that_names_it_and_any_other_in_the_part_without_names(self) -> None:
        said = self.run_parts(0)
        notes = self.notes()
        self.assertEqual(notes["windows"]["tests"], ["MenuTests.Opens", "ModelTestsOfAnotherKind.Loads"])
        self.assertEqual(notes["reads"]["tests"], ["Reads.SourceReads.Holds", "ClipboardTests.Holds"])
        self.assertEqual(notes["models"]["tests"], ["ModelTests.Loads"])
        self.assertIn("each of the 7 listed tests ran, in one part only", said)

    def test_a_part_keeps_the_commands_arguments_and_leaves_all_it_writes_in_a_folder_of_its_own(self) -> None:
        self.run_parts(0)
        for name, note in self.notes().items():
            self.assertEqual(note["arguments"][:2], ["--configuration", "Release"])
            self.assertEqual(note["dumps"], str(self.results / name))
            self.assertTrue((self.results / name / f"slate-windows-app-{name}.trx").is_file())
            self.assertTrue((self.results / name / "test.log").is_file())

    def test_the_parts_run_at_once_and_only_one_on_the_scripts_desktop(self) -> None:
        said = self.run_parts(0, seconds=8)
        notes = self.notes()
        self.assertLess(max(note["began"] for note in notes.values()), min(note["ended"] for note in notes.values()))
        self.assertEqual(3, len({note["desktop"] for note in notes.values()}), notes)
        self.assertFalse(notes["windows"]["desktop"].startswith("slate-tests-"))
        for name in "reads", "models":
            self.assertRegex(notes[name]["desktop"], rf"^slate-tests-\d+-{name}$")
            self.assertRegex(said, f"text services (started|left out) on the desktop {notes[name]['desktop']}")

    def test_no_more_parts_run_at_once_than_the_machine_has_processors_for(self) -> None:
        for at_once in 2, 1:
            with self.subTest(at_once=at_once):
                said = self.run_parts(0, processors=os.cpu_count() // at_once, seconds=3)
                notes = self.notes().values()
                running = [sum(other["began"] <= note["began"] < other["ended"] for other in notes) for note in notes]
                self.assertEqual(at_once, max(running), notes)
                self.assertIn(f"{at_once} of 3 parts at once", said)
                self.assertIn("each of the 7 listed tests ran, in one part only", said)

    def test_a_machine_with_too_few_processors_for_one_part_runs_them_one_by_one(self) -> None:
        self.assertIn("1 of 3 parts at once", self.run_parts(0, processors=os.cpu_count() + 1))

    def test_failures_in_two_parts_are_both_printed(self) -> None:
        said = self.run_parts(1, {"name": "MenuTests.Shuts", "outcome": "Failed"}, {"name": "ModelTests.Saves", "outcome": "Failed"})
        for expected in ("Failed Demo.Tests.MenuTests.Shuts", "Failed Demo.Tests.ModelTests.Saves",
                         "::error::part windows exited 1", "::error::part models exited 1"):
            self.assertIn(expected, said)

    def test_a_listed_test_or_row_without_a_result_fails_and_is_named(self) -> None:
        said = self.run_parts(1, {"name": "ModelTests.Vanishes", "rows": 1, "rows given": []}, {"name": "MenuTests.Rows", "rows": 3, "rows given": [0, 1]})
        self.assertIn('fewer results than the list has lines: Demo.Tests.MenuTests.Rows(text: "a.b(c)", row: 2), '
                      'Demo.Tests.ModelTests.Vanishes(text: "a.b(c)", row: 0)', said)

    def test_a_row_that_ran_twice_does_not_stand_in_for_one_that_did_not_run(self) -> None:
        # The last pair's rows have one name in the list, which cuts both short before they differ.
        for text, missing in (("a.b(c)", 'text: "a.b(c)", row: 1)'), ("\U0001f5c2", 'text: "\U0001f5c2", row: 1)'), ("long " * 100, 'text: "long long ')):
            with self.subTest(text=text[:10]):
                sides = {"name": "ModelTests.Sides", "rows": 2, "text": text}
                self.run_parts(0, sides)
                said = self.run_parts(1, {**sides, "rows given": [0, 0]})
                self.assertIn(f"fewer results than the list has lines: Demo.Tests.ModelTests.Sides({missing}", said)

    def test_a_theory_that_is_one_line_of_the_list_may_give_a_result_for_each_row(self) -> None:
        self.run_parts(0, {"name": "ModelTests.Rows", "rows": 3, "is one line": True})

    def test_a_test_that_ran_in_two_parts_fails_and_is_named(self) -> None:
        self.assertRegex(self.run_parts(1, {"name": "ModelTests.RunsTwice", "runs everywhere": True}),
                         r"::error::part \w+ ran tests another part ran too: Demo\.Tests\.ModelTests\.RunsTwice")

    def test_a_part_without_results_fails_and_an_earlier_runs_are_not_read_for_it(self) -> None:
        self.run_parts(0)
        said = self.run_parts(1, **{"writes no results": "reads"})
        self.assertIn("fewer results than the list has lines: Demo.Tests.ClipboardTests.Holds, Demo.Tests.Reads.SourceReads.Holds", said)

    def test_a_skip_or_a_refused_menu_fails_on_a_desktop_of_its_own_and_a_skip_passes_on_the_jobs(self) -> None:
        self.assertIn("part windows: exit 0, 3 results, 1 skipped", self.run_parts(0, {"name": "MenuTests.Asks", "outcome": "NotExecuted"}))
        for test in {"name": "ModelTests.Asks", "outcome": "NotExecuted"}, {"name": "ModelTests.Asks", "says": "DESKTOP REFUSED THE MENU"}:
            with self.subTest(test):
                self.assertIn("part models has a desktop of its own, and these tests need the job's: Demo.Tests.ModelTests.Asks", self.run_parts(1, test))

    def test_nothing_runs_when_the_list_is_empty_or_cannot_be_had(self) -> None:
        for suite in {"wanted": "kind=nothing"}, {"listing exits": 1}:
            with self.subTest(suite):
                self.assertIn("::error::no test was listed for", self.run_parts(1, **suite))
                self.assertEqual([], list(self.temp.glob("ran-*.json")))

    def test_a_results_file_cut_off_fails_its_part_and_the_others_still_run_to_their_end(self) -> None:
        said = self.run_parts(1, **{"cuts its results": "reads", "seconds": 5})
        self.assertIn("::error::part reads left results that cannot be read: ", said)
        self.assertIn("fewer results than the list has lines: Demo.Tests.ClipboardTests.Holds, Demo.Tests.Reads.SourceReads.Holds", said)
        notes = self.notes()
        self.assertTrue(all("ended" in notes[name] for name in NAMES), notes)
        self.assertIn("part models: exit 0, 1 results", said)

    def test_no_part_outlives_the_script_when_it_is_ended_early(self) -> None:
        script = subprocess.Popen(self.command([], seconds=120), stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        self.addCleanup(script.wait)
        self.addCleanup(script.kill)
        deadline = time.monotonic() + 60
        while not all((self.temp / f"ran-{name}.json").exists() for name in NAMES):
            self.assertLess(time.monotonic(), deadline, "the parts did not start")
            time.sleep(0.2)
        pids = [note["pid"] for note in self.notes().values()]
        script.kill()
        deadline = time.monotonic() + 20
        while any(is_running(pid) for pid in pids):
            self.assertLess(time.monotonic(), deadline, "a part outlived the script")
            time.sleep(0.2)

    def test_the_list_does_not_outlive_the_script_when_it_is_ended_early(self) -> None:
        script = subprocess.Popen(self.command([], **{"listing never ends": True}), stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        self.addCleanup(script.wait)
        self.addCleanup(script.kill)
        note, deadline = self.temp / "listing.pid", time.monotonic() + 60
        while not (note.exists() and note.read_text().endswith(" ")):
            self.assertLess(time.monotonic(), deadline, "the list did not start")
            time.sleep(0.2)
        listing = int(note.read_text())
        self.addCleanup(lambda: subprocess.run(["taskkill", "/PID", str(listing), "/F"], capture_output=True))
        script.kill()
        deadline = time.monotonic() + 20
        while is_running(listing):
            self.assertLess(time.monotonic(), deadline, "the list outlived the script")
            time.sleep(0.2)

    def test_a_process_a_finished_part_left_behind_is_still_there_for_the_guard_to_find(self) -> None:
        self.run_parts(0, **{"leaves a process behind": "models"})
        left = self.notes()["models"]["left"]
        self.addCleanup(lambda: subprocess.run(["taskkill", "/PID", str(left), "/F"], capture_output=True))
        self.assertTrue(is_running(left))

    def on_a_desktop(self, session: int, result: int) -> tuple[subprocess.CompletedProcess, bool]:
        """The script's own start in a session with this number, where starting text services gives this result: the
        run, and whether its command ran."""
        ran = self.temp / "ran.txt"
        start = f"""
import ctypes, runpy, sys, types
real = ctypes.WinDLL

def session_of(process, session):
    session._obj.value = {session}
    return 1

def load(name, **options):
    if name == "msctfmonitor":
        return types.SimpleNamespace(InitLocalMsCtfMonitor=lambda flags: {result}, UninitLocalMsCtfMonitor=lambda: 0)
    library = real(name, **options)
    if name == "kernel32":
        library.ProcessIdToSessionId = session_of
    return library

ctypes.WinDLL = load
sys.argv = sys.argv[1:]
runpy.run_path(sys.argv[0], run_name="__main__")
"""
        run = subprocess.run([sys.executable, "-I", "-c", start, str(HOST), f"slate-tests-{os.getpid()}-session-{session}",
                              sys.executable, "-c", "import sys; open(sys.argv[1], 'w')", str(ran)], capture_output=True, text=True, timeout=60)
        return run, ran.exists()

    def test_a_desktop_in_a_signed_in_users_session_gets_text_services(self) -> None:
        run, ran = self.on_a_desktop(session=1, result=0)
        self.assertEqual((run.returncode, ran), (0, True), run.stdout + run.stderr)
        self.assertIn("text services started on the desktop", run.stdout)

    def test_a_desktop_in_the_services_session_gets_no_text_services(self) -> None:
        # Starting them would fail here, so the command running shows that nothing tried to.
        run, ran = self.on_a_desktop(session=0, result=-2147467259)
        self.assertEqual((run.returncode, ran), (0, True), run.stdout + run.stderr)
        self.assertIn("text services left out on the desktop", run.stdout)

    def test_a_desktop_whose_text_services_do_not_start_runs_nothing_and_names_the_result(self) -> None:
        run, ran = self.on_a_desktop(session=1, result=-2147467259)
        self.assertEqual((run.returncode, ran), (1, False), run.stdout + run.stderr)
        self.assertIn("::error::InitLocalMsCtfMonitor gave 0x80004005", run.stderr)


class PartsFileTests(unittest.TestCase):
    """unit-test-parts.json against the sources of the suite it divides."""

    @classmethod
    def setUpClass(cls) -> None:
        cls.plan = json.loads(PARTS.read_text(encoding="utf-8"))
        cls.stay = [name for names in cls.plan["stay"].values() for name in names]
        cls.classes = {}  # a test class, without the suite's own namespace -> the code of its files
        prefix = cls.plan["namespace"]
        for file in (REPO / "apps" / "slate-windows" / "tests" / prefix).rglob("*.cs"):
            code = "\n".join(line for line in file.read_text(encoding="utf-8-sig").splitlines() if not line.lstrip().startswith("//"))
            space = re.search(rf"^namespace {re.escape(prefix)}([\w.]*)", code, re.MULTILINE)
            if space and re.search(r"\[(Fact|Theory)\b", code):
                for name in re.findall(r"^(?:\w+ )*class (\w+)", code, re.MULTILINE):
                    full = f"{space[1]}.{name}".lstrip(".")
                    cls.classes[full] = cls.classes.get(full, "") + code

    def part_of(self, name: str) -> str:
        """The part that names the class or a namespace it is in, or the one without names."""
        return next((part["name"] for part in self.plan["parts"] for named in part.get("names", []) if f"{name}.".startswith(f"{named}.")), "windows")

    def test_every_name_is_a_test_class_or_a_namespace_of_them_and_is_in_one_part(self) -> None:
        names = [name for part in self.plan["parts"] for name in part.get("names", [])]
        self.assertEqual([], [name for name in [*names, *self.stay] if not any(f"{known}.".startswith(f"{name}.") for known in self.classes)])
        self.assertEqual([], [name for name in names if sum(f"{name}.".startswith(f"{other}.") for other in names) > 1])

    def test_the_part_without_names_is_the_only_one_on_the_jobs_desktop(self) -> None:
        self.assertEqual(["windows"], [part["name"] for part in self.plan["parts"] if not part.get("names")])
        self.assertEqual({part["name"]: "job" if part["name"] == "windows" else "own" for part in self.plan["parts"]},
                         {part["name"]: part["desktop"] for part in self.plan["parts"]})

    def test_a_class_that_must_stay_on_the_jobs_desktop_is_there(self) -> None:
        # The run finds a class that skips or notes a refused menu. It can't find all of these.
        self.assertEqual([], [name for name in self.stay if self.part_of(name) != "windows"])

    def test_the_classes_that_use_the_clipboard_share_a_part(self) -> None:
        # One window station has one clipboard, and BasesExportTests holds that nobody wrote it meanwhile.
        users = [name for name, code in self.classes.items() if re.search(r"\bClipboard\.\w+\(|\bGetClipboardSequenceNumber\(\)", code)]
        self.assertLessEqual({"BasesExportTests", "Censuses.AvalonDocumentBufferCensus"}, set(users))
        self.assertEqual(1, len({self.part_of(name) for name in users}), {name: self.part_of(name) for name in users})


if __name__ == "__main__":
    unittest.main()
