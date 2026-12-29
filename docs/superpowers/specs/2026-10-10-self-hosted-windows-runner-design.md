# Self-hosted Windows CI runner on CDESK — Design

**Status:** Sections 1–6 approved in conversation on 2026-10-10. Written spec
awaiting owner review before an implementation plan is written.

## Goal

Run every Windows GitHub Actions job for `coryj627/slate` on the owner's
desktop (`CDESK`: Ryzen 7 9800X3D, 64 GB, 2 TB NVMe, Windows 11 Pro 26H2,
Hyper-V installed) instead of Namespace and GitHub-hosted `windows-latest`,
with Namespace and `windows-latest` retained as a one-command fallback. The
design optimises for isolation first and wall time second, because the
repository is public and GitHub's hardening guide says self-hosted runners
"should almost never be used for public repositories".

Today's Windows jobs and where they run:

| Job (workflow) | Runner today | Last green main timing |
|---|---|---|
| `rust-tests` (windows.yml) | `namespace-profile-winx64-fast[-pr]`, tag `slate-windows-rust` | 2 min |
| `windows` app build + test (windows.yml) | same profile, tag `slate-windows-app` | 28 min (21 min is the serial WPF test step) |
| `windows-model-shard` ×2 (windows.yml) | same profile, tag `slate-windows-model` | 6 min each |
| `flaui` shell accessibility gate (windows.yml) | GitHub-hosted `windows-latest` | 17 min, after the app lane via artifact |
| `windows-full-stress` (nightly.yml) | GitHub-hosted `windows-latest` | nightly only |
| `build-app` / `model-shard` / `shell` (windows-ci-pilot.yml) | `windows-latest` or direct `nscloud-windows-2022-amd64-{4x8,8x16}` | dispatch only |

Critical path of a main push today: app lane (28 min) → shell gate (17 min)
≈ 45 min wall.

## Owner decisions recorded (2026-10-10)

- **D-1 Scope:** everything Windows moves, including the shell gate and the
  nightly stress job, not only the Namespace lanes.
- **D-2 Capacity:** CI may use half the box at all times: 8 vCPU and 24 GB
  across at most two concurrent VMs (4 vCPU + 12 GB each).
- **D-3 Fallback:** manual at first; automatic since the overflow routing
  design of 2026-10-11 (`2026-10-11-windows-overflow-routing-design.md`,
  OR-D2/OR-D4: the host publishes its state, the router reads it).
- **D-4 Guest OS:** Windows 11 Pro, licensed, built from the
  `Win11_25H2_English_x64_v2.iso` already on the host. The owner supplies a
  Windows 11 Pro product key for the VM image (spare or purchased). This
  matches the OS Slate's users and the NVDA/Narrator passes run on.
- **D-5 Approach:** A — one throwaway VM per job (below). B (persistent VM
  with checkpoint restore) and C (runner on the host) were rejected.

## Chosen approach and rejected alternatives

**A. Throwaway VM per job (chosen).** A host-side orchestrator watches the
repository's queued Windows jobs. For each one it clones a fresh VM from a
read-only golden Windows 11 disk, registers a single-use just-in-time (JIT)
runner inside it, and destroys the VM when the job ends. Per-lane cache disks
are forked copy-on-write for every job and merged back only after the host
confirms, from GitHub's own record of the job, that it was a green push to
`main`. Cost: ~40 s of boot per job and an orchestrator of roughly 1,500
lines of PowerShell with tests.

**B. Persistent VM with checkpoint restore (rejected).** Simpler and ~30 s
faster per job, but GitHub guarantees one-job-per-instance only for
ephemeral runners, the runner credential persists across jobs, and the cache
must live either inside the restored image (lost every job) or on a disk
every job can write (no main-vs-PR trust).

**C. Runner directly on the host (rejected).** Fastest and zero isolation. On
a public repository this hands any approved PR the desktop, the LAN, the
tailnet and whatever is unlocked on it.

**Windows containers (rejected).** No interactive desktop, so the UIA shell
gate cannot run.

## Threat model

Assets on the host: the owner's development environment, 1Password and
other logged-in sessions, Tailscale access to other machines, the LAN, and
the `gh` credential with `repo` scope. Assets in CI: the trusted cache
lineages (poisoning them would let attacker-built artifacts reach `main`
builds) and the read-only `GITHUB_TOKEN`.

| Threat | Control |
|---|---|
| Fork PR runs arbitrary code on the runner | Fork-PR approval policy set to "all external contributors"; every fork PR waits for an owner click, every time. |
| Approved-but-malicious job escapes the runner | Job runs as a standard user inside a Gen2 Hyper-V VM that exists only for that job and is deleted afterwards. |
| Job reaches the host, LAN or tailnet | Hyper-V extended port ACLs on the VM adapter deny RFC1918, 100.64/10, 169.254/16, multicast 224/4, broadcast 255.255.255.255, 0/8 and all IPv6; host firewall drops inbound from the VM subnet to the host's own addresses (10.77.0.1, multicast, broadcast). The host is a router for the VM, never a server. |
| Job steals a credential | No secret valid outside the VM exists in it: the product key is cleared with `slmgr /cpky`, the auto-logon password only opens a disposable isolated guest. The JIT config is single-use and expires with the job. The orchestrator's PAT lives DPAPI-encrypted on the host under a dedicated account the VM cannot reach. |
| Job poisons a trusted cache | Every job gets a copy-on-write fork; the fork is merged only when the host verifies provenance (push/schedule/dispatch on `main` of `coryj627/slate`, conclusion success, a VM the loop did not force off). Labels carry no trust. |
| One runner serves two jobs | JIT runners are ephemeral by construction; GitHub assigns at most one job. The host additionally deletes the VM after the first job. |
| Host compromise via the orchestrator account | `slate-ci-host` is a member of Hyper-V Administrators only, has no interactive logon, and can write only under `C:\slate-ci`. Microsoft treats Hyper-V Administrators membership as equivalent to administrator rights, so these limits stop mistakes and interactive use, not a compromise of the account or of the code it runs. |
| Renovate branch pulls a malicious crate whose build script runs | Same VM isolation; the PR fork is discarded. After merge the code is in `main` regardless. |

Residual risk accepted by the owner: an approved fork PR (narrowed
2026-10-11: OR-D5 of the overflow design has the host refuse such jobs and
evict one within a tick, so a fork gets seconds on a VM; a fork's own
workflow that names a home label is not evicted, so the approval click
stays the control), or the owner's own branch, can run code in a throwaway
VM with outbound Internet access and a read-only `GITHUB_TOKEN`. That is
the same exposure GitHub-hosted runners have.

## Architecture

### 1. Host layout

Paths (all on the NVMe):

```
C:\slate-ci\
  bin\            pinned copy of ci/windows-runner/ from the repo (install step records the commit)
  golden\win11-runner.vhdx        read-only golden guest disk
  cache\rust.vhdx  app.vhdx  model.vhdx   per-lane cache parents (dynamic VHDX, NTFS, volume label slate-cache, formatted by install/setup-host.ps1) + <lane>.gen counters
  vms\<runner-name>\              os.vhdx and cache.vhdx differencing children, VM config
  state\                          orchestrator journal (seen jobs, active VMs)
  logs\                           rolling orchestrator logs
```

Accounts and secrets:

- `slate-ci-host`: local account, member of Hyper-V Administrators only
  (which Microsoft treats as administrator-equivalent; see the threat model),
  "deny log on locally", password stored nowhere after setup (the Scheduled
  Task runs it with a stored credential).
- The orchestrator runs from a Scheduled Task "At startup", as
  `slate-ci-host`, whether or not a user is logged on, restart on failure
  every minute, PowerShell 7. Setup registers the task disabled; the
  runbook enables it only once the sealed golden disk passes its
  product-key check, and disables it again around a golden refresh.
- One fine-grained PAT scoped to `coryj627/slate` with **Actions: read** (list
  runs and jobs) and **Administration: write** (generate JIT configs, delete
  stale runners), one-year expiry. Stored with `Export-Clixml` of a
  `SecureString` under the `slate-ci-host` profile, which DPAPI binds to that
  account. Rotation is a runbook item.

Network:

- Internal vSwitch `slate-ci` with host NAT `10.77.0.0/24` (`New-NetNat`);
  the host owns `10.77.0.1`. Each VM slot has a fixed address (`10.77.0.11`,
  `10.77.0.12`) handed to the guest over KVP. DNS is the static public
  resolvers the host hands over in `slate.dns` (the golden image carries
  the same defaults). IPv6 is disabled in the image by the
  `DisabledComponents` policy (`0xFF`, which also covers the new adapter
  every job VM boots with) and dropped by the port ACL (`::/0`).
- Per-VM extended ACLs (`Add-VMNetworkAdapterExtendedAcl`) deny, in both
  directions, `10.0.0.0/8`, `172.16.0.0/12`, `192.168.0.0/16`,
  `100.64.0.0/10`, `169.254.0.0/16`, `224.0.0.0/4` (multicast),
  `255.255.255.255/32` (broadcast), `0.0.0.0/8` and `::/0` (18 rules); then
  allow all else. Packets to the Internet carry public destinations and
  pass; packets addressed to the host's `10.77.0.1`, the LAN
  (`192.168.0.0/24` here), WSL/Default Switch ranges, Tailscale, and the
  multicast and broadcast addresses the host's discovery services answer
  on are dropped at the switch port.
- Host Windows Firewall: block inbound on the `vEthernet (slate-ci)`
  interface from `10.77.0.0/24` to any address of the host (local address
  `Any`): the gateway, the LAN and tailnet addresses a packet can reach on
  any interface under Windows' weak-host model, multicast and broadcast.
  Traffic the host forwards for the NAT never meets an inbound rule: it is
  addressed elsewhere and translated below the firewall's connection
  layer.

Resources: two VM slots, each 4 vCPU and 12 GB static memory. Guest video
pinned to 1920×1080 with `Set-VMVideo`. Host power plan already never sleeps
on AC; the runbook records that and the hibernate-off requirement.

The job VM's desktop stays quiet: the shell gate's typed keystrokes go to
whatever window is in front, so the build turns OneDrive off by policy and
drops its first-logon entries from the Default profile before the image's
first boot, phase 2 takes its logon entries and Windows' sign-in pages out
of the runner profile, and the build verifies all of it in the sealed disk,
rejecting an image where OneDrive installed itself or registered a task. The gate's focus waits and key-driven disk assertions
name the foreground window when they fail, which is how a new one gets found.

Disk budget: golden ~40 GB, three cache parents 60 GB max each (dynamic),
two live children up to ~15 GB each. Plan for 200 GB against the 311 GB
currently free; the footprint report in every lane shows the trend.

### 2. VM lifecycle

Labels a job may request: `slate-win-rust`, `slate-win-app`,
`slate-win-model`, `slate-win-shell`. The lane name after `slate-win-` picks
the cache parent (`shell` uses no cache disk; the nightly stress job uses
`slate-win-app`). The orchestrator registers each JIT runner with the
default labels plus exactly one of these.

State machine per job, run by a single-threaded loop with a 10 s tick:

1. **Discover.** `GET /repos/coryj627/slate/actions/runs?status=queued` and
   `?status=in_progress` (a run is `in_progress` while later jobs are still
   queued), then, for each run of a routed workflow (`RoutedWorkflows` in
   `config.json`: `windows.yml`, `nightly.yml`, `windows-ci-pilot.yml`),
   `GET /runs/{id}/jobs?filter=latest`; keep jobs with `status == queued`
   whose `labels` contain exactly one `slate-win-*` label. Record `job_id`,
   `run_id`, lane, `created_at`. Budget: two listing calls per tick plus
   one jobs call per queued or in-progress run of a routed workflow, each
   a conditional request (`If-None-Match` with the last `ETag`): an
   unchanged answer is a `304`, which GitHub does not count against the
   limit, so an idle loop spends next to nothing. At settle, one job lookup
   per seen job of the VM's lane. The 5,000 requests an hour are the
   owner's own, shared with `gh`; the host logs a warning when fewer than
   500 remain.
2. **Admit.** While a slot is free, take the next queued job not already
   assigned: the oldest run first, and within a run its longest lane first
   (app, model, shell, rust). One VM per job at a time; a job that already has a VM is never
   admitted again (a discarded job is re-admitted after its back-off).
   GitHub hands a runner whichever queued job of its lane matches first,
   not the job the VM was provisioned for, so each tick the listing's
   in-progress jobs are matched to the handed VMs by `runner_name`: a VM
   found on another job is claimed by it and re-recorded with that job,
   and the job it was provisioned for, still queued, is free to get a VM
   of its own (without this, two model shards queued together ran one
   after the other).
3. **Provision.** `New-VHD -Differencing` for `os.vhdx` from the golden disk
   and `cache.vhdx` from the lane parent; read and record the parent's
   generation number. `New-VM` Gen2, 4 vCPU, 12 GB static, `slate-ci`
   switch, fresh local key protector and `Enable-VMTPM`, extended ACLs
   applied, automatic stop action TurnOff, checkpoints disabled.
4. **Register.** `POST /actions/runners/generate-jitconfig` with
   `name = slate-win-<lane>-<8 hex>`, `runner_group_id = 1`, `labels =
   [slate-win-<lane>]`. Keep `encoded_jit_config` only in memory.
5. **Hand off.** `Start-VM`; wait for the Heartbeat integration service to
   report OK (max 3 min, else discard). Write the config into the guest with
   `Msvm_VirtualSystemManagementService.AddKvpItems` as items
   `slate.jit.count`, `slate.jit.0 … slate.jit.N` (each ≤ 1,000 characters;
   `Msvm_KvpExchangeDataItem.Data` has MAXLEN 1024), plus `slate.lane`,
   `slate.ip`, `slate.gateway`, `slate.prefix` (the length of the NAT
   prefix, `NatPrefix` in `config.json`), `slate.dns`, `slate.cache` (`1`
   or `0`) and `slate.job`.
6. **Run (guest).** Two tasks baked into the golden image, both no-ops
   until the golden build's completion marker exists.
   `slate-bootstrap-system` (SYSTEM, at startup) polls
   `HKLM:\SOFTWARE\Microsoft\Virtual Machine\External` for the chunks
   (max 5 min), sets the static IP, gateway and DNS from the KVP items,
   and, when `slate.cache` is `1`, locates the cache volume by its
   `slate-cache` label, adds a Defender real-time exclusion for its resolved
   root, creates `cache\{cargo\registry,cargo\git,target,nuget}` on it and
   writes `C:\actions-runner\.env` (`NSC_CACHE_PATH`, `CARGO_TARGET_DIR`,
   `NUGET_PACKAGES`, `SLATE_CACHE_ROOT`); with `0` (the shell lane) it
   writes an empty `.env` and skips the volume. It then writes the config to
   `C:\actions-runner\jit.cfg` readable only by `runner` and touches
   `C:\actions-runner\ready`. `slate-runner-logon` (`runner`, interactive,
   at logon) waits for `ready`, junctions
   `%USERPROFILE%\.cargo\{registry,git}` onto `SLATE_CACHE_ROOT` when `.env`
   defines it, runs `run.cmd --jitconfig <config>` in the interactive
   session, deletes `jit.cfg`, and runs `shutdown /s /t 0`. A bootstrap
   failure writes `bootstrap-error.txt` and shuts down. The host does not
   read the guest's logs; a repeated bootstrap failure is diagnosed by
   connecting to a live VM with `vmconnect` before it shuts down (follow-up:
   the SYSTEM task publishing `slate.error` over guest KVP).
7. **Settle (host).** On VM state `Off`: look up which job ran on this
   runner name (first the admitted `job_id`, else any recently seen
   candidate of the same lane, via `GET /actions/jobs/{job_id}` →
   `runner_name`); while GitHub does not yet report that job `completed`,
   wait up to six ticks; then fetch its run, apply the commit predicate
   (section 3), `Merge-VHD` or delete the cache child, `Remove-VM`, delete
   the directory, release the slot. A commit that must wait for a same-lane
   sibling (`Merge-VHD` cannot write a parent another VM holds a child of)
   is remembered as pending; the Off VM's slot serves the next job
   meanwhile, and the merge happens once no same-lane VM runs, or is
   discarded if the parent generation moved in between.

Failure handling:

- VM still running past its lane cap plus a 10 min grace, counted from
  provisioning: `Stop-VM -TurnOff`, discard, log at error. The cap is the
  lane's `MaxMinutes` in `config.json` (rust 70, app 100, model 100, shell
  30), which already includes 10 min over the longest `timeout-minutes`
  that windows.yml and nightly.yml give the lane (for app, the nightly
  stress job's 90); the host adds a further 10 min grace on top.
- Runner registered but no job claims it within 5 min (checked once a
  minute from then on) and the admitted job is no longer queued:
  `DELETE /actions/runners/{id}`, turn off, discard.
- Heartbeat never arrives, KVP never read, or any API error during
  provisioning: discard and retry the job on the next tick, with a
  10 min back-off and at most three provisioning attempts per job in total
  (the initial attempt plus two retries; `RetryCap` 3 counts failures), then
  log and stop admitting that job (it fails GitHub's 24 h queue wait, which
  the fallback variable is for).
- Orchestrator start: reconcile the journal with the host. A VM the
  journal shows handed off that Hyper-V still reports Running is kept, with
  its slot, the seen jobs and the retries, so a loop relaunch after a crash
  does not kill the jobs in flight. Every other VM named `slate-win-*` is
  removed with its directory (orphaned cache children go with it, never
  parents), every runner named `slate-win-*` that no kept VM owns is
  deleted whatever its status, and the journal keeps only the kept entries.
  A VM still waiting for its handoff is never kept: the handoff is not
  idempotent.
- Host reboot mid-job: the job fails on GitHub as a lost runner (the host
  turns every VM off); at boot nothing is kept, the sweep cleans up, and
  the owner re-runs the job.

### 3. Cache trust

Every job gets a differencing child of the lane's parent. Reads are free for
everyone, including fork PRs, and give PRs the warm `main` graph.

Commit predicate, evaluated on the host from the API after the VM is off:

- the job that ran on this runner name has `conclusion == success`;
- its run has `event ∈ {push, schedule, workflow_dispatch}`,
  `head_branch == main`, `head_repository.full_name == coryj627/slate`;
- the loop did not force the VM off, which is the host's own record, not a
  guest claim: a VM the loop turns off (timeout, unclaimed runner, failed
  handoff) is discarded on that path and never reaches the predicate. The
  loop does not otherwise learn how the VM stopped, so a VM turned off by
  hand looks the same as a guest `shutdown`;
- the parent's generation number equals the one recorded at fork time.

If all hold: `Merge-VHD` child → parent, increment `<lane>.gen`. Otherwise
delete the child. This is first-write-wins per generation; windows.yml's
`concurrency` group serialises `main` runs, so two trusted jobs of one lane
rarely overlap, and when they do the loser is discarded cleanly rather than
corrupting the chain.

Capacity: each parent is a dynamic VHDX with a 60 GB maximum. The existing
"Cache mount state (pre-build)" and "Cache footprint report" steps measure
`NSC_CACHE_PATH` and already filter `$RECYCLE.BIN` and `System Volume
Information`, so they work unchanged on the cache volume (the guest exports
its actual `<letter>:\cache` path). `Optimize-VHD` on the parents is a
monthly runbook item.

### 4. Guest golden image

Built once by `ci/windows-runner/golden/build-golden.ps1` (elevated) without
running Windows Setup: it mounts the ISO, applies the "Windows 11 Pro"
index of `install.wim` to a new 120 GB dynamic VHDX with
`Expand-WindowsImage`, makes it bootable with `bcdboot`, drops a rendered
`unattend.xml` into `Windows\Panther` and the provisioning scripts into
`C:\provision`, then boots the disk once on the Default Switch (Internet
for downloads). The unattend creates `provision` (admin, auto-logon once)
and `runner` (standard), and its first-logon command runs
`provision-guest.ps1`; that script installs the machine-wide toolchain,
registers the two guest tasks, switches auto-logon to `runner`, registers
a logon task `slate-provision-runner-user` for `provision-runner-user.ps1`
(an HKLM RunOnce does not run for a standard user) (per-user rustup and
uniffi-bindgen-cs), and reboots. The specialize pass also sets
`PreventDeviceEncryption=1`, so the vTPM every VM carries never triggers
Windows 11 automatic device encryption of a disposable disk. The same pass
names the computer `slate-win`; phase 1 disables sleep and hibernation,
defers Windows Update, enables long paths, excludes `C:\actions-runner`,
`C:\dotnet` and the `runner` profile's cargo and rustup trees from Defender
real-time scanning (the cache root is excluded at job time, since its drive
letter is not fixed), and uses the `provision` account only during the
build. The per-user script writes the completion marker
`C:\Users\runner\.slate-golden-complete` and shuts down. The host verifies
the marker, removes the build VM and marks the VHDX read-only. Before the
final reboot the provisioning script runs `slmgr /cpky`, which clears the
product key from the registry (Windows keeps an installed retail key
readable by standard users in `DigitalProductId` until then), and deletes
the rendered unattend and `C:\provision\secrets.json`. The auto-logon
password remains in the guest registry, as auto-logon requires; it is useful
only inside a VM that is isolated and disposable.

Toolchain, matching the Namespace image the lanes run on today:

- Visual Studio 2022 Build Tools: `VCTools` workload, `VC.Tools.ARM64`,
  Windows 11 SDK.
- `rustup` with the pinned toolchain from `rust-toolchain.toml` (1.97.1) and
  the `x86_64-pc-windows-msvc` and `aarch64-pc-windows-msvc` targets
  pre-materialised.
- No .NET (#2118, CB-44, the owner's call of 2026-12-09; this replaces the
  .NET 10 SDK the image installed into `C:\dotnet` until then).
  Provisioning installs none. It creates `C:\dotnet` empty and owned by
  `runner`, and keeps the machine-wide `DOTNET_ROOT` and
  `DOTNET_INSTALL_DIR` pointing there and `C:\dotnet` on `PATH`, for re-runs
  of runs made before CB-44, whose `actions/setup-dotnet` installs there.
  Every CI job that runs .NET installs the SDK `global.json` pins itself
  (#1614, `scripts/windows/install-dotnet-sdk.ps1`), into its own
  `runner.temp`, from the exact archive and SHA-512
  `scripts/windows/dotnet-sdk.json` names, and puts it first on `PATH` and
  in the roots; no workflow uses `actions/setup-dotnet`. The build refuses
  to seal a fresh image with any entry in `C:\dotnet`.
- `rustup` installed per-user as `runner` (so `rustup target add` and
  `cargo install` write to `runner`'s own profile); VS Build Tools, git
  and PowerShell 7 (the MSI, on the machine `PATH`: every Windows lane
  runs its steps with `shell: pwsh`, and the image otherwise has Windows
  PowerShell 5.1 only) are machine-wide.
- Python 3.13 in the runner's tool cache
  (`C:\actions-runner\_work\_tool\Python\<version>\x64`), the
  `actions/python-versions` build that `actions/setup-python` would
  install, placed there by the image build as an administrator:
  setup-python's Windows installer needs administrator rights, which a job
  running as `runner` lacks (it would wait on a UAC prompt for ever), and a
  matching version in the cache makes it install nothing. The same
  directory is on the machine `PATH`.
- `runner` holds one privilege beyond a standard user's:
  `SeCreateSymbolicLinkPrivilege`, granted by phase 1 through the module's
  `Set-LocalUserRights`. The vault tests create symbolic links with
  `std::os::windows::fs`, which hosted runners can because they run as an
  administrator.
- `actions-runner` 2.338.0 unpacked at `C:\actions-runner`, owned by
  `runner` (its runtime files: `.env`, `jit.cfg`, `ready`,
  `bootstrap-error.txt`, the two bootstrap logs, `_work`). The guest scripts
  `bootstrap-system.ps1` and `bootstrap-runner.ps1` and a copy of
  `SlateCiHost.psm1` live in `C:\slate-guest`, writable only by
  Administrators and SYSTEM (`runner` reads), so a job cannot alter what
  SYSTEM runs at the next boot. The two scheduled tasks
  `slate-bootstrap-system` (SYSTEM, at startup) and `slate-runner-logon`
  (`runner`, interactive, at logon) run those scripts.
- `uniffi-bindgen-cs` at the tag pinned in
  `apps/slate-windows/uniffi-bindgen-cs.version`, in `%USERPROFILE%\.cargo\bin`
  of `runner`.
- `ci/windows-runner/golden/versions.json` is the golden image's single pin
  file (runner, Python, Git and rustup-init versions, each with its
  SHA-256 and, in `sources`, where the hash was published; Rust toolchain,
  uniffi-bindgen-cs tag, resolvers); it pins no .NET (CB-44). The Pester
  suite asserts its Rust and bindgen pins equal `rust-toolchain.toml` and
  `apps/slate-windows/uniffi-bindgen-cs.version`. The one evergreen
  download, the VS Build Tools bootstrapper, which Microsoft replaces at
  every release, so no hash can pin it, must carry a valid Authenticode
  signature from `Microsoft Corporation` instead; every download is checked
  one way or the other.

Refresh triggers (runbook): the Rust toolchain pin, the uniffi-bindgen-cs
tag, or the runner version (GitHub refuses runners older than its support
window). A move of the .NET SDK pin needs no refresh: provisioning installs
no .NET (CB-44). A refresh rebuilds the golden disk; cache parents are
untouched.

### 5. Workflow changes

Repository variable `WINDOWS_RUNNER_MODE`: `home` or `namespace`. Only the
exact value `home` selects the home pool (GitHub compares it ignoring case);
`namespace`, unset or any other value reproduces today's runners verbatim,
so a run that cannot read repository variables (a fork or Dependabot pull
request) never waits on the host (owner ruling, 2026-10-10). Every Windows
`runs-on` becomes an expression on it,
`vars.WINDOWS_RUNNER_MODE == 'home' && <home label> || <today's runner>`;
nothing else about job topology changes. The name mirrors
`MAC_RUNNER_MODE`; the Windows variable has no `auto` mode (D-3 chose
manual; superseded on 2026-10-11, when the router made fallback automatic
and `home-only` joined the values).

| Job | `home` | `namespace`, unset or any other value (today's runners, verbatim) |
|---|---|---|
| windows.yml `rust-tests` | `slate-win-rust` | `namespace-profile-winx64-fast[-pr];overrides.cache-tag=slate-windows-rust` |
| windows.yml `windows` | `slate-win-app` | `…;overrides.cache-tag=slate-windows-app` |
| windows.yml `windows-model-shard` | `slate-win-model` | `…;overrides.cache-tag=slate-windows-model` |
| windows.yml `flaui` | `slate-win-shell` | `windows-latest` |
| nightly.yml `windows-full-stress` | `slate-win-app` | `windows-latest` |
| windows-ci-pilot.yml candidates | new `home` choice: `build-app` → `slate-win-app`, `model-shard` → `slate-win-model`, `shell` → `slate-win-shell` (the other candidates keep their hosted shell) | unchanged |

Superseded on 2026-10-11 for `windows.yml`: a routing job sets each lane's
pool; the table's expressions remain the vendor fallback inside the lanes'
`runs-on`, verbatim.

Cache steps: the three `namespacelabs/nscloud-cache-action` steps gain
`if: ${{ vars.WINDOWS_RUNNER_MODE != 'home' }}`, and the nightly stress
job's GitHub-cache restore runs unless the mode is `home`. (Superseded on
2026-10-11: in `windows.yml` the cache step runs unless the lane's routed
pool is home, and `nightly.yml` treats `home-only` like `home`.) The
attestation and footprint steps run on both pools unchanged. The
`actions/cache` step for `uniffi-bindgen-cs` stays; on `home` the binary is already present and the
GitHub cache (shared across runners) hits anyway. The "Assert runner
architecture" steps are pool-neutral.

Build commands do not change: `generate-bindings.ps1` already honours
`CARGO_TARGET_DIR`, cargo honours it everywhere, NuGet honours
`NUGET_PACKAGES`, and the two junctions cover the registry and git caches.

The `flaui` job keeps its artifact handoff and the `gate` aggregate keeps
its four `needs`, so "build + test (windows x64)" means what it meant.
Collapsing the shell gate into the app lane on `home` is a follow-up, not
part of this change.

Fallback and return (the fallback is also the default: with the variable
unset or set to anything but `home`, every Windows job runs on today's
runners):

```bash
gh variable set WINDOWS_RUNNER_MODE --body namespace
```

```bash
gh variable set WINDOWS_RUNNER_MODE --body home
```

Header comments in windows.yml and nightly.yml record the pool switch and
point at the runbook; the 2026-07-31 Namespace rationale stays as history.

### 6. Repository settings (owner actions)

- Fork-PR workflow approval → **all external contributors**
  (`PUT /repos/coryj627/slate/actions/permissions/fork-pr-contributor-approval`
  with `approval_policy: all_external_contributors`).
- Default `GITHUB_TOKEN` permission stays read-only (already the case).
- No new repository secrets. The only new repository object is the
  `WINDOWS_RUNNER_MODE` variable.
- Recommended, recorded in the runbook, not done by this work: branch
  protection on `main` requiring "build + test (windows x64)".

### 7. Orchestrator design

Location in the repo: `ci/windows-runner/` (PowerShell 7, SPDX headers as in
`generate-bindings.ps1`).

```
ci/windows-runner/
  SlateCiHost.psm1          pure logic: queue selection, label parsing, admission,
                            commit predicate, KVP chunking, timeouts, state journal
  adapters/GitHub.ps1       REST calls (Invoke-RestMethod with the PAT)
  adapters/HyperV.ps1       New-VHD/New-VM/Start-VM/KVP/Merge-VHD wrappers
  orchestrator.ps1          the loop; wires adapters into the module
  install/setup-host.ps1    one-time elevated steps (features, account, switch, NAT,
                            ACL template, firewall rule, task, directories, ACLs)
  install/store-token.ps1   runs as slate-ci-host; stores the PAT
  golden/build-golden.ps1   golden image build (elevated, DISM-applied install.wim)
  golden/unattend.xml       template; golden/versions.json pins
  golden/provision-guest.ps1, golden/provision-runner-user.ps1   the two in-guest phases
  golden/guest/bootstrap-system.ps1, golden/guest/bootstrap-runner.ps1   the job-VM tasks
  tests/*.Tests.ps1         Pester 5, adapters mocked
```

Every GitHub and Hyper-V call goes through an adapter function so the module
is testable without a VM or a token. The journal under `C:\slate-ci\state`
is rewritten every tick; at start the sweep keeps only the handed-off VMs
that are still running and removes every other `slate-win-*` VM and
runner, so a loop restart keeps the jobs in flight and a host reboot
starts clean. Logs are
plain text with one line per state transition and never contain a JIT
config or token.

## Performance expectations

The serial WPF test step and the UIA gate are single-thread bound; the
9800X3D's per-core speed and V-cache are the main win, not core count.

| Job | Today | Estimate on `home` |
|---|---|---|
| rust-tests | 2 min | 2 min |
| app build + test | 28 min | 12–15 min |
| model shard (each) | 6 min | 4–5 min |
| shell gate | 17 min | 6–8 min |
| Boot + register overhead | ~30 s (Namespace) | ~40 s per job |
| Main push, wall | ~45 min | ~25 min with two slots (app → shell in one slot; rust → model0 → model1 in the other) |

These are estimates; acceptance records real numbers.

## Testing

- **Unit (Pester 5, CI on `ubuntu-latest` with pwsh, path-filtered to
  `ci/windows-runner/**`):** queue selection and ordering, exactly-one-label
  rule, admission with slot limits and retry caps, the commit predicate for
  every event/branch/repository/conclusion/shutdown/generation combination,
  KVP chunking at the 1,000-character boundary and reassembly, timeout
  arithmetic, startup sweep decisions, journal round-trip.
- **Host integration (manual, recorded in the runbook):** provision a VM
  from the golden disk, confirm from inside the guest that `10.77.0.1`,
  `192.168.0.49`, the tailnet and WSL ranges are unreachable while
  `github.com` is, confirm the `slate-cache` volume mounts and the
  junctions resolve, confirm the desktop session exists (`query session`).
- **Acceptance:**
  1. `workflow_dispatch` of windows.yml on a branch runs green on `home`.
  2. A push to `main` runs green and the orchestrator log shows three
     commits (rust, app, model) with generation increments; the shell lane
     shows no cache.
  3. The next `main` run's pre-build attestation reads warm for all three.
  4. A pull request run after that reads warm and the log shows "discard
     (event: pull_request)".
  5. Flip to `namespace`, dispatch, green; flip back, dispatch, green.
  6. Nightly dispatch runs the stress job on `slate-win-app`.
  7. Kill a VM mid-job: the job fails on GitHub, the sweep cleans up, the
     parent generation is unchanged.

## Operations

Runbook `docs/runbooks/self-hosted-windows-runner.md` covers: host install
(the elevated `setup-host.ps1` run needs one UAC approval on the console;
everything after runs unprivileged), token creation and storage, golden
image build and refresh, the fallback flip, draining (stop the task; VMs
finish or are turned off after the timeout), log locations, disk budget and
the 200 GB planning figure, monthly `Optimize-VHD`, runner version policy,
and what a host reboot does to in-flight jobs.

## Out of scope

- Automatic fallback (D-3): done on 2026-10-11.
- Collapsing the shell gate into the app lane.
- Moving mac or Linux lanes.
- Branch protection on `main` (recommended only).
- Nested virtualisation, GPU passthrough, or more than two slots.

## Open items

- Owner supplies the Windows 11 Pro key at golden-image build time (D-4).
- Owner runs the elevated host setup step at the console (one UAC prompt).
- Owner creates the fine-grained PAT and runs `store-token.ps1` as
  `slate-ci-host`.
