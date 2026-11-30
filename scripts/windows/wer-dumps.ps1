# Copyright (C) 2026 Cory Joseph
# SPDX-License-Identifier: AGPL-3.0-or-later
#
# #1826, #1903: Windows Error Reporting's LocalDumps for the test processes,
# the job's half. A test process that fails fast outside the runtime (exit
# 0xC0000602) never reaches the runtime's createdump, but WER still sees it,
# and its LocalDumps keys write a full dump of the process.
#
#   pwsh -NoProfile -File wer-dumps.ps1 -Action Arm     -Results <folder>
#   pwsh -NoProfile -File wer-dumps.ps1 -Action Collect -Results <folder>
#
# Arm, before the test step: writes the keys, full dumps into -Results, where
# the runner can write HKLM (Namespace's runner is an administrator). Where it
# cannot (a home VM's runner is a limited user), it reads back what the golden
# image armed: a full dump into a folder this runner can write. Either way it
# records when the test window began, beside -Results.
#
# Collect, after the test step: moves each dump WER wrote in the test window
# from the folders the keys name into -Results, which the job uploads. A dump
# written before the window stays where it is: on a home VM the image arms
# from boot, and a Build process's memory is not published (the plan lead's
# ruling, 2026-11-29). The window is a time, not a set of processes, so the
# step before the arm ends the build servers (MSBuild nodes, the compiler
# servers) that would otherwise live on into it.
#
# It never fails the job: each problem is a ::warning:: line, and it exits 0.
# -KeyRoot is for its tests (scripts/tests/test_wer_dumps.py).

[CmdletBinding(PositionalBinding = $false)]
param(
    [Parameter(Mandatory)] [ValidateSet('Arm', 'Collect')] [string] $Action,
    [Parameter(Mandatory)] [string] $Results,
    [string] $KeyRoot = 'HKLM:\SOFTWARE\Microsoft\Windows\Windows Error Reporting\LocalDumps'
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

# dotnet test's driver, VSTest's host and the suite's own executable (xunit
# v3): the chain #1902 measured. The golden image arms the same three
# (ci/windows-runner/golden/provision-guest.ps1; Golden.Tests.ps1 holds them equal).
$Executables = @('SlateWindows.Tests.exe', 'testhost.exe', 'dotnet.exe')

function Write-JobWarning([string]$Text) {
    # GitHub decodes %25, %0D and %0A in a workflow command's data.
    Write-Host ('::warning::' + $Text.Replace('%', '%25').Replace("`r", '%0D').Replace("`n", '%0A'))
}

# A registry value, or $null where the key or the value is missing.
function Get-KeyValue($Values, [string]$Name) {
    if ($null -ne $Values -and $Values.PSObject.Properties[$Name]) { return $Values.$Name }
    return $null
}

# A registry value's kind (DWord, ExpandString, ...), or $null where the key or
# the value is missing: WER reads DumpType as a DWORD and DumpFolder as an
# expandable string, whatever a value of another kind says.
function Get-KeyValueKind([string]$Key, [string]$Name) {
    $item = Get-Item -LiteralPath $Key -ErrorAction SilentlyContinue
    if (-not $item) { return $null }
    try {
        if (@($item.GetValueNames()) -notcontains $Name) { return $null }
        return [string]$item.GetValueKind($Name)
    } finally {
        $item.Dispose()
    }
}

try {
    $folder = [IO.Path]::GetFullPath($Results).TrimEnd('\')
    # Beside the results folder, so no upload of it carries the stamp.
    $stamp = "$folder.wer-armed-at"
    # Arm needs the folder at once; Collect only when it has a dump to move,
    # so a run that never armed has nothing to warn of here.
    function Confirm-ResultsFolder {
        New-Item -ItemType Directory -Force -Path $folder | Out-Null
        # New-Item -Force neither throws nor makes the folder when a file stands
        # in its path, and a move into a missing folder would rename the dump.
        if (-not (Test-Path -LiteralPath $folder -PathType Container)) { throw "the results folder $folder could not be made" }
    }

    if ($Action -eq 'Arm') {
        Confirm-ResultsFolder
        Set-Content -LiteralPath $stamp -Value ([DateTime]::UtcNow.ToString('o', [Globalization.CultureInfo]::InvariantCulture)) -NoNewline
        foreach ($exe in $Executables) {
            $key = Join-Path $KeyRoot $exe
            try {
                New-Item -Path $key -Force | Out-Null
                New-ItemProperty -Path $key -Name DumpFolder -PropertyType ExpandString -Value $folder -Force | Out-Null
                New-ItemProperty -Path $key -Name DumpType -PropertyType DWord -Value 2 -Force | Out-Null
                New-ItemProperty -Path $key -Name DumpCount -PropertyType DWord -Value 4 -Force | Out-Null
                Write-Host "WER dumps armed for $exe into $folder"
            } catch {
                $refused = $_.Exception.Message
                # A limited runner cannot write HKLM, but can read it: the
                # image may have armed this key into a folder it can write.
                $armed = Get-ItemProperty -LiteralPath $key -ErrorAction SilentlyContinue
                $imageFolder = [string](Get-KeyValue $armed 'DumpFolder')
                $writable = $false
                $kinds = (Get-KeyValueKind $key 'DumpType') -eq 'DWord' -and (Get-KeyValueKind $key 'DumpFolder') -eq 'ExpandString'
                if ($imageFolder -and $kinds -and (Get-KeyValue $armed 'DumpType') -eq 2 -and (Test-Path -LiteralPath $imageFolder -PathType Container)) {
                    # The crashing process writes its own dump, so the check
                    # is a write and a delete as this runner.
                    $check = Join-Path $imageFolder ".slate-write-check-$PID"
                    try {
                        [IO.File]::WriteAllText($check, '')
                        Remove-Item -LiteralPath $check -Force
                        $writable = $true
                    } catch {
                        $refused += "; $imageFolder refused a write: $($_.Exception.Message)"
                    }
                }
                if ($writable) {
                    Write-Host "WER dumps armed by the image for $exe into $imageFolder (this runner cannot write HKLM: $refused)"
                } else {
                    Write-JobWarning "WER dumps are not armed for ${exe}: this runner cannot write HKLM ($refused), and the image armed no full dump into a folder it can write (#1903)"
                }
            }
        }
    } else {
        $since = $null
        if (Test-Path -LiteralPath $stamp -PathType Leaf) {
            $since = [DateTime]::Parse((Get-Content -LiteralPath $stamp -Raw), [Globalization.CultureInfo]::InvariantCulture, [Globalization.DateTimeStyles]::RoundtripKind)
        } else {
            # A run that ended before the arm step: a dump left behind is warned
            # of below; anything else is reported, not warned.
            Write-Host "the arm step did not run (no $stamp): no dump is known to be from the test window"
        }
        # A fault worth a warning once the arm ran; before it, only a line.
        function Write-Note([string]$Text) { if ($null -eq $since) { Write-Host $Text } else { Write-JobWarning $Text } }
        # WER read these keys at the crash, so this reads the same ones: the
        # job's own (Namespace) or the image's (a home VM).
        $named = @(@(foreach ($exe in $Executables) {
                    $armed = Get-ItemProperty -LiteralPath (Join-Path $KeyRoot $exe) -ErrorAction SilentlyContinue
                    $dumpFolder = [string](Get-KeyValue $armed 'DumpFolder')
                    if ($dumpFolder) {
                        try { [IO.Path]::GetFullPath($dumpFolder).TrimEnd('\') }
                        catch { Write-Note "WER LocalDumps\$exe names a folder that is not a path ($dumpFolder): $($_.Exception.Message)" }
                    }
                }) | Sort-Object -Unique)
        if ($named.Count -eq 0) { Write-Host 'no WER LocalDumps key names a folder: nothing to collect' }
        foreach ($dumpFolder in $named) {
            try {
                if ($dumpFolder -ieq $folder) {
                    Write-Host "WER writes into the results folder ($dumpFolder): nothing to move"
                    continue
                }
                if (-not (Test-Path -LiteralPath $dumpFolder -PathType Container)) {
                    Write-Note "WER LocalDumps names $dumpFolder, which is not a folder: no dump can be collected from it"
                    continue
                }
                # The filter's 8.3 matching also takes a .dmpx; the extension test does not.
                $dumps = @(Get-ChildItem -LiteralPath $dumpFolder -Filter '*.dmp' -File -Force | Where-Object { $_.Extension -eq '.dmp' })
                if ($dumps.Count -eq 0) {
                    Write-Host "no WER dump in $dumpFolder"
                    continue
                }
                foreach ($dump in $dumps) {
                    if ($null -eq $since) {
                        Write-JobWarning "left $($dump.Name) in ${dumpFolder}: the arm step did not run, so the test window is unknown"
                        continue
                    }
                    if ($dump.LastWriteTimeUtc -lt $since) {
                        Write-Host "left $($dump.Name) in ${dumpFolder}: written $($dump.LastWriteTimeUtc.ToString('o')), before the test window began at $($since.ToString('o'))"
                        continue
                    }
                    try {
                        Confirm-ResultsFolder
                        $length = $dump.Length
                        Move-Item -LiteralPath $dump.FullName -Destination (Join-Path $folder $dump.Name) -ErrorAction Stop
                        Write-Host "moved $($dump.Name) ($length bytes) from $dumpFolder"
                    } catch {
                        Write-JobWarning "cannot move $($dump.FullName) into the results: $($_.Exception.Message)"
                    }
                }
            } catch {
                Write-Note "WER dumps: cannot collect from ${dumpFolder}: $($_.Exception.Message)"
            }
        }
    }
} catch {
    Write-JobWarning "WER dumps: $Action stopped: $($_.Exception.Message)"
}
exit 0
