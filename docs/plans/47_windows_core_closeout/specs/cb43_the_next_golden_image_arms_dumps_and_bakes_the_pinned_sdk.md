# CB-43: The next golden image arms crash dumps and bakes the pinned SDK; the app job and the model shards collect the dumps

Issues: `Refs #1903 #1614` (neither closes here: #1903 closes on the owner's home-VM probe, CD31; #1614 closes at CB-44's merge, CD33). Size M. Lanes: windows (the whole lane: `windows.yml`, `scripts/**` and `apps/slate-windows/**` are full-tier paths), windows-runner-tests (Pester, on `ubuntu-latest`). AT: none. Wave: C16, Principal U and one worker. Decisions: CD31, CD32 (both adopted as recommended, 2026-11-16, plan §3.1 `:415-416`). The lead's rulings of 2026-11-29 on Principal U's split (A to D) bind, and so do Principal U's directions on the spec red team (2026-11-29). Review: the spec red team (folded in, "Red team record"), then a red team on the diff, then Codex rounds to approve.

Written 2026-11-29 against `origin/main` 7c4e0e23 and revised the same day against d265f778 (#2107, documents only: the plan records waves C14 and C15; no code moved, `git diff --stat 7c4e0e23 d265f778` lists only `docs/plans/`). The branch merges `main` in before its first push. The plan rows this spec cites, re-read on d265f778: §3.1 CD31 to CD33 `:415-417`; §5 CB-43 `:732`, CB-44 `:733`, the issue rows `:758-759`; §6 wave C16 `:794`, the `windows.yml` row `:986`, the `Workflows.Tests.ps1` row `:987`, the golden image row `:1015`; §7 workflows `:1025`; §8 the owner's row `:1048`; §9 the evergreen row `:1152`; §11 `:1397`. Worktree `plan-47-cb43-golden-dumps-and-sdk`, branch `claude/plan-47-cb43-golden-dumps-and-sdk`, cut from 7c4e0e23. No product code is written yet. Step 0's outputs, `step0-pester-main.txt` and `step0-logs\`, are in the principal's working notes, outside the repository.

`W` below is `.github/workflows/windows.yml`; `WRT` is `.github/workflows/windows-runner-tests.yml`; `C` is `apps/slate-windows/tests/SlateWindows.Tests/Censuses/TestHostCrashDumpCensus.cs`; `G` is `ci/windows-runner/golden/`; `M` is `ci/windows-runner/SlateCiHost.psm1`; `GT` is `ci/windows-runner/tests/Golden.Tests.ps1`; `WT` is `ci/windows-runner/tests/Workflows.Tests.ps1`; `S` is the new `scripts/windows/wer-dumps.ps1`; `ST` is the new `scripts/tests/test_wer_dumps.py`; `RB` is `docs/runbooks/self-hosted-windows-runner.md`.

## Goal

A home VM's golden image arms Windows Error Reporting (WER) `LocalDumps` for the three test processes, full dumps into a fixed folder `runner` can write, shows no WER window, and holds exactly the SDK `global.json` pins. One script, `S`, does the job's half: it arms the keys where the runner can write HKLM (Namespace) and reads back what the image armed where it cannot (a home VM), and after the tests it moves any dump from the image's folder into the results folder the job uploads. The app job and both model shards call it. On Namespace the app job behaves as today; the model shards gain the arm there too, from the merge (F1; Call 3 says what that costs). The build refuses a sealed disk that lacks any of this, and the owner can re-verify a disk a failed check left without rebuilding. The owner's rebuild, a `home-only` run and #1903's probe on a rebuilt home VM are the owner's; the PR gives them in the runbook's own step numbers.

## Drift since the split (Principal U's table, re-checked)

Every row of `cb43_drift_check_and_split.md` holds on 7c4e0e23 and on d265f778. Re-read:

| Claim | On d265f778 |
|---|---|
| Arm step comment `W:902-912`, step `:913-928`, warning `:926` | holds |
| Test `W:946-961` (its comment `:930-945`); census-trait check `:966-967`; device-state tests `:975-989`; sampler stop `:991-1001`; upload `:1005-1013` (`if: always()`, 7 days); app checkout `:727-733` (`fetch-depth: 0`, credentials persisted by default) | holds |
| Model shard job `W:1091-1344`: checkout `:1112-1118`; Build `:1235-1236`; "Create the model results folder" `:1244-1245` (comment `:1238-1243`); "Test (the Connections model)" `:1263-1279` (comment `:1247-1262`); "Show where each model family stopped" `:1289-1310`; "Upload model timings and coverage" `:1312-1329` (always, excludes `*.dmp`, 30 days); "Upload a failed attempt's model evidence" `:1337-1344` (`failure() \|\| cancelled()`, whole folder, 7 days) | holds |
| `C` 227 lines; the arm fact `:53-77`, `ArmStep` `:79`, the secret guard theory `:92-108`, the two-jobs fact `:113-118`, its teeth `:123-132`, the guard's teeth `:137-160`, the vectors `:217-226` | holds |
| `G/provision-guest.ps1`: header `:4-8`; .NET `:77-86`; icacls `:134-147`; tasks `:149-156`, `slate-runner-logon` `-RunLevel Limited` `:155`; `Restart-Computer` `:206` | holds |
| Nothing under `ci/windows-runner` or in `RB` names `LocalDumps`, `Error Reporting`, `WerSvc`, `WerFault` or `slate-dumps` | holds |
| `G/versions.json:6` `"dotnetChannel": "10.0"`; runner 2.338.2 | holds |
| `G/build-golden.ps1`: params `:14-22`; ISO resolve `:29`; VM-exists check `:70`; key prompt `:98`; verify `:195-248`, its SOFTWARE hive block `:219-231`, runner hive `:234-243`, OneDrive file `:245`; `Remove-VM` `:249`; seal `:250` | holds |
| `GT`: key list `:17-29`; Rust and bindgen twins `:40-46`; signature fact `:135-147`; icacls count `:270-277` (`Should -Be 4`); sealed-disk text pins `:388-402`; ISO resolve fact `:419-425`; 426 lines, 37 cases | holds |
| `M`: `Set-StrictMode -Version Latest` `:12`; 5.1 syntax rule `:8-10` (held by `Guest.Tests.ps1:204-246`); `Register-GoldenAcceptance` `:965-985`; `Export-ModuleMember` `:1633-1638` | read today |
| `RB` "Refreshing the golden image" `:1237`; SDK paragraph `:1243-1250`; steps `:1276-1329`; rollback `:1333-1373`; the drain `:1179-1223` (step 1 flips to `namespace`, `:1181`) and Resume `:1225-1235`; "back to `home`" also at `:1421`, `:1451`, `:1488-1489`; "The golden build fails" `:1794-1864`; "see step 9 of Refreshing" `:1159` | read today |
| `global.json`: 10.0.402, `rollForward: patch` | holds |
| SDK 10.0.402's date | the .NET 10 release list (`builds.dotnet.microsoft.com/dotnet/release-metadata/10.0/releases.json`, read 2026-11-29): release 10.0.13, 2026-10-13, runtime 10.0.13, WindowsDesktop 10.0.13, a security release. 10.0.403 is in 10.0.14 (2026-10-25), 10.0.404 in 10.0.15 (2026-11-10). The image moves to the existing pin, so nothing newer than 2026-10-13 comes in |
| `WRT` runs one job, `tests`, on `ubuntu-latest` (`:74-78`) | read today: **the Pester lane is not Windows** (M1, below) |
| CB-45b edits only the weak-volume job's session step `W:674-693` and one list in `WT` | holds; no shared lines |

Three `WT` pins constrain where the new steps go:

- `WT:302-313`: "Create the model results folder" is directly before the shard's Test step. The shard's arm step therefore goes after Build and before Create.
- `WT:349-353`: in the shard, Create, Test, Show, the report upload and the evidence upload are in that order, and the evidence upload is the last step. The collect step goes between Show and the report upload.
- `WT:1642-1649`: in the app job, the census-trait step is directly after Test, so the app job's collect step goes directly before the upload. `WT:1650-1655` counts two app-job steps that name `outputs.scope`; no new step or comment names it.

With those placements no `WT` fact changes, so `WT` is not edited (ruling C). The path list facts in `WT:1208-1235` require listed paths to be present, not the list to be exact, so adding `S` to `WRT`'s list (Design 4) breaks none. `Invoke-Pester` confirms it at implementation; any red `WT` fact goes to Principal U first.

## Step 0, as run (2026-11-29, on 7c4e0e23; the code is unchanged on d265f778)

**S1. The runner Pester suite on main.** In this worktree, Pester 5.9.1 (the version `WRT:92-103` pins) on pwsh 7.6.10:

- `ci/windows-runner/tests/Invoke-Tests.ps1`, the whole suite: **536 passed, 0 failed, 0 skipped**, 30.09 s (`step0-pester-main.txt`).
- `GT` alone: **37 passed**. `WT` alone: **104 passed**.
- Not run: the C# census on main. By reading, `C` holds 18 cases; the count from a Release build comes at implementation.

**S2. main's newest completed `windows` run**: 46307136506 (push of 7c4e0e23, success). The app job 141484975916 on `nsc-runner-9p0o6ijfcrflm`, 66 min; shard 0 141484975934 on `nsc-runner-cv3omhdand08s`, 7 min; shard 1 141484975967 on `nsc-runner-fg6gkb9odnoig`, 5.5 min. The router was skipped (mode `namespace`). Logs in `step0-logs\`.

- **App job, arm step**: `WER dumps armed for SlateWindows.Tests.exe`, `… testhost.exe`, `… dotnet.exe`, into `D:\a\_temp\slate-app-results`. No warning.
- **App job, Test**: `Passed! - Failed: 0, Passed: 9341, Skipped: 149, Total: 9490, Duration: 1 h 1 m`.
- **App job, upload**: `slate-windows-app-results-46307136506-1`, "there will be 3 files uploaded", 2,636,403 bytes.
- **App job, toolchain**: `setup-dotnet` downloaded `dotnet-runtime-10.0.15-win-x64.zip` ("Installed version is 10.0.15") and found SDK 10.0.402 "already installed"; Record printed `global.json pins 10.0.402; dotnet resolves 10.0.402`. `setup-python` with `python-version: 3.13` printed `Successfully set up CPython (3.13.17)` from the image's tool cache: the floating patch CD32 accepts, one patch past the home image's hash-pinned 3.13.16.
- **Model shards**: no step names WER and neither log has a WER line. Each ran the `dotnet test` of the same project (`Passed: 3`), then Show (three `complete` checkpoints), then the report upload (7 files, about 42 KB). The evidence upload was skipped (green).

**S3. Which processes the shards run, by reading.** The shard's Test step is the same `dotnet test` of the same project as the app job's, so it starts the chain #1902 measured: `dotnet.exe`, then `dotnet exec vstest.console.dll`, then `testhost.exe`, then `SlateWindows.Tests.exe @@ <response file>`. The shard's dumps reach an artifact only through the evidence upload; the report upload excludes `*.dmp`. The stall rule ends a process with `Environment.FailFast` (`apps/slate-windows/tests/SlateWindows.Tests/ModelTestRun.cs:208-222`), which createdump already dumps under the `DOTNET_` variables (`W:1276-1279`).

**S4. #1902's probe, re-read** (run 43070686612, job 130697475258, Namespace, `step0-logs\pr1902-probe-job-130697475258.log`): the Namespace image has WER `Disabled 1`, `DontShowUI 1` and `ForceQueue 1`, `WerSvc` Manual and stopped (its session is non-interactive, `W:19-23`). The child exited `0xC0000602` at 17:47:47.545 and the listing at 17:47:47.565 already held `pwsh.exe.6308.dmp` (8,835,006 bytes, a mini dump). WER had written the dump before the parent saw the exit, so the collect step needs no wait on `WerFault.exe`.

**S5. Open pull requests.** Only #2109 (CB-26) is open; it touches none of this chunk's files (2026-11-29). CB-45b has no PR yet.

## Design

### 1. The image arms the dumps and shows no WER window (#1903's image half)

In `G/provision-guest.ps1`, right after the icacls block (`:137-147`), so after every install that runs `dotnet.exe` and before the tasks and the restart:

```powershell
    # #1903: Windows Error Reporting writes a full dump of a test process that
    # fails fast outside the runtime (exit 0xC0000602, #1826). The keys are
    # under HKLM, which runner cannot write, so the image arms them, into a
    # folder runner can write: per LocalDumps' documentation, the crashing
    # process must be able to write the folder. The app job and the model
    # shards move what lands here into the results they upload
    # (scripts/windows/wer-dumps.ps1). A WER window would take the foreground
    # from the shell gate on a job VM's desktop (#1355's class), so WER shows none.
    $dumps = 'C:\slate-dumps'
    New-Item -ItemType Directory -Force -Path $dumps | Out-Null
    & icacls.exe $dumps /inheritance:r /grant 'Administrators:(OI)(CI)F' /grant 'SYSTEM:(OI)(CI)F' /grant 'runner:(OI)(CI)M' | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "icacls exited $LASTEXITCODE for $dumps" }
    Set-ItemProperty -Path 'HKLM:\SOFTWARE\Microsoft\Windows\Windows Error Reporting' -Name DontShowUI -Value 1 -Type DWord
    foreach ($exe in 'SlateWindows.Tests.exe', 'testhost.exe', 'dotnet.exe') {
        $key = "HKLM:\SOFTWARE\Microsoft\Windows\Windows Error Reporting\LocalDumps\$exe"
        New-Item -Path $key -Force | Out-Null
        New-ItemProperty -Path $key -Name DumpFolder -PropertyType ExpandString -Value $dumps -Force | Out-Null
        New-ItemProperty -Path $key -Name DumpType -PropertyType DWord -Value 2 -Force | Out-Null
        New-ItemProperty -Path $key -Name DumpCount -PropertyType DWord -Value 4 -Force | Out-Null
    }
```

- The same names, type and count as today's job arm (`W:917-923`). `New-Item -Force` creates the missing `LocalDumps` parent, as `:59` already relies on for `WindowsUpdate\AU`; each leaf is new, so `-Force`'s reset of an existing key loses nothing. The `Windows Error Reporting` key exists on every Windows install, so `Set-ItemProperty` needs no `New-Item` (the file's own rule, `:64-65`).
- `DontShowUI` is Call 1, taken by Principal U's direction. `Disabled` is left alone: LocalDumps under `Disabled 1` is measured only on Namespace's image (S4).
- Phase 2 and the guest bootstrap scripts run no `dotnet.exe` (by `grep`), so nothing provisioned after the arm can leave a dump; the build checks the folder is empty.

### 2. The image bakes the pinned SDK (#1614's image half)

- `G/versions.json`: `"dotnetChannel": "10.0"` becomes `"dotnetVersion": "10.0.402"`.
- `G/provision-guest.ps1:80`: `-Channel $versions.dotnetChannel` becomes `-Version $versions.dotnetVersion`. `dotnet-install.ps1` stays the signature-checked evergreen download (`:79`, CD32). The comment at `:77-78` says the image installs the SDK `global.json` pins.
- The SDK zip brings its own runtimes (10.0.13). Moving CI's runtime is CB-44's (CD33); this chunk prints what the image holds.

### 3. The build gathers and checks both in the sealed disk, in the module, and can re-verify (M2)

**Gathering, in `M`** (each returns hashtables, never `PSCustomObject`, because `M` runs under `Set-StrictMode -Version Latest`; each in Windows PowerShell 5.1 syntax, which `Guest.Tests.ps1:204-246` holds for the whole module; each on `Export-ModuleMember`):

- `Get-GoldenWerKeys -SoftwareRoot <provider path of the SOFTWARE hive> -Executables <names>`: per name, `@{ DumpFolder; DumpType; DumpCount }` read from `Microsoft\Windows\Windows Error Reporting\LocalDumps\<exe>` with `Get-ItemProperty` (a missing key or value is `$null`), plus `DontShowUI` from `Microsoft\Windows\Windows Error Reporting`.
- `Get-GoldenRunnerSid -SoftwareRoot`: the one `Microsoft\Windows NT\CurrentVersion\ProfileList\<SID>` whose `ProfileImagePath` ends in `\runner`; throws unless exactly one.
- `Get-GoldenFolderAccess -Path`: `Protected` (`AreAccessRulesProtected`), the entries from `(Get-Acl).GetAccessRules($true, $true, [System.Security.Principal.SecurityIdentifier])` reduced to `@{ Sid; Allow; Rights; ContainerInherit; ObjectInherit; InheritOnly }` (SIDs, so a well-known group is never compared by a host's name for it), and the folder's children by `Get-ChildItem -Force` (files and directories, hidden and system ones included).
- `Get-GoldenDotnetState -VolumeRoot`: the directory names under `<volume>\dotnet\sdk`, `…\shared\Microsoft.NETCore.App` and `…\shared\Microsoft.WindowsDesktop.App`.

**Checking, in `M`** (each throws one sentence naming what is wrong):

- `Assert-GoldenWerDumps -Executables -Folder -Keys -RunnerSid -Access`: each name's key has `DumpFolder` the folder, `DumpType` 2 and `DumpCount` 4; `DontShowUI` is 1; the DACL is protected; there is no deny entry at all; an allow entry gives runner's SID Modify (`0x301BF` all set) with container and object inherit and not inherit-only; no allow entry grants a write right to any SID other than Administrators (`S-1-5-32-544`), SYSTEM (`S-1-5-18`) and runner's; the folder has no child.
- `Assert-GoldenDotnetSdk -Sdks -Pin`: the SDK names are exactly `@($Pin)`. A newer SDK beside the pin would win under `rollForward: patch` and fail every job's Record step, so "exactly" is the check.

**In `G/build-golden.ps1`**: the verify section becomes a function in the script, `Invoke-GoldenVerify`, which mounts the disk read-only, runs today's checks unchanged, calls `Get-GoldenWerKeys` and `Get-GoldenRunnerSid` inside the `slate-golden-verify` SOFTWARE block, and `Get-GoldenFolderAccess "$w\slate-dumps"` and `Get-GoldenDotnetState $w` after it, then both asserts, with the pin read from `versions.json`; it prints the runtimes it found (expected 10.0.13). The names and folder are passed as literals equal to provisioning's (held by P4).

**`-VerifyOnly`** (Principal U: if cheap). A second parameter set: `-VerifyOnly` with `-OutPath` only (`-IsoPath` becomes mandatory in the build set alone; `-Rotate` is refused with it). It refuses a missing disk and a sealed one, skips the ISO, the key prompt and the boot, runs `Invoke-GoldenVerify` on the disk a failed verify left, then removes `slate-golden-build` if it exists and seals. Cost: about 30 lines moved or added in `build-golden.ps1` (the parameter sets, the function both paths call, the short verify path), two `GT` text facts (V1, V2), one paragraph in `RB`'s "The golden build fails". A full build does exactly what it does today. It turns a wrong check into a fix and a re-verify of minutes, instead of a second two-hour rebuild with the key prompt; an image the checks rightly refuse still needs the rebuild.

### 4. One script for the job's half, called by the app job and both shards (B1, M1, m6)

`S`, `scripts/windows/wer-dumps.ps1` (licence header by hand, as `scripts/windows/*.ps1` carry: `scripts/check-license-headers.sh:71` and `apply-license-header.py` cover only `.rs`, `.swift` and `.cs`):

```
pwsh -NoProfile -File scripts/windows/wer-dumps.ps1 -Action Arm     -Results <folder> [-KeyRoot <key>]
pwsh -NoProfile -File scripts/windows/wer-dumps.ps1 -Action Collect -Results <folder> [-KeyRoot <key>]
```

- `-KeyRoot` defaults to `HKLM:\SOFTWARE\Microsoft\Windows\Windows Error Reporting\LocalDumps`; only the tests pass it. The script holds the one list of names in the job's half, `'SlateWindows.Tests.exe', 'testhost.exe', 'dotnet.exe'`. It runs under `$ErrorActionPreference = 'Stop'` and `Set-StrictMode -Version Latest`, as its siblings do, so a missing registry value is read through `PSObject.Properties`, never as a bare property.
- **It never fails the job (m6).** The whole body is in one `try`; a fault prints `::warning::WER dumps: <action> stopped: <message>`, encoded as GitHub decodes workflow commands (`%25`, `%0D`, `%0A`, as `W:1293` does); then `exit 0`. A per-name or per-file fault is a warning of its own and the loop goes on.
- **Arm**, per name: today's write (`New-Item -Force`, then `DumpFolder` as ExpandString `$Results`, `DumpType` 2, `DumpCount` 4), printing `WER dumps armed for <exe> into <results>`. If the write throws, the read-back: the key's values (a limited user can read HKLM); if `DumpType` is 2, `DumpFolder` names an existing folder, and a write-and-delete of `.slate-write-check-<pid>` there succeeds (it stands in for WER's own write, which per LocalDumps' documentation is the crashing process's, `runner` on a home VM), it prints `WER dumps armed by the image for <exe> into <folder> (this runner cannot write HKLM: <message>)`; otherwise `::warning::WER dumps are not armed for <exe>: this runner cannot write HKLM (<message>), and the image armed no full dump into a folder it can write (#1903)`. The warning stays a warning: between the merge and the owner's rebuild a home VM still has the old image and the tests must run.
- **Collect**: reads each name's `DumpFolder` from the same keys (WER read them at the crash), resolves each to a full path (one that does not resolve is a warning), keeps the distinct ones, and for each: the results folder itself prints `WER writes into the results folder (<folder>): nothing to move`; otherwise every `*.dmp` there is moved into `$Results` with `moved <name> (<bytes> bytes) from <folder>`, a file it cannot move is a warning naming it, and an empty folder prints `no WER dump in <folder>`. No key printing a folder prints `no WER LocalDumps key names a folder: nothing to collect`. The folder list is built as `@(@(foreach (…) { … }) | Sort-Object -Unique)`: B1's form, `@(foreach (…) { … } | …)`, does not parse ("An empty pipe element is not allowed"), which the red team measured.
- No wait on `WerFault.exe` (S4). `windows.yml` never names `C:\slate-dumps`; the image owns the folder and the build checks it.

**The steps in `W`.** Each is its name, an optional `if:`, and one `run:` line, nothing else (no `continue-on-error:`, `shell:` or `env:`):

- App job: `Arm Windows Error Reporting dumps for the test processes (#1826)` keeps its name and place (`W:913`); its body becomes `pwsh -NoProfile -File scripts/windows/wer-dumps.ps1 -Action Arm -Results '${{ runner.temp }}\slate-app-results'`. Its comment (`W:902-912`) says what the script does on each pool.
- App job: `Collect the Windows Error Reporting dumps the image armed (#1903)`, `if: ${{ always() }}`, `… -Action Collect -Results '${{ runner.temp }}\slate-app-results'`, directly before "Upload app test results and hang evidence".
- Model shard (F1): the same arm step with `slate-model-results`, after Build and before Create's comment (`W:1236-1238`); the same collect step after Show and directly before "Upload model timings and coverage", so moved dumps reach the evidence upload and stay out of the 30-day report.
- App job: the device-state step (`W:980-989`) gains `python -I -m unittest discover -v -s scripts/tests -p test_wer_dumps.py` and its exit check, under its existing `SLATE_REQUIRE_DEVICE_STATE_SCRIPT_TESTS: '1'` (M1's facts, Tests).
- The comments at `W:930-945` (the app Test step) and `W:1256-1262` (the shard's) name WER's dumps beside createdump's (n3).

**Where the behavioural facts run (M1).** Principal U asked for Pester facts against `TestRegistry:` and `TestDrive` in the suite `WRT` runs, if that lane is Windows. It is not: `WRT`'s one job runs on `ubuntu-latest` (`:78`), where `TestRegistry:` does not exist. The Windows CI runners have no Pester 5 for a job step either (the home image installs none; Windows ships 3.4.0, which `Invoke-Tests.ps1` refuses). So:

- The behavioural facts are `ST`, Python `unittest`, the repository's pattern for `scripts/windows/*.ps1` (`test_guard_device_state.py`, `test_launch_for_field_pass.py`, `test_foreground_sampler.py`). They run on real Windows in every app job's device-state step, on Namespace and on a home VM, as the identity the script runs as there (`runner`, limited, at home), and locally. Each case gets its own key root under `HKCU\Software\SlateTests\wer-dumps\<uuid>\LocalDumps` (as Pester's `TestRegistry:` lives under `HKCU:\Software\Pester`), made with `winreg`, its ACL entries set through a small `pwsh` helper, and removed in cleanup with its temporary folders. A Pester twin against `TestRegistry:` would run only on a developer's desktop, so it is not written.
- `GT` keeps what runs on Linux: the parse fact for `S` and the cross-file facts. `WRT`'s `on.push.paths` gains `'scripts/windows/wer-dumps.ps1'`, so a change to `S` alone runs them; a `GT` fact holds the path there (not `WT`, ruling C).

### 5. The census (`C`)

- The arm fact becomes a theory over the two jobs, `TheJobArmsWindowsErrorReportingToDumpATestProcessIntoItsUploadedResults(job, results, test)`, rows `("windows", "slate-app-results", "Test")` and `("windows-model-shard", "slate-model-results", "Test (the Connections model)")`: the step's own live lines are exactly its name and `run: pwsh -NoProfile -File scripts/windows/wer-dumps.ps1 -Action Arm -Results '${{ runner.temp }}\<results>'`; it comes before the job's Test step.
- New theory `TheJobCollectsTheDumpsTheImageArmedIntoItsUploadedResults(job, results, upload)`, rows with "Upload app test results and hang evidence" and "Upload model timings and coverage": the step exists once; its own live lines are exactly its name, `if: ${{ always() }}` and the `-Action Collect` call; it comes after the job's Test step and directly before the named upload; in the shard, before the evidence upload too.
- New fact `TheAppJobRunsTheWerDumpScriptsFactsOnWindows`: the device-state step runs `test_wer_dumps.py` under `SLATE_REQUIRE_DEVICE_STATE_SCRIPT_TESTS: '1'`.
- New fact `TheJobsThatArmWindowsErrorReportingAreTheTwoTheSecretGuardHolds`: the jobs whose live lines name `scripts/windows/wer-dumps.ps1` or `Windows Error Reporting\LocalDumps` are exactly `["windows", "windows-model-shard"]`. Its teeth: a planted third arming job is seen, and a comment naming either is not (the shape of `:123-132`).
- The secret guard theory (`:92-108`) gains, for both jobs: the checkout step's own lines carry `persist-credentials: false` (m8, Design 6). Its summary and the class summary say both jobs publish WER's dumps as well as createdump's, and why the checkout keeps no token.
- Every assert reads the `Live` text (`C:209-210`), so a comment can never satisfy one (n2).

### 6. The token on disk, and why the arm is not scoped to the Test steps (m8)

On a home VM the image's keys are in force from boot, and the job cannot change HKLM, so no step can confine WER to the Test steps there; the arm step only reads back. What the collect step publishes therefore includes a dump of any `dotnet.exe` that crashes earlier in the job, Build's MSBuild nodes among them. Today both jobs check out with credentials persisted (`W:727-733`, `W:1112-1118`), so the job's `GITHUB_TOKEN` sits in `.git/config` as an extraheader for the whole job, readable by every process; the secret guard's vectors (`C:217-226`) do not see it. Both checkouts gain `persist-credentials: false`: nothing in either job uses the remote after checkout (the censuses run `git rev-parse` and `git merge-base` on the local clone, `CanvasReconciliationCensus.cs:389`, `GraphReconciliationCensus.cs:361`; `cargo install --git` fetches a public repository into `~/.cargo`), and the PR's lane run confirms it. The census holds both (Design 5). Scoping the collection to dumps written after the arm step instead would drop a Build crash's evidence, which then holds nothing the guard forbids. The residual is in the PR body (`not delivered`).

### 7. The runbook (`RB`), annotated in place (m1, m2, m3, m4, m12, Call 4)

- `:1239-1241`: "or the .NET SDK band" becomes "or the .NET SDK pin (`global.json`; `versions.json`'s `dotnetVersion` must equal it)".
- `:1243-1250` rewritten: the image holds exactly the pinned SDK (`dotnetVersion`, installed with `-Version`; Pester holds it equal to `global.json`; the build refuses a disk with any other SDK). A pin move changes both files in one PR and needs a rebuild; until then each home job downloads the new pin once. Until CB-44, `setup-dotnet` still downloads the newest LTS runtime into `C:\dotnet` in every job (CD33).
- A new paragraph, "WER dumps": the folder, its ACL, `DontShowUI`, the three keys, the build's check, the script's arm and collect lines on each pool, and (Call 4) that a crash in any other job (the shell gate's test host, the Rust lane, the nightly jobs) leaves its dump in `C:\slate-dumps` on a VM that is deleted with the job, so nobody looks for it in an artifact.
- A new subsection, "Accepted exceptions to the dependency cooldown", dated: the owner's answer of 2026-11-16 (CD32) accepts (1) `vs_BuildTools.exe` from `aka.ms/vs/17/release` and (2) `dotnet-install.ps1` from `dot.net`, both evergreen and Authenticode-checked against Microsoft Corporation (`G/provision-guest.ps1:21-38`, `:70`, `:79`; `GT:135-147`), and (3) the floating Python patch: `actions/setup-python` with `python-version: '3.13'` and `check-latest` false (none of the eleven steps sets it) takes the newest 3.13 patch in the runner image's tool cache, the vendor's choice on Namespace and GitHub-hosted runners, and when the cache holds none, the newest 3.13 patch the `actions/python-versions` manifest lists. The eleven steps: `W:862`, `:979`, `windows-ci-pilot.yml:57`, `:384`, `WRT:110`, `audit.yml:110`, `mac-runner-tests.yml:60`, `mac-ci-pilot.yml:54`, `:76`, `:127`, `:177`. On a home VM the image's hash-pinned 3.13.16 satisfies it; on Namespace on 2026-11-29 it was 3.13.17 (S2). Where else the record is pointed at is Call 6.
- **The mode a maintenance restores (F2, m1).** The drain's step 1 (`:1181`) becomes "Note the pool's mode (`gh variable get WINDOWS_RUNNER_MODE --repo coryj627/slate`), then flip it to `namespace`". The six sites that flip "back to `home`" say "back to the mode the drain's step 1 noted": Resume step 3 (`:1235`), refresh step 9 (`:1318-1322`, its command's `--body home` becomes `--body <that mode>`), rollback step 6 (`:1369`), "Re-running setup" (`:1421`, `:1451`), "Rotating the token" (`:1488-1489`).
- **The refresh's own steps carry what is new**, under their own numbers (no second list): step 4's "Proves" is that the loop restarts on main's host code, and the build reads the module from the checkout, not from `bin` (m3); step 5 says what the build now refuses and prints, and that a refusal is read under "The golden build fails", where `-VerifyOnly` re-verifies after a fix; step 8 says what its run now prints (Owner steps, below), and, on the first refresh that carries the dumps (and after any change to the keys or the folder), it runs #1903's probe before step 9. Step 9's number stays, so `:1159`'s "see step 9" still holds.

## Owner steps (PR body, in `RB`'s numbers; Principal U sends them with READY)

When: after CB-43 merges. CB-44 (C17) may change what the image needs and will say so; one rebuild after CB-44 can carry both. If the home pool is not staying up, #1903 is parked and its issue says so (CD31).

1. **Drain** (the drain's steps 1 to 6; its step 1 now notes the mode first; it was `namespace` on 2026-11-29). Proves: no runner VM is a differencing child of the live image, and the mode to restore is written down. Roll back: the drain's Resume, restoring that mode.
2. **Pull `main`** (at or after CB-43's merge) and open the elevated window there. Proves: the build uses CB-43's scripts and module. Roll back: nothing changed.
3. Nothing to move (the build rotates).
4. **`setup-host.ps1`**. Proves: the loop restarts on main's host code; the build reads the module from the checkout, not from `bin`. Roll back: "Re-running setup" on the previous commit.
5. **Build**: `build-golden.ps1 -IsoPath <the ISO> -Rotate`. It now refuses the disk unless it holds the three `LocalDumps` keys (full dumps into `C:\slate-dumps`, at most 4), `DontShowUI` 1, an empty `C:\slate-dumps` that runner can modify and nobody else but Administrators and SYSTEM can write, and exactly SDK 10.0.402 under `C:\dotnet\sdk`; it prints the runtimes the image holds (expected 10.0.13). Proves: the image halves of #1903 and #1614. Roll back: "Rolling back a refresh" steps 2 to 6. If a new sentence refuses a disk the owner believes correct: "The golden build fails"; after an agent's fix, `build-golden.ps1 -VerifyOnly` re-verifies and seals that disk in minutes.
6. **Product-key check**. Proves: no key in the image. Roll back: as step 5.
7. **Enable the loop**; look for `orchestrator start`. Proves: the loop runs on the new disk. Roll back: pause it again (the drain's steps 3 to 6), then as step 5.
8. **`home-only`, then dispatch `windows.yml` on a branch** (unchanged commands). Proves: every lane is green on the new image. In the app job and both shards the arm step prints `WER dumps armed by the image for <exe> into C:\slate-dumps` for each of the three and the collect step prints `no WER dump in C:\slate-dumps`; the device-state step's `test_wer_dumps.py` passes as `runner`; `setup-dotnet` prints `.NET Core SDK with version '10.0.402' is already installed` and still downloads the newest LTS runtime, as expected until CB-44 (CD33). **Then, on this first refresh, #1903's probe**: an agent applies the probe patch from CB-43's PR body to a branch at the owner's request; dispatch `windows.yml` on it, still `home-only`. Proves #1903's "Done when": on a rebuilt home VM, as the limited `runner`, the arm step reads back the image's keys; in the app job a native fail-fast of `SlateWindows.Tests.exe` leaves `SlateWindows.Tests.exe.<pid>.dmp` in `slate-windows-app-results-<run>-<attempt>`; in shard 0 a native fail-fast leaves its WER dump in `slate-windows-model-evidence-<run>-0-<attempt>`, and a runtime fail-fast then leaves createdump's `crash-…` file (and WER's too, if M3 says so). Post the run on #1903, which then closes (CD31); delete the branch. Roll back: the mode back as in step 9, then "Rolling back a refresh" if the lane was red; for the probe, delete the branch. If the probe shows no dump while the lane is green, the image stays and #1903 stays open with the run posted.
9. **Once green, set the mode back** to the one the drain noted (`namespace` today, or `home` if the pool is to serve again). The loop logs `golden: rust, app, model and shell are green on the current image` once each lane has run green on a VM started after the seal (`M:965-985`); the prune task may then delete the old disk. Roll back: none.

## Tests (each seen red on main's files first; mutations each reverted and the file restored byte for byte)

**Pester, `GT`** (on `WRT`'s Linux runner and locally; `Invoke-Pester` on `GT`, then the whole suite):

- P1, `Describe 'versions.json'`: the key list (`:18`) names `dotnetVersion`, not `dotnetChannel`. New `It 'pins the .NET SDK the repository pins, and no channel'`: `global.json`'s `sdk.version` equals `dotnetVersion`, and there is no `dotnetChannel`. Red on main. Mutations: `dotnetVersion` 10.0.403; `dotnetChannel` added back.
- P2, `It 'phase 1 installs the pinned .NET SDK with -Version, never by channel'`: one `dotnet-install.ps1` call in the live code, with `-Version $versions.dotnetVersion -InstallDir 'C:\dotnet'`, and no `-Channel`. Red on main. Mutation: `-Channel` back.
- P3, `It 'phase 1 arms WER full dumps for the three test processes into a folder runner can modify, with no WER window, after every install and before the restart'`: the folder line; the icacls line (`/inheritance:r`, Administrators F, SYSTEM F, `runner:(OI)(CI)M`); `DontShowUI -Value 1`; the three names; ExpandString `DumpFolder`; `DumpType` 2; `DumpCount` 4; after the `dotnet-install` call and the `C:\dotnet` icacls, before `Restart-Computer -Force`. Red on main. Mutations: `DumpType` 1; `runner:(OI)(CI)RX`; the block above `dotnet-install`; `testhost.exe` dropped; `DontShowUI` dropped.
- The icacls fact (`:270-277`) counts 5 calls, each followed by its exit check (red on main at 5).
- P4, cross-file: `It 'the image, the build and the job script name the same three test processes, the image and the build the same folder, and no workflow names the folder'`: the lists in `provision-guest.ps1`'s loop, in `build-golden.ps1`'s calls and in `S` are equal, in order; the folder in `provision-guest.ps1` equals the one `build-golden.ps1` passes; no file under `.github/workflows` names `slate-dumps` (m7), with its teeth: a planted workflow text that names it is seen. Red on main. Mutations: `testhost.exe` dropped from `S`; the build's folder `C:\dumps`; `slate-dumps` planted in `W`.
- P5, `It 'the build gathers and checks the dumps and the SDK in the sealed disk'`: text pins on `build-golden.ps1`: `Get-GoldenWerKeys` and `Get-GoldenRunnerSid` inside the `slate-golden-verify` SOFTWARE block; `Get-GoldenFolderAccess` on `"$w\slate-dumps"` and `Get-GoldenDotnetState $w` after it; both asserts, with the pin from `versions.json`; all inside `Invoke-GoldenVerify`, before the seal. Red on main. Mutations: each call removed.
- P6, `Describe 'Assert-GoldenWerDumps'` and `Describe 'Assert-GoldenDotnetSdk'`, on hashtable data, cross-platform: a good image passes; each defect throws its sentence: a missing key; `DumpType` 1; `DumpCount` missing; `DumpFolder` another folder; `DontShowUI` missing; runner's entry RX only; runner's entry inherit-only (m5); runner's entry without object inherit; any deny entry (m5); an allow entry giving `S-1-5-32-545` (Users) write; the DACL not protected; a hidden file or a subfolder in the folder (m5); two SDKs; another SDK; none. Red on main (no functions). Mutations: each condition removed in turn, each shown to let its defect through.
- P7, `Describe 'the sealed-disk gather'`, Windows only (`-Skip:(-not $IsWindows)`, as `HyperVAdapter.Tests.ps1:264` and `Install.Tests.ps1:261`; skipped on `WRT`'s Linux runner, run locally and quoted in the PR body, n5): `TestRegistry:` seeded with `Microsoft\Windows\Windows Error Reporting` (`DontShowUI` 1), its `LocalDumps\<exe>` as provisioning writes them, and `Microsoft\Windows NT\CurrentVersion\ProfileList\<the current user's SID>` with a `ProfileImagePath` ending `\runner`; a `TestDrive` volume with `slate-dumps` given provisioning's icacls (the current user in runner's place) and `dotnet\sdk\10.0.402`, `dotnet\shared\…\10.0.13`. The four gather functions and both asserts run end to end and pass. Mutations, one per gathered operand: a second `\runner` profile (the lookup throws); `ProfileImagePath` ending `\runner2` (none found); `DumpType` 1 in the seeded key; the folder granted RX; a deny entry added; a hidden file in the folder; `10.0.404` beside the pin.
- P8, `It 'scripts/windows/wer-dumps.ps1 parses, and the lane runs these facts when it changes'`: `Test-ScriptParses` on `S`; `WRT` lists `'scripts/windows/wer-dumps.ps1'`. Red on main (no file). Mutation: B1's folder-list form (the parse fails).
- V1, `It 'the build re-verifies a disk with -VerifyOnly, without the ISO, the key prompt or the boot, and seals only after the checks'`: the parameter sets; the verify path refuses a missing and a sealed disk and `-Rotate`; it calls `Invoke-GoldenVerify` before `Remove-VM` and the seal; it does not reach `Mount-DiskImage`, `Read-Host` or `New-VM`. V2: the full build calls the same `Invoke-GoldenVerify` before `Remove-VM` and the seal. Red on main. Mutations: the seal moved before the verify; the sealed-disk refusal dropped. The existing order facts (`:168-226`, `:388-425`) rerun unchanged.

**Python, `ST`** (on Windows: every app job's device-state step, and locally; skipped elsewhere unless `SLATE_REQUIRE_DEVICE_STATE_SCRIPT_TESTS` is 1, as its siblings). Each case runs `S` through `pwsh -NoProfile -File`, asserts exit 0, the lines printed, and the registry and folders afterwards. Red on main (no `S`).

- Arm, a writable key root: the three keys written with `DumpFolder` the results folder (ExpandString), `DumpType` 2, `DumpCount` 4; three `armed for` lines.
- Arm, writes refused (a deny entry for Everyone on the root and the keys, as the probe uses): (a) a type 2 key into a folder the user can write prints `armed by the image`; (b) `DumpType` 1 warns; (c) an absent key warns; (d) a type 2 key into a folder with a deny-write entry for the user warns (m10); (e) a type 2 key into a missing folder warns; no `.slate-write-check-*` file is left behind.
- Collect: (a) keys naming the results folder print `nothing to move` and move nothing; (b) keys naming another folder holding two `.dmp` files and a `.txt`: both dumps moved, sizes printed, the `.txt` left; (c) three keys naming the same folder move each dump once; (d) no keys print `nothing to collect`; (e) a `DumpFolder` that is not a path warns; (f) a dump held open without share-delete warns, names it, and the other dump still moves.
- A fault outside the loops (the results folder cannot be created) warns `stopped` and exits 0.
- Mutations, each with the case it turns red: the read-back's branches swapped; `DumpType -eq 2` dropped; the write check dropped; the results-folder comparison negated; `Move-Item`'s destination changed; the per-file `try` removed; the outer `try` removed; `exit 0` removed; `-Unique` dropped.

**C#, `C`** (`dotnet test … --filter "FullyQualifiedName~TestHostCrashDumpCensus"`, with this worktree's bindings and Release build; `dotnet format --verify-no-changes --include` after every edit):

- C1, the arm theory, both rows. Red on main: the shard row (no step); the app row (the body is inline). Mutations: the call's `-Results` names the other job's folder; a `continue-on-error: true` added; the shard's arm step after its Test step.
- C2, the collect theory, both rows. Red on main. Mutations: `if: ${{ always() }}` dropped; the step after the upload; `-Action Arm` in its place.
- C3, the device-state fact. Red on main. Mutation: the line removed.
- C4, the arming-jobs fact and its teeth. Red on main (`["windows"]`). Mutation: the shard's arm step removed.
- C5, the guard's checkout assert, both rows. Red on main. Mutation: `persist-credentials: false` removed from the shard.
- The rest of `C` stays green; `DeviceStateCensus` and its neighbours rerun.

**Whole runs before the push**: `Invoke-Tests.ps1` (536 plus the new cases, P7 run on Windows); `ST` locally; the whole Windows unit project under the desktop lock (process step 11), after checking no home job is running.

## The probe on Namespace (after the diff's red team; one scratch branch, deleted after)

**What it proves**: `S`'s read-back and collect, and the uploads, with the PR's steps as they are on the branch, in the app job and a model shard, for a native and a runtime fail-fast. **What it cannot prove**: that WER writes a limited user's dump into the folder on a rebuilt image (owner step 8; ruling A, no OS account anywhere).

**Before**: `gh variable list -R coryj627/slate` shows `WINDOWS_RUNNER_MODE` `namespace`; otherwise no dispatch, and Principal U hears. The probe changes no variable, setting or ruleset.

**The branch**: `claude/plan-47-cb43-probe`, one commit on the PR's head, made by applying the probe patch (Call 2) to `W`. A branch push starts no workflow (every `push:` trigger under `.github/workflows` is `main`-only), and no PR is opened for it. The patched `W`:

- keeps `changes`, `route` and the triggers, so the same patch routes to a home VM in `home-only` mode (owner step 8);
- drops every job but `windows` and `windows-model-shard`; the shard's matrix is `[0]`;
- in both jobs keeps: Record the runner, Checkout, Set up .NET 10 and Record the .NET SDK, the arm step, (shard: Create, Show), the collect step, and the upload that carries dumps (app: the results upload; shard: the evidence upload); drops the cache, bindgen, build, Python, sampler, census-trait, device-state, FlaUI, format, footprint and report-upload steps;
- adds, per job, steps named `PROBE …`:
  1. **Build the crasher**, before the arm step: a console project in `${{ runner.temp }}\cb43-probe` with `<AssemblyName>SlateWindows.Tests</AssemblyName>` (so its process is `SlateWindows.Tests.exe`), the repository's `global.json` beside it, `dotnet build -c Release`, then `dotnet build-server shutdown`. `Main` calls `Environment.FailFast` with the argument `runtime`, and otherwise `kernel32!RaiseFailFastException(NULL, NULL, 0)` (#1902's probe shape).
  2. **Seed as the image would, and refuse this runner's writes**, `if: ${{ !startsWith(runner.name, 'slate-win-') }}` (a home VM's runner name starts `slate-win-`, so owner step 8 skips it): `C:\slate-dumps` with provisioning's icacls (the job's own user in runner's place); `LocalDumps\SlateWindows.Tests.exe` exactly as provisioning writes it; `LocalDumps\testhost.exe` with `DumpType` 2 into `C:\slate-dumps-denied`, a folder with a deny-write entry for the job's user (m10); `LocalDumps\dotnet.exe` with `DumpType` 1; then deny entries for Everyone: CreateSubKey on `LocalDumps`, and SetValue, CreateSubKey and Delete on the three keys. A self-check fails the probe unless a write is refused and a read is not. A deny entry binds an administrator too, so `S` takes its read-back.
  3. **Test**, in place of the real Test step, with that step's `DOTNET_` variables and `timeout-minutes: 5` (m9). The app job runs the crasher natively. The shard runs it natively first, then with `runtime` in a second process (M3). Each run prints its exit code and the seconds it took, so a WER window would show as a fast red with a clear line; the step then exits 1, so the always and failure paths run as after a real crash.
  4. **List what the upload takes**, `if: ${{ always() }}`, between the collect step and the upload: the results folder's files and sizes.
  5. **Undo the seed**, `if: ${{ always() && !startsWith(runner.name, 'slate-win-') }}`, the job's last step (n6): removes the deny entries, the seeded keys and both folders.

**Expected, on Namespace** (the PR body quotes each line and the run id):

- App job: the arm step prints `WER dumps armed by the image for SlateWindows.Tests.exe into C:\slate-dumps (…)`, a warning for `testhost.exe` (its folder refuses the write check) and one for `dotnet.exe` (type 1); the crasher exits `0xC0000602`; createdump writes nothing (#1902's finding, seen again); the collect step prints `moved SlateWindows.Tests.exe.<pid>.dmp (<n> bytes) from C:\slate-dumps` and `no WER dump in C:\slate-dumps-denied`; the listing shows the dump in `slate-app-results`; the upload counts it; the artifacts API (`gh api …/runs/<id>/artifacts`) lists `slate-windows-app-results-<run>-1` with its size.
- Shard 0: the same three arm lines; the native crasher exits `0xC0000602` and its WER dump is moved into `slate-model-results` (F1's capture, M3 of the red team); the runtime crasher prints its exit code and createdump's `[createdump]` lines and file; **the measurement M3**: whether WER also wrote a dump for the runtime fail-fast (the collect step moves it if so); `slate-windows-model-evidence-<run>-0-1` uploaded.
- If the arm step prints `WER dumps armed for` instead of the read-back, the seed's self-check should have stopped it first; then the probe has not proved the read-back, and the PR body says so before anything else is tried.

**Cost**: two Namespace Windows jobs with no product build (checkout about 10 s, `setup-dotnet` about 3 s per S2, a one-file build, a small process's dumps) and the two Ubuntu jobs. One dispatch; a rerun only if a probe step is itself wrong.

**Afterwards**: the run id goes in the PR body; `git push origin --delete claude/plan-47-cb43-probe` and the local branch deleted; no draft PR exists. The probe patch is kept in the principal's working notes and in the PR body (Call 2). The artifacts expire in 7 days. They are not downloaded: the logs, the listing step and the artifacts API show what they hold; opening one is a download that needs a yes.

## Files and overlap

Edits: `W`, `WRT` (one path), `C`, `G/provision-guest.ps1`, `G/versions.json`, `G/build-golden.ps1`, `M`, `GT`, `RB`; new `S` and `ST` (each with its licence header written by hand). Eight non-test files, three test files. No `crates/` change, no binding, no `A11yEvent` (the ledger does not move), no chord or help line (the parity matrix does not move), no Mac file, no `docs/plans/*_contracts.md` row (none names #1903, #1614 or `LocalDumps`). `WT` is not edited (ruling C).

- CB-45b: shares `W` only, in another job (`:674-693`). Built in parallel; the second to merge merges `main` in and reruns `Invoke-Pester` and the census (ruling C).
- CB-44 (C17): edits `W`'s setup steps and `WT` after this merges; plan §6 keeps the image files with CB-43 alone (`:1015`). The probe patch is applied to that day's `main` for owner step 8, so it fails loudly where CB-44 moved its context.
- #2109 (CB-26, open): no shared file.

## Docs and registers

- `RB` as in Design 7. No contracts register row.
- At close-out (the lead's documents change, n4): §5's CB-43 row (`:732`, "the app job collects the dumps") and §6's `windows.yml` row (`:986`, "CB-43 (the dump steps)") gain the model shards; §6's golden image row (`:1015`) gains `M` and `S`; §9's evergreen row (`:1152`) gains the record's path (Call 6).

## #1954 and #1955

- #1954 (Mac work owed): none. No product or Mac change.
- #1955 (deferred finds): none planned. The double dump (Call 3) and the Build-time dumps (Call 5) are accepted risks in the PR body, not #1955 lines.

## The NVDA spot check

None owed (plan §5, AT none). Nothing a reader hears changes.

## PR body

Title: `ci(windows): the next golden image arms crash dumps and bakes the pinned sdk, and the app job and model shards collect the dumps`.

- `Refs #1903 #1614`, and no close, closes, fix, fixes, resolve or resolves word before either number, or any other, anywhere (ruling D). `gh pr view N --json closingIssuesReferences` is empty before READY.
- The tests, their red runs and mutations; P7's local run (Windows only); the probe's run id and quoted lines; the PR's own lane run: `WER dumps armed for …` and `WER writes into the results folder` in the app job and both shards, `test_wer_dumps.py` passing in the device-state step, and the checkouts working without persisted credentials.
- Versions: `dotnetVersion` 10.0.402 (SDK 10.0.402, in .NET release 10.0.13, 2026-10-13, runtime and WindowsDesktop 10.0.13; the .NET 10 release list). No action pin is touched.
- Cooldown exceptions (AGENTS.md "Dependencies"), owner-approved on 2026-11-16 (CD32): `vs_BuildTools.exe` (aka.ms, evergreen, signature-checked), `dotnet-install.ps1` (dot.net, evergreen, signature-checked), and `setup-python`'s floating 3.13 patch, worded as in Design 7.
- The owner's steps, in `RB`'s numbers (above), and the probe patch in a details block with the command that applies it to that day's `main` (Call 2).
- Found and fixed here: F1, the model shards armed no WER dump, so a native fail-fast in a shard's test process left a dump on no runner (C1's shard row and C4 red first; shown by the probe's shard); F2, the runbook flipped the pool back to `home` after a drain at six sites, whatever the mode was before (`RB` sentences, no test).
- Accepted risks: Call 3 (the double dump, if M3 shows one) and Call 5 (Build-time dumps).
- `not delivered: the golden rebuild, the home-only run and #1903's probe on a rebuilt home VM (the owner's steps, CD31); until the rebuild a home VM runs without the capture, and its arm step warns`.
- `not delivered: proof that WER writes a limited user's dump into C:\slate-dumps, and that a client build in an interactive session shows no window with DontShowUI 1; the owner's probe is CD31's proof, and no OS account was created anywhere (ruling A)`.
- `not delivered: a run of the build's new gather and checks on a real sealed disk (the owner's rebuild); they are tested on data on Linux and on a seeded registry and folder on Windows, locally`.
- `not delivered: confining WER to the test steps on a home VM; the image arms from boot and a limited job cannot change HKLM, so a dotnet.exe crash in Build is dumped in full and published by the collect step; with persist-credentials false the job keeps no token on disk and holds no secret (the census holds both)`.
- `not delivered: the runtime CI tests on (#1614's runtime half, CB-44, CD33)`.
- Count line: `found 2 / fixed here 2 / deferred 0 / filed 0` (to be updated with the reviews).
- Ends with "🤖 Generated with [Claude Code](https://claude.com/claude-code)".

## Calls for the lead

1. **WER's window on a home VM: `DontShowUI` 1 in the image, checked in the sealed disk.** Taken in the design by Principal U's direction. Why: every measurement so far ran where no window can appear (Namespace's session is non-interactive, `W:19-23`, and its image has `Disabled 1`, `DontShowUI 1`, `ForceQueue 1`, S4); the home image is a client build with nothing set, in an interactive session; and a WER window takes the foreground for any crashing process on the VM, not only the three, which is #1355's class (`G/build-golden.ps1:138-146`), so the value guards the shell gate whatever LocalDumps does. `Disabled` is left alone. The probe's crasher steps carry a 5-minute limit either way (m9). Cost: one value, one check, P3 and P6 asserts; no change on Namespace. The alternative (leave it, let owner step 8 show) risks a probe that waits on a window to the job limit and a second rebuild.
2. **Where the home probe lives: a patch, not a committed workflow.** Recommended, with Principal U: the probe as a patch against `W` in a details block in the PR body and in the principal's working notes, with the command that applies it to that day's `main`; an agent applies and pushes it at the owner's request for step 8, and the branch is deleted after. By step 8, CB-44 has rewritten the setup steps and CB-45b another job, so a whole file from CB-43's PR would run stale routing and setup on the home pool; a patch fails loudly where it no longer applies, and keeps the PR body well under GitHub's 65,536 characters. Cost: step 8 needs an agent, or a hand `git apply`. Alternative: a committed dispatch-only workflow; cost: a permanent file with its own routing, pins in `WT` (which CB-43 does not edit) and a lane to keep green.
3. **A double dump on a runtime fail-fast, if M3 shows WER dumps one too.** Recommended: accept and record it in the PR body. The app job on Namespace has had both createdump and WER armed since #1902, so only the shards are new, and they are new on Namespace from the merge (the Goal says so). A shard's full dump is "hundreds of megabytes" (`W:1321`), so two fit the 20 minutes the shard keeps for the dump and the uploads (`W:1249-1255`); the evidence keeps 7 days. Cost: a stall's evidence doubles in size and upload time. Alternative: drop the `DOTNET_` variables where WER is armed; cost: createdump's diagnostics go, and a runtime fail-fast leaves no dump on any runner where WER is not armed (an old home image).
4. **The shell gate captures no crash dump on any runner** (no `DOTNET_` variable, no WER arm, `W:1383-1465`). Recommended: out of scope, with one `RB` sentence (Design 7): a crash in a job other than the app job and the shards leaves its dump in `C:\slate-dumps` on a VM deleted with the job, so nobody looks for it in an artifact. Cost: none now. Alternative: a #1955 line.
5. **Build-time dumps on a home VM (m8).** Recommended: publish what the collect step finds, with `persist-credentials: false` on both checkouts and the census holding it (Design 6), and the residual in `not delivered`. Cost: a Build crash's full dump is public; it holds no token and no secret, and the token is `contents: read` on a public repository (`W:192-193`). Alternative: the collect step moves only dumps written after the arm step (the Test window), and leaves earlier ones on the VM. Cost: a Build crash's evidence is lost at home, and the job keeps its token on disk unless both are done.
6. **Where else CD32's record is pointed at (m12).** Recommended: one line in AGENTS.md "Dependencies" naming the runbook's dated record, because AGENTS.md is where the cooldown and its exceptions are stated and where the next agent who sees `python-version: '3.13'` in a mac lane looks. Cost: an edit to the project's instruction file, which the lead may want the owner to see first. Alternative: the plan's §3.1 CD32 row records the path at close-out, and AGENTS.md is untouched; cost: the record is found only by someone who reads the plan.

## Red team record

One Opus red team at xhigh on the first draft, 2026-11-29, against d265f778 (`redteam-spec-report.md`: 1 blocker, 3 majors, 12 minors, 6 nits). Each finding was checked against the code; all taken, with one direction changed where the code disagreed:

- B1 (the collect script does not parse): taken. The folder list is `@(@(foreach …) | Sort-Object -Unique)`; P8 parses `S` on the Linux lane, `ST` runs it on Windows in every app job, and B1's form is P8's mutation.
- M1 (the logic was held by text only): taken as the larger option, by Principal U's direction: `S` holds the arm and collect logic and the four steps call it. **Changed from the direction**: Principal U asked for behavioural Pester facts against `TestRegistry:` and `TestDrive` in the suite `WRT` runs, if that lane is Windows. It is not (`WRT:78`, `ubuntu-latest`), and no Windows CI runner has Pester 5 for a job step. So the behavioural facts are `ST`, run on real Windows in the app job's device-state step (the red team's option (b)), with HKCU key roots in place of `TestRegistry:`; `GT` keeps the parse and cross-file facts on Linux, and `WRT` gains `S`'s path. The census pins the calls, their places, the device-state line and the guard.
- M2 (the gather was held by text only): taken. The gather is four module functions with Windows Pester facts on `TestRegistry:` and `TestDrive` (P7, local, quoted in the PR body), the asserts are tested on data on Linux (P6), and `-VerifyOnly` is added at the cost Design 3 states.
- M3 (nothing shows a shard capturing a native fail-fast): taken. The shard's probe runs the native crasher first, then the runtime one, and owner step 8 names both.
- m1 and F2: taken at all six sites, with the drain's step 1 noting the mode before it flips to `namespace`.
- m2: taken. The owner's steps use `RB`'s own numbers; the probe is part of step 8, so step 9 keeps its number and `:1159` still holds.
- m3, m4: taken (step 4's proof; step 8's runtime download expected until CB-44, the acceptance line under step 9, the branch dispatch kept as `RB` has it).
- m5: taken (no deny entries, runner's entry not inherit-only, `Get-ChildItem -Force` for files and folders, `GetAccessRules` with SIDs).
- m6: taken in `S` (one `try`, then `exit 0`, and a case for a `DumpFolder` that is not a path).
- m7: taken in P4, with its planted teeth.
- m8: taken as Design 6 and Call 5: `persist-credentials: false` with a census assert; the arm cannot be confined to the Test steps on a home VM, and the residual is a `not delivered` line.
- m9, m10, m11: taken (the probe's 5-minute limits and timings; `testhost.exe` seeded into an unwritable folder; the Goal names the shards' change on Namespace).
- m12: taken (the wording; where else it is pointed at is Call 6).
- n1 to n6: taken (hashtables, the export list and the 5.1 fact; `Live` text in the census; the two Test step comments; the plan rows at close-out; P7's local run quoted; the probe's undo step).
- The red team's four views on the Calls are folded into Calls 1 to 4.

## What delivery changed (the build, 2026-11-30, head e9287671)

- **The lead's rulings of 2026-11-29**, all folded: the M1 departure accepted; Calls 1 to 4 and `-VerifyOnly` taken; Call 5 the alternative: the arm step records the start of the test window beside the results folder (`<results>.wer-armed-at`, outside every upload), and the collect step moves only dumps whose last write is at or after it, leaving a Build process's dump on the VM with a line that says so; `persist-credentials: false` kept on both checkouts with its census assert. Call 6: AGENTS.md untouched; the CD32 line for the plan's row is `cd32-plan-line.md`.
- **The probe's vehicle.** The patch against `windows.yml` is 84,581 bytes, over GitHub's 65,536-character limit for a pull request body (most of it is the deleted jobs). The PR body therefore carries the generator, `tools\make-probe.ps1` (about 12 KB): it builds the probe's `windows.yml` from that day's committed file, keeping the router and the two jobs' named steps as they are on that commit, and stops when a job or step it names is gone, which is the "fails loudly" property the red team asked of the patch. The patch and the generated file stay in the principal's working notes (`probe\`). Both parse: the YAML loads with PyYAML, and every `run:` block parses as PowerShell. The crasher compiles (an apphost named `SlateWindows.Tests.exe`); it was not run here.
- **A defect in the script, found by its own facts** (the chunk's own feature, so fixed on the branch, not a find on the way): `New-Item -ItemType Directory -Force` neither throws nor makes the folder when a file stands in its path, and a `Move-Item` into a missing folder would rename the dump to the folder's name. The script now checks the results folder exists after making it, and moves each dump to an explicit file path.
- **The Python helpers** change a key's deny entries through a .NET handle opened with `ChangePermissions, ReadKey` only: `Set-Acl` opens the key for writing, which the deny entry itself refuses, so the first cleanup left three case trees behind (removed by hand with the same .NET approach, `tools\remove-slatetests-keys.ps1`; `HKCU\Software\SlateTests` absent after every run since). The folder deny is `(WD,AD)`: icacls's `W` also denies SYNCHRONIZE, which listing the folder needs.
- **P4's no-workflow fact** caught a comment of this branch's own that named the folder in `windows.yml`; the comment now says "a folder of its own".
- **Mutations**: 60 run (`mutation-table.md`): 59 red at the facts named, S12 (`exit 0` removed) green as an equivalent mutant. C1c (the shard's arm removed) is caught by the arm theory's shard row rather than the arming-jobs fact, because the shard's collect step still names the script; C4 (a third job naming the script) is that fact's real-workflow mutation.
- **Counts**: the runner Pester suite 572 (536 on main plus 36 new; Golden 73, Workflows 104 unchanged); `test_wer_dumps.py` 13; the census 24 (18 on main).
- **Not measured** (Call 5's offer): what a Build-time dump can and cannot contain. Not attempted.
- **Pre-existing, untouched**: `HKCU\Software\Pester\2gl3`, an empty key last written 2026-10-10.

### The diff red team's fold and the probe (2026-11-30, ace6b1e2 and the merge 3c27dcb1)

- **M1, the key WER reads**: a Golden fact holds the script's `-KeyRoot` default (read from its AST) and the build's hive path to the key provisioning writes. Red under the red team's `LocalDump` mutation (G20) and under the same change to the module (G21).
- **m1**: the "exactly one SDK" check stays, with the true reason (the image holds what `versions.json` pins and nothing more; an SDK beside the pin is an install no pin names, inside its cooldown if newer). The red team measured that `rollForward: patch` picks the pin beside a newer SDK; the old comments said the opposite.
- **m2**: Collect without the arm's stamp prints a plain line and warns once per dump it leaves (red first: two new Python facts failed on the old script).
- **m3**: a step "End the build servers before the test window (#1903)" (`dotnet build-server shutdown`) directly before each arm step, held by a census theory (red first on the old workflow). In the app job it also ends the servers the contract 38 ledger check's `dotnet test` starts after Build.
- **m4**: the mutation count corrected (57 rows, 56 red, 1 equivalent before the fold).
- **m5, n1, n5**: the runbook's step 8 names the generator and its command, step 3 its proof and rollback, and CD32's record the home Mac's two pilot steps.
- **Nits**: n2, the no-workflow fact reads only the workflow and action files in `windows-runner-tests.yml`'s path list, which hold every job that can run on a home VM; n3, a Python fact for the `%25` encoding; n4, the generator stops on a missing `steps:` or `env:` block or fewer than four `DOTNET_` variables; n6, `Invoke-GoldenVerify` is held above the `-VerifyOnly` block; n7, the PR body's contract-register line.
- **The probe**, run 46392742087 on Namespace (generated from 3c27dcb1, throwaway branch `claude/plan-47-cb43-probe`, deleted after): app job on `nsc-runner-08ms78o0iveni`, shard 0 on `nsc-runner-jkil1a7tkn25i`. Both arm steps read back `SlateWindows.Tests.exe` from the seeded image key and warned for `testhost.exe` (its folder refused the write check) and `dotnet.exe` (type 1). App job: the native crasher exited `0xC0000602` in 0.4 s, createdump wrote nothing, the collect step moved `SlateWindows.Tests.exe.8684.dmp` (93,481,669 bytes) from `C:\slate-dumps`, and `slate-windows-app-results-46392742087-1` uploaded it (1 file, 37,516,131 bytes). Shard 0: the native crasher exited `0xC0000602`; the runtime crasher exited `0x80131623`, with createdump's `crash-SlateWindows.Tests.exe-7076.dmp` (93,516,559 bytes) **and** WER's `SlateWindows.Tests.exe.7076.dmp` (93,647,931 bytes); the collect step moved both WER dumps (5596, 7076), and `slate-windows-model-evidence-46392742087-0-1` uploaded 3 files (112,584,614 bytes). So M3 holds: WER also dumps a runtime fail-fast, the double dump Call 3 accepted. The seed was undone in both jobs.

### The merge (2026-11-30)

Merged as #2117, pinned to 506fa7be, as f46dfe88. #1903 and #1614 stay open: #1903 ends on the owner's probe on a rebuilt home VM (CD31), #1614 at CB-44 (CD33).

- **The judge round (506fa7be).** The lead's merge judge read cf75c681: MERGE, 0/0/4/8 (its report is in the lead's working notes). Taken, each red first: M1, measured (`dotnet build-server shutdown` exits 1 when a server refuses; three other failure shapes exit 0): the end step runs through `wer-dumps.ps1 -Action EndBuildServers`, which leaves a `<results>.build-servers-left` marker unless the shutdown exits 0, and then the arm writes no key and the collect moves nothing (the arm's skip is a departure the lead accepted: on Namespace WER writes straight into the uploaded folder); M4, the probe generator committed as `ci/windows-runner/golden/make-wer-probe.ps1` with a Golden fact that builds the probe from HEAD, and the runbook's step 8 naming it; N2, N3, N7 and N8. M2 filed as #2118 (the image's SDK archive is not hash-checked; recommends CB-44 carry the image's side). The delta judge: MERGE, two carried minors and seven nits; D1, D2, D3, M3, N1, N4, N5 and N6 on #1955 (comment 7279337474).
- **Wrong in this spec, corrected in delivery:** the reason for "exactly one SDK" (`rollForward: patch` picks the pin beside a newer SDK); the patch was too large for a PR body, so the generator was carried and then committed; F2 needed six runbook sites; the bare build-server shutdown step could fail a job (M1).
- **Not verified:** the owner's part (the rebuild, the `home-only` run, #1903's probe on a rebuilt home VM); WER for a limited user and `DontShowUI` on a client build; the gathers on a real sealed disk; a local whole Windows unit run at the final head (the lane's app job ran the whole project green at 506fa7be; the local run at e9287671 stands); a probe run of the committed generator (run 46392742087 used its first version); a real build server refusing on a CI runner.
- **Owner's steps** in plain words: `owner-steps.md`, in the principal's working notes and sent to the owner.
