# Copyright (C) 2026 Cory Joseph
# SPDX-License-Identifier: AGPL-3.0-or-later

"""Facts for ci/wasm32/cc.sh, the C compiler wasm.yml's check hands the cc crate (#2155).

Run:  python3 -I -m unittest discover -v -s ci/wasm32/tests -p test_cc.py

A stand-in clang prints the arguments it was given, one a line, so each fact
reads the command the helper would have run. The helper runs on the Linux
runner; on another system the facts are skipped, and on CI they never are.
"""

import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import unittest

FOLDER = Path(__file__).resolve().parent.parent
HELPER = FOLDER / "cc.sh"
SH = shutil.which("sh")
HEADERS = "/registry/tree-sitter-language-0.1.9/wasm/include"
STUB = "/registry/tree-sitter-language-0.1.9/wasm/unsupported/tree-sitter-0.26/stdlib.c"
COMPILE = ["--target=wasm32-unknown-unknown", "-DNAME=a b", "-c", "src/parser.c", "-o", "out/parser.o"]


class HelperFacts(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        if os.name != "posix" or SH is None:
            if os.environ.get("GITHUB_ACTIONS") == "true":
                raise RuntimeError("the helper's facts need a POSIX sh on CI")
            raise unittest.SkipTest("the helper runs on the Linux runner, under a POSIX sh")

    def run_helper(self, package, args, headers=HEADERS, extra=None):
        with tempfile.TemporaryDirectory() as tmp:
            clang = Path(tmp) / "clang"
            clang.write_text('#!/bin/sh\nfor arg in "$@"; do printf \'%s\\n\' "$arg"; done\n', encoding="utf-8")
            clang.chmod(0o755)
            env = {key: value for key, value in os.environ.items()
                   if key not in ("CARGO_PKG_NAME", "SLATE_WASM_SWAP_LOG") and not key.startswith("DEP_TREE_SITTER_LANGUAGE_")}
            env["SLATE_WASM_CLANG"] = str(clang)
            env.update(extra or {})
            if package is not None:
                env["CARGO_PKG_NAME"] = package
            if headers is not None:
                env["DEP_TREE_SITTER_LANGUAGE_WASM_HEADERS"] = headers
            result = subprocess.run([HELPER, *args], env=env, capture_output=True, text=True)
        return result.returncode, result.stdout.splitlines(), result.stderr

    def test_the_helper_is_an_executable_that_says_why_it_exists(self):
        self.assertTrue(HELPER.is_file(), f"{HELPER} is the helper wasm.yml names")
        self.assertTrue(os.access(HELPER, os.X_OK), "cc runs the helper itself, so it is executable")
        text = HELPER.read_text(encoding="utf-8")
        self.assertTrue(text.startswith("#!/bin/sh\n"))
        for reason in ("#2155", "DEP_TREE_SITTER_LANGUAGE_WASM_HEADERS"):
            self.assertIn(reason, text)
        for part in ("empty.c", "include/slate_wasm_shim.h"):
            self.assertTrue((FOLDER / part).is_file(), f"the helper uses {part}")

    def test_sqlite_tree_sitter_and_every_other_build_reach_clang_unchanged(self):
        for package in ("sqlite-wasm-rs", "tree-sitter", "blake3", None):
            with self.subTest(package=package):
                code, argv, log = self.run_helper(package, COMPILE)
                self.assertEqual(0, code, log)
                self.assertEqual(COMPILE, argv, "an argument with a space arrives whole")

    def test_a_grammar_gets_tree_sitters_wasm_headers_and_the_shim_before_its_own_arguments(self):
        code, argv, log = self.run_helper("tree-sitter-rust", COMPILE)
        self.assertEqual(0, code, log)
        self.assertEqual(["-isystem", HEADERS, "-isystem", str(FOLDER / "include"), "-include", "slate_wasm_shim.h",
                          *COMPILE], argv)

    def test_a_grammars_tree_sitter_0_26_libc_stub_becomes_the_empty_file(self):
        code, argv, log = self.run_helper("tree-sitter-c", ["-c", STUB, "-o", "out/stdlib.o"])
        self.assertEqual(0, code, log)
        self.assertEqual(["-c", str(FOLDER / "empty.c"), "-o", "out/stdlib.o"], argv[6:])
        self.assertNotIn(STUB, argv)

    def test_every_argument_of_a_grammar_build_arrives_whole_and_in_order(self):
        # No argument may stand for the end of the list, whatever its text.
        args = ["-include", "--end--", "", "-DNAME=a b", "-c", STUB, "-o", "out/a b.o", "--end--"]
        code, argv, log = self.run_helper("tree-sitter-c", args)
        self.assertEqual(0, code, log)
        self.assertEqual([str(FOLDER / "empty.c") if arg == STUB else arg for arg in args], argv[6:])

    def test_tree_sitter_itself_and_sqlite_keep_a_0_26_stub_path_they_are_given(self):
        # Only a grammar's stubs are swapped: a tree-sitter 0.26 runtime that compiles them must meet their #error.
        for package in ("tree-sitter", "sqlite-wasm-rs"):
            with self.subTest(package=package):
                code, argv, log = self.run_helper(package, ["-c", STUB, "-o", "out/stdlib.o"])
                self.assertEqual(0, code, log)
                self.assertEqual(["-c", STUB, "-o", "out/stdlib.o"], argv)

    def test_each_swap_appends_the_grammars_package_name_to_the_swap_log(self):
        # wasm.yml compares the logged set with the grammars the helper's comment names, so a swap that goes dead
        # or widens turns the lane red.
        with tempfile.TemporaryDirectory() as tmp:
            swaps = Path(tmp) / "swaps"
            for package, args in (("tree-sitter-md", ["-c", STUB, "-o", "out/stdlib.o"]), ("tree-sitter-rust", COMPILE),
                                  ("tree-sitter", ["-c", STUB, "-o", "out/stdlib.o"]), ("sqlite-wasm-rs", COMPILE)):
                with self.subTest(package=package):
                    code, argv, log = self.run_helper(package, args, extra={"SLATE_WASM_SWAP_LOG": str(swaps)})
                    self.assertEqual(0, code, log)
            self.assertEqual("tree-sitter-md\n", swaps.read_text(encoding="utf-8"), "one line, for the one swap")

    def test_a_grammar_build_without_tree_sitters_headers_fails_in_a_sentence(self):
        code, argv, log = self.run_helper("tree-sitter-md", COMPILE, headers=None)
        self.assertNotEqual(0, code)
        self.assertEqual([], argv, "clang never runs")
        self.assertIn("wasm headers tree-sitter-language exports", log)


if __name__ == "__main__":
    unittest.main()
