# Copyright (C) 2026 Cory Joseph
# SPDX-License-Identifier: AGPL-3.0-or-later
#
# #1826, #1903: Windows Error Reporting's LocalDumps for the test processes,
# the job's half. A test process that fails fast outside the runtime (exit
# 0xC0000602) never reaches the runtime's createdump, but WER still sees it,
# and its LocalDumps keys write a full dump of the process.
#
#   pwsh -NoProfile -File wer-dumps.ps1 -Action EndBuildServers -Results <folder>
#   pwsh -NoProfile -File wer-dumps.ps1 -Action Arm             -Results <folder>
#   pwsh -NoProfile -File wer-dumps.ps1 -Action Collect         -Results <folder>
#
# EndBuildServers, directly before the arm: the test window is a time, not a
# set of processes, so this ends the build servers (MSBuild nodes, the
# compiler servers, each a dotnet.exe the keys arm) that would otherwise live
# on into it, with `dotnet build-server shutdown`, given -ShutdownSeconds and
# no console window. Only an exit 0 in that time writes the proof the arm and
# the collect require, a marker beside -Results. Anything else (exit 1 when a
# server does not end, measured on SDK 10.0.404; a shutdown that outlives the
# bound, which is ended; a step that stops part way) leaves no proof and a
# marker with the reason: this warns, and the arm writes no key and the
# collect moves no dump, so no build server's memory is published.
#
# Arm, before the test step: records the test processes already running and
# the dumps already in the folders the keys name and in a staging folder
# beside -Results (<results>.wer-staging, outside every upload; an earlier run
# on the machine may have left dumps there), then writes the keys, full dumps
# into that staging folder, where the runner can write HKLM (Namespace's
# runner is an administrator). Where it cannot (a home VM's runner is a
# limited user), it reads back what the golden image armed: a full dump into
# a folder this runner can write. Either way it records when the test window
# began, beside -Results, as its last write; an earlier stamp goes before its
# first write, so an arm that stops part way leaves no stamp.
#
# Collect, after the test step: moves each dump WER wrote in the test window
# from the folders the keys name (the staging folder, or the image's) into
# -Results, which the job uploads. A dump written before the window stays
# where it is, and so does one the arm found there or whose process was
# running at the arm (WER names a dump <exe>.<pid>.dmp): on a home VM the
# image arms from boot, and a Build process's memory is not published (the
# plan lead's ruling, 2026-11-29). A dump that stays in the staging folder is
# never uploaded, and goes with the job's temporary folder.
#
# It never fails the job: each problem is a ::warning:: line, and it exits 0.
# -KeyRoot and -ShutdownSeconds are for its tests (scripts/tests/test_wer_dumps.py).

[CmdletBinding(PositionalBinding = $false)]
param(
    [Parameter(Mandatory)] [ValidateSet('EndBuildServers', 'Arm', 'Collect')] [string] $Action,
    [Parameter(Mandatory)] [string] $Results,
    [string] $KeyRoot = 'HKLM:\SOFTWARE\Microsoft\Windows\Windows Error Reporting\LocalDumps',
    [ValidateRange(1, 3600)] [int] $ShutdownSeconds = 120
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
    # Beside the results folder, so no upload of it carries the stamp, the
    # arm's record or the markers.
    $stamp = "$folder.wer-armed-at"
    $record = "$folder.wer-armed-before"
    $staging = "$folder.wer-staging"
    $ended = "$folder.build-servers-ended"
    $marker = "$folder.build-servers-left"
    $since = $null
    # Arm needs the folder at once; Collect only when it has a dump to move,
    # so a run that never armed has nothing to warn of here.
    function Confirm-ResultsFolder {
        New-Item -ItemType Directory -Force -Path $folder | Out-Null
        # New-Item -Force neither throws nor makes the folder when a file stands
        # in its path, and a move into a missing folder would rename the dump.
        if (-not (Test-Path -LiteralPath $folder -PathType Container)) { throw "the results folder $folder could not be made" }
    }
    # Why a build server may have lived on into the test window, or $null
    # only when the step before the arm proved that they all ended: its proof
    # is a file and no reason marker stands in any form, so a step that
    # stopped part way, or never ran, holds the arm and the collect.
    function Get-ServersLeft {
        if (Test-Path -LiteralPath $marker -PathType Leaf) {
            $reason = Get-Content -LiteralPath $marker -Raw
            if ($reason) { return $reason.Trim() }
            return 'the step before the arm gave no reason'
        }
        if ((Test-Path -LiteralPath $ended -PathType Leaf) -and -not (Test-Path -LiteralPath $marker)) { return $null }
        return 'the step before the arm did not record that they ended'
    }
    # A fault worth a warning once the arm ran; before it, only a line.
    function Write-Note([string]$Text) { if ($null -eq $since) { Write-Host $Text } else { Write-JobWarning $Text } }
    # WER reads these keys at the crash, so this reads the same ones: the
    # job's own (Namespace) or the image's (a home VM).
    function Get-NamedFolders {
        @(@(foreach ($exe in $Executables) {
                    $armed = Get-ItemProperty -LiteralPath (Join-Path $KeyRoot $exe) -ErrorAction SilentlyContinue
                    $dumpFolder = [string](Get-KeyValue $armed 'DumpFolder')
                    if ($dumpFolder) {
                        try { [IO.Path]::GetFullPath($dumpFolder).TrimEnd('\') }
                        catch { Write-Note "WER LocalDumps\$exe names a folder that is not a path ($dumpFolder): $($_.Exception.Message)" }
                    }
                }) | Sort-Object -Unique)
    }

    if ($Action -eq 'EndBuildServers') {
        Confirm-ResultsFolder
        # The reason first, then an earlier proof goes; the proof is written
        # only once every server has ended, so a step that stops part way
        # leaves the reason and no proof.
        Set-Content -LiteralPath $marker -Value 'dotnet build-server shutdown did not finish' -NoNewline
        if (Test-Path -LiteralPath $ended -PathType Leaf) { Remove-Item -LiteralPath $ended -Force }
        $code = $null
        try {
            $start = [Diagnostics.ProcessStartInfo]::new(@(Get-Command dotnet -CommandType Application)[0].Source)
            foreach ($argument in 'build-server', 'shutdown') { $start.ArgumentList.Add($argument) }
            $start.UseShellExecute = $false
            # No console window on the desktop; the output goes to this step's log.
            $start.CreateNoWindow = $true
            $start.RedirectStandardOutput = $true
            $start.RedirectStandardError = $true
            $process = [Diagnostics.Process]::Start($start)
            try {
                $streams = $process.StandardOutput.ReadToEndAsync(), $process.StandardError.ReadToEndAsync()
                if ($process.WaitForExit($ShutdownSeconds * 1000)) {
                    $code = $process.ExitCode
                    $reason = "dotnet build-server shutdown exited $code"
                } else {
                    # A shutdown that hangs would hold the job to its time limit.
                    try { $process.Kill($true) } catch { Write-Host "dotnet build-server shutdown could not be ended: $($_.Exception.Message)" }
                    $reason = "dotnet build-server shutdown did not finish within $ShutdownSeconds seconds"
                }
                foreach ($stream in $streams) {
                    if ($stream.Wait(5000) -and $stream.Result) { $stream.Result.TrimEnd() -split '\r?\n' | ForEach-Object { Write-Host $_ } }
                }
            } finally {
                $process.Dispose()
            }
        } catch {
            $code = $null
            $reason = "dotnet build-server shutdown did not run: $($_.Exception.Message)"
        }
        if ($code -eq 0) {
            Set-Content -LiteralPath $ended -Value $reason -NoNewline
            Remove-Item -LiteralPath $marker -Force
            Write-Host 'the build servers ended before the test window'
        } else {
            Set-Content -LiteralPath $marker -Value $reason -NoNewline
            Write-JobWarning "the build servers did not all end before the test window ($reason): this job arms no WER dump and collects none (#1903)"
        }
    } elseif ($Action -eq 'Arm') {
        # The earlier stamp goes before anything else is written, and the new
        # one is the last write: the collect moves nothing without a stamp, so
        # an arm that stops part way never leaves an earlier window standing
        # over a record it did not finish.
        if (Test-Path -LiteralPath $stamp) {
            try {
                [IO.File]::Delete($stamp)
                if (Test-Path -LiteralPath $stamp) { throw 'something still stands at its path' }
            } catch {
                throw "the earlier stamp $stamp could not be removed: $($_.Exception.Message)"
            }
        }
        Confirm-ResultsFolder
        # What the window must not take, recorded before it opens: the test
        # processes already running, and the dumps already in the folders the
        # keys name and in the staging folder, whatever the keys name now (a
        # clock stepped back can date one inside the window). A folder that
        # cannot be listed is recorded too, and nothing moves from it.
        $before = [Collections.Generic.List[string]]::new()
        $names = $Executables | ForEach-Object { [IO.Path]::GetFileNameWithoutExtension($_) }
        foreach ($running in @(Get-Process -Name $names -ErrorAction SilentlyContinue)) { $before.Add("running $($running.ProcessName).exe.$($running.Id)") }
        # Get-ChildItem lists nothing, without an error, in a folder it may not
        # list (PowerShell 7's enumeration skips what is inaccessible); this
        # listing throws there instead.
        $listing = [IO.EnumerationOptions]::new()
        $listing.IgnoreInaccessible = $false
        $listing.AttributesToSkip = [IO.FileAttributes]0
        foreach ($dumpFolder in @(@(Get-NamedFolders) + $staging | Sort-Object -Unique)) {
            try {
                if ($dumpFolder -ieq $folder -or -not (Test-Path -LiteralPath $dumpFolder -PathType Container)) { continue }
                foreach ($path in [IO.Directory]::GetFiles($dumpFolder, '*.dmp', $listing)) { $before.Add("present $path") }
            } catch {
                $before.Add("unlisted $dumpFolder")
            }
        }
        [IO.File]::WriteAllLines($record, $before.ToArray())
        $left = Get-ServersLeft
        $arming = $Executables
        if ($null -ne $left) {
            # A server that lived on would be dumped into -Results here, which the job uploads.
            Write-JobWarning "WER dumps are not armed: the build servers did not all end before the test window ($left), so this job writes no LocalDumps key and collects no dump (#1903)"
            $arming = @()
        }
        if ($arming.Count -gt 0) {
            # WER writes here, outside every upload, and the collect moves into
            # -Results only what passes its checks.
            New-Item -ItemType Directory -Force -Path $staging | Out-Null
            if (-not (Test-Path -LiteralPath $staging -PathType Container)) { throw "the staging folder $staging could not be made" }
        }
        foreach ($exe in $arming) {
            $key = Join-Path $KeyRoot $exe
            try {
                New-Item -Path $key -Force | Out-Null
                New-ItemProperty -Path $key -Name DumpFolder -PropertyType ExpandString -Value $staging -Force | Out-Null
                New-ItemProperty -Path $key -Name DumpType -PropertyType DWord -Value 2 -Force | Out-Null
                New-ItemProperty -Path $key -Name DumpCount -PropertyType DWord -Value 4 -Force | Out-Null
                Write-Host "WER dumps armed for $exe into $staging"
            } catch {
                $refused = $_.Exception.Message
                # A limited runner cannot write HKLM, but can read it: the
                # image may have armed this key into a folder it can write.
                # A read-back that throws is this key's warning, and the keys
                # after it are still read back.
                try {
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
                } catch {
                    Write-JobWarning "WER dumps are not armed for ${exe}: this runner cannot write HKLM ($refused), and its key could not be read back: $($_.Exception.Message) (#1903)"
                }
            }
        }
        Set-Content -LiteralPath $stamp -Value ([DateTime]::UtcNow.ToString('o', [Globalization.CultureInfo]::InvariantCulture)) -NoNewline
    } else {
        # What the arm found before the window opened.
        $known = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
        if (-not (Test-Path -LiteralPath $stamp -PathType Leaf)) {
            # A run that ended before the arm step: a dump left behind is warned
            # of below; anything else is reported, not warned.
            Write-Host "the arm step did not run (no $stamp): no dump is known to be from the test window"
        } elseif (-not (Test-Path -LiteralPath $record -PathType Leaf)) {
            # Without the record a dump cannot be told from one that was there before.
            Write-Host "the arm step did not finish (no $record): no dump is known to be from the test window"
        } else {
            $since = [DateTime]::Parse((Get-Content -LiteralPath $stamp -Raw), [Globalization.CultureInfo]::InvariantCulture, [Globalization.DateTimeStyles]::RoundtripKind)
            foreach ($line in [IO.File]::ReadAllLines($record)) { [void]$known.Add($line) }
        }
        $left = $null
        if ($null -ne $since) {
            # A build server that lived on could have been dumped in the window: nothing moves.
            $left = Get-ServersLeft
            if ($null -ne $left) { Write-Host "the build servers did not all end before the test window ($left): this job moves no WER dump" }
        }
        $named = @(Get-NamedFolders)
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
                if ($null -ne $left) {
                    Write-JobWarning "the build servers did not all end before the test window, so no WER dump moves from ${dumpFolder}: $($dumps.Count) $(if ($dumps.Count -eq 1) { 'stays' } else { 'stay' }) there (#1903)"
                    continue
                }
                if ($known.Contains("unlisted $dumpFolder")) {
                    Write-JobWarning "the arm step could not list ${dumpFolder}, so no WER dump moves from it: $($dumps.Count) $(if ($dumps.Count -eq 1) { 'stays' } else { 'stay' }) there"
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
                    if ($known.Contains("present $($dump.FullName)")) {
                        Write-Host "left $($dump.Name) in ${dumpFolder}: it was there when the test window began"
                        continue
                    }
                    if ($known.Contains("running $($dump.BaseName)")) {
                        Write-Host "left $($dump.Name) in ${dumpFolder}: its process was running when the test window began"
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
