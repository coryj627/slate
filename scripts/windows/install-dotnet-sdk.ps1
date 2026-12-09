# Copyright (C) 2026 Cory Joseph
# SPDX-License-Identifier: AGPL-3.0-or-later
#
# #1614: every CI job that runs .NET installs the SDK global.json pins itself,
# from the exact URL scripts/windows/dotnet-sdk.json names, checks the
# archive's SHA-512 against that file before it extracts it, and runs every
# dotnet, test host and app on the one runtime the archive bundles.
# actions/setup-dotnet installed the newest LTS runtime first, on its release
# day, and paired it with the image's older WindowsDesktop in every WPF
# process; no job uses it.
#
#   pwsh -NoProfile -File install-dotnet-sdk.ps1 -Action Install      -Dir <folder>
#   pwsh -NoProfile -File install-dotnet-sdk.ps1 -Action Check        -Dir <folder>
#   pwsh -NoProfile -File install-dotnet-sdk.ps1 -Action CheckApphost -Dir <folder> -Apphost <test exe>
#
# Install: the archive comes from the job's cache volume when one is mounted
# (NSC_CACHE_PATH: Namespace's volumes, a home VM's cache disk) and its hash is
# the pin's, and is downloaded otherwise; the hash is checked on the bytes it
# extracts, from one handle that no other process can write while it is open.
# The install must hold the pinned SDK, and its three frameworks and host
# resolver at the pinned runtime only. It then names the folder in the job's
# DOTNET_ROOT, DOTNET_ROOT_X64 and SLATE_PINNED_DOTNET_ROOT, and puts it first
# on the job's PATH: the muxer on PATH decides the test chain (VSTest points
# testhost at it), and the roots decide an apphost started outside it.
#
# Check, in the next step: the runner applied that environment, dotnet
# resolves the pin, and it lists exactly the three frameworks at the pinned
# runtime, under the folder.
#
# CheckApphost: the job's own test apphost, traced by the host, chose
# NETCore and WindowsDesktop at the pinned runtime under the folder.
#
# The entry point reads the pin from this script's folder and global.json from
# the working directory (every step runs from the workspace root). No
# variable or parameter of it names another pin, URL or hash. The functions
# take the pin's path, so DotnetSdk.Tests.ps1 dot-sources this file and hands
# them a test pin.

[CmdletBinding(PositionalBinding = $false)]
param(
    [ValidateSet('Install', 'Check', 'CheckApphost')] [string] $Action,
    [string] $Dir,
    [string] $Apphost
)

$script:DotnetSdkFrameworks = @('Microsoft.NETCore.App', 'Microsoft.WindowsDesktop.App', 'Microsoft.AspNetCore.App')

function Get-InstallRoot([string]$Dir) {
    [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath($Dir))
}

function Get-Seconds([Diagnostics.Stopwatch]$Watch) {
    '{0:N1} s' -f $Watch.Elapsed.TotalSeconds
}

# The pin, checked before anything is fetched: the SDK global.json pins, its
# exact zip on Microsoft's download host, a SHA-512 in the metadata's form,
# and a runtime of the SDK's own major and minor.
function Read-DotnetSdkPin([string]$Pin, [string]$GlobalJson) {
    $ErrorActionPreference = 'Stop'
    Set-StrictMode -Version Latest
    $sdk = Get-Content -Raw -LiteralPath $Pin | ConvertFrom-Json
    $pinned = (Get-Content -Raw -LiteralPath $GlobalJson | ConvertFrom-Json).sdk.version
    if ($sdk.version -cne $pinned) { throw "$Pin names SDK $($sdk.version), but global.json pins $pinned." }
    $url = "https://builds.dotnet.microsoft.com/dotnet/Sdk/$($sdk.version)/dotnet-sdk-$($sdk.version)-win-x64.zip"
    if ($sdk.url -cne $url) { throw "$Pin names the URL $($sdk.url), not $url." }
    if ($sdk.sha512 -cnotmatch '^[0-9a-f]{128}$') { throw "$Pin's sha512 is not 128 lower-case hex digits." }
    $band = ($sdk.version -split '\.')[0..1] -join '.'
    if ($sdk.runtime -cnotmatch ('^' + [regex]::Escape($band) + '\.\d+$')) { throw "$Pin names runtime $($sdk.runtime), not a $band runtime." }
    $sdk
}

# The names of the folders directly in $Path, or none.
function Get-FolderNames([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path -PathType Container)) { return @() }
    @(Get-ChildItem -LiteralPath $Path -Directory -Force | ForEach-Object { $_.Name } | Sort-Object)
}

# Step 5: the pinned SDK, and its three frameworks and host resolver at the
# pinned runtime, and nothing else; and the runtime's createdump, which the
# jobs' DOTNET_Dbg* variables and StaThread's timeout dumps start.
function Assert-InstallLayout([string]$Root, $Sdk) {
    $problems = @()
    if (-not (Test-Path -LiteralPath (Join-Path $Root 'dotnet.exe') -PathType Leaf)) { $problems += 'no dotnet.exe' }
    $sdks = Get-FolderNames (Join-Path $Root 'sdk')
    if (($sdks -join ', ') -cne $Sdk.version) { $problems += "SDK folders [$($sdks -join ', ')], not [$($Sdk.version)]" }
    $shared = Get-FolderNames (Join-Path $Root 'shared')
    $expected = @($script:DotnetSdkFrameworks | Sort-Object)
    if (($shared -join ', ') -cne ($expected -join ', ')) { $problems += "frameworks [$($shared -join ', ')], not [$($expected -join ', ')]" }
    foreach ($folder in @($script:DotnetSdkFrameworks | ForEach-Object { Join-Path 'shared' $_ }) + (Join-Path 'host' 'fxr')) {
        $versions = Get-FolderNames (Join-Path $Root $folder)
        if (($versions -join ', ') -cne $Sdk.runtime) { $problems += "$folder holds [$($versions -join ', ')], not [$($Sdk.runtime)]" }
    }
    if (-not (Test-Path -LiteralPath (Join-Path $Root 'shared' 'Microsoft.NETCore.App' $Sdk.runtime 'createdump.exe') -PathType Leaf)) { $problems += "no createdump.exe in the $($Sdk.runtime) runtime" }
    if ($problems) { throw "The archive extracted into $Root is not SDK $($Sdk.version) with runtime $($Sdk.runtime) alone: $($problems -join '; ')." }
}

# Hashes the archive and extracts it from one handle that shares only reads,
# so no other process can change the bytes between the check and the
# extraction. Returns the hash, and extracts only when it is the pin's.
function Expand-VerifiedArchive([string]$Archive, [string]$Sha512, [string]$Root) {
    $stream = [IO.File]::Open($Archive, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
    try {
        $watch = [Diagnostics.Stopwatch]::StartNew()
        $hash = (Get-FileHash -InputStream $stream -Algorithm SHA512).Hash.ToLowerInvariant()
        Write-Host "SHA-512 $(if ($hash -ceq $Sha512) { 'is the pin''s' } else { "is $hash, not the pin's" }) ($(Get-Seconds $watch))"
        if ($hash -cne $Sha512) { return $hash }
        $watch.Restart()
        $stream.Position = 0
        $zip = [IO.Compression.ZipArchive]::new($stream, [IO.Compression.ZipArchiveMode]::Read, $true)
        try { [IO.Compression.ZipFileExtensions]::ExtractToDirectory($zip, $Root) } finally { $zip.Dispose() }
        Write-Host "extracted into $Root ($(Get-Seconds $watch))"
        return $hash
    }
    finally { $stream.Dispose() }
}

function Install-DotnetSdk([string]$Pin, [string]$GlobalJson, [string]$Dir, [string]$TempDir) {
    $ErrorActionPreference = 'Stop'
    Set-StrictMode -Version Latest
    $ProgressPreference = 'SilentlyContinue'
    Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.ZipFile
    $cacheRoot = $env:NSC_CACHE_PATH
    if ($cacheRoot -and (Test-Path -LiteralPath $cacheRoot -PathType Container)) { Write-Host "NSC_CACHE_PATH is $cacheRoot" }
    else {
        Write-Host 'NSC_CACHE_PATH is not set: this job has no cache volume, so the archive is downloaded'
        $cacheRoot = $null
    }
    $sdk = Read-DotnetSdkPin -Pin $Pin -GlobalJson $GlobalJson
    $root = Get-InstallRoot $Dir
    if ((Test-Path -LiteralPath $root) -and @(Get-ChildItem -LiteralPath $root -Force).Count -gt 0) { throw "$root is not empty: the install goes into a folder of its own." }
    New-Item -ItemType Directory -Force -Path $root | Out-Null
    $name = "dotnet-sdk-$($sdk.version)-win-x64.zip"

    $installed = $false
    if ($cacheRoot) {
        $cached = Join-Path $cacheRoot 'slate-dotnet-sdk' $name
        if (Test-Path -LiteralPath $cached -PathType Leaf) {
            Write-Host "archive: from the cache, $cached"
            if ((Expand-VerifiedArchive -Archive $cached -Sha512 $sdk.sha512 -Root $root) -ceq $sdk.sha512) { $installed = $true }
            else {
                Write-Host "::warning::The cached $cached is not the pinned archive; it is deleted, and the archive is downloaded."
                Remove-Item -LiteralPath $cached -Force
            }
        }
    }
    if (-not $installed) {
        $download = Join-Path $TempDir $name
        $watch = [Diagnostics.Stopwatch]::StartNew()
        for ($attempt = 1; ; $attempt++) {
            try {
                Invoke-WebRequest -Uri $sdk.url -OutFile $download
                break
            }
            catch {
                if ($attempt -ge 3) { throw "The download of $($sdk.url) failed after three attempts: $($_.Exception.Message)" }
                Write-Host "::warning::The download of $($sdk.url) failed (attempt $attempt of 3): $($_.Exception.Message)"
                Start-Sleep -Seconds (5 * $attempt)
            }
        }
        Write-Host "archive: downloaded from $($sdk.url) ($(Get-Seconds $watch))"
        $hash = Expand-VerifiedArchive -Archive $download -Sha512 $sdk.sha512 -Root $root
        if ($hash -cne $sdk.sha512) {
            Remove-Item -LiteralPath $download -Force
            throw "The archive downloaded from $($sdk.url) has SHA-512 $hash, not the pinned $($sdk.sha512)."
        }
        if ($cacheRoot) {
            try {
                $cacheFolder = Join-Path $cacheRoot 'slate-dotnet-sdk'
                New-Item -ItemType Directory -Force -Path $cacheFolder | Out-Null
                Copy-Item -LiteralPath $download -Destination (Join-Path $cacheFolder $name) -Force
                Write-Host "archive: copied to the cache, $(Join-Path $cacheFolder $name)"
            }
            catch { Write-Host "::warning::The verified archive was not copied to the cache: $($_.Exception.Message)" }
        }
    }

    Assert-InstallLayout -Root $root -Sdk $sdk
    if (-not $env:GITHUB_ENV -or -not $env:GITHUB_PATH) { throw 'GITHUB_ENV and GITHUB_PATH must name the files the job reads its environment from.' }
    $utf8 = [Text.UTF8Encoding]::new($false)
    [IO.File]::AppendAllText($env:GITHUB_ENV, "DOTNET_ROOT=$root`nDOTNET_ROOT_X64=$root`nSLATE_PINNED_DOTNET_ROOT=$root`n", $utf8)
    [IO.File]::AppendAllText($env:GITHUB_PATH, "$root`n", $utf8)
    Write-Host "installed SDK $($sdk.version) with $(($script:DotnetSdkFrameworks | ForEach-Object { "$_ $($sdk.runtime)" }) -join ', ') into $root; DOTNET_ROOT, DOTNET_ROOT_X64 and SLATE_PINNED_DOTNET_ROOT name it, and it is first on PATH"
}

function Assert-DotnetSdk([string]$Pin, [string]$GlobalJson, [string]$Dir) {
    $ErrorActionPreference = 'Stop'
    Set-StrictMode -Version Latest
    $sdk = Read-DotnetSdkPin -Pin $Pin -GlobalJson $GlobalJson
    $root = Get-InstallRoot $Dir
    foreach ($name in 'DOTNET_ROOT', 'DOTNET_ROOT_X64', 'SLATE_PINNED_DOTNET_ROOT') {
        $value = [Environment]::GetEnvironmentVariable($name)
        if (-not $value -or (Get-InstallRoot $value) -ne $root) { throw "$name is '$value', not the install's folder ${root}: the runner did not apply the environment the install wrote." }
    }
    $dotnet = Get-Command dotnet -CommandType Application -TotalCount 1 -ErrorAction SilentlyContinue
    if (-not $dotnet -or (Split-Path -Parent $dotnet.Source) -ne $root) { throw "The first dotnet on PATH is $(if ($dotnet) { $dotnet.Source } else { 'none' }), not the one in $root." }
    $resolved = "$(& $dotnet.Source --version)".Trim()
    if ($LASTEXITCODE -ne 0) { throw "dotnet --version exited $LASTEXITCODE." }
    Write-Host "global.json pins $($sdk.version); dotnet resolves $resolved"
    if ($resolved -cne $sdk.version) { throw "dotnet resolved SDK $resolved, not the pinned $($sdk.version)." }
    $listed = @(& $dotnet.Source --list-runtimes | Where-Object { "$_".Trim() })
    if ($LASTEXITCODE -ne 0) { throw "dotnet --list-runtimes exited $LASTEXITCODE." }
    $listed | ForEach-Object { Write-Host "runtime: $_" }
    $expected = @($script:DotnetSdkFrameworks | ForEach-Object { "$_ $($sdk.runtime) [$(Join-Path $root 'shared' $_)]" } | Sort-Object)
    $found = @($listed | ForEach-Object { "$_".Trim() } | Sort-Object)
    if (($found -join "`n") -ne ($expected -join "`n")) { throw "dotnet lists [$($found -join '; ')], not exactly [$($expected -join '; ')]." }
}

# The host's trace of one start of the test apphost: it chose NETCore and
# WindowsDesktop at the pinned runtime under the install, and nothing outside
# it. A trace below verbosity 4 names no choice, so it proves nothing and fails.
function Test-HostTrace([string]$Text, [string]$Dir, [string]$Runtime) {
    $ErrorActionPreference = 'Stop'
    Set-StrictMode -Version Latest
    $chosen = @([regex]::Matches($Text, 'Chose FX version \[([^\]\r\n]+)\]') | ForEach-Object { $_.Groups[1].Value } | Select-Object -Unique)
    if ($chosen.Count -eq 0) { throw 'The host trace holds no Chose FX version line, so it does not show which runtime the test apphost loaded.' }
    $base = $Dir.TrimEnd('\', '/') + '\shared\'
    $expected = @('Microsoft.NETCore.App', 'Microsoft.WindowsDesktop.App' | ForEach-Object { "$base$_\$Runtime" })
    $outside = @($chosen | Where-Object { $expected -notcontains $_ })
    if ($outside.Count -gt 0) { throw "The test apphost chose $($outside -join ' and '), not only runtime $Runtime under $Dir." }
    foreach ($framework in $expected) {
        if ($chosen -notcontains $framework) { throw "The test apphost did not choose $framework." }
    }
}

function Assert-ApphostRuntime([string]$Pin, [string]$GlobalJson, [string]$Dir, [string]$Apphost, [string]$TempDir) {
    $ErrorActionPreference = 'Stop'
    Set-StrictMode -Version Latest
    $sdk = Read-DotnetSdkPin -Pin $Pin -GlobalJson $GlobalJson
    $root = Get-InstallRoot $Dir
    if (-not (Test-Path -LiteralPath $Apphost -PathType Leaf)) { throw "$Apphost does not exist: the runtime check needs the job's built test apphost." }
    $exe = (Resolve-Path -LiteralPath $Apphost).Path
    $trace = Join-Path $TempDir "host-trace-$([guid]::NewGuid().ToString('N')).txt"
    $env:COREHOST_TRACE = '1'
    $env:COREHOST_TRACE_VERBOSITY = '4'
    $env:COREHOST_TRACEFILE = $trace
    try {
        # -? prints the runner's usage and exits 2; the start is what is traced.
        $banner = @(& $exe '-?') | Select-Object -First 1
        # The trace decides, not that 2: a caller that reads the exit code after a pass must not see it.
        $global:LASTEXITCODE = 0
    }
    finally {
        Remove-Item Env:COREHOST_TRACE, Env:COREHOST_TRACE_VERBOSITY, Env:COREHOST_TRACEFILE -ErrorAction SilentlyContinue
    }
    Write-Host "$Apphost -? : $banner"
    if (-not (Test-Path -LiteralPath $trace -PathType Leaf)) { throw "The host wrote no trace to $trace." }
    Test-HostTrace -Text (Get-Content -Raw -LiteralPath $trace) -Dir $root -Runtime $sdk.runtime
    Write-Host "$Apphost chose Microsoft.NETCore.App and Microsoft.WindowsDesktop.App $($sdk.runtime) under $root"
}

if ($MyInvocation.InvocationName -ne '.') {
    $ErrorActionPreference = 'Stop'
    Set-StrictMode -Version Latest
    if (-not $Action) { throw '-Action is required: Install, Check or CheckApphost.' }
    if (-not $Dir) { throw '-Dir is required: the folder the SDK is installed into.' }
    $pin = Join-Path $PSScriptRoot 'dotnet-sdk.json'
    $globalJson = Join-Path (Get-Location).Path 'global.json'
    $temp = if ($env:RUNNER_TEMP) { $env:RUNNER_TEMP } else { [IO.Path]::GetTempPath() }
    switch ($Action) {
        'Install' { Install-DotnetSdk -Pin $pin -GlobalJson $globalJson -Dir $Dir -TempDir $temp }
        'Check' { Assert-DotnetSdk -Pin $pin -GlobalJson $globalJson -Dir $Dir }
        'CheckApphost' {
            if (-not $Apphost) { throw '-Apphost is required: the test apphost whose start is traced.' }
            Assert-ApphostRuntime -Pin $pin -GlobalJson $globalJson -Dir $Dir -Apphost $Apphost -TempDir $temp
        }
    }
}
