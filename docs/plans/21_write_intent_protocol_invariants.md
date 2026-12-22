# 21 — Write-Intent / Move-Marker Protocol: Invariant Model (W4-3)

Status: locked by the W4-3 adversarial review arc (PR #1076, rounds 12–41 plus
the post-round-41 design audit). Any change to `save_text`, structural moves,
the task-query sweep, or open-time recovery must be checked against this model
before shipping — the protocol was built one counterexample at a time, and this
document exists so that never happens again.

## Why this protocol exists

`save_text` writes the FILE before committing its index transaction, and the
SQLite cache is shared across processes (app + CLI). A post-write failure
therefore leaves disk newer than the index with no committed state another
process could observe. Structural moves have the mirror problem: the filesystem
rename and the `files.path` rewrite are separate durable events with no shared
transaction, and neither is ordered against another process's in-flight save.

## Durable state

- `text_write_intents (path, token PK, created_ms, registered_epoch)` — one row
  per in-flight writer or move-touched path ("marker"). Tokens are per-writer
  (round 22); every clear is token-scoped. There are exactly two kinds:
  - **Save markers**: `created_ms` = wall clock at registration; re-stamped by
    the transaction-boundary fence (rounds 26/32) so the stamp provably equals
    the file's epoch AT the write, under the writer lock.
  - **Move markers**: `created_ms` = `HELD_MOVE_MARKER_MS` (`i64::MAX`) at
    plant time (round 40); the move's terminal state re-stamps them aged.
- `files.index_epoch` — stamped from the one-row, database-wide monotonic
  `index_epoch_clock` inside every SUCCESSFUL full-file index commit
  (`index_saved_file`, both `index_file` arms; rounds 31–32). Structural moves
  ZERO it ("unknown incarnation", round 34). The fast-path scan skip does not
  stamp: a tuple match reads nothing.
- `structural_batch_inflight` — the batch move journal; consumed only by the
  atomic recovery finalization (round 40).
- The vault structural lock (sidecar file lock + in-process registry) — held by
  every move flow and open-time recovery across its entire lifetime, acquired
  BEFORE marker planting.

## The invariants

- **INV1 (no unmarked divergence).** Any actor that may make index ≠ disk for a
  path commits a durable marker for that path BEFORE the divergence-creating
  action: saves register before `write_file` (round 21); moves plant on BOTH
  sides of every rename before any filesystem mutation (rounds 35–38), holding
  the structural lock. Provable no-writes clear their own token (round 27).
- **INV2 (read-derived resolution).** A marker may only be cleared by: (a) its
  owner, token-scoped, atomically with the commit that removes the divergence;
  (b) a repair that performed a full read of disk under the writer lock; or
  (c) epoch supersession — permitted ONLY for markers whose stamp was taken
  under the writer lock at divergence-creation time, i.e. save markers after
  the round-32 fence. HELD move markers are NEVER superseded (design audit):
  their stamp is plant-time, their divergence is later. Moves never vouch for
  content they did not read (round 34 — epoch zero, not restamp).
- **INV3 (guaranteed convergence).** Every marker eventually becomes
  sweep-eligible — by aging (saves, move terminal re-stamp) or by orphan
  detection (held markers when the structural lock is provably free, claimed
  and HELD by the sweep through repair and read, rounds 40–41) — and the sweep
  then converges the path by reading: repair to disk truth, NotFound to
  deletion convergence (round 23), or file-condition containment.
- **INV4 (honest containment).** While a live, non-superseded marker stands and
  its repair fails on a FILE condition (Io / non-UTF-8 / oversize, round 29),
  the path serves honest-empty — never unverified rows — with the marker kept;
  database failures propagate loudly (round 29). Containment fences: token
  survival + epoch (rounds 29–32) for sweeps, epoch equality for the host
  route (round 31), and every Contained outcome leaves an aged healing marker
  (round 32).

## Cross-actor schedule notes (the ones that were bugs)

Saves × sweeps: fence re-registers swept or stale-stamped rows at the
transaction boundary and holds the lock through the write (26, 32).
Saves × saves: per-writer tokens; conflict refusals clean up (25, 27, 23).
Sweeps × quarantine: token fence + durable-epoch supersession + file-only
gating + healing markers (28–32). Moves × everything: both-sides held markers
before any rename; terminal ensure-and-age restores consumed markers (35–39);
orphan sweeps claim and hold the structural lock (40–41). Recovery: per-file
markers from `inflight.moved` planted all-or-nothing before the first
byte-mutating step, fail-closed with the journal retained; finalization
(re-assert + journal delete) is one transaction whose failure defers (37–40).
Reads: `note_tasks_bounded` and `tasks_for_file` read one WAL snapshot
(33, audit) — rowids recycle, so id→rows must not tear.

## Model-confirmation review resolutions (2026-08-02)

The single-pass model review surfaced eight classes; five became code fixes
(deletes/trash plant held markers; folder moves rewrite only their FROZEN
pre-rename snapshot; `.` path components are rejected — one canonical string
key per file; clock-anomaly markers (`now < created_ms`) are sweep-eligible;
`ensure_aged_healing_marker` counts only non-superseded or held rows), one
became a durability rule (below), and two are scope clarifications:

- **Durability rule.** Commits that must be durable BEFORE a filesystem
  mutation — save registrations, fence re-registrations, marker plants, the
  inflight journal INSERT — run under `PRAGMA synchronous = FULL`
  (`commit_durably`); everything else keeps WAL NORMAL. Inflight progress
  UPDATEs stay NORMAL deliberately: a lost counter only causes an idempotent
  re-reversal. Terminal aging and journal deletion stay NORMAL: losing them
  reverts markers to HELD/aged states whose convergence paths already cover
  re-entry.
- **Repair converges to SCANNER semantics.** `reindex_path_locked` indexes
  exactly as the scanner does: oversized files index as metadata-only (their
  tasks intentionally do not serve), and non-UTF-8 bytes decode lossily. A
  successful repair is BY DEFINITION convergence to what a scan would produce;
  the `FileTooLarge`/`InvalidUtf8` containment arms are defensive dead code
  for these normal cases and containment is effectively the `Io` class.
- **INV1 scope.** INV1 binds Slate-coordinated actors only. External editors
  mutate without markers by nature; their divergence is the watcher/scanner's
  domain, including the known coarse-mtime/same-size stat-tuple evasion — see
  accepted risk 5.

## Re-confirmation review resolutions (2026-08-02, second pass)

Three classes became code fixes: provider-invalid spellings (Windows reserved
names) are typed as provable no-mutation at the write and containable at the
sweep, so one bad API input can no longer poison queries; folder moves
classify every un-frozen prefix row by DISK TRUTH under the writer lock
(source-exists stays, destination-exists is rewritten and double-marked,
neither is marked for NotFound convergence), covering pre-rename entrants;
deletes keep rows and held markers for paths recreated between the filesystem
delete and the index transaction. Two classes are scope preconditions:

- **Canonical file identity (case/Unicode)** is a platform-wide property this
  protocol consumes but does not define. The raw-segment gate guarantees one
  key per exact spelling; case-insensitive and Unicode-normalizing volumes
  can still alias two spellings to one physical file, affecting links, rows,
  and search alike. Tracked as its own work item; the protocol adopts
  whatever canonical identity the platform layer establishes. **Satisfied
  by #1077** (`docs/plans/32_canonical_file_identity_contracts.md`): every
  mutation target binds to the filesystem's stored spelling, and the
  markers, rows, and epochs key on it. *Corrected by #1975 (2026-11-16):*
  that held for a save's and a delete's marker, not for a move's. A move
  plants under both spellings before the rename, so after a case-only
  rename one of its two markers was keyed on a spelling the volume does
  not store. The sweep's bind step, below, settles every marker under the
  stored spelling.
- **Same-protocol-version precondition.** All coordinated actors sharing a
  cache must run this protocol version. Sessions older than migration 035/036
  must not stay live across an upgrade; enforcement (open-time fencing of
  stale sessions) is an upgrade-machinery item, moot until W4-3 ships.
  **Enforced by #1078** (`docs/plans/33_upgrade_fence_contracts.md`): every
  cache-writer transaction begins through `db::begin_fenced`, which refuses
  — under the writer lock, before any mutation — unless the cache is at the
  schema version this build was opened at; the fence ships in the first
  release so every later schema bump inherits it.

## Final-confirmation review resolutions (2026-08-03, third pass)

Six classes, all resolved in code plus one register entry:

- **Membership fence** (`fence_prefix_and_mutate`): folder moves and folder
  deletes enumerate-and-mark the prefix under the SQLite writer lock — which
  blocks every coordinated save, since saves write inside their own writer
  transaction — and mutate the filesystem only while the verification holds.
  Late entrants are either marked before the bytes move or blocked until they
  are; persistent churn aborts before any mutation.
- **Deletes probe inside the writer lock, kind-aware**: the filesystem delete
  and the disk-truth probe run inside the index transaction; only PROVEN
  absence (Io NotFound) deletes rows and clears markers — live paths and
  unknown probe outcomes keep both.
- **Four-state stray classification**: source/destination probes distinguish
  Live / ProvenAbsent / Unknown; both-present keeps the SOURCE incarnation's
  row and marks both paths; any Unknown mutates nothing and marks both.
  Directory rows apply the same source-Live rule so file and directory trees
  cannot split.
  *Amended by #1955 (plan 47 CB-46, PR 46-03, 2026-12-22):* that sentence
  never held for folder rows. In the rule's first code (W4-3, 79e80eb8,
  #1076) the stray probe sorted each side into Live (`stat` succeeded),
  ProvenAbsent (NotFound) or Unknown (any other error), but a folder row
  under the moved prefix stayed only when `stat` of its old path
  succeeded: any error moved it, and the prefix's own row always moved.
  #1975 (c84a08ef, PR #1982) changed only the question the folder-row
  probe asks, from whether the old path is there to whether the volume
  stores it under that same spelling, so that a case-only rename moves
  the folder rows inside it; any other answer, a failed lookup included,
  still moves the row. 46-03 changes the stray probe
  (`session.rs:19805-19812`): a stray's old path is ProvenAbsent in two
  cases, when the volume answers it with the path this move gives the row
  (`session.rs:19807`) and when it gives no answer (`session.rs:19809`).
  Any other answer is Live, and a failed lookup is Unknown. A stray whose destination already has a row keeps its row, and
  both paths are marked (`session.rs:19832-19845`). The folder rows keep
  their rule (`session.rs:19903-19919`): a stray kept Live is marked and
  the sweep builds its destination's row, but a folder row has no marker,
  so a folder row kept at its old path would leave the moved folder with
  none until a scan. The file and folder trees can split in these cases,
  each until the next sweep or scan:
  - A stray kept Live under an in-vault junction ancestor while the
    prefix's folder row moved. The split is proven by
    `a_stray_row_under_an_in_vault_junction_ancestor_stays_live`
    (Windows). That the next sweep's bind step binds the path to the
    target's spelling and removes the row, and that a scan, which skips
    links, prunes it, is read from the code.
  - A stray kept Live under a source folder a racing save recreated, whose
    folder row moved with the prefix. Read from the code; this split is
    older than #1975 (79e80eb8). The next scan lists the folder.
  - A stray left at an Unknown probe. Read from the code. The next sweep
    reads both marked paths; when it finds the stray at its own spelling
    the row stays, and only a scan gives its folder a row again.
  - A stray whose destination already has a row. The file half, the
    stray's row kept under its old spelling and removed by the next
    sweep's bind step, is proven by
    `a_stray_row_whose_new_path_has_a_row_already_is_left_to_the_sweep`.
    The folder half is read from the code: that fact's vault holds no
    folder rows between the move and the sweep.
- **Per-path deferral**: a path whose HELD marker's structural claim fails
  defers every token — aged save markers included — and the host repair route
  returns Declined, so no repair can commit a mid-move snapshot.
  *Amended by #1955 (plan 47 CB-46, PR 46-03, 2026-12-22):* for
  `repair_or_contain_path` this holds only since 46-03. The route checked
  the held marker before its repair's transaction, so a move in another
  process could plant in between and lose its source row to the repair.
  The repair now reads the marker again under its writer lock, as the
  sweep's does (`session.rs:9512-9527`, in `reindex_path_locked`), and the
  route declines. Proven by
  `a_move_that_starts_after_the_host_repairs_marker_check_keeps_its_source_row`:
  the source row and the held markers stay, and once the move's lock is
  free the host's retry and the next sweep settle both spellings. The
  fact's mover is in the same process, so it holds the in-process claim;
  that a mover in another process is seen through the structural lock's
  sidecar file is read from the code.
  `reindex_path` makes no held-marker check.
- **Durable publication**: `atomic_write` syncs the destination parent
  directory after the rename on POSIX, so the marker-clearing index commit can
  never out-live the publication it vouches for. Windows relies on NTFS
  metadata journaling (register entry 12).

## The bind step (#1975, 2026-11-16)

A move marks both sides of its rename before the kernel call (INV1). After
a case-only rename (`A.md` to `a.md`), whether it landed, was refused or was
cut short, one of the two markers names an **alias**: a spelling the volume
resolves to a file it stores under another. The sweep repaired that marker
by its own spelling. The read answered through the alias, no row stood under
that exact path, and the repair inserted a second `files` row for one file
(contract 32 I3). Planting cannot avoid it: neither spelling is known to be
the stored one before the rename, and a crash can fall on either side of it.

The sweep now **binds** each selected marker before it repairs
(`bind_marker_to_stored_spelling_locked`). It asks the provider for the
stored spelling of the marker's path:

- **The marker's own spelling, or nothing there.** The sweep repairs the
  path as before. A path that names nothing still converges to deletion.
- **The lookup fails.** The error is that marker's repair error. Nothing is
  read through the spelling that did not resolve. A file condition is
  contained under the marker's own key and the marker stays (contract 32
  I7); anything else fails the query, as a repair's failure does.
- **Another spelling.** In one writer transaction a `files` row under the
  alias is removed, as the not-found arm removes one, and the selected
  tokens move from the alias key to the stored key. The repair that follows
  reads the stored spelling once and clears the tokens the sweep selected:
  the moved ones, and the stored key's own selected ones. A token the sweep
  did not select stands. A live writer's fresh token under the stored
  spelling is one, and it outlives the bind (round 22).
- **A move owns either spelling** (a HELD marker stands under the alias or
  under the stored spelling, and the structural lock cannot be claimed).
  Nothing is done for the alias marker in this sweep. The per-path deferral
  follows both spellings.
- **The answer moved.** The first lookup runs before the writer
  transaction, so another process's case-only rename can land in between,
  and the spelling taken for the alias is then the stored one, with the
  index row under it. The sweep asks again inside the transaction, after
  the held check. If the answer is no longer the same stored spelling,
  nothing changes in this sweep: the row, the tokens and their stamps stay,
  nothing is sent, and the next sweep binds the marker afresh. A coordinated
  mover has by then either committed (the second lookup sees its result) or
  still has held markers standing (the bind waited). A second lookup that
  fails is the marker's repair error, as the first one's is.

Checked against the invariants:

- **INV1.** Holds. The bind step plants nothing and mutates no file. It can
  leave the stored file with no row for a moment: where the only row stood
  under the alias, the row is removed and the stored spelling gets its row
  from the repair that follows. That gap is marked: the moved tokens commit
  under the stored key in the same transaction that removes the row, so no
  divergence is ever unmarked.
- **INV2.** The bind step clears nothing. A moved token is cleared where
  every token is: by the repair's commit after a full read under the writer
  lock, or by supersession if it is not held. A moved token takes the
  stored row's current epoch as its `registered_epoch` (0 with no row),
  stamped under the writer lock after the divergence it guards, so it is
  superseded only by a full-file index commit that lands after the move. A
  held token stays held and is never superseded.
- **INV3.** A moved token keeps its `created_ms`: an aged one is repaired in
  the same sweep, a held one under the same structural claim. A marker whose
  lookup fails stays and is tried again by every later sweep. A marker that
  waits (a move owns a spelling, or the answer moved) keeps its
  `created_ms` too, so the next sweep selects it again.
- **INV4.** Containment for a bound marker is keyed by the stored spelling,
  where the rows that serve are. Before, a marker under an alias contained
  nothing, because no row stood under its key.
- **Token discipline (round 22).** Only the selected tokens move. Where the
  stored key already holds the same token, the two rows merge into the
  stronger of each column (the later `created_ms`, so held wins; the higher
  epoch): the move cannot fail on the table's key and cannot weaken a
  marker.
- **Durability rule.** The bind commit precedes no filesystem mutation and
  stays NORMAL. Losing it puts the tokens back under the alias key, where
  the next sweep binds them again.
- **Scanner semantics.** Removing a row under a spelling the volume does not
  store is what a scan's prune does. The removal is not announced by an
  event: a host is told only that the stored note was read again
  (`Modified`). It is therefore recorded in the change feed as a scan's
  removal is, not as an own write. *Amended by #1704 (CB-31, the lead's
  ruling 4 of 2026-11-19):* where no row stood under the stored spelling
  (a mover stopped after the volume applied its case-only rename, so the
  only row was under the alias), the repair writes the stored spelling's
  first row, and the host hears `Created` instead.
- **Cost.** One stored-spelling lookup for each SELECTED path (a path's
  tokens are one candidate), and one more, inside the transaction, for a
  path that is an alias. A query with no marker, a fresh marker and a scan
  pay nothing.

The two host repair routes, `reindex_path` and `repair_or_contain_path`,
bind their path at entry as a save does, for the same reason.

Found on the way and fixed with it: the directory rule of the
final-confirmation review ("Directory rows apply the same source-Live
rule") asked whether a folder's old path was still there, and after a
case-only rename of its parent the old path answers as an alias. The rule
now keeps a directory row only when its path is stored under its own
spelling.

Facts: `session/tests/canonical_identity.rs`, the section headed #1975.

## The not-found arm acts only on a row that stands (#1683, 2026-11-17)

`reindex_path_locked` converges a path whose file is gone (INV3, round 23).
Its not-found arm did four things without asking whether a `files` row stood
at the path: it staged the graph's removal of the path, deleted the row,
moved the session's generation and announced `Deleted`. After a move that
landed (other than a case-only rename on a volume that answers both
spellings, which the bind step handles), the sweep repairs both of the
move's markers, and the old path then names nothing: no file, and no row,
because the move's own commit moved the row. So the first task query that
covered the old path after a rename, in the session that made it or in any
other session on the vault, announced the old path as deleted, and a host
could mark an open tab of the note missing (#1683). Where the session's
graph held no node for the path, the staged removal met the graph's
`debug_assert!` for a removed file with no node: a debug build panicked, and
a release build dropped the whole graph index and rebuilt it on the next
graph query.

The arm now reads, in the same writer transaction and before it stages
anything of its own, whether a `files` row stands at the path:

- **A row stands.** As before: the graph's removal is staged, the row is
  deleted, and after the commit the graph ops are applied, the generation
  moves and `Deleted` is announced.
- **No row stands.** The selected tokens, if any, are cleared in the same
  commit, and nothing else is done: the graph sink is dropped without being
  applied, the generation does not move, and no event is sent. The sink is
  dropped because `index_file` stages a new path's graph addition before it
  reads the file, so a file gone between the stat and the read leaves an
  addition for a row that was never inserted. The path had already
  converged, so the repair changed nothing outside `text_write_intents` and
  says nothing. A host learns of another session's move from its next
  change-feed window, which records it as a rename.

Round 24's rule, recorded here for the first time: the event's kind follows
the outcome. A repair that indexed the path again from disk announces
`Modified`; a repair that removed a row announces `Deleted`, because a
convergence to deletion announced as `Modified` left hosts showing the note
as existing. A read that finds the content already indexed still announces
`Modified`: the content hash cannot say "unchanged", because a quarantined
row keeps its hash while its task rows are gone, and its heal must be
announced. *Amended by #1704 (CB-31, the lead's ruling 4 of 2026-11-19):* a
repair that writes the path's first `files` row (no row stood under the
path: a file the index never held, or a create or save that landed
unindexed) announces `Created`, as a save of a new path does, and heals the
dangling links that name the path in the same commit. A host re-seats a tab
missing at that path on `Created`, which it does not do on `Modified`.

Checked against the invariants:

- **INV2.** Unchanged. The marker is cleared by a repair that read the disk
  under the writer lock (the read answered not found), and on both branches
  only the tokens the sweep selected are cleared, in the repair's own commit
  (round 22). The host routes (`reindex_path`, `repair_or_contain_path`)
  select no tokens and clear none, as before.
- **INV3.** Holds. Both branches end with the path converged and the
  selected tokens cleared. "NotFound to deletion convergence" means that no
  row stands at the path after the commit, whether the repair removed one or
  none was there.
- **Scanner semantics.** Holds more closely than before: a scan that meets a
  path with no file and no row writes nothing and announces nothing, and now
  the repair does the same.
- **The bind step.** Its text above stays true. A path that names nothing
  still converges to deletion, and the alias row it removes "as the
  not-found arm removes one" is a row that stands.
- **INV1, INV4 and the durability rule.** Not touched. The arm plants
  nothing, contains nothing and precedes no filesystem mutation.

Facts: `session/tests/repair_announcement.rs`, and the two facts that pin
round 24 (`deleted_file_intents_converge_instead_of_poisoning_queries` in
`session/tests/tasks.rs`, `a_marker_under_a_path_that_names_nothing_is_settled_as_before`
in `session/tests/canonical_identity.rs`).

## Accepted-risk register (documented, not defects)

1. `create_exclusive_binding` (new-file publish) can crash post-write with no
   marker: the residue is a file with NO index row — honest-absent until the
   watcher/scan discovers it, the same posture as any externally created file.
   Nothing stale serves.
2. Markers gate TASK surfaces only. FTS, links, and graph data for a contained
   or mid-move path can serve stale until the next scan re-reads it. Widening
   the protocol to those surfaces is future work, not a W4-3 defect.
3. Compensation re-assertion after a failed move transaction is best-effort:
   if it also fails, the planted rows remain HELD and the released structural
   lock makes them orphan-sweepable — covered by INV3, at the cost of one
   extra read.
4. A crashed recovery whose reversals ran but whose finalization deferred
   re-enters idempotently: physical/index truth detection tolerates the
   already-reversed state, and rewrite restoration is hash-guarded CAS.
5. External-edit staleness: an external same-size, coarse-mtime rewrite can
   evade the scanner's stat fast path with no marker. Watcher events cover the
   ordinary case; the pathological tuple-collision case is a filesystem
   limitation accepted vault-wide (see round-13's stat-poison for the repair
   path, which never fast-paths).
6. Quarantine DB failures are reported as the original file error (the
   database root cause is logged context, not the surfaced error); fail-closed
   behavior is what matters and is preserved.
7. Host containment's epoch-equality fence can theoretically ABA across a
   move-out/move-in with equal zero epochs; it requires several independent
   events and the planted healing marker converges the transient containment.
8. Fresh and actively-HELD markers do not gate task reads: queries may serve
   the committed pre-operation snapshot until the operation commits or the
   marker becomes sweep-eligible. This transient, bounded, marked staleness is
   intentional — the alternative is blocking reads on every in-flight write.
9. Batch-trash marker release is best-effort after proven outcomes; an
   uncleared marker costs one orphan-sweep read, never correctness. Its
   late-descendant and same-kind-recreation schedules leave residues covered
   by kept markers plus orphan sweeps or the requires_rescan invalidation.
10. A 64-bit token collision combined with one writer's post-write failure and
    the colliding writer's pre-write cleanup could erase a shared marker;
    below the bar by probability.
11. Delete-vs-recreate residue in the crash arm remains the honest-absent /
    marker-heals class; the live arm now keeps recreated rows by disk truth.
12. Windows directory-entry durability after rename/delete relies on NTFS
    metadata journaling ordering rather than an explicit directory sync (std
    exposes none); POSIX parents are synced explicitly.
13. `VaultProvider::write_file` returning `InvalidPath` is treated as
    pre-mutation by contract; the shipping filesystem provider satisfies this,
    and any future provider must preserve it or the marker-clearing rule must
    be revisited. Since #1452 the filesystem provider on macOS and Linux also
    refuses with `InvalidPath` when a folder on the path is a symbolic link or
    not a folder; its pinned walk refuses before anything is staged, so the
    rule holds (`write_ancestor_links.rs` pins the cleared marker).

## Rules for future changes

- New fallible steps between a save's registration and `provider.write_file`
  must clear the token on their error path (round 27's invariant comment).
- New `files.path` mutation sites must plant both-sides held markers first and
  ensure-and-age them in their index commit. New DELETION sites plant held
  markers before the filesystem delete and clear them token-scoped with the
  row deletion.
- Folder-scale index rewrites operate on the FROZEN pre-mutation snapshot the
  markers were planted for — never a fresh prefix enumeration.
- Pre-filesystem-mutation durable commits go through `commit_durably`.
- New task-read entry points must sweep first, bind the returned orphan guard
  across the read, and read from one snapshot.
- A repair reads a path under the spelling the volume stores (#1975). A new
  caller of `reindex_path_locked` binds its path first; a marker is bound by
  the sweep. A NEW disk-truth probe that must tell "this path is still its
  own entry" from "this path answers as an alias" asks for the stored
  spelling, not for existence. One existing probe is a named exception: the
  stray-file classification in `rename_prefix_in_index` still asks for
  existence. After a case-only folder rename it sees a stray's two spellings
  as both present, keeps the row under the old one and marks both sides, and
  the next sweep's bind step removes that row and reads the stored spelling.
  It converges one sweep later and is left as it is.
  *Amended by #1955 (plan 47 CB-46, PR 46-03, 2026-12-22):* the exception
  is closed but for one case. The stray probe asks for the stored
  spelling, and after a case-only folder rename the stray's row moves with
  the folder. Where a row already stands at the stray's destination (a
  save through the alias wrote it), the stray stays under the old
  spelling, marked, until the next sweep's bind step removes it
  (`session.rs:19832-19845`; proven by
  `a_stray_row_whose_new_path_has_a_row_already_is_left_to_the_sweep`).
  The rule is under "Four-state stray classification" above.
- Epoch stamps may only be written by code that read the file's bytes inside
  the same transaction (or zeroed by moves). Never stamp as bookkeeping.
- Test seams follow the `SLATE_TEST_*` env pattern, path-substring-triggered,
  serialized under `ENV_FAULT_GUARD`/`EnvFaultLock`; regressions must be
  bite-verified (temporarily disable the fix and watch the assert fail).
  *Amended by #1955 (plan 47 CB-46, PR 46-03, 2026-12-22):* one seam is
  not an environment seam: `orphan_repair_seam` (`session.rs:1226-1248`),
  a thread-local closure that runs once at the point a fact needs, after
  the sweep has selected and bound its markers (`session.rs:9011-9012`)
  and after `repair_or_contain_path`'s held-marker check
  (`session.rs:8345-8346`), so the fact can start a move from a second
  connection there. An environment variable can name a path to fail but
  cannot carry a move's steps, and a thread-local keeps facts that run in
  parallel from seeing it. No release or library build can reach it: the
  module and both call sites are `#[cfg(test)]`, which only the crate's
  own unit-test build sets.
- A repair's effects outside the index (an event, a graph operation, a
  generation bump) follow from a row it wrote or removed, never from the arm
  it took (#1683). A repair that finds no row and no file clears its
  selected tokens, changes nothing else and announces nothing.
