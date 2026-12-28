#!/usr/bin/env python3
# Copyright (C) 2026 Cory Joseph
# SPDX-License-Identifier: AGPL-3.0-or-later
"""Insert the AGPL-3.0-or-later boilerplate header into first-party source files.

Scope: tracked .rs, .swift, and .cs files (per ``git ls-files``). Idempotent: files
that already carry an SPDX-License-Identifier line in their first 20 lines are
left untouched. Run from the repository root; exits non-zero if any file could
not be written. See issue #266 for the rationale.

Special case: ``Package.swift`` keeps its ``// swift-tools-version`` directive
on line 1 — the SPDX header is inserted on the lines immediately below it.

Line endings (#1959): files are read and written as bytes, so every existing
line keeps its own ending on every platform. The header's lines take the
ending most of the file's lines end with: a file with mixed endings (the
Windows app's LF files that hold a few CRLF lines) gets the majority's, and a
tie, an empty file or a file of one unterminated line gets LF. A UTF-8 byte
order mark stays first, with the header after it.
"""

from __future__ import annotations

import subprocess
import sys
from pathlib import Path

HEADER_LINES = (
    "// Copyright (C) 2026 Cory Joseph",
    "// SPDX-License-Identifier: AGPL-3.0-or-later",
)
SCAN_LINES = 20  # how many lines to scan for an existing SPDX marker
SPDX_MARKER = b"SPDX-License-Identifier"
SWIFT_TOOLS_PREFIX = b"// swift-tools-version"
BOM = b"\xef\xbb\xbf"


def tracked_source_files(repo_root: Path) -> list[Path]:
    """Return tracked .rs / .swift / .cs files relative to repo_root."""
    out = subprocess.check_output(
        ["git", "ls-files", "*.rs", "*.swift", "*.cs"],
        cwd=repo_root,
        text=True,
    )
    return [repo_root / line for line in out.splitlines() if line]


def already_headered(data: bytes) -> bool:
    head = data.split(b"\n")[:SCAN_LINES]
    return any(SPDX_MARKER in line for line in head)


def line_ending(data: bytes) -> bytes:
    """CRLF when most of the file's line endings are CRLF, else LF."""
    crlf = data.count(b"\r\n")
    lf = data.count(b"\n") - crlf
    return b"\r\n" if crlf > lf else b"\n"


def insert_header(data: bytes, path: Path) -> bytes:
    """Return data with the SPDX header inserted at the right offset."""
    bom = BOM if data.startswith(BOM) else b""
    body = data[len(bom):]
    eol = line_ending(body)
    header = b"".join(line.encode("ascii") + eol for line in HEADER_LINES) + eol

    # Package.swift: preserve the swift-tools-version directive on line 1.
    if path.name == "Package.swift" and body.startswith(SWIFT_TOOLS_PREFIX):
        end = body.find(b"\n")
        first, rest = (body, b"") if end < 0 else (body[: end + 1], body[end + 1 :])
        if not first.endswith(b"\n"):
            first += eol
        return bom + first + header + rest

    # Default: prepend header at the very top, separated by a blank line.
    return bom + header + body


def apply_to(path: Path) -> bool:
    """Header one file in place; False when it already carries one."""
    data = path.read_bytes()
    if already_headered(data):
        return False
    path.write_bytes(insert_header(data, path))
    return True


def main() -> int:
    repo_root = Path(__file__).resolve().parent.parent
    files = tracked_source_files(repo_root)
    changed = 0
    skipped = 0
    failed: list[tuple[Path, str]] = []
    for path in files:
        try:
            if apply_to(path):
                changed += 1
            else:
                skipped += 1
        except OSError as err:
            # Per-file IO failure: keep going so a single unreadable file
            # doesn't strand the rest in a half-applied state. Re-runs are
            # safe — the script is idempotent on already-headered files.
            failed.append((path, str(err)))
    print(f"applied: {changed}, skipped (already headered): {skipped}, total: {len(files)}")
    if failed:
        print(f"failed: {len(failed)} file(s) could not be read or written:", file=sys.stderr)
        for path, err in failed:
            print(f"  {path.relative_to(repo_root)}: {err}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
