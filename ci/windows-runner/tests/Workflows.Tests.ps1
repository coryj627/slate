# Copyright (C) 2026 Cory Joseph
# SPDX-License-Identifier: AGPL-3.0-or-later
#
# Text-level guards over the three workflows that read WINDOWS_RUNNER_MODE,
# over what branch-cleanup.yml owns (the weekly claude/* branch report;
# its script's behaviour is BranchCleanup.Tests.ps1), over the PR gate that
# main's ruleset requires, over the pause on Dependabot version updates, over
# a11y-check.yml's gate on results whose download failed (#1575) and its score
# comment when no score is computed (#1616), and over the
# .NET SDK pin (#1568) and the install of it each job runs (#1614), over the Windows
# lane's clippy step (#1570), over the Windows lane's census tier (#1945), and
# over the model shards' evidence (#1624): the 70-minute timer inside the
# 90-minute job, the dump of a test process that fails fast, the checkpoints
# in the log, and a failed attempt's artifact named apart from the report,
# over the week the shell gate's binaries are kept (#1647), over the app
# job's limit (#2122): 80 minutes, under the home lane's cap, when the router
# sends it home, and 120 minutes on Namespace, and over the generated-table
# checks (#1699): contracts 34, 35 and 38's in the app job, each with the test
# that shows it catching its drift, and the parity matrix's in the docs census
# job, and over the license-header lane's run of the header script's tests
# (#1959), and over each home limit against the host's clock: the latest
# pickup plus the job's timeout-minutes inside its lane's MaxMinutes plus the
# grace, every number read from the host's own files (#2134), and over
# wasm.yml's check that slate-core compiles for WebAssembly (#2155), and over
# windows-golden.yml's run of the golden image's gather tests on Windows (#1955).
# YAML parsing happens on push (GitHub refuses a malformed workflow at the
# first run); these tests pin the routing contract, the delete switch, the
# gate and the pause themselves, and the path filters that make
# windows-runner-tests.yml run them.

BeforeAll {
    $script:wf = Join-Path $PSScriptRoot '..' '..' '..' '.github' 'workflows'
    $script:windows = Get-Content -Raw (Join-Path $wf 'windows.yml')
    $script:nightly = Get-Content -Raw (Join-Path $wf 'nightly.yml')
    $script:pilot = Get-Content -Raw (Join-Path $wf 'windows-ci-pilot.yml')
    $script:lane = Get-Content -Raw (Join-Path $wf 'windows-runner-tests.yml')
    $script:a11y = Get-Content -Raw (Join-Path $wf 'a11y-check.yml')
    function Get-JobBlock([string]$Text, [string]$Job) {
        $start = $Text.IndexOf("`n  ${Job}:")
        if ($start -lt 0) { return '' }
        $rest = $Text.Substring($start + 1)
        $next = [regex]::Match($rest.Substring(1), '(?m)^(\S|  \S)')
        if ($next.Success) { return $rest.Substring(0, $next.Index + 1) }
        return $rest
    }
    $script:vendor = @{
        rust  = "format('namespace-profile-winx64-fast{0};overrides.cache-tag=slate-windows-rust', github.ref != 'refs/heads/main' && '-pr' || '')"
        app   = "format('namespace-profile-winx64-fast{0};overrides.cache-tag=slate-windows-app', github.ref != 'refs/heads/main' && '-pr' || '')"
        model = "format('namespace-profile-winx64-fast{0};overrides.cache-tag=slate-windows-model', github.ref != 'refs/heads/main' && '-pr' || '')"
    }
    function Get-Predicate([string]$Pool) { "(needs.route.outputs.attempt == github.run_attempt && needs.route.outputs.${Pool} == 'home')" }
    # One whole line at job-key indentation, so a step-level copy of it does not count.
    function Get-JobLine([string]$Line) { '(?m)^    ' + [regex]::Escape($Line) + '[ \t]*\r?$' }
    # The Namespace cache step: the predicate's negation as its `if`, then its `uses`, with only comment lines between.
    function Get-CacheGate([string]$Predicate) {
        '(?m)^        ' + [regex]::Escape("if: `${{ !$Predicate }}") + '[ \t]*\r?\n(?:[ \t]*#[^\n]*\n)*        uses: namespacelabs/nscloud-cache-action@'
    }
    # Consecutive whole lines, each verbatim.
    function Get-Lines([string[]]$Lines) { '(?m)^' + (($Lines | ForEach-Object { [regex]::Escape($_) }) -join '[ \t]*\r?\n') + '[ \t]*\r?$' }
    # The steps of a job block, each from its `      - ` to the next one or the end of the block.
    function Get-Steps([string]$Block) { @([regex]::Matches($Block, '(?ms)^      - .*?(?=^      - |\z)') | ForEach-Object { $_.Value }) }
}

Describe 'windows.yml routing through the router' {
    It 'has one routing job on hosted Linux that runs only on home or home-only, and only when the lane runs, with both permissions, the sparse checkout, the token, the step id the outputs read, a five-minute timeout and continue-on-error on the job and both steps' {
        $route = Get-JobBlock $windows 'route'
        $route | Should -Not -BeNullOrEmpty
        $route | Should -Match 'name: Route Windows lanes'
        # #1565: skipped with the lane when a pull request touches none of its paths; run when the decision failed.
        $route | Should -Match (Get-JobLine 'needs: [changes]')
        $route | Should -Match (Get-JobLine "if: `${{ !cancelled() && needs.changes.outputs.run != 'false' && (vars.WINDOWS_RUNNER_MODE == 'home' || vars.WINDOWS_RUNNER_MODE == 'home-only') }}")
        $route | Should -Match 'runs-on: ubuntu-latest'
        $route | Should -Match (Get-JobLine 'timeout-minutes: 5')
        # On the job, so a timeout or a lost runner cannot fail the run either; and on each of the two steps.
        $route | Should -Match (Get-JobLine 'continue-on-error: true') -Because 'step-level continue-on-error does not cover a job timeout or a lost runner'
        ([regex]::Matches($route, '(?m)^        continue-on-error: true[ \t]*\r?$')).Count | Should -Be 2
        $route | Should -Match '(?m)^\s+permissions:\r?\n\s+actions: read\r?\n\s+contents: read'
        # The router and the allow-list its bot rule reads (plan 42 §3.7), as patterns: cone mode would not bring a file.
        $route | Should -Match '(?m)^          sparse-checkout: \|\r?\n            /ci/windows-runner/route/\r?\n            /ci/mac-runner/allowlist\.json\r?\n          sparse-checkout-cone-mode: false'
        $route | Should -Match 'persist-credentials: false'
        foreach ($entry in 'GH_TOKEN: ${{ github.token }}', 'WINDOWS_RUNNER_MODE: ${{ vars.WINDOWS_RUNNER_MODE }}', 'WINDOWS_HOME_STATE: ${{ vars.WINDOWS_HOME_STATE }}',
            'ROUTE_LANES: rust,app,model-0,model-1', 'ROUTE_ATTEMPT: ${{ github.run_attempt }}', 'ROUTE_RUN_ID: ${{ github.run_id }}',
            'ROUTE_EVENT: ${{ github.event_name }}', 'ROUTE_HEAD_REPO: ${{ github.event.pull_request.head.repo.full_name }}', 'ROUTE_REPO: ${{ github.repository }}',
            'ROUTE_ACTOR: ${{ github.actor }}', 'ROUTE_TRIGGERING_ACTOR: ${{ github.triggering_actor }}', 'ROUTE_PR_AUTHOR: ${{ github.event.pull_request.user.login }}',
            'ROUTE_HEAD_REF: ${{ github.head_ref || github.ref_name }}', 'ROUTE_ALLOWLIST: ci/mac-runner/allowlist.json') {
            $route.Contains($entry) | Should -BeTrue -Because "the routing step needs $entry"
        }
        # Every output below reads steps.route: the id belongs to the step that runs the router, or every output is
        # empty and every lane takes the vendor without a word.
        $steps = Get-Steps $route
        $router = @($steps | Where-Object { $_ -match '(?m)^        run: python3 ci/windows-runner/route/route\.py[ \t]*\r?$' })
        $router.Count | Should -Be 1 -Because 'one step runs the router'
        $router[0] | Should -Match '(?m)^        id: route[ \t]*\r?$' -Because 'the step that runs the router is the one the outputs read'
        $checkout = @($steps | Where-Object { $_.Contains('/ci/windows-runner/route/') })
        $checkout.Count | Should -Be 1
        $checkout[0] | Should -Not -Match '(?m)^        id:' -Because 'the checkout step carries no id'
        foreach ($output in 'attempt', 'rust-pool', 'app-pool', 'model-0-pool', 'model-1-pool') {
            $route.Contains("      ${output}: `${{ steps.route.outputs.$output }}") | Should -BeTrue -Because "output $output"
        }
    }
    It 'every routed lane depends on changes and route, runs when route was skipped or failed, and uses the router only in its own attempt with today''s vendor string as the fallback, verbatim' {
        # The app job runs in both scopes; the Rust tests and the model shards only in the full lane (#1945).
        $lanePredicate = "if: `${{ !cancelled() && needs.changes.outputs.run != 'false' }}"
        # #2183: a dispatch with probe_2183 skips the Rust tests and the model shards too.
        $fullPredicate = "if: `${{ !cancelled() && needs.changes.outputs.run != 'false' && needs.changes.outputs.scope != 'census' && !inputs.probe_2183 }}"
        foreach ($pair in @(@('rust-tests', 'rust', 'rust', $fullPredicate), @('windows', 'app', 'app', $lanePredicate))) {
            $block = Get-JobBlock $windows $pair[0]
            $block | Should -Match (Get-JobLine 'needs: [changes, route]')
            $block | Should -Match (Get-JobLine $pair[3]) -Because "lane $($pair[0]) must run when route was skipped or failed"
            # The job's own runs-on line, whole: a commented copy beside a changed line does not count.
            $block | Should -MatchExactly (Get-JobLine "runs-on: `${{ $(Get-Predicate "$($pair[1])-pool") && 'slate-win-$($pair[1])' || $($vendor[$pair[2]]) }}") -Because "lane $($pair[0])"
            $block | Should -Match (Get-CacheGate (Get-Predicate "$($pair[1])-pool")) -Because "the cache gate of $($pair[0])"
        }
        $shards = Get-JobBlock $windows 'windows-model-shard'
        $shards | Should -Match (Get-JobLine 'needs: [changes, route]')
        $shards | Should -Match (Get-JobLine $fullPredicate) -Because 'the model shards must run when route was skipped or failed'
        $selector = "(needs.route.outputs.attempt == github.run_attempt && ((matrix.shard == 0 && needs.route.outputs.model-0-pool == 'home') || (matrix.shard == 1 && needs.route.outputs.model-1-pool == 'home')))"
        $shards | Should -MatchExactly (Get-JobLine "runs-on: `${{ $selector && 'slate-win-model' || $($vendor.model) }}") -Because 'the model shards'' own runs-on line'
        $shards | Should -Match (Get-CacheGate $selector) -Because 'the cache gate of windows-model-shard'
        ([regex]::Matches($windows, 'namespacelabs/nscloud-cache-action')).Count | Should -Be 6 -Because 'the three routed lanes, and rust-real-trash, rust-weak-volumes and shell-build, which are always on Namespace'
    }
    It 'times the app job out on GitHub before the home host reclaims its VM, and gives a run on Namespace 120 minutes (#2122)' {
        $block = Get-JobBlock $windows 'windows'
        $limit = [regex]::Match($block, '(?m)^    timeout-minutes: \$\{\{ (?<predicate>.+) && (?<home>\d+) \|\| (?<vendor>\d+) \}\}[ \t]*\r?$')
        $limit.Success | Should -BeTrue -Because 'the app job''s limit depends on where the router sent it'
        $limit.Groups['predicate'].Value | Should -BeExactly (Get-Predicate 'app-pool') -Because 'the predicate its runs-on uses'
        $block | Should -MatchExactly ('(?m)^    runs-on: ' + [regex]::Escape("`${{ $($limit.Groups['predicate'].Value) && 'slate-win-app' || ")) -Because 'the limit and the runner are chosen by one predicate, so they cannot disagree'
        $cap = (Get-Content -Raw (Join-Path $PSScriptRoot '..' 'config.json') | ConvertFrom-Json).Lanes.app.MaxMinutes
        [int]$limit.Groups['home'].Value | Should -BeLessOrEqual ([int]$cap) -Because 'a home limit stays inside its lane''s cap; the margin fact holds it to the rule in full: the pickup deadline plus the limit is at most the cap plus the grace (docs/runbooks/self-hosted-windows-runner.md, "Time caps")'
        # The host's clock starts at provisioning, not at the job's start, and a job not started within the pickup
        # deadline of 10 minutes gives its VM up: 80 keeps 20 minutes between GitHub's limit and the host's 110 (#2134).
        [int]$limit.Groups['home'].Value | Should -Be 80 -Because 'a home run keeps the margin it had before (#2122)'
        [int]$limit.Groups['vendor'].Value | Should -Be 120
    }
    It 'runs the shell gate on windows-latest in every mode but home-only, and for a fork pull request or a Dependabot run even then, and only after a green build of its binaries whatever happened to route or to the app tests' {
        $flaui = Get-JobBlock $windows 'flaui'
        $flaui | Should -Match '(?m)^    runs-on: \$\{\{ .* \|\| ''windows-latest'' \}\}[ \t]*\r?$' -Because 'today''s provider is the fallback, verbatim'
        # home-only sends it home only for a run of this repository: a fork never goes home, and neither does a run
        # Dependabot started or re-ran (plan 42 §3.7).
        $flaui | Should -Match (Get-JobLine "runs-on: `${{ (vars.WINDOWS_RUNNER_MODE == 'home-only' && (github.event_name != 'pull_request' || github.event.pull_request.head.repo.full_name == github.repository) && github.actor != 'dependabot[bot]' && github.triggering_actor != 'dependabot[bot]' && github.event.pull_request.user.login != 'dependabot[bot]' && !startsWith(github.head_ref || github.ref_name, 'dependabot/')) && 'slate-win-shell' || 'windows-latest' }}")
        # It waits for the build of its binaries, never for the app tests: they took 65 of the 100 minutes a run took.
        $flaui | Should -Match (Get-JobLine 'needs: [changes, shell-build]')
        # #2183: a dispatch with probe_2183 runs the probe job instead of the full gate.
        $flaui | Should -Match (Get-JobLine "if: `${{ !cancelled() && needs.changes.outputs.run != 'false' && needs.changes.outputs.scope != 'census' && needs.shell-build.result == 'success' && !inputs.probe_2183 }}")
    }
    It 'builds the shell gate''s binaries in a job of their own, always on Namespace, that runs no test and waits for none, in the full lane and for a probe dispatch' {
        $job = Get-JobBlock $windows 'shell-build'
        $job | Should -Not -BeNullOrEmpty
        $job | Should -Match (Get-JobLine 'needs: [changes]') -Because 'it waits for no test, and it is never routed'
        $job | Should -Not -Match 'needs\.route'
        # No probe_2183 term: the probe''s two jobs read the same binaries.
        $job | Should -Match (Get-JobLine "if: `${{ !cancelled() && needs.changes.outputs.run != 'false' && needs.changes.outputs.scope != 'census' }}")
        $job | Should -Match (Get-JobLine "runs-on: `${{ $($vendor.app) }}") -Because 'it builds the app job''s Release and NuGet graph, so it shares that cache volume'
        $job | Should -Not -Match 'dotnet test|cargo test|cargo nextest' -Because 'a test in this job would hold the shell gate back again'
        # The app job''s own commands, so the gate tests what the app job tests.
        foreach ($name in 'Generate C# bindings (builds slate_uniffi x64 cdylib)', 'Build') {
            $pair = foreach ($from in 'shell-build', 'windows') {
                $step = @(Get-Steps (Get-JobBlock $windows $from) | Where-Object { $_ -match ('(?m)\A      - name: ' + [regex]::Escape($name) + '[ \t]*\r?$') })
                $step.Count | Should -Be 1 -Because "$from has one step named $name"
                [regex]::Match($step[0], '(?m)^        run: (.*?)[ \t]*\r?$').Groups[1].Value
            }
            $pair[0] | Should -Not -BeNullOrEmpty
            $pair[0] | Should -BeExactly $pair[1] -Because "$name runs the same command in both jobs"
        }
        foreach ($probe in 'probe-2183-home', 'probe-2183-hosted') {
            $block = Get-JobBlock $windows $probe
            $block | Should -Match (Get-JobLine 'needs: [changes, shell-build]') -Because "$probe reads the same binaries"
            $block | Should -Match "(?m)^    if: .*needs\.shell-build\.result == 'success'"
        }
    }
    It 'the gate waits on route too, runs whatever route did, and names the pools, the routing job''s result and the router''s attempt, quoted, when it fails' {
        $gate = Get-JobBlock $windows 'gate'
        $gate | Should -Match (Get-JobLine 'needs: [changes, route, rust-tests, rust-real-trash, rust-weak-volumes, windows, windows-model, shell-build, flaui, docs-trigger]')
        # Without always() the gate is skipped with a skipped route (every run outside home and home-only), and a
        # skipped required check counts as passing. It is skipped, and so passes, only when changes decided that
        # the pull request touches none of the lane's paths (#1565); a failed decision runs it with the lanes.
        $gate | Should -Match (Get-JobLine "if: `${{ always() && needs.changes.outputs.run != 'false' }}")
        # GitHub reports a continue-on-error job's result as it sees fit; an empty router-attempt='' is the sign the
        # router produced nothing and the lanes took the vendor.
        $gate.Contains('echo "::error::scope=$SCOPE rust-tests=${{ needs.rust-tests.result }} real-trash=${{ needs.rust-real-trash.result }} weak-volumes=${{ needs.rust-weak-volumes.result }} app=${{ needs.windows.result }} model=${{ needs.windows-model.result }} shell-build=${{ needs.shell-build.result }} flaui=${{ needs.flaui.result }} docs=${{ needs.docs-trigger.result }} route=$ROUTE_RESULT router-attempt=''$ROUTER_ATTEMPT'' attempt=${{ github.run_attempt }} pools: rust=$RUST_POOL app=$APP_POOL model-0=$MODEL_0_POOL model-1=$MODEL_1_POOL"') | Should -BeTrue
        foreach ($entry in 'SCOPE: ${{ needs.changes.outputs.scope }}', 'ROUTE_RESULT: ${{ needs.route.result }}', 'ROUTER_ATTEMPT: ${{ needs.route.outputs.attempt }}', 'RUST_POOL: ${{ needs.route.outputs.rust-pool }}',
            'APP_POOL: ${{ needs.route.outputs.app-pool }}', 'MODEL_0_POOL: ${{ needs.route.outputs.model-0-pool }}', 'MODEL_1_POOL: ${{ needs.route.outputs.model-1-pool }}') {
            $gate | Should -Match ('(?m)^          ' + [regex]::Escape($entry) + '[ \t]*\r?$') -Because "the gate reads $entry through its step's environment"
        }
    }
    It 'runs the real Recycle Bin facts on a scratch VHD of their own, always on Namespace, and the gate requires them (plan 44 WB-24)' {
        $job = Get-JobBlock $windows 'rust-real-trash'
        $job | Should -Not -BeNullOrEmpty
        $job | Should -Match (Get-JobLine 'needs: [changes]') -Because 'it is never routed: the home pool cannot be assumed to attach a VHD'
        # #2183: a dispatch with probe_2183 skips this job.
        $job | Should -Match (Get-JobLine "if: `${{ !cancelled() && needs.changes.outputs.run != 'false' && needs.changes.outputs.scope != 'census' && !inputs.probe_2183 }}")
        $job | Should -Match (Get-JobLine "runs-on: `${{ format('namespace-profile-winx64-fast{0};overrides.cache-tag=slate-windows-real-trash', github.ref != 'refs/heads/main' && '-pr' || '') }}") -Because 'a cache of its own, never rust-tests'' volume'
        $job | Should -Not -Match 'needs\.route' -Because 'WD14 as amended runs it on the serving pool in every mode'
        foreach ($text in 'create vdisk file=', 'attach vdisk', 'format fs=ntfs quick label=SlateTrashProbe', 'SLATE_TRASH_PROBE_VOLUME=',
            'real_trash_on_windows_lands_in_the_volumes_recycle_bin_with_its_records', 'real_trash_on_windows_takes_each_dangling_link_kind_as_the_link',
            '--ignored --test-threads=1', 'detach vdisk') {
            $job.Contains($text) | Should -BeTrue -Because "the job needs $text"
        }
        $steps = Get-Steps $job
        $detach = @($steps | Where-Object { $_.Contains('detach vdisk') })
        $detach.Count | Should -Be 1
        $detach[0] | Should -Match '(?m)^        if: \$\{\{ always\(\) \}\}[ \t]*\r?$' -Because 'the VHD is detached even when a fact fails'
        # #1921: diskpart can exit 1 after "successfully detached". The step
        # reports whether the probe volume is gone and never fails the job.
        $detach[0] | Should -Match 'Test-Path -LiteralPath \$volume' -Because 'the volume being gone is what the step checks'
        $detach[0] | Should -Match '(?m)^          exit 0[ \t]*\r?$' -Because "diskpart's exit code never decides the job (#1921)"
    }
    It 'runs the gated weak-volume facts on FAT32, exFAT and letterless VHDs of their own, always on Namespace, and the gate requires them (plan 44 WB-27, WB-28)' {
        $job = Get-JobBlock $windows 'rust-weak-volumes'
        $job | Should -Not -BeNullOrEmpty
        $job | Should -Match (Get-JobLine 'needs: [changes]') -Because 'it is never routed: the home pool cannot be assumed to attach a VHD'
        # #2183: a dispatch with probe_2183 skips this job.
        $job | Should -Match (Get-JobLine "if: `${{ !cancelled() && needs.changes.outputs.run != 'false' && needs.changes.outputs.scope != 'census' && !inputs.probe_2183 }}")
        $job | Should -Match (Get-JobLine "runs-on: `${{ format('namespace-profile-winx64-fast{0};overrides.cache-tag=slate-windows-weak-volumes', github.ref != 'refs/heads/main' && '-pr' || '') }}") -Because 'a cache of its own'
        $job | Should -Not -Match 'needs\.route'
        foreach ($text in 'format fs=fat32 quick', 'format fs=exfat quick', 'format fs=ntfs quick label=SlateNoLetter', 'remove all noerr',
            'SLATE_WEAK_VOLUME_FAT32', 'SLATE_WEAK_VOLUME_EXFAT', 'SLATE_NO_LETTER_VOLUME',
            'cmd /c ver', 'weak_volume_case_only_rename_keeps_the_entry',
            'a_vault_on_a_fat32_or_exfat_volume_opens_with_the_identity_its_file_system_answers',
            'a_case_only_rename_on_a_fat32_or_exfat_vault_leaves_the_index_and_the_volume_agreeing',
            'a_vault_on_a_volume_without_a_drive_letter_opens_scans_saves_and_renames',
            'a_quick_open_rank_on_a_fat32_or_exfat_vault_answers_behind_a_held_scan_where_the_cache_reads_wal', '--ignored --test-threads=1', 'detach vdisk') {
            $job.Contains($text) | Should -BeTrue -Because "the job needs $text"
        }
        $job | Should -Not -Match '--skip' -Because 'the case-only fact runs again (#1727)'
        $steps = Get-Steps $job
        # The session facts run when the provider facts' step failed, so one
        # run reports both gated case-only facts (#1727).
        $session = @($steps | Where-Object { $_.Contains('--lib held_root_windows -- --ignored --list') })
        $session.Count | Should -Be 1
        ($session[0] -split '\r?\n')[1] | Should -BeExactly '        if: ${{ !cancelled() }}' -Because 'a failed provider fact does not hide the session facts'
        $detach = @($steps | Where-Object { $_.Contains('detach vdisk') })
        $detach.Count | Should -Be 1
        $detach[0] | Should -Match '(?m)^        if: \$\{\{ always\(\) \}\}[ \t]*\r?$' -Because 'the VHDs are detached even when a fact fails'
        $detach[0] | Should -Match 'Get-DiskImage -ImagePath \$vhd' -Because 'whether each image is still attached is what the step checks'
        $detach[0] | Should -Match '(?m)^          exit 0[ \t]*\r?$' -Because "diskpart's exit code never decides the job (#1921)"
    }
    It 'every routed lane prints its runner first, and the router''s attempt only through the environment' {
        $record = '    steps:', '      - name: Record the runner', '        env:', '          ROUTER_ATTEMPT: ${{ needs.route.outputs.attempt }}',
            '        run: Write-Host "runner=${{ runner.name }} environment=${{ runner.environment }} attempt=${{ github.run_attempt }} router-attempt=$env:ROUTER_ATTEMPT os-disk-flush=$env:SLATE_OS_DISK_FLUSH"'
        foreach ($job in 'rust-tests', 'windows', 'windows-model-shard') {
            (Get-JobBlock $windows $job) | Should -Match (Get-Lines $record) -Because "$job's first step names the effective pool"
        }
    }
    It 'never expands the routing job''s outputs or result inside a script: a fork''s route.py writes them' {
        # Each run: with its block, which runs while the following lines are indented deeper than the key.
        $runs = @([regex]::Matches($windows, '(?m)^(?<indent>[ ]+)run:[^\n]*(?:\n(?:\k<indent>[ ]+\S[^\n]*|[ \t]*(?=\n)))*') | ForEach-Object { $_.Value })
        @($runs | Where-Object { $_.Contains('router-attempt=$env:ROUTER_ATTEMPT') }).Count | Should -Be 3 -Because 'the three Record the runner scripts are among the blocks'
        @($runs | Where-Object { $_.Contains('echo "::error::scope=$SCOPE rust-tests=') }).Count | Should -Be 1 -Because 'the gate''s multi-line script is among the blocks'
        foreach ($run in $runs) {
            # needs.route (any case, dotted or indexed) anywhere inside one ${{ }} expression, format() arguments included.
            $run | Should -Not -Match '(?i)\$\{\{(?:(?!\}\}).)*needs\s*(?:\.\s*route\b|\[\s*''route''\s*\])' -Because 'a router output in a script runs as shell; pass it through env:'
        }
    }
    It 'keeps no bare vendor runs-on, never compares the variable with namespace, and reads it only where the spec says' {
        ([regex]::Matches($windows, 'runs-on: namespace-profile')).Count | Should -Be 0
        # #2183: the probe's hosted half runs on windows-latest by design; no routed lane does.
        ([regex]::Matches($windows, 'runs-on: windows-latest')).Count | Should -Be 1 -Because 'only probe-2183-hosted names windows-latest bare'
        foreach ($text in $windows, $nightly, $pilot) { ([regex]::Matches($text, "WINDOWS_RUNNER_MODE == 'namespace'")).Count | Should -Be 0 }
        # Every comparison in the three workflows is with home or home-only.
        $reads = @([regex]::Matches($windows + "`n" + $nightly + "`n" + $pilot, "vars\.WINDOWS_RUNNER_MODE (==|!=) '([^']*)'"))
        $reads.Count | Should -Be 9 -Because 'windows.yml: the route if (2), the shell gate (1), the #2183 probe''s home job if (1) and its hosted notice (1); nightly.yml: runs-on (2) and cache (2)'
        foreach ($read in $reads) { @('home', 'home-only') | Should -Contain $read.Groups[2].Value }
    }
    It 'runs the workflow when the router changes' {
        # One list, on.push.paths: lane-changes.yml reads it for pull requests too (#1565).
        ([regex]::Matches($windows, [regex]::Escape("- 'ci/windows-runner/route/**'"))).Count | Should -Be 1
    }
    It 'documents the modes, the published state and the full re-run in the header' {
        # The header is the comment block before the first key; code lines also say home-only and WINDOWS_HOME_STATE.
        $end = $windows.IndexOf("`nname: windows")
        $end | Should -BeGreaterThan 0
        $header = $windows.Substring(0, $end)
        $header | Should -Not -Match '(?m)^[ \t]*[^#\s]' -Because 'everything before name: windows is the header comment'
        $header | Should -Match 'self-hosted-windows-runner\.md'
        $joined = $header -replace '\r?\n#\s*', ' '
        foreach ($phrase in 'home-only', 'WINDOWS_HOME_STATE', 'Re-run all jobs', "anything else, including unset, is today's providers") {
            $joined | Should -Match ([regex]::Escape($phrase))
        }
    }
}

Describe 'windows.yml app results' {
    # #1641: "Re-run failed jobs" uploads its results under the same run id, and a name without the attempt let the
    # rerun's upload replace the failed attempt's, the STA timeout's dump with it (run 40169134314).
    It 'names the app job''s results artifact by run and attempt, so a rerun keeps the failed attempt''s dump' {
        $windows | Should -Match (Get-Lines @(
                '          name: slate-windows-app-results-${{ github.run_id }}-${{ github.run_attempt }}',
                '          overwrite: true',
                "          path: '`${{ runner.temp }}\slate-app-results\**\*'"))
        $windows | Should -Match (Get-Lines @("          SLATE_STA_DUMP_DIR: '`${{ runner.temp }}\slate-app-results'"))
    }
}

Describe 'windows.yml model evidence' {
    # #1624: one model family is one fact, and blame's timer resets only between facts, so 45 minutes ended a
    # routes fact that was still advancing (run 40119788856). ModelTestRun's stall rule now ends a case that stops
    # advancing in about five minutes, by failing fast; blame is the backstop for a hang the rule cannot see. The
    # report's artifact is named without the attempt, because the aggregator reads it by run id, so a rerun
    # replaced the failed attempt's dumps with it. They now go to an artifact of their own, named by attempt.
    BeforeAll {
        $script:model = Get-JobBlock $windows 'windows-model-shard'
        $script:modelSteps = Get-Steps $model
        function Get-ModelStep([string]$Name) {
            @($modelSteps | Where-Object { $_ -match ('(?m)\A      - name: ' + [regex]::Escape($Name) + '[ \t]*\r?$') })
        }
        # A step's own lines: the comment lines that follow it introduce the next step.
        function Get-Live([string]$Step) { @($Step -split '\r?\n' | Where-Object { $_ -notmatch '^[ \t]*#' }) -join "`n" }
        # A step's own keys, in order: the one on its `- ` line and those at its indentation.
        function Get-StepKeys([string]$Step) { @([regex]::Matches((Get-Live $Step), '(?m)^(?:      - |        )([A-Za-z][\w-]*):') | ForEach-Object { $_.Groups[1].Value }) }
        $script:folder = '${{ runner.temp }}\slate-model-results'
        # Runs a step's `run: |` script as the runner does, in a pwsh of its own, with the results folder replaced
        # by a real one. Answers the lines it printed and its exit code.
        function Invoke-StepScript([string]$Step, [string]$Results) {
            $lines = @($Step -split '\r?\n')
            $start = [array]::IndexOf($lines, '        run: |')
            $start | Should -BeGreaterOrEqual 0 -Because 'the step has a run: | block'
            $body = @()
            for ($i = $start + 1; $i -lt $lines.Count -and ($lines[$i] -notmatch '\S' -or $lines[$i].StartsWith('          ')); $i++) {
                $body += if ($lines[$i].Length -ge 10) { $lines[$i].Substring(10) } else { '' }
            }
            $script = ($body -join "`n").Replace($folder, $Results)
            $script | Should -Not -Match '\$\{\{' -Because 'the folder is the only expression the script expands'
            $file = Join-Path $TestDrive "step-$([guid]::NewGuid().ToString('N')).ps1"
            # The runner puts this line before a pwsh step's script.
            [IO.File]::WriteAllText($file, "`$ErrorActionPreference = 'stop'`n" + $script)
            # No timeout: the script reads files, never the keyboard, and ends with `exit 0`.
            $output = @(& (Get-Process -Id $PID).Path -NoProfile -NonInteractive -File $file 2>&1 | ForEach-Object { "$_" })
            return @{ Output = $output; ExitCode = $LASTEXITCODE }
        }
    }
    It 'ends a model fact at 70 minutes inside the 90-minute job and dumps a test process that fails fast' {
        $model | Should -Match (Get-JobLine 'timeout-minutes: 90') -Because 'the timer, not the job limit, ends a slow run, so its evidence is uploaded'
        $test = @(Get-ModelStep 'Test (the Connections model)')
        $test.Count | Should -Be 1
        $test[0] | Should -Match (Get-Lines @('          --blame-hang-timeout 70m --blame-hang-dump-type mini'))
        ([regex]::Matches($model, '--blame-hang-timeout')).Count | Should -Be 1 -Because 'one timer, on the one test step'
        # The runtime's own dump of a process that fails fast, as the app job's Test step has it, into the folder
        # the evidence step uploads. ModelTestRun.EndTheProcess is the fail-fast.
        $test[0] | Should -Match (Get-Lines @(
                "          DOTNET_DbgEnableMiniDump: '1'",
                "          DOTNET_DbgMiniDumpType: '4'",
                "          DOTNET_DbgMiniDumpName: '$folder\crash-%e-%p.dmp'",
                "          DOTNET_CreateDumpDiagnostics: '1'"))
        $test[0] | Should -Match (Get-Lines @("          --results-directory `"$folder`""))
        $test[0] | Should -Match (Get-Lines @("          SLATE_MODEL_REPORT_DIR: '$folder'")) -Because 'the stall rule runs with the checkpoint flusher, which runs only with a report directory'
        # Its only keys: a step-level timeout would end it before either timer, and an if: or a continue-on-error:
        # could skip it or turn its failure green. Each is seen when planted.
        Get-StepKeys $test[0] | Should -Be @('name', 'run', 'env')
        foreach ($planted in 'timeout-minutes: 30', 'continue-on-error: true', 'if: ${{ always() }}') {
            $changed = $test[0] -replace '\A(      - name: [^\r\n]*)(\r?\n)', "`$1`$2        $planted`$2"
            Get-StepKeys $changed | Should -Be @('name', ($planted -split ':')[0], 'run', 'env') -Because "a planted $planted is a key"
        }
    }
    It 'creates the results folder directly before the test step, so a test process that fails fast before its first checkpoint keeps its dump' {
        # createdump does not create a missing folder: it prints "Invalid dump path ... The system cannot find the
        # path specified. (3)" and writes nothing. A family first creates the folder with its first checkpoint.
        $create = @(Get-ModelStep 'Create the model results folder')
        $create.Count | Should -Be 1
        # Its only keys are the name and the command: no if:, continue-on-error: or shell override can skip or soften it.
        $keys = @($create[0] -split '\r?\n' | Where-Object { $_ -match '\S' -and $_ -notmatch '^[ \t]*#' } | ForEach-Object { $_.TrimEnd() })
        $keys | Should -Be @('      - name: Create the model results folder', "        run: New-Item -ItemType Directory -Force '$folder' | Out-Null") -Because 'exactly the folder the dump name and both uploads use'
        $test = @(Get-ModelStep 'Test (the Connections model)')
        $test.Count | Should -Be 1
        [array]::IndexOf($modelSteps, $create[0]) | Should -Be ([array]::IndexOf($modelSteps, $test[0]) - 1) -Because 'nothing between them can start a test process'
    }
    It 'keeps a failed attempt''s evidence under a name with the attempt, apart from the report the aggregator reads' {
        $report = @(Get-ModelStep 'Upload model timings and coverage')
        $report.Count | Should -Be 1
        $live = Get-Live $report[0]
        $live | Should -Match (Get-Lines @('        if: ${{ always() }}'))
        $live | Should -Match (Get-Lines @('          name: windows-model-${{ github.run_id }}-${{ matrix.shard }}', '          overwrite: true'))
        $live | Should -Not -Match 'run_attempt' -Because 'the aggregator downloads the report by run id, whichever attempt wrote it'
        # No dump in the report: one include pattern, so the artifact's root stays the results folder, and the
        # exclusion after it.
        $live | Should -Match (Get-Lines @('          path: |', "            $folder\**\*", "            !$folder\**\*.dmp"))
        $live | Should -Match (Get-Lines @('          retention-days: 30'))
        (Get-JobBlock $windows 'windows-model') | Should -Match (Get-Lines @('          pattern: windows-model-${{ github.run_id }}-*'))

        $evidence = @(Get-ModelStep 'Upload a failed attempt''s model evidence')
        $evidence.Count | Should -Be 1
        $live = Get-Live $evidence[0]
        $live | Should -Match (Get-Lines @('        if: ${{ failure() || cancelled() }}'))
        $live | Should -Match (Get-Lines @(
                '          name: slate-windows-model-evidence-${{ github.run_id }}-${{ matrix.shard }}-${{ github.run_attempt }}',
                "          path: '$folder\**\*'",
                '          if-no-files-found: warn',
                '          retention-days: 7'))
        # The aggregator's pattern must not download it: a dump is not a report.
        $name = [regex]::Match($live, '(?m)^          name: (.+?)[ \t]*\r?$').Groups[1].Value
        $name | Should -Not -BeNullOrEmpty
        $name | Should -Not -BeLike 'windows-model-*'
        $live | Should -Not -Match '(?m)^          overwrite:' -Because 'no attempt replaces another''s evidence'

        # The checkpoints go to the job log, which outlives both artifacts, whatever the test step did.
        $print = @(Get-ModelStep 'Show where each model family stopped')
        $print.Count | Should -Be 1
        (Get-Live $print[0]) | Should -Match (Get-Lines @('        if: ${{ always() }}'))
        $print[0] | Should -Match ([regex]::Escape("'$folder'"))
        $print[0] | Should -Match ([regex]::Escape('*.progress.txt'))
        $print[0] | Should -Match ([regex]::Escape('::error::'))
        $order = 'Create the model results folder', 'Test (the Connections model)', 'Show where each model family stopped', 'Upload model timings and coverage', 'Upload a failed attempt''s model evidence' |
            ForEach-Object { [array]::IndexOf($modelSteps, @(Get-ModelStep $_)[0]) }
        $order | Should -Not -Contain -1
        $order | Should -Be @($order | Sort-Object) -Because 'the folder exists before the test step, and the print and both uploads follow it'
        $order[4] | Should -Be ($modelSteps.Count - 1) -Because 'nothing after the evidence upload can fail unrecorded'
    }
    It 'prints each family''s last checkpoint into the log, with an error line for a stalled one, and never fails the job' {
        # The step's own script, run on three checkpoints: one the stall rule wrote, one of a family that
        # completed, and one that is not JSON.
        $print = @(Get-ModelStep 'Show where each model family stopped')
        $print.Count | Should -Be 1
        $results = Join-Path $TestDrive 'slate-model-results'
        New-Item -ItemType Directory -Force $results | Out-Null
        # A cell's name is the test's own text. GitHub decodes %25, %0D and %0A in a workflow command's data, so a
        # percent sign or a line break in a name is encoded that way, never passed through.
        [IO.File]::WriteAllText((Join-Path $results 'composed-shard-0.progress.txt'),
            '{"family":"composed","shardIndex":0,"shardCount":2,"selectedCases":69,"completedCases":3,"activeOrdinal":7,"activeCell":"odd 100% cell\r\nsecond line","phase":"stalled","success":false,"elapsedMilliseconds":300400.5,"stalledPhase":"arrangement","stalledMilliseconds":299600.2}')
        [IO.File]::WriteAllText((Join-Path $results 'routes-shard-0.progress.txt'),
            '{"family":"routes","shardIndex":0,"shardCount":2,"selectedCases":6194,"completedCases":6194,"activeOrdinal":null,"activeCell":null,"phase":"complete","success":true,"elapsedMilliseconds":250000.5}')
        [IO.File]::WriteAllText((Join-Path $results 'reroot-shard-0.progress.txt'), '{"family":')
        $ran = Invoke-StepScript $print[0] $results
        $ran.ExitCode | Should -Be 0
        @($ran.Output | Where-Object { $_ -like '::error::*' }) | Should -Be @(
            '::error::the composed model stalled on shard 0: case 7 (odd 100%25 cell%0D%0Asecond line), phase arrangement, for 300 s, with 3 of 69 cases completed')
        $warnings = @($ran.Output | Where-Object { $_ -like '::warning::*' })
        $warnings.Count | Should -Be 1
        $warnings[0] | Should -BeLike '::warning::cannot read reroot-shard-0.progress.txt: *'
        @($ran.Output | Where-Object { $_ -like '::*' }).Count | Should -Be 2 -Because 'a checkpoint''s own text never starts a line'
        @($ran.Output | Where-Object { $_ -like 'routes-shard-0.progress.txt: *"phase":"complete"*' }).Count | Should -Be 1
        @($ran.Output | Where-Object { $_ -like 'composed-shard-0.progress.txt: *"phase":"stalled"*' }).Count | Should -Be 1
        # A job that failed before any family wrote a checkpoint, or before the folder existed.
        $none = Invoke-StepScript $print[0] (Join-Path $TestDrive 'no-such-folder')
        $none.ExitCode | Should -Be 0
        @($none.Output | Where-Object { $_ -like '::*' }).Count | Should -Be 0
        # A reader that held a checkpoint's file through the stall leaves the old phase in it, and ModelTestRun
        # writes the stalled checkpoint beside it as <family>-shard-<n>.stalled.progress.txt. The pair gets its one
        # error line.
        $held = Join-Path $TestDrive 'held'
        New-Item -ItemType Directory -Force $held | Out-Null
        [IO.File]::WriteAllText((Join-Path $held 'reroot-shard-1.progress.txt'),
            '{"family":"reroot","shardIndex":1,"shardCount":2,"selectedCases":272,"completedCases":4,"activeOrdinal":9,"activeCell":"held cell","phase":"drive","success":false,"elapsedMilliseconds":1200.5}')
        [IO.File]::WriteAllText((Join-Path $held 'reroot-shard-1.stalled.progress.txt'),
            '{"family":"reroot","shardIndex":1,"shardCount":2,"selectedCases":272,"completedCases":4,"activeOrdinal":9,"activeCell":"held cell","phase":"stalled","success":false,"elapsedMilliseconds":302000.5,"stalledPhase":"drive","stalledMilliseconds":300800}')
        $pair = Invoke-StepScript $print[0] $held
        $pair.ExitCode | Should -Be 0
        @($pair.Output | Where-Object { $_ -like '::*' }) | Should -Be @(
            '::error::the reroot model stalled on shard 1: case 9 (held cell), phase drive, for 301 s, with 4 of 272 cases completed')
        @($pair.Output | Where-Object { $_ -like 'reroot-shard-1.progress.txt: *"phase":"drive"*' }).Count | Should -Be 1
    }
}

Describe 'windows.yml FlaUI handoff' {
    # #1643: the shell gate's binaries are named by run id, not by attempt. A rerun of only the failed shell gate
    # downloads what shell-build built in an earlier attempt (run 39873324510's attempt 2 did), and a rerun of
    # shell-build replaces them (overwrite) before its gate runs again. The gate's own run_attempt in the name would
    # send a rerun of the gate alone looking for an artifact shell-build never uploaded.
    It 'shell-build uploads and the gate downloads the binaries by one name, run id only, the upload replacing an earlier one' {
        $upload = @(Get-Steps (Get-JobBlock $windows 'shell-build') | Where-Object { $_ -match '(?m)^      - name: Upload FlaUI gate binaries[ \t]*\r?$' })
        $upload.Count | Should -Be 1 -Because 'shell-build uploads the binaries'
        ([regex]::Matches($windows, '(?m)^      - name: Upload FlaUI gate binaries[ \t]*\r?$')).Count | Should -Be 1 -Because 'a second upload under the one name would replace the first while the gate runs'
        $upload[0] | Should -Match (Get-Lines @('          name: flaui-binaries-${{ github.run_id }}', '          overwrite: true'))
        # The gate runs only after a green shell-build (its if:, pinned with its runs-on above), and a green one has
        # always run this step in its own attempt, so the gate never tests an earlier attempt's binaries.
        $upload[0] | Should -Not -Match '(?m)^        if:' -Because 'every green shell-build uploads its binaries'
        $download = @(Get-Steps (Get-JobBlock $windows 'flaui') | Where-Object { $_ -match '(?m)^      - name: Download FlaUI gate binaries[ \t]*\r?$' })
        $download.Count | Should -Be 1 -Because 'the gate downloads them'
        $download[0] | Should -Match (Get-Lines @('          name: flaui-binaries-${{ github.run_id }}'))
        $download[0] | Should -Not -Match '(?m)^          run-id:' -Because 'the gate reads this run''s artifact'
        ($upload[0] + $download[0]) | Should -Not -Match 'run_attempt' -Because 'a rerun of the gate alone would look for an attempt shell-build never uploaded'
    }
    # #1647: one day was chosen for a handoff inside one attempt. #1643 then named the artifact by run id so a rerun of
    # the gate alone could reuse it, and the retention stayed. After it lapses the gate's download fails with
    # "Artifact not found", and only "Re-run all jobs" builds the binaries again.
    It 'keeps the binaries seven days, as long as the app job''s own results, so a rerun of the gate alone finds them after the first day' {
        foreach ($pair in @(@('shell-build', 'Upload FlaUI gate binaries'), @('windows', 'Upload app test results and hang evidence'))) {
            $job, $name = $pair
            $step = @(Get-Steps (Get-JobBlock $windows $job) | Where-Object { $_ -match ('(?m)\A      - name: ' + [regex]::Escape($name) + '[ \t]*\r?$') })
            $step.Count | Should -Be 1 -Because "$job has one step named $name"
            $kept = @([regex]::Matches($step[0], '(?m)^          retention-days:[ \t]*(.*?)[ \t]*\r?$') | ForEach-Object { $_.Groups[1].Value })
            $kept | Should -Be @('7') -Because "$name keeps seven days"
        }
    }
    It 'no artifact in windows.yml, nightly.yml or the pilot is kept under seven days' {
        $counts = @{}
        foreach ($pair in @(@('windows.yml', $windows), @('nightly.yml', $nightly), @('windows-ci-pilot.yml', $pilot))) {
            # Every retention line, whatever its value: an expression or a trailing comment is not a number, and fails.
            $kept = @([regex]::Matches($pair[1], '(?m)^[ \t]*retention-days:[ \t]*(.*?)[ \t]*\r?$') | ForEach-Object { $_.Groups[1].Value })
            $counts[$pair[0]] = $kept.Count
            foreach ($days in $kept) {
                $days | Should -Match '^\d+$' -Because "$($pair[0]) states each retention as a plain number of days"
                [int]$days | Should -BeGreaterOrEqual 7 -Because "$($pair[0]) keeps no artifact for less than the week a rerun may wait"
            }
        }
        $counts['windows.yml'] | Should -BeGreaterOrEqual 4 -Because 'the app results, the gate binaries, the model report and the shell evidence each state a retention'
        $counts['nightly.yml'] | Should -BeGreaterOrEqual 1
        $counts['windows-ci-pilot.yml'] | Should -BeGreaterOrEqual 1
    }
}

Describe 'windows.yml generated tables' {
    # WB-17 (#1700) and #1699: contracts 34, 35 and 38 carry tables a generator writes, and the app job checks each
    # against its generator after the build, because each generator reads the built Windows tree. Contract 38's census
    # compares a ledger row's sites as a set, so a row placed by hand passed until the lane ran the generator's own
    # --check. Each check has a unit test that shows it catching its drift. The parity matrix is checked in the docs
    # census job (#1946), which the census tier runs too. Contracts 34 and 35 carry trigger ledgers too (#1955),
    # checked beside contract 38's; their generators run no dotnet, so neither check is under the device-state guard.
    BeforeAll {
        $script:tableSteps = Get-Steps (Get-JobBlock $windows 'windows')
        $script:ledgerStep = "Verify contract 38's trigger ledger is the generator's output"
        function Get-NamedStep([string[]]$Steps, [string]$Name) {
            @($Steps | Where-Object { $_ -match ('(?m)\A      - name: ' + [regex]::Escape($Name) + '[ \t]*\r?$') })
        }
        # A step's own lines: the comment lines after a step introduce the next one. A step that is only its name and
        # its command has no if:, continue-on-error:, shell: or env: of its own to skip it, soften it or change what it
        # runs. The lines are compared with their case: `python -i` is the interactive switch, which runs the script,
        # swallows its exit and ends 0 at the end of its input.
        function Get-OwnLines([string]$Step) {
            @($Step -split '\r?\n' | Where-Object { $_ -match '\S' -and $_ -notmatch '^[ \t]*#' } | ForEach-Object { $_.TrimEnd() })
        }
        function Get-StepIndex([string[]]$Steps, [string]$Name) {
            $found = @(Get-NamedStep $Steps $Name)
            $found.Count | Should -Be 1 -Because "there is one step named $Name"
            [array]::IndexOf($Steps, $found[0])
        }
        # Nothing above a step softens it either: a job-level continue-on-error turns a red check green, and a default
        # shell, on the job or on the workflow, can end every command with exit 0.
        function Assert-NothingSoftensTheJob([string]$Job) {
            $block = Get-JobBlock $windows $Job
            $block | Should -Not -BeNullOrEmpty
            $block | Should -Not -Match '(?m)^    (continue-on-error|defaults):' -Because "a failed check must fail the $Job job"
            $windows | Should -Not -Match '(?m)^defaults:' -Because 'a workflow-wide default shell could swallow a failed check'
        }
    }
    It 'checks contracts 34, 35 and 38''s generated tables against their generators after the build, unconditionally, before the unit suite' {
        $checks = [ordered]@{
            "Verify contract 34's reconciliation tables are the generator's output" = 'python -I scripts/canvas_reconciliation.py --check'
            "Verify contract 35's reconciliation tables are the generator's output" = 'python -I scripts/graph_reconciliation.py --check'
            "Verify contract 34's trigger ledger is the generator's output"         = 'python -I scripts/canvas_trigger_ledger.py --check'
            "Verify contract 35's trigger ledger is the generator's output"         = 'python -I scripts/graph_trigger_ledger.py --check'
            # #1699: the generator runs one fact of the Release unit build, so the check is under the device-state guard.
            $ledgerStep                                                             = 'pwsh -NoProfile -File scripts/windows/guard-device-state.ps1 -- python -I scripts/a11y_trigger_ledger.py --check'
        }
        foreach ($name in $checks.Keys) {
            $step = @(Get-NamedStep $tableSteps $name)
            $step.Count | Should -Be 1 -Because "the app job has one step named $name"
            Get-OwnLines $step[0] | Should -BeExactly @("      - name: $name", "        run: $($checks[$name])") -Because "$name is only its name and its command"
        }
        $order = @('Build', 'Set up Python (the reconciliation checks)') + @($checks.Keys) + @('Test') | ForEach-Object { Get-StepIndex $tableSteps $_ }
        $order | Should -Be @($order | Sort-Object) -Because 'each generator reads the built tree, and a stale table fails before the unit suite spends its minutes'
        Assert-NothingSoftensTheJob 'windows'
        # The census tier (#1945) runs the app job too, and each ledger lists Mac construction sites. Said by name, so
        # the reason outlives an edit of the only-lines pin above.
        foreach ($name in "Verify contract 34's trigger ledger is the generator's output", "Verify contract 35's trigger ledger is the generator's output", $ledgerStep) {
            $ledger = @(Get-NamedStep $tableSteps $name)[0]
            $ledger | Should -Not -Match '(?m)^        if:' -Because "a Mac-only pull request moves ledger rows, and it runs the census tier: $name"
            $ledger | Should -Not -Match 'outputs\.scope' -Because "a Mac-only pull request moves ledger rows, and it runs the census tier: $name"
        }
    }
    It 'tests that each check catches its drift: a stale pointer, a reordered row, and a moved or edited row' {
        $tests = [ordered]@{
            'Test that the reconciliation checks catch a stale pointer'                = 'test_reconciliation_check_flags_a_stale_pointer.py'
            'Test that the ledger check catches a reordered row'                       = 'test_a11y_trigger_ledger_check_flags_a_reordered_row.py'
            'Test that the canvas and graph ledger checks catch a moved or edited row' = 'test_canvas_trigger_ledger.py'
        }
        foreach ($name in $tests.Keys) {
            $step = @(Get-NamedStep $tableSteps $name)
            $step.Count | Should -Be 1 -Because "the app job has one step named $name"
            Get-OwnLines $step[0] | Should -BeExactly @("      - name: $name", "        run: python -I -m unittest discover -v -s scripts/tests -p $($tests[$name])") -Because "$name is only its name and its command"
            $step[0] | Should -Not -Match '(?m)^        if:' -Because 'the census tier runs the checks, so it runs their tests'
            $step[0] | Should -Not -Match 'outputs\.scope' -Because 'the census tier runs the checks, so it runs their tests'
        }
        Assert-NothingSoftensTheJob 'windows'
        $order = @($ledgerStep) + @($tests.Keys) + @('Test') | ForEach-Object { Get-StepIndex $tableSteps $_ }
        $order | Should -Be @($order | Sort-Object) -Because 'the tests of the checks follow the checks and come before the unit suite'
    }
    It 'checks the parity matrix against its generator in the docs census job, unconditionally, in both tiers' {
        # #1946 moved the step here from the model job, which the census tier skips. The census tier block pins its
        # run: line, the job's if: and its absence from the model job; this adds that the step has no other key.
        $docsSteps = Get-Steps (Get-JobBlock $windows 'docs-trigger')
        $name = "Verify the parity matrix is the generator's output"
        $step = @(Get-NamedStep $docsSteps $name)
        $step.Count | Should -Be 1 -Because 'the docs census job has one parity matrix step'
        Get-OwnLines $step[0] | Should -BeExactly @("      - name: $name", '        run: python3 scripts/generate-parity-matrix.py --check') -Because 'the step is only its name and its command'
        Assert-NothingSoftensTheJob 'docs-trigger'
        (Get-StepIndex $docsSteps 'Checkout') | Should -BeLessThan ([array]::IndexOf($docsSteps, $step[0])) -Because 'the generator reads the checked-out tree'
    }
}

Describe 'windows.yml rust lint' {
    # rust.yml lints on Linux, where cfg(windows) code never compiles (#1570); this lane lints what Windows builds.
    It 'the windows rust lane runs clippy with warnings as errors, rust.yml''s invocation verbatim, unconditionally, after both suites' {
        $command = 'cargo clippy --workspace --all-targets --locked -- -D warnings'
        $rustLint = Get-Content -Raw (Join-Path $wf 'rust.yml')
        $rustLint | Should -Match (Get-Lines @("        run: $command")) -Because 'the Windows step mirrors rust.yml''s lint job'
        $steps = Get-Steps (Get-JobBlock $windows 'rust-tests')
        $clippy = @($steps | Where-Object { $_ -match (Get-Lines @('      - name: clippy (windows x64, -D warnings)')) })
        $clippy.Count | Should -Be 1
        # Its only keys are the name and the command: no if:, continue-on-error: or shell override can soften it.
        $keys = @($clippy[0] -split '\r?\n' | Where-Object { $_ -match '\S' -and $_ -notmatch '^[ \t]*#' } | ForEach-Object { $_.TrimEnd() })
        $keys | Should -Be @('      - name: clippy (windows x64, -D warnings)', "        run: $command")
        # After the suites, so a lint finding never hides the Windows test results.
        foreach ($suiteName in 'slate-core non-census test suite', 'slate-cli test suite') {
            $suite = @($steps | Where-Object { $_ -match ('(?m)^      - name: ' + [regex]::Escape($suiteName)) })
            $suite.Count | Should -Be 1
            [array]::IndexOf($steps, $suite[0]) | Should -BeLessThan ([array]::IndexOf($steps, $clippy[0]))
        }
    }
}

Describe 'the .NET SDK pin' {
    # The pin is global.json at the root (#1568): every CI dotnet runs from the root, so it reads that file.
    # #1614 (CD33): every job that runs .NET installs that SDK itself, from the exact URL scripts/windows/dotnet-sdk.json
    # names, checks the archive's SHA-512 before it extracts it, and runs every dotnet, test host and app on the one
    # runtime the archive bundles. actions/setup-dotnet installed the newest LTS runtime first, on its release day, and
    # paired it with the image's older WindowsDesktop in every WPF process; no job uses it.
    BeforeAll {
        $script:root = Join-Path $PSScriptRoot '..' '..' '..'
        $script:sdkPin = Get-Content -Raw (Join-Path $root 'global.json') | ConvertFrom-Json
        $script:pinFile = Join-Path $root 'scripts' 'windows' 'dotnet-sdk.json'
        $script:action = Get-Content -Raw (Join-Path $root '.github' 'actions' 'windows-native-build' 'action.yml')
        # Every workflow and every composite action, so a setup-dotnet or an install added anywhere is counted.
        $script:setupFiles = @{}
        foreach ($file in @(Get-ChildItem (Join-Path $root '.github' 'workflows') -File -Include '*.yml', '*.yaml' -Recurse) +
            @(Get-ChildItem (Join-Path $root '.github' 'actions') -File -Include 'action.yml', 'action.yaml' -Recurse)) {
            $setupFiles[$file.FullName.Substring((Resolve-Path $root).Path.Length + 1)] = Get-Content -Raw $file.FullName
        }
        $script:installRun = "pwsh -NoProfile -File scripts/windows/install-dotnet-sdk.ps1 -Action Install -Dir '`${{ runner.temp }}\dotnet'"
        $script:checkRun = "pwsh -NoProfile -File scripts/windows/install-dotnet-sdk.ps1 -Action Check -Dir '`${{ runner.temp }}\dotnet'"
        # The app job, the model shards and the shell gate build: the fetch starts before the bindings, and the install waits for it after them.
        $script:fetchRun = 'pwsh -NoProfile -File scripts/windows/install-dotnet-sdk.ps1 -Action Fetch'
        $script:installFetchedRun = "pwsh -NoProfile -File scripts/windows/install-dotnet-sdk.ps1 -Action InstallFetched -Dir '`${{ runner.temp }}\dotnet' -WaitSeconds 300"
        function Get-CheckApphostRun([string]$Exe) {
            "pwsh -NoProfile -File scripts/windows/install-dotnet-sdk.ps1 -Action CheckApphost -Dir '`${{ runner.temp }}\dotnet' -Apphost '$Exe'"
        }
        # The steps at one indentation, each from its `- ` to the next one or the end.
        function Get-StepsAt([string]$Text, [int]$Indent) {
            $pad = ' ' * $Indent
            @([regex]::Matches($Text, "(?ms)^$pad- .*?(?=^$pad- |\z)") | ForEach-Object { $_.Value })
        }
        # A step's lines without blanks and comments, so nothing can be added to soften it (an if:, a
        # continue-on-error:, an env:, an early exit) or taken out of it.
        function Get-OwnLines([string]$Step) {
            @($Step -split '\r?\n' | Where-Object { $_ -match '\S' -and $_ -notmatch '^[ \t]*#' } | ForEach-Object { $_.TrimEnd() })
        }
        function Get-StepName([string]$Step) { [regex]::Match($Step, '^[ ]*- name: (.*?)[ \t]*\r?$', 'Multiline').Groups[1].Value }
        function Get-SiteSteps([string]$File, [string]$Job) {
            switch ($File) {
                'windows.yml' { return Get-Steps (Get-JobBlock $windows $Job) }
                'windows-ci-pilot.yml' { return Get-Steps (Get-JobBlock $pilot $Job) }
                'action.yml' { return Get-StepsAt $action 4 }
            }
        }
        function Get-Expected([string]$Name, [string]$Run, [int]$Indent) {
            $pad = ' ' * $Indent
            $lines = @("$pad- name: $Name")
            # A composite action's run step needs its shell; a job's takes the job's default (pwsh on Windows).
            if ($Indent -eq 4) { $lines += "$pad  shell: pwsh" }
            $lines + "$pad  run: $Run"
        }
        # A line that runs dotnet, directly or through a script that runs it (the ledger generator, the build-server end).
        $script:runsDotnet = '(?<![\w./-])dotnet(?![\w./-])|a11y_trigger_ledger\.py|-Action EndBuildServers'
        # Every job of every workflow, by file and key.
        function Get-Jobs([string]$Text) {
            $jobs = $Text.Substring($Text.IndexOf("`njobs:") + 1)
            @([regex]::Matches($jobs, '(?m)^  ([A-Za-z0-9_-]+):[ \t]*\r?$') | ForEach-Object { $_.Groups[1].Value })
        }
    }
    It 'global.json at the root names one exact SDK with rollForward patch, and no other tracked global.json shadows it' {
        $sdkPin.sdk.version | Should -Match '^\d+\.\d+\.\d{3}$' -Because 'a full SDK version, never a band or a prerelease'
        $sdkPin.sdk.rollForward | Should -BeExactly 'patch' -Because 'a latest* rollForward lets a newer SDK on the machine stand in for the pin'
        $tracked = @(git -C $root ls-files | Where-Object { $_ -match '(^|/)global\.json$' })
        $tracked | Should -Be @('global.json') -Because 'dotnet run below a second global.json would read that pin first'
    }
    It 'no workflow or composite action uses actions/setup-dotnet' {
        $users = @($setupFiles.Keys | Where-Object { $setupFiles[$_] -match 'actions/setup-dotnet@' } | Sort-Object)
        $users | Should -BeNullOrEmpty -Because 'setup-dotnet installs the newest LTS runtime on its release day, whatever global.json pins (#1614)'
    }
    It 'scripts/windows/dotnet-sdk.json names the SDK global.json pins, its exact zip on builds.dotnet.microsoft.com, its SHA-512 and the runtime it bundles' {
        Test-Path -LiteralPath $pinFile | Should -BeTrue -Because 'the install reads the pin, its URL and its hash from that one file'
        $pin = Get-Content -Raw $pinFile | ConvertFrom-Json
        $pin.version | Should -BeExactly $sdkPin.sdk.version -Because 'the archive is the SDK every dotnet resolves through global.json'
        $pin.url | Should -BeExactly "https://builds.dotnet.microsoft.com/dotnet/Sdk/$($pin.version)/dotnet-sdk-$($pin.version)-win-x64.zip"
        $pin.sha512 | Should -MatchExactly '^[0-9a-f]{128}$' -Because 'a SHA-512 in Microsoft''s metadata form, lower-case hex'
        $pin.runtime | Should -Match '^\d+\.\d+\.\d+$'
        ($pin.runtime -split '\.')[0..1] -join '.' | Should -BeExactly ((($pin.version -split '\.')[0..1]) -join '.') -Because 'an SDK bundles the runtime of its own major and minor'
    }
    It 'starts the fetch of the pinned SDK in <Where> directly before the bindings, and installs and checks it directly after them, before any step that runs dotnet' -ForEach @(
        @{ Where = 'windows.yml''s app job'; Job = 'windows' }
        @{ Where = 'windows.yml''s model shards'; Job = 'windows-model-shard' }
        @{ Where = 'windows.yml''s shell gate build'; Job = 'shell-build' }
    ) {
        # #1614 (the diff red team's m3): a cold cache volume's download (about 26 s) runs while cargo builds the
        # bindings (150 s and more on a cold volume), and the install waits for it, never downloading itself.
        $steps = @(Get-Steps (Get-JobBlock $windows $Job))
        $names = @($steps | ForEach-Object { Get-StepName $_ })
        foreach ($name in 'Start fetching the .NET SDK', 'Set up .NET 10', 'Record the .NET SDK') {
            @($names | Where-Object { $_ -eq $name }).Count | Should -Be 1 -Because "$Where runs '$name' once"
        }
        $fetch = [array]::IndexOf($names, 'Start fetching the .NET SDK')
        Get-OwnLines $steps[$fetch] | Should -Be (Get-Expected 'Start fetching the .NET SDK' $fetchRun 6) -Because "the fetch in $Where is its name and the script's call, nothing else"
        $names[$fetch + 1] | Should -BeExactly 'Generate C# bindings (builds slate_uniffi x64 cdylib)' -Because "the fetch runs while cargo builds the bindings in $Where"
        $names[$fetch + 2] | Should -BeExactly 'Set up .NET 10' -Because "the install waits for the fetch directly after the bindings in $Where"
        Get-OwnLines $steps[$fetch + 2] | Should -Be (Get-Expected 'Set up .NET 10' $installFetchedRun 6) -Because "the install in $Where is its name and the script's call, nothing else"
        $names[$fetch + 3] | Should -BeExactly 'Record the .NET SDK' -Because "the check follows the install directly in $Where"
        Get-OwnLines $steps[$fetch + 3] | Should -Be (Get-Expected 'Record the .NET SDK' $checkRun 6) -Because "the check in $Where is its name and the script's call, nothing else"
        $names[$fetch + 4] | Should -BeExactly 'Build' -Because "the build in $Where is the first step after the check"
        for ($i = 0; $i -lt $fetch + 2; $i++) {
            @(Get-OwnLines $steps[$i] | Where-Object { $_ -match $runsDotnet }) | Should -BeNullOrEmpty -Because "'$($names[$i])' would run dotnet in $Where before the install"
        }
    }
    It 'only windows.yml''s app job, model shards and shell gate build fetch in the background; every other install downloads in its own step' {
        $fetches = 0
        $waits = 0
        foreach ($name in $setupFiles.Keys) {
            $fetches += [regex]::Matches($setupFiles[$name], [regex]::Escape('install-dotnet-sdk.ps1 -Action Fetch') + '(?!\w)').Count
            $waits += [regex]::Matches($setupFiles[$name], [regex]::Escape('install-dotnet-sdk.ps1 -Action InstallFetched')).Count
        }
        $fetches | Should -Be 3 -Because 'the app job, the shard job and the shell gate build each start one fetch'
        $waits | Should -Be 3 -Because 'each install that waits has its fetch before it in the same job'
    }
    It 'installs and checks the pinned SDK in <Where>, as its exact two steps, at their place, before any step that runs dotnet' -ForEach @(
        @{ Where = 'windows.yml''s shell gate'; File = 'windows.yml'; Job = 'flaui'; Anchor = 'Download FlaUI gate binaries'; After = $true; Indent = 6 }
        @{ Where = 'the composite build action'; File = 'action.yml'; Job = ''; Anchor = 'Assert Windows x64'; After = $true; Indent = 4 }
        @{ Where = 'the pilot''s model shards'; File = 'windows-ci-pilot.yml'; Job = 'model-shard'; Anchor = 'Checkout exactly the producer SHA for model fixtures'; After = $true; Indent = 6 }
        @{ Where = 'the pilot''s shell gate'; File = 'windows-ci-pilot.yml'; Job = 'shell'; Anchor = 'Checkout the producer SHA for source provenance'; After = $true; Indent = 6 }
    ) {
        $steps = @(Get-SiteSteps $File $Job)
        $names = @($steps | ForEach-Object { Get-StepName $_ })
        @($names | Where-Object { $_ -eq 'Set up .NET 10' }).Count | Should -Be 1 -Because "$Where installs the SDK once, under the name the WER probe generator copies"
        $install = [array]::IndexOf($names, 'Set up .NET 10')
        Get-OwnLines $steps[$install] | Should -Be (Get-Expected 'Set up .NET 10' $installRun $Indent) -Because "the install in $Where is its name and the script's call, nothing else"
        $names[$install + 1] | Should -BeExactly 'Record the .NET SDK' -Because "the check follows the install directly in $Where"
        Get-OwnLines $steps[$install + 1] | Should -Be (Get-Expected 'Record the .NET SDK' $checkRun $Indent) -Because "the check in $Where is its name and the script's call, nothing else"
        if ($After) { $names[$install - 1] | Should -BeExactly $Anchor -Because "the install in $Where stands directly after that step" }
        else { $names[$install + 2] | Should -BeExactly $Anchor -Because "the install in $Where stands directly before that step" }
        for ($i = 0; $i -lt $install; $i++) {
            @(Get-OwnLines $steps[$i] | Where-Object { $_ -match $runsDotnet }) | Should -BeNullOrEmpty -Because "'$($names[$i])' would run dotnet in $Where before the install"
        }
    }
    It 'every job that runs dotnet installs the pinned SDK first, itself or through the composite build action, and the pilot''s record of the image''s own .NET is the one dotnet before it' {
        $installs = 0
        $checks = 0
        foreach ($name in @($setupFiles.Keys | Where-Object { $_ -like '*workflows*' })) {
            $text = $setupFiles[$name]
            foreach ($job in Get-Jobs $text) {
                $steps = @(Get-Steps (Get-JobBlock $text $job))
                $first = -1
                for ($i = 0; $i -lt $steps.Count; $i++) {
                    if ((Get-StepName $steps[$i]) -eq 'Set up .NET 10' -or $steps[$i] -match '(?m)^        uses: \./\.github/actions/windows-native-build[ \t]*\r?$') { $first = $i; break }
                }
                $installs += @($steps | Where-Object { (Get-StepName $_) -eq 'Set up .NET 10' }).Count
                $checks += @($steps | Where-Object { (Get-StepName $_) -eq 'Record the .NET SDK' }).Count
                $dotnet = @(for ($i = 0; $i -lt $steps.Count; $i++) { if ($first -lt 0 -or $i -lt $first) { Get-OwnLines $steps[$i] | Where-Object { $_ -match $runsDotnet } } })
                # Recorded before the build on purpose: the image's own .NET, which the build then replaces on PATH.
                # Provisioning puts none on a home VM's PATH since CB-44 (#2118), so the record runs it only where it
                # resolves.
                $guarded = "          if (Get-Command dotnet -CommandType Application -ErrorAction SilentlyContinue) { dotnet --info } else { Write-Host 'No dotnet on PATH: provisioning installs no .NET, and the build step installs the pinned SDK (#1614, #2118)' }"
                $expected = if ($name -like '*windows-ci-pilot.yml' -and $job -eq 'build-app') { @($guarded) } else { @() }
                $dotnet | Should -Be $expected -Because "$name's $job runs dotnet only after it installs the pinned SDK"
            }
        }
        $installs + @(Get-StepsAt $action 4 | Where-Object { (Get-StepName $_) -eq 'Set up .NET 10' }).Count | Should -Be 9 -Because 'six in windows.yml (the #2183 probe''s two jobs among them), two in the pilot, one in the composite build action'
        $checks + @(Get-StepsAt $action 4 | Where-Object { (Get-StepName $_) -eq 'Record the .NET SDK' }).Count | Should -Be 9
    }
    It 'checks the runtime its test apphost loads in <Where>, as its exact step, at its place' -ForEach @(
        @{ Where = 'windows.yml''s model shards'; File = 'windows.yml'; Job = 'windows-model-shard'; After = 'Build'; Exe = 'apps/slate-windows/tests/SlateWindows.Tests/bin/Release/net10.0-windows/SlateWindows.Tests.exe'; Indent = 6 }
        @{ Where = 'windows.yml''s shell gate'; File = 'windows.yml'; Job = 'flaui'; After = 'Record the .NET SDK'; Exe = 'apps/slate-windows/tests/SlateWindows.AccessibilityTests/bin/Release/net10.0-windows/SlateWindows.AccessibilityTests.exe'; Indent = 6 }
        @{ Where = 'the composite build action'; File = 'action.yml'; Job = ''; After = 'Build Release solution'; Exe = 'apps/slate-windows/tests/SlateWindows.Tests/bin/Release/net10.0-windows/SlateWindows.Tests.exe'; Indent = 4 }
        @{ Where = 'the pilot''s model shards'; File = 'windows-ci-pilot.yml'; Job = 'model-shard'; After = 'Download and verify the pinned producer-attempt binaries'; Exe = 'apps/slate-windows/tests/SlateWindows.Tests/bin/Release/net10.0-windows/SlateWindows.Tests.exe'; Indent = 6 }
        @{ Where = 'the pilot''s shell gate'; File = 'windows-ci-pilot.yml'; Job = 'shell'; After = 'Download and verify the pinned producer-attempt binaries'; Exe = 'apps/slate-windows/tests/SlateWindows.AccessibilityTests/bin/Release/net10.0-windows/SlateWindows.AccessibilityTests.exe'; Indent = 6 }
    ) {
        $steps = @(Get-SiteSteps $File $Job)
        $names = @($steps | ForEach-Object { Get-StepName $_ })
        @($names | Where-Object { $_ -eq 'Check the runtime the tests load' }).Count | Should -Be 1
        $check = [array]::IndexOf($names, 'Check the runtime the tests load')
        Get-OwnLines $steps[$check] | Should -Be (Get-Expected 'Check the runtime the tests load' (Get-CheckApphostRun $Exe) $Indent) -Because "the runtime check in $Where is its name and the script's call, nothing else"
        $names[$check - 1] | Should -BeExactly $After -Because "the runtime check in $Where stands directly after that step, before any test runs"
    }
    It 'five jobs check the runtime their test apphost loads; the app job proves it with the pinned-runtime fact instead, and the shell gate build runs no test' {
        $count = 0
        foreach ($name in $setupFiles.Keys) { $count += [regex]::Matches($setupFiles[$name], '(?m)^[ ]+- name: Check the runtime the tests load[ \t]*\r?$').Count }
        $count | Should -Be 5 -Because 'the model shards and the gate in windows.yml, the composite build action, and the pilot''s model shards and shell gate'
    }
    It 'the flaui job downloads the artifact to the workspace root before it installs .NET, and the artifact carries global.json and the install''s script and pin' {
        $steps = Get-Steps (Get-JobBlock $windows 'flaui')
        $steps[0] | Should -Match (Get-Lines @('      - name: Download FlaUI gate binaries'))
        $steps[0] | Should -Match (Get-Lines @('          path: .'))
        Get-StepName $steps[1] | Should -BeExactly 'Set up .NET 10'
        $upload = @(Get-Steps (Get-JobBlock $windows 'shell-build') | Where-Object { $_ -match '- name: Upload FlaUI gate binaries' })
        $upload.Count | Should -Be 1
        $upload[0] | Should -Match (Get-Lines @(
                '          path: |',
                '            global.json',
                '            scripts/windows/install-dotnet-sdk.ps1',
                '            scripts/windows/dotnet-sdk.json',
                '            apps/slate-windows/src/SlateWindows/bin/Release/**/*',
                '            apps/slate-windows/tests/SlateWindows.AccessibilityTests/bin/Release/**/*',
                '            apps/slate-windows/tools/GridConformanceHost/bin/Release/**/*',
                '          if-no-files-found: error'))
    }
    It 'a change to the pin or the install runs the Windows lane and these guards, on pull requests and on main' {
        # Each lane's one path list, on.push.paths, which lane-changes.yml reads for pull requests (#1565).
        foreach ($path in "      - 'global.json'", "      - 'scripts/**'") {
            ([regex]::Matches($windows, (Get-Lines @($path)))).Count | Should -Be 1 -Because "$path must be in windows.yml's path list"
        }
        foreach ($path in "      - '**/global.json'", "      - '.github/actions/windows-native-build/action.yml'",
            "      - 'scripts/windows/install-dotnet-sdk.ps1'", "      - 'scripts/windows/dotnet-sdk.json'") {
            ([regex]::Matches($lane, (Get-Lines @($path)))).Count | Should -Be 1 -Because "$path must be in windows-runner-tests.yml's path list"
        }
    }
}

Describe 'windows.yml design paths' {
    It 'a change to the fonts the app links runs the lane' {
        # One list, on.push.paths: lane-changes.yml reads it for pull requests too (#1565).
        ([regex]::Matches($windows, (Get-Lines @("      - 'design/windows/fonts/**'")))).Count | Should -Be 1
    }
    It 'a change to the logo the app links runs the lane' {
        ([regex]::Matches($windows, (Get-Lines @("      - 'design/windows/assets/logo/**'")))).Count | Should -Be 1
    }
    It 'a change to the tokens the type ramp is checked against runs the lane' {
        ([regex]::Matches($windows, (Get-Lines @("      - 'design/windows/tokens/**'")))).Count | Should -Be 1
    }
}

Describe 'a11y-check.yml' {
    # download-artifact extracts first and checks the digest after, so a mismatch fails the step with the
    # unverified files on disk (#1575). The score must never be computed, uploaded or posted from them.
    It 'discards the downloaded results when the download step did not succeed, before anything reads them' {
        $steps = Get-Steps (Get-JobBlock $a11y 'a11y-check')
        $download = [array]::IndexOf($steps, @($steps | Where-Object { $_ -match '(?m)^      - name: Download the analysis results' })[0])
        $download | Should -BeGreaterOrEqual 0
        $steps[$download] | Should -Match (Get-Lines @('        id: results'))
        $steps[$download] | Should -Match (Get-Lines @('        continue-on-error: true')) -Because 'a missing artifact must still reach the floor step''s plain-words report'
        $discard = $steps[$download + 1]
        $discard | Should -Match (Get-Lines @(
            '      - name: Discard results the download did not verify',
            '        id: discard',
            "        if: steps.results.outcome != 'success'",
            '        run: |',
            '          if [ -e a11y-results.json ] || [ -e a11y-results.sarif ]; then',
            '            echo "discarded=true" >> "$GITHUB_OUTPUT"',
            '          fi',
            '          rm -f a11y-results.json a11y-results.sarif'))
        $discard | Should -Not -Match '(?m)^        continue-on-error:' -Because 'a discard that fails must stop the job before anything reads the files'
        # Every later step that reads the files is guarded on their existence, and none comes before the discard.
        # The comment step reads the score file only when the floor computed a score from it (#1616, the fact below).
        foreach ($reader in @(
                , @('Upload SARIF to GitHub Code Scanning', "        if: hashFiles('a11y-results.sarif') != ''"))) {
            $index = [array]::IndexOf($steps, @($steps | Where-Object { $_ -match ('(?m)^      - name: ' + [regex]::Escape($reader[0])) })[0])
            $index | Should -BeGreaterThan ($download + 1) -Because "$($reader[0]) must run after the discard"
            $steps[$index] | Should -Match (Get-Lines @($reader[1]))
        }
        $floor = @($steps | Where-Object { $_ -match '(?m)^      - name: Enforce score floor' })
        $floor.Count | Should -Be 1
        [array]::IndexOf($steps, $floor[0]) | Should -BeGreaterThan ($download + 1)
        # The floor always runs and always fails without results: no if:, no continue-on-error:, and each
        # missing-results branch is a noScore (a setFailed that also tells the comment step, #1616) that returns.
        $floor[0] | Should -Not -Match '(?m)^        (if|continue-on-error):' -Because 'a skipped or softened floor turns a discarded download green'
        $floor[0] | Should -Match (Get-Lines @(
            '          RESULTS_DOWNLOAD: ${{ steps.results.outcome }}',
            '          RESULTS_DISCARDED: ${{ steps.discard.outputs.discarded }}',
            '          ANALYZE_RESULT: ${{ needs.analyze.result }}'))
        $floor[0] | Should -MatchExactly (Get-Lines @(
            '            if (!fs.existsSync(resultsPath)) {',
            "              if (process.env.RESULTS_DISCARDED === 'true') {",
            '                noScore('))
        $floor[0] | Should -MatchExactly (Get-Lines @(
            '                  `the "Download the analysis results" step.`',
            '                );',
            '                return;',
            '              }',
            "              if (process.env.RESULTS_DOWNLOAD === 'failure' && process.env.ANALYZE_RESULT === 'success') {",
            '                noScore('))
        # A skipped analysis (the routing failed) has its own sentence, before the default one.
        $floor[0] | Should -MatchExactly (Get-Lines @(
            '                  `computed. See the "Download the analysis results" step.`',
            '                );',
            '                return;',
            '              }',
            "              if (process.env.ANALYZE_RESULT === 'skipped') {",
            '                noScore('))
        $floor[0] | Should -MatchExactly (Get-Lines @(
            '                  `The analysis did not run, so no score was computed. See the jobs before it: "changes" and "Route mac jobs".`',
            '                );',
            '                return;',
            '              }',
            '              noScore('))
        # The default branch ends the block: nothing after it reads a file that is not there.
        $floor[0] | Should -MatchExactly (Get-Lines @(
            '                `never reached it. See the "SwiftUI Accessibility Check" job.`',
            '              );',
            '              return;',
            '            }',
            '            let results;'))
        $missing = [regex]::Match($floor[0], '(?s)if \(!fs\.existsSync\(resultsPath\)\) \{.*?let results;').Value
        $missing | Should -Not -BeNullOrEmpty
        $missing | Should -Not -Match 'core\.(warning|notice|info)\(' -Because 'every missing-results branch fails the check'
        ([regex]::Matches($missing, 'core\.setFailed\(')).Count | Should -Be 0 -Because 'a bare setFailed would leave the comment step without the sentence'
        ([regex]::Matches($missing, '(?<![\w.])noScore\(')).Count | Should -Be 4
        ([regex]::Matches($missing, '(?m)^[ ]+return;[ \t]*\r?$')).Count | Should -Be 4
    }
    # #1616: when the floor computes no score, the bot's comment must not go on showing an old score beside the red
    # check. The floor step words every such outcome once, through noScore, and hands the sentence to the comment
    # step, which rewrites the bot's comment with it and creates none where there was none (plan 47, CD4).
    It 'when no score is computed, the comment step rewrites the bot''s comment with the floor''s sentence and never creates one, and malformed results fail in one plain sentence' {
        $job = Get-JobBlock $a11y 'a11y-check'
        $steps = Get-Steps $job
        $floor = @($steps | Where-Object { $_ -match '(?m)^      - name: Enforce score floor' })
        $floor.Count | Should -Be 1
        $floorAt = [array]::IndexOf($steps, $floor[0])
        $floor = $floor[0]
        # 1. The floor has an id, and one helper makes the sentence one bounded line, sets both outputs and fails
        # the step, all with the same text.
        $floor | Should -MatchExactly (Get-Lines @('      - name: Enforce score floor', '        id: floor'))
        $floor | Should -MatchExactly (Get-Lines @(
            '          script: |',
            '            const noScore = (said) => {',
            '              const reason = Array.from('))
        $floor | Should -MatchExactly (Get-Lines @(
            "              core.setOutput('computed', 'false');",
            "              core.setOutput('reason', reason);",
            '              core.setFailed(reason);',
            '            };'))
        # 2. Ten outcomes have no score, and each returns as soon as it is worded. The three setFailed calls
        # left are the helper's own and the two verdicts.
        $calls = [regex]::Matches($floor, '(?<![\w.])noScore\(')
        $calls.Count | Should -Be 10
        ([regex]::Matches($floor, '(?<![\w.])noScore\((?:(?!\);[ \t]*\r?\n)[\s\S])*\);[ \t]*\r?\n[ ]+return;[ \t]*\r?\n')).Count |
            Should -Be 10 -Because 'a noScore that does not return goes on to compute a verdict'
        ([regex]::Matches($floor, 'core\.setFailed\(')).Count | Should -Be 3
        # 3. Results that do not parse fail in one sentence, and a JSON null is read as results with no score.
        $floor | Should -MatchExactly (Get-Lines @(
            '            let results;',
            '            try {',
            "              results = JSON.parse(fs.readFileSync(resultsPath, 'utf8'));",
            '            } catch (error) {',
            '              noScore(',
            '                `${resultsPath} could not be read as JSON (${error.message}); no score was computed. See the analysis job.`',
            '              );',
            '              return;',
            '            }',
            '            const s = (results && results.score) || {};'))
        ([regex]::Matches($floor, 'JSON\.parse')).Count | Should -Be 1
        # 4. A score is computed only after every check on it has passed: once, after the last noScore, directly
        # before the log line and the two verdicts.
        ([regex]::Matches($floor, 'core\.setOutput\(')).Count | Should -Be 3
        $computedAt = $floor.IndexOf("core.setOutput('computed', 'true');")
        $computedAt | Should -BeGreaterThan $calls[9].Index
        $floor | Should -MatchExactly (Get-Lines @(
            "            core.setOutput('computed', 'true');",
            '            core.info(`Score: ${score} / Minimum: ${min} / Errors: ${errors}`);'))
        @([regex]::Matches($floor, 'core\.setFailed\(') | Where-Object { $_.Index -gt $computedAt }).Count | Should -Be 2
        # 5. A skipped analysis has its own sentence, and the job it names is the routing job's name.
        $floor | Should -MatchExactly (Get-Lines @(
            "              if (process.env.ANALYZE_RESULT === 'skipped') {",
            '                noScore(',
            '                  `The analysis did not run, so no score was computed. See the jobs before it: "changes" and "Route mac jobs".`',
            '                );',
            '                return;',
            '              }'))
        # The analysis is skipped when either job before it failed, so the sentence names both.
        (Get-JobBlock $a11y 'route') | Should -MatchExactly (Get-JobLine 'name: Route mac jobs')
        (Get-JobBlock $a11y 'changes') | Should -MatchExactly (Get-JobLine 'name: changes')
        # 6. The comment step runs after the floor, on every pull request run that is not cancelled, and reads
        # the floor's two outputs through env: and nowhere else.
        $comment = @($steps | Where-Object { $_ -match '(?m)^      - name: Post score summary on PR' })
        $comment.Count | Should -Be 1
        [array]::IndexOf($steps, $comment[0]) | Should -BeGreaterThan $floorAt -Because 'the comment says what the floor found'
        $comment = $comment[0]
        $comment | Should -MatchExactly (Get-Lines @(
            '      - name: Post score summary on PR',
            "        if: `${{ !cancelled() && github.event_name == 'pull_request' }}"))
        ([regex]::Matches($comment, '(?m)^        if:')).Count | Should -Be 1
        $comment | Should -MatchExactly (Get-Lines @(
            '        env:',
            '          SCORE_COMPUTED: ${{ steps.floor.outputs.computed }}',
            '          NO_SCORE_REASON: ${{ steps.floor.outputs.reason }}',
            '        with:',
            '          script: |',
            "            const marker = '<!-- slate-a11y-score -->';",
            "            const computed = process.env.SCORE_COMPUTED === 'true';"))
        $comment | Should -Not -Match 'hashFiles' -Because 'a comment step that skips without the file leaves the old score up'
        $comment | Should -MatchExactly (Get-Lines @('        continue-on-error: true')) -Because 'reporting never replaces the floor''s verdict'
        $comment.Substring($comment.IndexOf('          script: |')) | Should -Not -Match '\$\{\{' -Because 'the outputs reach the script through env:'
        ([regex]::Matches($job, 'steps\.floor\.')).Count | Should -Be 2
        ([regex]::Matches($a11y, 'steps\.floor\.')).Count | Should -Be 2
        # 7. The score file is read once, inside the branch a computed score opens.
        ([regex]::Matches($comment, 'readFileSync')).Count | Should -Be 1
        ([regex]::Matches($comment, '(?<![\w.])fs\.')).Count | Should -Be 1
        $branchAt = $comment.IndexOf('            if (computed) {')
        $elseAt = $comment.IndexOf('            } else {')
        $branchAt | Should -BeGreaterThan 0
        $elseAt | Should -BeGreaterThan $branchAt
        $comment.IndexOf('readFileSync') | Should -BeGreaterThan $branchAt
        $comment.IndexOf('readFileSync') | Should -BeLessThan $elseAt
        # 8. Both bodies end with the marker, and the finder pages through every comment and takes the
        # workflow's own: by either heading (a comment written before the marker existed) or by the marker.
        ([regex]::Matches($comment, [regex]::Escape('<!-- slate-a11y-score -->'))).Count | Should -Be 1
        ([regex]::Matches($comment, (Get-Lines @('                marker,', "              ].join('\n');")))).Count | Should -Be 2
        $comment | Should -MatchExactly (Get-Lines @(
            '            const comments = await github.paginate(github.rest.issues.listComments, {',
            '              owner: context.repo.owner,',
            '              repo: context.repo.repo,',
            '              issue_number: context.issue.number,',
            '              per_page: 100,',
            '            });'))
        $comment | Should -Not -Match 'github\.rest\.issues\.listComments\(' -Because 'one page is 30 comments, and a second score comment is created past it'
        $comment | Should -MatchExactly (Get-Lines @(
            "            const tag = '## $([char]0x2705) Accessibility score';",
            "            const altTag = '## $([char]0x274C) Accessibility score';"))
        $comment | Should -MatchExactly (Get-Lines @(
            "              return c.user?.login === 'github-actions[bot]' &&",
            '                (text.startsWith(tag) || text.startsWith(altTag) || text.includes(marker));'))
        $comment | Should -MatchExactly (Get-Lines @('                `${altTag}: not computed`,'))
        # 9. A comment is created only for a computed score; with none and no comment, the step says so.
        ([regex]::Matches($comment, 'createComment')).Count | Should -Be 1
        ([regex]::Matches($comment, 'updateComment')).Count | Should -Be 1
        $comment | Should -Not -Match 'deleteComment'
        $comment | Should -MatchExactly (Get-Lines @('            if (existing) {', '              await github.rest.issues.updateComment({'))
        $comment | Should -MatchExactly (Get-Lines @('            } else if (computed) {', '              await github.rest.issues.createComment({'))
        $comment | Should -MatchExactly (Get-Lines @(
            '            } else {',
            "              core.info('No score was computed and this pull request has no score comment; none is created.');",
            '            }'))
        # 10. The job runs when a same-repo pull request's analysis was skipped (the routing failed), so the
        # comment is rewritten there too. A fork and a push to main skip as before.
        $job | Should -MatchExactly (Get-JobLine "if: `${{ !cancelled() && needs.changes.outputs.run != 'false' && (needs.analyze.result != 'skipped' || (github.event_name == 'pull_request' && github.event.pull_request.head.repo.full_name == github.repository)) }}")
    }
    Context 'the score job''s two scripts, run' {
        # The text pins above cannot show what the scripts do. Here the floor's and the comment step's
        # github-script bodies run under node, as the action runs them (an async function handed github, context,
        # core and require), with the toolkit faked: what the floor says for each kind of results, and what the
        # comment step then does to the pull request's comments.
        BeforeAll {
            $script:node = (Get-Command node -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1).Source
            # A step's script: block, its lines dedented.
            function Get-StepScript([string]$Name) {
                $step = @(Get-Steps (Get-JobBlock $a11y 'a11y-check') | Where-Object { $_ -match ('(?m)^      - name: ' + [regex]::Escape($Name) + '[ \t]*\r?$') })[0]
                if (-not $step) { return '' }
                $at = [regex]::Match($step, '(?m)^          script: \|[ \t]*\r?\n')
                if (-not $at.Success) { return '' }
                $lines = @()
                foreach ($line in ($step.Substring($at.Index + $at.Length) -split '\r?\n')) {
                    if ($line -match '^            ') { $lines += $line.Substring(12) } elseif ($line.Trim()) { break } else { $lines += '' }
                }
                return ($lines -join "`n") + "`n"
            }
            $script:harness = @'
const fs = require('fs');
const os = require('os');
const path = require('path');
const AsyncFunction = Object.getPrototypeOf(async () => {}).constructor;
const script = fs.readFileSync(process.argv[2], 'utf8');
const cases = JSON.parse(fs.readFileSync(process.argv[3], 'utf8'));
const home = process.cwd();
const names = ['MIN_SCORE', 'RESULTS_DOWNLOAD', 'RESULTS_DISCARDED', 'ANALYZE_RESULT', 'SCORE_COMPUTED',
  'NO_SCORE_REASON', 'A11Y_PATHS', 'GITHUB_SERVER_URL', 'GITHUB_REPOSITORY', 'GITHUB_RUN_ID'];
(async () => {
  const out = [];
  for (const c of cases) {
    const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'a11y-score-'));
    if (typeof c.file === 'string') fs.writeFileSync(path.join(dir, 'a11y-results.json'), c.file);
    for (const name of names) delete process.env[name];
    for (const [name, value] of Object.entries(c.env || {})) if (value !== null) process.env[name] = value;
    const r = { outputs: {}, failed: [], info: [], updated: [], created: [], paged: [], thrown: null };
    const core = {
      setOutput: (name, value) => { r.outputs[name] = value; },
      setFailed: (message) => { r.failed.push(String(message)); },
      info: (message) => { r.info.push(String(message)); },
    };
    const listComments = async () => { throw new Error('listComments was called for one page'); };
    const github = {
      paginate: async (method, params) => {
        if (method !== listComments) throw new Error('paginate was handed another method');
        r.paged.push(params);
        return c.comments || [];
      },
      rest: { issues: {
        listComments,
        updateComment: async (params) => { r.updated.push(params); },
        createComment: async (params) => { r.created.push(params); },
      } },
    };
    const context = { repo: { owner: 'o', repo: 'r' }, issue: { number: 7 } };
    process.chdir(dir);
    try {
      await new AsyncFunction('github', 'context', 'core', 'require', script)(github, context, core, require);
    } catch (error) {
      r.thrown = String(error && error.message);
    }
    process.chdir(home);
    fs.rmSync(dir, { recursive: true, force: true });
    out.push(r);
  }
  fs.writeFileSync(process.argv[4], JSON.stringify(out));
})().catch((error) => { console.error(error); process.exit(1); });
'@
            # Runs a step's script once for each case and returns what each run did.
            function Invoke-StepScript([string]$Name, [object[]]$Cases) {
                $body = Get-StepScript $Name
                $body | Should -Not -BeNullOrEmpty -Because "the step '$Name' has a script"
                $dir = Join-Path $TestDrive ([guid]::NewGuid().ToString('n'))
                $null = New-Item -ItemType Directory $dir
                [IO.File]::WriteAllText((Join-Path $dir 'harness.js'), $harness)
                [IO.File]::WriteAllText((Join-Path $dir 'script.js'), $body)
                [IO.File]::WriteAllText((Join-Path $dir 'cases.json'), (ConvertTo-Json -InputObject @($Cases) -Depth 8))
                $log = & $node (Join-Path $dir 'harness.js') (Join-Path $dir 'script.js') (Join-Path $dir 'cases.json') (Join-Path $dir 'out.json') 2>&1
                $LASTEXITCODE | Should -Be 0 -Because "the harness ran: $log"
                return @(Get-Content -Raw -Encoding utf8 (Join-Path $dir 'out.json') | ConvertFrom-Json)
            }
            function Skip-WithoutNode {
                if ($node) { return $false }
                if ($env:GITHUB_ACTIONS -eq 'true') { throw 'node is required on CI' }
                Set-ItResult -Skipped -Because 'no node on PATH'
                return $true
            }
            $script:marker = '<!-- slate-a11y-score -->'
            $script:pass = [string][char]0x2705
            $script:fail = [string][char]0x274C
            function New-Results($Score, $Errors) {
                ConvertTo-Json -Compress -Depth 4 @{ score = @{ score = $Score; grade = 'A+'; totalErrors = $Errors; totalWarnings = 0; failedCriteria = @() } }
            }
            function New-Comment([int]$Id, [string]$Login, [string]$Type, [string]$Body) { @{ id = $Id; user = @{ login = $Login; type = $Type }; body = $Body } }
            $script:fillers = @(1..130 | ForEach-Object { New-Comment $_ 'someone' 'User' "comment $_" })
            $script:commentEnv = @{ MIN_SCORE = '100'; A11Y_PATHS = 'apps/x'; GITHUB_SERVER_URL = 'https://github.example'; GITHUB_REPOSITORY = 'o/r'; GITHUB_RUN_ID = '42' }
        }
        It 'the floor says one sentence for each way the results can be missing, and computes no score' {
            if (Skip-WithoutNode) { return }
            $cases = @(
                @{ Expect = 'were discarded and no score was computed'; env = @{ MIN_SCORE = '100'; RESULTS_DISCARDED = 'true'; RESULTS_DOWNLOAD = 'failure'; ANALYZE_RESULT = 'success' } },
                @{ Expect = 'results could not be downloaded, so no score was computed'; env = @{ MIN_SCORE = '100'; RESULTS_DOWNLOAD = 'failure'; ANALYZE_RESULT = 'success' } },
                @{ Expect = '^The analysis did not run, so no score was computed\. See the jobs before it: "changes" and "Route mac jobs"\.$'; env = @{ MIN_SCORE = '100'; RESULTS_DOWNLOAD = 'failure'; ANALYZE_RESULT = 'skipped' } },
                @{ Expect = '^a11y-results\.json was not produced'; env = @{ MIN_SCORE = '100'; RESULTS_DOWNLOAD = 'failure'; ANALYZE_RESULT = 'failure' } })
            $runs = Invoke-StepScript 'Enforce score floor' $cases
            $runs.Count | Should -Be $cases.Count
            for ($i = 0; $i -lt $cases.Count; $i++) {
                $because = "case $i ($($cases[$i].Expect))"
                $runs[$i].thrown | Should -BeNullOrEmpty -Because $because
                $runs[$i].outputs.computed | Should -BeExactly 'false' -Because $because
                $runs[$i].outputs.reason | Should -MatchExactly $cases[$i].Expect -Because $because
                @($runs[$i].failed).Count | Should -Be 1 -Because $because
                $runs[$i].failed[0] | Should -BeExactly $runs[$i].outputs.reason -Because $because
            }
        }
        It 'results that are not JSON, or hold no valid score, fail the floor in one sentence, with no throw and no score' {
            if (Skip-WithoutNode) { return }
            $notJson = '^a11y-results\.json could not be read as JSON \(.+\); no score was computed\. See the analysis job\.$'
            $noNumber = '^a11y-check score must be a finite number from 0 through 100; got '
            $cases = @(
                @{ file = 'garbage'; Expect = $notJson },
                @{ file = ''; Expect = $notJson },
                @{ file = "{`n  `"score`": {`n"; Expect = $notJson },
                # Node quotes the text it could not read: a line break, a backtick, a control character.
                @{ file = "{`"score`":`n x}"; Expect = $notJson },
                @{ file = ([string][char]96 + 'x' + [char]96 + [char]0x1b + '[31m'); Expect = $notJson },
                # A value the sentence quotes can be any size; the sentence is not.
                @{ file = ('{"score":{"score":[' + ((1..400) -join ',') + '],"totalErrors":0}}'); Expect = $noNumber },
                @{ file = 'null'; Expect = $noNumber },
                @{ file = '[]'; Expect = $noNumber },
                @{ file = '"text"'; Expect = $noNumber },
                @{ file = '7'; Expect = $noNumber },
                @{ file = '{"score":null}'; Expect = $noNumber },
                @{ file = '{"score":{"score":"100","totalErrors":0}}'; Expect = $noNumber },
                @{ file = (New-Results 150 0); Expect = $noNumber },
                @{ file = (New-Results -1 0); Expect = $noNumber },
                @{ file = (New-Results 100 -1); Expect = '^a11y-check totalErrors must be a non-negative integer; got ' },
                @{ file = (New-Results 100 1.5); Expect = '^a11y-check totalErrors must be a non-negative integer; got ' },
                @{ file = (New-Results 100 0); Expect = '^MIN_SCORE is unset or empty$'; env = @{ MIN_SCORE = ' ' } },
                @{ file = (New-Results 100 0); Expect = '^MIN_SCORE is unset or empty$'; env = @{ } },
                @{ file = (New-Results 100 0); Expect = '^MIN_SCORE must be a number; got '; env = @{ MIN_SCORE = '90%' } },
                @{ file = (New-Results 100 0); Expect = '^MIN_SCORE must be from 0 through 100; got 101$'; env = @{ MIN_SCORE = '101' } })
            foreach ($case in $cases) { if (-not $case.ContainsKey('env')) { $case.env = @{ MIN_SCORE = '100' } } }
            $runs = Invoke-StepScript 'Enforce score floor' $cases
            $runs.Count | Should -Be $cases.Count
            for ($i = 0; $i -lt $cases.Count; $i++) {
                $because = "case $i ($($cases[$i].file))"
                $runs[$i].thrown | Should -BeNullOrEmpty -Because $because
                $runs[$i].outputs.computed | Should -BeExactly 'false' -Because $because
                $runs[$i].outputs.reason | Should -MatchExactly $cases[$i].Expect -Because $because
                # One line, no backtick, 500 characters at most: the annotation, the output and the comment agree.
                $runs[$i].outputs.reason | Should -Not -Match ('[\x00-\x1f\x7f-\x9f' + [char]0x2028 + [char]0x2029 + [char]96 + ']') -Because $because
                [Globalization.StringInfo]::new($runs[$i].outputs.reason).LengthInTextElements | Should -BeLessOrEqual 500 -Because $because
                @($runs[$i].failed).Count | Should -Be 1 -Because $because
                $runs[$i].failed[0] | Should -BeExactly $runs[$i].outputs.reason -Because $because
            }
        }
        It 'a valid score is computed whether or not it passes the floor' {
            if (Skip-WithoutNode) { return }
            $cases = @(
                @{ file = (New-Results 100 0); env = @{ MIN_SCORE = '100' } },
                @{ file = (New-Results 100 2); env = @{ MIN_SCORE = '100' }; Expect = '^a11y-check reported 2 error\(s\)' },
                @{ file = (New-Results 99.96 0); env = @{ MIN_SCORE = '100' }; Expect = '^Accessibility score 99\.96 is below minimum threshold 100$' },
                @{ file = (New-Results 0 0); env = @{ MIN_SCORE = ' 0 ' } })
            $runs = Invoke-StepScript 'Enforce score floor' $cases
            for ($i = 0; $i -lt $cases.Count; $i++) {
                $because = "case $i ($($cases[$i].file))"
                $runs[$i].thrown | Should -BeNullOrEmpty -Because $because
                $runs[$i].outputs.computed | Should -BeExactly 'true' -Because $because
                $runs[$i].outputs.PSObject.Properties.Name | Should -Not -Contain 'reason' -Because $because
                if ($cases[$i].Expect) {
                    @($runs[$i].failed).Count | Should -Be 1 -Because $because
                    $runs[$i].failed[0] | Should -MatchExactly $cases[$i].Expect -Because $because
                }
                else { @($runs[$i].failed).Count | Should -Be 0 -Because $because }
            }
        }
        It 'a computed score creates the comment where there is none, and rewrites the workflow''s own wherever it is among the comments' {
            if (Skip-WithoutNode) { return }
            $computed = $commentEnv + @{ SCORE_COMPUTED = 'true' }
            $old = New-Comment 900 'github-actions[bot]' 'Bot' "## $pass Accessibility score: 100.0 / 100 (A+)`n`nwritten before the marker existed"
            $notComputed = New-Comment 901 'github-actions[bot]' 'Bot' "## $fail Accessibility score: not computed`n`n$marker"
            $byMarker = New-Comment 902 'github-actions[bot]' 'Bot' "A heading some later change gave it`n`n$marker"
            $cases = @(
                @{ file = (New-Results 100 0); env = $computed; comments = $fillers },
                @{ file = (New-Results 100 0); env = $computed; comments = @($fillers + $old) },
                @{ file = (New-Results 100 0); env = $computed; comments = @($fillers + $notComputed) },
                @{ file = (New-Results 100 0); env = $computed; comments = @($fillers + $byMarker) },
                @{ file = (New-Results 100 2); env = $computed; comments = @($old) },
                # 99.96 rounds to 100.0, which would read as a pass: the heading says what the floor said, with
                # the score as it is. 99.94 rounds to a number below the minimum and prints rounded.
                @{ file = (New-Results 99.96 0); env = $computed; comments = @($old) },
                @{ file = (New-Results 99.94 0); env = $computed; comments = @($old) },
                # Two of the workflow's own comments (the paging defect made some): the older one is the one kept current.
                @{ file = (New-Results 100 0); env = $computed; comments = @($fillers + $old + $notComputed + $byMarker) },
                # Results the floor accepted can still hold a list of failed criteria that is no list, or has
                # entries that are no objects: the comment is still rewritten.
                @{ file = '{"score":{"score":50,"grade":"F","totalErrors":0,"totalWarnings":3,"failedCriteria":"x"}}'; env = $computed; comments = @($old) },
                @{ file = '{"score":{"score":50,"grade":"F","totalErrors":0,"totalWarnings":3,"failedCriteria":{"a":1}}}'; env = $computed; comments = @($old) },
                @{ file = '{"score":{"score":50,"grade":"F","totalErrors":0,"totalWarnings":3,"failedCriteria":[null,"x",7,{"criterion":"1.1.1","name":"Non-text Content","errors":1,"warnings":2}]}}'; env = $computed; comments = @($old) })
            $runs = Invoke-StepScript 'Post score summary on PR' $cases
            foreach ($run in $runs) {
                $run.thrown | Should -BeNullOrEmpty
                @($run.paged).Count | Should -Be 1
                $run.paged[0].per_page | Should -Be 100
                $run.paged[0].issue_number | Should -Be 7
            }
            @($runs[0].updated).Count | Should -Be 0
            @($runs[0].created).Count | Should -Be 1
            $runs[0].created[0].issue_number | Should -Be 7
            $runs[0].created[0].body | Should -MatchExactly "^## $pass Accessibility score: 100\.0 / 100 \(A\+\)\n"
            $runs[0].created[0].body.EndsWith("`n`n$marker", [StringComparison]::Ordinal) | Should -BeTrue
            foreach ($i in 1..10) {
                @($runs[$i].created).Count | Should -Be 0 -Because "case $i has a comment to rewrite"
                @($runs[$i].updated).Count | Should -Be 1 -Because "case $i has a comment to rewrite"
                $runs[$i].updated[0].comment_id | Should -Be (900, 901, 902, 900, 900, 900, 900, 900, 900, 900)[$i - 1] -Because "case $i"
                $runs[$i].updated[0].body.EndsWith("`n`n$marker", [StringComparison]::Ordinal) | Should -BeTrue
            }
            foreach ($i in 1, 2, 3, 7) { $runs[$i].updated[0].body | Should -MatchExactly "^## $pass Accessibility score: 100\.0 / 100 \(A\+\)\n" }
            $runs[4].updated[0].body | Should -MatchExactly "^## $fail Accessibility score: 100\.0 / 100 \(A\+\)\n"
            $runs[5].updated[0].body | Should -MatchExactly "^## $fail Accessibility score: 99\.96 / 100 \(A\+\)\n" -Because 'the floor failed 99.96, so the heading shows neither a pass nor 100.0'
            $runs[6].updated[0].body | Should -MatchExactly "^## $fail Accessibility score: 99\.9 / 100 \(A\+\)\n"
            foreach ($i in 8, 9) {
                $runs[$i].updated[0].body | Should -MatchExactly "^## $fail Accessibility score: 50\.0 / 100 \(F\)\n"
                $runs[$i].updated[0].body | Should -MatchExactly '\n_All WCAG criteria pass\._\n'
            }
            $runs[10].updated[0].body | Should -MatchExactly ('\n### Failed WCAG criteria\n- ' + [char]96 + '1\.1\.1' + [char]96 + ' Non-text Content \(1 errors, 2 warnings\)\n\n---\n')
        }
        It 'no score rewrites the workflow''s own comment with the floor''s sentence and a link to the run, and reads no results' {
            if (Skip-WithoutNode) { return }
            $old = New-Comment 900 'github-actions[bot]' 'Bot' "## $pass Accessibility score: 100.0 / 100 (A+)"
            $sentence = 'The analysis did not run, so no score was computed. See the jobs before it: "changes" and "Route mac jobs".'
            $cases = @(
                # Results on disk that would throw if they were read, and would read as a pass if they were trusted.
                @{ file = 'garbage'; env = $commentEnv + @{ SCORE_COMPUTED = 'false'; NO_SCORE_REASON = $sentence }; comments = @($fillers + $old) },
                @{ file = (New-Results 100 0); env = $commentEnv + @{ SCORE_COMPUTED = 'false'; NO_SCORE_REASON = $sentence }; comments = @($old) },
                # The floor did not run, or stopped before it reported: no outputs at all.
                @{ file = (New-Results 100 0); env = $commentEnv; comments = @($old) },
                @{ file = (New-Results 100 0); env = $commentEnv + @{ SCORE_COMPUTED = 'TRUE' }; comments = @($old) },
                @{ file = (New-Results 100 0); env = $commentEnv + @{ SCORE_COMPUTED = ''; NO_SCORE_REASON = "  `n " }; comments = @($old) })
            $runs = Invoke-StepScript 'Post score summary on PR' $cases
            for ($i = 0; $i -lt $cases.Count; $i++) {
                $because = "case $i"
                $runs[$i].thrown | Should -BeNullOrEmpty -Because $because
                @($runs[$i].created).Count | Should -Be 0 -Because $because
                @($runs[$i].updated).Count | Should -Be 1 -Because $because
                $runs[$i].updated[0].comment_id | Should -Be 900 -Because $because
                $said = if ($i -lt 2) { $sentence } else { 'The score floor step did not report a result.' }
                $runs[$i].updated[0].body | Should -BeExactly (@(
                        "## $fail Accessibility score: not computed",
                        '',
                        '```text',
                        $said,
                        '```',
                        '',
                        'No score was computed in [this run](https://github.example/o/r/actions/runs/42), so its check is red. Any score this comment showed before is out of date.',
                        '',
                        $marker) -join "`n") -Because $because
            }
        }
        It 'no score creates no comment where the workflow has none' {
            if (Skip-WithoutNode) { return }
            $cases = @(
                @{ env = $commentEnv + @{ SCORE_COMPUTED = 'false'; NO_SCORE_REASON = 'a sentence' }; comments = @() },
                @{ env = $commentEnv + @{ SCORE_COMPUTED = 'false'; NO_SCORE_REASON = 'a sentence' }; comments = $fillers },
                @{ env = $commentEnv; comments = $fillers })
            $runs = Invoke-StepScript 'Post score summary on PR' $cases
            foreach ($run in $runs) {
                $run.thrown | Should -BeNullOrEmpty
                @($run.created).Count | Should -Be 0
                @($run.updated).Count | Should -Be 0
                @($run.info) | Should -Contain 'No score was computed and this pull request has no score comment; none is created.'
            }
        }
        It 'the floor''s sentence reaches the comment as data: one fenced line with no backtick, 500 characters at most' {
            if (Skip-WithoutNode) { return }
            $tick = [string][char]96
            $old = New-Comment 900 'github-actions[bot]' 'Bot' "## $pass Accessibility score: 100.0 / 100 (A+)"
            $hostile = "a11y-results.json could not be read as JSON (Unexpected token $tick, `"$tick$tick$tick`r`n$tick$tick$tick`n@owner <!-- x -->`t[x](http://example.invalid)$([char]0x2028)$([char]0x1b)[31m " + ('z' * 600)
            $pair = ('y' * 499) + [char]::ConvertFromUtf32(0x1F600) + 'tail'
            $cases = @(
                @{ env = $commentEnv + @{ SCORE_COMPUTED = 'false'; NO_SCORE_REASON = $hostile }; comments = @($old) },
                @{ env = $commentEnv + @{ SCORE_COMPUTED = 'false'; NO_SCORE_REASON = $pair }; comments = @($old) })
            $runs = Invoke-StepScript 'Post score summary on PR' $cases
            foreach ($run in $runs) {
                $run.thrown | Should -BeNullOrEmpty
                @($run.updated).Count | Should -Be 1
                $lines = $run.updated[0].body -split "`n"
                $lines.Count | Should -Be 9 -Because 'the sentence adds no line to the body'
                $lines[2] | Should -BeExactly '```text'
                $lines[4] | Should -BeExactly '```'
                $lines[3] | Should -Not -Match $tick
                $lines[3] | Should -Not -Match ('[\x00-\x1f\x7f-\x9f' + [char]0x2028 + [char]0x2029 + ']')
                [Globalization.StringInfo]::new($lines[3]).LengthInTextElements | Should -BeLessOrEqual 500
                @($lines | Where-Object { $_ -match "^\s*$tick$tick$tick" }).Count | Should -Be 2
                $lines[8] | Should -BeExactly $marker
            }
            $runs[0].updated[0].body -split "`n" | Select-Object -Index 3 | Should -MatchExactly "^a11y-results\.json could not be read as JSON \(Unexpected token ', `"''' ''' @owner <!-- x --> \[x\]\(http://example\.invalid\) \[31m z+$"
            # A cut at 500 never leaves half of a character.
            ($runs[1].updated[0].body -split "`n")[3] | Should -BeExactly (('y' * 499) + [char]::ConvertFromUtf32(0x1F600))
        }
        It 'takes only the workflow''s own comment: not another bot''s that quotes the marker, not a person''s under the heading, and a comment with no author or no text does not stop it' {
            if (Skip-WithoutNode) { return }
            $others = @(
                (New-Comment 1 'codoki-pr-intelligence[bot]' 'Bot' "A review that quotes the workflow: const marker = '$marker';"),
                (New-Comment 2 'codoki-pr-intelligence[bot]' 'Bot' "## $pass Accessibility score: 100.0 / 100 (A+)`n`n$marker"),
                (New-Comment 3 'someone' 'User' "## $pass Accessibility score: 100.0 / 100 (A+)`n`n$marker"),
                @{ id = 4; user = $null; body = "## $fail Accessibility score: not computed`n`n$marker" },
                @{ id = 5; user = @{ login = 'github-actions[bot]'; type = 'Bot' }; body = $null },
                @{ id = 6; user = @{ login = 'github-actions[bot]'; type = 'Bot' } },
                (New-Comment 7 'github-actions[bot]' 'Bot' 'Another workflow''s comment.'))
            $own = New-Comment 900 'github-actions[bot]' 'Bot' "## $fail Accessibility score: not computed`n`n$marker"
            $cases = @(
                @{ env = $commentEnv + @{ SCORE_COMPUTED = 'false'; NO_SCORE_REASON = 'a sentence' }; comments = $others },
                @{ file = (New-Results 100 0); env = $commentEnv + @{ SCORE_COMPUTED = 'true' }; comments = $others },
                @{ file = (New-Results 100 0); env = $commentEnv + @{ SCORE_COMPUTED = 'true' }; comments = @($others + $own) })
            $runs = Invoke-StepScript 'Post score summary on PR' $cases
            foreach ($run in $runs) { $run.thrown | Should -BeNullOrEmpty }
            @($runs[0].created).Count | Should -Be 0
            @($runs[0].updated).Count | Should -Be 0
            @($runs[1].created).Count | Should -Be 1
            @($runs[1].updated).Count | Should -Be 0
            @($runs[2].created).Count | Should -Be 0
            @($runs[2].updated).Count | Should -Be 1
            $runs[2].updated[0].comment_id | Should -Be 900
        }
    }
}

Describe 'nightly.yml pool switch' {
    It 'routes the Windows stress job home on home and home-only, and restores the GitHub cache everywhere else' {
        $nightly.Contains("runs-on: `${{ (vars.WINDOWS_RUNNER_MODE == 'home' || vars.WINDOWS_RUNNER_MODE == 'home-only') && 'slate-win-app' || 'windows-latest' }}") | Should -BeTrue
        $nightly.Contains("cache: `${{ (vars.WINDOWS_RUNNER_MODE != 'home' && vars.WINDOWS_RUNNER_MODE != 'home-only') && 'true' || 'false' }}") | Should -BeTrue
    }
}

Describe 'windows-ci-pilot.yml home candidate' {
    It 'offers home and routes its three jobs to the lane labels' {
        $pilot | Should -Match 'options: \[hosted, namespace-8x16, namespace-4x8, home\]'
        ([regex]::Matches($pilot, "inputs\.runner == 'home' && 'slate-win-app'")).Count | Should -Be 1
        ([regex]::Matches($pilot, "inputs\.runner == 'home' && 'slate-win-model'")).Count | Should -Be 1
        ([regex]::Matches($pilot, "inputs\.runner == 'home' && 'slate-win-shell'")).Count | Should -Be 2
    }
    It 'records isolation evidence on home' {
        $pilot | Should -Match 'Isolation evidence'
        $pilot | Should -Match '10\.77\.0\.1'
        $pilot | Should -Match 'github\.com'
    }
    It 'times a home build out before the host reclaims the app-lane VM, and gives every other candidate 180 minutes' {
        # Comment lines go first: YAML ignores their indentation, and an outdented one would end the job's block early.
        $code = $pilot -replace '(?m)^[ \t]*#[^\n]*\n', ''
        $block = Get-JobBlock $code 'build-app'
        # The build job's own limit line, whole: a comment, a step's line or another job's line does not count.
        $limit = [regex]::Match($block, '(?m)^    timeout-minutes: \$\{\{ (?<predicate>.+) && (?<home>\d+) \|\| (?<other>\d+) \}\}[ \t]*\r?$')
        $limit.Success | Should -BeTrue -Because 'the build job''s limit depends on the candidate'
        $limit.Groups['predicate'].Value | Should -BeExactly "inputs.runner == 'home'"
        # The job's own runs-on line, whole: only the home predicate picks the home label, so the limit and the runner cannot disagree.
        $block | Should -MatchExactly (Get-JobLine "runs-on: `${{ $($limit.Groups['predicate'].Value) && 'slate-win-app' || inputs.runner == 'namespace-4x8' && 'nscloud-windows-2022-amd64-4x8' || inputs.runner == 'namespace-8x16' && 'nscloud-windows-2022-amd64-8x16' || 'windows-latest' }}")
        # Every timeout-minutes key, quoted or not, a step's included, and its value without a trailing comment.
        $key = '(?m)^[ \t]*(?:-[ \t]+)?(?:timeout-minutes|"timeout-minutes"|''timeout-minutes'')[ \t]*:[ \t]*(?<value>.*?)(?:[ \t]+#.*)?\r?$'
        ([regex]::Matches($block, $key)).Count | Should -Be 1 -Because 'no step of the build job has a limit of its own that stops the app tests first'
        # Only the build job's limit is an expression. Every other limit is a number, and its value is that job's own.
        @([regex]::Matches($code, $key) | Where-Object { $_.Groups['value'].Value.Contains('${{') }).Count | Should -Be 1 -Because 'no other job or step takes an expression-valued limit, a copy of the build job''s included'
        $cap = (Get-Content -Raw (Join-Path $PSScriptRoot '..' 'config.json') | ConvertFrom-Json).Lanes.app.MaxMinutes
        [int]$limit.Groups['home'].Value | Should -BeLessOrEqual ([int]$cap) -Because 'a home limit stays inside its lane''s cap; the margin fact holds it to the rule in full: the pickup deadline plus the limit is at most the cap plus the grace (docs/runbooks/self-hosted-windows-runner.md, "Time caps")'
        [int]$limit.Groups['home'].Value | Should -Be 100 -Because 'home keeps its limit; the host''s clock is #2134'
        # A hosted build spent about 44 minutes before its app tests, and they ran 75 minutes before 120 cancelled them
        # (run 48371539603, attempt 2). GitHub-hosted jobs stop at 360.
        [int]$limit.Groups['other'].Value | Should -Be 180
    }
}

Describe 'home limits against the host''s clock (#2134)' {
    # The host starts a VM's clock at provisioning and forces the VM off at its lane's MaxMinutes plus the grace. A
    # job's own clock starts at its pickup, so GitHub times a home job out first only when the latest pickup plus the
    # job's timeout-minutes is at most MaxMinutes plus the grace. Every number here is the host's own: config.json
    # as the loop loads it, the grace from the module, and each routed workflow's limits.
    BeforeAll {
        $script:hostModule = Join-Path $PSScriptRoot '..' 'SlateCiHost.psm1'
        Import-Module $hostModule -Force
        $script:hostConfig = Get-CiHostConfig -Path (Join-Path $PSScriptRoot '..' 'config.json')
        $script:hostAst = [System.Management.Automation.Language.Parser]::ParseFile($hostModule, [ref]$null, [ref]$null)
    }
    It 'gives every routed job on a home label its timeout-minutes after the latest pickup, inside its lane''s MaxMinutes plus the grace' {
        # The grace: Test-VmExpired's GraceMinutes default, which no call of it overrides.
        $expired = $hostAst.Find({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq 'Test-VmExpired' }, $true)
        $expired | Should -Not -BeNullOrEmpty
        $graceParameter = @($expired.Body.ParamBlock.Parameters | Where-Object { $_.Name.VariablePath.UserPath -eq 'GraceMinutes' })
        $graceParameter.Count | Should -Be 1
        $grace = [int]$graceParameter[0].DefaultValue.Value
        $calls = @($hostAst.FindAll({ param($n) $n -is [System.Management.Automation.Language.CommandAst] -and $n.GetCommandName() -eq 'Test-VmExpired' }, $true))
        $calls.Count | Should -BeGreaterThan 0
        foreach ($call in $calls) { $call.Extent.Text | Should -Not -Match '-GraceMinutes' -Because 'the loop forces a VM off at the default grace' }
        # The latest pickup, in whole minutes: the unclaimed wait's bound (the heartbeat timeout, three unclaimed
        # timeouts from the handoff, and the once-a-minute claim check), or the pickup deadline when it is shorter.
        $pickup = [int][math]::Ceiling(([int]$hostConfig.HeartbeatTimeoutSeconds + 3 * [int]$hostConfig.UnclaimedTimeoutSeconds + 60) / 60)
        if ($hostConfig.Contains('PickupDeadlineMinutes')) { $pickup = [math]::Min($pickup, [int]$hostConfig.PickupDeadlineMinutes) }
        $found = @()
        $over = @()
        $unread = @()
        foreach ($path in @($hostConfig.RoutedWorkflows)) {
            # Comment lines go first, as in the pilot's limit fact: an outdented one would end a job's block early.
            $code = (Get-Content -Raw (Join-Path $PSScriptRoot '..' '..' '..' $path)) -replace '(?m)^[ \t]*#[^\n]*\n', ''
            $jobsKey = [regex]::Match($code, '(?m)^jobs:[ \t]*\r?$')
            $jobsKey.Success | Should -BeTrue -Because "$path has its jobs"
            $jobs = $code.Substring($jobsKey.Index)
            foreach ($key in [regex]::Matches($jobs, '(?m)^  (?<job>[A-Za-z0-9_-]+):[ \t]*\r?$')) {
                $job = $key.Groups['job'].Value
                $block = Get-JobBlock $jobs $job
                $runsOn = [regex]::Match($block, '(?m)^    runs-on: (?<value>.+?)[ \t]*\r?$')
                $label = $null
                if ($runsOn.Success) { $label = [regex]::Match($runsOn.Groups['value'].Value, 'slate-win-(?<lane>[a-z]+)') }
                if ($null -eq $label -or -not $label.Success) {
                    # A home label the scan cannot tie to the job's single-line runs-on (a block-form runs-on, or a
                    # label anywhere else in the job) would be a home job whose margin goes unread.
                    if ($block.Contains('slate-win-')) { $unread += "$path job ${job}: names slate-win- outside a single-line runs-on" }
                    continue
                }
                $lane = $label.Groups['lane'].Value
                $hostConfig.Lanes.Contains($lane) | Should -BeTrue -Because "$path job $job names the home lane $lane"
                # The predicate that picks the home label, for a limit that depends on it.
                $homePick = [regex]::Match($runsOn.Groups['value'].Value, '^\$\{\{ (?<predicate>.+?) && ''slate-win-[a-z]+'' \|\| ')
                # GitHub's own limit for a job without one.
                $minutes = 360
                $limit = [regex]::Match($block, '(?m)^    timeout-minutes: (?<value>.+?)[ \t]*\r?$')
                if ($limit.Success) {
                    $value = $limit.Groups['value'].Value
                    $homeLimit = [regex]::Match($value, '^\$\{\{ (?<predicate>.+) && (?<home>\d+) \|\| \d+ \}\}$')
                    if ($value -match '^\d+$') { $minutes = [int]$value }
                    elseif ($homeLimit.Success -and $homePick.Success -and $homeLimit.Groups['predicate'].Value -ceq $homePick.Groups['predicate'].Value) {
                        $minutes = [int]$homeLimit.Groups['home'].Value
                    } else {
                        $unread += "$path job ${job}: timeout-minutes '$value' is neither a number nor chosen by the predicate that picks its home label"
                        continue
                    }
                }
                $cap = [int]$hostConfig.Lanes[$lane].MaxMinutes
                $found += "$path $job"
                if ($pickup + $minutes -gt $cap + $grace) {
                    $over += "$path job $job (lane $lane): $pickup + $minutes = $($pickup + $minutes) > $cap + $grace"
                }
            }
        }
        ($unread -join '; ') | Should -BeNullOrEmpty -Because 'every home job''s runs-on and limit are read, none skipped'
        foreach ($expected in '.github/workflows/windows.yml rust-tests', '.github/workflows/windows.yml windows', '.github/workflows/windows.yml windows-model-shard',
            '.github/workflows/windows.yml flaui', '.github/workflows/nightly.yml windows-full-stress', '.github/workflows/windows-ci-pilot.yml build-app',
            '.github/workflows/windows-ci-pilot.yml model-shard', '.github/workflows/windows-ci-pilot.yml shell') {
            $found | Should -Contain $expected -Because 'the scan reads every routed job that can run on a home label'
        }
        ($over -join '; ') | Should -BeNullOrEmpty -Because "the latest pickup is $pickup min and the grace $grace min, and GitHub must time a home job out before the host forces its VM off"
    }
}

Describe 'windows-ci-pilot.yml app and model filters' {
    It 'leaves the benchmark facts out of the app tests as the lane does, and keeps the model shard on the model facts alone' {
        # Comment lines go first, as in the limit fact: a commented filter does not count, and an outdented comment does not end a block.
        $code = $pilot -replace '(?m)^[ \t]*#[^\n]*\n', ''
        # Inside run: >- every line at ten spaces or more is part of the folded command, a # line too. A # there can start
        # a pwsh comment (a # line, a trailing # or a <# block) that hides the rest of the command, the filter included, so
        # no line of the two steps at ten spaces or more holds a #. This copy keeps those lines. It drops only the comment
        # lines a ten-space run block cannot hold, so an outdented comment still does not end a block.
        $live = $pilot -replace '(?m)^ {0,9}#[^\n]*\n', ''
        $appName = Get-Lines @('      - name: App tests')
        $modelName = Get-Lines @('      - name: Execute all three model facts over this complete global-ordinal partition')
        # The build job's one App tests step, found by its whole name line.
        $app = @(Get-Steps (Get-JobBlock $code 'build-app') | Where-Object { $_ -cmatch $appName })
        $app.Count | Should -Be 1 -Because 'the build job has one App tests step'
        # One filter in the step, on a whole line of its own: windows.yml's app job filter (#1674, plan 44 WB-7).
        ([regex]::Matches($app[0], '--filter\b')).Count | Should -Be 1 -Because 'the step passes one filter, and that filter decides what runs'
        $app[0] | Should -MatchExactly (Get-Lines @('          --filter "FullyQualifiedName!~ConnectionsLeafTests.TheModelOf&kind!=benchmark"')) -Because 'facts tagged kind=benchmark stay out of every gate (#1323)'
        $appLive = @(Get-Steps (Get-JobBlock $live 'build-app') | Where-Object { $_ -cmatch $appName })
        $appLive.Count | Should -Be 1 -Because 'the build job has one App tests step'
        $appLive[0] | Should -Not -Match '(?m)^ {10,}[^\n]*#' -Because 'pwsh would read the rest of the folded command as a comment, the filter included'
        # The whole step, every key and every line of its run block: a second command, another target, another argument,
        # another scalar form or another key would change what runs. Trailing spaces fold to spaces and do not count.
        (($app[0] -split '\r?\n' | ForEach-Object { $_.TrimEnd() }) -join "`n").TrimEnd() | Should -BeExactly (@(
                '      - name: App tests'
                '        run: >-'
                '          dotnet test apps/slate-windows/tests/SlateWindows.Tests/SlateWindows.Tests.csproj'
                '          --configuration Release --no-build'
                '          --filter "FullyQualifiedName!~ConnectionsLeafTests.TheModelOf&kind!=benchmark"'
                '          --logger "trx;LogFileName=app.trx"'
                '          --results-directory "${{ runner.temp }}\windows-pilot\app"'
                '          --blame-hang-timeout 10m --blame-hang-dump-type mini'
            ) -join "`n") -Because 'the step runs one dotnet test over the test project, with these arguments and nothing else'
        # The model shard runs the model facts alone, and its filter does not take the benchmark term.
        $model = @(Get-Steps (Get-JobBlock $code 'model-shard') | Where-Object { $_ -cmatch $modelName })
        $model.Count | Should -Be 1 -Because 'each model shard has one step that runs the model facts'
        ([regex]::Matches($model[0], '--filter\b')).Count | Should -Be 1 -Because 'the step passes one filter, and that filter decides what runs'
        $model[0] | Should -MatchExactly (Get-Lines @('          --filter "FullyQualifiedName~ConnectionsLeafTests.TheModelOf"')) -Because 'the model shard runs the three model facts and nothing else'
        $modelLive = @(Get-Steps (Get-JobBlock $live 'model-shard') | Where-Object { $_ -cmatch $modelName })
        $modelLive.Count | Should -Be 1 -Because 'each model shard has one step that runs the model facts'
        $modelLive[0] | Should -Not -Match '(?m)^ {10,}[^\n]*#' -Because 'pwsh would read the rest of the folded command as a comment, the filter included'
        (($model[0] -split '\r?\n' | ForEach-Object { $_.TrimEnd() }) -join "`n").TrimEnd() | Should -BeExactly (@(
                '      - name: Execute all three model facts over this complete global-ordinal partition'
                '        run: >-'
                '          dotnet test'
                '          apps/slate-windows/tests/SlateWindows.Tests/bin/Release/net10.0-windows/SlateWindows.Tests.dll'
                '          --filter "FullyQualifiedName~ConnectionsLeafTests.TheModelOf"'
                '          --logger "trx;LogFileName=model.trx"'
                '          --results-directory "${{ runner.temp }}\windows-pilot\model-diagnostics"'
                '          --blame-hang-timeout ${{ (inputs.runner || ''hosted'') == ''hosted'' && ''70m'' || ''45m'' }}'
                '          --blame-hang-dump-type mini'
                '        env:'
                '          SLATE_MODEL_SHARD_INDEX: ''${{ matrix.shard }}'''
                '          SLATE_MODEL_SHARD_COUNT: ''2'''
                '          SLATE_MODEL_REPORT_DIR: ''${{ runner.temp }}\windows-pilot\model-coverage'''
                '          SLATE_MODEL_ONLY: '''''
            ) -join "`n") -Because 'the shard runs one dotnet test over the built test assembly, with these arguments and its shard environment'
    }
}

Describe 'windows-runner-tests.yml Pester pin' {
    It 'installs and imports one pinned Pester 5 before the suite runs' {
        $lane | Should -Match 'Install-Module Pester -RequiredVersion 5\.\d+\.\d+ '
        $lane | Should -Not -Match 'Install-Module Pester -MinimumVersion'
        $import = $lane.IndexOf('Import-Module Pester -RequiredVersion ')
        $import | Should -BeGreaterThan -1
        $import | Should -BeLessThan $lane.IndexOf('./ci/windows-runner/tests/Invoke-Tests.ps1')
        # One version throughout: the install, its presence check and the import.
        $pins = @([regex]::Matches($lane, "(?:-RequiredVersion |\[version\]')(\d+\.\d+\.\d+)") | ForEach-Object { $_.Groups[1].Value })
        $pins.Count | Should -BeGreaterOrEqual 3
        @($pins | Select-Object -Unique) | Should -Be @('5.9.1')
    }
    It 'Invoke-Tests.ps1 keeps the Pester 5 a caller imported, and otherwise loads the newest from 5.5.0' {
        $runner = Get-Content -Raw (Join-Path $PSScriptRoot 'Invoke-Tests.ps1')
        $runner | Should -Match ([regex]::Escape('Import-Module Pester -MinimumVersion 5.5.0 -Force'))
        $runner | Should -Match ([regex]::Escape("if (-not (Get-Module Pester | Where-Object { `$_.Version -ge [version]'5.5.0' }))"))
    }
}

Describe 'windows-runner-tests.yml path filters' {
    # The lane keeps one path list, on.push.paths, and lane-changes.yml reads it for pull requests (#1565).
    It 'runs these guards when a routed workflow changes, on pull requests and on main' {
        # rust.yml is read by the rust lint fact: a change to its clippy line must run these guards too.
        foreach ($routed in @('windows.yml', 'nightly.yml', 'windows-ci-pilot.yml', 'branch-cleanup.yml', 'pr-gate.yml', 'a11y-check.yml', 'rust.yml')) {
            ([regex]::Matches($lane, [regex]::Escape("- '.github/workflows/$routed'"))).Count | Should -Be 1 -Because "$routed must be in the lane's path list"
        }
    }
    It 'runs the branch-cleanup behaviour test when its script changes, on pull requests and on main' {
        ([regex]::Matches($lane, (Get-Lines @("      - 'ci/branch-cleanup/**'")))).Count | Should -Be 1
    }
    It 'runs the Dependabot guard when its config changes, on pull requests and on main' {
        ([regex]::Matches($lane, (Get-Lines @("      - '.github/dependabot.yml'")))).Count | Should -Be 1
    }
    It 'runs the lane decision''s guards and the script''s tests when a lane, lane-changes.yml or the script changes' {
        $paths = @('a11y-check', 'audit', 'license-headers', 'mac-runner-tests', 'rust', 'swift-tests', 'wasm', 'windows-golden', 'windows-runner-tests', 'windows', 'lane-changes' |
                ForEach-Object { ".github/workflows/$_.yml" }) + @('scripts/lane_changes.py', 'scripts/tests/test_lane_changes.py')
        foreach ($path in $paths) {
            ([regex]::Matches($lane, (Get-Lines @("      - '$path'")))).Count | Should -Be 1 -Because "$path must be in the lane's path list"
        }
        $step = [regex]::Match($lane, "(?s)- name: Run the lane decision's tests.*?(?=\n      - name:|\z)").Value
        $step | Should -Not -BeNullOrEmpty
        $step | Should -Match '(?m)^        if: \$\{\{ !cancelled\(\) \}\}[ \t]*\r?$' -Because 'one red suite cannot hide another'
        $step | Should -Match (Get-Lines @('        run: python -I -m unittest discover -v -s scripts/tests -p test_lane_changes.py'))
    }
    It 'runs Golden.Tests.ps1 when a file it joins to the repository root by name changes, on pull requests and on main' {
        # A file the golden facts read that the list leaves out would turn them red only on a later, unrelated pull
        # request. The scan sees a Join-Path of $repoRoot and literal names, with or without -Path and -ChildPath in that
        # order, and allows one other form: a listed path the facts walk. A read written any other way is not seen. The
        # probe generator and git read windows.yml, which the list names.
        $onPush = [regex]::Match($lane, '(?ms)^  push:\r?\n.*?^    paths:\r?\n(?<list>(?:      [^\n]*\n)+)').Groups['list'].Value
        $listed = @([regex]::Matches($onPush, "(?m)^      - '([^']+)'") | ForEach-Object { $_.Groups[1].Value })
        $listed | Should -Contain 'ci/windows-runner/**'
        $listed | Should -Contain '.github/workflows/windows.yml'
        # GitHub's filter rules for the syntax the lists use: * inside a folder, ** across folders, **/ for no folder or
        # more, and a later !pattern that excludes, the last match deciding.
        function Test-Covered([string]$Path, [string[]]$Patterns) {
            $decision = $false
            foreach ($pattern in $Patterns) {
                $negated = $pattern.StartsWith('!')
                $body = if ($negated) { $pattern.Substring(1) } else { $pattern }
                $regex = '^' + ([regex]::Escape($body) -replace '\\\*\\\*/', '(?:.*/)?' -replace '\\\*\\\*', '.*' -replace '\\\*', '[^/]*') + '$'
                if ($Path -cmatch $regex) { $decision = -not $negated }
            }
            return $decision
        }
        Test-Covered 'global.json' @('**/global.json') | Should -BeTrue
        Test-Covered 'ci/windows-runner/golden/build-golden.ps1' @('ci/windows-runner/**') | Should -BeTrue
        Test-Covered 'ci/windows-runner.ps1' @('ci/windows-runner/**') | Should -BeFalse
        Test-Covered 'rust-toolchain.toml' @('rust-toolchain.toml', '!rust-toolchain.toml') | Should -BeFalse
        $ast = [System.Management.Automation.Language.Parser]::ParseFile((Join-Path $PSScriptRoot 'Golden.Tests.ps1'), [ref]$null, [ref]$null)
        $reads = @($ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.CommandAst] -and $n.GetCommandName() -eq 'Join-Path' }, $true))
        $named = @()
        foreach ($read in $reads) {
            # Join-Path -Path $repoRoot -ChildPath 'x' reads as Join-Path $repoRoot 'x'.
            $elements = @($read.CommandElements | Select-Object -Skip 1 | Where-Object {
                    -not ($_ -is [System.Management.Automation.Language.CommandParameterAst] -and -not $_.Argument -and
                        $_.ParameterName -in 'Path', 'ChildPath', 'AdditionalChildPath') })
            if ($elements.Count -lt 2 -or $elements[0] -isnot [System.Management.Automation.Language.VariableExpressionAst] -or
                ($elements[0].VariablePath.UserPath -replace '^script:', '') -ne 'repoRoot') { continue }
            $parts = @($elements | Select-Object -Skip 1)
            if (@($parts | Where-Object { $_ -isnot [System.Management.Automation.Language.StringConstantExpressionAst] }).Count -eq 0) {
                $named += @($parts | ForEach-Object { $_.Value }) -join '/'
            }
            else {
                $read.Extent.Text | Should -BeExactly 'Join-Path $repoRoot $path' -Because 'a read the scan cannot name must be a listed path the facts walk'
            }
        }
        foreach ($path in 'rust-toolchain.toml', 'apps/slate-windows/uniffi-bindgen-cs.version', 'scripts/windows/wer-dumps.ps1',
            'docs/runbooks/self-hosted-windows-runner.md') {
            $named | Should -Contain $path -Because 'the scan sees each read it guards'
        }
        foreach ($path in @($named | Sort-Object -Unique)) {
            Test-Covered $path $listed | Should -BeTrue -Because "Golden.Tests.ps1 reads $path, so a change to it must run these facts"
        }
    }
    It 'runs the router''s Python tests even when Pester failed' {
        $lane | Should -Match ([regex]::Escape('python -I -m unittest discover -v -s ci/windows-runner/route/tests -t ci/windows-runner/route'))
        # The step runs to the next step or the end of the file.
        $step = [regex]::Match($lane, "(?s)- name: Run the router's tests.*?(?=\n      - name:|\z)").Value
        $step | Should -Not -BeNullOrEmpty
        $step | Should -Match '(?m)^        if: \$\{\{ !cancelled\(\) \}\}[ \t]*\r?$'
    }
}

Describe 'branch-cleanup.yml' {
    # The workflow owns when the script runs, with which token, and DELETE; what the script does with them
    # is BranchCleanup.Tests.ps1. (One BeforeAll: Pester 5 keeps only the last of several in a block.)
    BeforeAll {
        $script:cleanup = Get-Content -Raw (Join-Path $wf 'branch-cleanup.yml')
        $script:report = Get-JobBlock $cleanup 'report'
    }
    It 'reports weekly and deletes only on an explicit dispatch with the delete input' {
        $cleanup | Should -Match (Get-Lines @('  schedule:', "    - cron: '0 6 * * 1'", '  workflow_dispatch:', '    inputs:', '      delete:'))
        $cleanup | Should -Match (Get-Lines @('        type: boolean', '        default: false'))
        $cleanup | Should -Match (Get-Lines @('permissions:', '  contents: write', '  pull-requests: read'))
        # DELETE is 'true' only for a dispatch with the input set: this one live definition, at job level beside
        # the token and the repository, and no other. A second one in any form (a step's env, a quoted
        # "DELETE": key, DELETE=) would override it and could let the schedule delete, so the only live
        # (non-comment) line of the workflow that names DELETE at all is that job-level line.
        $line = '      DELETE: ${{ github.event_name == ''workflow_dispatch'' && inputs.delete && ''true'' || ''false'' }}'
        $report | Should -Match (Get-Lines @('    env:', '      GH_TOKEN: ${{ github.token }}', '      REPO: ${{ github.repository }}', $line))
        $live = @([regex]::Matches($cleanup, '(?m)^(?![ \t]*#)[^\r\n]*\bDELETE\b[^\r\n]*') | ForEach-Object { $_.Value.TrimEnd("`r") })
        $live.Count | Should -Be 1 -Because "only the job-level env line may name DELETE; found: $($live -join ' | ')"
        $live[0] | Should -BeExactly $line
    }
    It 'checks out only the script, with the pinned checkout and no persisted token, and runs it as its one command' {
        # The same checkout pin as the other workflows (this lane's).
        $pin = [regex]::Match($lane, 'uses: actions/checkout@[0-9a-f]{40}  # v\d+(?:\.\d+)*').Value
        $pin | Should -Not -BeNullOrEmpty
        $steps = Get-Steps $report
        $steps.Count | Should -Be 2
        $steps[0] | Should -Match (Get-Lines @("        $pin", '        with:', '          sparse-checkout: ci/branch-cleanup', '          persist-credentials: false'))
        $steps[1] | Should -Match (Get-Lines @('        run: bash ci/branch-cleanup/branch-cleanup.sh'))
        ([regex]::Matches($cleanup, '(?m)^[ \t]*(?:- )?run:')).Count | Should -Be 1
    }
}

Describe 'pr-gate.yml' {
    # main's ruleset requires this job's check with "branches must be up to date before merging" (#1565), so
    # every PR is re-tested on the current main before it merges. Until the owner adds the lanes' checks to
    # the ruleset (each lane now reports on every pull request: 'lane change detection' below), it is the only
    # required check. This job must report on EVERY pull request to main, and must not be skippable.
    BeforeAll {
        $script:gate = Get-Content -Raw (Join-Path $wf 'pr-gate.yml')
    }
    It 'runs on every pull request to main, with no path, branch or type filter' {
        $gate | Should -Match (Get-Lines @('on:', '  pull_request:', '    branches: [main]'))
        $gate | Should -Not -Match '(?m)^[ \t]*(paths|paths-ignore|branches-ignore|types):'
    }
    It 'reports one unconditional check named "pr gate", with no permissions, secrets or checkout' {
        $gate | Should -Match (Get-Lines @('permissions: {}'))
        ([regex]::Matches($gate, '(?m)^    name: ')).Count | Should -Be 1
        $gate | Should -Match (Get-Lines @('    name: pr gate'))
        $gate | Should -Not -Match '(?m)^[ \t]*(?:- )?if:'
        $gate | Should -Not -Match 'secrets\.'
        $gate | Should -Not -Match 'actions/checkout'
    }
}

Describe 'license-headers.yml' {
    # #1959: the header script's own tests run in the lane that runs its check, before the check, and a change to
    # the tests starts the lane. windows-runner-tests.yml lists license-headers.yml, so a change to it runs these.
    BeforeAll {
        $script:headers = Get-Content -Raw (Join-Path $wf 'license-headers.yml')
        $script:headerSteps = Get-Steps (Get-JobBlock $headers 'check')
        function Get-HeaderStep([string]$Name) {
            @($headerSteps | Where-Object { $_ -match ('(?m)\A      - name: ' + [regex]::Escape($Name) + '[ \t]*\r?$') })
        }
    }
    It 'runs the header script''s tests before the check, as only their name and command' {
        $name = 'Test the header script'
        $step = @(Get-HeaderStep $name)
        $step.Count | Should -Be 1 -Because "the check job has one step named $name"
        # Its own lines, comments and blank lines aside: no if:, continue-on-error:, shell: or env: of its own.
        $own = @($step[0] -split '\r?\n' | Where-Object { $_ -match '\S' -and $_ -notmatch '^[ \t]*#' } | ForEach-Object { $_.TrimEnd() })
        $own | Should -BeExactly @("      - name: $name", '        run: python3 -I -m unittest discover -v -s scripts/tests -p test_apply_license_header.py') -Because 'nothing may skip or soften the tests'
        $check = @(Get-HeaderStep 'Run check')
        $check.Count | Should -Be 1 -Because 'the check job has one step named Run check'
        [array]::IndexOf($headerSteps, $step[0]) | Should -BeLessThan ([array]::IndexOf($headerSteps, $check[0])) -Because 'a broken fixer fails before the check reads the tree'
        (Get-JobBlock $headers 'check') | Should -Not -Match '(?m)^    (continue-on-error|defaults):' -Because 'a failed test must fail the job'
        $headers | Should -Not -Match '(?m)^defaults:' -Because 'a workflow-wide default shell could swallow a failed test'
    }
    It 'starts the lane when the header script or its tests change' {
        $onPush = [regex]::Match($headers, '(?ms)^  push:\r?\n.*?^    paths:\r?\n(?<list>(?:      [^\n]*\n)+)').Groups['list'].Value
        $paths = @([regex]::Matches($onPush, "(?m)^      - '([^']+)'") | ForEach-Object { $_.Groups[1].Value })
        foreach ($path in 'scripts/apply-license-header.py', 'scripts/tests/test_apply_license_header.py') {
            $paths | Should -Contain $path -Because "a change to $path runs the header script's tests"
        }
    }
}

Describe 'wasm.yml' {
    # #2155: one job proves slate-core still compiles for wasm32-unknown-unknown, its C included, with the image's own
    # clang through ci/wasm32/cc.sh and the repository's toolchain; the only download it adds is that toolchain's
    # wasm32 target. It proves the build, not a run in a browser. windows-runner-tests.yml lists wasm.yml, so a
    # change to it runs these.
    BeforeAll {
        $script:wasm = Get-Content -Raw (Join-Path $wf 'wasm.yml')
        $script:wasmCheck = Get-JobBlock $wasm 'check'
        $script:wasmSteps = Get-Steps $wasmCheck
        function Get-WasmStep([string]$Name) {
            @($wasmSteps | Where-Object { $_ -match ('(?m)\A      - name: ' + [regex]::Escape($Name) + '[ \t]*\r?$') })
        }
        # A step's lines without blanks and comments, so nothing can soften it (an if:, a continue-on-error:, an env:).
        function Get-WasmOwnLines([string]$Step) {
            @($Step -split '\r?\n' | Where-Object { $_ -match '\S' -and $_ -notmatch '^[ \t]*#' } | ForEach-Object { $_.TrimEnd() })
        }
    }
    It 'starts the lane on a change under crates/, Cargo.toml or Cargo.lock, and on its cargo config, toolchain, helper and workflow' {
        $onPush = [regex]::Match($wasm, '(?ms)^  push:\r?\n.*?^    paths:\r?\n(?<list>(?:      [^\n]*\n)+)').Groups['list'].Value
        $paths = @([regex]::Matches($onPush, "(?m)^      - '([^']+)'") | ForEach-Object { $_.Groups[1].Value })
        $paths | Should -BeExactly @('crates/**', 'Cargo.toml', 'Cargo.lock', '.cargo/config.toml', 'rust-toolchain.toml', 'ci/wasm32/**',
            '.github/workflows/wasm.yml')
    }
    It 'has one job besides changes, on the pinned hosted image, with a time limit, a read-only token and no secrets' {
        $at = [regex]::Match($wasm, '(?m)^jobs:[ \t]*\r?$')
        $at.Success | Should -BeTrue
        $ids = @([regex]::Matches($wasm.Substring($at.Index), '(?m)^  ([A-Za-z0-9_-]+):[ \t]*\r?$') | ForEach-Object { $_.Groups[1].Value })
        $ids -join ', ' | Should -BeExactly 'changes, check'
        $wasmCheck | Should -Match (Get-JobLine 'name: cargo check (wasm32-unknown-unknown)')
        # Not ubuntu-latest: the helper names this image's clang-18, and a moving label could change the compiler unseen.
        $wasmCheck | Should -Match (Get-JobLine 'runs-on: ubuntu-24.04')
        $wasmCheck | Should -Match (Get-JobLine 'timeout-minutes: 30')
        $wasmCheck | Should -Match (Get-Lines @('    permissions:', '      contents: read'))
        $wasm | Should -Match (Get-Lines @('permissions:', '  contents: read'))
        $wasm | Should -Not -Match 'secrets\.'
        $wasm | Should -Not -Match 'namespace-profile' -Because 'a hosted runner, no paid cache volume'
    }
    It 'downloads nothing new: the checkout pin the other workflows use, and no cache, toolchain, Python or install action' {
        $checkout = [regex]::Match($lane, 'uses: actions/checkout@[0-9a-f]{40}  # v\d+(?:\.\d+)*').Value
        $checkout | Should -Not -BeNullOrEmpty
        $uses = @([regex]::Matches($wasm, '(?m)^[ \t]*(?:- )?(uses: .*?)[ \t]*\r?$') | ForEach-Object { $_.Groups[1].Value })
        $uses | Should -BeExactly @('uses: ./.github/workflows/lane-changes.yml', $checkout)
    }
    It 'tests the helper, installs the pinned toolchain with the wasm32 target, then checks slate-core with the helper as that target''s C compiler' {
        $names = @($wasmSteps | ForEach-Object { [regex]::Match($_, '(?m)^      - name: (.*?)[ \t]*\r?$').Groups[1].Value })
        $names | Should -BeExactly @('Checkout', 'Test the clang helper', 'Install repository-pinned Rust with the wasm32 target',
            'Show the C compiler', 'cargo check -p slate-core --target wasm32-unknown-unknown')
        Get-WasmOwnLines (Get-WasmStep 'Test the clang helper') | Should -BeExactly @('      - name: Test the clang helper',
            '        run: python3 -I -m unittest discover -v -s ci/wasm32/tests -p test_cc.py') -Because 'a broken helper fails before the check'
        Get-WasmOwnLines (Get-WasmStep 'Install repository-pinned Rust with the wasm32 target') | Should -BeExactly @(
            '      - name: Install repository-pinned Rust with the wasm32 target', '        run: |',
            '          slate_toolchain=$(python3 -c ''import tomllib; print(tomllib.load(open("rust-toolchain.toml", "rb"))["toolchain"]["channel"])'')',
            '          rustup toolchain install "$slate_toolchain" --profile minimal --target wasm32-unknown-unknown')
        Get-WasmOwnLines (Get-WasmStep 'cargo check -p slate-core --target wasm32-unknown-unknown') | Should -BeExactly @(
            '      - name: cargo check -p slate-core --target wasm32-unknown-unknown', '        run: |',
            '          export CC_wasm32_unknown_unknown="$GITHUB_WORKSPACE/ci/wasm32/cc.sh"',
            '          export SLATE_WASM_SWAP_LOG="$RUNNER_TEMP/swaps"',
            '          : > "$SLATE_WASM_SWAP_LOG"',
            '          cargo check -p slate-core --target wasm32-unknown-unknown --locked',
            '          swapped=$(LC_ALL=C sort -u "$SLATE_WASM_SWAP_LOG" | paste -sd '' '' -)',
            '          expected="tree-sitter-c tree-sitter-css tree-sitter-md"',
            '          if [ "$swapped" != "$expected" ]; then',
            '            echo "::error file=ci/wasm32/cc.sh::cc.sh swapped the tree-sitter 0.26 libc stubs of [$swapped], not [$expected]. Its comment names the grammars that compile them and why; change the swap, that comment and this list together."',
            '            exit 1',
            '          fi') -Because 'nothing may skip or soften the check, and the stub swap may neither go dead nor widen unseen'
        foreach ($step in $wasmSteps) {
            $step | Should -Not -Match '(?m)^        (if|continue-on-error):' -Because 'every step runs, and a failure fails the job'
        }
        $wasmCheck | Should -Not -Match '(?m)^    (continue-on-error|defaults):'
    }
}

Describe 'windows-golden.yml' {
    # #1955: build-golden.ps1 checks a built disk with the host module's sealed-disk gathers and quiet settings. Their
    # tests, two Describes of Golden.Tests.ps1, need the Windows registry, so windows-runner-tests.yml's Linux job skips
    # them; this lane runs them, and nothing else, on a Namespace Windows machine. windows-runner-tests.yml lists
    # windows-golden.yml, so a change to it runs these.
    BeforeAll {
        $script:golden = Get-Content -Raw (Join-Path $wf 'windows-golden.yml')
        $script:gather = Get-JobBlock $golden 'gather'
        $script:gatherSteps = Get-Steps $gather
        function Get-GatherStep([string]$Name) {
            @($gatherSteps | Where-Object { $_ -match ('(?m)\A      - name: ' + [regex]::Escape($Name) + '[ \t]*\r?$') })
        }
        # A step's lines without blanks and comments, so nothing can soften it (an if:, a continue-on-error:, an env:).
        function Get-GatherOwnLines([string]$Step) {
            @($Step -split '\r?\n' | Where-Object { $_ -match '\S' -and $_ -notmatch '^[ \t]*#' } | ForEach-Object { $_.TrimEnd() })
        }
        # The tests a Describe of Golden.Tests.ps1 declares: each It once, or once for each case its -ForEach lists.
        function Get-DeclaredTests([string]$Name) {
            $ast = [System.Management.Automation.Language.Parser]::ParseFile((Join-Path $PSScriptRoot 'Golden.Tests.ps1'), [ref]$null, [ref]$null)
            $describe = @($ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.CommandAst] -and $n.GetCommandName() -eq 'Describe' -and
                        $n.CommandElements.Count -gt 1 -and $n.CommandElements[1] -is [System.Management.Automation.Language.StringConstantExpressionAst] -and
                        $n.CommandElements[1].Value -ceq $Name }, $true))
            $describe.Count | Should -Be 1 -Because "Golden.Tests.ps1 has one Describe '$Name'"
            $count = 0
            foreach ($test in $describe[0].FindAll({ param($n) $n -is [System.Management.Automation.Language.CommandAst] -and $n.GetCommandName() -eq 'It' }, $true)) {
                $elements = @($test.CommandElements)
                $at = @(for ($i = 0; $i -lt $elements.Count; $i++) {
                        if ($elements[$i] -is [System.Management.Automation.Language.CommandParameterAst] -and $elements[$i].ParameterName -in 'ForEach', 'TestCases') { $i }
                    })
                if ($at.Count -eq 0) { $count++; continue }
                $cases = if ($elements[$at[0]].Argument) { $elements[$at[0]].Argument } else { $elements[$at[0] + 1] }
                $cases | Should -BeOfType ([System.Management.Automation.Language.ArrayExpressionAst]) -Because "$($elements[1].Extent.Text) lists its cases in @( ), so they can be counted"
                $count += @($cases.SubExpression.Statements).Count
            }
            return $count
        }
        $script:lanePester = @(Get-Steps (Get-JobBlock $lane 'tests') | Where-Object { $_ -match '(?m)\A      - name: Ensure Pester 5[ \t]*\r?$' })
        $script:pesterPin = @([regex]::Matches($lane, "(?:-RequiredVersion |\[version\]')(\d+\.\d+\.\d+)") | ForEach-Object { $_.Groups[1].Value } | Select-Object -Unique)
    }
    It 'starts the lane on a change to the host module, Golden.Tests.ps1, the golden scripts or its workflow' {
        $onPush = [regex]::Match($golden, '(?ms)^  push:\r?\n.*?^    paths:\r?\n(?<list>(?:      [^\n]*\n)+)').Groups['list'].Value
        $paths = @([regex]::Matches($onPush, "(?m)^      - '([^']+)'") | ForEach-Object { $_.Groups[1].Value })
        $paths | Should -BeExactly @('ci/windows-runner/SlateCiHost.psm1', 'ci/windows-runner/tests/Golden.Tests.ps1', 'ci/windows-runner/golden/**',
            '.github/workflows/windows-golden.yml')
    }
    It 'has one job besides changes, on the Namespace Windows machine label, with a time limit, a read-only token, and no secrets or cache' {
        $at = [regex]::Match($golden, '(?m)^jobs:[ \t]*\r?$')
        $at.Success | Should -BeTrue
        $ids = @([regex]::Matches($golden.Substring($at.Index), '(?m)^  ([A-Za-z0-9_-]+):[ \t]*\r?$') | ForEach-Object { $_.Groups[1].Value })
        $ids -join ', ' | Should -BeExactly 'changes, gather'
        $gather | Should -Match (Get-JobLine 'name: sealed-disk gather and quiet settings (windows)')
        # Windows, for the registry and the ACLs: the plain Namespace machine label, as windows-ci-pilot.yml spells it,
        # with no profile and no cache volume.
        $gather | Should -Match (Get-JobLine 'runs-on: nscloud-windows-2022-amd64-4x8')
        $gather | Should -Match (Get-JobLine 'timeout-minutes: 10')
        $gather | Should -Match (Get-Lines @('    permissions:', '      contents: read'))
        $golden | Should -Match (Get-Lines @('permissions:', '  contents: read'))
        $golden | Should -Not -Match 'secrets\.'
        $golden | Should -Not -Match 'namespace-profile|nscloud-cache-action|slate-win-' -Because 'no paid cache volume, and no home label'
    }
    It 'downloads nothing new: the checkout pin the other workflows use, and the Pester install windows-runner-tests.yml runs' {
        $checkout = [regex]::Match($lane, 'uses: actions/checkout@[0-9a-f]{40}  # v\d+(?:\.\d+)*').Value
        $checkout | Should -Not -BeNullOrEmpty
        $uses = @([regex]::Matches($golden, '(?m)^[ \t]*(?:- )?(uses: .*?)[ \t]*\r?$') | ForEach-Object { $_.Groups[1].Value })
        $uses | Should -BeExactly @('uses: ./.github/workflows/lane-changes.yml', $checkout)
        $pesterPin.Count | Should -Be 1 -Because 'windows-runner-tests.yml installs one Pester'
        $lanePester.Count | Should -Be 1
        # windows-runner-tests.yml's install step, line for line; only the comments may differ.
        Get-GatherOwnLines (Get-GatherStep 'Ensure Pester 5') | Should -BeExactly (Get-GatherOwnLines $lanePester[0])
        @([regex]::Matches($golden, "(?:-RequiredVersion |\[version\]')(\d+\.\d+\.\d+)") | ForEach-Object { $_.Groups[1].Value } | Select-Object -Unique) | Should -BeExactly $pesterPin
    }
    It 'runs only the two Windows-only Describes of Golden.Tests.ps1, by name, and fails unless every test they declare ran and passed' {
        $names = @($gatherSteps | ForEach-Object { [regex]::Match($_, '(?m)^      - name: (.*?)[ \t]*\r?$').Groups[1].Value })
        $names | Should -BeExactly @('Checkout', 'Ensure Pester 5', 'Run the sealed-disk gather and quiet settings tests')
        # A filter that matches nothing passes Invoke-Pester, and a skipped Describe reports skipped: the step holds the
        # count the two Describes declare, so a renamed, skipped or grown Describe turns it red.
        $declared = (Get-DeclaredTests 'the sealed-disk gather') + (Get-DeclaredTests 'the image''s quiet settings')
        $declared | Should -BeGreaterThan 0
        Get-GatherOwnLines (Get-GatherStep 'Run the sealed-disk gather and quiet settings tests') | Should -BeExactly @(
            '      - name: Run the sealed-disk gather and quiet settings tests',
            '        shell: pwsh',
            '        run: |',
            '          $identity = [System.Security.Principal.WindowsIdentity]::GetCurrent()',
            '          $elevated = ([System.Security.Principal.WindowsPrincipal]$identity).IsInRole([System.Security.Principal.WindowsBuiltInRole]::Administrator)',
            '          Write-Output "The job runs as $($identity.Name) ($($identity.User.Value)), elevated: $elevated, session $([System.Diagnostics.Process]::GetCurrentProcess().SessionId)."',
            "          Import-Module Pester -RequiredVersion $($pesterPin[0]) -Force",
            '          $config = New-PesterConfiguration',
            '          $config.Run.Path = ''ci/windows-runner/tests/Golden.Tests.ps1''',
            '          $config.Run.PassThru = $true',
            '          $config.Output.Verbosity = ''Detailed''',
            '          $config.Filter.FullName = @(''the sealed-disk gather.*'', ''the image''''s quiet settings.*'')',
            '          $result = Invoke-Pester -Configuration $config',
            "          `$expected = $declared",
            '          $counts = "passed $($result.PassedCount), failed $($result.FailedCount), skipped $($result.SkippedCount), inconclusive $($result.InconclusiveCount), failed blocks $($result.FailedBlocksCount), failed containers $($result.FailedContainersCount)"',
            '          if ($result.PassedCount -ne $expected -or $result.FailedCount -or $result.SkippedCount -or $result.InconclusiveCount -or $result.FailedBlocksCount -or $result.FailedContainersCount) {',
            '            Write-Output "::error file=ci/windows-runner/tests/Golden.Tests.ps1::The two Describes ran: $counts. Every one of the $expected tests they declare must run and pass."',
            '            exit 1',
            '          }',
            '          Write-Output "The two Describes ran: $counts."') -Because 'nothing may skip or soften the run, and its count is the one Golden.Tests.ps1 declares'
        foreach ($step in $gatherSteps) {
            $step | Should -Not -Match '(?m)^        (if|continue-on-error):' -Because 'every step runs, and a failure fails the job'
        }
        $gather | Should -Not -Match '(?m)^    (continue-on-error|defaults):'
    }
}

Describe 'lane change detection' {
    # #1565 (plan 45 XB-13): every lane triggers on every pull request, and its first job, changes, decides from
    # the lane's one path list (on.push.paths) whether the pull request touches the lane. Every other job is
    # skipped when it does not, and GitHub reports a skipped job as passed, so each lane's checks report on every
    # pull request and main's ruleset can require them. A failed or missing decision must run the lane: a job
    # that needs changes without a status function is skipped when changes fails, and that skip would report as
    # passed with nothing tested.
    BeforeAll {
        $script:decider = Get-Content -Raw (Join-Path $wf 'lane-changes.yml')
        function Get-JobIds([string]$Text) {
            $at = [regex]::Match($Text, '(?m)^jobs:[ \t]*\r?$')
            if (-not $at.Success) { return @() }
            @([regex]::Matches($Text.Substring($at.Index), '(?m)^  ([A-Za-z0-9_-]+):[ \t]*\r?$') | ForEach-Object { $_.Groups[1].Value })
        }
        # A job-level key's one-line value; '' for a key whose value is a block, $null for no key.
        function Get-JobKey([string]$Block, [string]$Key) {
            $m = [regex]::Match($Block, "(?m)^    ${Key}:[ \t]*(.*?)[ \t]*\r?$")
            if ($m.Success) { return $m.Groups[1].Value }
            return $null
        }
        function Get-NeedsList([string]$Value) {
            if (-not $Value) { return @() }
            if ($Value -match '^\[(.*)\]$') { return @($Matches[1] -split ',' | ForEach-Object { $_.Trim() } | Where-Object { $_ }) }
            return @($Value)
        }
        # Whether an if: skips the job on a decision of 'false' and runs it on a failed or missing one: a status
        # function, then the decision, then only && terms. A top-level || binds looser than the decision and could
        # run the job on 'false'; inside parentheses it cannot.
        function Test-Decided([string]$If) {
            $m = [regex]::Match($If, '^\$\{\{ (?:always\(\)|!cancelled\(\)) && needs\.changes\.outputs\.run != ''false''(?<rest>(?: && .+)?) \}\}$')
            if (-not $m.Success) { return $false }
            $rest = $m.Groups['rest'].Value
            while ($rest -match '\([^()]*\)') { $rest = $rest -replace '\([^()]*\)', '' }
            return -not $rest.Contains('||')
        }
        # Every job but changes either decides for itself (a status function, needs changes, Test-Decided), or
        # has no status function, does not need changes, and needs a job that is skipped with the lane: GitHub
        # skips it with that job, and runs it as before when that job runs.
        function Get-GateProblems([string]$Text) {
            $jobs = @{}
            $problems = @()
            foreach ($id in Get-JobIds $Text) {
                if ($id -eq 'changes') { continue }
                $block = Get-JobBlock $Text $id
                $needs = Get-JobKey $block 'needs'
                if ($needs -eq '') { $problems += "${id}: write needs on one line"; continue }
                $needsList = @(Get-NeedsList $needs)
                $if = Get-JobKey $block 'if'
                if ($null -ne $if -and ($if -eq '' -or $if -match '^[>|]')) { $problems += "${id}: write if on one line"; continue }
                # A job that is not in needs reads as empty: needs.changes.outputs.run == 'true' without changes in
                # needs skips the job on every pull request, and the skip reports as passed.
                if ($if -match '(?i)\bneeds\s*\[') { $problems += "${id}: read needs as needs.<job>"; continue }
                $unread = @([regex]::Matches("$if", '(?i)(?<![\w.-])needs\.([A-Za-z0-9_-]+)') | ForEach-Object { $_.Groups[1].Value } |
                        Where-Object { $needsList -notcontains $_ })
                if ($unread.Count -gt 0) { $problems += "${id}: reads needs.$($unread[0]), which it does not need"; continue }
                $jobs[$id] = @{ Needs = $needsList; If = $if }
            }
            $decided = @{}
            do {
                $grew = $false
                foreach ($id in @($jobs.Keys)) {
                    if ($decided.ContainsKey($id)) { continue }
                    $job = $jobs[$id]
                    $status = $job.If -and ($job.If -match '(?<![\w.])(?:always|cancelled|failure|success)\(\)')
                    if ($status) { $ok = ($job.Needs -contains 'changes') -and (Test-Decided $job.If) }
                    else { $ok = ($job.Needs -notcontains 'changes') -and @($job.Needs | Where-Object { $decided.ContainsKey($_) }).Count -gt 0 }
                    if ($ok) { $decided[$id] = $true; $grew = $true }
                }
            } while ($grew)
            foreach ($id in @($jobs.Keys | Sort-Object)) {
                if (-not $decided.ContainsKey($id)) { $problems += "${id}: needs=[$($jobs[$id].Needs -join ', ')] if=$($jobs[$id].If)" }
            }
            return $problems
        }
        $script:fixture = @(
            'jobs:',
            '  changes:',
            '    name: changes',
            '    uses: ./.github/workflows/lane-changes.yml',
            '  a:',
            '    needs: [changes]',
            "    if: `${{ !cancelled() && needs.changes.outputs.run != 'false' }}",
            '  b:',
            '    needs: a',
            '') -join "`n"
    }
    It 'triggers on every pull request, with no path filter, and keeps one path list, on.push.paths: <Workflow>' -ForEach @(
        @{ Workflow = 'a11y-check' }, @{ Workflow = 'audit' }, @{ Workflow = 'license-headers' }, @{ Workflow = 'mac-runner-tests' },
        @{ Workflow = 'rust' }, @{ Workflow = 'swift-tests' }, @{ Workflow = 'wasm' }, @{ Workflow = 'windows-golden' }, @{ Workflow = 'windows-runner-tests' },
        @{ Workflow = 'windows' }
    ) {
        $text = Get-Content -Raw (Join-Path $wf "$Workflow.yml")
        $on = [regex]::Match($text, '(?ms)^on:[ \t]*\r?\n.*?(?=^\S)').Value
        $on | Should -Not -BeNullOrEmpty
        $on | Should -Match '(?m)^  pull_request:[ \t]*\r?\n(?!    )' -Because 'any pull_request filter keeps the lane from reporting on some pull requests'
        $on | Should -Not -Match '(?m)^[ \t]+paths-ignore:'
        ([regex]::Matches($on, '(?m)^    paths:[ \t]*\r?$')).Count | Should -Be 1
        $on | Should -Match (Get-Lines @('  push:', '    branches: [main]', '    paths:'))
    }
    It 'starts with the changes job, which hands lane-changes.yml the lane''s own workflow file: <Workflow>' -ForEach @(
        @{ Workflow = 'a11y-check' }, @{ Workflow = 'audit' }, @{ Workflow = 'license-headers' }, @{ Workflow = 'mac-runner-tests' },
        @{ Workflow = 'rust' }, @{ Workflow = 'swift-tests' }, @{ Workflow = 'wasm' }, @{ Workflow = 'windows-golden' }, @{ Workflow = 'windows-runner-tests' },
        @{ Workflow = 'windows' }
    ) {
        $text = Get-Content -Raw (Join-Path $wf "$Workflow.yml")
        @(Get-JobIds $text)[0] | Should -BeExactly 'changes'
        $changes = Get-JobBlock $text 'changes'
        $changes | Should -Match (Get-Lines @('  changes:', '    name: changes', '    uses: ./.github/workflows/lane-changes.yml', '    permissions:',
                '      contents: read', '    with:', "      workflow: .github/workflows/$Workflow.yml"))
        $changes | Should -Not -Match '(?m)^    (if|needs|secrets):' -Because 'the decision runs on every event, first'
    }
    It 'skips every other job when the pull request touches none of the lane''s paths, and runs it when the decision failed: <Workflow>' -ForEach @(
        @{ Workflow = 'a11y-check' }, @{ Workflow = 'audit' }, @{ Workflow = 'license-headers' }, @{ Workflow = 'mac-runner-tests' },
        @{ Workflow = 'rust' }, @{ Workflow = 'swift-tests' }, @{ Workflow = 'wasm' }, @{ Workflow = 'windows-golden' }, @{ Workflow = 'windows-runner-tests' },
        @{ Workflow = 'windows' }
    ) {
        $text = Get-Content -Raw (Join-Path $wf "$Workflow.yml")
        (Get-JobIds $text).Count | Should -BeGreaterThan 1
        $problems = @(Get-GateProblems $text)
        $problems.Count | Should -Be 0 -Because ($problems -join '; ')
    }
    It 'the rule refuses a job that skips on a failed decision, runs on a false one, or reads a decision it does not need' {
        @(Get-GateProblems $fixture).Count | Should -Be 0 -Because 'the fixture itself passes'
        $decided = "    if: `${{ !cancelled() && needs.changes.outputs.run != 'false' }}"
        foreach ($case in @(
                # The implicit success(): a failed changes skips a, and the skip reports as passed.
                @('a', ($fixture.Replace("`n$decided", ''))),
                @('a', ($fixture.Replace($decided, "    if: `${{ needs.changes.outputs.run == 'true' }}"))),
                @('a', ($fixture.Replace($decided, "    if: `${{ !cancelled() }}"))),
                @('a', ($fixture.Replace($decided, "    if: `${{ !cancelled() && needs.changes.outputs.run != 'false' || github.event_name == 'push' }}"))),
                @('a', ($fixture.Replace($decided, "    if: always() && needs.changes.outputs.run != 'false'"))),
                # Without changes in needs, needs.changes is empty and never 'false'.
                @('a', ($fixture.Replace('    needs: [changes]', '    needs: [route]'))),
                @('b', ($fixture.Replace('    needs: a', "    needs: a`n    if: `${{ always() }}"))),
                @('b', ($fixture.Replace('    needs: a', '    needs: [changes, a]'))),
                # Without a status function b keeps its implicit success(), but its if: reads a job it does not need.
                @('b', ($fixture.Replace('    needs: a', "    needs: a`n    if: `${{ needs.changes.outputs.run == 'true' }}"))),
                # A block scalar hides the status function from a one-line reading.
                @('b', ($fixture.Replace('    needs: a', "    needs: a`n    if: >-`n      `${{ always() }}"))),
                @('b', ($fixture.Replace("    needs: a`n", ''))))) {
            $problems = @(Get-GateProblems $case[1])
            ($problems -join '; ') | Should -Match ('^(?:.*; )?' + $case[0] + ':') -Because "job $($case[0]) breaks the rule in:`n$($case[1])"
        }
        # Parentheses keep an || inside the job's own condition.
        $grouped = $fixture.Replace($decided, "    if: `${{ !cancelled() && needs.changes.outputs.run != 'false' && (github.event_name == 'push' || github.event.pull_request.head.repo.full_name == github.repository) }}")
        @(Get-GateProblems $grouped).Count | Should -Be 0
    }
    It 'every workflow a pull request starts is a lane that decides, the PR gate, or a pilot nothing requires' {
        # A new path-filtered workflow would never report on some pull requests; it joins the lists above instead.
        $known = 'a11y-check', 'audit', 'license-headers', 'mac-runner-tests', 'rust', 'swift-tests', 'wasm', 'windows-golden', 'windows-runner-tests', 'windows',
        'pr-gate', 'mac-ci-pilot', 'windows-ci-pilot'
        foreach ($file in Get-ChildItem $wf -Filter '*.yml') {
            $text = Get-Content -Raw $file.FullName
            $on = [regex]::Match($text, '(?ms)^on:.*?(?=^\S)').Value
            if ($on -notmatch '\bpull_request') { continue }
            $known | Should -Contain $file.BaseName -Because "$($file.Name) runs on pull requests"
        }
    }
    It 'lane-changes.yml decides on pull requests only, with a read-only token, from the merge commit and its base, and expands nothing in its script' {
        $decider | Should -Match (Get-Lines @('on:', '  workflow_call:'))
        $decider | Should -Not -Match '(?m)^  (pull_request|pull_request_target|push|workflow_dispatch|schedule):'
        $decider | Should -Match (Get-Lines @('permissions: {}'))
        $decider | Should -Match (Get-Lines @('        value: ${{ jobs.match.outputs.run }}'))
        $decider | Should -Match (Get-Lines @('        value: ${{ jobs.match.outputs.scope }}'))
        $decider | Should -Match (Get-Lines @('      census-paths:', '        description: The lane''s census-only paths, a sub-list of its on.push.paths, one a line (#1945).',
                '        type: string', '        required: false', "        default: ''"))
        $decider | Should -Not -Match 'secrets\.'
        (Get-JobIds $decider) -join ', ' | Should -BeExactly 'match'
        $match = Get-JobBlock $decider 'match'
        $match | Should -Match (Get-Lines @('    runs-on: ubuntu-latest'))
        $match | Should -Match (Get-Lines @('    permissions:', '      contents: read'))
        $match | Should -Match (Get-Lines @('    outputs:', '      run: ${{ steps.match.outputs.run }}', '      scope: ${{ steps.match.outputs.scope }}'))
        $pin = [regex]::Match($lane, 'uses: actions/checkout@[0-9a-f]{40}  # v\d+(?:\.\d+)*').Value
        $pin | Should -Not -BeNullOrEmpty
        $steps = Get-Steps $match
        $steps.Count | Should -Be 2
        # The script and the workflows, as patterns: cone mode would bring every file at the root as well.
        $steps[0] | Should -Match (Get-Lines @("        if: github.event_name == 'pull_request'", "        $pin", '        with:', '          fetch-depth: 2',
                '          filter: blob:none', '          sparse-checkout: |', '            /scripts/lane_changes.py', '            /.github/workflows/',
                '          sparse-checkout-cone-mode: false', '          persist-credentials: false'))
        $steps[1] | Should -Match (Get-Lines @('        id: match', '        env:', '          EVENT: ${{ github.event_name }}', '          WORKFLOW: ${{ inputs.workflow }}',
                '          CENSUS_PATHS: ${{ inputs.census-paths }}', '        run: |'))
        # Outside a pull request the trigger's own path filter chose the run, and it runs in full: a push to main
        # never takes the census tier (#1945).
        $steps[1] | Should -Match (Get-Lines @('          if [ "$EVENT" != pull_request ]; then',
                '            echo "A $EVENT run: the trigger''s own path filter chose it, so the lane runs in full."',
                '            echo "scope=full" >> "$GITHUB_OUTPUT"', '            echo "run=true" >> "$GITHUB_OUTPUT"', '            exit 0', '          fi'))
        # A pull request that changes the decision runs every lane, so a decision that wrongly answers false cannot
        # skip the tests that would catch it; a diff that fails answers true, with a warning.
        $steps[1] | Should -Match (Get-Lines @(
                '          if ! decider="$(git diff --name-only --no-renames HEAD^1 HEAD -- scripts/lane_changes.py .github/workflows/lane-changes.yml)"; then',
                '            echo "::warning::cannot diff the merge commit with its base parent, so the lane runs in full."',
                '            echo "scope=full" >> "$GITHUB_OUTPUT"',
                '            echo "run=true" >> "$GITHUB_OUTPUT"',
                '            exit 0',
                '          fi',
                '          if [ -n "$decider" ]; then',
                '            echo "This pull request changes the lane decision itself, so the lane runs in full: $decider"',
                '            echo "scope=full" >> "$GITHUB_OUTPUT"',
                '            echo "run=true" >> "$GITHUB_OUTPUT"',
                '            exit 0',
                '          fi',
                '          python3 -I scripts/lane_changes.py "$WORKFLOW"'))
        $steps[1].Substring($steps[1].IndexOf('        run: |')) | Should -Not -Match '\$\{\{' -Because 'the inputs reach the script through env:'
    }
    Context 'the mac lanes'' required checks' {
        # On the mac lanes a job is skipped when the one it needs failed (route, then the XCTest suite or the
        # analysis), and a skipped job reports as passed. Each lane's gate reports on every pull request that touches
        # the lane and fails unless the lane ran; the ruleset requires the gate (#1565), as windows.yml's gate.
        BeforeAll {
            $script:bash = $null
            if ($IsWindows) {
                # Git for Windows' bash, beside git: the bash on PATH can be WSL's (BranchCleanup.Tests.ps1).
                $git = Get-Command git -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
                $dir = if ($git) { Split-Path $git.Source } else { '' }
                while ($dir -and -not $script:bash) {
                    $candidate = Join-Path $dir 'bin' 'bash.exe'
                    if (Test-Path $candidate) { $script:bash = $candidate }
                    $dir = Split-Path $dir
                }
            }
            else {
                $script:bash = (Get-Command bash -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1).Source
            }
            # The gate's run: block, its lines dedented.
            function Get-GateScript([string]$Text) {
                $gate = Get-JobBlock $Text 'gate'
                $at = [regex]::Match($gate, '(?m)^        run: \|[ \t]*\r?\n')
                if (-not $at.Success) { return '' }
                $lines = @()
                foreach ($line in ($gate.Substring($at.Index + $at.Length) -split '\r?\n')) {
                    if ($line -match '^          ') { $lines += $line.Substring(10) } elseif ($line.Trim()) { break }
                }
                return ($lines -join "`n") + "`n"
            }
            # Runs the gate's script with the needed jobs' results, returns its exit code.
            function Invoke-Gate([string]$Body, [hashtable]$Results) {
                $file = Join-Path $TestDrive 'gate.sh'
                [IO.File]::WriteAllText($file, $Body)
                $saved = @{}
                foreach ($key in $Results.Keys) { $saved[$key] = [Environment]::GetEnvironmentVariable($key); [Environment]::SetEnvironmentVariable($key, $Results[$key]) }
                try { & $bash ($file -replace '\\', '/') *> $null; return $LASTEXITCODE }
                finally { foreach ($key in $saved.Keys) { [Environment]::SetEnvironmentVariable($key, $saved[$key]) } }
            }
        }
        It 'waits on every other job, reports on every pull request that touches the lane, and reads the results only through env: <Workflow>' -ForEach @(
            @{ Workflow = 'a11y-check'; Name = 'accessibility check (mac)' }, @{ Workflow = 'swift-tests'; Name = 'swift tests (mac)' }
        ) {
            $text = Get-Content -Raw (Join-Path $wf "$Workflow.yml")
            $gate = Get-JobBlock $text 'gate'
            $gate | Should -Match (Get-Lines @('  gate:', "    name: $Name"))
            $needs = @(Get-NeedsList (Get-JobKey $gate 'needs'))
            ($needs | Sort-Object) -join ',' | Should -BeExactly ((@(Get-JobIds $text) | Where-Object { $_ -ne 'gate' } | Sort-Object) -join ',') -Because 'the gate waits on every job of the lane'
            $gate | Should -Match (Get-JobLine "if: `${{ always() && needs.changes.outputs.run != 'false' }}")
            $gate | Should -Match (Get-JobLine 'permissions: {}')
            foreach ($job in @($needs | Where-Object { $_ -ne 'changes' })) {
                $gate | Should -Match ('(?m)^          [A-Z0-9_]+: ' + [regex]::Escape("`${{ needs.$job.result }}") + '[ \t]*\r?$') -Because "the gate reads $job's result"
            }
            $gate | Should -Match (Get-Lines @("          FORK: `${{ github.event_name == 'pull_request' && github.event.pull_request.head.repo.full_name != github.repository }}"))
            Get-GateScript $text | Should -Not -Match '\$\{\{' -Because 'the results reach the script through env:'
        }
        It 'the accessibility gate fails unless the routing, the analysis and the floor passed, and lets a fork''s pull request skip both' {
            if (-not $bash) { if ($env:GITHUB_ACTIONS -eq 'true') { throw 'bash is required on CI' }; Set-ItResult -Skipped -Because 'no bash (on Windows, Git for Windows'' bash beside git)'; return }
            $body = Get-GateScript (Get-Content -Raw (Join-Path $wf 'a11y-check.yml'))
            $body | Should -Not -BeNullOrEmpty
            foreach ($case in @(
                    @(0, 'success', 'success', 'success', 'false'),
                    @(1, 'failure', 'skipped', 'skipped', 'false'),
                    # On a same-repo pull request the score job runs when the analysis was skipped, and fails (#1616).
                    @(1, 'failure', 'skipped', 'failure', 'false'),
                    @(1, 'failure', 'skipped', 'skipped', 'true'),
                    @(0, 'success', 'skipped', 'skipped', 'true'),
                    @(1, 'success', 'skipped', 'skipped', 'false'),
                    @(1, 'success', 'success', 'failure', 'false'),
                    @(1, 'success', 'failure', 'success', 'false'),
                    @(1, 'success', 'success', 'failure', 'true'),
                    @(1, 'success', 'cancelled', 'skipped', 'false'))) {
                $code = Invoke-Gate $body @{ ROUTE_RESULT = $case[1]; ANALYZE_RESULT = $case[2]; FLOOR_RESULT = $case[3]; FORK = $case[4] }
                $code | Should -Be $case[0] -Because "route=$($case[1]) analyze=$($case[2]) floor=$($case[3]) fork=$($case[4])"
            }
        }
        It 'the swift gate fails unless every job passed, and lets a fork''s pull request skip the XCTest suite' {
            if (-not $bash) { if ($env:GITHUB_ACTIONS -eq 'true') { throw 'bash is required on CI' }; Set-ItResult -Skipped -Because 'no bash (on Windows, Git for Windows'' bash beside git)'; return }
            $body = Get-GateScript (Get-Content -Raw (Join-Path $wf 'swift-tests.yml'))
            $body | Should -Not -BeNullOrEmpty
            foreach ($case in @(
                    @(0, 'success', 'success', 'success', 'success', 'false'),
                    @(1, 'failure', 'skipped', 'success', 'success', 'false'),
                    # A fork's skipped suite is accepted only when the routing itself passed.
                    @(1, 'failure', 'skipped', 'success', 'success', 'true'),
                    @(0, 'success', 'skipped', 'success', 'success', 'true'),
                    @(1, 'success', 'skipped', 'success', 'success', 'false'),
                    @(1, 'success', 'failure', 'success', 'success', 'false'),
                    @(1, 'success', 'cancelled', 'success', 'success', 'true'),
                    @(1, 'success', 'success', 'failure', 'success', 'false'),
                    @(1, 'success', 'skipped', 'success', 'skipped', 'true'))) {
                $code = Invoke-Gate $body @{ ROUTE_RESULT = $case[1]; XCTEST_RESULT = $case[2]; SDK_RESULT = $case[3]; BUNDLE_RESULT = $case[4]; FORK = $case[5] }
                $code | Should -Be $case[0] -Because "route=$($case[1]) xctest=$($case[2]) sdk=$($case[3]) bundle=$($case[4]) fork=$($case[5])"
            }
        }
    }
}

Describe 'windows.yml census tier' {
    # #1945: a pull request whose every lane path is census-only (the Mac sources and the plan and help documents the
    # censuses read) runs the app job's build and the tests tagged [Trait("tier", "census")], and the docs census; the
    # Rust tests, the volume facts, the model shards and the shell gate with its build report skipped. Anything else, a failed decision
    # (an empty scope) and every push to main (lane change detection, above) run the lane in full.
    BeforeAll {
        $onPush = [regex]::Match($windows, '(?ms)^  push:\r?\n.*?^    paths:\r?\n(?<list>(?:      [^\n]*\n)+)').Groups['list'].Value
        $script:lanePaths = @([regex]::Matches($onPush, "(?m)^      - '([^']+)'") | ForEach-Object { $_.Groups[1].Value })
        $block = [regex]::Match((Get-JobBlock $windows 'changes'), '(?m)^      census-paths: \|\r?\n(?<list>(?:        [^\n]*\n)+)').Groups['list'].Value
        $script:census = @($block -split '\r?\n' | ForEach-Object { $_.Trim() } | Where-Object { $_ -and -not $_.StartsWith('#') })
        function Get-If([string]$Job) { [regex]::Match((Get-JobBlock $windows $Job), '(?m)^    if: (.*?)[ \t]*\r?$').Groups[1].Value }
        $script:appSteps = Get-Steps (Get-JobBlock $windows 'windows')
    }
    It 'the changes job hands lane-changes.yml a census list, each pattern one of on.push.paths' {
        $lanePaths.Count | Should -BeGreaterThan 10
        $census.Count | Should -BeGreaterThan 0
        foreach ($pattern in $census) { $lanePaths | Should -Contain $pattern -Because "census path $pattern must be one of the lane's paths" }
        $census | Should -Contain 'apps/slate-mac/**'
    }
    It 'no path the full lane needs is census-only' {
        # tests/fixtures/** stays full until the owner decides (#1945): slate-core's corpus test reads it too.
        foreach ($full in 'apps/slate-windows/**', 'crates/**', 'Cargo.toml', 'Cargo.lock', 'rust-toolchain.toml', 'global.json',
            'design/windows/fonts/**', 'design/windows/assets/logo/**', 'design/windows/tokens/**', '.github/workflows/windows.yml',
            'ci/windows-runner/route/**', 'scripts/verify_windows_model_shards.py', 'scripts/tests/test_windows_model_shards.py', 'scripts/**',
            'tests/fixtures/**') {
            $lanePaths | Should -Contain $full -Because "the lane lists $full"
            $census | Should -Not -Contain $full -Because "$full runs the full lane"
        }
    }
    It 'skips the full-tier jobs in the census tier, and runs the app job, the docs census, the router and the gate in both' {
        foreach ($job in 'rust-tests', 'rust-real-trash', 'rust-weak-volumes', 'windows-model-shard', 'windows-model', 'shell-build', 'flaui') {
            Get-If $job | Should -Match "&& needs\.changes\.outputs\.scope != 'census'(?: &&| \}\}$)" -Because "$job is full tier"
        }
        foreach ($job in 'windows', 'docs-trigger', 'route', 'gate') {
            Get-If $job | Should -Not -BeNullOrEmpty
            Get-If $job | Should -Not -Match 'outputs\.scope' -Because "$job runs in both scopes"
        }
    }
    It 'the app job tests the census trait in the census tier and everything but the model otherwise' {
        $test = @($appSteps | Where-Object { $_ -match '(?m)^      - name: Test[ \t]*\r?$' })
        $test.Count | Should -Be 1
        $test[0] | Should -Match (Get-Lines @("          TEST_FILTER: `${{ needs.changes.outputs.scope == 'census' && 'tier=census&FullyQualifiedName!~ConnectionsLeafTests.TheModelOf&kind!=benchmark' || 'FullyQualifiedName!~ConnectionsLeafTests.TheModelOf&kind!=benchmark' }}"))
        # The script gives each part its filter, logger and results folder.
        $test[0] | Should -Match (Get-Lines @('          python -I scripts/windows/run_tests_in_parts.py scripts/windows/unit-test-parts.json',
                '          "$env:TEST_FILTER" "${{ runner.temp }}\slate-app-results"'))
        $test[0] | Should -Not -Match '--filter|--logger|--results-directory'
    }
    It 'proves right after the tests, in both scopes, that every type the guard requires the trait on ran' {
        # A filter that matches nothing passes dotnet test.
        $names = @($appSteps | ForEach-Object { [regex]::Match($_, '(?m)^      - name: (.*?)[ \t]*\r?$').Groups[1].Value })
        $at = [array]::IndexOf($names, 'Every test type that reads a census-only path ran')
        $at | Should -Be ([array]::IndexOf($names, 'Test') + 1)
        $appSteps[$at] | Should -Not -Match '(?m)^        if:' -Because 'a full run exercises the check too'
        $appSteps[$at] | Should -Match (Get-Lines @("        run: python -I scripts/check_windows_census_trait.py --trx '`${{ runner.temp }}\slate-app-results'"))
    }
    It 'skips nothing else in the app job but the format gate' {
        $format = @($appSteps | Where-Object { $_ -match '(?m)^      - name: Format gate' })
        $format.Count | Should -Be 1
        $format[0] | Should -Match (Get-Lines @("        if: `${{ needs.changes.outputs.scope != 'census' }}"))
        @($appSteps | Where-Object { $_ -match 'outputs\.scope' }).Count | Should -Be 2 -Because 'the Test step''s filter and the format gate'
    }
    It 'the docs census runs the census trait check, its tests and the parity matrix check, in both scopes' {
        $docs = Get-JobBlock $windows 'docs-trigger'
        foreach ($run in 'run: python3 -m unittest discover -s scripts/tests -p test_windows_census_trait.py',
            'run: python3 scripts/check_windows_census_trait.py', 'run: python3 scripts/generate-parity-matrix.py --check') {
            $docs | Should -Match (Get-Lines @("        $run"))
        }
        (Get-JobBlock $windows 'windows-model') | Should -Not -Match 'generate-parity-matrix' -Because 'the model job is skipped in the census tier'
    }
    It 'the gate requires the app job and the docs census in both scopes, and lets only the full-tier lanes skip, in the census tier' {
        (Get-JobBlock $windows 'gate') | Should -Match (Get-Lines @(
                '          ok=true',
                '          for result in ${{ needs.windows.result }} ${{ needs.docs-trigger.result }}; do',
                '            [ "$result" = success ] || ok=false',
                '          done',
                '          for result in ${{ needs.rust-tests.result }} ${{ needs.rust-real-trash.result }} ${{ needs.rust-weak-volumes.result }} ${{ needs.windows-model.result }} ${{ needs.shell-build.result }} ${{ needs.flaui.result }}; do',
                # #2183: a probe dispatch skips the same lanes the census tier does.
                '            if [ "$SCOPE" = census ] || [ "$PROBE_2183" = true ]; then',
                '              [ "$result" = skipped ] || [ "$result" = success ] || ok=false',
                '            else',
                '              [ "$result" = success ] || ok=false',
                '            fi',
                '          done',
                '          if [ "$ok" != true ]; then'))
    }
}

Describe 'main runs' {
    # #1565: one pending run per concurrency group, and a later push cancels
    # it, so a lane that groups pushes by branch can drop a main run.
    It 'every lane that runs on a push to main groups pushes by commit and pull requests by branch: <Lane>' -ForEach @(
        @{ Lane = 'a11y-check' }, @{ Lane = 'audit' }, @{ Lane = 'license-headers' }, @{ Lane = 'mac-runner-tests' },
        @{ Lane = 'rust' }, @{ Lane = 'swift-tests' }, @{ Lane = 'wasm' }, @{ Lane = 'windows-golden' }, @{ Lane = 'windows-runner-tests' }, @{ Lane = 'windows' }
    ) {
        $text = Get-Content -Raw (Join-Path $PSScriptRoot '..' '..' '..' '.github' 'workflows' "$Lane.yml")
        $text | Should -Match '(?m)^concurrency:\r?\n  group: \$\{\{ github\.workflow \}\}-\$\{\{ github\.event_name == ''pull_request'' && github\.ref \|\| github\.sha \}\}\r?\n  cancel-in-progress: \$\{\{ github\.event_name == ''pull_request'' \}\}'
    }
    It 'no workflow that runs on a push to main groups pushes by ref alone' {
        foreach ($file in Get-ChildItem (Join-Path $PSScriptRoot '..' '..' '..' '.github' 'workflows') -Filter '*.yml') {
            $text = Get-Content -Raw $file.FullName
            if ($text -notmatch '(?m)^  push:') { continue }
            $text | Should -Not -Match '(?m)^  group: \$\{\{ github\.workflow \}\}-\$\{\{ github\.ref \}\}\s*$' -Because "$($file.Name) would let a push to main drop a queued main run"
        }
    }
}

Describe 'dependabot.yml' {
    # Version updates are paused (#1564). A Dependabot PR cannot run CI under the owner-only Actions policy
    # (plan 42), so it could only merge untested, and admitting Dependabot through allowlist.json would run
    # dependency code on the owner's hardware. Each ecosystem keeps its settings for the redesign, with a pull
    # request limit of zero, which stops its version updates.
    BeforeAll {
        $script:dependabot = Get-Content -Raw (Join-Path $wf '..' 'dependabot.yml')
    }
    It 'pauses version updates for every ecosystem with a pull request limit of zero' {
        $entries = @([regex]::Matches($dependabot, '(?ms)^  - package-ecosystem: .*?(?=^  - package-ecosystem: |\z)') | ForEach-Object { $_.Value })
        $entries.Count | Should -BeGreaterThan 0
        foreach ($entry in $entries) {
            $name = [regex]::Match($entry, 'package-ecosystem: (\S+)').Groups[1].Value
            $entry | Should -Match '(?m)^    open-pull-requests-limit: 0[ \t]*\r?$' -Because "$name stays paused until the redesign (#1564)"
        }
        # Exactly one limit per ecosystem, so no second key can override a zero.
        ([regex]::Matches($dependabot, '(?m)^[ \t]*open-pull-requests-limit:')).Count | Should -Be $entries.Count
    }
    It 'leaves the .NET SDK to a manual change while scripts/windows/dotnet-sdk.json pins it: no dotnet-sdk ecosystem, and the header lists the pin as manual' {
        # The dotnet-sdk ecosystem edits global.json alone. Since #1614 the SDK moves in lockstep with
        # scripts/windows/dotnet-sdk.json (the version, its zip's URL and SHA-512), which Dependabot never edits, so a
        # bump of global.json alone would fail the pin fact and every job that installs .NET.
        Test-Path -LiteralPath (Join-Path $wf '..' '..' 'scripts' 'windows' 'dotnet-sdk.json') -PathType Leaf | Should -BeTrue
        $dependabot | Should -Not -Match '(?m)^[ \t]*-?[ \t]*package-ecosystem:[ \t]*[''"]?dotnet-sdk[''"]?[ \t]*\r?$'
        # The header's list of manual lockstep pins: the "# - " bullets after "stays manual:", up to the first line
        # that is not a bullet or a bullet's continuation.
        $header = [regex]::Match($dependabot, '\A(?:#[^\n]*\n)+').Value
        $list = [regex]::Match($header, '(?s)stays manual:\r?\n((?:# (?:- |  )[^\n]*\n)+)')
        $list.Success | Should -BeTrue -Because 'the header keeps its list of the pins that stay manual'
        $bullets = @(($list.Groups[1].Value -replace '\r?\n#   ', ' ') -split '(?m)^# - ' | Where-Object { $_.Trim() })
        $sdk = @($bullets | Where-Object { $_.Contains('global.json') -and $_.Contains('scripts/windows/dotnet-sdk.json') })
        $sdk.Count | Should -Be 1 -Because 'one bullet names the .NET SDK pin in global.json with scripts/windows/dotnet-sdk.json'
        $sdk[0] | Should -Match 'Workflows\.Tests\.ps1 checks they match'
    }
}
