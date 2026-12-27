# Copyright (C) 2026 Cory Joseph
# SPDX-License-Identifier: AGPL-3.0-or-later

"""Facts for scripts/apply-license-header.py's line endings (#1959).

Every fixture is bytes, written with write_bytes, so no fixture passes
through Python's newline translation. The pure facts call the script's
functions; the script facts copy the script into a scratch repository,
track the fixtures there and run it as a caller does, then compare every
file byte for byte. The script facts run wherever git is on PATH, on every
platform: on Windows a text-mode write turns LF into CRLF, and on every
platform a text-mode read turns CRLF into LF.
"""

import importlib.util
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest

SCRIPT = Path(__file__).resolve().parent.parent / "apply-license-header.py"
GIT = shutil.which("git")

LF = b"\n"
CRLF = b"\r\n"
BOM = b"\xef\xbb\xbf"


def header(eol: bytes) -> bytes:
    return (
        b"// Copyright (C) 2026 Cory Joseph" + eol
        + b"// SPDX-License-Identifier: AGPL-3.0-or-later" + eol
        + eol
    )


# name: (the file as it is, the file after the script)
CASES = {
    "lf.cs": (
        b"namespace A;\n\npublic class B\n{\n}\n",
        header(LF) + b"namespace A;\n\npublic class B\n{\n}\n",
    ),
    "crlf.cs": (
        b"namespace A;\r\n\r\npublic class B\r\n{\r\n}\r\n",
        header(CRLF) + b"namespace A;\r\n\r\npublic class B\r\n{\r\n}\r\n",
    ),
    # One CRLF line, on line 1, among five LF lines: the header takes the
    # majority's LF, and the CRLF line keeps its CR.
    "mixed-mostly-lf.cs": (
        b"using A;\r\nnamespace B;\n\npublic class C\n{\n}\n",
        header(LF) + b"using A;\r\nnamespace B;\n\npublic class C\n{\n}\n",
    ),
    "mixed-mostly-crlf.cs": (
        b"using A;\nnamespace B;\r\n\r\npublic class C\r\n{\r\n}\r\n",
        header(CRLF) + b"using A;\nnamespace B;\r\n\r\npublic class C\r\n{\r\n}\r\n",
    ),
    "bom.cs": (
        BOM + b"namespace A;\r\n\r\nclass B { }\r\n",
        BOM + header(CRLF) + b"namespace A;\r\n\r\nclass B { }\r\n",
    ),
    "empty.cs": (b"", header(LF)),
    "unterminated.rs": (
        b"fn a() {}\r\nfn b() {}",
        header(CRLF) + b"fn a() {}\r\nfn b() {}",
    ),
    "Package.swift": (
        b"// swift-tools-version:5.9\r\nimport PackageDescription\r\n",
        b"// swift-tools-version:5.9\r\n" + header(CRLF) + b"import PackageDescription\r\n",
    ),
}

# Already headered, with mixed endings: never rewritten.
HEADERED = (
    "headered.cs",
    b"// Copyright (C) 2026 Cory Joseph\r\n// SPDX-License-Identifier: AGPL-3.0-or-later\r\n\r\nnamespace A;\n",
)


def load_script():
    spec = importlib.util.spec_from_file_location("apply_license_header", SCRIPT)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


class InsertHeaderTests(unittest.TestCase):
    def setUp(self) -> None:
        self.script = load_script()

    def test_each_line_keeps_its_ending_and_the_header_takes_the_files(self) -> None:
        for name, (before, after) in CASES.items():
            with self.subTest(name):
                self.assertEqual(self.script.insert_header(before, Path(name)), after)

    def test_the_header_takes_the_ending_most_lines_end_with(self) -> None:
        cases = {
            "all LF": (b"a\nb\n", LF),
            "all CRLF": (b"a\r\nb\r\n", CRLF),
            "mostly LF, CRLF first": (b"a\r\nb\nc\n", LF),
            "mostly CRLF, LF first": (b"a\nb\r\nc\r\n", CRLF),
            "a tie": (b"a\r\nb\n", LF),
            "empty": (b"", LF),
            "one unterminated line": (b"a", LF),
        }
        for name, (data, eol) in cases.items():
            with self.subTest(name):
                self.assertEqual(self.script.line_ending(data), eol)

    def test_an_existing_header_is_seen_in_bytes(self) -> None:
        self.assertTrue(self.script.already_headered(HEADERED[1]))
        self.assertTrue(self.script.already_headered(BOM + HEADERED[1]))
        self.assertFalse(self.script.already_headered(CASES["mixed-mostly-lf.cs"][0]))
        self.assertFalse(self.script.already_headered(b""))


@unittest.skipUnless(GIT, "the script lists its files with git")
class ApplyLicenseHeaderScriptTests(unittest.TestCase):
    def setUp(self) -> None:
        self.repo = Path(tempfile.mkdtemp(prefix="license-header-")).resolve()
        self.addCleanup(shutil.rmtree, self.repo, ignore_errors=True)
        (self.repo / "scripts").mkdir()
        shutil.copyfile(SCRIPT, self.repo / "scripts" / SCRIPT.name)
        for name, (before, _) in CASES.items():
            (self.repo / name).write_bytes(before)
        (self.repo / HEADERED[0]).write_bytes(HEADERED[1])
        self.git("-c", "init.defaultBranch=main", "init", "-q")
        self.git("-c", "core.autocrlf=false", "-c", "core.safecrlf=false", "add", "-A")

    def git(self, *tokens: str) -> None:
        run = subprocess.run([GIT, *tokens], cwd=self.repo, capture_output=True, text=True, timeout=60)
        self.assertEqual(run.returncode, 0, run.stdout + run.stderr)

    def run_script(self) -> subprocess.CompletedProcess:
        return subprocess.run(
            [sys.executable, "-I", str(self.repo / "scripts" / SCRIPT.name)],
            cwd=self.repo, capture_output=True, text=True, timeout=60)

    def test_the_script_keeps_every_files_line_endings(self) -> None:
        run = self.run_script()
        self.assertEqual(run.returncode, 0, run.stdout + run.stderr)
        self.assertIn(f"applied: {len(CASES)}, skipped (already headered): 1", run.stdout)
        for name, (_, after) in CASES.items():
            with self.subTest(name):
                self.assertEqual((self.repo / name).read_bytes(), after)
        self.assertEqual((self.repo / HEADERED[0]).read_bytes(), HEADERED[1])

    def test_a_second_run_changes_nothing(self) -> None:
        self.assertEqual(self.run_script().returncode, 0)
        first = {name: (self.repo / name).read_bytes() for name in [*CASES, HEADERED[0]]}
        again = self.run_script()
        self.assertEqual(again.returncode, 0, again.stdout + again.stderr)
        self.assertIn("applied: 0,", again.stdout)
        for name, data in first.items():
            with self.subTest(name):
                self.assertEqual((self.repo / name).read_bytes(), data)


if __name__ == "__main__":
    unittest.main()
