# Copyright (C) 2026 Cory Joseph
# SPDX-License-Identifier: AGPL-3.0-or-later

BeforeAll {
    Import-Module (Join-Path $PSScriptRoot '..' 'SlateCiHost.psm1') -Force
    $script:goldenDir = Join-Path $PSScriptRoot '..' 'golden'
    $script:repoRoot = Join-Path $PSScriptRoot '..' '..' '..'
    function Test-ScriptParses([string]$Path) {
        $errors = $null
        [void][System.Management.Automation.Language.Parser]::ParseFile($Path, [ref]$null, [ref]$errors)
        return (@($errors).Count -eq 0)
    }
    # Applies a probe's patch to its a/ copy with git's own settings, and checks the result is the b/ copy, byte for byte.
    function Test-WerProbePatchApplies([string]$Out) {
        $apply = Join-Path $TestDrive "apply-$([guid]::NewGuid().ToString('N'))"
        New-Item -ItemType Directory -Force (Join-Path $apply '.github' 'workflows') | Out-Null
        $target = Join-Path $apply '.github' 'workflows' 'windows.yml'
        Copy-Item -LiteralPath (Join-Path $Out 'a' '.github' 'workflows' 'windows.yml') -Destination $target
        Push-Location $apply
        try { $applied = git -c core.autocrlf=false apply (Join-Path $Out 'wer-probe.patch') 2>&1 } finally { Pop-Location }
        $LASTEXITCODE | Should -Be 0 -Because "the patch applies to the a/ copy: $($applied -join "`n")"
        $want = (Get-FileHash -LiteralPath (Join-Path $Out 'b' '.github' 'workflows' 'windows.yml')).Hash
        (Get-FileHash -LiteralPath $target).Hash | Should -Be $want -Because 'the patched a/ copy is the b/ copy'
    }
    # Runs a script with git settings in the environment (GIT_CONFIG_COUNT, and GIT_EXTERNAL_DIFF and GIT_DIFF_OPTS when
    # given), as a developer's own config would set them, and restores the environment after, pass or fail.
    function Invoke-WithGitSettings([System.Collections.Specialized.OrderedDictionary]$Config, [string]$ExternalDiff, [string]$DiffOptions, [scriptblock]$Script) {
        $names = @('GIT_EXTERNAL_DIFF', 'GIT_DIFF_OPTS', 'GIT_CONFIG_COUNT') + @(0..($Config.Count - 1) | ForEach-Object { "GIT_CONFIG_KEY_$_"; "GIT_CONFIG_VALUE_$_" })
        $saved = @{}
        foreach ($name in $names) { $saved[$name] = [Environment]::GetEnvironmentVariable($name) }
        try {
            if ($ExternalDiff) { $env:GIT_EXTERNAL_DIFF = $ExternalDiff }
            if ($DiffOptions) { $env:GIT_DIFF_OPTS = $DiffOptions }
            $env:GIT_CONFIG_COUNT = "$($Config.Count)"
            $i = 0
            foreach ($key in $Config.Keys) {
                Set-Item -LiteralPath "env:GIT_CONFIG_KEY_$i" -Value $key
                Set-Item -LiteralPath "env:GIT_CONFIG_VALUE_$i" -Value $Config[$key]
                $i++
            }
            & $Script
        } finally {
            # PowerShell passes $null to a .NET call as an empty string, so an unset variable is removed, not emptied.
            foreach ($name in $names) {
                if ($null -eq $saved[$name]) { Remove-Item -LiteralPath "env:$name" -ErrorAction Ignore } else { Set-Item -LiteralPath "env:$name" -Value $saved[$name] }
            }
        }
    }
}

Describe 'versions.json' {
    BeforeAll { $script:versions = Get-Content -Raw (Join-Path $goldenDir 'versions.json') | ConvertFrom-Json }
    It 'has every key the provisioning scripts read' {
        foreach ($k in 'runnerVersion', 'runnerSha256', 'rustToolchain', 'bindgenTag', 'pythonVersion', 'pythonToolcacheUrl', 'pythonToolcacheSha256',
            'gitVersion', 'gitTag', 'gitSha256', 'pwshVersion', 'pwshSha256', 'rustupVersion', 'rustupInitSha256', 'vsBuildToolsUrl', 'dns') {
            $versions.PSObject.Properties[$k] | Should -Not -BeNullOrEmpty -Because $k
        }
        foreach ($k in 'runnerSha256', 'pythonToolcacheSha256', 'gitSha256', 'pwshSha256', 'rustupInitSha256') {
            $versions.$k | Should -Match '^[0-9a-f]{64}$' -Because $k
        }
        $versions.rustupVersion | Should -Match '^\d+\.\d+\.\d+$'
        $versions.pwshVersion | Should -Match '^7\.\d+\.\d+$'
        # The build setup-python would install: actions/python-versions' win32-x64 archive of the pinned version.
        $versions.pythonToolcacheUrl | Should -BeLike "https://github.com/actions/python-versions/releases/download/$($versions.pythonVersion)-*/python-$($versions.pythonVersion)-win32-x64.zip"
    }
    It 'records where each pinned download hash was published, for the pinned version' {
        # JSON has no comments: the sources object names each hash's origin.
        foreach ($k in 'pythonToolcacheSha256', 'gitSha256', 'pwshSha256', 'rustupInitSha256') {
            $versions.sources.$k | Should -Match '^https://' -Because $k
        }
        $versions.sources.pythonToolcacheSha256 | Should -BeLike "*/actions/python-versions/releases/tag/$($versions.pythonVersion)-*"
        $versions.sources.pwshSha256 | Should -BeLike "*/PowerShell/PowerShell/releases/tag/v$($versions.pwshVersion)"
        $versions.sources.gitSha256 | Should -BeLike "*/releases/tag/$($versions.gitTag)"
        $versions.sources.rustupInitSha256 | Should -BeLike "*/rustup/archive/$($versions.rustupVersion)/x86_64-pc-windows-msvc/rustup-init.exe.sha256"
    }
    It 'pins the Rust toolchain the repository pins' {
        $toml = Get-Content -Raw (Join-Path $repoRoot 'rust-toolchain.toml')
        $toml | Should -Match ('channel\s*=\s*"' + [regex]::Escape($versions.rustToolchain) + '"')
    }
    It 'pins the uniffi-bindgen-cs tag the repository pins' {
        (Get-Content -Raw (Join-Path $repoRoot 'apps' 'slate-windows' 'uniffi-bindgen-cs.version')).Trim() | Should -Be $versions.bindgenTag
    }
    It 'names no .NET: every CI job installs the SDK global.json pins itself' {
        # #1614, #2118 (CB-44, the owner's call of 2026-12-09): the image installs no .NET, so it pins none; a pin
        # here would be a third copy of global.json's, and a stale disk at every move.
        @($versions.PSObject.Properties.Name | Where-Object { $_ -match 'dotnet' }) | Should -BeNullOrEmpty
    }
}

Describe 'New-RandomPassword' {
    It 'returns the requested length from the alphanumeric alphabet and differs per call' {
        $a = New-RandomPassword -Length 24
        $b = New-RandomPassword -Length 24
        $a.Length | Should -Be 24
        $a | Should -Match '^[A-Za-z0-9]{24}$'
        $a | Should -Not -Be $b
    }
}

Describe 'unattend template' {
    It 'is well-formed XML with the three placeholders and no literal secrets' {
        $text = Get-Content -Raw (Join-Path $goldenDir 'unattend.xml')
        { [xml]$text } | Should -Not -Throw
        $text | Should -Match '__PRODUCT_KEY__'
        $text | Should -Match '__PROVISION_PASSWORD__'
        $text | Should -Match '__RUNNER_PASSWORD__'
        $text | Should -Match '<ComputerName>slate-win</ComputerName>'
        $text | Should -Match '<Username>provision</Username>'
        $text | Should -Match 'provision-guest\.ps1'
        $text | Should -Match 'PreventDeviceEncryption'
    }
    It 'renders with escaped values and no placeholder left' {
        $out = Expand-UnattendTemplate -TemplatePath (Join-Path $goldenDir 'unattend.xml') -ProductKey 'ABCDE-FGHIJ-KLMNO-PQRST-UVWXY' -ProvisionPassword 'p<&>w' -RunnerPassword 'r"w'
        $out | Should -Not -Match '__[A-Z_]+__'
        $out | Should -Match '<ProductKey>ABCDE-FGHIJ-KLMNO-PQRST-UVWXY</ProductKey>'
        $out | Should -Match 'p&lt;&amp;&gt;w'
        { [xml]$out } | Should -Not -Throw
    }
    It 'rejects a malformed product key' {
        { Expand-UnattendTemplate -TemplatePath (Join-Path $goldenDir 'unattend.xml') -ProductKey 'nope' -ProvisionPassword 'a' -RunnerPassword 'b' } | Should -Throw '*product key*'
    }
}

Describe 'golden scripts' {
    It 'parse as PowerShell' {
        foreach ($f in 'provision-guest.ps1', 'provision-runner-user.ps1', 'build-golden.ps1') {
            Test-ScriptParses (Join-Path $goldenDir $f) | Should -BeTrue
        }
    }
    It 'provisioning registers both guest tasks, switches auto-logon to runner, restores UAC and deletes the secrets' {
        $text = Get-Content -Raw (Join-Path $goldenDir 'provision-guest.ps1')
        $text | Should -Match "TaskName 'slate-bootstrap-system'"
        $text | Should -Match "TaskName 'slate-runner-logon'"
        $text | Should -Match "DefaultUserName -Value 'runner'"
        $text | Should -Match 'EnableLUA -Value 1'
        $text | Should -Match "secrets\.json'\) -Force"
        $text | Should -Match 'Panther\\unattend\.xml'
        $text | Should -Match 'provision-runner-user\.ps1'
        $text | Should -Match 'slmgr\.vbs /cpky'
        $text | Should -Match "Destination 'C:\\slate-guest'"
        $text | Should -Match 'C:\\slate-guest\\bootstrap-system\.ps1'
    }
    It 'phase 1 checks the runner, Python and Git downloads against their pinned SHA-256' {
        $code = @((Get-Content -Raw (Join-Path $goldenDir 'provision-guest.ps1')) -split "`n" | Where-Object { $_ -notmatch '^\s*#' })
        @($code | Where-Object { $_ -match '^\s*Get-Download -Url \$versions\.pythonToolcacheUrl -Path \$pyZip -Sha256 \$versions\.pythonToolcacheSha256\s*$' }).Count | Should -Be 1
        @($code | Where-Object { $_ -match '^\s*Get-Download -Url .*-Path \(Join-Path \$dl ''git\.exe''\) -Sha256 \$versions\.gitSha256\s*$' }).Count | Should -Be 1
        @($code | Where-Object { $_ -match '^\s*Get-Download -Url .*-Path \$zip -Sha256 \$versions\.runnerSha256\s*$' }).Count | Should -Be 1
        @($code | Where-Object { $_ -match '^\s*Get-Download -Url .*PowerShell-\{0\}-win-x64\.msi.*-Path \$pwshMsi -Sha256 \$versions\.pwshSha256\s*$' }).Count | Should -Be 1
    }
    It 'phase 1 installs PowerShell 7 on the machine PATH, which every lane''s `shell: pwsh` resolves' {
        # The first home job failed its first pwsh step with "pwsh: command
        # not found": the image had Windows PowerShell 5.1 only.
        $text = Get-Content -Raw (Join-Path $goldenDir 'provision-guest.ps1')
        $text | Should -Match ([regex]::Escape("Invoke-Installer 'msiexec.exe' ('/i `"{0}`" /quiet /norestart ADD_PATH=1 REGISTER_MANIFEST=1 USE_MU=0 ENABLE_MU=0 DISABLE_TELEMETRY=1' -f `$pwshMsi)"))
        $text | Should -Match ([regex]::Escape("if (-not (Test-Path -LiteralPath 'C:\Program Files\PowerShell\7\pwsh.exe'))"))
        $text.IndexOf('$pwshMsi') | Should -BeLessThan $text.IndexOf('Restart-Computer -Force')
    }
    It 'phase 1 installs Python into the runner tool cache as an administrator, before the tree is handed to runner' {
        # actions/setup-python's Windows installer needs administrator rights
        # (InstallAllUsers=1, HKLM); as `runner` a job would wait on a UAC
        # prompt for ever. A 3.13 already in the cache makes it install nothing.
        $text = Get-Content -Raw (Join-Path $goldenDir 'provision-guest.ps1')
        $code = @($text -split "`n" | Where-Object { $_ -notmatch '^\s*#' })
        @($code | Where-Object { $_ -match 'python\.org/ftp' }) | Should -BeNullOrEmpty
        $text | Should -Match ([regex]::Escape("`$toolCache = 'C:\actions-runner\_work\_tool'"))
        $text | Should -Match ([regex]::Escape('$env:AGENT_TOOLSDIRECTORY = $toolCache'))
        # setup.ps1 copies the installer by a path relative to the current directory.
        $text | Should -Match ([regex]::Escape("'-File', (Join-Path `$pyDir 'setup.ps1')"))
        $text | Should -Match ([regex]::Escape('-WorkingDirectory $pyDir -Wait -PassThru -NoNewWindow -RedirectStandardOutput $setupOut -RedirectStandardError $setupErr'))
        $text | Should -Match ([regex]::Escape('Write-Log "  python-toolcache: $_"'))
        $text | Should -Match ([regex]::Escape('if (-not (Test-Path -LiteralPath "$pyHome.complete"))'))
        $install = $text.IndexOf('$env:AGENT_TOOLSDIRECTORY = $toolCache')
        $install | Should -BeGreaterThan $text.IndexOf("Expand-Archive -Path `$zip -DestinationPath 'C:\actions-runner'")
        $install | Should -BeLessThan $text.IndexOf('/setowner runner /T /C')
    }
    It 'phase 1 verifies the Authenticode signature of the one evergreen download, which no hash can pin' {
        # aka.ms/vs serves a new build at every release; the installer runs with administrator rights in the image.
        # dot.net's dotnet-install.ps1 left the image with .NET (#2118).
        $text = Get-Content -Raw (Join-Path $goldenDir 'provision-guest.ps1')
        $code = @($text -split "`n" | Where-Object { $_ -notmatch '^\s*#' })
        @($code | Where-Object { $_ -match '^\s*Get-Download -Url \$versions\.vsBuildToolsUrl .*-Signer ''Microsoft Corporation''\s*$' }).Count | Should -Be 1
        @($code | Where-Object { $_ -match '^\s*Get-Download .*-Signer ' }).Count | Should -Be 1 -Because 'vs_BuildTools.exe is the one evergreen download'
        # Every download is checked one way or the other.
        @($code | Where-Object { $_ -match '^\s*Get-Download ' -and $_ -notmatch '-Sha256 |-Signer ' }) | Should -BeNullOrEmpty
        $text | Should -Match 'Get-AuthenticodeSignature -LiteralPath \$Path'
        $text | Should -Match ([regex]::Escape("if (`$signature.Status -ne 'Valid')"))
        $text | Should -Match ([regex]::Escape('O=') + "' \+ \[regex\]::Escape\(\`$Signer\)")
    }
    It 'phase 2 downloads the pinned rustup-init and checks its SHA-256 before running it' {
        # The unversioned rustup-init URL changes with every rustup release,
        # so the hash pins the archived build of rustupVersion.
        $text = Get-Content -Raw (Join-Path $goldenDir 'provision-runner-user.ps1')
        $text | Should -Match ([regex]::Escape("'https://static.rust-lang.org/rustup/archive/{0}/x86_64-pc-windows-msvc/rustup-init.exe' -f `$versions.rustupVersion"))
        $text | Should -Not -Match ([regex]::Escape('rustup/dist/'))
        $hash = $text.IndexOf('Get-FileHash -LiteralPath $rustupInit -Algorithm SHA256')
        $hash | Should -BeGreaterThan $text.IndexOf('Invoke-WebRequest')
        $hash | Should -BeLessThan $text.IndexOf('Start-Process -FilePath $rustupInit')
        $text | Should -Match ([regex]::Escape('$versions.rustupInitSha256'))
        $text | Should -Match 'sha256 mismatch'
    }
    It 'the per-user script installs the pinned toolchain and writes the completion marker last' {
        $text = Get-Content -Raw (Join-Path $goldenDir 'provision-runner-user.ps1')
        $text | Should -Match 'rustup-init\.exe'
        $text | Should -Match 'aarch64-pc-windows-msvc'
        $text | Should -Match 'uniffi-bindgen-cs'
        # Last occurrences: the no-op guard at the top also names the marker.
        $text.LastIndexOf('.slate-golden-complete') | Should -BeGreaterThan $text.LastIndexOf('cargo install')
    }
    It 'the build script applies install.wim with DISM, injects the unattend and marks the disk read-only' {
        $text = Get-Content -Raw (Join-Path $goldenDir 'build-golden.ps1')
        $text | Should -Match 'Expand-WindowsImage'
        $text | Should -Match 'bcdboot'
        $text | Should -Match 'Windows\\Panther\\unattend\.xml'
        $text | Should -Match 'IsReadOnly -Value \$true'
        $text | Should -Match '\.slate-golden-complete'
    }
    It 'the build script rotates only a sealed image to .prev with -Rotate, after the VM-exists check, and never with Remove-Item' {
        $text = Get-Content -Raw (Join-Path $goldenDir 'build-golden.ps1')
        $text | Should -Match ([regex]::Escape('[switch]$Rotate'))
        $rotate = $text.IndexOf('if ($Rotate')
        # Single quotes: the test has no $vmName, and "VM $vmName exists" would search for "VM  exists" and always pass.
        $rotate | Should -BeGreaterThan $text.IndexOf('VM $vmName exists')
        $rotate | Should -BeLessThan $text.IndexOf('exists; move it aside to rebuild')
        $block = $text.Substring($rotate, $text.IndexOf('exists; move it aside to rebuild') - $rotate)
        $block | Should -Match 'IsReadOnly\) \{ throw'
        $block | Should -Not -Match 'Remove-Item'
    }
    It 'the rotation refuses while runner VMs exist, before anything destructive' {
        # A runner VM's disk is a differencing child of the live image.
        $text = Get-Content -Raw (Join-Path $goldenDir 'build-golden.ps1')
        $rotate = $text.IndexOf('if ($Rotate')
        $block = $text.Substring($rotate, $text.IndexOf('exists; move it aside to rebuild') - $rotate)
        $check = $block.IndexOf("if (Get-VM -Name 'slate-win-*' -ErrorAction SilentlyContinue) { throw 'runner VMs exist; stop the loop and let them finish first' }")
        $check | Should -BeGreaterThan -1
        foreach ($destructive in 'Rename-Item', 'Remove-SealedFile') {
            $check | Should -BeLessThan $block.IndexOf($destructive) -Because "the check precedes every $destructive"
        }
    }
    It 'the rotation refuses while an earlier rotation''s set-aside file exists, before it renames or deletes anything' {
        # The leftover is the older rollback of an interrupted rotation: another pass would overwrite or delete it.
        $text = Get-Content -Raw (Join-Path $goldenDir 'build-golden.ps1')
        $rotate = $text.IndexOf('if ($Rotate')
        $block = $text.Substring($rotate, $text.IndexOf('exists; move it aside to rebuild') - $rotate)
        $path = $block.IndexOf('$rotatingPath = Join-Path $outDir ''win11-runner.prev.rotating.vhdx''')
        $guard = $block.IndexOf('if (Test-Path -LiteralPath $rotatingPath) { throw "$rotatingPath exists (an earlier rotation stopped part-way)')
        $path | Should -BeGreaterThan -1
        $guard | Should -BeGreaterThan $path
        foreach ($destructive in 'Rename-Item', 'Remove-SealedFile') {
            $guard | Should -BeLessThan $block.IndexOf($destructive) -Because "the guard precedes every $destructive"
        }
    }
    It 'the rotation renames the live image before it deletes the older rollback, and puts that back when the rename fails' {
        $text = Get-Content -Raw (Join-Path $goldenDir 'build-golden.ps1')
        $rotate = $text.IndexOf('if ($Rotate')
        $block = $text.Substring($rotate, $text.IndexOf('exists; move it aside to rebuild') - $rotate)
        $aside = $block.IndexOf('Rename-Item -LiteralPath $prevPath -NewName ''win11-runner.prev.rotating.vhdx''')
        $live = $block.IndexOf('Rename-Item -LiteralPath $OutPath -NewName ''win11-runner.prev.vhdx''')
        $restore = $block.IndexOf('Rename-Item -LiteralPath $rotatingPath -NewName ''win11-runner.prev.vhdx''')
        $delete = $block.IndexOf('Remove-SealedFile -Path $rotatingPath')
        $aside | Should -BeGreaterThan -1
        $live | Should -BeGreaterThan $aside
        $restore | Should -BeGreaterThan $live
        $delete | Should -BeGreaterThan $restore
        # The restore runs only when the live rename threw, and rethrows.
        $block.Substring($live, $delete - $live) | Should -Match '\} catch \{\s+if \(Test-Path -LiteralPath \$rotatingPath\) \{ Rename-Item -LiteralPath \$rotatingPath -NewName ''win11-runner\.prev\.vhdx'' \}\s+throw\s+\}'
        @([regex]::Matches($block, 'Remove-SealedFile')).Count | Should -Be 1
    }
    It 'provisioning hands phase 2 to a runner logon task, because HKLM RunOnce runs only when an administrator logs on' {
        # runner is a standard user, so an HKLM RunOnce entry would never run
        # and the build would sit at runner's desktop until its timeout.
        $text = Get-Content -Raw (Join-Path $goldenDir 'provision-guest.ps1')
        $text | Should -Match "TaskName 'slate-provision-runner-user'"
        $text | Should -Match ([regex]::Escape('-File C:\provision\provision-runner-user.ps1'))
        $code = @($text -split "`n" | Where-Object { $_ -notmatch '^\s*#' })
        @($code | Where-Object { $_ -match 'RunOnce' }) | Should -BeNullOrEmpty
    }
    It 'the per-user script exits once the marker exists, before anything that can shut the VM down' {
        # Its logon task stays in the image and fires in every job VM.
        $code = @((Get-Content -Raw (Join-Path $goldenDir 'provision-runner-user.ps1')) -split "`n" | Where-Object { $_ -notmatch '^\s*#' })
        $guards = @(0..($code.Count - 1) | Where-Object { $code[$_] -match '\.slate-golden-complete' })
        $guards.Count | Should -BeGreaterThan 0
        $code[$guards[0]] | Should -Match 'Test-Path .*\{ exit 0 \}'
        $tries = @(0..($code.Count - 1) | Where-Object { $code[$_] -match '^\s*try \{' })
        $tries.Count | Should -Be 1
        $guards[0] | Should -BeLessThan $tries[0]
    }
    It 'the build script uses only the documented GPT type GUIDs and formats the ESP before retyping it' {
        # A mistyped type GUID is not a partition Windows mounts or formats.
        # The ESP is created as basic data, formatted, then retyped (the order
        # Microsoft's Convert-WindowsImage uses).
        $text = Get-Content -Raw (Join-Path $goldenDir 'build-golden.ps1')
        $esp = '{c12a7328-f81f-11d2-ba4b-00a0c93ec93b}'
        $documented = $esp, '{e3c9e316-0b5c-4db8-817d-f92df00215ae}', '{ebd0a0a2-b9e5-4433-87c0-68b6b72699c7}'
        $guids = @([regex]::Matches($text, '\{[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}\}') | ForEach-Object { $_.Value })
        $guids.Count | Should -BeGreaterThan 0
        foreach ($guid in $guids) { $documented | Should -Contain $guid }
        @($text -split "`n" | Where-Object { $_ -match 'New-Partition' -and $_.Contains($esp) }) | Should -BeNullOrEmpty
        $format = $text.IndexOf('-FileSystem FAT32')
        $format | Should -BeGreaterThan -1
        $text.IndexOf("Set-Partition -GptType '$esp'") | Should -BeGreaterThan $format
    }
    It 'both phase scripts turn the progress bar off right after the error preference' {
        # Windows PowerShell 5.1 downloads crawl while Invoke-WebRequest draws it.
        foreach ($f in 'provision-guest.ps1', 'provision-runner-user.ps1') {
            $code = @((Get-Content -Raw (Join-Path $goldenDir $f)) -split "`n" | Where-Object { $_ -notmatch '^\s*#' })
            $eap = @(0..($code.Count - 1) | Where-Object { $code[$_] -match ('^\s*' + [regex]::Escape('$ErrorActionPreference = ''Stop''')) })
            $eap.Count | Should -Be 1 -Because $f
            $code[$eap[0] + 1] | Should -Match ('^\s*' + [regex]::Escape('$ProgressPreference = ''SilentlyContinue''')) -Because $f
        }
    }
    It 'provisioning checks the exit code of every icacls call' {
        # A native command's failure never throws, even under Stop; an unchecked
        # one would leave C:\slate-guest writable by every user.
        $code = @((Get-Content -Raw (Join-Path $goldenDir 'provision-guest.ps1')) -split "`n" | Where-Object { $_ -notmatch '^\s*#' })
        $calls = @(0..($code.Count - 1) | Where-Object { $code[$_] -match 'icacls\.exe' })
        # C:\slate-guest, C:\actions-runner and C:\dotnet (two each, in one loop), C:\provision and the dumps folder.
        $calls.Count | Should -Be 5
        foreach ($i in $calls) { $code[$i + 1] | Should -Match '\$LASTEXITCODE -ne 0' }
    }
    It 'provisioning grants runner the symbolic-link privilege through the module, before the restart' {
        # Three vault tests create symbolic links with std::os::windows::fs;
        # hosted runners pass them as administrators, and a standard user
        # without SeCreateSymbolicLinkPrivilege gets os error 1314.
        $text = Get-Content -Raw (Join-Path $goldenDir 'provision-guest.ps1')
        $grant = $text.IndexOf("Set-LocalUserRights -Sid `$runnerSid -Rights 'SeCreateSymbolicLinkPrivilege'")
        $grant | Should -BeGreaterThan -1
        $import = $text.IndexOf("Import-Module (Join-Path `$root 'SlateCiHost.psm1') -Force")
        $import | Should -BeGreaterThan -1
        $import | Should -BeLessThan $grant
        $grant | Should -BeLessThan $text.IndexOf('Restart-Computer -Force')
        $text | Should -Match ([regex]::Escape("NTAccount('runner')"))
    }
    It 'provisioning makes the runner password never expire, before the restart' {
        # Auto-logon stops working once the password expires (42 days by
        # default) and every job would then end unclaimed.
        $text = Get-Content -Raw (Join-Path $goldenDir 'provision-guest.ps1')
        $line = 'Set-LocalUser -Name runner -PasswordNeverExpires $true'
        $text | Should -Match ([regex]::Escape($line))
        $text.IndexOf($line) | Should -BeLessThan $text.IndexOf('Restart-Computer -Force')
    }
    It 'provisioning turns IPv6 off by policy for every adapter, not only the build adapter' {
        # A job VM gets a new network adapter; the binding change below
        # applies only to the adapters the build VM had.
        $text = Get-Content -Raw (Join-Path $goldenDir 'provision-guest.ps1')
        $text | Should -Match ([regex]::Escape("Set-ItemProperty -Path 'HKLM:\SYSTEM\CurrentControlSet\Services\Tcpip6\Parameters' -Name DisabledComponents -Value 0xFF -Type DWord"))
        $text | Should -Match 'Disable-NetAdapterBinding -ComponentID ms_tcpip6'
        # New-Item -Force on an existing key would delete its values.
        @($text -split "`n" | Where-Object { $_ -match 'New-Item' -and $_ -match 'Tcpip6' }) | Should -BeNullOrEmpty
    }
    It 'provisioning disables the temporary admin after auto-logon moves to runner and before the restart' {
        $text = Get-Content -Raw (Join-Path $goldenDir 'provision-guest.ps1')
        $disable = $text.IndexOf("Disable-LocalUser -Name 'provision'")
        $disable | Should -BeGreaterThan $text.IndexOf("DefaultUserName -Value 'runner'")
        $disable | Should -BeLessThan $text.IndexOf('Restart-Computer -Force')
    }
    It 'phase 1 removes every cached copy of the answer file and the build checks all three' {
        # Setup caches the processed unattend, product key included, under
        # Panther\Unattend and Sysprep\Panther as well as the file it ran from.
        $guest = Get-Content -Raw (Join-Path $goldenDir 'provision-guest.ps1')
        $guest | Should -Match ([regex]::Escape("Remove-Item -LiteralPath 'C:\Windows\Panther\unattend.xml' -Force"))
        $guest | Should -Match ([regex]::Escape("Remove-Item -LiteralPath 'C:\Windows\Panther\Unattend' -Recurse -Force"))
        $guest | Should -Match ([regex]::Escape("Get-ChildItem -LiteralPath 'C:\Windows\System32\Sysprep\Panther' -Filter '*.xml'"))
        $build = Get-Content -Raw (Join-Path $goldenDir 'build-golden.ps1')
        # The full quoted strings: -Match ignores case, so a bare
        # Windows\Panther\Unattend would also match the unattend.xml entry
        # and prove nothing about the directory check.
        foreach ($cached in '"$w\Windows\Panther\unattend.xml"', '"$w\Windows\Panther\Unattend"', '"$w\Windows\System32\Sysprep\Panther\unattend.xml"') {
            $build | Should -Match ([regex]::Escape($cached)) -Because $cached
        }
        $build | Should -Match 'rendered unattend still present in the image'
    }
    It 'phase 1 deletes the clear-text backup of the product key and the build checks the registry for both copies' {
        # slmgr /cpky clears DigitalProductId's key bytes only; Windows keeps
        # SoftwareProtectionPlatform\BackupProductKeyDefault, which Users can read.
        $guest = Get-Content -Raw (Join-Path $goldenDir 'provision-guest.ps1')
        $cpky = $guest.IndexOf('slmgr.vbs /cpky')
        $remove = $guest.IndexOf("Remove-ItemProperty -Path 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\SoftwareProtectionPlatform' -Name BackupProductKeyDefault")
        $cpky | Should -BeGreaterThan -1
        $remove | Should -BeGreaterThan $cpky
        $remove | Should -BeLessThan $guest.IndexOf('Restart-Computer -Force')
        $build = Get-Content -Raw (Join-Path $goldenDir 'build-golden.ps1')
        $build | Should -Match ([regex]::Escape('Use-GoldenHive -HivePath "$w\Windows\System32\config\SOFTWARE" -Name ''slate-golden-verify'' -Copy'))
        $build | Should -Match ([regex]::Escape('Select-Object -Skip 52 -First 15 | Where-Object { $_ -ne 0 }'))
        $build | Should -Match 'DigitalProductId still holds'
        $build | Should -Match 'BackupProductKeyDefault still holds a product key in clear text'
    }
    It 'the build turns OneDrive off by policy and drops its two first-logon entries from the Default profile, offline, before the first boot' {
        # Keystrokes go to the foreground window, whatever it is: the shell
        # gate failed when OneDrive's sign-in window popped over Slate on a
        # job VM (run 38491884857). Offline, so no first logon (the
        # temporary admin's included) installs or starts it; the Default
        # profile carries Run\OneDriveSetup and, after a per-machine
        # install, RunOnce\OneDrive.
        $build = Get-Content -Raw (Join-Path $goldenDir 'build-golden.ps1')
        $policy = $build.IndexOf('Use-GoldenHive -HivePath "$w\Windows\System32\config\SOFTWARE" -Name ''slate-golden-image'' -Script')
        $default = $build.IndexOf('Use-GoldenHive -HivePath "$w\Users\Default\NTUSER.DAT" -Name ''slate-golden-image-default'' -Script')
        foreach ($at in $policy, $default) {
            $at | Should -BeGreaterThan $build.IndexOf('Expand-WindowsImage')
            $at | Should -BeLessThan $build.IndexOf('Start-VM -Name $vmName')
        }
        $build | Should -Match ([regex]::Escape('Set-ItemProperty -Path $policy -Name DisableFileSyncNGSC -Value 1 -Type DWord'))
        $build | Should -Match ([regex]::Escape("@(@('Run', 'OneDriveSetup'), @('RunOnce', 'OneDrive'))"))
        # The key is made level by level: New-Item makes one key under an
        # existing parent, and -Force on an existing key deletes its values.
        $build | Should -Match 'New-GoldenRegistryKey -Path \$policy'
        @($build -split "`n" | Where-Object { $_ -match 'New-Item -Path' -and $_ -match '-Force' }) | Should -BeNullOrEmpty
    }
    It 'the build turns Windows'' own maintenance and updates off offline, before the first boot, and checks them in the sealed disk' {
        # A job VM starts from the same disk every time, so whatever Windows catches up on it does in every job, on the
        # physical disk both VMs share, and loses it at the job's end (run 52576198424).
        $build = Get-Content -Raw (Join-Path $goldenDir 'build-golden.ps1')
        $offline = $build.IndexOf('Use-GoldenHive -HivePath "$w\Windows\System32\config\SOFTWARE" -Name ''slate-golden-image'' -Script')
        $default = $build.IndexOf('Use-GoldenHive -HivePath "$w\Users\Default\NTUSER.DAT" -Name ''slate-golden-image-default'' -Script')
        $set = $build.IndexOf('Set-GoldenQuietSettings -SoftwareRoot $hive')
        $offline | Should -BeGreaterThan -1
        $set | Should -BeGreaterThan $offline
        $set | Should -BeLessThan $default
        $verify = $build.IndexOf('-Name ''slate-golden-verify'' -Copy -Script')
        $check = $build.IndexOf('Assert-GoldenQuietSettings -SoftwareRoot $hive')
        $check | Should -BeGreaterThan $verify
        $check | Should -BeLessThan $build.IndexOf('-Name ''slate-golden-verify-runner'' -Copy -Script')
    }
    It 'phase 1 turns off the services and tasks behind that work, after its installs' {
        $guest = Get-Content -Raw (Join-Path $goldenDir 'provision-guest.ps1')
        $services = $guest.IndexOf('foreach ($service in ''defragsvc'', ''InstallService'', ''edgeupdate'', ''edgeupdatem'') {')
        $tasks = $guest.IndexOf('foreach ($task in ''ScheduledDefrag'', ''MicrosoftEdgeUpdate*'') {')
        $services | Should -BeGreaterThan $guest.LastIndexOf('Invoke-Installer ')
        $tasks | Should -BeGreaterThan $services
        $tasks | Should -BeLessThan $guest.IndexOf('Restart-Computer -Force')
        $guest | Should -Match '(?m)^\s+Set-Service -Name \$service -StartupType Disabled -ErrorAction Stop\r?$'
        $guest | Should -Match '(?m)^\s+Get-ScheduledTask -TaskName \$task -ErrorAction Stop \| Disable-ScheduledTask -ErrorAction Stop \| Out-Null\r?$'
    }
    It 'phase 1 takes Defender''s newest definitions once, and a failure there does not fail the build' {
        # The image asks Defender not to update them in a job VM, so what it carries is what every job has.
        $code = @((Get-Content -Raw (Join-Path $goldenDir 'provision-guest.ps1')) -split "`n" | Where-Object { $_ -notmatch '^\s*#' }) -join "`n"
        # The source is named: the image's own policy leaves the default order with none.
        $code | Should -Match '(?s)try \{\s+Update-MpSignature -UpdateSource MicrosoftUpdateServer -ErrorAction Stop\s.*?\} catch \{\s+Write-Log "WARNING: '
        $code.IndexOf('Update-MpSignature') | Should -BeLessThan $code.IndexOf('Restart-Computer -Force')
    }
    It 'phase 2 removes OneDrive''s logon entries and Windows'' sign-in pages from the runner profile, before the completion marker, and no task' {
        # The sealed image boots every job VM into runner's profile as phase
        # 2 left it: what starts at that logon starts in every job.
        $user = Get-Content -Raw (Join-Path $goldenDir 'provision-runner-user.ps1')
        $marker = $user.LastIndexOf('.slate-golden-complete')
        foreach ($line in 'Remove-ItemProperty -Path "$currentVersion\Run" -Name OneDrive, OneDriveSetup',
                          'Remove-ItemProperty -Path "$currentVersion\RunOnce" -Name OneDrive',
                          'Set-ItemProperty -Path $contentDelivery -Name SubscribedContent-310093Enabled -Value 0 -Type DWord',
                          'Set-ItemProperty -Path $engagement -Name ScoobeSystemSettingEnabled -Value 0 -Type DWord') {
            $at = $user.IndexOf($line)
            $at | Should -BeGreaterThan -1 -Because $line
            $at | Should -BeLessThan $marker -Because $line
        }
        $user | Should -Match ([regex]::Escape("`$currentVersion = 'HKCU:\Software\Microsoft\Windows\CurrentVersion'"))
        # The build rejects an image with an OneDrive* task; removing one here
        # would hide that, and runner cannot remove a SYSTEM-owned one anyway.
        $user | Should -Not -Match 'Unregister-ScheduledTask'
        # Both keys are made without -Force (it deletes an existing key's values).
        $newItems = @($user -split "`n" | Where-Object { $_ -match 'New-Item -Path \$(contentDelivery|engagement)' })
        $newItems.Count | Should -Be 2
        @($newItems | Where-Object { $_ -match '-Force' }) | Should -BeNullOrEmpty
    }
    It 'the build verifies the policy, the task cache, runner''s logon entries, the sign-in pages and the per-user install in the sealed disk' {
        $build = Get-Content -Raw (Join-Path $goldenDir 'build-golden.ps1')
        $verify = $build.IndexOf('Mount-VHD -Path $OutPath -ReadOnly')
        $software = $build.IndexOf('Use-GoldenHive -HivePath "$w\Windows\System32\config\SOFTWARE" -Name ''slate-golden-verify'' -Copy -Script')
        $runner = $build.IndexOf('Use-GoldenHive -HivePath "$w\Users\runner\NTUSER.DAT" -Name ''slate-golden-verify-runner'' -Copy -Script')
        $software | Should -BeGreaterThan $verify
        $runner | Should -BeGreaterThan $software
        $build | Should -Match 'DisableFileSyncNGSC is not 1'
        $build | Should -Match ([regex]::Escape('Schedule\TaskCache\Tree'))
        $build | Should -Match ([regex]::Escape("-like 'OneDrive*'"))
        $build | Should -Match ([regex]::Escape("@(@('Run', 'OneDrive'), @('Run', 'OneDriveSetup'), @('RunOnce', 'OneDrive'))"))
        $build | Should -Match 'SubscribedContent-310093Enabled is not 0'
        $build | Should -Match 'ScoobeSystemSettingEnabled is not 0'
        $build | Should -Match ([regex]::Escape('Test-Path -LiteralPath "$w\Users\runner\AppData\Local\Microsoft\OneDrive\OneDrive.exe"'))
    }
    It 'Use-GoldenHive checks both reg.exe exit codes, unloads in finally after a full collection, and removes a copy with its transaction logs' {
        $build = Get-Content -Raw (Join-Path $goldenDir 'build-golden.ps1')
        $build | Should -Match 'if \(\$LASTEXITCODE -ne 0\) \{ throw "reg load exited'
        $build | Should -Match 'finally \{\s+\[gc\]::Collect\(\)\s+\[gc\]::WaitForPendingFinalizers\(\)\s+& reg\.exe unload "HKLM\\\$Name"'
        $build | Should -Match '\$unloadExit = \$LASTEXITCODE'
        # Warned inside the finally (a throw there is skipped while the
        # script block's own exception is in flight) and thrown after it.
        $build | Should -Match 'if \(\$unloadExit -ne 0\) \{ Write-Warning "reg unload exited'
        $build | Should -Match 'if \(\$unloadExit -ne 0\) \{ throw "reg unload exited'
        # reg.exe replays LOG1/LOG2 beside a copy, and adds files beside it:
        # the copy goes by -Path (a literal * removes nothing), with -Force
        # for the hidden+system attributes a profile hive carries.
        $build | Should -Match ([regex]::Escape("foreach (`$log in 'LOG1', 'LOG2')"))
        $build | Should -Match ([regex]::Escape('Remove-Item -Path "$path*" -Force'))
        $build | Should -Not -Match 'Remove-Item -LiteralPath "[^"]*\*"'
    }
    It 'the build script resolves -IsoPath to an absolute path before mounting it' {
        # Mount-DiskImage and Dismount-DiskImage need an absolute path.
        $text = Get-Content -Raw (Join-Path $goldenDir 'build-golden.ps1')
        $resolve = $text.IndexOf('$IsoPath = (Resolve-Path -LiteralPath $IsoPath).Path')
        $resolve | Should -BeGreaterThan -1
        $resolve | Should -BeLessThan $text.IndexOf('Mount-DiskImage -ImagePath')
    }
    It 'phase 1 downloads, installs and runs no .NET, and leaves C:\dotnet empty for runner' {
        # #1614, #2118 (CB-44): every CI job installs the SDK global.json pins into its own runner.temp. C:\dotnet,
        # its Defender exclusion, the machine variables and runner's ownership stay for a re-run of a run made
        # before CB-44, whose setup-dotnet installs into DOTNET_INSTALL_DIR without elevation. So every live line
        # of either phase that names dotnet is one of these, and none downloads, installs or runs it.
        $allowed = @(
            "Add-MpPreference -ExclusionPath 'C:\actions-runner', 'C:\dotnet', 'C:\Users\runner\.cargo', 'C:\Users\runner\.rustup' -ErrorAction SilentlyContinue",
            "New-Item -ItemType Directory -Force -Path 'C:\dotnet' | Out-Null",
            "[Environment]::SetEnvironmentVariable('DOTNET_ROOT', 'C:\dotnet', 'Machine')",
            "[Environment]::SetEnvironmentVariable('DOTNET_INSTALL_DIR', 'C:\dotnet', 'Machine')",
            "[Environment]::SetEnvironmentVariable('DOTNET_CLI_TELEMETRY_OPTOUT', '1', 'Machine')",
            "[Environment]::SetEnvironmentVariable('Path', `"C:\dotnet;`$machinePath`", 'Machine')",
            "foreach (`$dir in 'C:\actions-runner', 'C:\dotnet') {",
            "foreach (`$exe in 'SlateWindows.Tests.exe', 'testhost.exe', 'dotnet.exe') {")
        foreach ($phase in 'provision-guest.ps1', 'provision-runner-user.ps1') {
            $code = @((Get-Content -Raw (Join-Path $goldenDir $phase)) -split "`n" | Where-Object { $_ -notmatch '^\s*#' } | ForEach-Object { $_.Trim() })
            foreach ($line in @($code | Where-Object { $_ -match 'dotnet|dot\.net' })) {
                $allowed | Should -Contain $line -Because "$phase names .NET only to keep C:\dotnet for re-runs and to arm WER: $line"
            }
        }
        $guest = @((Get-Content -Raw (Join-Path $goldenDir 'provision-guest.ps1')) -split "`n" | Where-Object { $_ -notmatch '^\s*#' } | ForEach-Object { $_.Trim() })
        $made = [array]::IndexOf($guest, "New-Item -ItemType Directory -Force -Path 'C:\dotnet' | Out-Null")
        $made | Should -BeGreaterThan -1 -Because 'nothing installs into C:\dotnet now, so phase 1 makes it'
        $made | Should -BeLessThan ([array]::IndexOf($guest, "foreach (`$dir in 'C:\actions-runner', 'C:\dotnet') {")) -Because 'runner is given C:\dotnet after it exists'
    }
    It 'phase 1 arms WER full dumps for the three test processes into a folder runner can modify, with no WER window, after every install and before the restart' {
        # #1903: the keys are under HKLM, which runner cannot write, and the
        # crashing process writes its own dump, so runner must be able to write
        # the folder. A WER window would take the shell gate's keystrokes.
        $code = @((Get-Content -Raw (Join-Path $goldenDir 'provision-guest.ps1')) -split "`n" | Where-Object { $_ -notmatch '^\s*#' }) -join "`n"
        foreach ($line in "`$dumps = 'C:\slate-dumps'",
            'New-Item -ItemType Directory -Force -Path $dumps | Out-Null',
            "& icacls.exe `$dumps /inheritance:r /grant 'Administrators:(OI)(CI)F' /grant 'SYSTEM:(OI)(CI)F' /grant 'runner:(OI)(CI)M' | Out-Null",
            "Set-ItemProperty -Path 'HKLM:\SOFTWARE\Microsoft\Windows\Windows Error Reporting' -Name DontShowUI -Value 1 -Type DWord",
            "foreach (`$exe in 'SlateWindows.Tests.exe', 'testhost.exe', 'dotnet.exe') {",
            "`$key = `"HKLM:\SOFTWARE\Microsoft\Windows\Windows Error Reporting\LocalDumps\`$exe`"",
            'New-Item -Path $key -Force | Out-Null',
            'New-ItemProperty -Path $key -Name DumpFolder -PropertyType ExpandString -Value $dumps -Force | Out-Null',
            'New-ItemProperty -Path $key -Name DumpType -PropertyType DWord -Value 2 -Force | Out-Null',
            'New-ItemProperty -Path $key -Name DumpCount -PropertyType DWord -Value 4 -Force | Out-Null') {
            $code | Should -Match ([regex]::Escape($line)) -Because $line
        }
        # After every install (phase 1 runs no dotnet.exe at all, above) and after runner's grants: each anchor found,
        # so a removed anchor fails instead of passing at -1.
        $arm = $code.IndexOf("`$dumps = 'C:\slate-dumps'")
        $grant = $code.IndexOf("& icacls.exe `$dir /grant 'runner:(OI)(CI)F' /T /C")
        $grant | Should -BeGreaterThan -1
        $arm | Should -BeGreaterThan $grant
        $code.IndexOf('-Name DumpCount -PropertyType DWord -Value 4') | Should -BeLessThan $code.IndexOf('Restart-Computer -Force')
    }
    It 'the image, the build and the job script name the same three test processes, the image and the build the same folder, and no workflow names the folder' {
        function Get-ExeNames([string]$Text, [string]$Anchor) {
            $lines = @($Text -split "`n" | Where-Object { $_ -notmatch '^\s*#' -and $_.Contains($Anchor) })
            $lines.Count | Should -Be 1 -Because "one line holds $Anchor"
            @([regex]::Matches($lines[0], "'([^']+\.exe)'") | ForEach-Object { $_.Groups[1].Value })
        }
        # Every file under .github that names the folder: the dumps it holds are published only by the two jobs the
        # secret guard holds, through scripts/windows/wer-dumps.ps1, which reads the folder from the keys.
        function Get-FilesNaming([hashtable]$Files, [string]$Name) { @($Files.Keys | Where-Object { $Files[$_].IndexOf($Name, [StringComparison]::OrdinalIgnoreCase) -ge 0 } | Sort-Object) }
        $guest = Get-Content -Raw (Join-Path $goldenDir 'provision-guest.ps1')
        $build = Get-Content -Raw (Join-Path $goldenDir 'build-golden.ps1')
        $script = Get-Content -Raw (Join-Path $repoRoot 'scripts' 'windows' 'wer-dumps.ps1')
        $image = Get-ExeNames $guest 'foreach ($exe in '
        $image | Should -Be @('SlateWindows.Tests.exe', 'testhost.exe', 'dotnet.exe')
        Get-ExeNames $build '$werExecutables = ' | Should -Be $image
        Get-ExeNames $script '$Executables = ' | Should -Be $image
        $folder = [regex]::Match($guest, "(?m)^\s*\`$dumps = '([^']+)'").Groups[1].Value
        $folder | Should -Be 'C:\slate-dumps'
        [regex]::Match($build, "(?m)^\s*\`$werFolder = '([^']+)'").Groups[1].Value | Should -Be $folder
        # The workflow and action files whose change runs these tests (windows-runner-tests.yml's path list): every job
        # that can run on a home VM is in one of them, and a file outside the list would turn this red only on a later,
        # unrelated pull request.
        $lane = Get-Content -Raw (Join-Path $repoRoot '.github' 'workflows' 'windows-runner-tests.yml')
        $listed = @([regex]::Matches($lane, "(?m)^      - '(\.github/[^'*]+)'[ \t]*\r?$") | ForEach-Object { $_.Groups[1].Value })
        foreach ($onHome in '.github/workflows/windows.yml', '.github/workflows/nightly.yml', '.github/workflows/windows-ci-pilot.yml', '.github/actions/windows-native-build/action.yml') {
            $listed | Should -Contain $onHome -Because "$onHome holds jobs that can run on a home VM"
        }
        $github = @{}
        foreach ($path in $listed) { $github[$path] = Get-Content -Raw -LiteralPath (Join-Path $repoRoot $path) }
        Get-FilesNaming $github 'slate-dumps' | Should -BeNullOrEmpty
        # The teeth: a file that names the folder, by any path, is seen.
        Get-FilesNaming @{ 'quiet.yml' = "jobs:`n  a:`n    steps: []"; 'loud.yml' = "          path: 'C:\slate-dumps\**\*'"; 'upper.yml' = "          path: 'C:\SLATE-DUMPS'" } 'slate-dumps' | Should -Be @('loud.yml', 'upper.yml')
    }
    It 'only the app job and the model shards of windows.yml arm or collect WER dumps, in every workflow and action that runs on a home VM' {
        # The two jobs TestHostCrashDumpCensus holds to the secret guard. A third job that calls the script or names
        # the key would publish full dumps of its own processes unguarded; a composite action could do it for any job.
        function Get-ArmingJobs([string]$File, [string]$Text) {
            $lines = @($Text -split "`n" | ForEach-Object { $_.TrimEnd("`r") })
            $job = if ($File -like '*action.yml') { '(action)' } else { '(top level)' }
            $found = @()
            # A workflow's jobs only (its path filters may name the script); an action's whole file.
            $inJobs = $File -like '*action.yml'
            foreach ($line in $lines) {
                if (-not $inJobs) { $inJobs = ($line -eq 'jobs:'); continue }
                # A composite action runs inside whatever job uses it: the whole file is one unit.
                if ($File -notlike '*action.yml' -and $line -match '^  ([A-Za-z0-9_-]+):\s*$') { $job = $Matches[1]; continue }
                if ($line -match '^\s*#') { continue }
                # Windows paths ignore case, so the match does too.
                if ($line.IndexOf('wer-dumps.ps1', [StringComparison]::OrdinalIgnoreCase) -ge 0 -or $line.IndexOf('Windows Error Reporting\LocalDumps', [StringComparison]::OrdinalIgnoreCase) -ge 0) { $found += "${File}:$job" }
            }
            @($found | Select-Object -Unique)
        }
        $lane = Get-Content -Raw (Join-Path $repoRoot '.github' 'workflows' 'windows-runner-tests.yml')
        $listed = @([regex]::Matches($lane, "(?m)^      - '(\.github/[^'*]+\.ya?ml)'[ \t]*\r?$") | ForEach-Object { $_.Groups[1].Value })
        $listed | Should -Contain '.github/workflows/nightly.yml'
        $arming = @(foreach ($path in $listed) { Get-ArmingJobs $path (Get-Content -Raw -LiteralPath (Join-Path $repoRoot $path)) })
        $arming | Sort-Object | Should -Be @('.github/workflows/windows.yml:windows', '.github/workflows/windows.yml:windows-model-shard')
        # The teeth: a job that calls the script, a composite action that names the key, and a comment that names both.
        $planted = @(
            Get-ArmingJobs 'nightly.yml' "jobs:`n  stress:`n    steps:`n      - run: pwsh -NoProfile -File scripts/windows/wer-dumps.ps1 -Action Collect -Results x`n  quiet:`n    steps:`n      # wer-dumps.ps1 and Windows Error Reporting\LocalDumps are not used here`n      - run: echo"
            Get-ArmingJobs 'action.yml' "runs:`n  using: composite`n  steps:`n    - run: New-Item 'HKLM:\SOFTWARE\Microsoft\Windows\Windows Error Reporting\LocalDumps\a.exe'"
            Get-ArmingJobs 'upper.yml' "jobs:`n  shouting:`n    steps:`n      - run: pwsh -File SCRIPTS\WINDOWS\WER-DUMPS.PS1 -Action Arm -Results x"
        )
        $planted | Should -Be @('nightly.yml:stress', 'action.yml:(action)', 'upper.yml:shouting')
    }
    It 'the job script and the build read the LocalDumps key the image writes, the key WER reads' {
        # #1903: a script that writes or reads another key arms nothing WER reads, and every log line still looks
        # right. The image's key, from provisioning's loop, is the reference.
        $guest = Get-Content -Raw (Join-Path $goldenDir 'provision-guest.ps1')
        $imageKey = [regex]::Match($guest, '(?m)^\s*\$key = "(HKLM:\\[^"]+)\\\$exe"').Groups[1].Value
        $imageKey | Should -BeExactly 'HKLM:\SOFTWARE\Microsoft\Windows\Windows Error Reporting\LocalDumps'
        # The script's parameter default, read from its AST: the workflow never passes -KeyRoot.
        $errors = $null
        $ast = [System.Management.Automation.Language.Parser]::ParseFile((Join-Path $repoRoot 'scripts' 'windows' 'wer-dumps.ps1'), [ref]$null, [ref]$errors)
        @($errors).Count | Should -Be 0
        $keyRoot = @($ast.ParamBlock.Parameters | Where-Object { $_.Name.VariablePath.UserPath -eq 'KeyRoot' })
        $keyRoot.Count | Should -Be 1
        $keyRoot[0].DefaultValue.Value | Should -BeExactly $imageKey
        # The build reads the same key in the image's SOFTWARE hive, loaded under another root.
        $module = Get-Content -Raw (Join-Path $PSScriptRoot '..' 'SlateCiHost.psm1')
        $module | Should -Match ([regex]::Escape("`$wer = Join-Path `$SoftwareRoot 'Microsoft\Windows\Windows Error Reporting'"))
        $module | Should -Match ([regex]::Escape("(Join-Path `$wer `"LocalDumps\`$exe`")"))
        'HKLM:\SOFTWARE\' + 'Microsoft\Windows\Windows Error Reporting' + '\LocalDumps' | Should -BeExactly $imageKey
    }
    It 'the build gathers and checks the dumps and C:\dotnet in the sealed disk, in one verify' {
        $build = Get-Content -Raw (Join-Path $goldenDir 'build-golden.ps1')
        $start = $build.IndexOf('function Invoke-GoldenVerify')
        $start | Should -BeGreaterThan -1
        $body = $build.Substring($start, $build.IndexOf("`n}", $start) - $start)
        $software = $body.IndexOf('Use-GoldenHive -HivePath "$w\Windows\System32\config\SOFTWARE" -Name ''slate-golden-verify'' -Copy -Script')
        $softwareEnd = $body.IndexOf('Use-GoldenHive -HivePath "$w\Users\runner\NTUSER.DAT"')
        $software | Should -BeGreaterThan -1
        $softwareEnd | Should -BeGreaterThan $software
        # Read inside the loaded copy of the SOFTWARE hive.
        foreach ($read in '$gathered.Wer = Get-GoldenWerKeys -SoftwareRoot $hive -Executables $werExecutables',
            '$gathered.RunnerSid = Get-GoldenRunnerSid -SoftwareRoot $hive') {
            $at = $body.IndexOf($read)
            $at | Should -BeGreaterThan $software -Because $read
            $at | Should -BeLessThan $softwareEnd -Because $read
        }
        # Read from the mounted volume, then checked.
        $access = $body.IndexOf('$access = Get-GoldenFolderAccess -Path ($werFolder -replace ''^C:'', $w)')
        $dotnet = $body.IndexOf('$dotnet = Get-GoldenDotnetState -VolumeRoot $w')
        $wer = $body.IndexOf('Assert-GoldenWerDumps -Executables $werExecutables -Folder $werFolder -State $gathered.Wer -RunnerSid $gathered.RunnerSid -Access $access')
        # #2118: a fresh build refuses .NET in C:\dotnet, and -VerifyOnly prints it, so a disk built before CB-44
        # still re-verifies (the image's .NET is read by no job).
        $sdk = $body.IndexOf('Assert-GoldenNoDotnet -State $dotnet -VerifyOnly:$VerifyOnly')
        foreach ($at in $access, $dotnet) { $at | Should -BeGreaterThan $softwareEnd }
        $wer | Should -BeGreaterThan $access
        $sdk | Should -BeGreaterThan $dotnet
        $body | Should -Not -Match 'versions\.json' -Because 'the verify reads no pin from versions.json now that the image holds no .NET'
    }
    It 'the build runs the dump and .NET checks on every path that seals, with nothing able to skip them' {
        # Text can be commented out or made unreachable; the parsed script cannot. Each gather and check is a
        # statement of the verify's own try block (or of the hive block), the function has no return or exit, and
        # both the build and -VerifyOnly call it as a statement of their own, before they seal.
        $errors = $null
        $ast = [System.Management.Automation.Language.Parser]::ParseFile((Join-Path $goldenDir 'build-golden.ps1'), [ref]$null, [ref]$errors)
        @($errors).Count | Should -Be 0
        $verify = @($ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq 'Invoke-GoldenVerify' }, $true))
        $verify.Count | Should -Be 1
        @($verify[0].FindAll({ param($n) $n -is [System.Management.Automation.Language.ReturnStatementAst] -or $n -is [System.Management.Automation.Language.ExitStatementAst] }, $true)) | Should -BeNullOrEmpty
        # The commands a block runs as its own statements: a pipeline's commands, or those of an assignment whose
        # right side is a pipeline. Anything under an if, a loop, a switch or another statement is not counted, so
        # `$null = if ($false) { Assert-... }` hides nothing. A command that names -ErrorAction is not counted
        # either: it could turn the check's failure into nothing.
        function Get-StatementCommands($Block) {
            @(foreach ($statement in $Block.Statements) {
                    $pipeline = $null
                    if ($statement -is [System.Management.Automation.Language.PipelineAst]) { $pipeline = $statement }
                    elseif ($statement -is [System.Management.Automation.Language.AssignmentStatementAst] -and $statement.Right -is [System.Management.Automation.Language.PipelineAst]) { $pipeline = $statement.Right }
                    # A pipeline run in the background (`&`) does not hold the script until it fails.
                    if ($pipeline -and -not $pipeline.Background) {
                        foreach ($element in $pipeline.PipelineElements) {
                            if ($element -is [System.Management.Automation.Language.CommandAst] -and
                                -not @($element.CommandElements | Where-Object { $_ -is [System.Management.Automation.Language.CommandParameterAst] -and $_.ParameterName -in 'ErrorAction', 'EA' })) {
                                $element.GetCommandName()
                            }
                        }
                    }
                })
        }
        # Nothing catches a check's failure: no catch on the verify's try, no trap anywhere, and the script stops on errors.
        @($ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.TrapStatementAst] }, $true)) | Should -BeNullOrEmpty
        @($ast.EndBlock.Statements | Where-Object { $_ -is [System.Management.Automation.Language.AssignmentStatementAst] -and $_.Extent.Text -eq "`$ErrorActionPreference = 'Stop'" }).Count | Should -Be 1
        # The verify's try block: its own statements, not inside an if, a loop or another block.
        $try = @($verify[0].Body.EndBlock.Statements | Where-Object { $_ -is [System.Management.Automation.Language.TryStatementAst] })
        $try.Count | Should -Be 1
        @($try[0].CatchClauses).Count | Should -Be 0 -Because 'a catch would let the disk be sealed after a check failed'
        @($try[0].Body.Statements | Where-Object { $_ -is [System.Management.Automation.Language.ThrowStatementAst] }) | Should -BeNullOrEmpty -Because 'an unconditional throw would skip what follows it'
        $direct = Get-StatementCommands $try[0].Body
        foreach ($call in 'Use-GoldenHive', 'Get-GoldenFolderAccess', 'Get-GoldenDotnetState', 'Assert-GoldenWerDumps', 'Assert-GoldenNoDotnet') { $direct | Should -Contain $call -Because "$call runs whenever the verify runs" }
        # The SOFTWARE hive block's own statements gather the keys and runner's SID.
        $hiveBlocks = @($try[0].Body.FindAll({ param($n) $n -is [System.Management.Automation.Language.ScriptBlockExpressionAst] }, $true) | Where-Object { $_.Extent.Text -match 'DigitalProductId' })
        $hiveBlocks.Count | Should -Be 1
        $gathers = Get-StatementCommands $hiveBlocks[0].ScriptBlock.EndBlock
        foreach ($call in 'Get-GoldenWerKeys', 'Get-GoldenRunnerSid', 'Assert-GoldenQuietSettings') { $gathers | Should -Contain $call -Because "$call runs whenever the hive block does" }
        # The build path calls the verify at the script's top level; -VerifyOnly calls it in its own block. Both seal after.
        $top = Get-StatementCommands $ast.EndBlock
        $top | Should -Contain 'Invoke-GoldenVerify'
        $only = @($ast.EndBlock.Statements | Where-Object { $_ -is [System.Management.Automation.Language.IfStatementAst] -and $_.Clauses[0].Item1.Extent.Text -eq '$VerifyOnly' })
        $only.Count | Should -Be 1
        $onlyCalls = Get-StatementCommands $only[0].Clauses[0].Item2
        $onlyCalls | Should -Contain 'Invoke-GoldenVerify'
        [array]::IndexOf($onlyCalls, 'Invoke-GoldenVerify') | Should -BeLessThan ([array]::IndexOf($onlyCalls, 'Set-ItemProperty'))
        [array]::IndexOf($top, 'Invoke-GoldenVerify') | Should -BeLessThan ([array]::LastIndexOf($top, 'Set-ItemProperty'))
    }
    It 'scripts/windows/wer-dumps.ps1 parses, and these tests run when it changes' {
        # The app job and the model shards call it; a script that does not parse fails both at its first step (#1903).
        Test-ScriptParses (Join-Path $repoRoot 'scripts' 'windows' 'wer-dumps.ps1') | Should -BeTrue
        $lane = Get-Content -Raw (Join-Path $repoRoot '.github' 'workflows' 'windows-runner-tests.yml')
        ([regex]::Matches($lane, "(?m)^      - 'scripts/windows/wer-dumps\.ps1'[ \t]*\r?$")).Count | Should -Be 1
    }
    It 'each sealed-disk gather stops at its first error' {
        # A script module does not see the build's $ErrorActionPreference, so a gather that met a non-terminating
        # error would go on under the global preference and hand the checks a partial answer (the merge judge's N8).
        $errors = $null
        $ast = [System.Management.Automation.Language.Parser]::ParseFile((Join-Path $PSScriptRoot '..' 'SlateCiHost.psm1'), [ref]$null, [ref]$errors)
        @($errors).Count | Should -Be 0
        foreach ($name in 'Get-GoldenWerKeys', 'Get-GoldenRegistryValues', 'Get-GoldenRunnerSid', 'Get-GoldenFolderAccess', 'Get-GoldenDotnetState', 'Set-GoldenQuietSettings', 'Assert-GoldenQuietSettings') {
            $function = @($ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq $name }, $true))
            $function.Count | Should -Be 1 -Because $name
            $first = @($function[0].Body.EndBlock.Statements)[0]
            $first.Extent.Text | Should -BeExactly "`$ErrorActionPreference = 'Stop'" -Because "$name stops at its first error"
        }
    }
    It 'the WER probe generator parses, writes the probe from a commit with the steps it proves, and the runbook names it' {
        # The probe is the one proof that Windows writes a dump on a rebuilt home VM (#1903). Its generator lives here
        # so the runbook's step 8 runs without CB-43's pull request, and this fact fails when a step it copies is gone
        # (the merge judge's M4).
        $generator = Join-Path $goldenDir 'make-wer-probe.ps1'
        Test-ScriptParses $generator | Should -BeTrue
        $out = Join-Path $TestDrive 'probe'
        $said = & pwsh -NoProfile -File $generator -Repo $repoRoot -Ref HEAD -OutDir $out 2>&1
        $LASTEXITCODE | Should -Be 0 -Because ($said -join "`n")
        $probe = Get-Content -Raw -LiteralPath (Join-Path $out 'windows.yml')
        foreach ($job in 'windows', 'windows-model-shard') {
            $probe | Should -Match "(?m)^  ${job}:\r?$"
        }
        foreach ($step in '      - name: End the build servers before the test window (#1903)',
            '      - name: Arm Windows Error Reporting dumps for the test processes (#1826)',
            '      - name: Collect the Windows Error Reporting dumps the image armed (#1903)',
            '      - name: PROBE seed the keys as the image would, and refuse this runner''s writes (#1903)',
            '      - name: PROBE undo the seed') {
            ([regex]::Matches($probe, "(?m)^$([regex]::Escape($step))\r?$")).Count | Should -Be 2 -Because "the app job and the shard each run '$step'"
        }
        # The probe's install waits for a fetch, as the lane's does (#1614): each job starts the fetch, then installs.
        $sdkSteps = @([regex]::Matches($probe, '(?m)^      - name: (Start fetching the \.NET SDK|Set up \.NET 10|Record the \.NET SDK)\r?$') | ForEach-Object { $_.Groups[1].Value })
        $sdkSteps | Should -Be @('Start fetching the .NET SDK', 'Set up .NET 10', 'Record the .NET SDK', 'Start fetching the .NET SDK', 'Set up .NET 10', 'Record the .NET SDK')
        Test-Path -LiteralPath (Join-Path $out 'wer-probe.patch') -PathType Leaf | Should -BeTrue
        $runbook = Get-Content -Raw (Join-Path $repoRoot 'docs' 'runbooks' 'self-hosted-windows-runner.md')
        $runbook | Should -Match ([regex]::Escape('pwsh -NoProfile -File ci/windows-runner/golden/make-wer-probe.ps1 -Repo . -Ref origin/main -OutDir <a folder>'))
    }
    It 'the git settings helper leaves each variable it sets as it found it, unset ones unset' {
        # An empty GIT_EXTERNAL_DIFF names an external command that git cannot run, so a variable left set to empty breaks
        # every later diff (Codex on 46-40). PowerShell passes $null to a .NET call as an empty string.
        $names = 'GIT_EXTERNAL_DIFF', 'GIT_DIFF_OPTS', 'GIT_CONFIG_COUNT', 'GIT_CONFIG_KEY_0', 'GIT_CONFIG_VALUE_0'
        $before = @{}
        foreach ($name in $names) { $before[$name] = [Environment]::GetEnvironmentVariable($name) }
        try {
            foreach ($name in $names) { Remove-Item -LiteralPath "env:$name" -ErrorAction Ignore }
            Invoke-WithGitSettings -Config ([ordered]@{ 'diff.context' = '1' }) -ExternalDiff 'true' -DiffOptions '-u1' -Script { }
            foreach ($name in $names) { Test-Path -LiteralPath "env:$name" | Should -BeFalse -Because "$name was unset before" }
        } finally {
            foreach ($name in $names) {
                if ($null -eq $before[$name]) { Remove-Item -LiteralPath "env:$name" -ErrorAction Ignore } else { Set-Item -LiteralPath "env:$name" -Value $before[$name] }
            }
        }
    }
    It 'the WER probe generator writes its patch with git''s own diff, whatever diff settings the developer has' {
        # #1955 (CB-43's judge, D3): diff.external, GIT_EXTERNAL_DIFF, a textconv (an attribute's driver or the default
        # driver) or a clean filter would run a developer's tool for the patch; a binary attribute, diff.default.binary or
        # core.bigFileThreshold would empty it; diff.mnemonicPrefix or diff.srcPrefix and diff.dstPrefix would change its
        # headers; and diff.context or GIT_DIFF_OPTS would leave it no context, so it would not apply. (diff.noprefix is left out: it prints these a/ and b/ paths bare, so it
        # would hide the others.)
        $generator = Join-Path $goldenDir 'make-wer-probe.ps1'
        $out = Join-Path $TestDrive 'probe-config'
        $sentinel = (Join-Path $TestDrive 'a-tool-ran') -replace '\\', '/'
        $tool = (Join-Path $TestDrive 'tool.sh') -replace '\\', '/'
        $attributes = (Join-Path $TestDrive 'attributes') -replace '\\', '/'
        [IO.File]::WriteAllText($tool, "#!/bin/sh`necho ran >> '$sentinel'`ncat `"`$1`"`n")
        if (-not $IsWindows) { & chmod +x $tool }
        [IO.File]::WriteAllText($attributes, "*.yml diff=probe filter=probe`n")
        # git runs these through a shell, so the path is quoted.
        $run = "'$tool'"
        $config = [ordered]@{
            'diff.external' = $run; 'diff.mnemonicPrefix' = 'true'; 'diff.srcPrefix' = 'SRC/'; 'diff.dstPrefix' = 'DST/'
            'core.attributesFile' = $attributes; 'diff.probe.textconv' = $run; 'diff.probe.command' = $run
            'diff.probe.binary' = 'true'; 'filter.probe.clean' = $run
            'diff.default.textconv' = $run; 'diff.default.binary' = 'true'; 'core.bigFileThreshold' = '1'
            'diff.context' = '0'; 'diff.suppressBlankEmpty' = 'true'
        }
        $control = Join-Path $TestDrive 'control'
        New-Item -ItemType Directory -Force (Join-Path $control 'a'), (Join-Path $control 'b') | Out-Null
        [IO.File]::WriteAllText((Join-Path $control 'a' 'w.yml'), "x`n")
        [IO.File]::WriteAllText((Join-Path $control 'b' 'w.yml'), "y`n")
        Invoke-WithGitSettings -Config $config -ExternalDiff $run -DiffOptions '--unified=0' -Script {
            # The positive controls: on this platform each route runs the tool, while the flags that stop it are absent.
            Push-Location $control
            try {
                foreach ($flags in @(, @()) + @(, @('--no-ext-diff')) + @(, @('--no-ext-diff', '--no-textconv'))) {
                    $null = git diff --no-index @flags a/w.yml b/w.yml 2>&1
                    Test-Path -LiteralPath $sentinel | Should -BeTrue -Because "git diff --no-index $($flags -join ' ') runs the tool on this platform"
                    Remove-Item -LiteralPath $sentinel
                }
            } finally { Pop-Location }
            # Under a console that is not UTF-8 (code page 437, as on this repository's Windows desktops), so the a/ copy's
            # bytes are measured too.
            $said = & pwsh -NoProfile -Command {
                param($Generator, $Repo, $OutDir)
                [Console]::OutputEncoding = [Text.Encoding]::GetEncoding(437)
                & $Generator -Repo $Repo -Ref HEAD -OutDir $OutDir
            } -args $generator, $repoRoot, $out 2>&1
            $LASTEXITCODE | Should -Be 0 -Because ($said -join "`n")
        }
        Test-Path -LiteralPath $sentinel | Should -BeFalse -Because 'the patch comes from git''s own diff, not a developer''s tool'
        $patch = @(Get-Content -LiteralPath (Join-Path $out 'wer-probe.patch'))
        $patch[0] | Should -BeExactly 'diff --git a/.github/workflows/windows.yml b/.github/workflows/windows.yml'
        $patch | Should -Contain '--- a/.github/workflows/windows.yml'
        $patch | Should -Contain '+++ b/.github/workflows/windows.yml'
        @($patch | Where-Object { $_ -match '^@@ -\d+(,\d+)? \+\d+(,\d+)? @@' }).Count | Should -BeGreaterThan 0
        Test-WerProbePatchApplies $out
        # The a/ copy is the committed file byte for byte, whatever code page the generator's console has.
        $committed = git -C $repoRoot rev-parse 'HEAD:.github/workflows/windows.yml'
        $copy = git hash-object --no-filters (Join-Path $out 'a' '.github' 'workflows' 'windows.yml')
        $copy | Should -BeExactly $committed -Because 'the a/ copy holds the committed bytes'
        # The header, the script's leading comment block, names every file the generator writes under -OutDir.
        $header = @()
        foreach ($line in Get-Content -LiteralPath $generator) { if ($line -notmatch '^#') { break }; $header += $line }
        foreach ($file in 'a/.github/workflows/windows.yml', 'b/.github/workflows/windows.yml', 'wer-probe.patch') {
            ($header -join "`n") | Should -Match ([regex]::Escape($file)) -Because "the header names $file"
        }
    }
    It 'the WER probe generator reads no repository''s attributes or config, wherever its folder is and whatever GIT_DIR names' {
        # #1955 (Codex on 46-40): in a repository's top folder, or under a GIT_DIR (a git hook sets it), a --no-index
        # diff reads the repository's attributes, which can name a clean filter; and a repository around the folder
        # lends the diff its config. Here -OutDir is the top of a repository with both, and GIT_DIR names another
        # repository, holding the commit the generator reads, whose attributes name the filter too.
        $generator = Join-Path $goldenDir 'make-wer-probe.ps1'
        $sentinel = (Join-Path $TestDrive 'a-repository-tool-ran') -replace '\\', '/'
        $tool = (Join-Path $TestDrive 'repository-tool.sh') -replace '\\', '/'
        [IO.File]::WriteAllText($tool, "#!/bin/sh`necho ran >> '$sentinel'`ncat`n")
        if (-not $IsWindows) { & chmod +x $tool }
        $run = "'$tool'"
        $out = Join-Path $TestDrive 'probe-repository'
        $other = Join-Path $TestDrive 'other-repository'
        foreach ($repository in $out, $other) {
            $null = git init -q $repository 2>&1
            $LASTEXITCODE | Should -Be 0
            git -C $repository config filter.probe.clean $run
        }
        $null = New-Item -ItemType Directory -Force (Join-Path $other '.github' 'workflows')
        Copy-Item -LiteralPath (Join-Path $repoRoot '.github' 'workflows' 'windows.yml') -Destination (Join-Path $other '.github' 'workflows' 'windows.yml')
        $null = git -C $other -c core.autocrlf=false add .github/workflows/windows.yml 2>&1
        $null = git -C $other -c user.name=probe -c user.email=probe@invalid -c commit.gpgsign=false commit -q -m probe 2>&1
        $LASTEXITCODE | Should -Be 0
        foreach ($repository in $out, $other) {
            [IO.File]::WriteAllText((Join-Path $repository '.git' 'info' 'attributes'), "*.yml filter=probe`n")
        }
        [IO.File]::WriteAllText((Join-Path $out '.gitattributes'), "*.yml filter=probe`n")
        # A repository's config that reaches the diff fails it.
        git -C $out config diff.orderFile ((Join-Path $TestDrive 'no-such-order-file') -replace '\\', '/')
        # The positive controls: each route runs the tool, or fails the diff, while the generator's guards are absent.
        $control = Join-Path $out 'control'
        New-Item -ItemType Directory -Force (Join-Path $control 'a'), (Join-Path $control 'b') | Out-Null
        [IO.File]::WriteAllText((Join-Path $control 'a' 'w.yml'), "x`n")
        [IO.File]::WriteAllText((Join-Path $control 'b' 'w.yml'), "y`n")
        Push-Location $out
        try { $null = git diff --no-index control/a/w.yml control/b/w.yml 2>&1 } finally { Pop-Location }
        Test-Path -LiteralPath $sentinel | Should -BeTrue -Because 'a diff in a repository''s top folder runs its filter on this platform'
        Remove-Item -LiteralPath $sentinel
        Push-Location $control
        try { $null = git diff --no-index a/w.yml b/w.yml 2>&1 } finally { Pop-Location }
        $LASTEXITCODE | Should -Be 128 -Because 'a diff below a repository''s top folder reads its config on this platform'
        Remove-Item -LiteralPath $control -Recurse
        $gitDir = $env:GIT_DIR
        try {
            $env:GIT_DIR = Join-Path $other '.git'
            Push-Location $TestDrive
            try {
                New-Item -ItemType Directory -Force 'gd/a', 'gd/b' | Out-Null
                [IO.File]::WriteAllText((Join-Path $TestDrive 'gd' 'a' 'w.yml'), "x`n")
                [IO.File]::WriteAllText((Join-Path $TestDrive 'gd' 'b' 'w.yml'), "y`n")
                Set-Location 'gd'
                $null = git diff --no-index a/w.yml b/w.yml 2>&1
            } finally { Pop-Location }
            Test-Path -LiteralPath $sentinel | Should -BeTrue -Because 'a diff under GIT_DIR runs that repository''s filter on this platform'
            Remove-Item -LiteralPath $sentinel
            $said = & pwsh -NoProfile -File $generator -Repo $other -Ref HEAD -OutDir $out 2>&1
            $LASTEXITCODE | Should -Be 0 -Because ($said -join "`n")
        } finally { $env:GIT_DIR = $gitDir }
        Test-Path -LiteralPath $sentinel | Should -BeFalse -Because 'no repository''s filter runs for the patch'
        @(Get-ChildItem -Force -LiteralPath $out -Filter '.diff-*').Count | Should -Be 0 -Because 'the diff''s own folder is removed'
        Test-WerProbePatchApplies $out
    }
    It 'the WER probe generator leaves its caller''s console encoding as it found it, when it runs and when git fails' {
        # It reads git's output as UTF-8; run with & in a caller's session, it must not leave that session decoding as UTF-8
        # (Codex on 46-40). Each case runs in the same process as the generator, under code page 437.
        $generator = Join-Path $goldenDir 'make-wer-probe.ps1'
        $cases = [ordered]@{
            'a run' = @{ Ref = 'HEAD'; Config = [ordered]@{} }
            'a failing git show' = @{ Ref = 'refs/heads/no-such-ref-for-the-probe'; Config = [ordered]@{} }
            'a failing git diff' = @{ Ref = 'HEAD'; Config = [ordered]@{ 'diff.orderFile' = (Join-Path $TestDrive 'no-such-order-file') -replace '\\', '/' } }
        }
        $i = 0
        foreach ($case in $cases.Keys) {
            $out = Join-Path $TestDrive "probe-encoding-$i"
            $i++
            $run = {
                $said = & pwsh -NoProfile -Command {
                    param($Generator, $Repo, $Ref, $OutDir)
                    [Console]::OutputEncoding = [Text.Encoding]::GetEncoding(437)
                    try { $null = & $Generator -Repo $Repo -Ref $Ref -OutDir $OutDir } catch { }
                    "console code page after: $([Console]::OutputEncoding.CodePage)"
                } -args $generator, $repoRoot, $cases[$case].Ref, $out 2>&1
                $said
            }
            $said = if ($cases[$case].Config.Count) { Invoke-WithGitSettings -Config $cases[$case].Config -Script $run } else { & $run }
            ($said -join "`n") | Should -Match 'console code page after: 437' -Because "after $case the caller's console decodes as it did"
        }
    }
    It 'the WER probe generator stops when git''s diff fails, and writes no patch' {
        # A diff that fails writes nothing to read; the patch would be empty and the run would still say it was written.
        # A missing order file fails git diff and leaves git show alone.
        $generator = Join-Path $goldenDir 'make-wer-probe.ps1'
        $out = Join-Path $TestDrive 'probe-failing-diff'
        $config = [ordered]@{ 'diff.orderFile' = (Join-Path $TestDrive 'no-such-order-file') -replace '\\', '/' }
        Invoke-WithGitSettings -Config $config -Script {
            $said = & pwsh -NoProfile -File $generator -Repo $repoRoot -Ref HEAD -OutDir $out 2>&1
            $LASTEXITCODE | Should -Not -Be 0 -Because ($said -join "`n")
            ($said -join "`n") | Should -Match 'git diff exited 128'
        }
        Test-Path -LiteralPath (Join-Path $out 'wer-probe.patch') | Should -BeFalse
    }
    It 'the build re-verifies a disk with -VerifyOnly, without the ISO, the key prompt or the boot, and seals only after the checks' {
        # A check that refuses a correct image costs a fix and a re-verify of minutes, not a second rebuild.
        $build = Get-Content -Raw (Join-Path $goldenDir 'build-golden.ps1')
        foreach ($parameter in "[Parameter(Mandatory, ParameterSetName = 'Build')][string]`$IsoPath",
            "[Parameter(ParameterSetName = 'Build')][switch]`$Rotate",
            "[Parameter(Mandatory, ParameterSetName = 'VerifyOnly')][switch]`$VerifyOnly") {
            $build | Should -Match ([regex]::Escape($parameter)) -Because $parameter
        }
        $start = $build.IndexOf('if ($VerifyOnly) {')
        $start | Should -BeGreaterThan -1
        $block = $build.Substring($start, $build.IndexOf("`n}", $start) - $start)
        $missing = $block.IndexOf('if (-not (Test-Path -LiteralPath $OutPath)) { throw')
        $sealed = $block.IndexOf('if ((Get-Item -LiteralPath $OutPath).IsReadOnly) { throw')
        $verify = $block.IndexOf("`n    Invoke-GoldenVerify")
        $remove = $block.IndexOf('Remove-VM -Name $vmName -Force')
        $seal = $block.IndexOf('Set-ItemProperty -LiteralPath $OutPath -Name IsReadOnly -Value $true')
        $missing | Should -BeGreaterThan -1
        $sealed | Should -BeGreaterThan $missing
        $verify | Should -BeGreaterThan $sealed
        $remove | Should -BeGreaterThan $verify
        $seal | Should -BeGreaterThan $remove
        $block | Should -Match '(?m)^\s+return\s*$'
        foreach ($skipped in 'Mount-DiskImage', 'Read-Host', 'New-VM', 'Start-VM', 'Expand-WindowsImage', 'Rename-Item') { $block | Should -Not -Match $skipped }
        foreach ($first in 'Mount-DiskImage -ImagePath', 'Read-Host -Prompt', "if (Get-VM -Name `$vmName -ErrorAction SilentlyContinue) { throw") { $start | Should -BeLessThan $build.IndexOf($first) -Because $first }
        # The function is defined before the block calls it: a script runs top to bottom.
        $build.IndexOf('function Invoke-GoldenVerify') | Should -BeLessThan $start
    }
    It 'the full build verifies with the same function, before it removes the build VM and seals the disk' {
        $build = Get-Content -Raw (Join-Path $goldenDir 'build-golden.ps1')
        $tail = $build.Substring($build.IndexOf('Start-VM -Name $vmName'))
        $verify = $tail.IndexOf("`nInvoke-GoldenVerify")
        $remove = $tail.IndexOf("`nRemove-VM -Name `$vmName -Force")
        $seal = $tail.IndexOf("`nSet-ItemProperty -LiteralPath `$OutPath -Name IsReadOnly -Value `$true")
        $verify | Should -BeGreaterThan -1
        $remove | Should -BeGreaterThan $verify
        $seal | Should -BeGreaterThan $remove
        # One verify: the sealed-disk checks live in the function alone.
        ([regex]::Matches($build, [regex]::Escape('Mount-VHD -Path $OutPath -ReadOnly'))).Count | Should -Be 1
        $build.IndexOf('Mount-VHD -Path $OutPath -ReadOnly') | Should -BeGreaterThan $build.IndexOf('function Invoke-GoldenVerify')
    }
}

Describe 'Assert-GoldenWerDumps' {
    # #1903: the sealed disk's dump keys and folder, as the build gathers them (hashtables: the module runs under
    # Set-StrictMode). Every condition is a case, so a check that lets its defect through is seen here, not after the
    # owner's two-hour rebuild.
    BeforeAll {
        $script:runnerSid = 'S-1-5-21-1000-2000-3000-1001'
        $script:exes = 'SlateWindows.Tests.exe', 'testhost.exe', 'dotnet.exe'
        function New-GoodState {
            $keys = @{}
            # Each value with its registry kind: WER reads DumpType, DumpCount and DontShowUI as DWORDs and DumpFolder as
            # an expandable string.
            foreach ($exe in $exes) { $keys[$exe] = @{ DumpFolder = 'C:\slate-dumps'; DumpFolderKind = 'ExpandString'; DumpType = 2; DumpTypeKind = 'DWord'; DumpCount = 4; DumpCountKind = 'DWord' } }
            @{ DontShowUI = 1; DontShowUIKind = 'DWord'; Dumps = $keys }
        }
        function New-Ace([string]$Sid, [long]$Rights, [bool]$Allow = $true, [bool]$ObjectInherit = $true, [bool]$InheritOnly = $false) {
            @{ Sid = $Sid; Allow = $Allow; Rights = $Rights; ContainerInherit = $true; ObjectInherit = $ObjectInherit; InheritOnly = $InheritOnly }
        }
        # icacls's F is 0x1F01FF and M is 0x1301BF.
        function New-GoodAccess { @{ Exists = $true; Protected = $true; Children = @(); Aces = @((New-Ace 'S-1-5-32-544' 0x1F01FF), (New-Ace 'S-1-5-18' 0x1F01FF), (New-Ace $runnerSid 0x1301BF)) } }
        function Invoke-Check($State, $Access) { Assert-GoldenWerDumps -Executables $exes -Folder 'C:\slate-dumps' -State $State -RunnerSid $runnerSid -Access $Access }
    }
    It 'passes an image armed as provisioning arms it' {
        { Invoke-Check (New-GoodState) (New-GoodAccess) } | Should -Not -Throw
    }
    It 'refuses <Case>' -ForEach @(
        @{ Case = 'a missing key'; Change = { param($s, $a) $s.Dumps['testhost.exe'] = $null }; Message = '*LocalDumps\testhost.exe*' }
        @{ Case = 'a mini dump'; Change = { param($s, $a) $s.Dumps['dotnet.exe'].DumpType = 1 }; Message = '*DumpType*' }
        @{ Case = 'no dump count'; Change = { param($s, $a) $s.Dumps['dotnet.exe'].DumpCount = $null }; Message = '*DumpCount*' }
        @{ Case = 'another folder'; Change = { param($s, $a) $s.Dumps['SlateWindows.Tests.exe'].DumpFolder = 'C:\dumps' }; Message = '*DumpFolder*' }
        @{ Case = 'a WER window'; Change = { param($s, $a) $s.DontShowUI = $null }; Message = '*DontShowUI*' }
        @{ Case = 'runner reading only'; Change = { param($s, $a) $a.Aces[2].Rights = 0x1200A9 }; Message = '*Modify*' }
        @{ Case = 'runner''s entry inherit-only'; Change = { param($s, $a) $a.Aces[2].InheritOnly = $true }; Message = '*Modify*' }
        @{ Case = 'runner''s entry without object inherit'; Change = { param($s, $a) $a.Aces[2].ObjectInherit = $false }; Message = '*Modify*' }
        @{ Case = 'a deny entry'; Change = { param($s, $a) $a.Aces += , (New-Ace 'S-1-5-7' 0x116 -Allow $false) }; Message = '*deny*' }
        @{ Case = 'Users granted write'; Change = { param($s, $a) $a.Aces += , (New-Ace 'S-1-5-32-545' 0x1301BF) }; Message = '*S-1-5-32-545*' }
        @{ Case = 'an inherited ACL'; Change = { param($s, $a) $a.Protected = $false }; Message = '*inherit*' }
        @{ Case = 'a file in the folder'; Change = { param($s, $a) $a.Children = @('old.dmp') }; Message = '*old.dmp*' }
        @{ Case = 'no folder'; Change = { param($s, $a) $a.Exists = $false }; Message = '*does not exist*' }
        @{ Case = 'a DumpType written as a string'; Change = { param($s, $a) $s.Dumps['testhost.exe'].DumpType = '2'; $s.Dumps['testhost.exe'].DumpTypeKind = 'String' }; Message = '*DumpType*String*' }
        @{ Case = 'a DumpCount written as a QWORD'; Change = { param($s, $a) $s.Dumps['dotnet.exe'].DumpCountKind = 'QWord' }; Message = '*DumpCount*QWord*' }
        @{ Case = 'DontShowUI written as a string'; Change = { param($s, $a) $s.DontShowUI = '1'; $s.DontShowUIKind = 'String' }; Message = '*DontShowUI*String*' }
        @{ Case = 'a DumpFolder written as a plain string'; Change = { param($s, $a) $s.Dumps['SlateWindows.Tests.exe'].DumpFolderKind = 'String' }; Message = '*DumpFolder*String*' }
    ) {
        $state = New-GoodState
        $access = New-GoodAccess
        & $Change $state $access
        { Invoke-Check $state $access } | Should -Throw $Message
    }
}

Describe 'Assert-GoldenNoDotnet' {
    # #2118 (CB-44): the image installs no .NET. A fresh build refuses any entry at all in C:\dotnet, which only a
    # regression in provisioning could put there; -VerifyOnly prints what a disk holds and refuses none of it, so a
    # disk built before CB-44 (SDK 10.0.402, runtimes 10.0.13) still re-verifies: no job reads it.
    BeforeAll {
        function New-State([string[]]$Sdks = @(), [string[]]$NetCore = @(), [string[]]$WindowsDesktop = @(), [string[]]$Entries = @()) {
            @{ Sdks = @($Sdks); NetCore = @($NetCore); WindowsDesktop = @($WindowsDesktop); Entries = @($Entries) }
        }
    }
    It 'a fresh build accepts an empty C:\dotnet and prints it' {
        $out = Assert-GoldenNoDotnet -State (New-State) 6>&1 | Out-String
        $out | Should -Match ([regex]::Escape('C:\dotnet holds SDK none; Microsoft.NETCore.App none; Microsoft.WindowsDesktop.App none; entries none'))
    }
    It 'a fresh build refuses <Case> in C:\dotnet' -ForEach @(
        @{ Case = 'an SDK'; State = @{ Sdks = @('10.0.404'); NetCore = @(); WindowsDesktop = @(); Entries = @('sdk') }; Message = '*SDK 10.0.404*' }
        @{ Case = 'a NETCore runtime'; State = @{ Sdks = @(); NetCore = @('10.0.15'); WindowsDesktop = @(); Entries = @('shared') }; Message = '*Microsoft.NETCore.App 10.0.15*' }
        @{ Case = 'a WindowsDesktop runtime'; State = @{ Sdks = @(); NetCore = @(); WindowsDesktop = @('10.0.15'); Entries = @('shared') }; Message = '*Microsoft.WindowsDesktop.App 10.0.15*' }
        @{ Case = 'an entry that is no SDK and no runtime'; State = @{ Sdks = @(); NetCore = @(); WindowsDesktop = @(); Entries = @('dotnet.exe') }; Message = '*entries dotnet.exe, but*' }
    ) {
        { Assert-GoldenNoDotnet -State $State 6>&1 | Out-Null } | Should -Throw $Message
    }
    It '-VerifyOnly accepts a disk built from main before CB-44 and prints what it holds' {
        $out = Assert-GoldenNoDotnet -State (New-State '10.0.402' '10.0.13' '10.0.13' 'dotnet.exe', 'host', 'sdk', 'shared') -VerifyOnly 6>&1 | Out-String
        $out | Should -Match ([regex]::Escape('C:\dotnet holds SDK 10.0.402; Microsoft.NETCore.App 10.0.13; Microsoft.WindowsDesktop.App 10.0.13; entries dotnet.exe, host, sdk, shared'))
    }
}

Describe 'the sealed-disk gather' -Skip:(-not $IsWindows) {
    # Windows only (the registry, ACLs): windows-runner-tests.yml's Linux runner skips it, and windows-golden.yml runs
    # it on Windows. A SOFTWARE hive and a volume as the build sees them, with BUILTIN\Users in runner's place.
    BeforeAll {
        # runner's SID: BUILTIN\Users, a group, so never the account the job runs as. The job's own SID would not do
        # as SYSTEM: the fixture seeds SYSTEM's profile and grants SYSTEM the folder, so runner and SYSTEM would be
        # one. Every Windows maps this SID, icacls takes it by number, and a job that is neither SYSTEM nor elevated
        # still reads and writes the folder as a member of Users.
        $script:sid = 'S-1-5-32-545'
        $script:exes = 'SlateWindows.Tests.exe', 'testhost.exe', 'dotnet.exe'
        function Invoke-Gather([switch]$VerifyOnly) {
            $state = Get-GoldenWerKeys -SoftwareRoot $soft -Executables $exes
            $runner = Get-GoldenRunnerSid -SoftwareRoot $soft
            $access = Get-GoldenFolderAccess -Path (Join-Path $vol 'slate-dumps')
            $dotnet = Get-GoldenDotnetState -VolumeRoot $vol
            Assert-GoldenWerDumps -Executables $exes -Folder 'C:\slate-dumps' -State $state -RunnerSid $runner -Access $access
            Assert-GoldenNoDotnet -State $dotnet -VerifyOnly:$VerifyOnly 6>$null
            @{ Runner = $runner; Dotnet = $dotnet }
        }
        # A disk built from main before CB-44: the SDK and runtimes CB-43's provisioning installed.
        function Add-MainDotnet {
            foreach ($dir in 'dotnet\sdk\10.0.402', 'dotnet\shared\Microsoft.NETCore.App\10.0.13', 'dotnet\shared\Microsoft.WindowsDesktop.App\10.0.13') {
                New-Item -ItemType Directory -Force -Path (Join-Path $vol $dir) | Out-Null
            }
        }
    }
    BeforeEach {
        $script:soft = 'TestRegistry:\SOFTWARE-' + [guid]::NewGuid().ToString('N')
        $wer = "$soft\Microsoft\Windows\Windows Error Reporting"
        New-Item -Path "$wer\LocalDumps" -Force | Out-Null
        New-ItemProperty -Path $wer -Name DontShowUI -PropertyType DWord -Value 1 | Out-Null
        foreach ($exe in $exes) {
            New-Item -Path "$wer\LocalDumps\$exe" | Out-Null
            New-ItemProperty -Path "$wer\LocalDumps\$exe" -Name DumpFolder -PropertyType ExpandString -Value 'C:\slate-dumps' | Out-Null
            New-ItemProperty -Path "$wer\LocalDumps\$exe" -Name DumpType -PropertyType DWord -Value 2 | Out-Null
            New-ItemProperty -Path "$wer\LocalDumps\$exe" -Name DumpCount -PropertyType DWord -Value 4 | Out-Null
        }
        $profiles = "$soft\Microsoft\Windows NT\CurrentVersion\ProfileList"
        New-Item -Path "$profiles\S-1-5-18" -Force | Out-Null
        New-ItemProperty -Path "$profiles\S-1-5-18" -Name ProfileImagePath -PropertyType ExpandString -Value '%systemroot%\system32\config\systemprofile' | Out-Null
        New-Item -Path "$profiles\$sid" | Out-Null
        New-ItemProperty -Path "$profiles\$sid" -Name ProfileImagePath -PropertyType ExpandString -Value 'C:\Users\runner' | Out-Null
        $script:vol = Join-Path $TestDrive ('vol-' + [guid]::NewGuid().ToString('N'))
        # As provisioning makes them: the dumps folder, and an empty C:\dotnet (#2118).
        foreach ($dir in 'slate-dumps', 'dotnet') {
            New-Item -ItemType Directory -Force -Path (Join-Path $vol $dir) | Out-Null
        }
        # As provisioning makes it.
        & icacls.exe (Join-Path $vol 'slate-dumps') /inheritance:r /grant 'Administrators:(OI)(CI)F' /grant 'SYSTEM:(OI)(CI)F' /grant "*${sid}:(OI)(CI)M" | Out-Null
        $LASTEXITCODE | Should -Be 0
    }
    It 'gathers an image armed as provisioning arms it, with no .NET, and both checks pass' {
        $found = Invoke-Gather
        $found.Runner | Should -Be $sid
        foreach ($name in 'Sdks', 'NetCore', 'WindowsDesktop', 'Entries') { @($found.Dotnet[$name]) | Should -BeNullOrEmpty -Because $name }
    }
    It 'gathers a disk built from main before CB-44 and passes it under -VerifyOnly, with what C:\dotnet holds' {
        Add-MainDotnet
        $found = Invoke-Gather -VerifyOnly
        $found.Dotnet.Sdks | Should -Be @('10.0.402')
        $found.Dotnet.NetCore | Should -Be @('10.0.13')
        $found.Dotnet.WindowsDesktop | Should -Be @('10.0.13')
        $found.Dotnet.Entries | Should -Be @('sdk', 'shared')
    }
    It 'refuses <Case>' -ForEach @(
        @{ Case = 'a second runner profile'; Message = '*runner*'; Change = {
                New-Item -Path "$soft\Microsoft\Windows NT\CurrentVersion\ProfileList\S-1-5-21-9-9-9-1002" | Out-Null
                New-ItemProperty -Path "$soft\Microsoft\Windows NT\CurrentVersion\ProfileList\S-1-5-21-9-9-9-1002" -Name ProfileImagePath -PropertyType ExpandString -Value 'D:\Users\runner' | Out-Null } }
        @{ Case = 'no runner profile'; Message = '*runner*'; Change = {
                Set-ItemProperty -Path "$soft\Microsoft\Windows NT\CurrentVersion\ProfileList\$sid" -Name ProfileImagePath -Value 'C:\Users\runner2' } }
        @{ Case = 'a mini dump key'; Message = '*DumpType*'; Change = {
                Set-ItemProperty -Path "$soft\Microsoft\Windows\Windows Error Reporting\LocalDumps\testhost.exe" -Name DumpType -Value 1 } }
        @{ Case = 'a DumpType written as a string'; Message = '*DumpType*String*'; Change = {
                Remove-ItemProperty -Path "$soft\Microsoft\Windows\Windows Error Reporting\LocalDumps\testhost.exe" -Name DumpType
                New-ItemProperty -Path "$soft\Microsoft\Windows\Windows Error Reporting\LocalDumps\testhost.exe" -Name DumpType -PropertyType String -Value '2' | Out-Null } }
        @{ Case = 'a WER window'; Message = '*DontShowUI*'; Change = {
                Set-ItemProperty -Path "$soft\Microsoft\Windows\Windows Error Reporting" -Name DontShowUI -Value 0 } }
        @{ Case = 'runner reading only'; Message = '*Modify*'; Change = {
                & icacls.exe (Join-Path $vol 'slate-dumps') /grant:r "*${sid}:(OI)(CI)RX" | Out-Null } }
        @{ Case = 'a deny entry'; Message = '*deny*'; Change = {
                & icacls.exe (Join-Path $vol 'slate-dumps') /deny '*S-1-5-7:(W)' | Out-Null } }
        @{ Case = 'a hidden file'; Message = '*desktop.ini*'; Change = {
                $file = New-Item -ItemType File -Path (Join-Path $vol 'slate-dumps\desktop.ini')
                $file.Attributes = 'Hidden' } }
        @{ Case = 'a subfolder'; Message = '*stale-dumps*'; Change = {
                New-Item -ItemType Directory -Path (Join-Path $vol 'slate-dumps\stale-dumps') | Out-Null } }
        @{ Case = 'an SDK in a fresh build'; Message = '*SDK 10.0.404*'; Change = {
                New-Item -ItemType Directory -Force -Path (Join-Path $vol 'dotnet\sdk\10.0.404') | Out-Null } }
        @{ Case = 'a disk built from main before CB-44, in a fresh build'; Message = '*SDK 10.0.402*'; Change = { Add-MainDotnet } }
        # The diff red team's n4: any entry at all, not only an SDK or the two runtimes the jobs once read.
        @{ Case = 'a dotnet.exe in a fresh build'; Message = '*entries dotnet.exe, but*'; Change = {
                New-Item -ItemType File -Path (Join-Path $vol 'dotnet\dotnet.exe') | Out-Null } }
        @{ Case = 'a host resolver in a fresh build'; Message = '*entries host, but*'; Change = {
                New-Item -ItemType Directory -Force -Path (Join-Path $vol 'dotnet\host\fxr\10.0.15') | Out-Null } }
        @{ Case = 'an AspNetCore runtime in a fresh build'; Message = '*entries shared, but*'; Change = {
                New-Item -ItemType Directory -Force -Path (Join-Path $vol 'dotnet\shared\Microsoft.AspNetCore.App\10.0.15') | Out-Null } }
    ) {
        & $Change
        { Invoke-Gather } | Should -Throw $Message
    }
}

Describe 'the image''s quiet settings' -Skip:(-not $IsWindows) {
    # Windows only (the registry): windows-runner-tests.yml's Linux runner skips it, and windows-golden.yml runs it on
    # Windows. A SOFTWARE hive as the build loads it, under another root.
    BeforeAll {
        # Written out here, not read from the module: each is Microsoft's documented name and value, except
        # MaintenanceDisabled, which Microsoft does not document.
        $script:expected = @(
            @{ Key = 'Microsoft\Windows NT\CurrentVersion\Schedule\Maintenance'; Name = 'MaintenanceDisabled'; Value = 1; Kind = 'DWord' }
            @{ Key = 'Policies\Microsoft\WindowsStore'; Name = 'AutoDownload'; Value = 2; Kind = 'DWord' }
            @{ Key = 'Policies\Microsoft\EdgeUpdate'; Name = 'AutoUpdateCheckPeriodMinutes'; Value = 0; Kind = 'DWord' }
            @{ Key = 'Policies\Microsoft\EdgeUpdate'; Name = 'Update{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}'; Value = 0; Kind = 'DWord' }
            @{ Key = 'Policies\Microsoft\EdgeUpdate'; Name = 'Update{C50565E9-CCCF-44B4-BA15-5AC5C6569197}'; Value = 0; Kind = 'DWord' }
            @{ Key = 'Policies\Microsoft\Windows Defender\Signature Updates'; Name = 'ScheduleDay'; Value = 8; Kind = 'DWord' }
            @{ Key = 'Policies\Microsoft\Windows Defender\Signature Updates'; Name = 'RealtimeSignatureDelivery'; Value = 0; Kind = 'DWord' }
            @{ Key = 'Policies\Microsoft\Windows Defender\Signature Updates'; Name = 'FallbackOrder'; Value = 'FileShares'; Kind = 'String' }
        )
    }
    BeforeEach {
        $script:soft = 'TestRegistry:\SOFTWARE-' + [guid]::NewGuid().ToString('N')
        # As Windows ships it: the maintenance key exists and holds a value of its own.
        New-Item -Path "$soft\Microsoft\Windows NT\CurrentVersion\Schedule\Maintenance" -Force | Out-Null
        New-ItemProperty -Path "$soft\Microsoft\Windows NT\CurrentVersion\Schedule\Maintenance" -Name 'Activation Boundary' -PropertyType String -Value '2001-01-01T02:00:00' | Out-Null
    }
    It 'writes each value with its kind, and nothing else' {
        Set-GoldenQuietSettings -SoftwareRoot $soft
        foreach ($want in $expected) {
            $key = Get-Item -LiteralPath "$soft\$($want.Key)"
            $key.GetValueNames() | Should -Contain $want.Name
            $key.GetValue($want.Name) | Should -Be $want.Value -Because $want.Name
            [string]$key.GetValueKind($want.Name) | Should -Be $want.Kind -Because $want.Name
        }
        $written = @(Get-ChildItem -LiteralPath $soft -Recurse | ForEach-Object { $_.GetValueNames() })
        $written.Count | Should -Be ($expected.Count + 1)
    }
    It 'keeps what an existing key holds, and can run twice' {
        Set-GoldenQuietSettings -SoftwareRoot $soft
        Set-GoldenQuietSettings -SoftwareRoot $soft
        (Get-Item -LiteralPath "$soft\Microsoft\Windows NT\CurrentVersion\Schedule\Maintenance").GetValue('Activation Boundary') | Should -Be '2001-01-01T02:00:00'
    }
    It 'the check passes on what the build wrote, without a warning' {
        Set-GoldenQuietSettings -SoftwareRoot $soft
        Assert-GoldenQuietSettings -SoftwareRoot $soft 3>&1 | Should -BeNullOrEmpty
    }
    It 'the check refuses a disk with <Case>' -ForEach @(
        @{ Case = 'maintenance on'; Message = '*MaintenanceDisabled*'; Key = 'Microsoft\Windows NT\CurrentVersion\Schedule\Maintenance'; Name = 'MaintenanceDisabled'; Value = 0 }
        @{ Case = 'Store updates on'; Message = '*AutoDownload*'; Key = 'Policies\Microsoft\WindowsStore'; Name = 'AutoDownload'; Value = 4 }
        @{ Case = 'Edge update checks on'; Message = '*AutoUpdateCheckPeriodMinutes*'; Key = 'Policies\Microsoft\EdgeUpdate'; Name = 'AutoUpdateCheckPeriodMinutes'; Value = 600 }
    ) {
        Set-GoldenQuietSettings -SoftwareRoot $soft
        Set-ItemProperty -LiteralPath "$soft\$Key" -Name $Name -Value $Value
        { Assert-GoldenQuietSettings -SoftwareRoot $soft } | Should -Throw $Message
    }
    It 'the check refuses a missing value and a value of the wrong kind' {
        # Missing reads as $null, which is not 0: Edge's 0 must be there, not only not be something else.
        Set-GoldenQuietSettings -SoftwareRoot $soft
        Remove-ItemProperty -LiteralPath "$soft\Policies\Microsoft\EdgeUpdate" -Name AutoUpdateCheckPeriodMinutes
        { Assert-GoldenQuietSettings -SoftwareRoot $soft } | Should -Throw '*AutoUpdateCheckPeriodMinutes*'
        New-ItemProperty -LiteralPath "$soft\Policies\Microsoft\EdgeUpdate" -Name AutoUpdateCheckPeriodMinutes -PropertyType String -Value '0' | Out-Null
        { Assert-GoldenQuietSettings -SoftwareRoot $soft } | Should -Throw '*AutoUpdateCheckPeriodMinutes*'
    }
    It 'a Defender value that Windows took out is a warning, because tamper protection may refuse it' {
        Set-GoldenQuietSettings -SoftwareRoot $soft
        Remove-Item -LiteralPath "$soft\Policies\Microsoft\Windows Defender" -Recurse
        $said = @(Assert-GoldenQuietSettings -SoftwareRoot $soft 3>&1)
        $said.Count | Should -Be 3
        ($said -join "`n") | Should -Match 'FallbackOrder'
        ($said -join "`n") | Should -Match 'tamper protection'
    }
}
