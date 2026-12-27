# Copyright (C) 2026 Cory Joseph
# SPDX-License-Identifier: AGPL-3.0-or-later

"""Facts for scripts/windows/wer-dumps.ps1 (#1826, #1903).

Each case runs the script as the app job and the model shards do, through
`pwsh -NoProfile -File`, against a key root of its own under
HKCU\\Software\\SlateTests (in place of HKLM's LocalDumps) and folders of its
own. A deny entry for Everyone stands in for a limited runner that cannot
write HKLM. Every case removes its keys, its deny entries and its folders,
whether it passed or not. The app job runs these on Windows in its
device-state step, as the user the script runs as there.
"""

import calendar
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import time
import unittest
import uuid

SCRIPT = Path(__file__).resolve().parent.parent / "windows" / "wer-dumps.ps1"
PWSH = shutil.which("pwsh")
RUNNABLE = sys.platform == "win32" and PWSH is not None
if not RUNNABLE and os.environ.get("SLATE_REQUIRE_DEVICE_STATE_SCRIPT_TESTS") == "1":
    raise RuntimeError("CI runs these facts on Windows with PowerShell 7; this runner has neither.")
if RUNNABLE:
    import winreg

EXECUTABLES = ("SlateWindows.Tests.exe", "testhost.exe", "dotnet.exe")
TESTS_KEY = r"Software\SlateTests"
ROOT_KEY = TESTS_KEY + r"\wer-dumps"


def pwsh(script: str) -> None:
    """Runs a PowerShell 7 script from a file of its own, and fails on a non-zero exit."""
    handle, path = tempfile.mkstemp(prefix="wer-dumps-helper-", suffix=".ps1")
    try:
        with os.fdopen(handle, "w", encoding="utf-8") as file:
            file.write(script)
        done = subprocess.run([PWSH, "-NoProfile", "-NonInteractive", "-File", path],
                              capture_output=True, text=True, timeout=120)
    finally:
        os.remove(path)
    if done.returncode != 0:
        raise AssertionError(f"pwsh exited {done.returncode}: {done.stdout}{done.stderr}")


def ps_quote(text: str) -> str:
    return "'" + text.replace("'", "''") + "'"


# A key's deny entries are changed through a handle opened for that alone:
# Set-Acl opens the key for writing, which the deny entry itself refuses.
ACL_FUNCTIONS = r"""
$ErrorActionPreference = 'Stop'
$hkcu = [Microsoft.Win32.Registry]::CurrentUser
function Open-ForAcl([string]$Sub) {
    $hkcu.OpenSubKey($Sub, [Microsoft.Win32.RegistryKeyPermissionCheck]::ReadWriteSubTree, [Security.AccessControl.RegistryRights]'ChangePermissions, ReadKey')
}
function Add-Deny([string]$Sub, [string]$Rights) {
    $key = Open-ForAcl $Sub
    try {
        $acl = $key.GetAccessControl()
        $everyone = [Security.Principal.SecurityIdentifier]::new('S-1-1-0')
        $acl.AddAccessRule([Security.AccessControl.RegistryAccessRule]::new($everyone, [Security.AccessControl.RegistryRights]$Rights, 'None', 'None', 'Deny'))
        $key.SetAccessControl($acl)
    } finally { $key.Dispose() }
}
function Clear-Deny([string]$Sub) {
    $key = Open-ForAcl $Sub
    if (-not $key) { return }
    try {
        $acl = $key.GetAccessControl()
        foreach ($rule in @($acl.GetAccessRules($true, $false, [Security.Principal.SecurityIdentifier]) | Where-Object { $_.AccessControlType -eq 'Deny' })) { [void]$acl.RemoveAccessRule($rule) }
        $key.SetAccessControl($acl)
        $names = $key.GetSubKeyNames()
    } finally { $key.Dispose() }
    foreach ($name in $names) { Clear-Deny "$Sub\$name" }
}
"""

# Deny Everyone a new key under the root and any change to a key there, then
# check that a write is refused and a read is not.
REFUSE_WRITES = r"""
Add-Deny $sub 'CreateSubKey'
$names = @($hkcu.OpenSubKey($sub).GetSubKeyNames())
foreach ($name in $names) { Add-Deny "$sub\$name" 'SetValue, CreateSubKey, Delete' }
$created = $false
try { $hkcu.CreateSubKey("$sub\probe-write").Dispose(); $created = $true } catch [System.UnauthorizedAccessException] { }
if ($created) { throw 'a new key under the root was not refused' }
foreach ($name in $names) {
    $read = $hkcu.OpenSubKey("$sub\$name")
    [void]$read.GetValueNames()
    $read.Dispose()
    $opened = $false
    try { $hkcu.OpenSubKey("$sub\$name", $true).Dispose(); $opened = $true } catch [System.Security.SecurityException], [System.UnauthorizedAccessException] { }
    if ($opened) { throw "a write to $name was not refused" }
}
"""

# Remove the case's tree, its deny entries first; the parents go once no
# other case holds a key under them.
REMOVE_KEYS = r"""
$probe = $hkcu.OpenSubKey($tree)
if ($probe) {
    $probe.Dispose()
    Clear-Deny $tree
    $hkcu.DeleteSubKeyTree($tree)
}
foreach ($parent in $parents) {
    $key = $hkcu.OpenSubKey($parent)
    if ($key) {
        $empty = $key.SubKeyCount -eq 0 -and $key.ValueCount -eq 0
        $key.Dispose()
        if ($empty) { $hkcu.DeleteSubKey($parent) }
    }
}
"""


@unittest.skipUnless(RUNNABLE, "the script is a Windows PowerShell 7 script")
class WerDumpsTests(unittest.TestCase):
    def setUp(self) -> None:
        self.t = Path(tempfile.mkdtemp(prefix="wer-dumps-")).resolve()
        self.addCleanup(self.remove_folders)
        self.results = self.t / "slate-app-results"
        self.case_key = rf"{ROOT_KEY}\{uuid.uuid4().hex}"
        self.dumps_key = self.case_key + r"\LocalDumps"
        self.key_root = "HKCU:\\" + self.dumps_key
        self.addCleanup(self.remove_keys)
        winreg.CreateKey(winreg.HKEY_CURRENT_USER, self.dumps_key).Close()
        self.denied_folders: list = []

    # Cleanup, which runs whatever the case did.
    def remove_keys(self) -> None:
        pwsh(ACL_FUNCTIONS + f"$tree = {ps_quote(self.case_key)}\n$parents = {ps_quote(ROOT_KEY)}, {ps_quote(TESTS_KEY)}\n" + REMOVE_KEYS)

    def remove_folders(self) -> None:
        for folder in self.denied_folders:
            subprocess.run(["icacls", str(folder), "/reset"], capture_output=True)
        shutil.rmtree(self.t, ignore_errors=True)

    # The registry, as the image or the job would leave it.
    def write_key(self, exe: str, folder: Path, dump_type: int = 2, dump_count: int = 4, folder_kind: int = None, type_kind: int = None) -> None:
        folder_kind = winreg.REG_EXPAND_SZ if folder_kind is None else folder_kind
        type_kind = winreg.REG_DWORD if type_kind is None else type_kind
        with winreg.CreateKey(winreg.HKEY_CURRENT_USER, rf"{self.dumps_key}\{exe}") as key:
            winreg.SetValueEx(key, "DumpFolder", 0, folder_kind, str(folder))
            winreg.SetValueEx(key, "DumpType", 0, type_kind, dump_type if type_kind == winreg.REG_DWORD else str(dump_type))
            winreg.SetValueEx(key, "DumpCount", 0, winreg.REG_DWORD, dump_count)

    def write_key_root_empty(self) -> None:
        """No key under the root, as on a runner nothing armed."""
        for exe in EXECUTABLES:
            try:
                winreg.DeleteKey(winreg.HKEY_CURRENT_USER, rf"{self.dumps_key}\{exe}")
            except FileNotFoundError:
                pass

    def read_key(self, exe: str) -> dict:
        try:
            key = winreg.OpenKey(winreg.HKEY_CURRENT_USER, rf"{self.dumps_key}\{exe}")
        except FileNotFoundError:
            return {}
        with key:
            values = {}
            for name in ("DumpFolder", "DumpType", "DumpCount"):
                try:
                    values[name] = winreg.QueryValueEx(key, name)
                except FileNotFoundError:
                    pass
            return values

    def refuse_writes(self) -> None:
        """Deny Everyone the writes a limited runner cannot make: a new key under
        the root, and any change to a key there (reads stay allowed)."""
        pwsh(ACL_FUNCTIONS + f"$sub = {ps_quote(self.dumps_key)}\n" + REFUSE_WRITES)

    def deny_write(self, folder: Path) -> None:
        self.denied_folders.append(folder)
        # Everyone, so no account name is resolved; the cleanup resets the folder. Adding a
        # file or a folder only: icacls's W also denies SYNCHRONIZE, which listing needs.
        done = subprocess.run(["icacls", str(folder), "/deny", "*S-1-1-0:(WD,AD)"],
                              capture_output=True, text=True)
        self.assertEqual(done.returncode, 0, done.stdout + done.stderr)

    def folder(self, name: str) -> Path:
        path = self.t / name
        path.mkdir()
        return path

    def stamp(self, started: float, before: list = (), ended: bool = True) -> Path:
        """The start of the test window and what ran before it (None: no record), as the arm step records them,
        after the step before it ended the build servers (unless ended is False)."""
        if before is not None:
            self.record().write_text("".join(line + "\n" for line in before), encoding="utf-8")
        if ended:
            self.servers_ended()
        path = Path(str(self.results) + ".wer-armed-at")
        path.write_text(time.strftime("%Y-%m-%dT%H:%M:%S.0000000Z", time.gmtime(started)), encoding="utf-8")
        return path

    def staging(self) -> Path:
        """Where the arm points WER when it can write the keys, outside the uploaded results."""
        return Path(str(self.results) + ".wer-staging")

    def record(self) -> Path:
        """Where the arm step records the test processes running and the dumps there when the window opened."""
        return Path(str(self.results) + ".wer-armed-before")

    def dump(self, folder: Path, name: str, size: int, written: float = None) -> Path:
        path = folder / name
        path.write_bytes(b"\0" * size)
        if written is not None:
            os.utime(path, (written, written))
        return path

    def run_script(self, action: str, path: str = None, extra: tuple = ()) -> list:
        env = None
        if path is not None:
            env = dict(os.environ)
            env["PATH"] = path
        done = subprocess.run([PWSH, "-NoProfile", "-File", str(SCRIPT), "-Action", action, "-Results", str(self.results),
                               "-KeyRoot", self.key_root, *extra], capture_output=True, text=True, timeout=120, env=env)
        self.assertEqual(done.returncode, 0, done.stdout + done.stderr)
        self.assertEqual(done.stderr, "", done.stderr)
        return done.stdout.splitlines()

    def marker(self) -> Path:
        """Where the step before the arm records why the build servers may not all have ended."""
        return Path(str(self.results) + ".build-servers-left")

    def ended(self) -> Path:
        """Where the step before the arm records that every build server ended: the proof the arm and the collect
        require."""
        return Path(str(self.results) + ".build-servers-ended")

    def servers_ended(self) -> None:
        self.ended().write_text("dotnet build-server shutdown exited 0", encoding="utf-8")

    def stub_dotnet(self, exit_code: int, sleep_seconds: int = 0) -> str:
        """A PATH whose first dotnet is a stub that records its arguments, says a line on each stream, waits
        sleep_seconds and exits exit_code, in place of the real one: these facts never end a build server this
        machine is running."""
        folder = self.t / "stub-bin"
        folder.mkdir()
        self.dotnet_args = self.t / "dotnet-args.txt"
        wait = f"ping -n {sleep_seconds + 1} 127.0.0.1 >nul\r\n" if sleep_seconds else ""
        (folder / "dotnet.cmd").write_text(
            "@echo off\r\n"
            f'echo %*>"{self.dotnet_args}"\r\n'
            "echo the stub's build servers\r\n"
            "1>&2 echo a server refused\r\n"
            f"{wait}"
            f"exit /b {exit_code}\r\n", encoding="ascii")
        return str(folder) + os.pathsep + os.environ["PATH"]

    def deny_list(self, folder: Path) -> None:
        self.denied_folders.append(folder)
        # Listing only; the cleanup resets the folder.
        done = subprocess.run(["icacls", str(folder), "/deny", "*S-1-1-0:(RD)"], capture_output=True, text=True)
        self.assertEqual(done.returncode, 0, done.stdout + done.stderr)

    def warnings(self, lines: list) -> list:
        return [line for line in lines if line.startswith("::warning::")]

    # Arm.
    def test_arm_writes_the_three_keys_where_it_can(self) -> None:
        self.servers_ended()
        before = time.time()
        lines = self.run_script("Arm")
        self.assertEqual(self.warnings(lines), [], lines)
        for exe in EXECUTABLES:
            self.assertIn(f"WER dumps armed for {exe} into {self.staging()}", lines)
            self.assertEqual(self.read_key(exe), {
                "DumpFolder": (str(self.staging()), winreg.REG_EXPAND_SZ),
                "DumpType": (2, winreg.REG_DWORD),
                "DumpCount": (4, winreg.REG_DWORD)}, exe)
        self.assertTrue(self.results.is_dir())
        self.assertTrue(self.staging().is_dir())
        stamp = Path(str(self.results) + ".wer-armed-at").read_text(encoding="utf-8")
        self.assertRegex(stamp, r"^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d\.\d{7}Z$")
        started = calendar.timegm(time.strptime(stamp[:19], "%Y-%m-%dT%H:%M:%S"))
        self.assertTrue(int(before) - 1 <= started <= time.time() + 1, (stamp, before))

    def test_a_dump_whose_process_ran_before_the_window_stays_out_of_the_results_where_the_arm_writes_the_keys(self) -> None:
        # Namespace's path (an administrator writes the keys). WER writes where the arm's keys say; a dump there of a
        # process that was running at the arm must not reach the uploaded results, and one from the window must.
        self.servers_ended()
        self.run_script("Arm")
        with self.record().open("a", encoding="utf-8") as record:
            record.write("running dotnet.exe.31\n")
        wer = Path(self.read_key("dotnet.exe")["DumpFolder"][0])
        early = self.dump(wer, "dotnet.exe.31.dmp", 3)
        self.dump(wer, "SlateWindows.Tests.exe.4242.dmp", 11)
        lines = self.run_script("Collect")
        self.assertEqual(sorted(p.name for p in self.results.iterdir()), ["SlateWindows.Tests.exe.4242.dmp"], lines)
        self.assertTrue(early.exists())
        self.assertNotEqual(wer, self.results)
        self.assertIn(f"left dotnet.exe.31.dmp in {wer}: its process was running when the test window began", lines)
        self.assertEqual(self.warnings(lines), [], lines)

    def test_arm_reads_back_a_full_dump_the_image_armed_and_warns_for_the_rest(self) -> None:
        image = self.folder("slate-dumps")
        self.write_key("SlateWindows.Tests.exe", image)
        self.write_key("testhost.exe", image, dump_type=1)
        # dotnet.exe: no key.
        self.refuse_writes()
        self.servers_ended()
        lines = self.run_script("Arm")
        armed = [line for line in lines if line.startswith("WER dumps armed")]
        self.assertEqual(len(armed), 1, lines)
        self.assertTrue(armed[0].startswith(f"WER dumps armed by the image for SlateWindows.Tests.exe into {image} (this runner cannot write HKLM: "), armed)
        warned = self.warnings(lines)
        self.assertEqual(len(warned), 2, lines)
        self.assertTrue(warned[0].startswith("::warning::WER dumps are not armed for testhost.exe: this runner cannot write HKLM ("), warned)
        self.assertTrue(warned[1].startswith("::warning::WER dumps are not armed for dotnet.exe: "), warned)
        self.assertTrue(all(line.endswith("(#1903)") for line in warned), warned)
        # Nothing was written: the keys are as the image left them, and the write check left nothing.
        self.assertEqual(self.read_key("testhost.exe")["DumpType"], (1, winreg.REG_DWORD))
        self.assertEqual(self.read_key("dotnet.exe"), {})
        self.assertEqual(list(image.iterdir()), [])

    def test_arm_warns_for_a_full_dump_into_a_folder_this_runner_cannot_write(self) -> None:
        image = self.folder("slate-dumps")
        for exe in EXECUTABLES:
            self.write_key(exe, image)
        self.deny_write(image)
        self.refuse_writes()
        self.servers_ended()
        lines = self.run_script("Arm")
        warned = self.warnings(lines)
        self.assertEqual(len(warned), 3, lines)
        for exe, line in zip(EXECUTABLES, warned):
            self.assertTrue(line.startswith(f"::warning::WER dumps are not armed for {exe}: "), line)
            self.assertIn(f"{image} refused a write", line)
        self.assertFalse([line for line in lines if line.startswith("WER dumps armed")], lines)
        self.assertEqual(list(image.iterdir()), [])

    def test_arm_warns_for_an_image_key_whose_values_have_the_wrong_kinds(self) -> None:
        # WER reads DumpType as a DWORD and DumpFolder as an expandable string; a string "2" or a plain-string folder
        # is not a key WER honours, whatever its text says.
        image = self.folder("slate-dumps")
        self.write_key("SlateWindows.Tests.exe", image, type_kind=winreg.REG_SZ)
        self.write_key("testhost.exe", image, folder_kind=winreg.REG_SZ)
        self.write_key("dotnet.exe", image)
        self.refuse_writes()
        self.servers_ended()
        lines = self.run_script("Arm")
        armed = [line for line in lines if line.startswith("WER dumps armed")]
        self.assertEqual(len(armed), 1, lines)
        self.assertTrue(armed[0].startswith(f"WER dumps armed by the image for dotnet.exe into {image} "), armed)
        warned = self.warnings(lines)
        self.assertEqual(len(warned), 2, lines)
        self.assertTrue(warned[0].startswith("::warning::WER dumps are not armed for SlateWindows.Tests.exe: "), warned)
        self.assertTrue(warned[1].startswith("::warning::WER dumps are not armed for testhost.exe: "), warned)

    def test_arm_warns_for_a_full_dump_into_a_missing_folder(self) -> None:
        for exe in EXECUTABLES:
            self.write_key(exe, self.t / "no-such-folder")
        self.refuse_writes()
        self.servers_ended()
        lines = self.run_script("Arm")
        self.assertEqual(len(self.warnings(lines)), 3, lines)
        self.assertFalse(Path(self.t / "no-such-folder").exists())

    def test_arm_reads_back_each_key_when_one_read_back_fails(self) -> None:
        # A folder longer than any Windows path makes the read-back's folder test throw: that key is warned of,
        # and the keys after it are still read back (the merge judge's N2).
        image = self.folder("slate-dumps")
        self.write_key("SlateWindows.Tests.exe", image)
        self.write_key("testhost.exe", "C:\\" + "x" * 40000)
        self.write_key("dotnet.exe", image)
        self.refuse_writes()
        self.servers_ended()
        lines = self.run_script("Arm")
        armed = sorted(line.split(" into ")[0] for line in lines if line.startswith("WER dumps armed"))
        self.assertEqual(armed, ["WER dumps armed by the image for SlateWindows.Tests.exe",
                                 "WER dumps armed by the image for dotnet.exe"], lines)
        warned = self.warnings(lines)
        self.assertEqual(len(warned), 1, lines)
        self.assertTrue(warned[0].startswith("::warning::WER dumps are not armed for testhost.exe: "), warned)
        self.assertIn("its key could not be read back", warned[0])

    def test_arm_writes_no_key_when_the_build_servers_did_not_end(self) -> None:
        # A build server that lived on into the test window would be dumped there, where the job uploads it: so the
        # arm writes no key, and says so once (the merge judge's M1).
        self.marker().write_text("dotnet build-server shutdown exited 1", encoding="utf-8")
        lines = self.run_script("Arm")
        for exe in EXECUTABLES:
            self.assertEqual(self.read_key(exe), {}, exe)
        self.assertEqual(lines, ["::warning::WER dumps are not armed: the build servers did not all end before the "
                                 "test window (dotnet build-server shutdown exited 1), so this job writes no LocalDumps "
                                 "key and collects no dump (#1903)"])
        self.assertTrue(Path(str(self.results) + ".wer-armed-at").is_file())

    def test_arm_writes_no_key_when_the_step_before_recorded_no_end_of_the_build_servers(self) -> None:
        # The proof is positive: with neither marker (the step never ran, or stopped before it wrote anything) the
        # arm writes no key (#1955's D1).
        lines = self.run_script("Arm")
        for exe in EXECUTABLES:
            self.assertEqual(self.read_key(exe), {}, exe)
        self.assertEqual(lines, ["::warning::WER dumps are not armed: the build servers did not all end before the "
                                 "test window (the step before the arm did not record that they ended), so this job "
                                 "writes no LocalDumps key and collects no dump (#1903)"])

    def test_arm_writes_no_key_when_a_folder_stands_where_the_marker_goes(self) -> None:
        # #1955's D1: a folder at the marker's path makes its write fail, and a negative marker then never stands as
        # a file; the arm must still write no key.
        self.marker().mkdir()
        self.run_script("EndBuildServers", path=self.stub_dotnet(1))
        self.assertFalse(self.ended().exists())
        self.run_script("Arm")
        for exe in EXECUTABLES:
            self.assertEqual(self.read_key(exe), {}, exe)

    def test_arm_records_the_dumps_already_there_and_collect_leaves_them(self) -> None:
        # #1955's N6: a clock stepped back between a Build process's crash and the arm dates its dump inside the
        # window; the arm finds it there, so the collect leaves it.
        image = self.folder("slate-dumps")
        for exe in EXECUTABLES:
            self.write_key(exe, image)
        early = self.dump(image, "dotnet.exe.31.dmp", 3, written=time.time() + 3600)
        self.refuse_writes()
        self.servers_ended()
        self.run_script("Arm")
        self.dump(image, "SlateWindows.Tests.exe.4242.dmp", 11)
        lines = self.run_script("Collect")
        self.assertTrue(early.exists())
        self.assertIn(f"left dotnet.exe.31.dmp in {image}: it was there when the test window began", lines)
        self.assertIn(f"moved SlateWindows.Tests.exe.4242.dmp (11 bytes) from {image}", lines)
        self.assertEqual(self.warnings(lines), [], lines)
        recorded = self.record().read_text(encoding="utf-8").splitlines()
        self.assertIn(f"present {early}", recorded)
        for line in recorded:
            self.assertRegex(line, r"^(running (SlateWindows\.Tests|testhost|dotnet)\.exe\.\d+|present .+\.dmp)$")

    def test_arm_records_a_folder_it_cannot_list_and_collect_moves_nothing_from_it(self) -> None:
        # Without the arm's listing a dump there cannot be told from one written before the window.
        image = self.folder("slate-dumps")
        for exe in EXECUTABLES:
            self.write_key(exe, image)
        self.deny_list(image)
        # The premise: the deny entry holds for this account, administrator or not (no privilege bypasses it here).
        with self.assertRaises(PermissionError):
            os.listdir(image)
        self.refuse_writes()
        self.servers_ended()
        self.run_script("Arm")
        self.assertIn(f"unlisted {image}", self.record().read_text(encoding="utf-8").splitlines())
        done = subprocess.run(["icacls", str(image), "/reset"], capture_output=True, text=True)
        self.assertEqual(done.returncode, 0, done.stdout + done.stderr)
        kept = self.dump(image, "SlateWindows.Tests.exe.4242.dmp", 11)
        lines = self.run_script("Collect")
        self.assertTrue(kept.exists())
        self.assertEqual(self.warnings(lines), [
            f"::warning::the arm step could not list {image}, so no WER dump moves from it: 1 stays there"], lines)

    def collect_after_arming_over_a_dump_in_staging(self) -> None:
        """A staging folder an earlier run on this machine left, holding a dump dated after the arm (a clock stepped
        back): the arm records it, so the collect leaves it there and moves only the dump the window wrote."""
        staging = self.staging()
        staging.mkdir()
        early = self.dump(staging, "dotnet.exe.31.dmp", 3, written=time.time() + 3600)
        self.servers_ended()
        self.run_script("Arm")
        self.assertEqual(self.read_key("dotnet.exe")["DumpFolder"], (str(staging), winreg.REG_EXPAND_SZ))
        self.dump(staging, "SlateWindows.Tests.exe.4242.dmp", 11)
        lines = self.run_script("Collect")
        self.assertEqual(sorted(p.name for p in self.results.iterdir()), ["SlateWindows.Tests.exe.4242.dmp"], lines)
        self.assertTrue(early.exists())
        self.assertIn(f"left dotnet.exe.31.dmp in {staging}: it was there when the test window began", lines)
        self.assertEqual(self.warnings(lines), [], lines)
        self.assertIn(f"present {early}", self.record().read_text(encoding="utf-8").splitlines())

    def test_collect_leaves_a_dump_already_in_staging_where_the_keys_named_another_folder_at_the_arm(self) -> None:
        # The keys named the image's folder until the arm pointed them at staging.
        image = self.folder("slate-dumps")
        for exe in EXECUTABLES:
            self.write_key(exe, image)
        self.collect_after_arming_over_a_dump_in_staging()

    def test_collect_leaves_a_dump_already_in_staging_where_no_key_named_a_folder_at_the_arm(self) -> None:
        self.write_key_root_empty()
        self.collect_after_arming_over_a_dump_in_staging()

    def test_arm_records_a_staging_folder_it_cannot_list_and_collect_moves_nothing_from_it(self) -> None:
        # No key names staging until the arm writes them; the staging folder an earlier run left is listed anyway.
        staging = self.staging()
        staging.mkdir()
        self.deny_list(staging)
        with self.assertRaises(PermissionError):
            os.listdir(staging)
        self.servers_ended()
        lines = self.run_script("Arm")
        self.assertIn(f"WER dumps armed for dotnet.exe into {staging}", lines)
        self.assertIn(f"unlisted {staging}", self.record().read_text(encoding="utf-8").splitlines())
        done = subprocess.run(["icacls", str(staging), "/reset"], capture_output=True, text=True)
        self.assertEqual(done.returncode, 0, done.stdout + done.stderr)
        kept = self.dump(staging, "SlateWindows.Tests.exe.4242.dmp", 11)
        lines = self.run_script("Collect")
        self.assertTrue(kept.exists())
        self.assertEqual(self.warnings(lines), [
            f"::warning::the arm step could not list {staging}, so no WER dump moves from it: 1 stays there"], lines)

    def test_collect_moves_nothing_after_a_re_arm_that_stopped_while_writing_its_record(self) -> None:
        # A second arm over a finished one stops at its record, made read-only here. The first arm's record lacks the
        # dump written between the two arms, so the first arm's stamp must not stand over it.
        self.servers_ended()
        self.run_script("Arm")
        stamp = Path(str(self.results) + ".wer-armed-at")
        self.assertTrue(stamp.is_file())
        self.assertTrue(self.record().is_file())
        wer = Path(self.read_key("dotnet.exe")["DumpFolder"][0])
        between = self.dump(wer, "dotnet.exe.31.dmp", 3)
        os.chmod(self.record(), 0o444)
        self.addCleanup(os.chmod, self.record(), 0o666)
        # The premise: the record refuses a write, administrator or not (the read-only attribute binds every account).
        with self.assertRaises(PermissionError):
            open(self.record(), "a").close()
        lines = self.run_script("Arm")
        warned = self.warnings(lines)
        self.assertEqual(len(warned), 1, lines)
        self.assertTrue(warned[0].startswith("::warning::WER dumps: Arm stopped: "), warned)
        lines = self.run_script("Collect")
        self.assertEqual(list(self.results.iterdir()), [], lines)
        self.assertTrue(between.exists())
        self.assertFalse(stamp.exists())
        self.assertEqual(self.warnings(lines), [
            f"::warning::left dotnet.exe.31.dmp in {wer}: the arm step did not run, so the test window is unknown"], lines)

    def test_arm_stops_and_says_so_when_it_cannot_remove_an_earlier_stamp(self) -> None:
        # Python opens a file without delete sharing, so the earlier stamp cannot be removed while it is open; the arm
        # writes nothing after that, and says why.
        stamp = self.stamp(time.time() - 3600)
        with open(stamp, "rb"):
            # The premise: the open handle refuses a delete.
            with self.assertRaises(PermissionError):
                os.remove(stamp)
            lines = self.run_script("Arm")
        warned = self.warnings(lines)
        self.assertEqual(len(warned), 1, lines)
        self.assertTrue(warned[0].startswith(f"::warning::WER dumps: Arm stopped: the earlier stamp {stamp} could not be removed: "), warned)
        for exe in EXECUTABLES:
            self.assertEqual(self.read_key(exe), {}, exe)
        self.assertFalse(self.staging().exists())
        self.assertTrue(stamp.is_file())

    # End the build servers.
    def test_end_build_servers_ends_them_and_clears_an_earlier_marker(self) -> None:
        self.marker().write_text("an earlier run's", encoding="utf-8")
        lines = self.run_script("EndBuildServers", path=self.stub_dotnet(0))
        self.assertEqual(self.warnings(lines), [], lines)
        self.assertEqual(self.dotnet_args.read_text(encoding="ascii").strip(), "build-server shutdown")
        self.assertIn("the build servers ended before the test window", lines)
        self.assertFalse(self.marker().exists())
        self.assertEqual(self.ended().read_text(encoding="utf-8"), "dotnet build-server shutdown exited 0")

    def test_end_build_servers_warns_and_leaves_a_marker_when_a_server_does_not_end(self) -> None:
        # Measured on SDK 10.0.404: a server whose shutdown fails makes `dotnet build-server shutdown` exit 1.
        self.servers_ended()
        lines = self.run_script("EndBuildServers", path=self.stub_dotnet(1))
        self.assertIn("a server refused", lines)
        self.assertEqual(self.warnings(lines), [
            "::warning::the build servers did not all end before the test window (dotnet build-server shutdown exited "
            "1): this job arms no WER dump and collects none (#1903)"], lines)
        self.assertEqual(self.marker().read_text(encoding="utf-8").strip(), "dotnet build-server shutdown exited 1")
        # An earlier proof does not outlive a shutdown that did not end them.
        self.assertFalse(self.ended().exists())

    def test_end_build_servers_ends_a_shutdown_that_outlives_its_bound(self) -> None:
        # #1955's D2: a hung shutdown would hold the job to its time limit. The stub waits a minute; the step ends it
        # after two seconds, with the stub's own child, whose output pipe would otherwise hold this run open.
        started = time.monotonic()
        lines = self.run_script("EndBuildServers", path=self.stub_dotnet(0, sleep_seconds=60), extra=("-ShutdownSeconds", "2"))
        self.assertLess(time.monotonic() - started, 30, lines)
        self.assertIn("the stub's build servers", lines)
        self.assertEqual(self.warnings(lines), [
            "::warning::the build servers did not all end before the test window (dotnet build-server shutdown did not "
            "finish within 2 seconds): this job arms no WER dump and collects none (#1903)"], lines)
        self.assertEqual(self.marker().read_text(encoding="utf-8"), "dotnet build-server shutdown did not finish within 2 seconds")
        self.assertFalse(self.ended().exists())

    def test_end_build_servers_warns_and_leaves_a_marker_when_dotnet_cannot_run(self) -> None:
        nothing = self.folder("empty-bin")
        lines = self.run_script("EndBuildServers", path=str(nothing))
        warned = self.warnings(lines)
        self.assertEqual(len(warned), 1, lines)
        self.assertTrue(warned[0].startswith("::warning::the build servers did not all end before the test window "
                                             "(dotnet build-server shutdown did not run: "), warned)
        self.assertTrue(self.marker().read_text(encoding="utf-8").startswith("dotnet build-server shutdown did not run: "))

    # Collect.
    def test_collect_leaves_the_results_folder_alone(self) -> None:
        self.results.mkdir()
        for exe in EXECUTABLES:
            self.write_key(exe, self.results)
        self.stamp(time.time() - 60)
        held = self.dump(self.results, "SlateWindows.Tests.exe.4242.dmp", 7)
        lines = self.run_script("Collect")
        self.assertEqual(lines, [f"WER writes into the results folder ({self.results}): nothing to move"])
        self.assertTrue(held.exists())

    def test_collect_moves_the_dumps_written_in_the_test_window_and_nothing_else(self) -> None:
        image = self.folder("slate-dumps")
        for exe in EXECUTABLES:
            self.write_key(exe, image)
        self.stamp(time.time() - 60)
        self.dump(image, "SlateWindows.Tests.exe.4242.dmp", 11)
        self.dump(image, "testhost.exe.77.dmp", 13)
        note = self.dump(image, "notes.txt", 5)
        lines = self.run_script("Collect")
        self.assertEqual(self.warnings(lines), [], lines)
        self.assertIn(f"moved SlateWindows.Tests.exe.4242.dmp (11 bytes) from {image}", lines)
        self.assertIn(f"moved testhost.exe.77.dmp (13 bytes) from {image}", lines)
        self.assertEqual(sorted(p.name for p in self.results.iterdir()), ["SlateWindows.Tests.exe.4242.dmp", "testhost.exe.77.dmp"])
        self.assertEqual(list(image.iterdir()), [note])

    def test_collect_leaves_a_dump_written_before_the_test_window(self) -> None:
        # The lead's ruling: a Build process's dump is not published.
        image = self.folder("slate-dumps")
        for exe in EXECUTABLES:
            self.write_key(exe, image)
        started = time.time() - 60
        self.stamp(started)
        early = self.dump(image, "dotnet.exe.31.dmp", 3, written=started - 3600)
        self.dump(image, "SlateWindows.Tests.exe.4242.dmp", 11)
        lines = self.run_script("Collect")
        self.assertIn(f"moved SlateWindows.Tests.exe.4242.dmp (11 bytes) from {image}", lines)
        left = [line for line in lines if line.startswith("left dotnet.exe.31.dmp in ")]
        self.assertEqual(len(left), 1, lines)
        self.assertIn("before the test window began at", left[0])
        self.assertTrue(early.exists())
        self.assertEqual([p.name for p in self.results.iterdir()], ["SlateWindows.Tests.exe.4242.dmp"])

    def test_collect_moves_no_dump_when_the_build_servers_did_not_end(self) -> None:
        # The image's keys dump from boot on a home VM: a build server that lived on into the window could leave a
        # dump written in it, so none moves, and the warning names where they stay (the merge judge's M1).
        image = self.folder("slate-dumps")
        for exe in EXECUTABLES:
            self.write_key(exe, image)
        self.stamp(time.time() - 60)
        self.marker().write_text("dotnet build-server shutdown exited 1", encoding="utf-8")
        kept = self.dump(image, "SlateWindows.Tests.exe.4242.dmp", 11)
        lines = self.run_script("Collect")
        self.assertIn("the build servers did not all end before the test window (dotnet build-server shutdown exited 1): "
                      "this job moves no WER dump", lines)
        self.assertEqual(self.warnings(lines), [
            f"::warning::the build servers did not all end before the test window, so no WER dump moves from {image}: "
            "1 stays there (#1903)"], lines)
        self.assertTrue(kept.exists())
        self.assertFalse(self.results.exists() and any(self.results.iterdir()))

    def test_collect_moves_no_dump_when_the_step_before_recorded_no_end_of_the_build_servers(self) -> None:
        # #1955's D1: the proof is positive, so a window with no proof moves nothing.
        image = self.folder("slate-dumps")
        for exe in EXECUTABLES:
            self.write_key(exe, image)
        self.stamp(time.time() - 60, ended=False)
        kept = self.dump(image, "SlateWindows.Tests.exe.4242.dmp", 11)
        lines = self.run_script("Collect")
        self.assertEqual(self.warnings(lines), [
            f"::warning::the build servers did not all end before the test window, so no WER dump moves from {image}: "
            "1 stays there (#1903)"], lines)
        self.assertTrue(kept.exists())

    def test_collect_moves_nothing_when_the_arm_left_no_record(self) -> None:
        # The stamp without the arm's record of what was there: no dump is known to be from the window.
        image = self.folder("slate-dumps")
        for exe in EXECUTABLES:
            self.write_key(exe, image)
        self.stamp(time.time() - 60, before=None)
        kept = self.dump(image, "SlateWindows.Tests.exe.4242.dmp", 11)
        lines = self.run_script("Collect")
        self.assertIn(f"the arm step did not finish (no {self.record()}): no dump is known to be from the test window", lines)
        self.assertEqual(self.warnings(lines), [
            f"::warning::left SlateWindows.Tests.exe.4242.dmp in {image}: the arm step did not run, so the test window is unknown"], lines)
        self.assertTrue(kept.exists())

    def test_collect_leaves_a_dump_whose_process_was_running_when_the_window_began(self) -> None:
        # #1955's N6: a build server that lived on past the shutdown (a node it could not reach, or one whose dump
        # WER finished after the stamp) was running at the arm; WER names its dump by its pid.
        image = self.folder("slate-dumps")
        for exe in EXECUTABLES:
            self.write_key(exe, image)
        self.stamp(time.time() - 60, before=["running dotnet.exe.31"])
        early = self.dump(image, "dotnet.exe.31.dmp", 3)
        self.dump(image, "SlateWindows.Tests.exe.4242.dmp", 11)
        lines = self.run_script("Collect")
        self.assertTrue(early.exists())
        self.assertIn(f"left dotnet.exe.31.dmp in {image}: its process was running when the test window began", lines)
        self.assertEqual([p.name for p in self.results.iterdir()], ["SlateWindows.Tests.exe.4242.dmp"])
        self.assertEqual(self.warnings(lines), [], lines)

    def test_collect_warns_for_a_dump_whose_name_the_results_already_hold(self) -> None:
        # #1955's N4: the move refuses to replace a file, so both stay as they were.
        image = self.folder("slate-dumps")
        for exe in EXECUTABLES:
            self.write_key(exe, image)
        self.stamp(time.time() - 60)
        self.results.mkdir()
        held = self.dump(self.results, "SlateWindows.Tests.exe.4242.dmp", 3)
        kept = self.dump(image, "SlateWindows.Tests.exe.4242.dmp", 11)
        lines = self.run_script("Collect")
        warned = self.warnings(lines)
        self.assertEqual(len(warned), 1, lines)
        self.assertTrue(warned[0].startswith(f"::warning::cannot move {kept} into the results: "), warned)
        self.assertEqual(kept.stat().st_size, 11)
        self.assertEqual(held.stat().st_size, 3)

    def test_collect_leaves_a_dmpx_file_alone(self) -> None:
        # #1955's N4: the filter's 8.3 matching can take a .dmpx; the extension test does not.
        image = self.folder("slate-dumps")
        for exe in EXECUTABLES:
            self.write_key(exe, image)
        self.stamp(time.time() - 60)
        other = self.dump(image, "SlateWindows.Tests.exe.4242.dmpx", 5)
        lines = self.run_script("Collect")
        self.assertEqual(lines, [f"no WER dump in {image}"])
        self.assertTrue(other.exists())
        self.assertFalse(self.results.exists())

    def test_collect_compares_the_window_in_utc(self) -> None:
        # #1955's N4: the window is a UTC time, and so is the dump's last write. A dump a minute inside the window
        # (west of UTC) or a minute before it (east) lies on the other side of it in local time.
        started = time.time() - 3600
        offset = time.localtime(started).tm_gmtoff
        if offset == 0:
            self.skipTest("this machine keeps UTC, where a local time and a UTC time agree")
        image = self.folder("slate-dumps")
        for exe in EXECUTABLES:
            self.write_key(exe, image)
        self.stamp(started)
        dump = self.dump(image, "SlateWindows.Tests.exe.4242.dmp", 11, written=started + 60 if offset < 0 else started - 60)
        lines = self.run_script("Collect")
        if offset < 0:
            self.assertIn(f"moved SlateWindows.Tests.exe.4242.dmp (11 bytes) from {image}", lines)
        else:
            self.assertTrue(dump.exists())
            self.assertTrue([line for line in lines if line.startswith("left SlateWindows.Tests.exe.4242.dmp in ")
                             and "before the test window began at" in line], lines)

    def test_collect_warns_for_each_dump_it_leaves_when_the_arm_did_not_run(self) -> None:
        image = self.folder("slate-dumps")
        for exe in EXECUTABLES:
            self.write_key(exe, image)
        kept = self.dump(image, "SlateWindows.Tests.exe.4242.dmp", 11)
        lines = self.run_script("Collect")
        warned = self.warnings(lines)
        self.assertEqual(warned, [f"::warning::left SlateWindows.Tests.exe.4242.dmp in {image}: the arm step did not run, so the test window is unknown"], lines)
        self.assertTrue(kept.exists())

    def test_collect_says_nothing_alarming_when_the_arm_did_not_run_and_nothing_was_dumped(self) -> None:
        # A run that ended before the arm step (a red Build, a stale ledger, a cancel) has nothing to report.
        image = self.folder("slate-dumps")
        for exe in EXECUTABLES:
            self.write_key(exe, image)
        lines = self.run_script("Collect")
        self.assertEqual(self.warnings(lines), [], lines)
        self.assertIn(f"no WER dump in {image}", lines)
        self.write_key_root_empty()
        lines = self.run_script("Collect")
        self.assertEqual(self.warnings(lines), [], lines)
        self.assertIn("no WER LocalDumps key names a folder: nothing to collect", lines)

    def test_collect_says_only_informational_lines_for_a_bad_folder_when_the_arm_did_not_run(self) -> None:
        # Without the arm's stamp only a dump left behind is warned of: a key naming a missing folder or a file is
        # reported, not warned.
        self.write_key("SlateWindows.Tests.exe", self.t / "no-such-folder")
        self.write_key("testhost.exe", self.dump(self.t, "a-file", 1))
        lines = self.run_script("Collect")
        self.assertEqual(self.warnings(lines), [], lines)
        self.assertIn(f"WER LocalDumps names {self.t / 'no-such-folder'}, which is not a folder: no dump can be collected from it", lines)

    def test_collect_encodes_a_warning_as_github_decodes_it(self) -> None:
        # A percent sign or a line break in a workflow command's data is %25, %0D or %0A.
        not_a_folder = self.dump(self.t, "100%-full", 1)
        for exe in EXECUTABLES:
            self.write_key(exe, not_a_folder)
        self.stamp(time.time() - 60)
        lines = self.run_script("Collect")
        encoded = str(not_a_folder).replace("%", "%25")
        self.assertEqual(lines, [f"::warning::WER LocalDumps names {encoded}, which is not a folder: no dump can be collected from it"])

    def test_collect_moves_each_dump_once_when_the_keys_share_a_folder(self) -> None:
        image = self.folder("slate-dumps")
        for exe in EXECUTABLES:
            self.write_key(exe, image)
        self.stamp(time.time() - 60)
        self.dump(image, "SlateWindows.Tests.exe.1.dmp", 2)
        self.dump(image, "SlateWindows.Tests.exe.2.dmp", 2)
        lines = self.run_script("Collect")
        # One pass over the one folder: two moves, and nothing else said about it.
        self.assertEqual(sorted(lines), sorted([f"moved SlateWindows.Tests.exe.1.dmp (2 bytes) from {image}",
                                                f"moved SlateWindows.Tests.exe.2.dmp (2 bytes) from {image}"]))

    def test_collect_says_so_when_no_key_names_a_folder(self) -> None:
        self.stamp(time.time() - 60)
        self.assertEqual(self.run_script("Collect"), ["no WER LocalDumps key names a folder: nothing to collect"])

    def test_collect_warns_for_a_key_that_names_a_file(self) -> None:
        not_a_folder = self.dump(self.t, "slate-dumps", 1)
        for exe in EXECUTABLES:
            self.write_key(exe, not_a_folder)
        self.stamp(time.time() - 60)
        lines = self.run_script("Collect")
        self.assertEqual(lines, [f"::warning::WER LocalDumps names {not_a_folder}, which is not a folder: no dump can be collected from it"])
        self.assertTrue(not_a_folder.is_file())

    def test_collect_warns_for_a_dump_it_cannot_move_and_moves_the_rest(self) -> None:
        image = self.folder("slate-dumps")
        for exe in EXECUTABLES:
            self.write_key(exe, image)
        self.stamp(time.time() - 60)
        held = self.dump(image, "SlateWindows.Tests.exe.1.dmp", 2)
        self.dump(image, "SlateWindows.Tests.exe.2.dmp", 2)
        # Python opens a file without delete sharing, so it cannot be moved while open.
        with open(held, "rb"):
            lines = self.run_script("Collect")
        warned = self.warnings(lines)
        self.assertEqual(len(warned), 1, lines)
        self.assertTrue(warned[0].startswith(f"::warning::cannot move {held} into the results: "), warned)
        self.assertIn(f"moved SlateWindows.Tests.exe.2.dmp (2 bytes) from {image}", lines)
        self.assertTrue(held.exists())

    # Either action.
    def test_arm_warns_when_it_cannot_make_the_results_folder_and_collect_needs_it_only_for_a_dump(self) -> None:
        # A file where the results folder's parent should be: the folder cannot be made. Arm needs it and says so;
        # Collect, which never armed here and has no dump, has nothing to warn of.
        blocker = self.dump(self.t, "blocker", 1)
        self.results = blocker / "slate-app-results"
        lines = self.run_script("Arm")
        self.assertEqual(len(lines), 1, lines)
        self.assertTrue(lines[0].startswith("::warning::WER dumps: Arm stopped: "), lines)
        lines = self.run_script("Collect")
        self.assertEqual(self.warnings(lines), [], lines)

    def test_collect_warns_for_a_window_dump_it_cannot_move_when_the_results_folder_cannot_be_made(self) -> None:
        image = self.folder("slate-dumps")
        for exe in EXECUTABLES:
            self.write_key(exe, image)
        self.stamp(time.time() - 60)
        self.results.write_bytes(b"not a folder")
        kept = self.dump(image, "SlateWindows.Tests.exe.4242.dmp", 11)
        lines = self.run_script("Collect")
        warned = self.warnings(lines)
        self.assertEqual(len(warned), 1, lines)
        self.assertTrue(warned[0].startswith(f"::warning::cannot move {kept} into the results: the results folder {self.results} could not be made"), warned)
        self.assertTrue(kept.exists())


if __name__ == "__main__":
    unittest.main()
