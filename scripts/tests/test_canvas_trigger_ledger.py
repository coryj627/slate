# Copyright (C) 2026 Cory Joseph
# SPDX-License-Identifier: AGPL-3.0-or-later

import contextlib
import importlib.util
import io
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch


SPEC = importlib.util.spec_from_file_location(
    "canvas_trigger_ledger", Path(__file__).resolve().parents[1] / "canvas_trigger_ledger.py"
)
ledger = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(ledger)
GRAPH_SPEC = importlib.util.spec_from_file_location(
    "graph_trigger_ledger", Path(__file__).resolve().parents[1] / "graph_trigger_ledger.py"
)
graph_ledger = importlib.util.module_from_spec(GRAPH_SPEC)
GRAPH_SPEC.loader.exec_module(graph_ledger)


class CanvasTriggerLedgerTests(unittest.TestCase):
    def test_local_generated_swift_does_not_supply_host_evidence(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            source = root / "Sources"
            source.mkdir()
            binding = root / "binding.cs"
            binding.write_text(
                "public record CanvasStatusNote {\n}\n"
                "public record CanvasBlockedReason {\n}\n"
                "public enum CanvasMutationRefusal: int {\nReadOnly,\n}\n"
                "public enum CanvasFailedAction: int {\nCanvasAction,\n}\n",
                encoding="utf-8",
            )
            (source / "Document.swift").write_text(
                "struct Document {\n"
                "    var loadNotice: CanvasA11yEvent {\n"
                "        .canvasLoadedReadOnly(available: 3)\n"
                "    }\n}\n",
                encoding="utf-8",
            )
            with patch.object(ledger, "MAC_SRC", source), patch.object(ledger, "BINDING", binding):
                expected = {"CanvasLoadedReadOnly": {"Document.swift#loadNotice"}}
                self.assertEqual(expected, ledger.mac_scan())
                codec = (
                    "struct Codec {\n"
                    "    func read() {\n"
                    "        .canvasLoadedReadOnly(available: 3)\n"
                    "        .canvasViewportNoPane\n"
                    "    }\n}\n"
                )
                (source / "slate_uniffi.swift").write_text(codec, encoding="utf-8")
                generated = source / "generated"
                generated.mkdir()
                (generated / "OtherCodec.swift").write_text(codec, encoding="utf-8")
                self.assertEqual(expected, ledger.mac_scan())


class LedgerCheckCases:
    """A family ledger generator's --check and --write over a small tree in a
    temp folder: a binding with two keys, a Windows and a mac construction of
    the first, and a contract whose ledger table --write fills in between its
    markers. A subclass names the generator, its family's spellings, its
    markers and the table it writes."""

    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        root = Path(folder.name)
        self.paths = {"BINDING": root / "binding.cs", "WIN_SRC": root / "src", "WIN_TESTS": root / "tests",
                      "MAC_SRC": root / "Sources", "DOCUMENT": root / self.document_name}
        for name in ("WIN_SRC", "WIN_TESTS", "MAC_SRC"):
            self.paths[name].mkdir()
        self.paths["BINDING"].write_bytes(self.binding.encode("utf-8"))
        (self.paths["WIN_SRC"] / "Doc.cs").write_bytes(self.windows_source.encode("utf-8"))
        (self.paths["MAC_SRC"] / "Nav.swift").write_bytes(self.mac_source.encode("utf-8"))
        for name, path in self.paths.items():
            patcher = patch.object(self.module, name, path)
            patcher.start()
            self.addCleanup(patcher.stop)

        self.document = self.paths["DOCUMENT"]
        self.prose = f"# Contract\n\nProse the generator leaves alone.\n\n{self.heading}\n\nThe section's own prose.\n"
        self.after = "\nA later paragraph.\n\n| Other | table |\n|---|---|\n| left | alone |\n"
        self.document.write_bytes(self.ledger(self.stub + "\n|---|").encode("utf-8"))
        self.run_main("--write")
        self.written = self.document.read_bytes().decode("utf-8")
        self.assertEqual(self.ledger("\n".join(self.table_lines)), self.written,
                         "premise: --write puts the generator's table in place of the stub and leaves the rest")
        self.assertIn("current", self.run_main("--check"), "premise: a freshly written table checks clean")

    def ledger(self, table, before="", later=""):
        """The contract: its prose, `before`, the markers round `table`, `later`, then the trailing prose."""
        return f"{self.prose}{before}{self.begin}\n{table}\n{self.end}\n{later}{self.after}"

    def run_main(self, flag):
        """Run main() on the temp tree; answer what it printed."""
        printed = io.StringIO()
        with contextlib.redirect_stdout(printed), contextlib.redirect_stderr(io.StringIO()):
            self.module.main([flag])
        return printed.getvalue()

    def stale_check(self):
        """Run --check on a table that must be stale; answer the lines it printed before it exited."""
        printed = io.StringIO()
        with contextlib.redirect_stdout(printed), contextlib.redirect_stderr(io.StringIO()):
            with self.assertRaises(SystemExit) as stopped:
                self.module.main(["--check"])
        self.assertIsInstance(stopped.exception.code, str, "a stale table exits with a sentence, which is exit code 1")
        self.assertIn("stale", stopped.exception.code)
        return printed.getvalue().split("\n")

    def move_the_rows(self, text):
        first, second = self.table_lines[2], self.table_lines[3]
        self.assertEqual(1, text.count(first + "\n" + second))
        return text.replace(first + "\n" + second, second + "\n" + first)

    def test_a_moved_row_fails_the_check_and_is_printed_where_it_was_and_where_it_goes(self):
        self.document.write_bytes(self.move_the_rows(self.written).encode("utf-8"))

        lines = self.stale_check()

        removed = [line[1:] for line in lines if line.startswith("-|")]
        added = [line[1:] for line in lines if line.startswith("+|")]
        self.assertEqual(1, len(removed), lines)
        self.assertEqual(removed, added, "the moved row comes out of one place and goes in at the other")
        self.assertIn(removed[0], self.table_lines[2:])

    def test_an_edited_row_is_printed_with_the_generators_row_under_it_at_its_line(self):
        row = self.table_lines[2]
        edited = row.replace("`Doc.cs#Select`", "`Doc.cs#Other`")
        self.assertNotEqual(row, edited, "premise: the row names the Windows site")
        self.document.write_bytes(self.written.replace(row, edited).encode("utf-8"))
        number = self.written.split("\n").index(row) + 1

        lines = self.stale_check()

        self.assertEqual(["-" + edited, "+" + row], [line for line in lines if line[:2] in ("-|", "+|")], lines)
        self.assertEqual([f"@@ -{number} +{number} @@"], [line for line in lines if line.startswith("@@")])

    def test_write_repairs_a_stale_table_and_keeps_the_documents_line_endings(self):
        crlf = self.written.replace("\n", "\r\n").encode("utf-8")
        self.document.write_bytes(self.move_the_rows(self.written).replace("\n", "\r\n").encode("utf-8"))
        self.stale_check()

        self.run_main("--write")

        self.assertEqual(crlf, self.document.read_bytes())
        self.assertIn("current", self.run_main("--check"))

    def assert_refused(self, text, *phrases):
        """Both modes stop with a sentence that holds `phrases`, and the file keeps its bytes."""
        data = text.encode("utf-8")
        self.document.write_bytes(data)
        for flag in ("--check", "--write"):
            with self.assertRaises(SystemExit) as stopped:
                self.run_main(flag)
            for phrase in phrases:
                self.assertIn(phrase, stopped.exception.code)
        self.assertEqual(data, self.document.read_bytes())

    def test_a_missing_begin_marker_stops_both_modes_and_leaves_the_file(self):
        self.assert_refused(self.written.replace(self.begin + "\n", ""), self.begin, "lines holding it: 0")

    def test_a_missing_end_marker_stops_both_modes_and_leaves_the_file(self):
        self.assert_refused(self.written.replace(self.end + "\n", ""), self.end, "lines holding it: 0")

    def test_a_repeated_marker_stops_both_modes_and_leaves_the_file(self):
        for marker in (self.begin, self.end):
            for copy in (marker + "\n", f"Prose that quotes {marker} inline.\n"):
                with self.subTest(copy=copy):
                    self.assert_refused(self.written + "\n" + copy, marker, "lines holding it: 2")

    def test_a_reversed_marker_pair_stops_both_modes_and_leaves_the_file(self):
        swapped = self.written.replace(self.begin, "@@begin@@").replace(self.end, self.begin)
        self.assert_refused(swapped.replace("@@begin@@", self.end), "stands before")

    def test_a_table_under_a_later_heading_is_never_read_or_written(self):
        stale = self.move_the_rows("\n".join(self.table_lines) + "\n")
        for heading in ("### A later section", "A later section\n---------------", "   ## A later section"):
            with self.subTest(heading=heading):
                section = f"\n{heading}\n\n{stale}"
                text = self.ledger("\n".join(self.table_lines), before=section + "\n", later=section)
                self.document.write_bytes(text.encode("utf-8"))

                self.assertIn("current", self.run_main("--check"))
                self.run_main("--write")
                self.assertEqual(text, self.document.read_bytes().decode("utf-8"))

    def test_a_piped_check_prints_its_rows_as_utf_8(self):
        # The lane runs scripts as `python -I`, which ignores PYTHONUTF8, and a Windows pipe defaults to the ANSI
        # code page: a row printed in it would not paste back into the document.
        row = self.table_lines[3]
        self.assertIn("\u2014", row, "premise: the row holds an em dash")
        self.document.write_bytes(self.written.replace(row + "\n", "").encode("utf-8"))
        driver = (
            "import importlib.util, pathlib, sys\n"
            "spec = importlib.util.spec_from_file_location('ledger', sys.argv[1])\n"
            "module = importlib.util.module_from_spec(spec)\n"
            "spec.loader.exec_module(module)\n"
            "for pair in sys.argv[2:]:\n"
            "    name, path = pair.split('=', 1)\n"
            "    setattr(module, name, pathlib.Path(path))\n"
            "module.main(['--check'])\n"
        )
        run = subprocess.run([sys.executable, "-I", "-c", driver, str(self.module.__file__)]
                             + [f"{name}={path}" for name, path in self.paths.items()],
                             stdout=subprocess.PIPE, stderr=subprocess.PIPE, check=False)

        self.assertEqual(1, run.returncode, run.stderr)
        added = [line for line in run.stdout.decode("utf-8").splitlines() if line.startswith("+|")]
        self.assertEqual(["+" + row], added, run.stdout)
        self.assertIn(b"stale", run.stderr)


class CanvasLedgerCheck(LedgerCheckCases, unittest.TestCase):
    module = ledger
    document_name = "34_canvas_contracts.md"
    heading = "### The trigger ledger (H4)"
    stub = "| Key | mac site(s) |"
    begin = "<!-- canvas-trigger-ledger:start -->"
    end = "<!-- canvas-trigger-ledger:end -->"
    binding = (
        "public record CanvasA11yEvent {\n"
        "    public record CanvasMovedTo(string Card) : CanvasA11yEvent {}\n"
        "    public record CanvasTracePathEnd : CanvasA11yEvent {}\n"
        "}\n"
        "public record CanvasStatusNote {\n}\n"
        "public record CanvasBlockedReason {\n}\n"
        "public enum CanvasMutationRefusal: int {\nReadOnly,\n}\n"
        "public enum CanvasFailedAction: int {\nNewCard,\n}\n"
    )
    windows_source = (
        "internal sealed class Doc\n{\n"
        "    public void Select()\n    {\n"
        "        Post(new CanvasA11yEvent.CanvasMovedTo(\"a\"));\n"
        "    }\n}\n"
    )
    mac_source = (
        "extension AppState {\n"
        "    func canvasSelect() {\n"
        "        announce(.canvasMovedTo(card: \"a\"))\n"
        "    }\n}\n"
    )
    table_lines = [
        "| Key | mac site(s) | Windows site(s) | Windows fact(s) | Note |",
        "|---|---|---|---|---|",
        "| `CanvasMovedTo` | `Nav.swift#canvasSelect` | `Doc.cs#Select` | \u2014 |  |",
        "| `CanvasTracePathEnd` | \u2014 | \u2014 | \u2014 | UNCONSUMED on Windows |",
    ]


class GraphLedgerCheck(LedgerCheckCases, unittest.TestCase):
    module = graph_ledger
    document_name = "35_graph_contracts.md"
    heading = "### The trigger ledger (F4)"
    stub = "| Key | Role | mac site(s) |"
    begin = "<!-- graph-trigger-ledger:start -->"
    end = "<!-- graph-trigger-ledger:end -->"
    binding = (
        "public record GraphA11yEvent {\n"
        "    public record GraphRow(string Label) : GraphA11yEvent {}\n"
        "    public record GraphZoom : GraphA11yEvent {}\n"
        "}\n"
        "public record GraphStatusNote {\n}\n"
        "public record GraphBlockedReason {\n}\n"
    )
    windows_source = (
        "internal sealed class Doc\n{\n"
        "    public void Select()\n    {\n"
        "        Post(new GraphA11yEvent.GraphRow(\"a\"));\n"
        "    }\n}\n"
    )
    mac_source = (
        "extension AppState {\n"
        "    func graphDiagramSelect() {\n"
        "        announce(.graphRow(label: \"a\"))\n"
        "    }\n}\n"
    )
    observed = "TheDiagramReproducesTheGoldensSixtiethTickThenConvergesStepsZoomsAndReadsBack"
    table_lines = [
        "| Key | Role | mac site(s) | Windows site(s) | Windows fact(s) | Observed end to end by | Note |",
        "|---|---|---|---|---|---|---|",
        f"| `GraphRow` | posted | `Nav.swift#graphDiagramSelect` | `Doc.cs#Select` | \u2014 | {observed} |  |",
        f"| `GraphZoom` | posted | \u2014 | \u2014 | \u2014 | {observed} | UNCONSUMED on Windows |",
    ]


if __name__ == "__main__":
    unittest.main()
