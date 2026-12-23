# W5-4 — File management commands + the mutation harness (#744): contracts

Scope (spec §W5-4): the eight `slate.file.*` matrix rows, structural
undo, `StructuralReport` consumption, and the differential mutation
harness that is this issue's ship gate. Written BEFORE implementation
per `24_red_team_protocol.md` §0. The divergence (FD) and
accepted-risk (FR) registers are owner-recorded and **off-limits for
review re-litigation** — a reviewer may report that an entry is
factually wrong, not that the trade-off should be re-made.

Contract numbering is per-wave. "F3" here is unrelated to any other
document's contract 3.

## The findings that shape this issue

**1. "Bulk rename" is not in this issue.** The spec's own ownership
correction (w5_spec.md:34) routes the mac bulk-rename sheet to W4-4's
property bulk-rename, which shipped; **no file batch-rename primitive
exists or is claimed**. The title's phrase survives only as harness
scenario vocabulary.

**2. The issue's `StructuralReport` precedent does not exist.** No
Windows call site consumes `StructuralReport` — the W4-7 citation is
wrong. Tab retargeting after renames works today via the core
file-change EVENT stream (`HandleFileChange` → `RetargetPath`), not
the report; every single-entry mutation's `Rewritten`/`Failed`/
`UndoOpIds` are dropped on the floor, and the single-entry
`MoveFile`/`MoveFolder` FFIs are entirely unused. W5-4 adds the
report consumption; the event route stays (F9).

**3. Five of the eight "pending" rows already have working
implementations** registered under their exact ids (newNote,
newFolder, rename, moveTo→batch, delete→batch). The pending status is
literally true only for `duplicate`, `copyPath`, `revealInFinder`.
The real deliverable per existing verb is PARITY (mac flows, copy,
report consumption), not existence — ranked in the phase plan below.

**4. The Windows folder-rename probe is the raced probe mac removed.**
Windows branches on a host-side `HasFolderNote` check; mac routes
EVERY folder rename through the compound `renameFolderWithNote` FFI
because "presence is decided in CORE at operation time under the
structural lock (a Swift-side probe raced external creates)". W5-4
fixes the Windows branch to mac's rule (F3).

**5. Cancellation is not host-drivable.** No mutation FFI takes a
`CancelToken`; `RewriteFailureKind::Cancelled` is a reserved shape no
core site constructs. The spec's "cancellation" scenario cannot be
driven from a host today. It is REDEFINED for this issue (FD-6) as
the pre-mutation abort the marker-plant fault seam provides (nothing
mutated — the observable a user's cancel would produce), and true
mid-operation cancellation is recorded against future FFI.

**6. Interruption reachability splits the harness.** Host-reachable
(both platforms, across the FFI, via the env-var fault seams compiled
into release core): pre-mutation abort (`SLATE_TEST_FAULT_PLANT_MARKERS`
— runs before any fs mutation in moves, batch moves, and deletes),
mid-rewrite save faults (`SLATE_TEST_FAULT_PRE_WRITE`/`_AFTER_WRITE`
keyed to a rewriting file's path — link rewrites run through
`save_text_locked`, so a rename-with-rewrite interrupts
deterministically, producing `Failed[]` and the disk-newer-than-index
state), and reopen-recovery finalization. NOT host-reachable:
mid-BATCH partial interruption and provider-fault rollback — the
batch fault hooks and `FaultInjectingProvider` are `pub(crate)`, and
the FFI constructor is `OpenFilesystem` only. Those scenarios run
core-side (the 71-test `structural_batch.rs` suite is the existing
oracle; H4 records the split).

## Contracts — the verbs

**F1 — `slate.file.newNote`.** Auto-named untitled create, mac's
flow: name from the unique-untitled sequence (`Untitled.md`,
`Untitled 2.md`, `Untitled 3.md`, …), write via **`CreateExclusive`
only** (typed `DestinationExists`; never a pre-check), destination =
the sidebar creation-parent rule (shared with W5-3's T12). On
success: targeted tree update, open in the current tab, then the
selection **hands off to inline rename** with the stem selected (the
F2 flow re-armed programmatically). Announce **"Created note
{leaf}."**; failure **"Could not create note {name}: {reason}"**
(residue channel, F11). The shared `MutationName` text-box flow it
replaces goes away for this verb; CanExecute is selection-independent.
Chord: none — deliberately unbound (FD-1, the recorded TD-6-family
asymmetry).

**F2 — `slate.file.newFolder`.** Same shape: auto-name
`Untitled Folder` (unique-suffixed), **`CreateFolder`** (returns
`StructuralReport` — consumed per F9), inline-rename hand-off,
announce **"Created folder {leaf}."** / failure **"Could not create
folder {name}: {reason}"**. Chordless on both platforms.

**F3 — `slate.file.rename`.** F2 stays the chord (recorded
divergence). The mechanics stay Windows' pseudo-inline flow (the
expander field with the stem selected; Enter commits, Esc restores) —
FD-2 records the presentation divergence from mac's true in-row
field. Changes:
- Folder renames go through **`RenameFolderWithNote`
  unconditionally** — core decides folder-note presence under the
  structural lock (finding 4). File renames stay `RenameFile`.
- The returned report is CONSUMED (F9): retarget from `Moved`,
  announce **"Renamed {old} to {new}."** with the suffix
  **", updated links in N notes."** when `Rewritten` is non-empty
  (N = distinct rewritten paths), surface `Failed[]` per F9's
  refusal presentation, push the inverse onto the undo stack (F10).
- A rename failure **keeps the field open** with the reason inline
  (core's message relayed; the current flow's silent field-reset is
  the defect this fixes).

**F4 — `slate.file.moveTo`.** The Move-To picker replaces the raw
destination text box — the keyboard-first, drag-free move path:
- An in-window Fluent sheet (the W5-3 sheet idiom: `ModalSurface`
  member, admission via the established `Decide*` shape, focus
  capture/restore, Esc cancels): a filter-as-you-type list of every
  vault folder (paged `ListDirChildrenPage` walk, 50k cap), plus a
  pinned **"Vault root"** row and a **"New Folder…"** row (creates
  then moves — one user gesture, two core ops); **illegal
  destinations filtered before the pick** (the item's current
  parent; a folder's own subtree).
- One selected item → **`MoveFile`/`MoveFolder`** (the unused
  single-entry FFIs) with report consumption per F9; announce
  **"Moved {name} to {destLeaf}."** (destination `""` speaks
  "vault root") + the links suffix; inverse move pushed (F10).
- Multiple batch-checked items → `BatchMove` (as today), ONE summary
  **"Moved N items to {dest}."**; the batch report's `OpId` is the
  `UndoBatchMove` handle (F10). The shipped `Standing`-driven path
  transforms and summaries stay.
- The command targets the tree SELECTION when no batch checks are
  active (today it is dead without both checks and a typed
  destination — that CanExecute defect retires with the text box).
- Chord: mac ⇧⌘M stays `UnboundOnWindows` (FD-1).

**F5 — `slate.file.duplicate`** (new verb). mac's composition, no new
FFI: `ReadText(source)` + a `CreateExclusive` loop advancing on
`DestinationExists` (bounded, 200 candidates), with mac's
Finder-parity namer verbatim: `a.md → a copy.md → a copy 2.md`; an
existing ` copy`/` copy N` stem re-uses its base (`a copy.md → a
copy 2.md`, never `a copy copy.md`). Files only — a folder/multi
selection announces the canonical **`DuplicateFilesOnly`** ("Duplicate
applies to files only.") — the event exists in the vocabulary and is
consumed here for the first time on Windows. Success announces
**"Duplicated {source} as {candidate}."**; duplicate is a structural
history BARRIER (clears the undo stacks — mac's rule for creates).

**F6 — `slate.file.delete`.** mac's #860/#852 semantics replace
always-confirm:
- Files and EMPTY folders trash immediately — **no confirmation**
  (Finder parity). A **non-empty folder** (or a batch containing
  one) stages a styled confirmation; the child-count probe re-runs at
  stage time so a stale zero count cannot bypass it.
- Confirmation copy, mac-verbatim with the established Recycle Bin
  adaptation (FD-3): title **"Move “{name}” to the Recycle Bin?"** /
  batch **"Move {N} items to the Recycle Bin?"**; message **"Move
  “{name}” and its {N} items to the Recycle Bin. Slate can't undo
  this action."** / batch **"Move {N} items, including {M} folders
  with contents, to the Recycle Bin. Slate can't undo this
  action."**; buttons **"Move to the Recycle Bin"** (destructive) /
  **"Cancel"**. **Bare Enter never confirms**; Esc cancels; focus
  returns to the tree. The dialog rides an injectable seam with
  pinned labels (the `HistoryConfirmationDialog` precedent) — the
  bare `Func<string,bool>` `_confirmDestructive` seam is superseded
  for this verb.
- Targeting unified: `slate.file.delete` acts on the TREE SELECTION
  (mac parity — one-or-more items); the batch-checkbox flow keeps
  `slate.sidebar.trashSelected` semantics unchanged. Chord: the
  **Delete key, tree-scoped** (FD-4 — mac's ⌘⌫ maps to the Windows
  deletion convention; tree-scoped exactly as mac's is).
- FFI: selection of one file/folder → `DeleteFile`/`DeleteFolder`;
  multi → `BatchTrash`. Trash is **not undoable** and is a
  structural-history barrier (stacks cleared, mac's rule); open tabs
  at deleted paths follow the shipped event-stream invalidation.
- Announce **"Moved {name} to the Recycle Bin."** / **"Moved {N}
  items to the Recycle Bin."**; the shipped batch summary family
  (partial/unknown/rescan arms) stays.

**F7 — `slate.file.copyPath`** (new verb, nearly free). Copies the
**vault-relative path** (mac's semantics — the tree path string)
through the `_copyText` seam; announces the canonical
**`SelectionCopied`** ("Copied.") — the CopyWikilink pattern.
Exactly-one-item capability.

**F8 — `slate.file.revealInFinder`** (new verb). Windows surface:
`explorer.exe /select,` on the vault-resolved absolute path.
**Label: "Reveal in File Explorer"** — FD-5 records the deliberate
label divergence (the P3 byte-identical-label census gets the
divergence disposition the `ChordTableEntry` row supports). No
announcement (the OS surface change is the feedback), no chord, no
undo. Exactly-one-item capability.

## Contracts — cross-verb machinery

**F9 — `StructuralReport` consumption.** Every single-entry mutation
consumes its report at the call site:
- `Moved[]` → immediate `RetargetPath` per pair. The event-stream
  retarget stays wired and MUST remain idempotent under the double
  fire (report-first, event-second no-ops on already-retargeted
  tabs) — the report gives synchronous truth plus facts the event
  cannot carry.
- `Rewritten[]` → the ", updated links in N notes." announcement
  suffix (distinct paths).
- `Failed[]` → a recorded refusal presentation: per-file failures
  never abort the operation (core's rule); the host surfaces "Links
  in {N} notes could not be updated." with the affected paths
  reachable (fail-closed presentation, core's failure kinds relayed —
  never re-told).
- `OpId`/`UndoOpIds` → the undo stack entry (F10).

*Addendum 2026-11-17 (plan 47 CB-9b, #1889, CD5(b)):* a consumed report's
`Rewritten[]`, a batch move's, and those of the undo or redo of either, also
bring each clean open tab on a rewritten note up to the rewritten bytes,
after the `Moved[]` retarget, with no undo step back across them and the
caret kept on its line. A tab is taken only when it holds the bytes from
before the rewrite and a read made then holds the bytes after it. A dirty
tab, a tab on other bytes, and a note with a save or an operation admitted
are left as they were, for the change event. The rewrite stays outside the
save chain, and no other sentence is spoken for a tab it brings up, since
the suffix already counts the notes, with one exception: a reading-mode tab
over the reading view's 2,000-block ceiling re-projects and re-speaks its
notice, "Reading view shows the first 2,000 blocks of this note. Switch to
the editor for the full text." (the plan lead's ruling on the red team's
M1; the remedy is filed as #1999).

*Addendum 2026-12-23 (plan 47 CB-46, PR 46-15a, #1955 comment 6978967335
A13):* for each `Rewritten[]` entry, one `Failed[]` entry of kind `other`
for the same path whose detail starts with core's "rewrite reached disk
but bookkeeping failed" is that rewrite's bookkeeping failure: the rewrite
reached disk and its bookkeeping failed after it. Its links were updated,
so it counts in the ", updated links in N notes." suffix and is not
surfaced as "Links in {N} notes could not be updated." The match is by
path, kind and the start of core's detail. Every other failure on that
path still surfaces, including a second `other` failure in other words (a
landed rewrite whose op-log anchor then failed) and a genuine failure, in
the second hop of a compound folder-note rename, of a note the first hop
rewrote.

**F10 — Structural undo (the Windows first).** Scope: mac's #871
model, minus nothing the FFI supports:
- A host-side LIFO stack of inverse operations per vault (rename ↔
  rename-back, move ↔ move-back — mac's re-run-the-forward-FFI
  model; batch move → `UndoBatchMove(opId)`). *Amended
  (implementation finding, recorded in the mutation-golden README):*
  compound folder-note renames also reverse by re-running
  `RenameFolderWithNote` with inverse arguments — the recorded
  `UndoOpIds` sequence is not host-executable as FL6-1 documented it,
  because `undo_structural` admits only the LATEST journal row and
  every undo journals itself; #1127 corrected the core contract text
  to record the field as the journal record and the forward-inverse
  re-run as the host model. For the same reason a batch entry is undoable only
  while its row is still the journal's latest — any newer step
  purges recorded batch entries from both stacks rather than letting
  them surface later as a false "files have changed".
- Recording rules per verb (mac's exact table): rename & move =
  undoable; newNote/newFolder/duplicate (and W5-3's template create)
  = **history barrier** (stacks cleared); trash = not-undoable AND a
  barrier.
- Routing: **Ctrl+Z / Ctrl+Y route to structural undo/redo only
  while the files tree owns focus and no inline rename is active**
  (mac's `undoTargetsStructural` gate translated; everywhere else
  the editor's own undo stack keeps the chord). Tree-scoped
  delivery, like F2-rename.
- Empty-stack chord announces **"Nothing to undo."** (mac verbatim);
  an executability preflight that finds changed files drops the
  suspect history and announces **"Can't undo — the files have
  changed."**; completed ops announce **"Undid/Redid move of {x}." /
  "Undid/Redid rename to {y}."**
- Vault transition clears the stacks (workspace-lifetime state).

**F11 — Announcements.** The mutation sentence family is deliberately
**host-composed residue on both platforms** (mac's U2-6 wrappers
carry the same W0.5-3 markers) — this issue ships mac-verbatim
sentence parity in the residue channel with the established Recycle
Bin adaptation, and adopts the two canonical events that already
exist: `SelectionCopied` (F7) and `DuplicateFilesOnly` (F5). No new
canonical events (a cross-language vocabulary change is beyond #744;
FR-1 records it).

## Contracts — the mutation harness (the ship gate)

**H1 — Architecture: the shipped two-oracle mechanism, extended.**
The harness follows the read-side §W-A pattern exactly, because it is
the mechanism CI runs today: **shared committed goldens asserted
independently on each platform** (transitive cross-platform
equality), Windows as the regen authority (mac Swift is not locally
compilable; the read harness records the same rule), canonical JSON
per `CanonicalJson.cs`'s rules. Concretely:
- `tools/ParityHarness` gains a **mutation mode** (`--mutations --out
  <dir>`): builds a deterministic fixture vault, drives the scenario
  scripts (H3), serializes each scenario's terminal state, writes
  one artifact per scenario.
- Goldens: `crates/slate-core/tests/fixtures/mutation_golden/`.
- CI gates: a `MutationHarnessCensus` in SlateWindows.Tests re-runs
  in-process and byte-compares (the ParityHarnessCensus split); a
  Swift XCTest twin mirrors the scenario driver + serializer against
  the SAME goldens. Both green ⇒ the differential oracle holds; the
  goldens ARE the platform-independent oracle.

**H2 — The scenario artifact** (per scenario, canonical JSON):
- `tree`: ordered `{path, size, sha256}` for every file under the
  vault, **excluding `.slate/`** (cache bytes and oplog stems are
  legitimately platform/run-variant), forward slashes, byte-exact
  content pinned by hash (line endings never normalized — decision 9).
- `oplogs`: per vault-path `ReadOplog` projections with the
  normalization rules pinned by research: `TimestampMs` dropped;
  entries as `{opKind, contentHashBefore, contentHashAfter,
  payloadSha256}` in order; `.oplog` stem names never compared
  (random salt); `UserActorId` constant `"local"` via the FFI.
- `links`: the read-harness `LinksArtifact` re-emitted over the
  terminal vault — the referential-integrity oracle (H5-4).
- `reports`: each step's returned report, normalized — error-message
  strings reduced to failure KINDS/stages (platform io-text varies);
  `OpId`s recorded sequence-relative; `SaveReport.NewMtimeMs`
  dropped.
- `refusals`: each step expected to refuse records the typed
  exception kind (e.g. `DestinationExists` with the existing path's
  spelling).

**H3 — The scenario set** (each a scripted sequence over the fixture
vault; each asserted against BOTH oracles):
- **S1 occupied destination**: create/rename/move onto an occupied
  path (disk and case-insensitive-index arms) → typed
  `DestinationExists`, nothing written, unrelated files byte-
  unchanged.
- **S2 retry-after-conflict**: S1's refusal → remove the conflict →
  retry the identical op → success; the terminal state is
  byte-identical to the never-conflicted run (idempotence).
- **S3 rewrite interruption** (host-drivable, finding 6): a rename
  whose link-rewrite set includes a file keyed to
  `SLATE_TEST_FAULT_AFTER_WRITE` → the move lands, the faulted
  rewrite reports in `Failed[]`, the remaining rewrites land, and
  the terminal artifact captures the recorded divergence honestly;
  the `_PRE_WRITE` twin leaves the faulted file byte-unchanged. The
  reopen-recovery arm (`_RECOVERY_FINALIZE`) asserts the journal
  survives and the next open completes it.
- **S4 undo round-trips**: single rename, single move, the compound
  folder-note rename (two-op `UndoOpIds` sequence), and a batch move
  via `UndoBatchMove` — each undone to a **byte-exact** prior state
  (hash-verified, core's recorded pre-op hashes), then redone;
  plus the typed rejections: undoing a non-latest op ("only the
  latest structural op is undoable"), `UndoBatchMove` when the
  latest row is not a batch.
- **S5 pre-mutation abort** (the cancellation analog, finding 5 /
  FD-6): `SLATE_TEST_FAULT_PLANT_MARKERS` aborts a move, a batch
  move, and a delete before any fs mutation → the vault is
  byte-identical to pre-op, the op journals nothing user-visible,
  and a subsequent retry succeeds cleanly.
- **Core-side residue (H4)**: mid-batch partial interruption,
  rollback, `RollbackIncomplete`, and reopen recovery of a torn
  batch stay core-side in `structural_batch.rs` (71 tests). W5-4
  adds there only what the invariant list finds ungated, as
  FFI-SHAPED sequences (the ops a host would issue, in host order).

**H4 — The reachability split is recorded, not hidden.** The harness
README section in the artifact dir states which scenarios run
host-side on both platforms and which invariants are held by
core-side tests, with the `pub(crate)` seam boundary as the reason.
A future FFI cancellation seam upgrades S5; recorded in FR-2.

**H5 — The seven invariants** (asserted per scenario where
applicable, with research-pinned scoping):
1. Unrelated files byte-unchanged (tree-hash compare against the
   scenario's untouched set).
2. Destination never clobbered (S1/S2; #911's primitive underneath).
3. Rollback byte-exact **for the operations core guarantees it**:
   occupied-destination preflight and the marker-plant abort. Where
   core itself admits residue (single-move tx1 best-effort revert,
   `RollbackIncomplete` batches), the invariant is that the residue
   is TYPED AND REPORTED (`rollback_failures`, `requires_rescan`),
   never silent — FR-3 records the scoping.
4. Referentially correct link rewrites: every previously-resolved
   link resolves post-rewrite, targets equal moved identities
   (the `links` artifact; core's referential-stability census is the
   prior art).
5. Transactionally consistent op-logs per H2's projection:
   `PathChanged` markers precede rewrite batches, hash chains
   connect, `CreateExclusiveBytes` records no entry (by contract).
6. Idempotent retry (S2's byte-identity).
7. Byte-exact undo restoration (S4, hash-verified).

**H6 — Determinism rules.** Fixture vault built by the harness from
committed fixture content (not a checkout copy with live caches);
fixed name sets; no wall-clock in any artifact; scenario scripts are
data (an ordered op list) shared verbatim between the C# driver and
the Swift twin so "identical sequences on both platforms" is
enforced by construction, not by review.

## Divergence register (owner-recorded; off-limits for re-litigation)

- **FD-1 — Chord surface**: newNote/newFolder/moveTo stay chord-
  unbound on Windows (the recorded UnboundOnWindows divergences
  stand); rename stays F2; delete gains the **Delete key**,
  tree-scoped (mac ⌘⌫'s Windows convention twin); undo/redo are
  Ctrl+Z/Ctrl+Y **tree-scoped only** (the editor owns them
  elsewhere — mac's focus-gate translated).
- **FD-2 — Rename presentation**: Windows keeps the expander-field
  pseudo-inline rename (Enter/Esc semantics identical to mac's
  field); mac renames in-row. Mechanics, not semantics.
- **FD-3 — "Recycle Bin"** replaces "Trash"/"the system Trash" in
  every user-visible string (established at W1-2; delete
  confirmation copy adapts mac's sentences verbatim otherwise).
  *Carve-out (red team):* SHARED registry labels stay mac-byte-
  identical — the P3 census admits no label divergence for a shared
  id, so `slate.file.delete` keeps mac's "Move to Trash" label while
  its Windows-authored hint, every sentence, every button, and every
  Windows-only label say Recycle Bin. FD-5's `LabelDivergence`
  mechanism is reserved for surfaces the OS itself names (Finder →
  File Explorer), not word-preference relabels.
- **FD-4 — Delete chord**: Delete key vs mac's ⌘⌫; tree-scoped on
  both.
- **FD-5 — "Reveal in File Explorer"** label vs mac's "Reveal in
  Finder"; the P3 label census carries the disposition.
- **FD-6 — "Cancellation" scenario redefined** (finding 5): the
  original harness's cancellation observable is the pre-mutation abort
  (S5). Trash now has cooperative cancellation through preparation and
  between batch items (FR-11); move/rename cancellation remains FR-2.
- **FD-7 — Windows move/rename mutations stay synchronous on the UI thread**
  (mac detaches under a structural gate; Trash uses FR-11's workers). A
  large link-rewriting rename blocks the UI for its duration; the
  harness measures worst-case fixture timings so the trade-off is
  quantified, and FR-4 records it.

## Accepted-risk register (owner-recorded; off-limits for re-litigation)

- **FR-1 — Mutation sentences stay residue** on both platforms
  (mac's own U2-6 markers); canonical adoption limited to
  `SelectionCopied` + `DuplicateFilesOnly`. A vocabulary family for
  structural mutations is cross-language scope beyond #744.
- **FR-2 — No move/rename cancellation FFI**; `RewriteFailureKind::
  Cancelled` stays a reserved shape. S5 is the analog; a
  cancel-bearing move/rename overload set is future core work.
  Trash cancellation is covered by FR-11.
- **FR-3 — Rollback residue states** (single-move tx1 best-effort
  revert; `RollbackIncomplete` + `rollback_failures` +
  `requires_rescan` batches; folder-note rename rewrite residue) are
  core-documented behavior; the harness pins that they are typed and
  reported, not that they cannot exist.
- **FR-4 — Sync UI-thread move/rename mutations** (FD-7): revisit if harness
  timings show user-visible stalls on realistic vaults.
- **FR-5 — Trash is a black hole**: bytes leave the vault via the
  platform trash; the tree oracle asserts absence + the journaled
  `oplog_name` payload + the surviving `.oplog`; restore-from-trash
  is core's recorded follow-up, not this issue's.
- **FR-6 — Windows CI skips `census_`-prefixed core tests** (the
  recorded environmental skip), so core's byte-exact-undo census
  runs on the other lanes only; the HARNESS's S4 gives Windows its
  own hash-verified undo coverage, which is the honest cover for
  that skip.
- **FR-7 — No journal-read FFI**: op-log consistency and "undo
  state" are defined over per-file `ReadOplog`, the returned
  reports, and typed rejections — not over the `structural_ops`
  table, which no FFI exposes.
- **FR-8 — Staged Trash inventory (#1125).** Both hosts now obtain the
  confirmation count and a session-local, single-use token from core. Core
  captures root/descendant identity, kind, names and precise metadata, including
  hidden and unindexed entries. A newer stage expires the previous token. The
  checked single/batch endpoints verify the captured selection before writing;
  final per-item validation and Trash share the structural lock and SQLite
  writer fence. Files and empty folders use the same protocol without a prompt.
  A stale initial token refuses the whole request with
  `TrashConfirmationChanged`; a later stale batch item is reported untrashed,
  retains recovery markers, and does not erase earlier successful outcomes.
  Counts are recursive on both hosts. Unsupported providers, unreadable
  entries, unknown Windows reparse types, or inventories over 100,000 entries /
  256 levels refuse; no unknown-count bypass exists.
  Traversal enumerates opened directories and opens each child relative to its
  parent handle/descriptor without following links. Windows sharing flags alone
  cannot prevent an attribute writer from converting a pinned directory into a
  junction; no path-based enumeration fallback is used.
  **Trash handoff (#1450, the plan 43 PR 24 memo's T0+).** The provider pins
  the item's parent again without following links (on macOS and Linux with
  FR-10's #1449 pinned-root walk, on Windows through handles opened with
  `FILE_OPEN_REPARSE_POINT`) and hands the system Trash that pinned parent's
  own current path joined with the item's name (`F_GETPATH` on macOS,
  `/proc/self/fd` on Linux, `GetFinalPathNameByHandleW` on Windows), never the
  lexical vault path. It refuses unless that path still names the pinned
  parent and lies beneath the vault root's current path, taken the same way,
  so a symlinked vault root still works. A folder on the item's path that is
  a link, a junction or a file, or that moved, after the final observation
  refuses with `InvalidPath` before any mutation; the reason names the folder
  as the rename refusal does (`"sub" is a symbolic link, not a folder in this
  vault, so nothing was moved`), or says a folder in the path moved after it
  was checked. A batch reports that item untrashed with the reason, keeps its
  recovery markers, requires a rescan and still trashes the rest. On macOS
  and Linux every symbolic link goes to the Trash, which moves the link
  itself, so Put Back can restore it: Move to Trash never deletes for good
  (#1477, #1495). That holds whatever following the link reports: a target
  Slate cannot reach (`EACCES`, `EPERM`), a name too long, an I/O or network
  failure, `ELOOP` (a cycle, but also a chain longer than the kernel follows
  that ends at a real file), and a dangling link (`ENOENT`, or `ENOTDIR` when
  the target's path runs through a file), whose target may be only out of
  reach, such as a file on a volume that is not mounted now. Until #1477 any
  such failure, and until #1495 a dangling link, meant the link was unlinked
  for good with no error. On a scratch APFS volume `NSFileManager` moved
  every kind as the link, with its Put Back records; trash-rs renames the
  link itself into the freedesktop Trash, with the `.trashinfo` that restores
  it (a gated fact runs that on every Linux run). Windows still unlinks a
  link whose target is truly absent (`ERROR_FILE_NOT_FOUND`,
  `ERROR_PATH_NOT_FOUND` or `ERROR_DIRECTORY`) until the Recycle Bin is
  checked with one on a scratch VM (#1499); every other Windows link goes to
  the Recycle Bin as the link (`ERROR_ACCESS_DENIED`,
  `ERROR_CANT_RESOLVE_FILENAME`, …). So on macOS and Linux every item a batch
  reports trashed is in the Trash; on Windows a batch still counts an
  unlinked dangling link among the trashed items. macOS hands the path to
  `NSFileManager trashItemAtURL:resultingItemURL:error:` as a file reference
  URL instead of trash-rs's Finder script: no Apple event or Automation
  grant, and Finder's Put Back still restores the item (verified on a scratch
  APFS volume).
  `NSFileManager` does not exclude a concurrent caller from another process
  when it names the item in the Trash. Of 24 same-named items trashed at one
  instant from 24 processes, only 11–12 remained, and parallel test workers
  on the boot volume failed with a permission error. So every Slate process
  takes one per-user lock around the call; with it, 24 of 24 remained. The
  wait for that lock is bounded, and a call that cannot get it goes ahead
  unserialized. Windows and Linux still call trash-rs with the derived path.
  **Tests (#1455).** No test moves a fixture into the Trash of whoever runs
  it. In core's own test build every `FsVaultProvider::new` trashes into a
  scratch bin of its own, and the system Trash refuses any path off the
  scratch volume of the gated real-Trash facts. Each host's test process
  routes every session it opens into a scratch bin of its own before its first
  test, through the test-only `route_trash_to_scratch_bin_for_tests` (mac: a
  load-time constructor in `SlateMacTestBootstrap`; Windows: a module
  initializer). Only the gated facts reach the real back ends: three macOS
  facts on an attached scratch APFS volume (`SLATE_TRASH_PROBE_VOLUME`, run by
  hand) and two Linux facts, run on every Linux run, whose trash-rs home Trash
  is a scratch `XDG_DATA_HOME`. No test reaches the Windows Recycle Bin.
  Censuses in core and in each host keep this, and shipping builds still hand
  every deletion to the system Trash.
  **Residual:** metadata inventories are observations, not filesystem
  transactions. They cannot detect every content edit on every filesystem, nor
  exclude an arbitrary external writer between the final observation and the
  system Trash call. A substituted ancestor no longer redirects the Trash
  outside the vault deterministically (#1430 P12.6, P16); what remains is the
  race between deriving the path and the Trash call's own resolution of it (no
  platform's Trash accepts a handle, #1430 T1). On macOS the reference URL
  narrows that race but does not bind the object: under an adversarial racer
  it still took the wrong object 3.4-4.0% of the time (P13). Another
  application that trashes a same-named item at the same instant is outside
  Slate's lock and can still collide inside `NSFileManager`. Verifying what
  arrived in the Trash (the memo's T2) is the owner's next step for #1125
  (decided 2026-10-17, `43_mac_backlog_delivery/24_decision_memo.md`), after
  the `~/.Trash` access check from a Slate build; staging (T3) is rejected,
  and Linux's own freedesktop move (T4) is deferred with the Linux host, so
  trash-rs's Linux cross-device fallback still copies and then recursively
  deletes the source path. The new token closes the separated host-probe
  contract and coordinates Slate writers; it does not claim atomic exclusion
  of sync clients.
  *Decided 2026-10-17 (#1125 closed; `43_mac_backlog_delivery/24_decision_memo.md`):*
  the guarantee is objects and tree membership, reported truthfully — Slate
  never reports a Trash as confirmed unless the object that moved is the
  confirmed object and its tree matched the confirmed inventory when
  re-observed at its destination; where a volume's file IDs are not object
  identities, a Trash is reported as verified by name and metadata only; when
  an external writer defeats the check, Slate reports what happened and where
  the item went and does not claim to have prevented it. Exact bytes and
  writers holding open descriptors are out of scope (no OS revokes them;
  #1430 P10.2, P12.4). Identity is the filesystem object's, keyed on a
  persistent volume ID (the volume UUID on macOS, never `st_dev`) and
  invalidated by replacement, including atomic saves. The remaining
  boundary is tracked on its own: verifying what arrived (T2) is #1468;
  the platform side findings are #1434 (exFAT) and #1470 (SMB, NFS, FAT32).
  *Recorded 2026-11-12 (plan 44 WB-24; #1480, #1499, #1492):* the Windows
  sentences above are superseded as follows.
  - **The Recycle Bin back end is tested again (#1480).** Two gated facts run
    trash-rs on every Windows lane run, against a scratch NTFS VHD that
    `windows.yml`'s `rust-real-trash` job makes with `diskpart` on a
    throwaway Namespace runner. A note, a folder and a link each land in that
    volume's `$RECYCLE.BIN` as the same object (volume serial and 128-bit
    file id), with a `$I` record naming the original path. In a test build
    the Recycle Bin is reached only on that volume, and never when it is the
    system drive.
  - **Dangling links (#1499).** The probe handed each kind straight to the
    Recycle Bin. A file link to a missing file, a folder link to a missing
    folder, a link whose target runs through a file, a junction to a missing
    folder, a link to a file no one may open, and a cycle were each taken as
    the link: the same object, the same kind, the same text. The shell's
    Restore brought each back as the link it was, and no target changed.
    Windows therefore no longer unlinks a link whose target is absent:
    every item goes to the Recycle Bin, and a link goes as the link, as on
    macOS and Linux, and a batch no longer counts a link Windows unlinked
    among its trashed items. trash-rs still asks with
    `FOF_WANTNUKEWARNING`, so on a volume with no Recycle Bin an item can be
    deleted for good after the Shell's warning; WB-30 reports that outcome.
  - **OneDrive Files On-Demand (#1492).** In such a vault the root, every
    folder and every note is a Cloud Files placeholder, a reparse point
    whose tag (`0x9000xxxx`) is not a name surrogate. A process sees one as
    a reparse point only when its placeholder compatibility mode exposes
    them. A process built with Slate's own `app.manifest` reports mode 1,
    disguised, and sees a placeholder folder as a plain folder, so in the
    shipping app today the walks never meet one and #1492's refusals do not
    happen there. PowerShell opts in to exposed (mode 2). The probe ran
    exposed. On the owner's OneDrive the three walks refused. The undo capture said "the files have changed". The
    staged Trash said "Cannot stage Trash through a symbolic link" and "for a
    symbolic link". The handoff said "\"sub\" is a reparse point, not a plain
    folder". A Recycle Bin call on a note beneath two placeholder folders
    landed at the note's own path, and Restore put it back there with the
    same file id, so a placeholder does not redirect the Shell. Under WD15
    the undo and redo walk, the inventory's three checks and the handoff now
    take #1491's rule: a placeholder is the folder or note it stands for, and
    a junction or link still refuses where it did. The host's import check
    draws the same line for an import's source. The owner kept this change
    knowing the app sees placeholders disguised: the walks stay right if Slate
    or anything in its process ever sees them exposed.
- **FR-9 — Windows Move-To destination loading is asynchronous (#1126).**
  The admitted picker opens immediately with Loading/Cancel, then receives
  bounded 1,000-row pages from a cancellable worker, up to 50,000 folders.
  Filter and selection survive page publication; mutation is enabled only
  after successful discovery. Failure retains the sheet with Retry/Cancel;
  reaching the cap is disclosed and does not offer New Folder from a partial
  inventory. Cancellation, picker replacement and vault shutdown suppress
  stale rows, focus and announcements. Native work retains a session lease
  through completion; dispatcher publication holds none. See
  `36_cancellable_file_management_contracts.md` C6–C8. A stalled OS call can
  still delay cancellation/drain until that call returns.
- **FR-10 — Windows identity-conditional inverse (#1125).** The Windows
  host captures filesystem IDs before forward operations. Single-file moves and
  renames, compound folder-note renames, and batch undo/redo pass those IDs into
  core. The Windows provider compares volume plus 128-bit file ID on the source
  handle used by native `NtSetInformationFile(FileRenameInformation)`; destination
  resolution is relative to pinned no-follow directory handles, with replacement
  disabled. Conditional rollback uses the same primitive. Batch recovery records
  persist the conditions in version 2 so older binaries refuse recovery rather
  than retrying with path-only renames. Missing/unsupported IDs never fall back to
  an existence-only inverse; a completed forward operation without verified IDs
  becomes a history barrier. The host also verifies that its recorded IDs still
  hold after successful operations; its own atomic link rewrites can invalidate
  an undo/redo frame, which is discarded without adopting a replacement ID.
  Strict compound inverses defer link rewrites until both guarded renames finish
  so an in-place edit cannot make the inverse invalidate its own pending step.
  A journal or compensation failure after a checked move returns a typed partial
  result, refreshes the affected location, and invalidates history. Completed
  link rewrites are preserved; unknown occupants never imply a rename event.
  **Residual:** filesystem IDs may eventually be reused after deletion; these
  are not permanent incarnation IDs. In-place content edits retain the ID, while
  replacing a file (including an atomic-save replacement) invalidates its inverse.
  This closes the Windows validation-to-path-rename window. macOS/Linux public
  rename APIs still resolve source names and do not offer the same conditional
  primitive; their existing undo behavior remains (see the amendments below).
  *Amended by #1449 (2026-10-17; #1430 Decision 2, option H):* on macOS and
  Linux an ancestor can no longer redirect a structural rename. Every path
  that moves an existing entry reaches `VaultProvider::rename`: single and
  batch moves and renames, undo and redo, the folder-note rename, batch
  rollback and crash-recovery replays. It now renames beneath the vault root
  held as one descriptor. macOS calls `renameatx_np(root, from, root, to,
  RENAME_EXCL | RENAME_NOFOLLOW_ANY)` with root-relative paths. Linux calls
  `renameat2(RENAME_NOREPLACE)` between parents pinned with
  `openat2(RESOLVE_NO_SYMLINKS | RESOLVE_BENEATH)`, or an `O_NOFOLLOW` walk
  where `openat2` is unavailable. Batch preflight runs the same walk, and a
  missing destination folder is created inside its pinned parent, never
  through a link. A folder in either path that is, or becomes, a symbolic
  link or a file refuses with `InvalidPath`; the reason names that folder and
  says nothing was moved. The refusal changes nothing and is never retried by
  path. The vault root itself is the descriptor, so a symlinked root keeps
  working. **Still open:** the final component is still a name.
  *Decided 2026-10-17 (#1125 closed; #1430 Decision 2):* where file IDs are
  meaningful, an identity-checked inverse under its own capability name
  (option C: record the identity at the forward operation, check it under the
  structural lock just before the hardened rename, verify what arrived, move
  back and invalidate history on a mismatch); where they are not (smbfs
  without server file IDs, FAT32, exFAT, Linux NFS), a history barrier that
  refuses structural undo, as the Windows rule above (option B). It is never
  described as Windows-equivalent, and `rename_if_identity` stays the
  Windows-only bound primitive. Tracked as #1469. Linux renames inside parents pinned a
  moment earlier, so a real folder moved out of the vault in that moment is
  followed (no link involved).
  *Amended by #1451 (2026-10-18):* Windows forward moves no longer use
  path-addressed `MoveFileExW`, which a junction swapped in as an ancestor
  redirected (creating a junction needs no privilege). Every forward path
  that moves an existing entry reaches `VaultProvider::rename`: single and
  batch moves and renames, the folder-note rename, batch rollback and the
  replay of a version-1 (path-only) batch record. It now takes the shape
  `rename_if_identity` already had, without the identity comparison: the
  vault root is opened as one directory handle that follows the root's own
  reparse point (a junction-rooted vault keeps working), and every folder of
  either end beneath it is opened relative to the one before with
  `FILE_OPEN_REPARSE_POINT` (`windows_entry::PinnedRoot`, the walk #1450's
  Trash handoff built, now shared). A folder that is a junction, a symbolic
  link or another name-surrogate reparse point, or that is not a folder,
  refuses with `InvalidPath`; the reason names it and says nothing was
  moved, in #1449's words (`"sub" is a junction, not a folder in this
  vault, so nothing was moved`). A folder that is a reparse point whose tag
  is not a name surrogate redirects nothing and is a folder: every OneDrive
  Files On-Demand folder is such a Cloud Files placeholder. The source is
  opened as itself (a link or a junction is moved, never followed), a
  missing destination folder is created in its pinned parent (`NtCreateFile`,
  `FILE_CREATE`), and the rename is `FileRenameInformation` on the source
  handle with the pinned destination folder as `RootDirectory` and
  `ReplaceIfExists` false. Batch preflight runs the same walk. Every folder
  on either path stays open, shared for reading and writing but not for
  deletion, until the rename returns, so none of them can be renamed or
  removed in that moment; an empty one converted into a junction in place
  (attribute-only access passes every sharing check) makes the rename fail,
  and that failure is the same typed refusal. The source is opened shared for
  deletion, as `MoveFileExW` opened it, so another process holding the entry
  open for deletion does not newly fail a forward move; the identity inverse
  keeps refusing that handle. **Still open:** the final component is still a
  name (#1469).
- **FR-11 — Cooperative Trash cancellation (#1126).** Both hosts run
  preparation and execution off the UI thread with an accessible Cancel control.
  Core checks cancellation during bounded inventory, lock waits and final
  revalidation, then stops before the next physical Trash attempt. Cancelling a
  confirmation discards only its exact token. A clean pre-attempt cancellation
  preserves selection and history; a stopped batch retains its confirmed,
  untrashed and unknown outcomes. Once an OS Trash call starts, its result,
  recovery markers and index/journal bookkeeping finish before cancellation can
  stop another item. Closing/replacing the vault suppresses stale UI completion;
  shutdown retains native ownership until work drains. The full contract is
  [plan 36](36_cancellable_file_management_contracts.md).
  **Residual:** an OS filesystem call already in progress may remain blocked.
  Cooperative cancellation cannot promise an interruption deadline for arbitrary
  drivers and does not abandon active mutation bookkeeping. Move/rename
  cancellation remains FR-2; Windows destination loading is tracked by FR-9.
- **FR-12 — Saves and creations stay beneath the vault root (#1452).** On
  macOS and Linux every save and every create pins the folder that will hold
  its final component with FR-10's #1449 no-follow walk from the vault root:
  `write_file` (every overwrite core performs through `save_text_locked`:
  saves, link rewrites, task toggles, property edits), `write_file_if_absent`
  (`CreateExclusive`, F1), `create_dir` (`CreateFolder`, F2) and
  `create_dir_if_absent` (`create_folder_exclusive`, Finder import). A missing
  folder is made with `mkdirat` inside its pinned parent. The bytes are still
  staged in `.slate/tmp`, then renamed into the pinned folder by descriptor
  (`renameat`, replacing, for a save; the no-replace rename for a create), and
  that folder is synced after a save as before; a new folder is made in it
  with `mkdirat`. Before, `write_file` and `create_dir` resolved the absolute
  path (`create_dir_all`, then a path-addressed rename), so a folder swapped
  for a symbolic link put a save's bytes or a new folder outside the vault
  while the call reported success. A folder on the path that is a symbolic
  link or not a folder now refuses with `InvalidPath` before anything is
  staged, so a refused save clears its write intent (contract 21, register
  entry 13). The reason names the folder and ends with what did not happen
  (`"sub" is a symbolic link, not a folder in this vault, so nothing was
  saved`; "so nothing was created"; "so no folder was created"), and both
  hosts render it as they render FR-10's rename refusal. The exclusive creates
  already refused such a folder, as an untyped `ENOTDIR`; they give the same
  typed refusal, as does Move to Trash's inventory ("so nothing was moved").
  `create_dir` also refuses a final component that is a link or a file, where
  it followed a link to a folder and reported success (so `create_folder`
  journaled a folder whose undo would trash the link); an existing folder is
  still `Ok`. A vault whose root is a symlink still saves and creates.
  **Residual:** the final component is still a name: a save to a link
  replaces the link, as `write_file` always has. The publish lands in the
  folder pinned a moment earlier, so a real folder moved out of the vault in
  that moment is followed (no link involved), on macOS as well as on Linux
  (FR-10's Linux moment). The staging folder `.slate/tmp` is reached by path,
  like the rest of `.slate` (#940, PR 22's `FsRoot`). Reads still resolve by
  path.
  *Amended by plan 43 PR 22a (#940, 2026-10-18):* on macOS and Linux a
  filesystem session's provider starts every walk at the root the session
  holds open, stages in `.slate/tmp` beneath the held `.slate` (`mkdirat`,
  `openat(O_CREAT | O_EXCL | O_NOFOLLOW)`) and publishes from it by
  descriptor, so neither end of the publish is named by path and no save
  recreates a folder at a path the vault left (#1474). A linked `.slate/tmp`
  refuses the save. A provider built by path stages by path as before; reads
  still resolve by path (#1513).
  *Amended by #1451 (2026-10-18):* Windows saves and creates beneath the
  vault root too, with FR-10's #1451 handle walk. `write_file` (saves, link
  rewrites, task toggles, property edits), `write_file_if_absent`,
  `create_dir` and `create_dir_if_absent` pin the folder that will hold their
  final component, a missing folder made in its pinned parent with
  `NtCreateFile` (`FILE_CREATE`, `FILE_DIRECTORY_FILE`). The staged file is
  renamed into that folder by `FileRenameInformation`, `RootDirectory` set to
  the pinned folder (`ReplaceIfExists` true for a save, false for a create),
  with the save's retry on `ERROR_ACCESS_DENIED` and
  `ERROR_SHARING_VIOLATION` kept, and its attributes reset to
  `FILE_ATTRIBUTE_NORMAL` first as `tempfile`'s `persist` did (a created note
  no longer keeps the staging file's `FILE_ATTRIBUTE_TEMPORARY`). A new
  folder is made in the pinned folder; one already there is `Ok`, and a
  junction, a symbolic link or a file there refuses. Before, `write_file`
  ran `create_dir_all` and `persist` (`MoveFileExW`) by absolute path, and
  `create_dir` ran `create_dir_all`, so a junction swapped in as an ancestor
  put a save's bytes or a new folder outside the vault while the call
  reported success. A junction, a symbolic link or a non-folder on the path
  now refuses with `InvalidPath` before anything is staged, in this
  contract's words (`"sub" is a junction, not a folder in this vault, so
  nothing was saved`; "so nothing was created"; "so no folder was
  created"). A vault whose root is a junction still saves and creates.
  **Residual:** as on Unix before plan 43 PR 22a, the final component is
  still a name and the staged file is named by its path in `.slate/tmp`
  (#940; Windows' body is 22W, Milestone W). **Closed on Windows
  2026-11-01 by 22W** (plan 44 WB-28, #1729 core and its host PR): the
  session holds the root and `.slate`, opens each name relative to the
  held root, and stages and publishes the file by handle beneath the held
  `.slate`; the host's own stores reach the vault through the held root.

## Phase plan

1. **Phase A** — report consumption + rename hardening + undo (F3,
   F9, F10): the machinery every verb shares.
2. **Phase B** — verbs: Duplicate, copyPath, reveal (F5/F7/F8 — the
   three new ids), delete-flow parity (F6), newNote/newFolder polish
   (F1/F2).
3. **Phase C** — the Move-To picker (F4).
4. **Phase D** — the harness (H1–H6) + close-out (matrix rows,
   chords.json, w_c_matrix, the FlaUI journey:
   create → rename → duplicate → move → delete via UIA with disk
   verification at each step, axe scans).
Each phase lands with facts; the recorded traps apply (STA trash —
the `DeleteOnSta` pattern; peered elements; public bindings; CRLF
format gate; async Invoke settle; `EnvFaultLock` serialization for
every env-seam test).
