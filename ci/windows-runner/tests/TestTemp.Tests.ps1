# Copyright (C) 2026 Cory Joseph
# SPDX-License-Identifier: AGPL-3.0-or-later
#
# Behaviour of scripts/windows/test-temp.ps1, which gives a home VM's test
# steps a temp folder on the job's cache disk, and gives the old one back and
# empties the folder afterwards: a trusted main run's cache disk is merged into
# the lane's parent, so what stays on it stays for good. The script runs as a
# job step runs it, in a pwsh of its own, with GITHUB_ENV a file of the case's.
# Cross-platform: windows-runner-tests.yml runs it on Linux.

BeforeAll {
    $script:scriptPath = (Resolve-Path (Join-Path $PSScriptRoot '..' '..' '..' 'scripts' 'windows' 'test-temp.ps1')).Path
    $script:names = 'SLATE_CACHE_ROOT', 'SLATE_TEMP_BEFORE', 'GITHUB_ENV', 'TEMP', 'TMP'
    $script:saved = @{}
    foreach ($name in $names) { $saved[$name] = [Environment]::GetEnvironmentVariable($name) }

    # One step: runs the script, then applies what it wrote to GITHUB_ENV, as the runner does for the next step.
    function Invoke-Step([string]$Action) {
        Set-Content -LiteralPath $env:GITHUB_ENV -Value $null
        $output = @(& (Get-Process -Id $PID).Path -NoProfile -NonInteractive -File $scriptPath -Action $Action 2>&1 | ForEach-Object { "$_" })
        $code = $LASTEXITCODE
        $set = @(Get-Content -LiteralPath $env:GITHUB_ENV | Where-Object { $_ })
        foreach ($line in $set) { $name, $value = $line -split '=', 2; [Environment]::SetEnvironmentVariable($name, $value) }
        return @{ Output = $output; ExitCode = $code; Set = $set }
    }
}

AfterAll {
    foreach ($name in $names) { [Environment]::SetEnvironmentVariable($name, $saved[$name]) }
}

Describe 'test-temp.ps1' {
    BeforeEach {
        $script:case = Join-Path $TestDrive ([guid]::NewGuid().ToString('N'))
        $script:before = Join-Path $case 'before'
        $script:cache = Join-Path $case 'cache'
        New-Item -ItemType Directory -Path $before, $cache | Out-Null
        $env:GITHUB_ENV = Join-Path $case 'github-env.txt'
        $env:SLATE_CACHE_ROOT = $cache
        $env:SLATE_TEMP_BEFORE = $null
        $env:TEMP = $before
        $env:TMP = $before
        $script:folder = Join-Path $cache 'test-temp'
    }
    It 'changes nothing on a runner with no home cache disk' {
        $env:SLATE_CACHE_ROOT = $null
        foreach ($action in 'Use', 'Clear') {
            $step = Invoke-Step $action
            $step.ExitCode | Should -Be 0
            $step.Set | Should -BeNullOrEmpty -Because "$action sets nothing on the vendor's runner"
        }
        $env:TEMP | Should -BeExactly $before
    }
    It 'points TEMP and TMP at one new, empty folder on the cache disk for the steps after it' {
        $step = Invoke-Step 'Use'
        $step.ExitCode | Should -Be 0
        Split-Path $env:TEMP | Should -BeExactly $folder
        $env:TMP | Should -BeExactly $env:TEMP
        Test-Path -LiteralPath $env:TEMP -PathType Container | Should -BeTrue
        @(Get-ChildItem -LiteralPath $env:TEMP -Force).Count | Should -Be 0
        ($step.Output -join "`n") | Should -Match ([regex]::Escape($env:TEMP)) -Because 'the log says where the tests write'
    }
    It 'deletes what an earlier job left, and nothing else on the cache disk' {
        New-Item -ItemType Directory -Path (Join-Path $folder 'old' 'vault'), (Join-Path $cache 'target') | Out-Null
        Set-Content -LiteralPath (Join-Path $folder 'old' 'vault' 'note.md') -Value 'left behind'
        Set-Content -LiteralPath (Join-Path $cache 'target' 'kept') -Value 'a build output'
        (Invoke-Step 'Use').ExitCode | Should -Be 0
        Test-Path -LiteralPath (Join-Path $folder 'old') | Should -BeFalse
        Test-Path -LiteralPath (Join-Path $cache 'target' 'kept') | Should -BeTrue
    }
    It 'gives the old temp folder back and leaves nothing of its own on the cache disk' {
        Invoke-Step 'Use' | Out-Null
        New-Item -ItemType Directory -Path (Join-Path $env:TEMP 'vault' '.slate') | Out-Null
        $file = Join-Path $env:TEMP 'vault' '.slate' 'index.db'
        Set-Content -LiteralPath $file -Value 'x'
        (Get-Item -LiteralPath $file).IsReadOnly = $true
        $step = Invoke-Step 'Clear'
        $step.ExitCode | Should -Be 0
        $env:TEMP | Should -BeExactly $before
        $env:TMP | Should -BeExactly $before
        Test-Path -LiteralPath $folder | Should -BeFalse
        ($step.Output -join "`n") | Should -Not -Match '::warning::'
    }
    It 'deletes a link a test left, never what it points at' {
        Invoke-Step 'Use' | Out-Null
        $outside = Join-Path $case 'outside'
        New-Item -ItemType Directory -Path $outside | Out-Null
        Set-Content -LiteralPath (Join-Path $outside 'kept.md') -Value 'x'
        $type = if ($IsWindows) { 'Junction' } else { 'SymbolicLink' }
        New-Item -ItemType $type -Path (Join-Path $env:TEMP 'link') -Target $outside | Out-Null
        (Invoke-Step 'Clear').ExitCode | Should -Be 0
        Test-Path -LiteralPath $folder | Should -BeFalse
        Test-Path -LiteralPath (Join-Path $outside 'kept.md') | Should -BeTrue
    }
    It 'warns and stays green when a file cannot be deleted, and the next job still gets a new folder' -Skip:(-not $IsWindows) {
        Invoke-Step 'Use' | Out-Null
        $first = $env:TEMP
        $held = [IO.File]::Open((Join-Path $first 'held.txt'), 'CreateNew', 'ReadWrite', 'None')
        try {
            $step = Invoke-Step 'Clear'
            $step.ExitCode | Should -Be 0 -Because 'the tests passed; the next job empties the folder'
            ($step.Output -join "`n") | Should -Match '::warning::'
            $env:TEMP | Should -BeExactly $before
            (Invoke-Step 'Use').ExitCode | Should -Be 0
            $env:TEMP | Should -Not -BeExactly $first
            @(Get-ChildItem -LiteralPath $env:TEMP -Force).Count | Should -Be 0
        } finally { $held.Dispose() }
    }
    It 'fails when the guest names a cache disk that is not there' {
        $env:SLATE_CACHE_ROOT = Join-Path $case 'missing'
        $step = Invoke-Step 'Use'
        $step.ExitCode | Should -Not -Be 0
        $step.Set | Should -BeNullOrEmpty
    }
}
