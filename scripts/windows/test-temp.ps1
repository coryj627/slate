# Copyright (C) 2026 Cory Joseph
# SPDX-License-Identifier: AGPL-3.0-or-later
#
# The temp folder a home VM's test steps write in. The tests make, save and
# delete thousands of small vaults in %TEMP%, and on a home VM the job's cache
# disk is a faster place for them than the system disk: one slice of the
# Connections model took 79 ms a case there against 105 ms (run 52557963703).
#
#   -Action Use    points TEMP and TMP, for the steps after this one, at a new
#                  empty folder on the cache disk, after deleting what an
#                  earlier job left there.
#   -Action Clear  gives the old folder back and deletes the new one. A trusted
#                  main run's cache disk is merged into the lane's parent, so
#                  a file left on it would stay.
#
# Only a home VM's guest sets SLATE_CACHE_ROOT; elsewhere both do nothing.
# ci/windows-runner/tests/TestTemp.Tests.ps1 runs this script.
param([Parameter(Mandatory)][ValidateSet('Use', 'Clear')][string]$Action)

$ErrorActionPreference = 'Stop'
$root = $env:SLATE_CACHE_ROOT
if (-not $root) {
    Write-Host "no home cache disk: the temp folder stays $([IO.Path]::GetTempPath())"
    exit 0
}
$folder = Join-Path $root 'test-temp'

function Remove-Folder {
    # A process that has just ended can hold a file for a moment. What stays
    # after that is a warning, not a failure: the tests' result stands, and
    # the next job deletes it. The delete never follows a link.
    for ($try = 1; $try -le 5 -and (Test-Path -LiteralPath $folder); $try++) {
        if ($try -gt 1) { Start-Sleep -Seconds 1 }
        try { Remove-Item -LiteralPath $folder -Recurse -Force } catch { $problem = $_.Exception.Message }
    }
    if (Test-Path -LiteralPath $folder) { Write-Host "::warning::$folder is not empty: $problem" }
}

if ($Action -eq 'Use') {
    if (-not (Test-Path -LiteralPath $root -PathType Container)) { throw "the cache disk's folder $root is missing" }
    Remove-Folder
    # A name of its own, so a file that could not be deleted is never in it.
    $dir = Join-Path $folder ([guid]::NewGuid().ToString('N').Substring(0, 8))
    New-Item -ItemType Directory -Path $dir | Out-Null
    Add-Content -LiteralPath $env:GITHUB_ENV -Value "SLATE_TEMP_BEFORE=$env:TEMP", "TEMP=$dir", "TMP=$dir"
    Write-Host "the temp folder is $dir"
} else {
    if ($env:SLATE_TEMP_BEFORE) {
        Add-Content -LiteralPath $env:GITHUB_ENV -Value "TEMP=$env:SLATE_TEMP_BEFORE", "TMP=$env:SLATE_TEMP_BEFORE"
        # This process too, so it holds nothing under the folder it deletes.
        $env:TEMP = $env:TMP = $env:SLATE_TEMP_BEFORE
    }
    Remove-Folder
}
