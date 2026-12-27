# Copyright (C) 2026 Cory Joseph
# SPDX-License-Identifier: AGPL-3.0-or-later

"""Facts for scripts/windows/launch-for-field-pass.ps1 (#1331, plan 44 §4 rule 4).

Every case starts the launcher as every caller does, through `pwsh
-NoProfile -File`, with the child's TEMP and TMP set to the case's own
folder, so a fresh root lands in that folder's slate-field-pass folder and
nothing touches the real %TEMP% or profile. The "app" is this interpreter
(`-Exe sys.executable`), and the first vault holds a recorder `__main__.py`:
Python runs a folder given as its argument through that file, and the
recorder writes what it was started with, its device-state root, that
root's recents, its instance identity and whether its root's parent can be
flushed to launched.json. With FIELD_PASS_TEST_STORE set it then leaves a
hot-exit store under its root, laid out as the app lays one out: its
bookkeeping alone ("empty"), that with an unsaved note ("entry"), or a store
folder no one can list ("unreadable").
"""

import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest

LAUNCHER = Path(__file__).resolve().parent.parent / "windows" / "launch-for-field-pass.ps1"
PWSH = shutil.which("pwsh")
RUNNABLE = sys.platform == "win32" and PWSH is not None
if not RUNNABLE and os.environ.get("SLATE_REQUIRE_DEVICE_STATE_SCRIPT_TESTS") == "1":
    raise RuntimeError("CI runs these facts on Windows with PowerShell 7; this runner has neither.")

RECORDER = """\
import ctypes, json, os, subprocess, sys
from ctypes import wintypes


def parent_flush(path):
    # HotExitStoreHost.SyncParentDirectory's calls: the root's parent opened
    # for GENERIC_WRITE with backup semantics, then FlushFileBuffers. A
    # refusal leaves the app with no hot-exit store.
    kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)
    kernel32.CreateFileW.restype = wintypes.HANDLE
    kernel32.CreateFileW.argtypes = [
        wintypes.LPCWSTR, wintypes.DWORD, wintypes.DWORD, wintypes.LPVOID,
        wintypes.DWORD, wintypes.DWORD, wintypes.HANDLE]
    kernel32.FlushFileBuffers.argtypes = [wintypes.HANDLE]
    kernel32.CloseHandle.argtypes = [wintypes.HANDLE]
    handle = kernel32.CreateFileW(
        os.path.dirname(os.path.abspath(path)), 0x40000000, 0x7, None, 3, 0x02000000, None)
    if handle in (None, ctypes.c_void_p(-1).value):
        return "open failed, error %d" % ctypes.get_last_error()
    try:
        return "ok" if kernel32.FlushFileBuffers(handle) else "flush failed, error %d" % ctypes.get_last_error()
    finally:
        kernel32.CloseHandle(handle)


def leave_store(root, mode):
    # HotExitStore's layout under a device root (hot_exit.rs:70-81): the
    # bookkeeping a closed session leaves, then an entry, or a deny on
    # listing the store folder itself.
    v1 = os.path.join(root, "hot-exit", "v1")
    vault = os.path.join(v1, "vaults", "0" * 64)
    os.makedirs(os.path.join(v1, "holds"))
    os.makedirs(os.path.join(vault, "claims"))
    os.makedirs(os.path.join(vault, "entries"))
    for path, data in (
            (os.path.join(v1, "store.lock"), b""),
            (os.path.join(v1, "holds", "0" * 64 + ".lock"), b""),
            (os.path.join(vault, "lock"), b""),
            (os.path.join(vault, "epoch"), b"0")):
        with open(path, "wb") as file:
            file.write(data)
    if mode == "entry":
        with open(os.path.join(vault, "claims", "tab-1"), "w", encoding="utf-8") as file:
            json.dump({"incarnation": "i1", "epoch": 0}, file)
        with open(os.path.join(vault, "entries", "tab-1.json"), "w", encoding="utf-8") as file:
            json.dump({
                "schema": 1, "entry_id": "tab-1", "incarnation": "i1", "generation": 1,
                "path": "note.md", "text": "an unsaved line", "baseline_hash": None,
                "baseline_file_id": None, "written_at": "2026-12-27T00:00:00Z"}, file)
    elif mode == "unreadable":
        subprocess.run(
            ["icacls", os.path.join(root, "hot-exit"), "/deny", "*S-1-1-0:(RD)"],
            check=True, capture_output=True)


root = os.environ.get("SLATE_LOCAL_APP_DATA", "")
recents_path = os.path.join(root, "recent-vaults.json")
recents = None
if os.path.exists(recents_path):
    with open(recents_path, "rb") as file:
        recents = json.loads(file.read().decode("utf-8"))
with open(os.path.join(os.environ["FIELD_PASS_TEST_OUT"], "launched.json"), "w", encoding="utf-8") as out:
    json.dump({
        "argv": sys.argv,
        "root": root,
        "recents": recents,
        "instance": os.environ.get("SLATE_CENSUS_INSTANCE_ID"),
        "parent_flush": parent_flush(root) if root else None,
    }, out)
if os.environ.get("FIELD_PASS_TEST_STORE"):
    leave_store(root, os.environ["FIELD_PASS_TEST_STORE"])
"""


@unittest.skipUnless(RUNNABLE, "the launcher is a Windows PowerShell 7 script")
class LaunchForFieldPassTests(unittest.TestCase):
    def setUp(self) -> None:
        # The long form: on a runner whose TEMP is an 8.3 path
        # (C:\Users\RUNNER~1) the short spelling would never equal the long
        # one the launcher prints.
        self.t = Path(tempfile.mkdtemp(prefix="field-pass-")).resolve()
        # A cleanup, not tearDown: cleanups run last-in-first-out, so a fake
        # Slate a case registers is killed before its folder goes.
        self.addCleanup(shutil.rmtree, self.t, ignore_errors=True)
        self.v1 = self.t / "My Documents" / "Notes"
        self.v2 = self.t / "Drop box" / "Notes"
        self.v1.mkdir(parents=True)
        self.v2.mkdir(parents=True)
        (self.v1 / "__main__.py").write_text(RECORDER, encoding="utf-8")

    def environment(self, caller_instance: str = "", store: str = "") -> dict:
        env = dict(os.environ, TEMP=str(self.t), TMP=str(self.t), FIELD_PASS_TEST_OUT=str(self.t))
        env.pop("SLATE_LOCAL_APP_DATA", None)
        env.pop("SLATE_CENSUS_INSTANCE_ID", None)
        env.pop("FIELD_PASS_TEST_STORE", None)
        if caller_instance:
            env["SLATE_CENSUS_INSTANCE_ID"] = caller_instance
        if store:
            env["FIELD_PASS_TEST_STORE"] = store
        return env

    def launch(self, *tokens: str, caller_instance: str = "", store: str = "") -> subprocess.CompletedProcess:
        return subprocess.run(
            [PWSH, "-NoProfile", "-File", str(LAUNCHER), *tokens],
            capture_output=True, text=True, env=self.environment(caller_instance, store), timeout=180)

    def launched(self) -> dict:
        return json.loads((self.t / "launched.json").read_text(encoding="utf-8"))

    def roots(self) -> list[Path]:
        # A root directly in TEMP, or in the launcher's folder below it.
        return sorted(self.t.glob("slate-field-pass-*")) + sorted((self.t / "slate-field-pass").glob("*"))

    def printed_root(self, run: subprocess.CompletedProcess) -> str:
        lines = [line for line in run.stdout.splitlines() if line.startswith("Root: ")]
        self.assertEqual(len(lines), 1, run.stdout)
        return lines[0][len("Root: "):]

    def kept(self, run: subprocess.CompletedProcess) -> tuple[str, str]:
        # The notice that a fresh root was kept, and the line that opens it again.
        lines = run.stdout.splitlines()
        at = [index for index, line in enumerate(lines) if line.startswith("Kept ")]
        self.assertEqual(len(at), 1, run.stdout)
        self.assertGreater(len(lines), at[0] + 1, run.stdout)
        return lines[at[0]], lines[at[0] + 1].strip()

    def start_fake_slate(self) -> subprocess.Popen:
        # A process named SlateWindows.exe that stays up for the case.
        fake = self.t / "fake" / "SlateWindows.exe"
        fake.parent.mkdir()
        shutil.copyfile(Path(os.environ.get("SystemRoot", r"C:\Windows")) / "System32" / "PING.EXE", fake)
        running = subprocess.Popen([str(fake), "-n", "120", "127.0.0.1"], stdout=subprocess.DEVNULL)
        self.addCleanup(lambda: subprocess.run(["taskkill", "/PID", str(running.pid), "/F"], capture_output=True))
        return running

    def test_two_vaults_arrive_separately_and_in_order(self) -> None:
        run = self.launch("-Vault", f"{self.v1}|{self.v2}", "-Seed", "-Exe", sys.executable)
        self.assertEqual(run.returncode, 0, run.stdout + run.stderr)
        launched = self.launched()
        self.assertEqual(launched["argv"], [str(self.v1)])
        self.assertEqual(launched["root"], self.printed_root(run))
        recents = launched["recents"]
        self.assertEqual([entry["path"] for entry in recents], [str(self.v1), str(self.v2)])
        self.assertEqual([entry["displayName"] for entry in recents], ["Notes", "Notes"])
        self.assertGreater(recents[0]["lastOpenedMs"], recents[1]["lastOpenedMs"])
        self.assertFalse(Path(launched["root"]).exists(), "a fresh root without -Keep outlived the launch")

    def test_one_vault_seeds_one_entry_and_opens_it(self) -> None:
        run = self.launch("-Vault", str(self.v1), "-Seed", "-Exe", sys.executable)
        self.assertEqual(run.returncode, 0, run.stdout + run.stderr)
        launched = self.launched()
        self.assertIsInstance(launched["recents"], list)
        self.assertEqual([entry["path"] for entry in launched["recents"]], [str(self.v1)])
        self.assertEqual(launched["argv"], [str(self.v1)])

    def test_a_fresh_root_sits_in_a_folder_of_its_own_below_temp(self) -> None:
        # The app flushes its root's parent and runs with no hot-exit store
        # when that flush is refused, as Windows refuses it on TEMP itself
        # (#1995). The case's TEMP is a scratch folder whose flush succeeds,
        # so the parent's place is the fact here and the flush its guard.
        run = self.launch("-Vault", str(self.v1), "-Seed", "-Exe", sys.executable)
        self.assertEqual(run.returncode, 0, run.stdout + run.stderr)
        launched = self.launched()
        root = Path(launched["root"])
        self.assertEqual(root.parent, self.t / "slate-field-pass")
        self.assertEqual(launched["parent_flush"], "ok")
        self.assertIsNone(launched["instance"])
        self.assertFalse(root.exists(), "a fresh root without -Keep outlived the launch")
        self.assertTrue(root.parent.is_dir(), "the launcher's folder below TEMP went with the root")

    def test_a_store_holding_a_note_keeps_its_fresh_root_and_the_printed_line_opens_it(self) -> None:
        # Closing Slate keeps unsaved notes in the hot-exit store without
        # asking, so a fresh root may hold their only copy.
        run = self.launch("-Vault", str(self.v1), "-Seed", "-Exe", sys.executable, store="entry")
        self.assertEqual(run.returncode, 0, run.stdout + run.stderr)
        root = Path(self.printed_root(run))
        entry = root / "hot-exit" / "v1" / "vaults" / ("0" * 64) / "entries" / "tab-1.json"
        self.assertTrue(entry.is_file(), "a root holding an unsaved note went without -Keep")
        notice, again = self.kept(run)
        self.assertIn(str(root), notice)
        self.assertTrue(again.startswith("pwsh -NoProfile -File "), again)
        (self.t / "launched.json").unlink()
        reopened = subprocess.run(
            [PWSH, "-NoProfile", "-Command", again],
            capture_output=True, text=True, env=self.environment(), timeout=180)
        self.assertEqual(reopened.returncode, 0, reopened.stdout + reopened.stderr)
        launched = self.launched()
        self.assertEqual(launched["root"], str(root))
        self.assertEqual(launched["argv"], [str(self.v1)])
        self.assertTrue(entry.is_file(), "the reopened root lost its note")

    def test_a_store_holding_only_bookkeeping_lets_its_fresh_root_go(self) -> None:
        # Locks, an epoch and empty claims and entries folders hold no note.
        run = self.launch("-Vault", str(self.v1), "-Seed", "-Exe", sys.executable, store="empty")
        self.assertEqual(run.returncode, 0, run.stdout + run.stderr)
        root = Path(self.printed_root(run))
        self.assertFalse(root.exists(), "a root whose store holds no note outlived the launch")
        self.assertNotIn("Kept ", run.stdout)
        self.assertTrue(root.parent.is_dir(), "the launcher's folder below TEMP went with the root")

    def test_a_store_the_check_cannot_read_keeps_its_fresh_root(self) -> None:
        run = self.launch("-Vault", str(self.v1), "-Seed", "-Exe", sys.executable, store="unreadable")
        root = Path(self.printed_root(run))
        # Cleanups run last-in-first-out: the deny goes before the folder.
        self.addCleanup(
            subprocess.run, ["icacls", str(root / "hot-exit"), "/remove:d", "*S-1-1-0"], capture_output=True)
        self.assertEqual(run.returncode, 0, run.stdout + run.stderr)
        notice, again = self.kept(run)
        self.assertIn(str(root), notice)
        self.assertIn(f"-Root '{root}'", again)
        self.assertTrue((root / "hot-exit").is_dir(), "a store the check could not read went")

    def test_a_bad_vault_list_exits_2_and_starts_nothing(self) -> None:
        nine = []
        for index in range(9):
            folder = self.t / "nine" / f"v{index}"
            folder.mkdir(parents=True)
            nine.append(str(folder))
        cases = {
            "empty": ["-Vault", ""],
            "doubled separator": ["-Vault", f"{self.v1}||{self.v2}"],
            "trailing separator": ["-Vault", f"{self.v1}|"],
            "leading separator": ["-Vault", f"|{self.v1}"],
            "white-space entry": ["-Vault", f"{self.v1}| "],
            "relative entry": ["-Vault", f"{self.v1}|Notes"],
            "missing folder": ["-Vault", f"{self.v1}|{self.t / 'missing'}"],
            "one folder twice": ["-Vault", f"{self.v1}|{str(self.v1).upper()}\\"],
            "nine folders": ["-Vault", "|".join(nine)],
            "-Seed alone": [],
        }
        for name, tokens in cases.items():
            with self.subTest(name):
                run = self.launch(*tokens, "-Seed", "-Exe", sys.executable)
                self.assertEqual(run.returncode, 2, run.stdout + run.stderr)
                self.assertIn("launch-for-field-pass:", run.stderr)
                self.assertFalse((self.t / "launched.json").exists())
                self.assertEqual(self.roots(), [])

    def test_the_array_spelling_fails_before_anything_runs(self) -> None:
        # What PowerShell's `-Vault $v1,$v2` hands a native pwsh: two tokens.
        run = self.launch("-Vault", str(self.v1), str(self.v2), "-Seed", "-Exe", sys.executable)
        self.assertNotEqual(run.returncode, 0, run.stdout + run.stderr)
        self.assertIn("positional parameter", run.stderr)
        self.assertFalse((self.t / "launched.json").exists())
        self.assertEqual(self.roots(), [])
        self.assertFalse((self.v2 / "recent-vaults.json").exists())

    def test_an_open_slate_refuses_the_launch(self) -> None:
        # Slate runs one instance per user: a launch while one is open would
        # hand its vault to it, on the developer's own device state.
        running = self.start_fake_slate()
        run = self.launch("-Vault", str(self.v1), "-Seed", "-Exe", str(self.t / "fake" / "SlateWindows.exe"))
        self.assertEqual(run.returncode, 2, run.stdout + run.stderr)
        self.assertIn("close Slate first", run.stderr)
        self.assertIn("-SecondInstance", run.stderr)
        self.assertIn(str(running.pid), run.stderr)
        self.assertEqual(self.roots(), [])

    def test_a_second_instance_starts_beside_an_open_slate_with_an_identity_of_its_own(self) -> None:
        # A two-session pass: window A is open on the vault, and window B
        # starts on the same vault with its own root and instance identity,
        # never the calling window's, which may be A's.
        self.start_fake_slate()
        identities = []
        for _ in range(2):
            run = self.launch(
                "-Vault", str(self.v1), "-Seed", "-Exe", sys.executable, "-SecondInstance",
                caller_instance="window-a")
            self.assertEqual(run.returncode, 0, run.stdout + run.stderr)
            launched = self.launched()
            self.assertEqual(launched["argv"], [str(self.v1)])
            self.assertEqual(launched["root"], self.printed_root(run))
            self.assertEqual(Path(launched["root"]).parent, self.t / "slate-field-pass")
            identities.append(launched["instance"])
        for identity in identities:
            self.assertTrue(identity and identity.startswith("field-pass-"), identity)
        self.assertNotEqual(identities[0], identities[1])

    def test_a_missing_app_exits_2_and_makes_no_root(self) -> None:
        run = self.launch("-Vault", str(self.v1), "-Seed", "-Exe", str(self.t / "missing" / "SlateWindows.exe"))
        self.assertEqual(run.returncode, 2, run.stdout + run.stderr)
        self.assertIn("does not exist", run.stderr)
        self.assertEqual(self.roots(), [])

    def test_the_profile_is_never_a_root(self) -> None:
        # Refused whether or not the folder exists (CI's runners have none).
        # No -Seed: were the check missing, the launch would write nothing there.
        profile = Path(os.environ["LOCALAPPDATA"]) / "Slate"
        for root in (profile, Path(str(profile) + "\\"), profile / "logs"):
            with self.subTest(str(root)):
                run = self.launch("-Vault", str(self.v1), "-Root", str(root), "-Exe", sys.executable)
                self.assertEqual(run.returncode, 2, run.stdout + run.stderr)
                self.assertIn("your own device state", run.stderr)
                self.assertFalse((self.t / "launched.json").exists())

    def test_a_reused_root_is_kept_and_read_again(self) -> None:
        root = self.t / "kept-root"
        root.mkdir()
        run = self.launch("-Vault", str(self.v1), "-Seed", "-Root", str(root), "-Exe", sys.executable)
        self.assertEqual(run.returncode, 0, run.stdout + run.stderr)
        self.assertTrue(root.is_dir(), "a reused root was deleted")
        again = self.launch("-Vault", str(self.v1), "-Root", str(root), "-Exe", sys.executable)
        self.assertEqual(again.returncode, 0, again.stdout + again.stderr)
        self.assertEqual([entry["path"] for entry in self.launched()["recents"]], [str(self.v1)])
        (root / "stray.txt").write_text("x", encoding="utf-8")
        refused = self.launch("-Vault", str(self.v1), "-Root", str(root), "-Exe", sys.executable)
        self.assertEqual(refused.returncode, 2, refused.stdout + refused.stderr)


if __name__ == "__main__":
    unittest.main()
