# Copyright (C) 2026 Cory Joseph
# SPDX-License-Identifier: AGPL-3.0-or-later
#
# #1903's probe: the one proof that Windows writes a test process's dump on a
# rebuilt home VM, run at step 8 of the runbook's "Refreshing the golden
# image" (docs/runbooks/self-hosted-windows-runner.md). It writes a probe
# windows.yml from a committed one: the router, and the app and model shard
# jobs with only the steps the probe needs, copied as they are on that commit,
# plus its PROBE steps. Each job builds a process named SlateWindows.Tests.exe
# that fails fast outside the runtime, ends the build servers, arms, runs the
# process in place of the tests, collects and uploads; shard 0 also fails fast
# through the runtime. It stops when a job or step it copies is gone
# (Golden.Tests.ps1 runs it on every change to the runner's code or workflow).
#
#   pwsh -NoProfile -File ci/windows-runner/golden/make-wer-probe.ps1 -Repo . -Ref origin/main -OutDir <a folder>
#
# Copy <a folder>\windows.yml over .github/workflows/windows.yml on a
# throwaway branch, push it, and dispatch windows.yml on that branch. Where a
# runner's name does not start slate-win- (Namespace), the seed steps write the
# keys as the image would and refuse the runner's writes, so the arm takes the
# read-back a home VM takes, and the undo step removes them. <a folder> also
# gets a/.github/workflows/windows.yml (the committed one, byte for byte) and
# b/.github/workflows/windows.yml (the probe), and wer-probe.patch, the change
# between them. git writes the patch with a/ and b/ headers and three lines
# of context, so it applies to the a/ copy, and runs none of the developer's
# tools for it: no external diff, and no textconv, filter or diff driver,
# whether the developer's settings or a repository around <a folder> name them.

[CmdletBinding(PositionalBinding = $false)]
param(
    [string] $Repo = (Join-Path $PSScriptRoot '..' '..' '..'),
    [string] $Ref = 'origin/main',
    [Parameter(Mandatory)] [string] $OutDir
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
# git's output is read as UTF-8, so the committed file's bytes reach the a/ copy whatever code page this console has.
# The console's own encoding comes back after each read, so a caller that runs this with & decodes as it did.
$consoleEncoding = [Console]::OutputEncoding
try {
    [Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
    $text = (git -C $Repo show "${Ref}:.github/workflows/windows.yml") -join "`n"
    $showExit = $LASTEXITCODE
} finally {
    [Console]::OutputEncoding = $consoleEncoding
}
if ($showExit -ne 0) { throw "git could not read .github/workflows/windows.yml at $Ref in $Repo (exit $showExit)" }
$lines = $text -split "`n"

function Get-JobRange([string]$Job) {
    $start = [array]::IndexOf($lines, "  ${Job}:")
    if ($start -lt 0) { throw "no job $Job" }
    $end = $start + 1
    while ($end -lt $lines.Count -and $lines[$end] -notmatch '^  [A-Za-z0-9_-]+:\s*$' -and $lines[$end] -notmatch '^\S') { $end++ }
    # Trailing comment lines introduce the next job.
    while ($end - 1 -gt $start -and ($lines[$end - 1] -match '^\s*#' -or $lines[$end - 1] -notmatch '\S')) { $end-- }
    return @($start, $end)
}
function Get-Job([string]$Job) { $r = Get-JobRange $Job; $lines[$r[0]..($r[1] - 1)] -join "`n" }
function Get-JobHeader([string]$Job) {
    $r = Get-JobRange $Job
    $steps = [array]::IndexOf($lines, '    steps:', $r[0])
    if ($steps -lt 0 -or $steps -ge $r[1]) { throw "no steps: line in $Job" }
    $lines[$r[0]..$steps] -join "`n"
}
function Get-Step([string]$Job, [string]$Name) {
    $r = Get-JobRange $Job
    $start = -1
    for ($i = $r[0]; $i -lt $r[1]; $i++) { if ($lines[$i] -eq "      - name: $Name") { $start = $i; break } }
    if ($start -lt 0) { throw "no step '$Name' in $Job" }
    $end = $start + 1
    while ($end -lt $r[1] -and $lines[$end] -notmatch '^      (- |#)' -and $lines[$end] -match '^(        |\s*$)') { $end++ }
    while ($end - 1 -gt $start -and $lines[$end - 1] -notmatch '\S') { $end-- }
    $lines[$start..($end - 1)] -join "`n"
}
# The test step's createdump variables, so a runtime fail-fast dumps as it would in the tests.
function Get-Env([string]$Job, [string]$Name) {
    $step = (Get-Step $Job $Name) -split "`n"
    $at = [array]::IndexOf($step, '        env:')
    if ($at -lt 0) { throw "no env: block in $Job's step '$Name'" }
    $out = @('        env:')
    for ($i = $at + 1; $i -lt $step.Count -and $step[$i] -match '^          '; $i++) { if ($step[$i] -match 'DOTNET_') { $out += $step[$i] } }
    if ($out.Count -lt 5) { throw "$Job's step '$Name' sets $($out.Count - 1) DOTNET_ dump variables, not the four the probe copies" }
    $out -join "`n"
}

$top = $text.Substring(0, $text.IndexOf("`njobs:`n") + 7)
$build = @'
      - name: PROBE build a process named SlateWindows.Tests.exe that fails fast (#1903)
        run: |
          $dir = '${{ runner.temp }}\wer-probe'
          New-Item -ItemType Directory -Force $dir | Out-Null
          Copy-Item global.json $dir
          Set-Content -LiteralPath "$dir\crash.csproj" -Value '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework><AssemblyName>SlateWindows.Tests</AssemblyName></PropertyGroup></Project>'
          Set-Content -LiteralPath "$dir\Program.cs" -Value @(
            'using System;'
            'using System.Runtime.InteropServices;'
            'static class Probe {'
            '  [DllImport("kernel32.dll")] static extern void RaiseFailFastException(IntPtr record, IntPtr context, uint flags);'
            '  static void Main(string[] args) {'
            '    if (args.Length > 0 && args[0] == "runtime") Environment.FailFast("#1903 probe: a runtime fail-fast");'
            '    RaiseFailFastException(IntPtr.Zero, IntPtr.Zero, 0);'
            '  }'
            '}')
          dotnet build "$dir\crash.csproj" -c Release -o "$dir\out" --nologo
          if ($LASTEXITCODE -ne 0) { throw "the probe's build exited $LASTEXITCODE" }
          Get-Item "$dir\out\SlateWindows.Tests.exe" | Format-List FullName, Length | Out-String | Write-Host
'@
$seed = @'
      - name: PROBE seed the keys as the image would, and refuse this runner's writes (#1903)
        if: ${{ !startsWith(runner.name, 'slate-win-') }}
        run: |
          $sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
          foreach ($dir in 'C:\slate-dumps', 'C:\slate-dumps-denied') {
            New-Item -ItemType Directory -Force $dir | Out-Null
            & icacls.exe $dir /inheritance:r /grant 'Administrators:(OI)(CI)F' /grant 'SYSTEM:(OI)(CI)F' /grant "*${sid}:(OI)(CI)M" | Out-Null
            if ($LASTEXITCODE -ne 0) { throw "icacls exited $LASTEXITCODE for $dir" }
          }
          # A full dump into a folder this runner cannot write: the read-back must refuse it.
          & icacls.exe 'C:\slate-dumps-denied' /deny "*${sid}:(WD,AD)" | Out-Null
          if ($LASTEXITCODE -ne 0) { throw "icacls exited $LASTEXITCODE for the deny" }
          $root = 'HKLM:\SOFTWARE\Microsoft\Windows\Windows Error Reporting\LocalDumps'
          foreach ($seed in @(@('SlateWindows.Tests.exe', 'C:\slate-dumps', 2), @('testhost.exe', 'C:\slate-dumps-denied', 2), @('dotnet.exe', 'C:\slate-dumps', 1))) {
            $key = "$root\$($seed[0])"
            New-Item -Path $key -Force | Out-Null
            New-ItemProperty -Path $key -Name DumpFolder -PropertyType ExpandString -Value $seed[1] -Force | Out-Null
            New-ItemProperty -Path $key -Name DumpType -PropertyType DWord -Value $seed[2] -Force | Out-Null
            New-ItemProperty -Path $key -Name DumpCount -PropertyType DWord -Value 4 -Force | Out-Null
          }
          # As a limited runner: Everyone is denied a new key under LocalDumps and
          # any change to the three keys; a deny binds an administrator too.
          $hklm = [Microsoft.Win32.Registry]::LocalMachine
          $sub = 'SOFTWARE\Microsoft\Windows\Windows Error Reporting\LocalDumps'
          function Add-Deny([string]$Path, [string]$Rights) {
            $key = $hklm.OpenSubKey($Path, [Microsoft.Win32.RegistryKeyPermissionCheck]::ReadWriteSubTree, [Security.AccessControl.RegistryRights]'ChangePermissions, ReadKey')
            try {
              $acl = $key.GetAccessControl()
              $acl.AddAccessRule([Security.AccessControl.RegistryAccessRule]::new([Security.Principal.SecurityIdentifier]::new('S-1-1-0'), [Security.AccessControl.RegistryRights]$Rights, 'None', 'None', 'Deny'))
              $key.SetAccessControl($acl)
            } finally { $key.Dispose() }
          }
          Add-Deny $sub 'CreateSubKey'
          foreach ($exe in 'SlateWindows.Tests.exe', 'testhost.exe', 'dotnet.exe') { Add-Deny "$sub\$exe" 'SetValue, CreateSubKey, Delete' }
          # The self-check: a write is refused, and a read is not.
          $opened = $false
          try { $hklm.OpenSubKey("$sub\SlateWindows.Tests.exe", $true).Dispose(); $opened = $true } catch [System.Security.SecurityException], [System.UnauthorizedAccessException] { }
          if ($opened) { throw 'PROBE: the deny did not refuse a write' }
          Get-ItemProperty -LiteralPath "$root\SlateWindows.Tests.exe" | Format-List DumpFolder, DumpType, DumpCount | Out-String | Write-Host
          Write-Host 'PROBE: seeded as the image would; this runner cannot write the keys'
'@
$undo = @'
      - name: PROBE undo the seed
        if: ${{ always() && !startsWith(runner.name, 'slate-win-') }}
        run: |
          $hklm = [Microsoft.Win32.Registry]::LocalMachine
          $sub = 'SOFTWARE\Microsoft\Windows\Windows Error Reporting\LocalDumps'
          foreach ($path in @($sub) + @('SlateWindows.Tests.exe', 'testhost.exe', 'dotnet.exe' | ForEach-Object { "$sub\$_" })) {
            $key = $hklm.OpenSubKey($path, [Microsoft.Win32.RegistryKeyPermissionCheck]::ReadWriteSubTree, [Security.AccessControl.RegistryRights]'ChangePermissions, ReadKey')
            if (-not $key) { continue }
            try {
              $acl = $key.GetAccessControl()
              foreach ($rule in @($acl.GetAccessRules($true, $false, [Security.Principal.SecurityIdentifier]) | Where-Object { $_.AccessControlType -eq 'Deny' })) { [void]$acl.RemoveAccessRule($rule) }
              $key.SetAccessControl($acl)
            } finally { $key.Dispose() }
          }
          foreach ($exe in 'SlateWindows.Tests.exe', 'testhost.exe', 'dotnet.exe') { Remove-Item -LiteralPath "HKLM:\$sub\$exe" -Force -ErrorAction SilentlyContinue }
          foreach ($dir in 'C:\slate-dumps', 'C:\slate-dumps-denied') {
            if (Test-Path -LiteralPath $dir) { & icacls.exe $dir /reset /T /C | Out-Null; Remove-Item -LiteralPath $dir -Recurse -Force }
          }
          Write-Host 'PROBE: the seed is undone'
'@
# The test step, in place of the tests: the process fails fast in each mode, and the step fails as it would after a crash.
function Get-Crash([string]$Name, [string[]]$Modes, [string]$Env) {
    $run = @("      - name: $Name", '        timeout-minutes: 5', $Env, '        run: |',
        "          `$exe = '`${{ runner.temp }}\wer-probe\out\SlateWindows.Tests.exe'",
        "          foreach (`$mode in $(($Modes | ForEach-Object { "'$_'" }) -join ', ')) {",
        '            $clock = [Diagnostics.Stopwatch]::StartNew()',
        '            & $exe $mode',
        '            Write-Host ("PROBE: SlateWindows.Tests.exe ({0}) exited 0x{1:X8} after {2:N1} s" -f $mode, $LASTEXITCODE, $clock.Elapsed.TotalSeconds)',
        '          }',
        '          # As a test step a process failed in: the always and failure paths run as after a real crash.',
        '          exit 1')
    $run -join "`n"
}
function Get-List([string]$Folder) {
    @('      - name: PROBE list what the upload takes', '        if: ${{ always() }}',
        "        run: Get-ChildItem -LiteralPath '`${{ runner.temp }}\$Folder' -Recurse -File -Force | Format-Table Name, Length -AutoSize | Out-String -Width 200 | Write-Host") -join "`n"
}

$end = 'End the build servers before the test window (#1903)'
$arm = 'Arm Windows Error Reporting dumps for the test processes (#1826)'
$collect = 'Collect the Windows Error Reporting dumps the image armed (#1903)'
$app = 'windows'
$shard = 'windows-model-shard'
$appJob = @(
    (Get-JobHeader $app)
    (Get-Step $app 'Record the runner')
    (Get-Step $app 'Checkout')
    (Get-Step $app 'Start fetching the .NET SDK')
    (Get-Step $app 'Set up .NET 10')
    (Get-Step $app 'Record the .NET SDK')
    $build.TrimEnd()
    $seed.TrimEnd()
    (Get-Step $app $end)
    (Get-Step $app $arm)
    (Get-Crash 'Test' @('native') (Get-Env $app 'Test'))
    (Get-Step $app $collect)
    (Get-List 'slate-app-results')
    (Get-Step $app 'Upload app test results and hang evidence')
    $undo.TrimEnd()
) -join "`n`n"
$shardHeader = (Get-JobHeader $shard).Replace('        shard: [0, 1]', '        shard: [0]')
if ($shardHeader -notmatch 'shard: \[0\]') { throw 'the shard matrix was not narrowed to shard 0' }
$shardJob = @(
    $shardHeader
    (Get-Step $shard 'Record the runner')
    (Get-Step $shard 'Checkout')
    (Get-Step $shard 'Start fetching the .NET SDK')
    (Get-Step $shard 'Set up .NET 10')
    (Get-Step $shard 'Record the .NET SDK')
    $build.TrimEnd()
    $seed.TrimEnd()
    (Get-Step $shard $end)
    (Get-Step $shard $arm)
    (Get-Step $shard 'Create the model results folder')
    (Get-Crash 'Test (the Connections model)' @('native', 'runtime') (Get-Env $shard 'Test (the Connections model)'))
    (Get-Step $shard 'Show where each model family stopped')
    (Get-Step $shard $collect)
    (Get-List 'slate-model-results')
    (Get-Step $shard "Upload a failed attempt's model evidence")
    $undo.TrimEnd()
) -join "`n`n"
$probe = $top + "`n" + (Get-Job 'changes') + "`n`n" + (Get-Job 'route') + "`n`n" + $appJob + "`n`n" + $shardJob + "`n"

New-Item -ItemType Directory -Force $OutDir | Out-Null
# .NET resolves a relative path against the process's folder, not PowerShell's.
$OutDir = (Resolve-Path -LiteralPath $OutDir).ProviderPath
$before = Join-Path $OutDir 'a' '.github' 'workflows'
$after = Join-Path $OutDir 'b' '.github' 'workflows'
New-Item -ItemType Directory -Force $before, $after | Out-Null
[IO.File]::WriteAllText((Join-Path $before 'windows.yml'), $text + "`n")
[IO.File]::WriteAllText((Join-Path $after 'windows.yml'), $probe)
[IO.File]::WriteAllText((Join-Path $OutDir 'windows.yml'), $probe)
# The diff runs in a folder of its own, where git finds no repository: a repository's .gitattributes or
# .git/info/attributes could name a clean filter to run, and its config could set the diff. GIT_CEILING_DIRECTORIES
# stops git's search at the folder, so a repository around -OutDir is not found, and GIT_DIR, GIT_WORK_TREE,
# GIT_COMMON_DIR and GIT_ATTR_SOURCE, which name one whatever the folder (a git hook sets GIT_DIR), are cleared.
# An empty attributes file stands for the developer's own, and GIT_ATTR_NOSYSTEM drops the system one. The default
# driver needs no attribute, so --no-textconv stops its diff.default.textconv, and --text keeps diff.default.binary and
# core.bigFileThreshold from turning the patch into "Binary files differ". GIT_DIFF_OPTS overrides even --unified on
# the command line, and diff.context would set the context: a patch with no context does not apply.
$stage = Join-Path $OutDir ".diff-$([guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory $stage | Out-Null
Copy-Item -Recurse -LiteralPath (Join-Path $OutDir 'a'), (Join-Path $OutDir 'b') -Destination $stage
$attributes = Join-Path $stage 'attributes'
[IO.File]::WriteAllText($attributes, '')
$cleared = 'GIT_DIR', 'GIT_WORK_TREE', 'GIT_COMMON_DIR', 'GIT_ATTR_SOURCE', 'GIT_DIFF_OPTS'
$saved = @{}
# PowerShell passes $null to a .NET call as an empty string, which leaves a variable set, so Remove-Item and Set-Item
# change the environment here.
foreach ($name in $cleared + 'GIT_CEILING_DIRECTORIES', 'GIT_ATTR_NOSYSTEM') {
    $saved[$name] = [Environment]::GetEnvironmentVariable($name)
}
Push-Location $stage
try {
    foreach ($name in $cleared) { Remove-Item -LiteralPath "env:$name" -ErrorAction Ignore }
    $env:GIT_CEILING_DIRECTORIES = $OutDir
    $env:GIT_ATTR_NOSYSTEM = '1'
    [Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
    # The paths already start a/ and b/, so the prefixes are empty; set here, they hold against diff.noprefix,
    # diff.mnemonicPrefix, diff.srcPrefix and diff.dstPrefix.
    $patch = git -c "core.attributesFile=$attributes" diff --no-index --no-color --no-ext-diff --no-textconv --text --unified=3 --src-prefix= --dst-prefix= a/.github/workflows/windows.yml b/.github/workflows/windows.yml
    $diffExit = $LASTEXITCODE
} finally {
    Pop-Location
    [Console]::OutputEncoding = $consoleEncoding
    foreach ($name in $saved.Keys) {
        if ($null -eq $saved[$name]) { Remove-Item -LiteralPath "env:$name" -ErrorAction Ignore } else { Set-Item -LiteralPath "env:$name" -Value $saved[$name] }
    }
    Remove-Item -LiteralPath $stage -Recurse -Force
}
# 1 is the files differing, which they do; anything else is git failing, and the patch is not what it says.
if ($diffExit -ne 1) { throw "git diff exited $diffExit, not 1 (the files differ), so wer-probe.patch was not written" }
$patch = $patch -join "`n"
[IO.File]::WriteAllText((Join-Path $OutDir 'wer-probe.patch'), $patch + "`n")
"probe lines: $(($probe -split "`n").Count); patch lines: $(($patch -split "`n").Count)"
