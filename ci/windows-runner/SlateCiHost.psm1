# Copyright (C) 2026 Cory Joseph
# SPDX-License-Identifier: AGPL-3.0-or-later
#
# Pure logic for the self-hosted Windows runner host (spec:
# docs/superpowers/specs/2026-10-10-self-hosted-windows-runner-design.md).
# Every GitHub and Hyper-V call lives in ci/windows-runner/adapters and is
# passed in as a scriptblock, so this module is tested without a VM or a
# token. The guest imports this module too (Windows PowerShell 5.1), so
# keep the syntax 5.1-compatible; -AsHashtable appears only in host-only
# functions.

Set-StrictMode -Version Latest

$script:DefaultLanes = @('rust', 'app', 'model', 'shell')

# The lanes from the longest job to the shortest on this host (app about 40
# minutes, model 24 and rust 13 in December 2026; shell 16 in October). A
# run's jobs get slots in this order: with more jobs than slots, the one
# left waiting is a short one, not the app lane, which then started 15 to 20
# minutes late.
$script:LaneOrder = @('app', 'model', 'shell', 'rust')

# The time a runner needs after its handoff to start and take its job, with
# room to spare (#2134): 71 s from handoff to claimed in the runbook's sample
# log, plus a tick, rounded up to two minutes. The pickup deadline must
# outlast the heartbeat timeout by more than this, or a VM handed off late
# would be given up before its runner could start.
$script:PickupMarginSeconds = 120

function Get-LaneFromLabels {
    # Exactly one slate-win-<lane> label selects a lane; zero or two mean
    # the job is not ours (a PR can put any label it likes in runs-on).
    # GitHub matches labels case-insensitively, so the lane is lower-cased:
    # it becomes a config key and part of the runner name.
    [CmdletBinding()]
    param([string[]]$Labels = @(), [string[]]$Lanes = $script:DefaultLanes)
    $found = @()
    foreach ($label in @($Labels)) {
        if ($label -match '^slate-win-([a-z]+)$') {
            $lane = $Matches[1].ToLowerInvariant()
            if ($Lanes -contains $lane) { $found += $lane }
        }
    }
    if ($found.Count -eq 1) { return $found[0] }
    return $null
}

function New-RunnerName {
    [CmdletBinding()]
    param([Parameter(Mandatory)][string]$Lane)
    return 'slate-win-{0}-{1}' -f $Lane, [guid]::NewGuid().ToString('N').Substring(0, 8)
}

function Split-KvpChunks {
    # Msvm_KvpExchangeDataItem.Data has MAXLEN 1024; chunk below it.
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][AllowEmptyString()][string]$Text,
        [string]$Prefix = 'slate.jit',
        [int]$ChunkSize = 1000
    )
    if ($ChunkSize -lt 1 -or $ChunkSize -gt 1024) { throw "ChunkSize must be 1..1024 (KVP Data MAXLEN is 1024), got $ChunkSize" }
    $items = New-Object System.Collections.Specialized.OrderedDictionary
    $count = [int][math]::Ceiling($Text.Length / [double]$ChunkSize)
    for ($i = 0; $i -lt $count; $i++) {
        $start = $i * $ChunkSize
        $length = [math]::Min($ChunkSize, $Text.Length - $start)
        $items["$Prefix.$i"] = $Text.Substring($start, $length)
    }
    $items["$Prefix.count"] = [string]$count
    return $items
}

function Join-KvpChunks {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][System.Collections.IDictionary]$Items,
        [string]$Prefix = 'slate.jit'
    )
    $countKey = "$Prefix.count"
    if (-not $Items.Contains($countKey)) { return $null }
    $count = [int]$Items[$countKey]
    $builder = New-Object System.Text.StringBuilder
    for ($i = 0; $i -lt $count; $i++) {
        $key = "$Prefix.$i"
        if (-not $Items.Contains($key)) { return $null }
        [void]$builder.Append([string]$Items[$key])
    }
    return $builder.ToString()
}

function ConvertTo-DateTimeOffset {
    # pwsh's JSON deserialiser turns ISO strings into [datetime] (Kind Utc
    # for a trailing Z); a [string] cast would then drop the zone and a
    # later Parse would read it as local time. Accept every shape once.
    [CmdletBinding()]
    param([Parameter(Mandatory)]$Value)
    if ($Value -is [datetimeoffset]) { return $Value }
    if ($Value -is [datetime]) {
        if ($Value.Kind -eq [System.DateTimeKind]::Unspecified) { $Value = [datetime]::SpecifyKind($Value, [System.DateTimeKind]::Utc) }
        return [datetimeoffset]$Value
    }
    $styles = [System.Globalization.DateTimeStyles]::AssumeUniversal -bor [System.Globalization.DateTimeStyles]::RoundtripKind
    return [datetimeoffset]::Parse([string]$Value, [cultureinfo]::InvariantCulture, $styles)
}

function Select-QueuedLaneJobs {
    # Flattens the API's queued job objects into the admission shape; drops
    # anything not queued and anything not carrying exactly one lane label.
    # The result is the admission order: the run whose oldest queued job was
    # created first, and within a run its longest lane first ($LaneOrder).
    # Runs stay in order of age, so a newer run never holds an older one back.
    [CmdletBinding()]
    param([object[]]$Jobs = @(), [string[]]$Lanes = $script:DefaultLanes)
    $result = @()
    foreach ($job in @($Jobs)) {
        if ($null -eq $job) { continue }
        if ([string]$job.status -ne 'queued') { continue }
        $labels = @()
        if ($job.PSObject.Properties['labels'] -and $null -ne $job.labels) { $labels = @($job.labels) }
        $lane = Get-LaneFromLabels -Labels $labels -Lanes $Lanes
        if (-not $lane) { continue }
        $result += [pscustomobject]@{
            JobId     = [int64]$job.id
            RunId     = [int64]$job.run_id
            Lane      = $lane
            CreatedAt = ConvertTo-DateTimeOffset -Value $job.created_at
        }
    }
    $runStart = @{}
    foreach ($job in $result) {
        if (-not $runStart.ContainsKey($job.RunId) -or $job.CreatedAt -lt $runStart[$job.RunId]) { $runStart[$job.RunId] = $job.CreatedAt }
    }
    return @($result | Sort-Object @{ Expression = { $runStart[$_.RunId] } }, RunId, @{ Expression = { [array]::IndexOf($script:LaneOrder, $_.Lane) } }, CreatedAt, JobId)
}

function Select-HostRunnerJobs {
    # The in-progress jobs on this host's runners (slate-win-* runners named
    # in -RunnerNames, compared ordinally), from the whole listing rather
    # than the lane-filtered queue: a job without exactly one lane label can
    # take a runner too, and the handoff reconciliation must see it. Lane is
    # $null for such a job.
    [CmdletBinding()]
    param([object[]]$Jobs = @(), [string[]]$RunnerNames = @(), [string[]]$Lanes = $script:DefaultLanes)
    $ours = [System.Collections.Generic.HashSet[string]]::new([string[]]@($RunnerNames), [System.StringComparer]::Ordinal)
    $result = @()
    foreach ($job in @($Jobs)) {
        if ($null -eq $job -or [string]$job.status -ne 'in_progress') { continue }
        if (-not $job.PSObject.Properties['runner_name'] -or $null -eq $job.runner_name) { continue }
        $runnerName = [string]$job.runner_name
        if (-not $runnerName.StartsWith('slate-win-', [System.StringComparison]::Ordinal) -or -not $ours.Contains($runnerName)) { continue }
        $labels = @()
        if ($job.PSObject.Properties['labels'] -and $null -ne $job.labels) { $labels = @($job.labels) }
        $result += [pscustomobject]@{
            JobId      = [int64]$job.id
            RunId      = [int64]$job.run_id
            Lane       = Get-LaneFromLabels -Labels $labels -Lanes $Lanes
            RunnerName = $runnerName
        }
    }
    return @($result)
}

function Select-JobsToAdmit {
    # Admission into free slots in the order given (Select-QueuedLaneJobs);
    # one VM per job; back-off and cap from the retry table.
    [CmdletBinding()]
    param(
        [object[]]$Candidates = @(),
        [System.Collections.IDictionary]$ActiveVms = @{},
        [int]$FreeSlots = 0,
        [System.Collections.IDictionary]$Retries = @{},
        [Parameter(Mandatory)][datetimeoffset]$Now,
        [int]$RetryCap = 3
    )
    $activeJobIds = @{}
    foreach ($vm in $ActiveVms.Values) {
        if ($null -ne $vm -and $vm.Contains('JobId') -and $null -ne $vm['JobId']) { $activeJobIds[[string]$vm['JobId']] = $true }
    }
    $admit = @()
    foreach ($candidate in @($Candidates)) {
        if ($admit.Count -ge $FreeSlots) { break }
        $key = [string]$candidate.JobId
        if ($activeJobIds.ContainsKey($key)) { continue }
        if ($Retries.Contains($key)) {
            $retry = $Retries[$key]
            if ([int]$retry['Count'] -ge $RetryCap) { continue }
            if ((ConvertTo-DateTimeOffset -Value $retry['NextAt']) -gt $Now) { continue }
        }
        $admit += $candidate
    }
    return @($admit)
}

function Register-JobRetry {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][System.Collections.IDictionary]$Retries,
        [Parameter(Mandatory)][int64]$JobId,
        [Parameter(Mandatory)][datetimeoffset]$Now,
        [int]$BackoffSeconds = 600
    )
    $key = [string]$JobId
    $count = 0
    if ($Retries.Contains($key)) { $count = [int]$Retries[$key]['Count'] }
    $Retries[$key] = @{ Count = $count + 1; NextAt = $Now.AddSeconds($BackoffSeconds).ToString('o') }
}

function Get-HostHealth {
    # The breaker's record in the journal (overflow spec OR-D4): failures
    # in a row since a runner last took its job, the last one's time and
    # reason, when the breaker tripped, and when it half-opened after the
    # cool-down. A journal from before the record reads as healthy.
    [CmdletBinding()]
    param([Parameter(Mandatory)]$Journal)
    if (-not ($Journal['Health'] -is [System.Collections.IDictionary])) { $Journal['Health'] = @{} }
    $health = $Journal['Health']
    foreach ($key in 'Failures', 'LastFailureAt', 'LastReason', 'TrippedAt', 'HalfOpenAt') {
        if (-not $health.Contains($key)) { $health[$key] = $(if ($key -eq 'Failures') { 0 } else { $null }) }
    }
    # A count that does not parse (a hand-edited journal) reads as zero, so
    # neither the startup sweep nor a claim nor a failure stumbles on it.
    try { $health['Failures'] = [int]$health['Failures'] } catch { $health['Failures'] = 0 }
    return $health
}

function Test-HostCooledDown {
    # True when the breaker never tripped, or a full cool-down has passed
    # since it last tripped or restarted. A trip time that does not parse
    # (a hand-edited journal) counts as cooled down, as Test-RecentlyAt
    # treats a bad value: the next failure trips it again, and nothing
    # here stops a tick or a teardown.
    [CmdletBinding()]
    param([Parameter(Mandatory)]$Config, [Parameter(Mandatory)]$Health, [Parameter(Mandatory)][datetimeoffset]$Now)
    if (-not $Health.Contains('TrippedAt') -or $null -eq $Health['TrippedAt']) { return $true }
    try { $tripped = ConvertTo-DateTimeOffset -Value $Health['TrippedAt'] } catch { return $true }
    return ($Now -ge $tripped.AddSeconds([int]$Config.BreakerCooldownSeconds))
}

function Format-BreakerCooldown {
    # "15 min" for a whole number of minutes, else the seconds.
    [CmdletBinding()]
    param([Parameter(Mandatory)]$Config)
    $seconds = [int]$Config.BreakerCooldownSeconds
    if ($seconds % 60 -eq 0) { return ('{0} min' -f ($seconds / 60)) }
    return ('{0} s' -f $seconds)
}

function Test-HostServing {
    # The breaker's verdict for the published state: serving while the
    # failures in a row stay under the cap, or once a full cool-down has
    # passed since the last failure. The state then looks healthy, so the
    # next run routes as usual and its home lanes are the probe; the next
    # failure trips the breaker again at once. Reads the record without
    # creating it: the state is built from the journal, never into it.
    [CmdletBinding()]
    param([Parameter(Mandatory)]$Config, [Parameter(Mandatory)]$Journal, [Parameter(Mandatory)][datetimeoffset]$Now)
    $health = $Journal['Health']
    if (-not ($health -is [System.Collections.IDictionary]) -or -not $health.Contains('Failures') -or $null -eq $health['Failures']) { return $true }
    try { $failures = [int]$health['Failures'] } catch { return $true }
    if ($failures -lt [int]$Config.BreakerFailures) { return $true }
    return (Test-HostCooledDown -Config $Config -Health $health -Now $Now)
}

function Register-HostFailure {
    # One more discard the host is to blame for (a VM it could not
    # provision, hand off, hear from, or that shut down without running a
    # job). At the cap, with no trip in force, the breaker trips: the next
    # published state says not serving, and the log says why, once.
    [CmdletBinding()]
    param([Parameter(Mandatory)]$Config, [Parameter(Mandatory)]$Journal, [Parameter(Mandatory)][hashtable]$Adapters, [Parameter(Mandatory)][string]$Reason, [Parameter(Mandatory)][datetimeoffset]$Now)
    $health = Get-HostHealth -Journal $Journal
    $health['Failures'] = [int]$health['Failures'] + 1
    $health['LastFailureAt'] = $Now.ToString('o')
    $health['LastReason'] = $Reason
    if ([int]$health['Failures'] -lt [int]$Config.BreakerFailures) { return }
    # A failure during the cool-down restarts it, quietly: the retries of
    # the jobs already queued home are the probes meanwhile, and the host
    # must go a full cool-down without one before the state says serving.
    $cooled = Test-HostCooledDown -Config $Config -Health $health -Now $Now
    $health['TrippedAt'] = $Now.ToString('o')
    $health['HalfOpenAt'] = $null
    if (-not $cooled) { return }
    $null = & $Adapters.Log 'warn' ("health: not serving for at least {0}: {1} failures in a row, last '{2}' (the router sends every lane to the vendor until then; fix the host and restart the loop, or wait)" -f (Format-BreakerCooldown -Config $Config), $health['Failures'], $Reason)
}

function Register-HostSuccess {
    # A runner took its job: provisioning, boot, handoff, network and
    # registration all worked, so the failures before it are forgotten,
    # and so are the retry strikes if the breaker had tripped (under the
    # lane rule of Clear-JobRetries): the jobs the host gave up on must not
    # stay stranded once it serves again (#1482). A host that never tripped
    # keeps a job's strikes: with other lanes claiming, three strikes mean
    # that job or its lane, not the host.
    [CmdletBinding()]
    param([Parameter(Mandatory)]$Journal, [Parameter(Mandatory)][hashtable]$Adapters, [string]$Lane = '')
    $health = Get-HostHealth -Journal $Journal
    $failures = [int]$health['Failures']
    if ($failures -gt 0) { & $Adapters.Log 'info' "health: a runner took its job; $failures failures in a row forgotten" }
    if ($null -ne $health['TrippedAt']) { Clear-JobRetries -Journal $Journal -Adapters $Adapters -Reason 'because a runner took its job' -ClaimedLane $Lane }
    # Strikes the lane rule kept earlier (marked Kept) belong to a lane
    # this claim may just have proven, whether or not the breaker is still
    # tripped: the first claim after a half-open resets it, and a claim
    # by the struck lane can come later.
    if ($Lane) { Clear-KeptRetries -Journal $Journal -Adapters $Adapters -Lane $Lane }
    Reset-HostHealth -Journal $Journal
}

function Clear-KeptRetries {
    # The strikes the lane rule kept for this lane, forgotten: a runner of
    # that lane took its job. Entries whose lane is no longer known go too.
    [CmdletBinding()]
    param([Parameter(Mandatory)]$Journal, [Parameter(Mandatory)][hashtable]$Adapters, [Parameter(Mandatory)][string]$Lane)
    if (-not ($Journal['Retries'] -is [System.Collections.IDictionary])) { return }
    $forgiven = @()
    foreach ($key in @($Journal.Retries.Keys)) {
        $entry = $Journal.Retries[$key]
        if (-not ($entry -is [System.Collections.IDictionary]) -or -not $entry.Contains('Kept') -or -not $entry['Kept']) { continue }
        # Not $lane: PowerShell names ignore case, so it would be $Lane, the parameter.
        $entryLane = '?'
        if ($Journal['SeenJobs'] -is [System.Collections.IDictionary] -and $Journal.SeenJobs.Contains($key) -and $null -ne $Journal.SeenJobs[$key] -and $Journal.SeenJobs[$key]['Lane']) { $entryLane = [string]$Journal.SeenJobs[$key]['Lane'] }
        if ($entryLane -eq $Lane -or $entryLane -eq '?') { $forgiven += $key }
    }
    if ($forgiven.Count -eq 0) { return }
    foreach ($key in $forgiven) { $Journal.Retries.Remove($key) }
    $jobs = '{0} {1}' -f $forgiven.Count, $(if ($forgiven.Count -eq 1) { 'job' } else { 'jobs' })
    & $Adapters.Log 'info' "health: retry strikes of $jobs on lane $Lane forgotten because a runner of that lane took its job; they are admitted again"
}

function Clear-JobRetries {
    # Every job's retry strikes forgotten, so the jobs the host gave up on
    # (at the cap, or still in back-off) are admitted again and count in
    # the published queue. Only when the strikes span more than one lane:
    # strikes that all fall on one lane, with the breaker tripped by them
    # alone on an idle host, look like that lane's fault (a bad cache
    # parent, a lane-specific bootstrap failure), and forgiving them would
    # trip the breaker again at every half-open and hold the whole host
    # not serving. That lane's job stays capped as before, until its run is
    # cancelled or GitHub drops it. A job whose lane is no longer known
    # (its seen-job record gone with the job's completion, or pruned) is
    # not held against the rule: unknown is not "one lane". Nor are
    # strikes on the lane whose runner just took its job: that claim
    # proves that lane. -Force skips the rule: a loop restart is the
    # repair. Logged either way, when there was something to weigh.
    [CmdletBinding()]
    param([Parameter(Mandatory)]$Journal, [Parameter(Mandatory)][hashtable]$Adapters, [string]$Reason = '', [switch]$Force, [string]$ClaimedLane = '')
    if (-not ($Journal['Retries'] -is [System.Collections.IDictionary])) { return }
    $keys = @($Journal.Retries.Keys)
    if ($keys.Count -eq 0) { return }
    $lanes = @($keys | ForEach-Object {
        $seen = $null
        if ($Journal['SeenJobs'] -is [System.Collections.IDictionary] -and $Journal.SeenJobs.Contains($_)) { $seen = $Journal.SeenJobs[$_] }
        if ($null -ne $seen -and $seen['Lane']) { [string]$seen['Lane'] } else { '?' }
    } | Sort-Object -Unique)
    $jobs = '{0} {1}' -f $keys.Count, $(if ($keys.Count -eq 1) { 'job' } else { 'jobs' })
    if (-not $Force -and $lanes.Count -lt 2 -and -not ($lanes -contains '?') -and -not ($ClaimedLane -and ($lanes -contains $ClaimedLane))) {
        # Marked, so a later claim by that lane can forgive them (Clear-KeptRetries).
        foreach ($key in $keys) { if ($Journal.Retries[$key] -is [System.Collections.IDictionary]) { $Journal.Retries[$key]['Kept'] = $true } }
        & $Adapters.Log 'info' ("health: retry strikes of {0} kept: all on lane {1}, which looks like that lane's fault, not the host's" -f $jobs, $lanes[0])
        return
    }
    $Journal.Retries.Clear()
    & $Adapters.Log 'info' ("health: retry strikes of {0} forgotten (lanes {1}){2}; they are admitted again" -f $jobs, ($lanes -join ', '), $(if ($Reason) { " $Reason" } else { '' }))
}

function Reset-HostHealth {
    [CmdletBinding()]
    param([Parameter(Mandatory)]$Journal)
    $health = Get-HostHealth -Journal $Journal
    foreach ($key in 'LastFailureAt', 'LastReason', 'TrippedAt', 'HalfOpenAt') { $health[$key] = $null }
    $health['Failures'] = 0
}

function Update-HostHealth {
    # Once a tick, before admission: the moment the cool-down passes is
    # logged, once, so the log explains why the router started sending
    # work home again, and every job's retry strikes are forgotten so the
    # jobs the host gave up on are the first probes (#1482).
    [CmdletBinding()]
    param([Parameter(Mandatory)]$Config, [Parameter(Mandatory)]$Journal, [Parameter(Mandatory)][hashtable]$Adapters, [Parameter(Mandatory)][datetimeoffset]$Now)
    # Read without creating the record: a journal that never tripped is left as it is.
    $health = $Journal['Health']
    if (-not ($health -is [System.Collections.IDictionary]) -or -not $health.Contains('TrippedAt') -or $null -eq $health['TrippedAt']) { return }
    if ($health.Contains('HalfOpenAt') -and $null -ne $health['HalfOpenAt']) { return }
    if (-not (Test-HostCooledDown -Config $Config -Health $health -Now $Now)) { return }
    $health['HalfOpenAt'] = $Now.ToString('o')
    & $Adapters.Log 'info' "health: serving again after $(Format-BreakerCooldown -Config $Config) without a failure; the next failure trips it at once"
    Clear-JobRetries -Journal $Journal -Adapters $Adapters -Reason 'after the cool-down'
}

function Test-VmExpired {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][datetimeoffset]$StartedAt,
        [Parameter(Mandatory)][int]$MaxMinutes,
        [Parameter(Mandatory)][datetimeoffset]$Now,
        [int]$GraceMinutes = 10
    )
    return ($Now -ge $StartedAt.AddMinutes($MaxMinutes + $GraceMinutes))
}

function Get-StaleRunnerNames {
    # slate-win-* runners that no active VM owns. Offline ones by default: a
    # running loop never touches a runner that may still take a job. The
    # startup sweep passes -IncludeOnline, because every VM it does not keep
    # is about to be turned off, and GitHub keeps reporting such a runner
    # online for a while after that.
    [CmdletBinding()]
    param([object[]]$Runners = @(), [string[]]$ActiveNames = @(), [switch]$IncludeOnline)
    $names = @()
    foreach ($runner in @($Runners)) {
        if ($null -eq $runner) { continue }
        if ($runner.name -like 'slate-win-*' -and ($IncludeOnline -or $runner.status -eq 'offline') -and ($ActiveNames -notcontains $runner.name)) {
            $names += [string]$runner.name
        }
    }
    return @($names)
}

function Test-CommitEligible {
    # The whole cache-trust decision, from GitHub's record of what ran and
    # the host's own record of how the VM stopped. Labels play no part.
    [CmdletBinding()]
    param(
        $Job,
        $Run,
        [Parameter(Mandatory)][string]$RunnerName,
        [Parameter(Mandatory)][bool]$ForcedOff,
        [Parameter(Mandatory)][int]$ParentGeneration,
        [Parameter(Mandatory)][int]$ForkGeneration,
        [ValidateNotNullOrEmpty()][string]$TrustedRepo = 'coryj627/slate',
        [ValidateNotNullOrEmpty()][string]$TrustedBranch = 'main',
        [ValidateNotNullOrEmpty()][string[]]$TrustedEvents = @('push', 'schedule', 'workflow_dispatch')
    )
    # Comparisons are ordinal: PowerShell's string operators compare
    # linguistically and drop default-ignorable code points (a soft hyphen
    # inside 'main' would match). Git refs, runner names and the event are
    # compared exactly; the repository ignores case because GitHub
    # repository names do.
    function Deny([string]$reason) { return [pscustomobject]@{ Eligible = $false; Reason = $reason } }
    if ($null -eq $Job) { return (Deny 'no job resolved for runner') }
    if (-not [string]::Equals([string]$Job.runner_name, $RunnerName, [System.StringComparison]::Ordinal)) { return (Deny "runner mismatch: $($Job.runner_name)") }
    if (-not [string]::Equals([string]$Job.conclusion, 'success', [System.StringComparison]::Ordinal)) { return (Deny "conclusion: $($Job.conclusion)") }
    if ($ForcedOff) { return (Deny 'guest was forced off') }
    if ($null -eq $Run) { return (Deny 'no run') }
    if ([Array]::IndexOf([string[]]$TrustedEvents, [string]$Run.event) -lt 0) { return (Deny "event: $($Run.event)") }
    if (-not [string]::Equals([string]$Run.head_branch, $TrustedBranch, [System.StringComparison]::Ordinal)) { return (Deny "branch: $($Run.head_branch)") }
    $repoName = ''
    if ($null -ne $Run.head_repository -and $Run.head_repository.PSObject.Properties['full_name']) { $repoName = [string]$Run.head_repository.full_name }
    if (-not [string]::Equals($repoName, $TrustedRepo, [System.StringComparison]::OrdinalIgnoreCase)) { return (Deny "repository: $repoName") }
    if ($ParentGeneration -ne $ForkGeneration) { return (Deny "generation moved: fork $ForkGeneration, parent $ParentGeneration") }
    return [pscustomobject]@{ Eligible = $true; Reason = 'trusted main' }
}

function Get-RunRepository {
    # The run's head repository, or '' when it has none (a deleted fork) or
    # GitHub left the name out: a missing property would throw under strict mode.
    param($Run)
    if ($null -eq $Run -or -not $Run.PSObject.Properties['head_repository'] -or $null -eq $Run.head_repository) { return '' }
    if (-not $Run.head_repository.PSObject.Properties['full_name']) { return '' }
    return [string]$Run.head_repository.full_name
}

function Format-RunRepository {
    # The head repository for a log line, never an empty name.
    param($Run)
    $repo = Get-RunRepository -Run $Run
    if ($repo) { return $repo }
    return 'an unknown repository'
}

function Get-RunRefusal {
    # Why this host refuses a run, or '' when it may run here. A run of
    # another repository, or of none (a deleted fork), is refused (overflow
    # spec OR-D5). So is a run of a bot's code (plan 42 §3.7): an actor or
    # triggering actor of type Bot, whatever the lists say, or one of the
    # configured policy-only actors by login or id; or a head branch under a
    # policy-only actor's prefix, since the owner updating, reopening or
    # dispatching on a Dependabot branch still runs Dependabot's code. With
    # policy-only actors configured, a run that names no actor is refused.
    param($Run, [Parameter(Mandatory)][string]$TrustedRepo, [object[]]$PolicyOnlyActors = @())
    $repo = Get-RunRepository -Run $Run
    if (-not ([bool]$repo -and [string]::Equals($repo, $TrustedRepo, [System.StringComparison]::OrdinalIgnoreCase))) {
        return 'not the trusted repository'
    }
    $excluded = @($PolicyOnlyActors | Where-Object { $null -ne $_ })
    foreach ($field in 'actor', 'triggering_actor') {
        $who = if ($Run.PSObject.Properties[$field]) { $Run.$field } else { $null }
        $login = if ($who -and $who.PSObject.Properties['login']) { [string]$who.login } else { '' }
        $id = if ($who -and $who.PSObject.Properties['id']) { [string]$who.id } else { '' }
        $type = if ($who -and $who.PSObject.Properties['type']) { [string]$who.type } else { '' }
        if (-not $login -and -not $id) {
            if ($excluded.Count -gt 0) { return "a run that names no $($field -replace '_', ' ')" }
            continue
        }
        if ([string]::Equals($type, 'Bot', [System.StringComparison]::OrdinalIgnoreCase)) {
            return "a run by $login, a bot this host never admits"
        }
        foreach ($actor in $excluded) {
            if (($login -and [string]::Equals($login, [string]$actor['Login'], [System.StringComparison]::OrdinalIgnoreCase)) -or
                ($id -and $id -eq [string]$actor['Id'])) {
                return "a run by $login, a policy-only actor this host never admits"
            }
        }
    }
    $branch = if ($Run.PSObject.Properties['head_branch']) { [string]$Run.head_branch } else { '' }
    foreach ($actor in $excluded) {
        $prefix = [string]$actor['HeadPrefix']
        if ($prefix -and $branch.StartsWith($prefix, [System.StringComparison]::OrdinalIgnoreCase)) {
            return "a run of $branch, a policy-only actor's branch this host never admits"
        }
    }
    return ''
}

function Test-TrustedRun {
    param($Run, [Parameter(Mandatory)][string]$TrustedRepo, [object[]]$PolicyOnlyActors = @())
    return -not (Get-RunRefusal -Run $Run -TrustedRepo $TrustedRepo -PolicyOnlyActors $PolicyOnlyActors)
}

function Resolve-RunnerJob {
    # Any queued job with matching labels may have taken this runner, so
    # ask GitHub which one did: the admitted job first, then every other
    # recently seen candidate.
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$RunnerName,
        [int64]$AdmittedJobId = 0,
        [int64[]]$CandidateJobIds = @(),
        [Parameter(Mandatory)][scriptblock]$GetJob
    )
    $ids = @()
    if ($AdmittedJobId -gt 0) { $ids += $AdmittedJobId }
    foreach ($id in @($CandidateJobIds)) { if ($ids -notcontains $id) { $ids += $id } }
    foreach ($id in $ids) {
        $job = & $GetJob $id
        if ($null -ne $job -and [string]::Equals([string]$job.runner_name, $RunnerName, [System.StringComparison]::Ordinal)) { return $job }
    }
    return $null
}

# ---- host-only: config, journal, log (pwsh 7; -AsHashtable) ----

function ConvertTo-IPv4UInt32 {
    # The address as a big-endian unsigned integer, so prefixes compare by
    # shifting. Anything but a dotted IPv4 address throws.
    param([Parameter(Mandatory)][string]$Address)
    # IPAddress.TryParse also accepts short forms such as '10.77.0', so the
    # dotted-quad shape is checked first.
    $parsed = $null
    if ($Address -notmatch '^\d{1,3}(\.\d{1,3}){3}$' -or -not [System.Net.IPAddress]::TryParse($Address, [ref]$parsed) -or $parsed.AddressFamily -ne [System.Net.Sockets.AddressFamily]::InterNetwork) {
        throw "'$Address' is not a dotted IPv4 address"
    }
    $bytes = $parsed.GetAddressBytes()
    [Array]::Reverse($bytes)
    return [BitConverter]::ToUInt32($bytes, 0)
}

function Test-IPv4InPrefix {
    # True when an IPv4 address lies inside a CIDR prefix. The host install
    # uses it to refuse a gateway outside the NAT prefix it is asked to
    # create: New-NetNat does not check the pair, and a mismatch leaves the
    # job VMs without a route. Malformed input throws instead of answering.
    param(
        [Parameter(Mandatory)][string]$Address,
        [Parameter(Mandatory)][string]$Prefix
    )
    $parts = $Prefix -split '/', 2
    if ($parts.Count -ne 2 -or $parts[1] -notmatch '^\d{1,2}$' -or [int]$parts[1] -gt 32) {
        throw "prefix '$Prefix' is not a.b.c.d/n with n from 0 to 32"
    }
    $length = [int]$parts[1]
    $network = [int64](ConvertTo-IPv4UInt32 -Address $parts[0])
    $candidate = [int64](ConvertTo-IPv4UInt32 -Address $Address)
    if ($length -eq 0) { return $true }
    $shift = 32 - $length
    return (($network -shr $shift) -eq ($candidate -shr $shift))
}

function Join-WinPath {
    # Host paths are Windows paths even when the suite runs on Linux CI,
    # where Join-Path would insert a forward slash.
    [CmdletBinding()]
    param([Parameter(Mandatory)][string]$Base, [Parameter(Mandatory)][string]$Child)
    return ($Base.TrimEnd('\') + '\' + $Child.TrimStart('\'))
}

function Get-CiHostPaths {
    # The one statement of the host tree: the loop, the install scripts and
    # the prune task derive every path from it.
    [CmdletBinding()]
    param([Parameter(Mandatory)][string]$Root)
    return @{
        GoldenPath     = Join-WinPath $Root 'golden\win11-runner.vhdx'
        GoldenPrevPath = Join-WinPath $Root 'golden\win11-runner.prev.vhdx'
        CacheDir       = Join-WinPath $Root 'cache'
        VmDir          = Join-WinPath $Root 'vms'
        StateDir       = Join-WinPath $Root 'state'
        LogDir         = Join-WinPath $Root 'logs'
        JournalPath    = Join-WinPath $Root 'state\journal.json'
    }
}

function Get-CiHostConfig {
    [CmdletBinding()]
    param([Parameter(Mandatory)][string]$Path)
    # A missing or unreadable file must throw, never yield a half config.
    $ErrorActionPreference = 'Stop'
    $config = Get-Content -Raw -LiteralPath $Path | ConvertFrom-Json -AsHashtable
    $required = 'Owner', 'Repo', 'Root', 'SwitchName', 'Gateway', 'Dns', 'Slots', 'Vcpu', 'MemoryGB', 'Lanes',
        'TickSeconds', 'HeartbeatTimeoutSeconds', 'UnclaimedTimeoutSeconds', 'RetryCap', 'RetryBackoffSeconds',
        'TrustedRepo', 'TrustedBranch', 'TrustedEvents', 'RoutedWorkflows', 'NatPrefix'
    foreach ($key in $required) {
        if (-not $config.Contains($key)) { throw "config ${Path}: missing required key '$key'" }
    }
    # Discovery reads the jobs of these workflows' runs only, so an empty or
    # malformed list would admit nothing, silently.
    $routed = $config.RoutedWorkflows
    if (-not ($routed -is [System.Collections.IList]) -or $routed.Count -lt 1 -or
        @($routed | Where-Object { -not ($_ -is [string]) -or -not $_ }).Count -gt 0) {
        throw "config ${Path}: RoutedWorkflows must be a non-empty array of workflow paths"
    }
    # Plan 42 §3.7: actors the workflow execution policy lets start a run
    # but this host never admits, with their branches. Required, so a
    # missing or emptied list cannot quietly turn the check off: setup-host
    # deploys this file with the module.
    # Assigned in the branch: an if expression's output unrolls a one-entry array.
    $policyOnly = $null
    if ($config.Contains('PolicyOnlyActors')) { $policyOnly = $config.PolicyOnlyActors }
    if (-not ($policyOnly -is [System.Collections.IList]) -or $policyOnly.Count -lt 1 -or
        @($policyOnly | Where-Object {
            -not ($_ -is [System.Collections.IDictionary]) -or -not ($_['Login'] -is [string]) -or -not $_['Login'] -or
            -not ($_['Id'] -is [int] -or $_['Id'] -is [int64]) -or -not ($_['HeadPrefix'] -is [string]) -or -not $_['HeadPrefix']
        }).Count -gt 0) {
        throw "config ${Path}: PolicyOnlyActors must be a non-empty array of { Id, Login, HeadPrefix } actors"
    }
    $config['PolicyOnlyActors'] = @($policyOnly)
    # Older config files predate the key: default it rather than crash-loop
    # a host installed before it existed.
    if (-not $config.Contains('LogRetentionDays')) { $config['LogRetentionDays'] = 30 }
    $days = $config.LogRetentionDays
    if (-not ($days -is [int] -or $days -is [int64] -or $days -is [double]) -or [double]$days -ne [math]::Floor([double]$days) -or [int]$days -lt 1) {
        throw "config ${Path}: LogRetentionDays must be a whole number of days, 1 or more"
    }
    $config['LogRetentionDays'] = [int]$days
    # The health breaker (overflow spec OR-D4): failures in a row that make
    # the host publish "not serving", and for how long. The pickup deadline
    # (#2134): the minutes from provisioning within which a handed-off
    # runner must start a job, or its VM is given up and the job retried.
    # Older files predate all three keys.
    foreach ($pair in @(@('BreakerFailures', 3), @('BreakerCooldownSeconds', 900), @('PickupDeadlineMinutes', 10))) {
        $key = $pair[0]
        if (-not $config.Contains($key)) { $config[$key] = $pair[1] }
        $value = $config[$key]
        if (-not ($value -is [int] -or $value -is [int64] -or $value -is [double]) -or [double]$value -ne [math]::Floor([double]$value) -or [int]$value -lt 1) {
            throw "config ${Path}: $key must be a whole number, 1 or more"
        }
        $config[$key] = [int]$value
    }
    # A VM can wait HeartbeatTimeoutSeconds for its heartbeat before the
    # handoff, and its runner then needs PickupMarginSeconds to start.
    $pickupSeconds = [int]$config.PickupDeadlineMinutes * 60
    if ($pickupSeconds -le [int]$config.HeartbeatTimeoutSeconds + $script:PickupMarginSeconds) {
        throw "config ${Path}: PickupDeadlineMinutes ($($config.PickupDeadlineMinutes) min) must outlast HeartbeatTimeoutSeconds ($($config.HeartbeatTimeoutSeconds) s) by more than $($script:PickupMarginSeconds) s, the time a runner needs to start after its handoff"
    }
    if (-not ($config.Lanes -is [System.Collections.IDictionary])) { throw "config ${Path}: Lanes must be an object" }
    foreach ($lane in @($config.Lanes.Keys)) {
        if ($script:DefaultLanes -cnotcontains $lane) { throw "config ${Path}: unknown lane '$lane'" }
        if (-not ($config.Lanes[$lane] -is [System.Collections.IDictionary])) { throw "config ${Path}: lane '$lane' must be an object" }
        foreach ($k in 'Cache', 'MaxMinutes') {
            if (-not $config.Lanes[$lane].Contains($k)) { throw "config ${Path}: lane '$lane' missing '$k'" }
        }
    }
    if ($null -eq $config.Slots -or @($config.Slots).Count -lt 1) { throw "config ${Path}: at least one slot is required" }
    # One subnet for the host, the NAT and the guests: setup-host.ps1 creates
    # NatPrefix, the loop hands its length to each guest as slate.prefix, so
    # the gateway and every slot must lie inside it, or the VMs have no route.
    $natPrefix = [string]$config.NatPrefix
    if ($natPrefix -notmatch '^(\d{1,3}\.){3}\d{1,3}/([1-9]|[12]\d|3[0-2])$') { throw "config ${Path}: NatPrefix must be a.b.c.d/n with n from 1 to 32, got '$natPrefix'" }
    if (-not (Test-IPv4InPrefix -Address ([string]$config.Gateway) -Prefix $natPrefix)) { throw "config ${Path}: Gateway $($config.Gateway) is outside NatPrefix $natPrefix" }
    foreach ($slot in @($config.Slots)) {
        if ($null -eq $slot -or -not ($slot -is [System.Collections.IDictionary]) -or -not $slot.Contains('Index') -or -not $slot.Contains('Ip')) { throw "config ${Path}: every slot needs Index and Ip" }
        if (-not (Test-IPv4InPrefix -Address ([string]$slot.Ip) -Prefix $natPrefix)) { throw "config ${Path}: slot $($slot.Index) address $($slot.Ip) is outside NatPrefix $natPrefix" }
        if ([string]$slot.Ip -eq [string]$config.Gateway) { throw "config ${Path}: slot $($slot.Index) uses the gateway address $($slot.Ip)" }
    }
    $config['PrefixLength'] = [int]($natPrefix -split '/')[1]
    $paths = Get-CiHostPaths -Root $config.Root
    foreach ($key in $paths.Keys) { $config[$key] = $paths[$key] }
    return $config
}

# Every top-level journal key, present from creation and after a read of
# an older file: the state machine reads them with index syntax and a
# missing key would throw under strict mode.
$script:JournalDefaults = @{ Vms = @{}; Retries = @{}; SeenJobs = @{}; PublishedState = $null; PublishedAt = $null; PublishFailedAt = $null; LogsPrunedOn = $null; GoldenAccepted = $null; Health = @{} }

function New-Journal {
    $journal = @{}
    foreach ($key in $script:JournalDefaults.Keys) {
        $value = $script:JournalDefaults[$key]
        $journal[$key] = $(if ($value -is [hashtable]) { @{} } else { $value })
    }
    return $journal
}

function Read-Journal {
    # A corrupt journal must never stop the host: it is moved aside with a
    # timestamp (for forensics) and an empty one takes its place. The
    # startup sweep then reconciles live VMs and runners from scratch.
    [CmdletBinding()]
    param([Parameter(Mandatory)][string]$Path)
    if (-not (Test-Path -LiteralPath $Path)) { return (New-Journal) }
    $journal = $null
    try {
        # -ErrorAction Stop: a locked file is otherwise a non-terminating
        # error and the IOException clause below would never run.
        $journal = Get-Content -Raw -LiteralPath $Path -ErrorAction Stop | ConvertFrom-Json -AsHashtable
        if ($null -eq $journal -or -not ($journal -is [System.Collections.IDictionary])) { throw 'journal is not an object' }
    } catch [System.IO.IOException], [System.UnauthorizedAccessException] {
        # Unreadable (locked, access denied) is not corrupt: never overwrite
        # a journal we could not read; the task restarts and retries.
        throw
    } catch {
        $aside = '{0}.corrupt-{1}' -f $Path, (Get-Date).ToUniversalTime().ToString('yyyyMMddTHHmmssZ')
        Move-Item -LiteralPath $Path -Destination $aside -Force
        return (New-Journal)
    }
    foreach ($key in $script:JournalDefaults.Keys) {
        if (-not $journal.Contains($key)) { $journal[$key] = $(if ($script:JournalDefaults[$key] -is [hashtable]) { @{} } else { $null }) }
        elseif ($null -eq $journal[$key] -and $script:JournalDefaults[$key] -is [hashtable]) { $journal[$key] = @{} }
    }
    return $journal
}

function Read-JournalSnapshot {
    # A reader's view (the prune task): never moves a broken journal aside,
    # never writes; a missing or unparseable file is an empty journal.
    [CmdletBinding()]
    param([Parameter(Mandatory)][string]$Path)
    if (-not (Test-Path -LiteralPath $Path)) { return (New-Journal) }
    try {
        $journal = Get-Content -Raw -LiteralPath $Path -ErrorAction Stop | ConvertFrom-Json -AsHashtable
        if ($null -eq $journal -or -not ($journal -is [System.Collections.IDictionary])) { return (New-Journal) }
    } catch { return (New-Journal) }
    foreach ($key in $script:JournalDefaults.Keys) {
        if (-not $journal.Contains($key)) { $journal[$key] = $(if ($script:JournalDefaults[$key] -is [hashtable]) { @{} } else { $null }) }
    }
    return $journal
}

function Test-RecentlyAt {
    # The once-a-minute gates: true only when a journal timestamp parses and
    # is less than -WithinSeconds old. Null, empty, a value that does not
    # parse (a hand-edited journal) or one in the future (the clock was set
    # back) counts as never, so it cannot throw out of a gate or hold one
    # shut.
    [CmdletBinding()]
    param([AllowNull()]$Value, [Parameter(Mandatory)][datetimeoffset]$Now, [Parameter(Mandatory)][int]$WithinSeconds)
    if ($null -eq $Value -or ($Value -is [string] -and -not $Value)) { return $false }
    try { $at = ConvertTo-DateTimeOffset -Value $Value } catch { return $false }
    $age = ($Now - $at).TotalSeconds
    return ($age -ge 0 -and $age -lt $WithinSeconds)
}

function Remove-SealedFile {
    # A sealed image is read-only: clear the bit, then delete. Missing is fine.
    [CmdletBinding()]
    param([Parameter(Mandatory)][string]$Path)
    $ErrorActionPreference = 'Stop'
    if (-not (Test-Path -LiteralPath $Path)) { return }
    Set-ItemProperty -LiteralPath $Path -Name IsReadOnly -Value $false
    Remove-Item -LiteralPath $Path -Force
}

function Write-Journal {
    [CmdletBinding()]
    param([Parameter(Mandatory)][string]$Path, [Parameter(Mandatory)]$Journal)
    # A failed temp write or open must throw before the replace, or a bad
    # temp file would be published (cmdlet errors are non-terminating).
    $ErrorActionPreference = 'Stop'
    $dir = Split-Path -Parent $Path
    if ($dir -and -not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Force -Path $dir | Out-Null }
    $tmp = "$Path.tmp"
    $Journal | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath $tmp -Encoding utf8
    # The three-argument overload replaces the destination atomically
    # (Move-Item -Force deletes, then renames).
    [System.IO.File]::Move($tmp, $Path, $true)
}

function Write-CiLog {
    # One line per state transition; callers never pass a JIT config or
    # token into Message.
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$Path,
        [Parameter(Mandatory)][ValidateSet('info', 'warn', 'error')][string]$Level,
        [Parameter(Mandatory)][AllowEmptyString()][string]$Message
    )
    $dir = Split-Path -Parent $Path
    if ($dir -and -not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Force -Path $dir | Out-Null }
    $line = '{0} [{1}] {2}' -f [datetimeoffset]::Now.ToString('o'), $Level, $Message
    Add-Content -LiteralPath $Path -Value $line -Encoding utf8
}

function Get-OrchestratorLogDate {
    # The local day the daily log file is named by, in the invariant
    # culture: a Hijri or Buddhist year (ar-SA, th-TH) would name a file the
    # retention reads as another date.
    [CmdletBinding()]
    param([Parameter(Mandatory)][datetimeoffset]$Now)
    return $Now.ToLocalTime().ToString('yyyy-MM-dd', [cultureinfo]::InvariantCulture)
}

function Get-OrchestratorLogName {
    # The one statement of the daily log file's name: the loop and the prune
    # task write it, Get-ExpiredLogNames parses it.
    [CmdletBinding()]
    param([Parameter(Mandatory)][datetimeoffset]$Now)
    return ('orchestrator-{0}.log' -f (Get-OrchestratorLogDate -Now $Now))
}

function Get-ExpiredLogNames {
    # Dated orchestrator logs older than the retention, by the local date in
    # the name (Get-OrchestratorLogName names them with the local date).
    # Names that do not parse are kept: a human can decide about those.
    [CmdletBinding()]
    param([string[]]$Names = @(), [Parameter(Mandatory)][string]$Today, [Parameter(Mandatory)][int]$RetentionDays)
    $cutoff = [datetime]::ParseExact($Today, 'yyyy-MM-dd', [cultureinfo]::InvariantCulture).AddDays(-$RetentionDays)
    $expired = @()
    foreach ($name in @($Names)) {
        if ($name -notmatch '^orchestrator-(\d{4}-\d{2}-\d{2})\.log$') { continue }
        $date = [datetime]::MinValue
        if (-not [datetime]::TryParseExact($Matches[1], 'yyyy-MM-dd', [cultureinfo]::InvariantCulture, [System.Globalization.DateTimeStyles]::None, [ref]$date)) { continue }
        if ($date -lt $cutoff) { $expired += $name }
    }
    return @($expired)
}

function Invoke-LogPrune {
    # Once per local day (journal LogsPrunedOn), and at the first tick after
    # a start (the sweep clears the day). A delete that fails is logged and
    # the day still counts as done: the file is tried again tomorrow.
    [CmdletBinding()]
    param([Parameter(Mandatory)]$Config, [Parameter(Mandatory)]$Journal, [Parameter(Mandatory)][hashtable]$Adapters, [Parameter(Mandatory)][string]$Today)
    if ([string]$Journal['LogsPrunedOn'] -eq $Today) { return }
    $names = @(& $Adapters.ListLogs)
    foreach ($name in @(Get-ExpiredLogNames -Names $names -Today $Today -RetentionDays ([int]$Config.LogRetentionDays))) {
        try { & $Adapters.RemoveLog $name; & $Adapters.Log 'info' "logs: removed $name" }
        catch { & $Adapters.Log 'warn' "logs: ${name}: $_" }
    }
    $Journal['LogsPrunedOn'] = $Today
}

# ---- orchestrator state machine (host-only; adapters injected) ----

function Get-FreeSlots {
    [CmdletBinding()]
    param([Parameter(Mandatory)]$Config, [Parameter(Mandatory)]$Journal)
    $used = @{}
    foreach ($vm in $Journal.Vms.Values) {
        # An Off VM waiting to merge its cache (PendingCommit) holds no CPU,
        # memory or address: its slot serves the next job meanwhile.
        if ($vm.Contains('PendingCommit') -and $vm['PendingCommit']) { continue }
        $used[[string]$vm.Slot] = $true
    }
    $free = @()
    foreach ($slot in @($Config.Slots | Sort-Object { [int]$_.Index })) {
        if (-not $used.ContainsKey([string]$slot.Index)) { $free += $slot }
    }
    return @($free)
}

function ConvertTo-StateTime {
    # Invariant culture: a calendar or time separator of the host's locale
    # would publish a state the router cannot parse.
    param([Parameter(Mandatory)][datetimeoffset]$Value)
    return $Value.ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ', [cultureinfo]::InvariantCulture)
}

function Get-PublishedState {
    # The state the router reads (overflow spec §4): the heartbeat, the
    # slots the host can serve with (a VM in teardown holds one it cannot),
    # every VM that holds a slot with its provisioning time, and the jobs it
    # would admit with unlimited slots, in the order given, which is the
    # admission order the router replays (admission counts the ones whose
    # run is still unknown among them). A PendingCommit VM is
    # Off and holds no slot (Get-FreeSlots agrees).
    [CmdletBinding()]
    param([Parameter(Mandatory)]$Config, [Parameter(Mandatory)]$Journal, [object[]]$Queued = @(), [Parameter(Mandatory)][datetimeoffset]$Now)
    $held = 0
    $holding = @()
    foreach ($vm in @($Journal.Vms.Values)) {
        if ($vm.Contains('PendingCommit') -and $vm['PendingCommit']) { continue }
        if ([string]$vm['Phase'] -eq 'discarding') { $held++; continue }
        $holding += [pscustomobject]@{ Lane = [string]$vm['Lane']; Since = ConvertTo-DateTimeOffset -Value $vm['StartedAt'] }
    }
    # Ordered by instant, never by text: a journal round trip turns the
    # times into [datetime], whose text order is not their order in time.
    $running = @()
    foreach ($entry in @($holding | Sort-Object Since, Lane)) {
        $running += [ordered]@{ lane = $entry.Lane; since = ConvertTo-StateTime $entry.Since }
    }
    $slots = @($Config.Slots).Count - $held
    # Not $queued: PowerShell names ignore case, so it would be $Queued, the parameter.
    $waiting = @()
    foreach ($job in @($Queued)) {
        $waiting += [ordered]@{ lane = [string]$job.Lane; since = ConvertTo-StateTime $job.CreatedAt }
    }
    # Not serving while the breaker is tripped (OR-D4): the router then
    # sends every lane to the vendor instead of queueing on a failing host.
    $serving = ($slots -ge 1) -and (Test-HostServing -Config $Config -Journal $Journal -Now $Now)
    return [ordered]@{ v = 1; at = ConvertTo-StateTime $Now; serving = $serving; slots = [int]$slots; running = @($running); queued = @($waiting) }
}

function Publish-HomeState {
    # Once per change, and at least once a minute as a heartbeat; a failed
    # write is logged and never stops the tick (the router treats a stale
    # state as a dead host, the conservative outcome), and the next attempt
    # waits until that failure (PublishFailedAt) is a minute old, whatever
    # changed meanwhile. A PublishedAt that does not parse (a hand-edited
    # journal) counts as never published: the next publish overwrites it, so
    # it cannot stop publishing.
    [CmdletBinding()]
    param([Parameter(Mandatory)]$Journal, [Parameter(Mandatory)][hashtable]$Adapters, [Parameter(Mandatory)]$State, [Parameter(Mandatory)][datetimeoffset]$Now)
    if (Test-RecentlyAt -Value $Journal['PublishFailedAt'] -Now $Now -WithinSeconds 60) { return }
    $json = $State | ConvertTo-Json -Compress -Depth 5
    $previous = [string]$Journal['PublishedState']
    $fresh = Test-RecentlyAt -Value $Journal['PublishedAt'] -Now $Now -WithinSeconds 60
    # The heartbeat field alone differs every tick: compare without it.
    $sameButTime = $previous -and (($previous -replace '"at":"[^"]*"', '') -eq ($json -replace '"at":"[^"]*"', ''))
    if ($sameButTime -and $fresh) { return }
    try {
        & $Adapters.PublishState $json
        $Journal['PublishedState'] = $json
        $Journal['PublishedAt'] = $Now.ToString('o')
        $Journal['PublishFailedAt'] = $null
    } catch {
        Write-PublishFailure -Journal $Journal -Adapters $Adapters -Now $Now -Level 'warn' -Failure $_
    }
}

function Write-PublishFailure {
    # One log line a minute (PublishFailedAt) for a publish that keeps
    # failing, whether the write failed or the state could not be built.
    # It runs inside the tick's last catch, so it never throws: a value that
    # does not parse (a hand-edited journal) counts as no earlier failure.
    [CmdletBinding()]
    param([Parameter(Mandatory)]$Journal, [Parameter(Mandatory)][hashtable]$Adapters, [Parameter(Mandatory)][datetimeoffset]$Now, [Parameter(Mandatory)][string]$Level, [Parameter(Mandatory)]$Failure)
    if (Test-RecentlyAt -Value $Journal['PublishFailedAt'] -Now $Now -WithinSeconds 60) { return }
    $Journal['PublishFailedAt'] = $Now.ToString('o')
    & $Adapters.Log $Level "publish: $Failure"
}

function Remove-ActiveVm {
    # Every failure path: deregister, power off, drop the cache fork,
    # optionally schedule a retry, then delete the VM. Never commits. If
    # the delete fails, the entry stays in phase 'discarding' (its slot
    # stays held) and Update-ActiveVm finishes the teardown on a later
    # tick; the retry is registered here, once, before that can happen.
    # Every adapter call is voided: admission calls this, and admission's
    # output is the queue it publishes.
    [CmdletBinding()]
    param($Config, $Journal, [hashtable]$Adapters, [string]$Name, [string]$Reason, [bool]$Retry, [datetimeoffset]$Now)
    $vm = $Journal.Vms[$Name]
    $null = & $Adapters.Log 'warn' "${Name}: discard ($Reason)"
    if ($vm.RunnerId) { try { $null = & $Adapters.RemoveRunner $vm.RunnerId } catch { $null = & $Adapters.Log 'warn' "${Name}: RemoveRunner: $_" } }
    try { $null = & $Adapters.StopVmForce $Name } catch { $null = & $Adapters.Log 'warn' "${Name}: StopVmForce: $_" }
    if ($vm.CachePath) { try { $null = & $Adapters.DiscardCache $vm.CachePath } catch { $null = & $Adapters.Log 'warn' "${Name}: DiscardCache: $_" } }
    if ($Retry -and $vm.JobId) {
        Register-JobRetry -Retries $Journal.Retries -JobId ([int64]$vm.JobId) -Now $Now -BackoffSeconds ([int]$Config.RetryBackoffSeconds)
        Register-HostFailure -Config $Config -Journal $Journal -Adapters $Adapters -Reason $Reason -Now $Now
    }
    try {
        $null = & $Adapters.RemoveVm $Name $vm.Dir
    } catch {
        $null = & $Adapters.Log 'error' "${Name}: teardown failed, will retry: $_"
        $vm.Phase = 'discarding'
        return
    }
    $Journal.Vms.Remove($Name)
}

function Remove-UnclaimedVm {
    # The one way an unclaimed VM is given up (#2134): its runner first,
    # then the VM. The caller has just read the runner idle and the job not
    # on it, but a job can still start on the runner before the VM goes.
    # GitHub has been seen to refuse (422) the delete of a runner that is
    # running a job; its REST docs do not say so. That refusal is what
    # makes the delete the check that cannot race: once it succeeds no job
    # can start on the runner and the VM can go; when it throws, refused or
    # not answered, the VM stays and a later check reads the runner again.
    # A runner GitHub no longer has ($null from GetRunner) is left to
    # Remove-ActiveVm.
    [CmdletBinding()]
    param($Config, $Journal, [hashtable]$Adapters, [string]$Name, $Runner, [string]$Reason, [bool]$Retry, [datetimeoffset]$Now)
    $vm = $Journal.Vms[$Name]
    if ($null -ne $Runner -and $vm.RunnerId) {
        try {
            $null = & $Adapters.RemoveRunner $vm.RunnerId
        } catch {
            & $Adapters.Log 'warn' "${Name}: $Reason, but GitHub did not confirm the delete of its runner, so the VM stays: $_"
            return
        }
        $vm.RunnerId = $null
    }
    Remove-ActiveVm -Config $Config -Journal $Journal -Adapters $Adapters -Name $Name -Reason $Reason -Retry $Retry -Now $Now
}

function Test-SiblingRunning {
    # Merge-VHD cannot write a cache parent while another VM holds a child
    # of it open, so a commit waits until every same-lane sibling is Off.
    [CmdletBinding()]
    param($Journal, [hashtable]$Adapters, [string]$Name, [string]$Lane)
    foreach ($other in @($Journal.Vms.Values)) {
        if ($other.Name -eq $Name -or $other.Lane -ne $Lane -or -not $other.CachePath) { continue }
        if ((& $Adapters.GetVmState $other.Name) -ne 'Off') { return $other.Name }
    }
    return $null
}

$script:AcceptanceLanes = 'rust', 'app', 'model', 'shell'

function Register-GoldenAcceptance {
    # Facts only (overflow spec OR-D7): a green job on a VM provisioned after
    # the golden's seal vouches for its lane on that image. A new seal starts
    # over. Stamps are compared as instants: a journal round trip turns them
    # into [datetime]. Deletion is decided elsewhere, by Test-GoldenPrevRemovable.
    [CmdletBinding()]
    param([Parameter(Mandatory)]$Journal, [Parameter(Mandatory)][hashtable]$Adapters, [Parameter(Mandatory)]$Vm)
    $stamp = & $Adapters.GetGoldenStamp
    if (-not $stamp) { return }
    $sealed = ConvertTo-DateTimeOffset -Value $stamp
    $accepted = $Journal['GoldenAccepted']
    if ($null -eq $accepted -or (ConvertTo-DateTimeOffset -Value $accepted['Golden']) -ne $sealed) {
        $accepted = @{ Golden = [string]$stamp; Lanes = @(); Complete = $false }
        $Journal['GoldenAccepted'] = $accepted
    }
    if ((ConvertTo-DateTimeOffset -Value $Vm.StartedAt) -le $sealed) { return }
    if (@($accepted['Lanes']) -notcontains [string]$Vm.Lane) { $accepted['Lanes'] = @(@($accepted['Lanes']) + [string]$Vm.Lane) }
    if ($accepted['Complete']) { return }
    foreach ($lane in $script:AcceptanceLanes) { if (@($accepted['Lanes']) -notcontains $lane) { return } }
    $accepted['Complete'] = $true
    & $Adapters.Log 'info' "golden: $($script:AcceptanceLanes[0..2] -join ', ') and $($script:AcceptanceLanes[3]) are green on the current image"
}

function Test-GoldenPrevRemovable {
    # The one statement of when the previous image may go: the acceptance is
    # of THIS image (stamps equal as instants), this image is sealed, every
    # lane vouched, and no VM directory predates the seal.
    [CmdletBinding()]
    param($Accepted, [AllowNull()][string]$CurrentStamp, [bool]$CurrentSealed, [string[]]$VmCreationTimes = @(), [string[]]$Lanes = $script:AcceptanceLanes)
    if ($null -eq $Accepted -or -not $CurrentStamp -or -not $CurrentSealed) { return $false }
    if ($null -eq $Accepted['Golden']) { return $false }
    $sealed = ConvertTo-DateTimeOffset -Value $CurrentStamp
    if ((ConvertTo-DateTimeOffset -Value $Accepted['Golden']) -ne $sealed) { return $false }
    foreach ($lane in $Lanes) { if (@($Accepted['Lanes']) -notcontains $lane) { return $false } }
    foreach ($created in @($VmCreationTimes)) { if ((ConvertTo-DateTimeOffset -Value $created) -le $sealed) { return $false } }
    return $true
}

function Complete-ActiveVm {
    # The VM reached Off and the loop did not force it off. Ask GitHub what
    # ran, then commit or discard. An API failure propagates: the entry
    # stays in the journal and the next tick tries again (never orphan,
    # never commit blindly). GitHub's record can lag the guest's shutdown,
    # so a job not yet completed gets up to six ticks (SettleWaits) before
    # the predicate runs on whatever GitHub reports then. A commit that
    # must wait for a same-lane sibling is remembered as PendingCommit so
    # later ticks skip the API lookups. Off with no job resolved means the
    # guest never ran one (a bootstrap failure): the runner is freed and
    # the job retried with back-off, so a broken image cannot provision VMs
    # in a tight loop. A runner seen busy (Claimed) did run a job, one the
    # host cannot resolve: the image works, so no retry is struck against
    # the job the VM was provisioned for.
    [CmdletBinding()]
    param($Config, $Journal, [hashtable]$Adapters, [string]$Name, [datetimeoffset]$Now)
    $vm = $Journal.Vms[$Name]
    if ($vm.PendingCommit) {
        $sibling = Test-SiblingRunning -Journal $Journal -Adapters $Adapters -Name $Name -Lane $vm.Lane
        if ($sibling) { return }
        $parentGeneration = [int](& $Adapters.GetGeneration $vm.Lane)
        if ($parentGeneration -eq [int]$vm.ForkGeneration) {
            $generation = & $Adapters.CommitCache $vm.Lane $vm.CachePath
            & $Adapters.Log 'info' "${Name}: commit $($vm.Lane) generation $generation (after waiting for a sibling)"
            try { Register-GoldenAcceptance -Journal $Journal -Adapters $Adapters -Vm $vm } catch { & $Adapters.Log 'warn' "golden: $_" }
        } else {
            & $Adapters.DiscardCache $vm.CachePath
            & $Adapters.Log 'info' "${Name}: discard (generation moved while waiting: fork $($vm.ForkGeneration), parent $parentGeneration)"
        }
        & $Adapters.RemoveVm $Name $vm.Dir
        $Journal.Vms.Remove($Name)
        return
    }
    # The runner carries its lane's label only, so a seen job of another
    # lane cannot have taken it: those are never looked up (API budget).
    $candidates = @()
    foreach ($key in @($Journal.SeenJobs.Keys)) {
        $seen = $Journal.SeenJobs[$key]
        if ($null -ne $seen -and [string]$seen['Lane'] -ceq [string]$vm.Lane) { $candidates += [int64]$key }
    }
    $job = Resolve-RunnerJob -RunnerName $Name -AdmittedJobId ([int64]$vm.JobId) -CandidateJobIds $candidates -GetJob $Adapters.GetJob
    if ($null -eq $job) {
        $seenBusy = [bool]$vm['Claimed']
        if ($seenBusy) {
            & $Adapters.Log 'warn' "${Name}: shut down without a job the host can resolve, although its runner was seen busy; no retry"
        } else {
            # The guest's slate.error was kept by Update-ActiveVm while the VM ran.
            # One last read is only a fallback (Hyper-V has no guest items for an
            # Off VM, so it normally finds nothing); it never stops the teardown.
            $guestError = [string]$vm['GuestError']
            if (-not $guestError) {
                try { $guestError = [string](& $Adapters.GetGuestError $Name) } catch { $guestError = '' }
            }
            & $Adapters.Log 'warn' "${Name}: shut down without running a job (guest bootstrap failure?) guest error: $guestError"
        }
        if ($vm.RunnerId) { try { & $Adapters.RemoveRunner $vm.RunnerId } catch { & $Adapters.Log 'warn' "${Name}: RemoveRunner: $_" } }
        if ($vm.CachePath) { & $Adapters.DiscardCache $vm.CachePath }
        & $Adapters.RemoveVm $Name $vm.Dir
        if (-not $seenBusy) {
            Register-JobRetry -Retries $Journal.Retries -JobId ([int64]$vm.JobId) -Now $Now -BackoffSeconds ([int]$Config.RetryBackoffSeconds)
            Register-HostFailure -Config $Config -Journal $Journal -Adapters $Adapters -Reason 'shut down without running a job' -Now $Now
        }
        $Journal.Vms.Remove($Name)
        return
    }
    $status = ''
    if ($job.PSObject.Properties['status']) { $status = [string]$job.status }
    if ($status -cne 'completed' -and [int]$vm['SettleWaits'] -lt 6) {
        $vm['SettleWaits'] = [int]$vm['SettleWaits'] + 1
        if ([int]$vm['SettleWaits'] -eq 1) {
            & $Adapters.Log 'info' "${Name}: job $($job.id) is $status on GitHub while its VM is off; waiting up to 6 ticks for it to complete"
        }
        return
    }
    # Whatever the job's conclusion, a runner ran it: the host works. Once
    # per VM: a teardown that keeps throwing below brings this VM back
    # every tick, and that must not keep forgetting the failures beside it.
    if (-not [bool]$vm['Claimed']) {
        $vm['Claimed'] = $true
        Register-HostSuccess -Journal $Journal -Adapters $Adapters -Lane ([string]$vm['Lane'])
    }
    if ($null -ne $job -and [string]$job.conclusion -eq 'success') {
        try { Register-GoldenAcceptance -Journal $Journal -Adapters $Adapters -Vm $vm } catch { & $Adapters.Log 'warn' "golden: $_" }
    }
    $run = $null
    if ($null -ne $job) { $run = & $Adapters.GetRun ([int64]$job.run_id) }
    if ($vm.CachePath) {
        $parentGeneration = [int](& $Adapters.GetGeneration $vm.Lane)
        $decision = Test-CommitEligible -Job $job -Run $run -RunnerName $Name -ForcedOff $false `
            -ParentGeneration $parentGeneration -ForkGeneration ([int]$vm.ForkGeneration) `
            -TrustedRepo $Config.TrustedRepo -TrustedBranch $Config.TrustedBranch -TrustedEvents @($Config.TrustedEvents)
        if ($decision.Eligible) {
            $sibling = Test-SiblingRunning -Journal $Journal -Adapters $Adapters -Name $Name -Lane $vm.Lane
            if ($sibling) {
                $vm.PendingCommit = $true
                if ($null -ne $job) { $Journal.SeenJobs.Remove([string]$job.id) }
                & $Adapters.Log 'info' "${Name}: commit of $($vm.Lane) waits until sibling $sibling is off"
                return
            }
            $generation = & $Adapters.CommitCache $vm.Lane $vm.CachePath
            & $Adapters.Log 'info' "${Name}: commit $($vm.Lane) generation $generation ($($decision.Reason))"
        } else {
            & $Adapters.DiscardCache $vm.CachePath
            & $Adapters.Log 'info' "${Name}: discard ($($decision.Reason))"
        }
    } else {
        $outcome = 'no job resolved'
        if ($null -ne $job) { $outcome = "conclusion: $($job.conclusion)" }
        & $Adapters.Log 'info' "${Name}: done, lane $($vm.Lane) has no cache ($outcome)"
    }
    & $Adapters.RemoveVm $Name $vm.Dir
    if ($null -ne $job) { $Journal.SeenJobs.Remove([string]$job.id) }
    $Journal.Vms.Remove($Name)
}

function Update-ActiveVm {
    [CmdletBinding()]
    param($Config, $Journal, [hashtable]$Adapters, [string]$Name, [datetimeoffset]$Now)
    $vm = $Journal.Vms[$Name]
    if ($vm.Phase -eq 'discarding') {
        # An earlier teardown could not delete the VM: finish it. The
        # runner and the retry were handled then. This VM never settles
        # or commits, and its slot stays held until it is gone. A VM that
        # Hyper-V no longer has is dropped as it is; the CleanVmDirs of
        # the startup sweep removes any directory left behind.
        $state = & $Adapters.GetVmState $Name
        if ($state -eq 'Missing') {
            $Journal.Vms.Remove($Name)
            & $Adapters.Log 'info' "${Name}: teardown finished (the VM is gone)"
            return
        }
        if ($state -eq 'Unknown') {
            & $Adapters.Log 'warn' "${Name}: Hyper-V did not answer; the teardown waits for the next tick"
            return
        }
        try {
            & $Adapters.StopVmForce $Name
            & $Adapters.RemoveVm $Name $vm.Dir
        } catch {
            & $Adapters.Log 'error' "${Name}: teardown failed, will retry: $_"
            return
        }
        $Journal.Vms.Remove($Name)
        & $Adapters.Log 'info' "${Name}: teardown finished"
        return
    }
    $state = & $Adapters.GetVmState $Name
    if ($state -eq 'Unknown') {
        & $Adapters.Log 'warn' "${Name}: Hyper-V did not answer; leaving the VM alone until the next tick"
        return
    }
    if ($state -eq 'Off') {
        Complete-ActiveVm -Config $Config -Journal $Journal -Adapters $Adapters -Name $Name -Now $Now
        return
    }
    if ($state -ne 'Running') {
        Remove-ActiveVm -Config $Config -Journal $Journal -Adapters $Adapters -Name $Name -Reason "vm state $state" -Retry $true -Now $Now
        return
    }
    if (($vm.Phase -eq 'provisioned' -or $vm.Phase -eq 'handed') -and -not $vm.Claimed) {
        # A failed guest bootstrap publishes slate.error and stays up 30 s;
        # Hyper-V exposes guest KVP items only while the VM runs, so keep it
        # now for the settle log. Best effort, never fatal. Once the runner
        # is claimed the bootstrap is behind it, so the WMI read stops. Index
        # syntax: a missing key would throw under strict mode as a property.
        try { $guestError = & $Adapters.GetGuestError $Name } catch { $guestError = $null }
        if ($guestError -and [string]$guestError -ne [string]$vm['GuestError']) {
            $vm['GuestError'] = [string]$guestError
            & $Adapters.Log 'warn' "${Name}: guest reports: $guestError"
        }
    }
    $startedAt = ConvertTo-DateTimeOffset -Value $vm.StartedAt
    if ($vm.Phase -eq 'provisioned') {
        $heartbeat = & $Adapters.GetHeartbeat $Name
        if ($heartbeat -eq 'OK') {
            # The handoff is not retryable in place: AddKvpItems rejects
            # keys that already exist and a second registration would leak
            # a JIT runner per tick. Any failure discards this VM and
            # schedules the job for a fresh one.
            try {
                $registration = & $Adapters.NewJitRunner $Name @("slate-win-$($vm.Lane)")
                $vm.RunnerId = $registration.RunnerId
                $items = Split-KvpChunks -Text ([string]$registration.EncodedJitConfig)
                $items['slate.lane'] = [string]$vm.Lane
                $items['slate.ip'] = [string]$vm.SlotIp
                $items['slate.gateway'] = [string]$Config.Gateway
                $items['slate.prefix'] = [string]$Config.PrefixLength
                $items['slate.dns'] = [string]$Config.Dns
                $items['slate.cache'] = $(if ($vm.CachePath) { '1' } else { '0' })
                $items['slate.job'] = [string]$vm.JobId
                & $Adapters.SendKvp $Name $items
            } catch {
                & $Adapters.Log 'error' "${Name}: handoff failed: $_"
                Remove-ActiveVm -Config $Config -Journal $Journal -Adapters $Adapters -Name $Name -Reason 'handoff failed' -Retry $true -Now $Now
                return
            }
            $vm.Phase = 'handed'
            $vm.HandedAt = $Now.ToString('o')
            & $Adapters.Log 'info' "${Name}: handed off (runner $($registration.RunnerId), job $($vm.JobId))"
        } elseif ($Now -ge $startedAt.AddSeconds([int]$Config.HeartbeatTimeoutSeconds)) {
            Remove-ActiveVm -Config $Config -Journal $Journal -Adapters $Adapters -Name $Name -Reason 'no heartbeat' -Retry $true -Now $Now
        }
        return
    }
    $maxMinutes = [int]$Config.Lanes[$vm.Lane].MaxMinutes
    if (Test-VmExpired -StartedAt $startedAt -MaxMinutes $maxMinutes -Now $Now) {
        & $Adapters.Log 'error' "${Name}: expired after $maxMinutes min + grace; forcing off"
        Remove-ActiveVm -Config $Config -Journal $Journal -Adapters $Adapters -Name $Name -Reason "expired after $maxMinutes min + grace" -Retry $false -Now $Now
        return
    }
    if (-not $vm.Claimed) {
        $handedAt = ConvertTo-DateTimeOffset -Value $vm.HandedAt
        $waited = ($Now - $handedAt).TotalSeconds
        $timeout = [int]$Config.UnclaimedTimeoutSeconds
        # The pickup deadline (#2134), counted from provisioning as the
        # expiry above is: a job not started by then gives its VM up, so the
        # latest pickup plus a routed job's timeout-minutes stays inside
        # MaxMinutes plus the grace. A config without it (a hand-built one;
        # Get-CiHostConfig defaults it) has no deadline.
        $deadline = [int]$Config['PickupDeadlineMinutes']
        $deadlineAt = $startedAt.AddMinutes($deadline)
        $due = $deadline -ge 1 -and $Now -ge $deadlineAt
        if ($due -or $waited -ge $timeout) {
            # Once a minute, not every tick: nothing changes between ticks and
            # each check is two API calls (ClaimCheckedAt; index syntax, see
            # above; a value that does not parse counts as never checked).
            # The first check at or after the deadline does not wait for the
            # gate, so the deadline holds to the tick; after it, once a minute
            # again, so a delete GitHub keeps refusing, or an API that does
            # not answer, costs a check a minute, not one a tick.
            $gateShut = Test-RecentlyAt -Value $vm['ClaimCheckedAt'] -Now $Now -WithinSeconds 60
            # A value the gate read is one that parses, so this cannot throw.
            if ($gateShut -and $due) { $gateShut = (ConvertTo-DateTimeOffset -Value $vm['ClaimCheckedAt']) -ge $deadlineAt }
            if ($gateShut) { return }
            $vm['ClaimCheckedAt'] = $Now.ToString('o')
            $runner = & $Adapters.GetRunner $vm.RunnerId
            if ($null -ne $runner -and $runner.busy) {
                $vm.Claimed = $true
                & $Adapters.Log 'info' "${Name}: claimed"
                Register-HostSuccess -Journal $Journal -Adapters $Adapters -Lane ([string]$vm['Lane'])
                return
            }
            $job = & $Adapters.GetJob ([int64]$vm.JobId)
            if ($null -ne $job -and [string]::Equals([string]$job.runner_name, $Name, [System.StringComparison]::Ordinal)) {
                # Running or already completed on this runner: the VM is on
                # its way to Off, so settle it then (a completed single-use
                # runner is already deleted and would otherwise look unclaimed).
                $vm.Claimed = $true
                & $Adapters.Log 'info' "${Name}: claimed (job $($job.status) on this runner)"
                Register-HostSuccess -Journal $Journal -Adapters $Adapters -Lane ([string]$vm['Lane'])
                return
            }
            if ($null -eq $job -or $job.status -ne 'queued') {
                Remove-UnclaimedVm -Config $Config -Journal $Journal -Adapters $Adapters -Name $Name -Runner $runner -Reason 'unclaimed and the admitted job is no longer queued' -Retry $false -Now $Now
            } elseif ($due) {
                Remove-UnclaimedVm -Config $Config -Journal $Journal -Adapters $Adapters -Name $Name -Runner $runner -Reason "not started within $deadline min of provisioning" -Retry $true -Now $Now
            } elseif ($waited -ge 3 * $timeout) {
                # Reached only with a deadline set past three timeouts.
                Remove-UnclaimedVm -Config $Config -Journal $Journal -Adapters $Adapters -Name $Name -Runner $runner -Reason 'unclaimed while the job stays queued' -Retry $true -Now $Now
            }
        }
    }
}

function Update-SeenJob {
    # A lane job's SeenJobs entry (created on first sight; an older entry
    # gains Foreign, Repo and RunCheckedAt), and while its run is unknown
    # (Foreign $null), one read of the run at most once a minute
    # (RunCheckedAt; a value that does not parse counts as never checked),
    # whose answer is remembered as Foreign, with the run's head repository
    # as Repo ('' when GitHub names none), and never read again. Admission
    # and the handoff reconciliation both learn a job's run through here.
    # Returns, for the caller's log: Seen (the entry), Learned (this call
    # read the run), Run (that run), Failure (the error of a read that
    # failed now) and FirstTry (no earlier read was recorded).
    [CmdletBinding()]
    param([Parameter(Mandatory)]$Config, [Parameter(Mandatory)]$Journal, [Parameter(Mandatory)][hashtable]$Adapters, [Parameter(Mandatory)]$Job, [Parameter(Mandatory)][datetimeoffset]$Now)
    $key = [string]$Job.JobId
    if (-not $Journal.SeenJobs.Contains($key)) {
        $Journal.SeenJobs[$key] = @{ RunId = [int64]$Job.RunId; Lane = $Job.Lane; FirstSeenAt = $Now.ToString('o'); Foreign = $null; Repo = $null; RunCheckedAt = $null }
    }
    $seen = $Journal.SeenJobs[$key]
    if (-not $seen.Contains('Foreign')) { $seen['Foreign'] = $null; $seen['RunCheckedAt'] = $null }
    if (-not $seen.Contains('Why')) { $seen['Why'] = $null }
    if (-not $seen.Contains('Repo')) { $seen['Repo'] = $null }
    $result = [pscustomobject]@{ Seen = $seen; Learned = $false; Run = $null; Failure = $null; FirstTry = $false }
    if ($null -ne $seen['Foreign']) { return $result }
    $checked = $seen['RunCheckedAt']
    if (Test-RecentlyAt -Value $checked -Now $Now -WithinSeconds 60) { return $result }
    $seen['RunCheckedAt'] = $Now.ToString('o')
    $result.FirstTry = -not $checked
    try {
        $result.Run = & $Adapters.GetRun ([int64]$Job.RunId)
        $seen['Repo'] = Get-RunRepository -Run $result.Run
        $refusal = Get-RunRefusal -Run $result.Run -TrustedRepo $Config.TrustedRepo -PolicyOnlyActors @($Config.PolicyOnlyActors)
        $seen['Foreign'] = [bool]$refusal
        $seen['Why'] = if ($refusal) { $refusal } else { $null }
        $result.Learned = $true
    } catch {
        $result.Failure = $_
    }
    return $result
}

function Invoke-Admission {
    [CmdletBinding()]
    param($Config, $Journal, [hashtable]$Adapters, [datetimeoffset]$Now)
    $raw = @(& $Adapters.GetLaneJobs)
    $queued = @(Select-QueuedLaneJobs -Jobs $raw -Lanes @($Config.Lanes.Keys))
    # Only this repository's runs get a VM (overflow spec OR-D5): a fork
    # pull request runs its own workflow file and can name the home label,
    # so the check lives here, where the fork cannot edit it. Each job's run
    # is read once and remembered; a read that fails is retried once a
    # minute and logged on its first failure, and the job waits meanwhile.
    # A job whose run is still unknown is never admitted but counts in the
    # published queue (the conservative direction: the router must not see
    # a slot free that this job will take once its run is read).
    $admissible = @()
    $publishable = @()
    foreach ($q in $queued) {
        $check = Update-SeenJob -Config $Config -Journal $Journal -Adapters $Adapters -Job $q -Now $Now
        if ($check.Failure -and $check.FirstTry) {
            & $Adapters.Log 'warn' "admission: job $($q.JobId): run $($q.RunId) could not be read: $($check.Failure)"
        }
        if ($check.Learned -and $check.Seen['Foreign']) {
            $why = if ($check.Seen['Why']) { [string]$check.Seen['Why'] } else { 'not the trusted repository' }
            & $Adapters.Log 'warn' "admission: skipped job $($q.JobId) of $(Format-RunRepository -Run $check.Run) ($why)"
        }
        if ($check.Seen['Foreign'] -eq $false) { $admissible += $q }
        if ($check.Seen['Foreign'] -ne $true) { $publishable += $q }
    }
    # GitHub hands a runner whichever queued job matches its label first,
    # not the job this host provisioned the VM for. A handed VM whose
    # runner the listing shows on another job is claimed by that job, and
    # the job it was provisioned for is still queued and free to get a VM
    # of its own. Without this, two model shards queued together ran one
    # after the other: the second was held as "already has a VM" until the
    # first VM, which had taken it, finished. The jobs on the host's
    # runners come from the whole listing, not the lane-filtered queue: a
    # job without a lane label can take a runner too (overflow spec §7).
    $onRunners = @(Select-HostRunnerJobs -Jobs $raw -RunnerNames @($Journal.Vms.Keys) -Lanes @($Config.Lanes.Keys))
    foreach ($name in @($Journal.Vms.Keys)) {
        $vm = $Journal.Vms[$name]
        if ($vm.Phase -ne 'handed') { continue }
        $running = @($onRunners | Where-Object { [string]::Equals($_.RunnerName, $name, [System.StringComparison]::Ordinal) })
        if ($running.Count -eq 0) { continue }
        $job = $running[0]
        if ([int64]$job.JobId -ne [int64]$vm.JobId) {
            # Not the job it was provisioned for. A job without a lane label
            # is never one this host would admit, whatever its run. For a
            # lane job the answer remembered on SeenJobs comes first; an
            # unknown run is read at most once a minute, each failed read is
            # logged, and the VM is left alone until the answer is known.
            $evict = $true
            $repo = Format-RunRepository -Run $null
            $why = 'not the trusted repository'
            if ($job.Lane) {
                $check = Update-SeenJob -Config $Config -Journal $Journal -Adapters $Adapters -Job $job -Now $Now
                if ($check.Failure) { & $Adapters.Log 'warn' "handoff: ${name}: run $($job.RunId) of job $($job.JobId) could not be read: $($check.Failure)" }
                if ($null -eq $check.Seen['Foreign']) { continue }
                $evict = [bool]$check.Seen['Foreign']
                # The repository and the reason remembered with the answer
                # name them in the log: the run is never read again for that.
                if ($check.Seen['Repo']) { $repo = [string]$check.Seen['Repo'] }
                if ($check.Seen['Why']) { $why = [string]$check.Seen['Why'] }
            } else {
                # A job without a lane label has no SeenJobs entry: its run is
                # read here, only to name the repository, so a failed read
                # never delays forcing the VM off. The log says what is true:
                # it goes for the label, unless its run is read as foreign.
                $run = $null
                try { $run = & $Adapters.GetRun ([int64]$job.RunId) } catch { $run = $null }
                $repo = Format-RunRepository -Run $run
                $refusal = if ($null -eq $run) { '' } else { Get-RunRefusal -Run $run -TrustedRepo $Config.TrustedRepo -PolicyOnlyActors @($Config.PolicyOnlyActors) }
                $why = if ($refusal) { $refusal } else { 'no lane label' }
            }
            if ($evict) {
                & $Adapters.Log 'warn' "handoff: ${name} runs job $($job.JobId) of $repo ($why); forcing it off"
                Register-HostSuccess -Journal $Journal -Adapters $Adapters -Lane ([string]$vm['Lane'])
                Remove-ActiveVm -Config $Config -Journal $Journal -Adapters $Adapters -Name $name -Reason "runner taken by job $($job.JobId) of $repo ($why)" -Retry $false -Now $Now
                continue
            }
            & $Adapters.Log 'info' "${name}: runs job $($job.JobId), not job $($vm.JobId) it was provisioned for, which stays queued for a VM of its own"
            $vm.JobId = [int64]$job.JobId
            $vm.RunId = [int64]$job.RunId
        }
        if (-not $vm.Claimed) {
            $vm.Claimed = $true
            & $Adapters.Log 'info' "${name}: claimed (job $($job.JobId) in progress)"
            Register-HostSuccess -Journal $Journal -Adapters $Adapters -Lane ([string]$vm['Lane'])
        }
    }
    foreach ($key in @($Journal.SeenJobs.Keys)) {
        $seen = ConvertTo-DateTimeOffset -Value $Journal.SeenJobs[$key].FirstSeenAt
        if ($Now -gt $seen.AddHours(24)) { $Journal.SeenJobs.Remove($key) }
    }
    # A retry entry outlives its job by at most a day: GitHub drops a job
    # from the queue after 24 h, so an older entry can only block a job id
    # that no longer exists and grow the journal.
    foreach ($key in @($Journal.Retries.Keys)) {
        $next = ConvertTo-DateTimeOffset -Value $Journal.Retries[$key]['NextAt']
        if ($Now -gt $next.AddHours(24)) { $Journal.Retries.Remove($key) }
    }
    $free = @(Get-FreeSlots -Config $Config -Journal $Journal)
    $admit = @(Select-JobsToAdmit -Candidates $admissible -ActiveVms $Journal.Vms -FreeSlots $free.Count -Retries $Journal.Retries -Now $Now -RetryCap ([int]$Config.RetryCap))
    for ($i = 0; $i -lt $admit.Count; $i++) {
        $job = $admit[$i]
        $slot = $free[$i]
        $name = New-RunnerName -Lane $job.Lane
        try {
            $created = & $Adapters.NewVm $name $job.Lane
            $Journal.Vms[$name] = @{
                Name = $name; Lane = $job.Lane; Slot = [int]$slot.Index; SlotIp = [string]$slot.Ip
                JobId = [int64]$job.JobId; RunId = [int64]$job.RunId
                Dir = [string]$created.Dir; CachePath = $created.CachePath; ForkGeneration = [int]$created.ForkGeneration
                Phase = 'provisioned'; StartedAt = $Now.ToString('o'); HandedAt = $null; RunnerId = $null; Claimed = $false; PendingCommit = $false
                GuestError = $null; SettleWaits = 0; ClaimCheckedAt = $null
            }
            # Voided, as in Remove-ActiveVm: this function's output is the queue it publishes.
            $null = & $Adapters.StartVm $name
            & $Adapters.Log 'info' "${name}: provisioned for job $($job.JobId) (lane $($job.Lane), slot $($slot.Index), fork generation $($created.ForkGeneration))"
        } catch {
            & $Adapters.Log 'error' "${name}: provisioning failed: $_"
            if ($Journal.Vms.Contains($name)) {
                Remove-ActiveVm -Config $Config -Journal $Journal -Adapters $Adapters -Name $name -Reason 'provisioning failed' -Retry $true -Now $Now
            } else {
                Register-JobRetry -Retries $Journal.Retries -JobId ([int64]$job.JobId) -Now $Now -BackoffSeconds ([int]$Config.RetryBackoffSeconds)
                Register-HostFailure -Config $Config -Journal $Journal -Adapters $Adapters -Reason 'provisioning failed' -Now $Now
                try { $null = & $Adapters.RemoveVm $name (Join-WinPath $Config.VmDir $name) } catch { & $Adapters.Log 'warn' "${name}: RemoveVm: $_" }
            }
        }
    }
    return @(Select-JobsToAdmit -Candidates $publishable -ActiveVms $Journal.Vms -FreeSlots ([int]::MaxValue) -Retries $Journal.Retries -Now $Now -RetryCap ([int]$Config.RetryCap))
}

function Invoke-OrchestratorTick {
    # One pass: advance or settle every active VM, admit queued jobs, then
    # publish the pool's state for the router (overflow spec §4). A failure
    # in one VM never blocks the others. A discovery failure means no
    # admission this tick, and no publish either: the last state ages into
    # stale, so a host that cannot list or admit routes away by itself
    # instead of looking idle. A state that cannot be built or written is
    # logged once a minute and never stops the tick.
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)]$Config,
        [Parameter(Mandatory)]$Journal,
        [Parameter(Mandatory)][hashtable]$Adapters,
        [datetimeoffset]$Now = [datetimeoffset]::UtcNow
    )
    try { Invoke-LogPrune -Config $Config -Journal $Journal -Adapters $Adapters -Today (Get-OrchestratorLogDate -Now $Now) }
    catch { & $Adapters.Log 'error' "logs: $_" }
    foreach ($name in @($Journal.Vms.Keys)) {
        try { Update-ActiveVm -Config $Config -Journal $Journal -Adapters $Adapters -Name $name -Now $Now }
        catch { & $Adapters.Log 'error' "${name}: $_" }
    }
    # The breaker's half-open comes before admission: the jobs it gave up
    # on are admitted in the same tick.
    try { Update-HostHealth -Config $Config -Journal $Journal -Adapters $Adapters -Now $Now }
    catch { & $Adapters.Log 'error' "health: $_" }
    $queued = $null
    try { $queued = @(Invoke-Admission -Config $Config -Journal $Journal -Adapters $Adapters -Now $Now) }
    catch { & $Adapters.Log 'error' "admission: $_" }
    if ($null -ne $queued) {
        try { Publish-HomeState -Journal $Journal -Adapters $Adapters -State (Get-PublishedState -Config $Config -Journal $Journal -Queued $queued -Now $Now) -Now $Now }
        catch { Write-PublishFailure -Journal $Journal -Adapters $Adapters -Now $Now -Level 'error' -Failure $_ }
    }
}

function Invoke-StartupSweep {
    # Reconcile the journal with the host instead of trusting either. A VM
    # the journal shows handed off (its JIT config delivered) that Hyper-V
    # still reports Running is kept, with its slot, the seen jobs and the
    # retries: a loop relaunch after a crash, or a manual run, must not
    # kill the jobs in flight. Everything else goes: every other slate-win-*
    # VM is turned off and removed (cache children die with their VM
    # directory; parents are never touched), every slate-win-* runner no
    # kept VM owns is deleted whatever its status (its VM is gone or about
    # to be), and the journal keeps only the kept entries. A host reboot
    # turns every VM off (AutomaticStopAction TurnOff), so after one nothing
    # is kept and the journal starts empty. A VM still waiting for its
    # handoff is never kept: the handoff is not idempotent (AddKvpItems
    # rejects existing keys, a second JIT registration would leak a runner).
    [CmdletBinding()]
    param([Parameter(Mandatory)]$Config, [Parameter(Mandatory)]$Journal, [Parameter(Mandatory)][hashtable]$Adapters)
    $kept = @{}
    foreach ($name in @($Journal.Vms.Keys)) {
        $vm = $Journal.Vms[$name]
        if ($null -ne $vm -and $vm.Contains('Phase') -and $vm['Phase'] -eq 'handed' -and (& $Adapters.GetVmState $name) -eq 'Running') {
            $kept[$name] = $true
            & $Adapters.Log 'info' "sweep: kept running vm $name (job $($vm['JobId']), handed off)"
        }
    }
    $runners = @(& $Adapters.ListRunners)
    foreach ($name in @(Get-StaleRunnerNames -Runners $runners -ActiveNames @($kept.Keys) -IncludeOnline)) {
        $runner = $runners | Where-Object { $_.name -eq $name } | Select-Object -First 1
        try { & $Adapters.RemoveRunner $runner.id; & $Adapters.Log 'info' "sweep: removed stale runner $name" }
        catch { & $Adapters.Log 'warn' "sweep: runner ${name}: $_" }
    }
    foreach ($name in @(& $Adapters.ListVms)) {
        if ($kept.ContainsKey($name)) { continue }
        try {
            & $Adapters.StopVmForce $name
            & $Adapters.RemoveVm $name (Join-WinPath $Config.VmDir $name)
            & $Adapters.Log 'info' "sweep: removed vm $name"
        } catch { & $Adapters.Log 'warn' "sweep: vm ${name}: $_" }
    }
    try { & $Adapters.CleanVmDirs @($kept.Keys) } catch { & $Adapters.Log 'warn' "sweep: CleanVmDirs: $_" }
    foreach ($name in @($Journal.Vms.Keys)) {
        if (-not $kept.ContainsKey($name)) { $Journal.Vms.Remove($name) }
    }
    # The breaker: a restart is what follows a repair, so the failures in a
    # row are forgotten and the next state says serving. After a trip the
    # retry strikes go too, whatever their lanes, even with a VM kept (the
    # table is otherwise cleared only when nothing is kept, below): the jobs
    # the host gave up on must not wait on a half-open that a reset never
    # brings. Weighed before that clearing, so the log names the lanes.
    $health = Get-HostHealth -Journal $Journal
    $failures = [int]$health['Failures']
    if ($failures -gt 0) { & $Adapters.Log 'info' "health: $failures failures in a row forgotten at start" }
    if ($null -ne $health['TrippedAt']) { Clear-JobRetries -Journal $Journal -Adapters $Adapters -Reason 'at start' -Force }
    Reset-HostHealth -Journal $Journal
    if ($kept.Count -eq 0) {
        $Journal.Retries = @{}
        $Journal.SeenJobs = @{}
    }
    $Journal['LogsPrunedOn'] = $null
}

function Select-SlateKvpItems {
    # Guest side: the host's KVP items appear as registry values under
    # HKLM\SOFTWARE\Microsoft\Virtual Machine\External. Keep ours.
    # Get-ItemProperty outputs nothing for a key with no values yet (the
    # key can exist before the host's items arrive): that is no items.
    [CmdletBinding()]
    param([Parameter(Mandatory)][AllowNull()]$Properties)
    $items = @{}
    if ($null -eq $Properties) { return $items }
    foreach ($property in $Properties.PSObject.Properties) {
        if ($property.Name -like 'slate.*') { $items[$property.Name] = [string]$property.Value }
    }
    return $items
}

function Invoke-SlateDiskIoctl {
    # Sends one control code to a physical disk and returns its reply. The
    # buffer is both what is sent and what is read back. Needs an administrator.
    [CmdletBinding()]
    param([Parameter(Mandatory)][int]$Number, [Parameter(Mandatory)][uint32]$Code, [Parameter(Mandatory)][byte[]]$Buffer)
    if (-not ('SlateCi.DiskControl' -as [type])) {
        Add-Type -Namespace SlateCi -Name DiskControl -MemberDefinition @'
[DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
public static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFile(string name, uint access, uint share, System.IntPtr security, uint disposition, uint flags, System.IntPtr template);
[DllImport("kernel32.dll", SetLastError = true)]
[return: MarshalAs(UnmanagedType.Bool)]
public static extern bool DeviceIoControl(Microsoft.Win32.SafeHandles.SafeFileHandle device, uint code, byte[] input, int inputSize, [Out] byte[] output, int outputSize, out int returned, System.IntPtr overlapped);
'@
    }
    # Read and write access, shared both ways, an existing device.
    $handle = [SlateCi.DiskControl]::CreateFile("\\.\PhysicalDrive$Number", [uint32]3221225472, 3, [IntPtr]::Zero, 3, 0, [IntPtr]::Zero)
    $failure = [System.Runtime.InteropServices.Marshal]::GetLastWin32Error()
    if ($handle.IsInvalid) { throw "disk $Number did not open (Windows error $failure)" }
    try {
        $reply = [byte[]]::new($Buffer.Length)
        $returned = 0
        $done = [SlateCi.DiskControl]::DeviceIoControl($handle, $Code, $Buffer, $Buffer.Length, $reply, $reply.Length, [ref]$returned, [IntPtr]::Zero)
        $failure = [System.Runtime.InteropServices.Marshal]::GetLastWin32Error()
        if (-not $done) { throw ('disk {0} refused control code 0x{1:X} (Windows error {2})' -f $Number, $Code, $failure) }
        return , $reply
    } finally {
        $handle.Dispose()
    }
}

function Disable-SlateDiskFlush {
    # Guest side, for a disk that is thrown away with its VM. Tells Windows'
    # disk driver that the disk's cache is power protected, so the driver
    # completes every flush at once instead of sending it to the disk. It is
    # the switch Device Manager labels "Turn off Windows write-cache buffer
    # flushing on the device", set on the running disk. A power cut can then
    # lose or damage what is on the disk: never use it on one that is kept.
    [CmdletBinding()]
    param([Parameter(Mandatory)][int]$DiskNumber, [scriptblock]$Ioctl = ${function:Invoke-SlateDiskIoctl})
    # DISK_CACHE_SETTING (ntdddisk.h): Version (the struct's size), State, and
    # IsPowerProtected at byte 8. The codes are IOCTL_DISK_SET_CACHE_SETTING
    # and IOCTL_DISK_GET_CACHE_SETTING.
    $setting = [byte[]]::new(12)
    $setting[0] = 12
    $setting[8] = 1
    [void](& $Ioctl $DiskNumber 0x7C0E4 $setting)
    $held = & $Ioctl $DiskNumber 0x740E0 ([byte[]]::new(12))
    if ($held[8] -ne 1) { throw "disk $DiskNumber did not keep the setting, so Windows still forces writes to it" }
}

function New-RandomPassword {
    # Host-only. Alphanumeric so it survives every quoting context the
    # unattend, winlogon registry and scheduled-task registration use.
    [CmdletBinding()]
    param([int]$Length = 24)
    $alphabet = 'ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789'
    $chars = New-Object char[] $Length
    for ($i = 0; $i -lt $Length; $i++) {
        $chars[$i] = $alphabet[[System.Security.Cryptography.RandomNumberGenerator]::GetInt32(0, $alphabet.Length)]
    }
    return (-join $chars)
}

function Expand-UnattendTemplate {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$TemplatePath,
        [Parameter(Mandatory)][string]$ProductKey,
        [Parameter(Mandatory)][string]$ProvisionPassword,
        [Parameter(Mandatory)][string]$RunnerPassword
    )
    if ($ProductKey -notmatch '^[A-Z0-9]{5}(-[A-Z0-9]{5}){4}$') { throw 'product key must look like XXXXX-XXXXX-XXXXX-XXXXX-XXXXX' }
    $text = Get-Content -Raw -LiteralPath $TemplatePath
    $text = $text.Replace('__PRODUCT_KEY__', $ProductKey)
    $text = $text.Replace('__PROVISION_PASSWORD__', [System.Security.SecurityElement]::Escape($ProvisionPassword))
    $text = $text.Replace('__RUNNER_PASSWORD__', [System.Security.SecurityElement]::Escape($RunnerPassword))
    if ($text -match '__[A-Z_]+__') { throw "unattend placeholder left unrendered: $($Matches[0])" }
    return $text
}

# #1903 and #1614: what build-golden.ps1 reads from the sealed disk, and its
# checks, apart from the disk so Golden.Tests.ps1 runs them: the gather on a
# seeded registry and folder (Windows), the checks on data (anywhere). Host
# only; every result is a hashtable (Set-StrictMode, above).

function Get-GoldenWerKeys {
    # The WER LocalDumps keys of a SOFTWARE hive (the sealed disk's, loaded
    # under a temporary name) for each executable, and DontShowUI, each value
    # with its registry kind (<Name>Kind): WER reads the numbers as DWORDs and
    # the folder as an expandable string. A missing key is $null, a missing
    # value $null with a $null kind.
    [CmdletBinding()]
    param([Parameter(Mandatory)][string]$SoftwareRoot, [Parameter(Mandatory)][string[]]$Executables)
    $ErrorActionPreference = 'Stop'
    $wer = Join-Path $SoftwareRoot 'Microsoft\Windows\Windows Error Reporting'
    $settings = Get-GoldenRegistryValues -Path $wer -Names 'DontShowUI'
    $dontShowUi = $null
    $dontShowUiKind = $null
    if ($settings) { $dontShowUi = $settings['DontShowUI']; $dontShowUiKind = $settings['DontShowUIKind'] }
    $dumps = @{}
    foreach ($exe in $Executables) {
        $dumps[$exe] = Get-GoldenRegistryValues -Path (Join-Path $wer "LocalDumps\$exe") -Names 'DumpFolder', 'DumpType', 'DumpCount'
    }
    return @{ DontShowUI = $dontShowUi; DontShowUIKind = $dontShowUiKind; Dumps = $dumps }
}

function Get-GoldenRegistryValues([string]$Path, [string[]]$Names) {
    # A key's named values and their kinds, as <Name> and <Name>Kind, or $null
    # for a missing key. The key is closed before this returns: an open handle
    # would keep a loaded hive from unloading.
    $ErrorActionPreference = 'Stop'
    $key = Get-Item -LiteralPath $Path -ErrorAction SilentlyContinue
    if (-not $key) { return $null }
    try {
        $present = @($key.GetValueNames())
        $values = @{}
        foreach ($name in $Names) {
            $values[$name] = $null
            $values["${name}Kind"] = $null
            if ($present -contains $name) {
                $values[$name] = $key.GetValue($name)
                $values["${name}Kind"] = [string]$key.GetValueKind($name)
            }
        }
        return $values
    } finally {
        $key.Dispose()
    }
}

function Get-GoldenRunnerSid {
    # runner's SID, from the profile list of a SOFTWARE hive: the one profile
    # whose path ends in \runner. The account is the image's, so the host
    # cannot translate its name.
    [CmdletBinding()]
    param([Parameter(Mandatory)][string]$SoftwareRoot)
    $ErrorActionPreference = 'Stop'
    $list = Join-Path $SoftwareRoot 'Microsoft\Windows NT\CurrentVersion\ProfileList'
    $found = @()
    foreach ($key in @(Get-ChildItem -LiteralPath $list -ErrorAction Stop)) {
        try {
            $path = $key.GetValue('ProfileImagePath')
            if ($path -and ([string]$path) -match '\\runner$') { $found += $key.PSChildName }
        } finally {
            # An open key would keep the hive from unloading.
            $key.Dispose()
        }
    }
    if ($found.Count -ne 1) { throw "the image's profile list has $($found.Count) profiles whose path ends in \runner ($($found -join ', ')), not one: runner's SID cannot be read" }
    return $found[0]
}

function Get-GoldenFolderAccess {
    # A folder's access as SIDs, never as the host's names for them: whether
    # its rules are protected from inheritance, each rule's rights and flags,
    # and its children, hidden and system ones included.
    [CmdletBinding()]
    param([Parameter(Mandatory)][string]$Path)
    $ErrorActionPreference = 'Stop'
    if (-not (Test-Path -LiteralPath $Path -PathType Container)) { return @{ Exists = $false; Protected = $false; Aces = @(); Children = @() } }
    $acl = Get-Acl -LiteralPath $Path
    $aces = @()
    foreach ($rule in $acl.GetAccessRules($true, $true, [System.Security.Principal.SecurityIdentifier])) {
        $aces += , @{
            Sid              = $rule.IdentityReference.Value
            Allow            = ($rule.AccessControlType -eq [System.Security.AccessControl.AccessControlType]::Allow)
            Rights           = [long]$rule.FileSystemRights
            ContainerInherit = (($rule.InheritanceFlags -band [System.Security.AccessControl.InheritanceFlags]::ContainerInherit) -ne 0)
            ObjectInherit    = (($rule.InheritanceFlags -band [System.Security.AccessControl.InheritanceFlags]::ObjectInherit) -ne 0)
            InheritOnly      = (($rule.PropagationFlags -band [System.Security.AccessControl.PropagationFlags]::InheritOnly) -ne 0)
        }
    }
    $children = @(Get-ChildItem -LiteralPath $Path -Force | ForEach-Object { $_.Name })
    return @{ Exists = $true; Protected = $acl.AreAccessRulesProtected; Aces = $aces; Children = $children }
}

function Get-GoldenDotnetState {
    # The SDKs and the two shared runtimes under a volume's dotnet folder, and
    # every entry directly in it (Entries): a muxer, a host resolver or a third
    # framework is an install too.
    [CmdletBinding()]
    param([Parameter(Mandatory)][string]$VolumeRoot)
    $ErrorActionPreference = 'Stop'
    $state = @{}
    $folders = @{ Sdks = 'dotnet\sdk'; NetCore = 'dotnet\shared\Microsoft.NETCore.App'; WindowsDesktop = 'dotnet\shared\Microsoft.WindowsDesktop.App' }
    foreach ($name in $folders.Keys) {
        $state[$name] = @(Get-ChildItem -LiteralPath (Join-Path $VolumeRoot $folders[$name]) -Directory -Force -ErrorAction SilentlyContinue | ForEach-Object { $_.Name } | Sort-Object)
    }
    # A folder that cannot be read stops the build, rather than reading as empty.
    $dotnet = Join-Path $VolumeRoot 'dotnet'
    $state['Entries'] = @(if (Test-Path -LiteralPath $dotnet) { Get-ChildItem -LiteralPath $dotnet -Force | ForEach-Object { $_.Name } | Sort-Object })
    return $state
}

function Assert-GoldenWerDumps {
    # Throws unless the image arms WER for each executable as provisioning
    # does, shows no WER window, and the folder is empty, protected, writable
    # by runner and by nobody else but Administrators and SYSTEM.
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string[]]$Executables,
        [Parameter(Mandatory)][string]$Folder,
        [Parameter(Mandatory)][hashtable]$State,
        [Parameter(Mandatory)][string]$RunnerSid,
        [Parameter(Mandatory)][hashtable]$Access
    )
    if ($State['DontShowUI'] -ne 1) { throw "Windows Error Reporting\DontShowUI is $($State['DontShowUI']), not 1: a WER window would take the shell gate's keystrokes on a job VM's desktop" }
    if ($State['DontShowUIKind'] -ne 'DWord') { throw "Windows Error Reporting\DontShowUI is a $($State['DontShowUIKind']), not a DWORD, which WER does not read" }
    foreach ($exe in $Executables) {
        $key = $State['Dumps'][$exe]
        if ($null -eq $key) { throw "Windows Error Reporting\LocalDumps\$exe is missing: a test process that fails fast leaves no dump (#1903)" }
        if ([string]$key['DumpFolder'] -ne $Folder) { throw "LocalDumps\$exe has DumpFolder '$($key['DumpFolder'])', not $Folder" }
        if ($key['DumpFolderKind'] -ne 'ExpandString') { throw "LocalDumps\$exe has DumpFolder as a $($key['DumpFolderKind']), not the expandable string WER reads" }
        if ($key['DumpType'] -ne 2) { throw "LocalDumps\$exe has DumpType '$($key['DumpType'])', not 2 (a full dump)" }
        if ($key['DumpTypeKind'] -ne 'DWord') { throw "LocalDumps\$exe has DumpType as a $($key['DumpTypeKind']), not the DWORD WER reads" }
        if ($key['DumpCount'] -ne 4) { throw "LocalDumps\$exe has DumpCount '$($key['DumpCount'])', not 4" }
        if ($key['DumpCountKind'] -ne 'DWord') { throw "LocalDumps\$exe has DumpCount as a $($key['DumpCountKind']), not the DWORD WER reads" }
    }
    if (-not $Access['Exists']) { throw "$Folder does not exist in the image: WER has nowhere to write a dump" }
    if (-not $Access['Protected']) { throw "$Folder inherits its parent's rules: provisioning's icacls /inheritance:r did not hold" }
    $deny = @($Access['Aces'] | Where-Object { -not $_['Allow'] })
    if ($deny.Count -ne 0) { throw "$Folder has a deny entry ($(@($deny | ForEach-Object { $_['Sid'] }) -join ', ')), which can refuse runner's write" }
    # icacls's M; inherit-only would give runner nothing on the folder itself.
    $modify = 0x301BF
    $runner = @($Access['Aces'] | Where-Object { $_['Sid'] -eq $RunnerSid -and (($_['Rights'] -band $modify) -eq $modify) -and $_['ContainerInherit'] -and $_['ObjectInherit'] -and -not $_['InheritOnly'] })
    if ($runner.Count -eq 0) { throw "$Folder gives runner ($RunnerSid) no Modify entry that applies to the folder and what it holds: WER cannot write runner's dump there" }
    # Write data, append, write extended attributes, delete child, write
    # attributes, delete, write DAC, write owner, generic all, generic write.
    $write = 0x500D0156
    $writers = @($Access['Aces'] | Where-Object { ($_['Rights'] -band $write) -ne 0 -and @('S-1-5-32-544', 'S-1-5-18', $RunnerSid) -notcontains $_['Sid'] })
    if ($writers.Count -ne 0) { throw "$Folder lets $(@($writers | ForEach-Object { $_['Sid'] }) -join ', ') write, beyond Administrators, SYSTEM and runner" }
    $children = @($Access['Children'])
    if ($children.Count -ne 0) { throw "$Folder holds $($children -join ', ') in the image: every job would collect it as its own" }
}

function Assert-GoldenNoDotnet {
    # Prints what the image's C:\dotnet holds (Get-GoldenDotnetState's state).
    # On a fresh build, throws unless it is empty (#2118): every CI job
    # installs the SDK global.json pins itself (#1614), so anything there is
    # an install no pin names. -VerifyOnly prints and refuses none: a disk
    # built before that change holds the SDK pinned then, which no job reads,
    # and still re-verifies. C:\Program Files\dotnet is not checked; no job
    # reads it either, since the install is first on PATH and named by
    # DOTNET_ROOT.
    [CmdletBinding()]
    param([Parameter(Mandatory)][hashtable]$State, [switch]$VerifyOnly)
    $names = [ordered]@{ Sdks = 'SDK'; NetCore = 'Microsoft.NETCore.App'; WindowsDesktop = 'Microsoft.WindowsDesktop.App'; Entries = 'entries' }
    $held = @{}
    foreach ($key in $names.Keys) { $held[$key] = @(@($State[$key]) | Where-Object { $_ }) }
    $holds = 'C:\dotnet holds ' + (@(foreach ($key in $names.Keys) { '{0} {1}' -f $names[$key], $(if ($held[$key].Count) { $held[$key] -join ', ' } else { 'none' }) }) -join '; ')
    Write-Host $holds
    if ($VerifyOnly) { return }
    if ($held['Sdks'].Count -or $held['NetCore'].Count -or $held['WindowsDesktop'].Count -or $held['Entries'].Count) { throw "$holds, but the image installs no .NET (#2118): every CI job installs the SDK global.json pins itself" }
}

# What a job VM must not do on its own. Each VM starts from the same disk, so
# whatever Windows catches up on there, it does again in every job, on the
# physical disk both VMs share, and loses at the job's end: Edge, the Store's
# apps, Defender's definitions, then a defragmentation, over 15 GB written in
# one recorded job (run 52576198424). Microsoft's guide for desktops made from
# a read-only image says to turn such work off in the image ("Optimizing
# Windows configuration for VDI desktops"). Path is under the SOFTWARE hive.
# Asked: Defender's tamper protection may refuse the value, so its absence is a
# warning, not a refusal; real-time protection is not touched.
$script:GoldenQuietSettings = @(
    # Automatic Maintenance. Microsoft documents no switch for it; this value
    # is known from use. Phase 1 also disables the defragmentation itself.
    @{ Path = 'Microsoft\Windows NT\CurrentVersion\Schedule\Maintenance'; Name = 'MaintenanceDisabled'; Kind = 'DWord'; Value = 1; Asked = $false }
    # The Store: 2 is "do not update apps".
    @{ Path = 'Policies\Microsoft\WindowsStore'; Name = 'AutoDownload'; Kind = 'DWord'; Value = 2; Asked = $false }
    # Edge's updater: no periodic check, and no update of the WebView2 runtime
    # or of Copilot. Edge's own update policy works on domain members only, so
    # it is not here; phase 1 turns the updater's services and tasks off.
    @{ Path = 'Policies\Microsoft\EdgeUpdate'; Name = 'AutoUpdateCheckPeriodMinutes'; Kind = 'DWord'; Value = 0; Asked = $false }
    @{ Path = 'Policies\Microsoft\EdgeUpdate'; Name = 'Update{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}'; Kind = 'DWord'; Value = 0; Asked = $false }
    @{ Path = 'Policies\Microsoft\EdgeUpdate'; Name = 'Update{C50565E9-CCCF-44B4-BA15-5AC5C6569197}'; Kind = 'DWord'; Value = 0; Asked = $false }
    # Defender's definitions: 8 is "never", no delivery between checks, and
    # file shares as the only source, with none named.
    @{ Path = 'Policies\Microsoft\Windows Defender\Signature Updates'; Name = 'ScheduleDay'; Kind = 'DWord'; Value = 8; Asked = $true }
    @{ Path = 'Policies\Microsoft\Windows Defender\Signature Updates'; Name = 'RealtimeSignatureDelivery'; Kind = 'DWord'; Value = 0; Asked = $true }
    @{ Path = 'Policies\Microsoft\Windows Defender\Signature Updates'; Name = 'FallbackOrder'; Kind = 'String'; Value = 'FileShares'; Asked = $true }
)

function Set-GoldenQuietSettings {
    # Writes $GoldenQuietSettings into a SOFTWARE hive (the image's, offline).
    [CmdletBinding()]
    param([Parameter(Mandatory)][string]$SoftwareRoot)
    $ErrorActionPreference = 'Stop'
    foreach ($setting in $script:GoldenQuietSettings) {
        # Level by level: New-Item -Force on an existing key deletes its values.
        # Each new key is closed, so the loaded hive can be unloaded.
        $path = $SoftwareRoot
        foreach ($part in $setting.Path -split '\\') {
            $path = "$path\$part"
            if (-not (Test-Path -LiteralPath $path)) { (New-Item -Path $path).Dispose() }
        }
        New-ItemProperty -LiteralPath $path -Name $setting.Name -PropertyType $setting.Kind -Value $setting.Value -Force | Out-Null
    }
}

function Assert-GoldenQuietSettings {
    # Throws unless the SOFTWARE hive holds $GoldenQuietSettings, value and
    # kind; one that is only asked for (Asked) is a warning.
    [CmdletBinding()]
    param([Parameter(Mandatory)][string]$SoftwareRoot)
    $ErrorActionPreference = 'Stop'
    foreach ($setting in $script:GoldenQuietSettings) {
        $value = $null
        $kind = $null
        $found = Get-GoldenRegistryValues -Path "$SoftwareRoot\$($setting.Path)" -Names $setting.Name
        if ($found) { $value = $found[$setting.Name]; $kind = $found["$($setting.Name)Kind"] }
        if ($kind -eq $setting.Kind -and $value -eq $setting.Value) { continue }
        $message = "$($setting.Path)\$($setting.Name) is '$value' ($kind), not '$($setting.Value)' ($($setting.Kind))"
        if ($setting.Asked) { Write-Warning "${message}: Defender's tamper protection may have refused it, and a job VM may then update its definitions" }
        else { throw "${message}: every job VM would do this work again, on the disk both VMs share" }
    }
}

function Add-SidToUserRight {
    # secedit INF surgery: make sure "*<sid>" is listed under <right> in
    # [Privilege Rights]. Pure so it can be tested; Set-LocalUserRights
    # applies it.
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][AllowEmptyString()][string]$IniText,
        [Parameter(Mandatory)][string]$Right,
        [Parameter(Mandatory)][string]$Sid
    )
    $entry = "*$Sid"
    $lines = @($IniText -split "`r?`n")
    $out = @()
    $inSection = $false
    $sectionSeen = $false
    $done = $false
    foreach ($line in $lines) {
        if ($line -match '^\[(.+)\]\s*$') {
            if ($inSection -and -not $done) { $out += "$Right = $entry"; $done = $true }
            $inSection = ($Matches[1] -eq 'Privilege Rights')
            if ($inSection) { $sectionSeen = $true }
            $out += $line
            continue
        }
        if ($inSection -and $line -match ('^\s*' + [regex]::Escape($Right) + '\s*=\s*(.*)$')) {
            $values = @($Matches[1] -split ',' | ForEach-Object { $_.Trim() } | Where-Object { $_ })
            if ($values -notcontains $entry) { $values += $entry }
            $out += "$Right = $($values -join ',')"
            $done = $true
            continue
        }
        $out += $line
    }
    if (-not $sectionSeen) { $out += '[Privilege Rights]' }
    if (-not $done) { $out += "$Right = $entry" }
    return ($out -join "`r`n")
}

function Set-LocalUserRights {
    # Elevated. By default the orchestrator account's rights: deny
    # interactive and remote-interactive logon, grant batch logon (scheduled
    # tasks). The golden build's phase 1 uses it too, to give runner the
    # one privilege a job needs beyond a standard user's: creating symbolic
    # links (Windows PowerShell 5.1 there, so nothing 7-only here).
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$Sid,
        [string[]]$Rights = @('SeDenyInteractiveLogonRight', 'SeDenyRemoteInteractiveLogonRight', 'SeBatchLogonRight')
    )
    # secedit sets each listed right to exactly its listed holders, so a
    # template that lost the exported rights (a failed read, an export
    # without the section) would strip every other holder: any failure
    # throws before /configure, whatever the caller's preference.
    $ErrorActionPreference = 'Stop'
    $dir = Join-Path $env:TEMP ('slate-secedit-' + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Force -Path $dir | Out-Null
    try {
        $inf = Join-Path $dir 'rights.inf'
        $db = Join-Path $dir 'rights.sdb'
        & secedit.exe /export /cfg $inf /areas USER_RIGHTS | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "secedit /export exited $LASTEXITCODE" }
        $text = Get-Content -Raw -LiteralPath $inf
        if ($text -notmatch '(?m)^\[Privilege Rights\]') { throw "secedit /export wrote no [Privilege Rights] section to $inf" }
        foreach ($right in $Rights) {
            $text = Add-SidToUserRight -IniText $text -Right $right -Sid $Sid
        }
        Set-Content -LiteralPath $inf -Value $text -Encoding unicode
        & secedit.exe /configure /db $db /cfg $inf /areas USER_RIGHTS | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "secedit /configure exited $LASTEXITCODE" }
    } finally {
        Remove-Item -LiteralPath $dir -Recurse -Force -ErrorAction SilentlyContinue
    }
}

Export-ModuleMember -Function Get-LaneFromLabels, New-RunnerName, Split-KvpChunks, Join-KvpChunks,
    ConvertTo-DateTimeOffset, Select-QueuedLaneJobs, Select-HostRunnerJobs, Select-JobsToAdmit, Register-JobRetry, Get-HostHealth, Test-HostServing, Register-HostFailure, Register-HostSuccess, Reset-HostHealth, Update-HostHealth, Clear-JobRetries, Clear-KeptRetries, Test-VmExpired, Get-StaleRunnerNames, Test-CommitEligible, Resolve-RunnerJob, Test-IPv4InPrefix, Get-CiHostConfig, New-Journal, Read-Journal, Write-Journal, Write-CiLog,
    Get-FreeSlots, Remove-ActiveVm, Test-SiblingRunning, Complete-ActiveVm, Update-ActiveVm, Invoke-Admission, Invoke-OrchestratorTick, Invoke-StartupSweep, Select-SlateKvpItems, Disable-SlateDiskFlush,
    Get-PublishedState, Publish-HomeState, Get-RunRepository, Get-RunRefusal, Test-TrustedRun, Get-OrchestratorLogDate, Get-OrchestratorLogName, Get-ExpiredLogNames, Invoke-LogPrune, Register-GoldenAcceptance, Test-GoldenPrevRemovable,
    Get-CiHostPaths, Read-JournalSnapshot, Remove-SealedFile,
    New-RandomPassword, Expand-UnattendTemplate, Add-SidToUserRight, Set-LocalUserRights,
    Get-GoldenWerKeys, Get-GoldenRunnerSid, Get-GoldenFolderAccess, Get-GoldenDotnetState, Assert-GoldenWerDumps, Assert-GoldenNoDotnet, Set-GoldenQuietSettings, Assert-GoldenQuietSettings
