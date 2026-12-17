# Copyright (C) 2026 Cory Joseph
# SPDX-License-Identifier: AGPL-3.0-or-later
#
# Behaviour of scripts/windows/install-dotnet-sdk.ps1 (#1614), the install
# every CI job that runs .NET makes of the SDK global.json pins. The script is
# dot-sourced, so its functions run in this process, where Mock reaches them;
# its parameters ($Action, $Dir, $Apphost) become variables here too, so no
# case names a variable of its own after them.
# No case reaches the network: every case that downloads mocks
# Invoke-WebRequest, and the Fetch, Check, CheckApphost and trace-reading
# cases never call it. A small archive built here has the SDK zip's layout, and a test pin beside a
# test global.json carries the real URL form and that archive's SHA-512.
# Check runs against a stub dotnet first on PATH (a dotnet.cmd on Windows, an
# executable script elsewhere) that prints canned --version and
# --list-runtimes output. The trace reading runs on canned host-trace text
# copied from CB-44's probe run 48215641248 and this desktop's own traces.
# Cross-platform: windows-runner-tests.yml runs it on Linux.

BeforeAll {
    . (Resolve-Path (Join-Path $PSScriptRoot '..' '..' '..' 'scripts' 'windows' 'install-dotnet-sdk.ps1')).Path

    $script:version = '10.0.404'
    $script:runtime = '10.0.15'
    $script:url = "https://builds.dotnet.microsoft.com/dotnet/Sdk/$version/dotnet-sdk-$version-win-x64.zip"
    $script:frameworks = 'Microsoft.NETCore.App', 'Microsoft.WindowsDesktop.App', 'Microsoft.AspNetCore.App'

    # The SDK zip's layout, in small: the muxer, one SDK, the three frameworks and the host resolver at one
    # runtime, and the runtime's createdump.
    function Get-Layout {
        @(
            'dotnet.exe',
            "sdk/$version/dotnet.dll",
            "host/fxr/$runtime/hostfxr.dll",
            "shared/Microsoft.NETCore.App/$runtime/System.Private.CoreLib.dll",
            "shared/Microsoft.NETCore.App/$runtime/createdump.exe",
            "shared/Microsoft.WindowsDesktop.App/$runtime/PresentationFramework.dll",
            "shared/Microsoft.AspNetCore.App/$runtime/Microsoft.AspNetCore.dll"
        )
    }
    function New-TestArchive([string]$Path, [string[]]$Entries = (Get-Layout)) {
        $stream = [IO.File]::Open($Path, [IO.FileMode]::CreateNew)
        try {
            $zip = [IO.Compression.ZipArchive]::new($stream, [IO.Compression.ZipArchiveMode]::Create)
            try {
                foreach ($entry in $Entries) {
                    $writer = [IO.StreamWriter]::new($zip.CreateEntry($entry).Open())
                    try { $writer.Write("bytes of $entry") } finally { $writer.Dispose() }
                }
            }
            finally { $zip.Dispose() }
        }
        finally { $stream.Dispose() }
        (Get-FileHash -LiteralPath $Path -Algorithm SHA512).Hash.ToLowerInvariant()
    }
    # A pin file and a global.json in a case's own folder; -Change edits the pin's fields.
    function New-TestPin([string]$Folder, [string]$Sha512, [hashtable]$Change = @{}, [string]$Pinned = $version) {
        $pin = [ordered]@{ version = $version; runtime = $runtime; url = $url; sha512 = $Sha512; released = '2026-11-10'; source = 'https://builds.dotnet.microsoft.com/dotnet/release-metadata/10.0/releases.json' }
        foreach ($key in $Change.Keys) { $pin[$key] = $Change[$key] }
        $pin | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $Folder 'dotnet-sdk.json') -Encoding utf8
        @{ sdk = @{ version = $Pinned; rollForward = 'patch' } } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $Folder 'global.json') -Encoding utf8
    }
    $script:saved = @{}
    $script:names = 'GITHUB_ENV', 'GITHUB_PATH', 'NSC_CACHE_PATH', 'DOTNET_ROOT', 'DOTNET_ROOT_X64', 'SLATE_PINNED_DOTNET_ROOT', 'PATH'
    foreach ($name in $names) { $saved[$name] = [Environment]::GetEnvironmentVariable($name) }
}

AfterAll {
    foreach ($name in $names) { [Environment]::SetEnvironmentVariable($name, $saved[$name]) }
}

Describe 'install-dotnet-sdk.ps1' {
    It 'parses as PowerShell' {
        $errors = $null
        [Management.Automation.Language.Parser]::ParseFile((Resolve-Path (Join-Path $PSScriptRoot '..' '..' '..' 'scripts' 'windows' 'install-dotnet-sdk.ps1')).Path, [ref]$null, [ref]$errors) | Out-Null
        $errors | Should -BeNullOrEmpty
    }
    It 'requires pwsh 7.4, the first whose Invoke-WebRequest takes a connection timeout and an idle-read timeout' {
        $ast = [Management.Automation.Language.Parser]::ParseFile((Resolve-Path (Join-Path $PSScriptRoot '..' '..' '..' 'scripts' 'windows' 'install-dotnet-sdk.ps1')).Path, [ref]$null, [ref]$null)
        $ast.ScriptRequirements.RequiredPSVersion | Should -Be ([version]'7.4') -Because 'an older pwsh fails the script at its start, not at a download'
    }
}

Describe 'Install' {
    BeforeEach {
        $script:case = Join-Path $TestDrive ([guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Path $case | Out-Null
        $script:archive = Join-Path $case 'test-sdk.zip'
        $script:sha = New-TestArchive $archive
        New-TestPin $case $sha
        $script:pinPath = Join-Path $case 'dotnet-sdk.json'
        $script:globalJson = Join-Path $case 'global.json'
        $script:installDir = Join-Path $case 'dotnet'
        $script:temp = Join-Path $case 'temp'
        New-Item -ItemType Directory -Path $temp | Out-Null
        $env:GITHUB_ENV = Join-Path $case 'github-env.txt'
        $env:GITHUB_PATH = Join-Path $case 'github-path.txt'
        $env:NSC_CACHE_PATH = $null
        $script:cacheFile = Join-Path $case 'cache' 'slate-dotnet-sdk' "dotnet-sdk-$version-win-x64.zip"
        Mock Invoke-WebRequest { Copy-Item -LiteralPath $archive -Destination $OutFile }
        Mock Start-Sleep { }
    }
    It 'installs a cached archive whose hash is the pin''s, without a download, and exports the roots and the folder to the job' {
        $env:NSC_CACHE_PATH = Join-Path $case 'cache'
        New-Item -ItemType Directory -Path (Split-Path $cacheFile) | Out-Null
        Copy-Item -LiteralPath $archive -Destination $cacheFile
        $out = Install-DotnetSdk -Pin $pinPath -GlobalJson $globalJson -Dir $installDir -TempDir $temp 6>&1 | Out-String
        Should -Invoke Invoke-WebRequest -Times 0 -Exactly
        $out | Should -Match 'from the cache'
        Test-Path -LiteralPath (Join-Path $installDir 'shared' 'Microsoft.NETCore.App' $runtime 'createdump.exe') | Should -BeTrue
        $full = [IO.Path]::GetFullPath($installDir)
        Get-Content -LiteralPath $env:GITHUB_ENV | Should -Be @("DOTNET_ROOT=$full", "DOTNET_ROOT_X64=$full", "SLATE_PINNED_DOTNET_ROOT=$full")
        Get-Content -LiteralPath $env:GITHUB_PATH | Should -Be @($full)
    }
    It 'prints whether the job has a cache volume first' {
        $out = @(Install-DotnetSdk -Pin $pinPath -GlobalJson $globalJson -Dir $installDir -TempDir $temp 6>&1 | ForEach-Object { "$_" })
        $out[0] | Should -Match 'NSC_CACHE_PATH is not set'
        $env:NSC_CACHE_PATH = Join-Path $case 'cache'
        New-Item -ItemType Directory -Path $env:NSC_CACHE_PATH | Out-Null
        $out = @(Install-DotnetSdk -Pin $pinPath -GlobalJson $globalJson -Dir (Join-Path $case 'second') -TempDir $temp 6>&1 | ForEach-Object { "$_" })
        $out[0] | Should -BeExactly "NSC_CACHE_PATH is $($env:NSC_CACHE_PATH)"
    }
    It 'downloads the pinned URL when the job has no cache volume, and installs it' {
        $out = Install-DotnetSdk -Pin $pinPath -GlobalJson $globalJson -Dir $installDir -TempDir $temp 6>&1 | Out-String
        Should -Invoke Invoke-WebRequest -Times 1 -Exactly -ParameterFilter { "$Uri" -eq $url }
        $out | Should -Match 'downloaded'
        Test-Path -LiteralPath (Join-Path $installDir 'sdk' $version) | Should -BeTrue
    }
    It 'bounds each download attempt by a 30 s connection timeout and a 60 s idle-read timeout' {
        Install-DotnetSdk -Pin $pinPath -GlobalJson $globalJson -Dir $installDir -TempDir $temp 6>&1 | Out-Null
        Should -Invoke Invoke-WebRequest -Times 1 -Exactly -ParameterFilter { $ConnectionTimeoutSeconds -eq 30 -and $OperationTimeoutSeconds -eq 60 }
    }
    It 'copies a verified download into the cache volume when it holds no archive' {
        $env:NSC_CACHE_PATH = Join-Path $case 'cache'
        New-Item -ItemType Directory -Path $env:NSC_CACHE_PATH | Out-Null
        Install-DotnetSdk -Pin $pinPath -GlobalJson $globalJson -Dir $installDir -TempDir $temp 6>&1 | Out-Null
        Should -Invoke Invoke-WebRequest -Times 1 -Exactly
        (Get-FileHash -LiteralPath $cacheFile -Algorithm SHA512).Hash.ToLowerInvariant() | Should -BeExactly $sha
    }
    It 'removes the archives of other SDKs from the cache after it stores a verified download, and keeps the rest there' {
        $env:NSC_CACHE_PATH = Join-Path $case 'cache'
        $folder = Split-Path $cacheFile
        New-Item -ItemType Directory -Path $folder | Out-Null
        $old = Join-Path $folder 'dotnet-sdk-10.0.403-win-x64.zip'
        $other = Join-Path $folder 'notes.txt'
        Set-Content -LiteralPath $old -Value 'an archive of an earlier pin'
        Set-Content -LiteralPath $other -Value 'not an SDK archive'
        $out = Install-DotnetSdk -Pin $pinPath -GlobalJson $globalJson -Dir $installDir -TempDir $temp 6>&1 | Out-String
        Test-Path -LiteralPath $old | Should -BeFalse -Because 'an archive no pin names only fills the volume'
        Test-Path -LiteralPath $other | Should -BeTrue
        (Get-FileHash -LiteralPath $cacheFile -Algorithm SHA512).Hash.ToLowerInvariant() | Should -BeExactly $sha
        $out | Should -Match 'removed dotnet-sdk-10\.0\.403-win-x64\.zip from the cache'
    }
    It 'warns, and still installs, when an older archive in the cache cannot be removed' {
        $env:NSC_CACHE_PATH = Join-Path $case 'cache'
        $folder = Split-Path $cacheFile
        New-Item -ItemType Directory -Path $folder | Out-Null
        Set-Content -LiteralPath (Join-Path $folder 'dotnet-sdk-10.0.403-win-x64.zip') -Value 'an archive of an earlier pin'
        Mock Remove-Item { throw 'the file is in use' } -ParameterFilter { "$LiteralPath" -like '*dotnet-sdk-10.0.403-win-x64.zip' }
        $out = Install-DotnetSdk -Pin $pinPath -GlobalJson $globalJson -Dir $installDir -TempDir $temp 6>&1 | Out-String
        $out | Should -Match '::warning::.*dotnet-sdk-10\.0\.403-win-x64\.zip was not removed from the cache: the file is in use'
        Test-Path -LiteralPath (Join-Path $installDir 'sdk' $version) | Should -BeTrue
        Get-Content -LiteralPath $env:GITHUB_PATH | Should -Be @([IO.Path]::GetFullPath($installDir))
    }
    It 'deletes a cached archive with another hash, and fails naming the download when all three attempts fail' {
        $env:NSC_CACHE_PATH = Join-Path $case 'cache'
        New-Item -ItemType Directory -Path (Split-Path $cacheFile) | Out-Null
        Set-Content -LiteralPath $cacheFile -Value 'other bytes'
        Mock Invoke-WebRequest { throw 'no route to host' }
        { Install-DotnetSdk -Pin $pinPath -GlobalJson $globalJson -Dir $installDir -TempDir $temp 6>&1 | Out-Null } | Should -Throw "*download of $url failed after three attempts*"
        Should -Invoke Invoke-WebRequest -Times 3 -Exactly
        Test-Path -LiteralPath $cacheFile | Should -BeFalse
    }
    It 'refuses a downloaded archive with another hash before it extracts anything' {
        Mock Invoke-WebRequest { Set-Content -LiteralPath $OutFile -Value 'other bytes' }
        { Install-DotnetSdk -Pin $pinPath -GlobalJson $globalJson -Dir $installDir -TempDir $temp 6>&1 | Out-Null } | Should -Throw '*SHA-512*not the pinned*'
        @(Get-ChildItem -LiteralPath $installDir -Force -ErrorAction SilentlyContinue).Count | Should -Be 0
    }
    It 'fails before any download when the pin is not global.json''s SDK' {
        New-TestPin $case $sha -Pinned '10.0.402'
        { Install-DotnetSdk -Pin $pinPath -GlobalJson $globalJson -Dir $installDir -TempDir $temp 6>&1 | Out-Null } | Should -Throw '*global.json*'
        Should -Invoke Invoke-WebRequest -Times 0 -Exactly
    }
    It 'fails before any download when the pin''s <What>' -ForEach @(
        @{ What = 'URL is on another host'; Change = @{ url = 'https://example.com/dotnet/Sdk/10.0.404/dotnet-sdk-10.0.404-win-x64.zip' } }
        @{ What = 'URL names another version'; Change = @{ url = 'https://builds.dotnet.microsoft.com/dotnet/Sdk/10.0.403/dotnet-sdk-10.0.403-win-x64.zip' } }
        @{ What = 'hash is upper-case'; Change = @{ sha512 = ('A' * 128) } }
        @{ What = 'hash is short'; Change = @{ sha512 = ('a' * 127) } }
        @{ What = 'runtime is another major'; Change = @{ runtime = '11.0.15' } }
    ) {
        New-TestPin $case $sha -Change $Change
        { Install-DotnetSdk -Pin $pinPath -GlobalJson $globalJson -Dir $installDir -TempDir $temp 6>&1 | Out-Null } | Should -Throw
        Should -Invoke Invoke-WebRequest -Times 0 -Exactly
    }
    It 'fails when the install folder is not empty' {
        New-Item -ItemType Directory -Path $installDir | Out-Null
        Set-Content -LiteralPath (Join-Path $installDir 'left.txt') -Value 'an earlier install'
        { Install-DotnetSdk -Pin $pinPath -GlobalJson $globalJson -Dir $installDir -TempDir $temp 6>&1 | Out-Null } | Should -Throw '*not empty*'
        Should -Invoke Invoke-WebRequest -Times 0 -Exactly
    }
    It 'fails on an archive whose layout is not the pinned SDK and runtime alone: <What>' -ForEach @(
        @{ What = 'a second runtime'; Add = 'shared/Microsoft.NETCore.App/10.0.13/System.Private.CoreLib.dll'; Drop = '' }
        @{ What = 'no WindowsDesktop'; Add = ''; Drop = 'shared/Microsoft.WindowsDesktop.App/' }
        @{ What = 'no createdump.exe'; Add = ''; Drop = 'createdump.exe' }
        @{ What = 'a second SDK'; Add = 'sdk/10.0.403/dotnet.dll'; Drop = '' }
        @{ What = 'no muxer'; Add = ''; Drop = 'dotnet.exe' }
        @{ What = 'a fourth framework'; Add = 'shared/Microsoft.Other.App/10.0.15/Other.dll'; Drop = '' }
    ) {
        $entries = @(Get-Layout | Where-Object { -not $Drop -or -not $_.Contains($Drop) })
        if ($Add) { $entries += $Add }
        Remove-Item -LiteralPath $archive
        $script:sha = New-TestArchive $archive $entries
        New-TestPin $case $sha
        { Install-DotnetSdk -Pin $pinPath -GlobalJson $globalJson -Dir $installDir -TempDir $temp 6>&1 | Out-Null } | Should -Throw
        Test-Path -LiteralPath $env:GITHUB_ENV | Should -BeFalse -Because 'nothing is exported for an install that fails its layout check'
    }
}

# The app job and the model shards start the fetch before the bindings (Fetch), so a cold cache volume's download
# runs while cargo builds, and install directly after them (InstallFetched). Start-Process is mocked where Fetch
# starts the fetch's own process; that process's work, Invoke-DotnetSdkFetch, runs here with Invoke-WebRequest
# mocked. A fetch that never finishes, and one that is stopped, are real pwsh processes that sleep.
Describe 'Fetch' {
    BeforeEach {
        $script:case = Join-Path $TestDrive ([guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Path $case | Out-Null
        New-TestPin $case ('0' * 128)
        $script:pinPath = Join-Path $case 'dotnet-sdk.json'
        $script:globalJson = Join-Path $case 'global.json'
        $script:temp = Join-Path $case 'temp'
        New-Item -ItemType Directory -Path $temp | Out-Null
        $script:scriptPath = Join-Path $case 'a folder' 'install-dotnet-sdk.ps1'
        $script:startedAt = [datetime]::new(2026, 12, 9, 12, 0, 0, [DateTimeKind]::Utc)
        Mock Start-Process { [pscustomobject]@{ Id = 4242; StartTime = $startedAt } }
    }
    It 'starts the fetch in a hidden pwsh of its own, from the working directory, records that process, and returns' {
        $out = Start-DotnetSdkFetch -Pin $pinPath -GlobalJson $globalJson -Script $scriptPath -TempDir $temp 6>&1 | Out-String
        Should -Invoke Start-Process -Times 1 -Exactly -ParameterFilter {
            $FilePath -eq 'pwsh' -and "$WindowStyle" -eq 'Hidden' -and $PassThru -and $WorkingDirectory -eq (Get-Location).Path -and
            ($ArgumentList -join ' ') -ceq "-NoProfile -File `"$scriptPath`" -Action FetchWorker"
        }
        $started = Get-Content -Raw -LiteralPath (Join-Path $temp 'slate-dotnet-fetch' 'started.json') | ConvertFrom-Json
        $started.pid | Should -Be 4242
        $started.startedTicks | Should -Be $startedAt.Ticks
        $out | Should -Match 'process 4242'
    }
    It 'fails before it starts anything when the pin is not global.json''s SDK' {
        New-TestPin $case ('0' * 128) -Pinned '10.0.402'
        { Start-DotnetSdkFetch -Pin $pinPath -GlobalJson $globalJson -Script $scriptPath -TempDir $temp 6>&1 | Out-Null } | Should -Throw '*global.json*'
        Should -Invoke Start-Process -Times 0 -Exactly
    }
    It 'refuses a second fetch in one job' {
        New-Item -ItemType Directory -Path (Join-Path $temp 'slate-dotnet-fetch') | Out-Null
        { Start-DotnetSdkFetch -Pin $pinPath -GlobalJson $globalJson -Script $scriptPath -TempDir $temp 6>&1 | Out-Null } | Should -Throw '*one fetch*'
        Should -Invoke Start-Process -Times 0 -Exactly
    }
}

Describe 'the fetch''s own process' {
    BeforeAll {
        function Get-FetchResult { Get-Content -Raw -LiteralPath (Join-Path $fetchFolder 'result.json') | ConvertFrom-Json }
        function Get-FetchLog { Get-Content -Raw -LiteralPath (Join-Path $fetchFolder 'fetch.log') }
    }
    BeforeEach {
        $script:case = Join-Path $TestDrive ([guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Path $case | Out-Null
        $script:archive = Join-Path $case 'test-sdk.zip'
        $script:sha = New-TestArchive $archive
        New-TestPin $case $sha
        $script:pinPath = Join-Path $case 'dotnet-sdk.json'
        $script:globalJson = Join-Path $case 'global.json'
        $script:temp = Join-Path $case 'temp'
        $script:fetchFolder = Join-Path $temp 'slate-dotnet-fetch'
        New-Item -ItemType Directory -Path $fetchFolder | Out-Null
        $script:fetched = Join-Path $fetchFolder "dotnet-sdk-$version-win-x64.zip"
        $env:NSC_CACHE_PATH = $null
        $script:cacheFile = Join-Path $case 'cache' 'slate-dotnet-sdk' "dotnet-sdk-$version-win-x64.zip"
        Mock Invoke-WebRequest { Copy-Item -LiteralPath $archive -Destination $OutFile }
        Mock Start-Sleep { }
    }
    It 'fetches nothing when the cache volume holds the pinned archive' {
        $env:NSC_CACHE_PATH = Join-Path $case 'cache'
        New-Item -ItemType Directory -Path (Split-Path $cacheFile) | Out-Null
        Copy-Item -LiteralPath $archive -Destination $cacheFile
        Invoke-DotnetSdkFetch -Pin $pinPath -GlobalJson $globalJson -TempDir $temp
        (Get-FetchResult).result | Should -BeExactly 'cached'
        Should -Invoke Invoke-WebRequest -Times 0 -Exactly
        Test-Path -LiteralPath $fetched | Should -BeFalse
        Get-FetchLog | Should -Match 'the cache holds the pinned archive'
    }
    It 'downloads the pinned URL into its folder, each attempt bounded by the two timeouts, when the job has no cache volume' {
        Invoke-DotnetSdkFetch -Pin $pinPath -GlobalJson $globalJson -TempDir $temp
        (Get-FetchResult).result | Should -BeExactly 'downloaded'
        Should -Invoke Invoke-WebRequest -Times 1 -Exactly -ParameterFilter { "$Uri" -eq $url -and $OutFile -eq $fetched -and $ConnectionTimeoutSeconds -eq 30 -and $OperationTimeoutSeconds -eq 60 }
        Get-FetchLog | Should -Match 'NSC_CACHE_PATH is not set'
    }
    It 'deletes a cached archive with another hash, and downloads' {
        $env:NSC_CACHE_PATH = Join-Path $case 'cache'
        New-Item -ItemType Directory -Path (Split-Path $cacheFile) | Out-Null
        Set-Content -LiteralPath $cacheFile -Value 'other bytes'
        Invoke-DotnetSdkFetch -Pin $pinPath -GlobalJson $globalJson -TempDir $temp
        (Get-FetchResult).result | Should -BeExactly 'downloaded'
        Test-Path -LiteralPath $cacheFile | Should -BeFalse
        Should -Invoke Invoke-WebRequest -Times 1 -Exactly
    }
    It 'writes a failed result with the download''s message when all three attempts fail' {
        Mock Invoke-WebRequest { throw 'no route to host' }
        Invoke-DotnetSdkFetch -Pin $pinPath -GlobalJson $globalJson -TempDir $temp
        $result = Get-FetchResult
        $result.result | Should -BeExactly 'failed'
        $result.message | Should -BeLike "*download of $url failed after three attempts*no route to host*"
        Should -Invoke Invoke-WebRequest -Times 3 -Exactly
    }
    It 'writes a failed result, without a download, when the pin is not global.json''s SDK' {
        New-TestPin $case $sha -Pinned '10.0.402'
        Invoke-DotnetSdkFetch -Pin $pinPath -GlobalJson $globalJson -TempDir $temp
        $result = Get-FetchResult
        $result.result | Should -BeExactly 'failed'
        $result.message | Should -BeLike '*global.json*'
        Should -Invoke Invoke-WebRequest -Times 0 -Exactly
    }
}

Describe 'InstallFetched' {
    BeforeAll {
        # A pwsh that sleeps (no window), standing in for a fetch still at work; -Then runs after the sleep.
        function Start-Sleeper([int]$Seconds = 60, [string]$Then = '') {
            $command = "Start-Sleep -Seconds $Seconds; $Then"
            $encoded = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($command))
            $hidden = if ($IsWindows) { @{ WindowStyle = 'Hidden' } } else { @{} }
            Start-Process -FilePath ([Environment]::ProcessPath) -ArgumentList '-NoProfile', '-NonInteractive', '-EncodedCommand', $encoded -PassThru @hidden
        }
        # Fetch, with $Process as the process it started.
        function Start-Fetch($Process) {
            $script:fetchProcess = $Process
            Mock Start-Process { $fetchProcess }
            Start-DotnetSdkFetch -Pin $pinPath -GlobalJson $globalJson -Script 'install-dotnet-sdk.ps1' -TempDir $temp 6>&1 | Out-Null
        }
        # A process that has ended, for a fetch whose result is already written.
        $script:ended = [pscustomobject]@{ Id = 999999; StartTime = [datetime]::UtcNow.AddDays(-1) }
        function Install-Fetched([int]$WaitSeconds = 30) {
            Install-FetchedDotnetSdk -Pin $pinPath -GlobalJson $globalJson -Dir $installDir -TempDir $temp -WaitSeconds $WaitSeconds 6>&1 | Out-String
        }
    }
    BeforeEach {
        $script:case = Join-Path $TestDrive ([guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Path $case | Out-Null
        $script:archive = Join-Path $case 'test-sdk.zip'
        $script:sha = New-TestArchive $archive
        New-TestPin $case $sha
        $script:pinPath = Join-Path $case 'dotnet-sdk.json'
        $script:globalJson = Join-Path $case 'global.json'
        $script:installDir = Join-Path $case 'dotnet'
        $script:temp = Join-Path $case 'temp'
        New-Item -ItemType Directory -Path $temp | Out-Null
        $script:fetchFolder = Join-Path $temp 'slate-dotnet-fetch'
        $script:fetched = Join-Path $fetchFolder "dotnet-sdk-$version-win-x64.zip"
        $env:GITHUB_ENV = Join-Path $case 'github-env.txt'
        $env:GITHUB_PATH = Join-Path $case 'github-path.txt'
        $env:NSC_CACHE_PATH = $null
        $script:cacheFile = Join-Path $case 'cache' 'slate-dotnet-sdk' "dotnet-sdk-$version-win-x64.zip"
        $script:sleeper = $null
        Mock Invoke-WebRequest { Copy-Item -LiteralPath $archive -Destination $OutFile }
        # The download's retries wait in seconds, and pass at once; the install's own wait for the fetch, in
        # milliseconds, is real.
        Mock Start-Sleep { if ($Milliseconds) { [Threading.Thread]::Sleep([int]$Milliseconds) } }
    }
    AfterEach {
        if ($sleeper -and -not $sleeper.HasExited) { $sleeper.Kill() }
    }
    It 'installs the archive the fetch found in the cache, without a download, and exports the roots and the folder to the job' {
        $env:NSC_CACHE_PATH = Join-Path $case 'cache'
        New-Item -ItemType Directory -Path (Split-Path $cacheFile) | Out-Null
        Copy-Item -LiteralPath $archive -Destination $cacheFile
        Start-Fetch $ended
        Invoke-DotnetSdkFetch -Pin $pinPath -GlobalJson $globalJson -TempDir $temp
        $out = Install-Fetched
        Should -Invoke Invoke-WebRequest -Times 0 -Exactly
        $out | Should -Match 'from the cache'
        $full = [IO.Path]::GetFullPath($installDir)
        Get-Content -LiteralPath $env:GITHUB_ENV | Should -Be @("DOTNET_ROOT=$full", "DOTNET_ROOT_X64=$full", "SLATE_PINNED_DOTNET_ROOT=$full")
        Get-Content -LiteralPath $env:GITHUB_PATH | Should -Be @($full)
    }
    It 'installs the archive the fetch downloaded, copies it into the cache volume, and downloads nothing itself' {
        $env:NSC_CACHE_PATH = Join-Path $case 'cache'
        New-Item -ItemType Directory -Path $env:NSC_CACHE_PATH | Out-Null
        Start-Fetch $ended
        Invoke-DotnetSdkFetch -Pin $pinPath -GlobalJson $globalJson -TempDir $temp
        $out = Install-Fetched
        Should -Invoke Invoke-WebRequest -Times 1 -Exactly -Because 'the one download is the fetch''s'
        Test-Path -LiteralPath (Join-Path $installDir 'shared' 'Microsoft.NETCore.App' $runtime 'createdump.exe') | Should -BeTrue
        (Get-FileHash -LiteralPath $cacheFile -Algorithm SHA512).Hash.ToLowerInvariant() | Should -BeExactly $sha
        $out | Should -Match 'the fetch: downloaded'
    }
    It 'waits for a fetch that is still at work, and installs what it fetched' {
        $result = Join-Path $fetchFolder 'result.json'
        $script:sleeper = Start-Sleeper -Seconds 2 -Then "Copy-Item -LiteralPath '$archive' -Destination '$fetched'; Set-Content -LiteralPath '$result.tmp' -Value '{ `"result`": `"downloaded`", `"message`": `"`" }'; Move-Item -LiteralPath '$result.tmp' -Destination '$result'"
        Start-Fetch $sleeper
        $out = Install-Fetched -WaitSeconds 60
        $out | Should -Match 'the fetch: downloaded'
        Test-Path -LiteralPath (Join-Path $installDir 'sdk' $version) | Should -BeTrue
        Should -Invoke Invoke-WebRequest -Times 0 -Exactly
    }
    It 'fails with the fetch''s own message when the fetch failed, and downloads nothing itself' {
        Mock Invoke-WebRequest { throw 'no route to host' }
        Start-Fetch $ended
        Invoke-DotnetSdkFetch -Pin $pinPath -GlobalJson $globalJson -TempDir $temp
        { Install-Fetched } | Should -Throw "*fetch of the pinned archive failed*download of $url failed after three attempts*no route to host*"
        Should -Invoke Invoke-WebRequest -Times 3 -Exactly -Because 'the three attempts are the fetch''s, and the install makes none'
        Test-Path -LiteralPath $env:GITHUB_ENV | Should -BeFalse
    }
    It 'fails, extracting nothing, when the fetch wrote other bytes than the pinned archive''s' {
        Mock Invoke-WebRequest { Set-Content -LiteralPath $OutFile -Value 'other bytes' }
        Start-Fetch $ended
        Invoke-DotnetSdkFetch -Pin $pinPath -GlobalJson $globalJson -TempDir $temp
        { Install-Fetched } | Should -Throw "*fetch downloaded from $url has SHA-512*not the pinned*"
        Should -Invoke Invoke-WebRequest -Times 1 -Exactly
        @(Get-ChildItem -LiteralPath $installDir -Force -ErrorAction SilentlyContinue).Count | Should -Be 0
        Test-Path -LiteralPath $fetched | Should -BeFalse -Because 'the refused download is deleted'
        Test-Path -LiteralPath $env:GITHUB_ENV | Should -BeFalse
    }
    It 'fails, and stops the fetch, when the fetch does not finish within the wait' {
        $script:sleeper = Start-Sleeper
        Start-Fetch $sleeper
        $watch = [Diagnostics.Stopwatch]::StartNew()
        { Install-Fetched -WaitSeconds 2 } | Should -Throw "*process $($sleeper.Id)*did not finish within 2 s*"
        $watch.Elapsed.TotalSeconds | Should -BeLessThan 20
        $sleeper.WaitForExit(10000) | Should -BeTrue -Because 'the install stops the fetch it gave up on'
        Should -Invoke Invoke-WebRequest -Times 0 -Exactly
        Test-Path -LiteralPath $env:GITHUB_ENV | Should -BeFalse
    }
    It 'fails at once when the fetch was stopped before it wrote a result' {
        $script:sleeper = Start-Sleeper
        Start-Fetch $sleeper
        $sleeper.Kill()
        $sleeper.WaitForExit(10000) | Out-Null
        $watch = [Diagnostics.Stopwatch]::StartNew()
        { Install-Fetched -WaitSeconds 60 } | Should -Throw "*process $($sleeper.Id)*ended without a result*"
        $watch.Elapsed.TotalSeconds | Should -BeLessThan 20 -Because 'a stopped fetch fails the step without the whole wait'
        Should -Invoke Invoke-WebRequest -Times 0 -Exactly
    }
    It 'does not take a later process that has the fetch''s id for the fetch, and leaves that process alone' {
        # A process id is reused: the recorded start time tells the fetch from a later process given its id.
        $script:sleeper = Start-Sleeper
        Start-Fetch ([pscustomobject]@{ Id = $sleeper.Id; StartTime = $sleeper.StartTime.AddMinutes(-5) })
        $watch = [Diagnostics.Stopwatch]::StartNew()
        { Install-Fetched -WaitSeconds 3 } | Should -Throw "*process $($sleeper.Id)*ended without a result*"
        $watch.Elapsed.TotalSeconds | Should -BeLessThan 3
        $sleeper.HasExited | Should -BeFalse -Because 'the install stops only the process it started'
    }
    It 'fails when no fetch was started, and downloads nothing itself' {
        { Install-Fetched } | Should -Throw '*No fetch was started*'
        Should -Invoke Invoke-WebRequest -Times 0 -Exactly
        Test-Path -LiteralPath $env:GITHUB_ENV | Should -BeFalse
    }
    It 'fails when the wait has no bound' {
        Start-Fetch $ended
        { Install-Fetched -WaitSeconds 0 } | Should -Throw '*WaitSeconds*'
    }
}

Describe 'Check' {
    BeforeAll {
        # A stub dotnet: it prints version.txt for --version and runtimes.txt for --list-runtimes, both beside it.
        function New-StubDotnet([string]$Folder, [string]$Version, [string[]]$Runtimes) {
            New-Item -ItemType Directory -Force -Path $Folder | Out-Null
            Set-Content -LiteralPath (Join-Path $Folder 'version.txt') -Value $Version
            Set-Content -LiteralPath (Join-Path $Folder 'runtimes.txt') -Value $Runtimes
            if ($IsWindows) {
                Set-Content -LiteralPath (Join-Path $Folder 'dotnet.cmd') -Value @(
                    '@echo off',
                    'if "%1"=="--version" (type "%~dp0version.txt" & exit /b 0)',
                    'if "%1"=="--list-runtimes" (type "%~dp0runtimes.txt" & exit /b 0)',
                    'exit /b 1')
            }
            else {
                $stub = Join-Path $Folder 'dotnet'
                Set-Content -LiteralPath $stub -Value @(
                    '#!/bin/sh',
                    'd=$(dirname "$0")',
                    'case "$1" in --version) cat "$d/version.txt";; --list-runtimes) cat "$d/runtimes.txt";; *) exit 1;; esac')
                & chmod +x $stub
            }
        }
        function Get-RuntimeLines([string]$Root, [string]$At = $runtime) {
            foreach ($framework in $frameworks) { "$framework $At [$(Join-Path $Root 'shared' $framework)]" }
        }
    }
    BeforeEach {
        $script:case = Join-Path $TestDrive ([guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Path $case | Out-Null
        New-TestPin $case ('0' * 128)
        $script:pinPath = Join-Path $case 'dotnet-sdk.json'
        $script:globalJson = Join-Path $case 'global.json'
        # The stub stands in the install folder.
        $script:installDir = [IO.Path]::GetFullPath((Join-Path $case 'dotnet'))
        $env:DOTNET_ROOT = $installDir
        $env:DOTNET_ROOT_X64 = $installDir
        $env:SLATE_PINNED_DOTNET_ROOT = $installDir
        $env:PATH = $installDir + [IO.Path]::PathSeparator + $saved['PATH']
    }
    AfterEach {
        $env:PATH = $saved['PATH']
    }
    It 'passes when the first dotnet on PATH is the install''s, resolves the pin, and lists exactly the three frameworks at the pinned runtime under it' {
        New-StubDotnet $installDir $version (Get-RuntimeLines $installDir)
        $out = Assert-DotnetSdk -Pin $pinPath -GlobalJson $globalJson -Dir $installDir 6>&1 | Out-String
        $out | Should -Match ([regex]::Escape("global.json pins $version; dotnet resolves $version"))
    }
    It 'fails on a fourth runtime' {
        New-StubDotnet $installDir $version (@(Get-RuntimeLines $installDir) + "Microsoft.NETCore.App 10.0.16 [$(Join-Path $installDir 'shared' 'Microsoft.NETCore.App')]")
        { Assert-DotnetSdk -Pin $pinPath -GlobalJson $globalJson -Dir $installDir 6>&1 | Out-Null } | Should -Throw
    }
    It 'fails on another runtime version' {
        New-StubDotnet $installDir $version (Get-RuntimeLines $installDir -At '10.0.16')
        { Assert-DotnetSdk -Pin $pinPath -GlobalJson $globalJson -Dir $installDir 6>&1 | Out-Null } | Should -Throw
    }
    It 'fails on a runtime under another root' {
        $other = Join-Path $case 'Program Files' 'dotnet'
        New-StubDotnet $installDir $version (@(Get-RuntimeLines $installDir | Select-Object -First 2) + "Microsoft.AspNetCore.App $runtime [$(Join-Path $other 'shared' 'Microsoft.AspNetCore.App')]")
        { Assert-DotnetSdk -Pin $pinPath -GlobalJson $globalJson -Dir $installDir 6>&1 | Out-Null } | Should -Throw
    }
    It 'fails when <Name> is not the install''s folder' -ForEach @(
        @{ Name = 'DOTNET_ROOT' }
        @{ Name = 'DOTNET_ROOT_X64' }
        @{ Name = 'SLATE_PINNED_DOTNET_ROOT' }
    ) {
        New-StubDotnet $installDir $version (Get-RuntimeLines $installDir)
        [Environment]::SetEnvironmentVariable($Name, (Join-Path $case 'elsewhere'))
        { Assert-DotnetSdk -Pin $pinPath -GlobalJson $globalJson -Dir $installDir 6>&1 | Out-Null } | Should -Throw "*$Name*"
    }
    It 'fails when the first dotnet on PATH is in another folder' {
        New-StubDotnet $installDir $version (Get-RuntimeLines $installDir)
        $other = Join-Path $case 'other'
        New-StubDotnet $other $version (Get-RuntimeLines $installDir)
        $env:PATH = $other + [IO.Path]::PathSeparator + $env:PATH
        { Assert-DotnetSdk -Pin $pinPath -GlobalJson $globalJson -Dir $installDir 6>&1 | Out-Null } | Should -Throw '*PATH*'
    }
    It 'fails when dotnet resolves another SDK' {
        New-StubDotnet $installDir '10.0.405' (Get-RuntimeLines $installDir)
        { Assert-DotnetSdk -Pin $pinPath -GlobalJson $globalJson -Dir $installDir 6>&1 | Out-Null } | Should -Throw '*10.0.405*'
    }
}

Describe 'CheckApphost' {
    BeforeAll {
        # A stub apphost: like an xunit v3 test apphost given -?, it prints a banner and exits 2; the host's trace
        # of its start is trace.txt beside it, copied to COREHOST_TRACEFILE.
        function New-StubApphost([string]$Folder, [string[]]$Trace) {
            New-Item -ItemType Directory -Force -Path $Folder | Out-Null
            Set-Content -LiteralPath (Join-Path $Folder 'trace.txt') -Value $Trace
            if ($IsWindows) {
                $stub = Join-Path $Folder 'tests.cmd'
                Set-Content -LiteralPath $stub -Value @(
                    '@echo off',
                    'copy /y "%~dp0trace.txt" "%COREHOST_TRACEFILE%" >nul',
                    'echo xUnit.net v3 In-Process Runner stub',
                    'exit /b 2')
            }
            else {
                $stub = Join-Path $Folder 'tests'
                Set-Content -LiteralPath $stub -Value @(
                    '#!/bin/sh',
                    'cp "$(dirname "$0")/trace.txt" "$COREHOST_TRACEFILE"',
                    'echo xUnit.net v3 In-Process Runner stub',
                    'exit 2')
                & chmod +x $stub
            }
            $stub
        }
    }
    BeforeEach {
        $script:case = Join-Path $TestDrive ([guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Path $case | Out-Null
        New-TestPin $case ('0' * 128)
        $script:pinPath = Join-Path $case 'dotnet-sdk.json'
        $script:globalJson = Join-Path $case 'global.json'
        $script:installDir = [IO.Path]::GetFullPath((Join-Path $case 'dotnet'))
        $script:shared = [IO.Path]::TrimEndingDirectorySeparator($installDir) + '\shared\'
    }
    It 'passes on the trace of one start of the apphost, which exits 2 for -?, and leaves no exit code or trace setting behind' {
        $stub = New-StubApphost (Join-Path $case 'bin') @(
            "Chose FX version [${shared}Microsoft.NETCore.App\$runtime]",
            "Chose FX version [${shared}Microsoft.WindowsDesktop.App\$runtime]")
        $out = Assert-ApphostRuntime -Pin $pinPath -GlobalJson $globalJson -Dir $installDir -Apphost $stub -TempDir $case 6>&1 | Out-String
        $out | Should -Match ([regex]::Escape("chose Microsoft.NETCore.App and Microsoft.WindowsDesktop.App $runtime under $installDir"))
        $LASTEXITCODE | Should -Be 0 -Because 'a caller that reads the exit code after a pass must not read the 2 that -? returns'
        foreach ($name in 'COREHOST_TRACE', 'COREHOST_TRACE_VERBOSITY', 'COREHOST_TRACEFILE') {
            [Environment]::GetEnvironmentVariable($name) | Should -BeNullOrEmpty -Because "$name traces only the one start"
        }
    }
    It 'fails when the apphost''s start chose the machine''s dotnet' {
        $stub = New-StubApphost (Join-Path $case 'bin') @(
            'Chose FX version [C:\Program Files\dotnet\shared\Microsoft.NETCore.App\10.0.16]',
            'Chose FX version [C:\Program Files\dotnet\shared\Microsoft.WindowsDesktop.App\10.0.16]')
        { Assert-ApphostRuntime -Pin $pinPath -GlobalJson $globalJson -Dir $installDir -Apphost $stub -TempDir $case 6>&1 | Out-Null } | Should -Throw '*Program Files*'
    }
}

Describe 'Test-HostTrace' {
    BeforeAll {
        # Probe run 48215641248, the shell gate (job 148003376181): Part B, with the install on DOTNET_ROOT and PATH.
        $script:pinned = @(
            '--- Executing in a native executable mode...',
            'Using dotnet root path [D:\a\_temp\cb44-dotnet\]',
            'Chose FX version [D:\a\_temp\cb44-dotnet\shared\Microsoft.NETCore.App\10.0.13]',
            'Chose FX version [D:\a\_temp\cb44-dotnet\shared\Microsoft.WindowsDesktop.App\10.0.13]',
            'Chose FX version [D:\a\_temp\cb44-dotnet\shared\Microsoft.NETCore.App\10.0.13]',
            'Chose FX version [D:\a\_temp\cb44-dotnet\shared\Microsoft.WindowsDesktop.App\10.0.13]') -join "`n"
        # The same job, Part A, as setup-dotnet left it: the newest NETCore with the image's WindowsDesktop.
        $script:image = @(
            'Using dotnet root path [C:\Program Files\dotnet\]',
            'Chose FX version [C:\Program Files\dotnet\shared\Microsoft.NETCore.App\10.0.16]',
            'Chose FX version [C:\Program Files\dotnet\shared\Microsoft.WindowsDesktop.App\10.0.15]') -join "`n"
    }
    It 'passes when the host chose both frameworks at the pinned runtime under the install' {
        { Test-HostTrace -Text $pinned -Dir 'D:\a\_temp\cb44-dotnet' -Runtime '10.0.13' } | Should -Not -Throw
        { Test-HostTrace -Text $pinned -Dir 'D:\a\_temp\cb44-dotnet\' -Runtime '10.0.13' } | Should -Not -Throw
    }
    It 'fails when the host chose NETCore under the image''s dotnet' {
        { Test-HostTrace -Text $image -Dir 'D:\a\_temp\cb44-dotnet' -Runtime '10.0.13' } | Should -Throw '*Program Files*'
    }
    It 'fails when the host chose WindowsDesktop under the image''s dotnet and NETCore under the install' {
        $mixed = @(
            'Chose FX version [D:\a\_temp\cb44-dotnet\shared\Microsoft.NETCore.App\10.0.13]',
            'Chose FX version [C:\Program Files\dotnet\shared\Microsoft.WindowsDesktop.App\10.0.15]') -join "`n"
        { Test-HostTrace -Text $mixed -Dir 'D:\a\_temp\cb44-dotnet' -Runtime '10.0.13' } | Should -Throw '*WindowsDesktop*'
    }
    It 'fails when the host chose another runtime under the install' {
        { Test-HostTrace -Text $pinned -Dir 'D:\a\_temp\cb44-dotnet' -Runtime '10.0.15' } | Should -Throw
    }
    It 'fails when the host chose only one of the two frameworks' {
        $one = 'Chose FX version [D:\a\_temp\cb44-dotnet\shared\Microsoft.NETCore.App\10.0.13]'
        { Test-HostTrace -Text $one -Dir 'D:\a\_temp\cb44-dotnet' -Runtime '10.0.13' } | Should -Throw '*WindowsDesktop*'
    }
    It 'fails when the trace holds no Chose FX version line at all' {
        # A trace at verbosity 3 (this desktop, E\probe\local-check\runner-temp\verbosity-3.txt) never names the choice.
        $quiet = @('--- Invoked apphost [version: 10.0.15, commit hash: 0000000000000000000000000000000000000000] main = {',
            'Using dotnet root path [C:\Program Files\dotnet\]') -join "`n"
        { Test-HostTrace -Text $quiet -Dir 'D:\a\_temp\cb44-dotnet' -Runtime '10.0.13' } | Should -Throw '*Chose FX version*'
    }
}
