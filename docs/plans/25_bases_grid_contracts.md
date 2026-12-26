# W4-6 Bases grid + builder — contracts

Issue [#738](https://github.com/coryj627/slate/issues/738) · spec `18_windows_port/specs/w4_spec.md` §W4-6 · precedents: `22_property_panel_contracts.md` (W4-4), `23_citation_surfaces_contracts.md` (W4-5), `24_red_team_protocol.md`.

Written BEFORE implementation, per the red-team protocol. Contract numbers are
stable identifiers for review prompts; do not renumber.

## Scope (N parity, exactly)

`.base` open-as-tab; table + list views + the fallback banner; transient
quick filter (Ctrl+F grid-scoped); in-grid property editing; `.base` embeds
(owning the transferred W3-5 rows); builder + advanced-expression authoring;
saved queries / dashboards / dock (`queries` + `basesDock` leaves,
`savedQuery`/`dashboard` tab kinds); CSV/Markdown export and copy.
`BasesResultSet`/`audio_*` artifacts consumed as-is.

Out of scope (recorded, not silently dropped): `.base` file-type registration
(#753 W8-3), `docs/help/bases.md` (W8-6), tab-kind matrix table (all #722).

## Contracts

**C1 — Core executes, the host renders.** Every query execution, filter,
sort, group, export, and announcement string is produced by core
(`base_execute`, `base_export`, `a11y_render`, `audio_summary`,
`audio_description`). The C# layer contains view models, UIA plumbing, and
marshalling only (program decision 4). No C# reimplementation of value
formatting: cells render `BasesValue.Display`, sort uses core's transient
sort, never an ICollectionView sort.

**C2 — One grid substrate.** Every Bases grid (tab, embed window, builder
preview, dock, dashboard section) is a configuration of `AccessibleDataGrid`
(program decision 13). `BasesColumn.Role == Primary` → `IsRowHeader`;
`BasesRow.AudioDescription` → `rowAudioDescription`; `AudioSummary` →
`summary`; `Groups` → `ComposeGroupHeading`. AMENDED (red-team round 1):
export does NOT ride the substrate's `exportProducer` — a synchronous
producer can neither run off-dispatcher (INV-6) nor carry the C14 scope
prompt, so the menu export/copy commands own `BaseExport` end-to-end and
the substrate's export commands stay disabled on Bases grids (G29 closes
through the menu route).

**C3 — Tab identity and lifecycle.** `.base` paths route to the Bases arm at
open (never the markdown loader). One `BaseDocumentViewModel` per source key,
shared by every tab on that source, registered in the workspace and disposed
before the session (`CloseBase` exactly once per open handle; `CloseBase` is
tolerant but the VM must not double-close or leak). Same-path `.base` tabs
dedup by byte-exact path (mac `BaseExactIdentity` twin — ordinal string
comparison, never culture-aware).

**C4 — View resolution.** Renderer mode = per-tab transient override else
`view_type == "list" ? list : table`. Content shape: no rows → empty
placeholder "No base results."; no columns → row-only list regardless of
renderer; else tabular. `BaseViewStatus.Fallback`/`Error` and non-empty
`ViewError`/`Warnings` render as informational banners ABOVE content that
still renders (mac wording verbatim: "Using fallback view for {name}.",
"View {name} has errors.", "No executable base views were found."). Banners
are captions with accessibility labels, never dialogs, never focus steals.

**C4 amendment (WD8, the owner's recommended answer; WB-14 #1397, mac #1401).**
A definition with no executable view — saved empty, filters-only, or
mid-edit — loads as Failed with "No executable base views were found.",
never as an execute of view 0, and stays editable: Edit opens an empty
draft, and Save to View writes it as the definition's first view
(`BaseEdit::AddView`). A base with nothing to show (Failed, or on Windows
Degraded by an execute that failed before any rows landed) renders a group
in the content area instead of the banner: a heading "This base could not
be loaded", core's message, the repair sentence "Edit the base definition
to repair it." or the reason editing is unavailable, and an Edit button —
on both hosts. A docked base and a failed saved query show the heading and
the message only. C4's banners stand for every base that still renders
content.

**C5 — Quick filter is transient, four ways.** Filter text lives only on the
document VM and is passed as `base_execute`'s `quickFilter` argument — never
written to the file; cleared on load, on view switch, on tab open/replace,
and on activating a different tab. Debounce 150 ms. Escape clears only when
the field is focused or a filter is active, and returns focus to the grid.
Announce `BaseQuickFilterResult` after apply; the field's accessible name
carries the transiency ("Quick filter — temporary, does not change the
base"). Ctrl+F reaches it ONLY when a Bases grid is the focused surface, via
`AccessibleDataGrid.FilterRequested` (with no subscriber the gesture
continues routing to app find).
*Note 2026-10-30 (plan 44 WB-22, #1112, WD12 disposition 1):* the Bases
filter keeps Ctrl+F on a Base. The window's find-in-note Ctrl+F is a bubbling
`KeyBinding` that acts only on a key no surface claimed, so a focused grid's
`FilterCommand` takes it first (`CtrlFOnABaseTabReachesTheQuickFilterNotTheBar`).
*Note 2026-12-11 (plan 47 CB-35b, #2070; the lead's ruling 4):* the
surface's one landing serves every route: Escape from the quick filter; every
editor-pane landing (the F6 ring, and each route that lands the editor pane:
a switch back to the Base's tab, Quick Open's commit, the tab switcher's
commit, a close's fallback); and the region guard's landing (View as Table, a
publication with no rows, a failed reload). Each returns the keys to
the grid's row the base keeps selected while that row is bound, else to the
grid's current or first row. WPF's grid drops its current cell when the keys
leave it (#2158), so Escape and the tab landing had landed on the first row
after the keys went to the quick filter: inside the debounce, with a filter
already active, and after filters that ran with the keys in the field. The
landing says nothing (`EscapeFromTheBaseFilterLandsOnTheKeptRow`,
`TheTabLandingAfterTheBaseFilterLandsOnTheKeptRow`; the region guard's route
is heard in the NVDA pass).

**C6 — Sort is transactional and single-slot.** Transient sort =
`BaseSetTransientSort` + re-execute. If the re-execute fails, the engine
sort is rolled back and the published sort state does not change; if the
rollback itself fails, the document DETACHES (handle closed, terminal failed
state) rather than ever rendering rows that contradict the announced sort.
While detached, column headers expose no sort affordance (no clickable/UIA
sort pattern). `BaseSortedByColumn` (no trailing period) / `BaseSortSavedToView`
(trailing period) verbatim. Save-sort-to-view = `SetSlateSort` edit + clear
transient + reload views + re-execute.

**C7 — Cell editability is core-derived policy, one predicate.**
`BaseCellEditPolicy` twin: `note.`-prefixed id → suffix key; any other
dotted id → read-only; role must be Metadata/Primary; else the bare id.
Read-only reason = `BasesCellReadOnly(fileMetadata:)` rendered once — the
same event is the column's static hint (label) and the refusal announcement
(notification); they cannot drift. Draft validation produces the five
`BasesCellMustBe*` events; failure re-arms the editor with the draft intact.
Empty/whitespace draft = delete the property.

**C8 — Cell writes follow the W4-3 route split.** A Bases row targets an
arbitrary vault file. If that file is open in a markdown tab, the write goes
through the tab write seam (W4-4 shape: lease, refusal gates for dirty/stale
tabs, CAS hash, rebaseline); if not, it writes the session directly with no
expected hash (the W4-3 `NoOpenTab` precedent, matching mac's
`expectedContentHash: nil`). Either way exactly one terminal announcement:
`BasesCellSaved`/`BasesCellCleared`/`BasesCellRowNoLongerMatches` on success
(row-membership re-checked after refresh), `BasesCellEditFailed` on failure.
DIVERGENCE D-14 records the tab-gated half (mac does not gate on dirty tabs).

**C9 — One post-write refresh funnel.** Every in-app write that can change
Bases results (cell write, sort-to-view, builder save, property/task edits
from other surfaces) routes through one refresh entry point that re-executes
visible Bases surfaces (tabs, dock, dashboards, embeds), preserves selection
by `(FilePath, TaskOrdinal)` (the surface reconciles the selected row to the
same note-row after each publish; grid position rides the substrate's
re-`Bind` restore), and posts deduped `BasesRefreshUpdated` ONLY for
surfaces whose row-membership multiset changed. Failure leaves previous rows
+ handle in place and publishes a degraded banner — never a blank pane.
Delivery notes (red-team round 1): the in-app CELL-WRITE funnel reaches the
tab registry, the dock, and dashboards directly; everything else (property
panel, task toggles, editor saves, external edits) reaches Bases through the
VAULT-EVENT arm — a 500 ms-debounced silent re-execute of every visible
surface on any `.md`/`.base` change (`.base` definition changes reload their
own document). Reading embed cards re-project on any `.md` change while a
base card is published (a base's membership cannot be enumerated as a
dependency list); the artifact digest makes a no-change re-project a memo
hit. Announcements belong ONLY to the in-app write funnel (INV-4).
*Note 2026-12-11 (plan 47 CB-35b, #2070; the lead's ruling 4):* after each
publication the surface also puts the grid's current cell on the kept row,
silently and without moving the keys. While the keys are in the quick filter
the grid has dropped its current cell (#2158), so the re-seat puts it in the
first column. The facts read the grid's current cell on the reader's row
after a filter and after its clear
(`BaseFilterKeepsTheReadersRowAsTheCurrentCell`), and after the tab landing
(`TheTabLandingAfterTheBaseFilterLandsOnTheKeptRow`). A filter that excludes
the row still drops it.
*Note 2026-12-14, appended on 2026-12-19 (plan 47 CB-35b, #2070; the lead's D1, R2, R4, (c''), (C) and F-1):*
on the grid's first bind of a document since the surface's model changed, the
substrate restores that document's own row, never the last document's. The
surface names the document's kept row to `Bind` (`readerRow`), found by
`(FilePath, TaskOrdinal)`. The restore reads that name only when the grid had
a current column before the bind and the new columns are not empty; it then
puts the reader's cell on the named row, in the column the new document's own
record names, else the first, and with no kept row it restores none. With no
current column (WPF's grid drops its current cell whenever the keys leave it,
for any element outside it, #2158) it restores no row, and the surface puts
the grid's current cell on the kept row afterwards, silently, in the reader's
column. Before, the restore went by the row key the grid held, which was the
last document's row, and the new document's selection followed it. A base
renamed in a tab or in the dock, re-seated by the rescan, or found again after
Slate marked its tab missing starts its new document from the retired one's
selected row and its column, both set on the new document before it loads
and before its surface shows it.

The reader's column: each document keeps it beside its kept row, by its
header and its index (`BaseDocumentViewModel.ReadersColumn`). The grid
records it each time its current cell moves to one of its columns, and WPF's
drop of the current cell records nothing, so the column outlives the keys
leaving the grid and the surface showing another document. A landing on the
kept row goes to the column the record names, when one of the grid's columns
has its header, else to the grid's current column, else to the first. A view
change that removes the column falls back the same way. A bind of the same
document with the keys in the grid restores the column by its index, as
before, so an outside edit that reorders the view's columns moves the reader
to the column now at that index, and the record follows.

A Tab landing in a base's grid goes to the row the base keeps, in the
reader's column, and the grid says no row or cell move: a Tab press, with
any modifiers, that began outside the grid and lands on another cell of the
grid is handed to that row's cell, and a landing that WPF's tab header makes
in its content, the grid's summary or a cell, is handed there too. No fact
reads a Control+Tab landing that record P alone hands on, one with no tab
switch; the capture found none from the Bases dock's quick filter. A Tab
landing on the grid's summary stands. A landing already on that row's cell, by
such a Tab press or by the tab header, stands, with the grid's current cell
put on it first, so it says no cell move where head said one after the grid
dropped its current cell (#2158). When that row's cell cannot take the keys
yet, the landing WPF chose keeps them, so the reader hears it first, and the
row's cell takes them once it can. The grid is no tab stop of its own. The
surface's own landing (F6's ring and every editor-pane landing, Escape from
the quick filter, the region guard's landing) goes to the kept row's cell in
the reader's column too; with no kept row it lands on the grid's first row, in
its first column.

The facts. The substrate:
`ABindRestoresTheRowItsCallerNamesInTheReadersColumn`,
`ABindOfANewDocumentRestoresInThatDocumentsOwnColumn` and
`ARowCellNotYetRealizedIsSeatedOnceItIs` (its deferred seat). A new document
and a renamed one: `TabLanding_ABaseOpenedFromAnothersKeptRowLandsOnItsFirstRow`,
`TabLanding_FromOneBaseToAnotherLandsOnTheOthersKeptRow`,
`TabLanding_TheChordToAnotherBaseLandsInThatBasesOwnColumn`,
`TabLanding_ARoundTripToAnotherBaseKeepsTheReadersColumn`,
`TabLanding_ARenamedBaseKeepsTheReadersRow`,
`TabLanding_AMissingBaseFoundAgainKeepsTheReadersRow`,
`RescanTests.ACaseOnlyReseatKeepsTheKeysOnTheReadersBaseRow` and
`RescanTests.ACaseOnlyReseatFromTheQuickFilterKeepsTheReadersColumn`. The tab
header's hand-off: `TabLanding_TheSwitchBackToTheBaseLandsOnTheKeptRow`,
`TabLanding_AClickOnTheBaseTabFromTheNoteLandsOnTheKeptRow`,
`TabLanding_AClickOnTheSelectedBaseTabKeepsTheKeysOnTheKeptRow`,
`TabLanding_ControlTabFromTheNoteLandsOnTheKeptRow`,
`TabLanding_AClickOnTheSecondGroupsBaseTabLandsOnTheKeptRow`,
`TabLanding_UiaFocusOnTheBaseTabFromTheNoteLandsOnTheKeptRow`,
`TabLanding_UiaFocusOnTheSelectedBaseTabStaysOnTheTab`,
`TabLanding_ControlTabFromTheOnlyTabsFilterLandsOnTheKeptRow`,
`TabLanding_WithNoKeptRowTheSwitchBackLandsOnTheFirstRow`,
`TabLanding_ControlTabBackToTheBaseLandsInTheReadersColumn` and
`TabLanding_AClickOnTheBaseTabSeatsTheKeptRowOnceItsCellCanBeRealized`. The
surface's own landing and the publication's seat:
`TabLanding_TheSurfacesLandingOnTheKeptRowLandsInTheReadersColumn` and
`BaseFilterKeepsTheReadersColumnAsTheCurrentCell`. The Tab press:
`TabLanding_TabFromTheBaseFilterLandsOnTheKeptRow`,
`TabLanding_TabFromTheDockFilterLandsOnTheKeptRow`,
`TabLanding_ShiftTabIntoTheBaseFromTheRegionAfterItLandsOnTheKeptRow`,
`TabLanding_ShiftTabOntoTheKeptRowLandsInTheReadersColumn`,
`TabLanding_ADownAfterATabOntoTheKeptRowMovesOn` and
`TabLanding_AClickAfterATabLandsWhereItClicks`. The guards:
`TabLanding_TabFromTheKeptRowMovesOn`,
`TabLanding_ShiftTabFromTheKeptRowMovesBack`,
`TabLanding_ShiftTabFromTheDockFilterNeverEntersTheGrid`,
`TabLanding_ControlTabFromABaseCellStaysInTheBaseTab`,
`TabLanding_ControlTabFromTheBaseFilterSwitchesToTheNote`,
`TabLanding_TheChordToANoteLandsInItsEditorOrReadingSurface`,
`TabLanding_AClickOnARowFromTheFilterLandsOnThatRow`,
`TabLanding_AnEmptyResultNeverPutsTheKeysInTheGrid`,
`TabLanding_TheTabOrderIsHeads` and
`TabLanding_ASurfaceNoLongerShownHearsNoPresses`.

The limit: a base that keeps no row, opened in a new tab of the group whose
surface shows another base, so that surface shows it next, takes head's path.
The tab's hand-off lands on the grid's summary while the new base has not
published, and the open's landing then takes the keys to the new base's first
row, silently, with that row as its selection and its file untouched. The
keys reach the summary before the row there.

A second limit: a switch in one surface from the last base's quick filter or
view picker to a base that is loading, reloading or failed lands the keys on
the last base's rows before the new base's rows arrive, and that landing's
column goes into the new base's record when no column of the last base's has
the header the new base recorded, or when the new base's row is not among the
last base's rows.

**C10 — Embeds are read-only and layered (G28).** A `.base` embed in the
reading view renders NO live grid inside the FlowDocument (an embedded grid
is blank in say-all — the W3-1/G23 finding). The embed card carries, in the
text range: the embed header, core's `AudioSummary` line, and warnings; plus
a focusable "Open base" affordance that opens the real surface (tab for
file-backed, or the grid window shape proven by
`ReadingTableWindowFocusesFirstCellAndEscapeReturns`). Read-only hints use
mac's wording per embed kind verbatim. Recorded divergence D-15 (mac shows a
live embedded grid; Windows layers, per G28). Inline fences (```base,
```slate-query, ```dataview) are recorded divergence D-20: v1 renders them
as readable SOURCE code blocks (the W3-4 pipeline), not executed cards.
When the fence surface ships it must classify through core
(`ClassifySlateQueryFence`, `OpenBaseInline`, `OpenDql`) — never string
sniffing; the paragraph/embed-key detection is core's reading blocks.

**C11 — Builder edits are minimal diffs.** The builder (in-window overlay,
never a WPF Popup — W4-5 D-1) round-trips the view's query JSON and emits
only changed keys as `BaseEdit`s on save-to-view. Structured conditions that
cannot round-trip a property's kind downgrade to advanced rows preserving
the original filter JSON verbatim — semantics are never silently rewritten.
Live preview: 300 ms debounce, generation + session + cancel guarded,
`OpenQuery` → `BaseExecute(view 0)` → ALWAYS `CloseBase`; non-empty
`ViewError` publishes failed, not ready. Preview announcements are the
`BaseQueryPreview*` events. Advanced expressions validate through
`ValidateBaseExpression` (never throws); empty input shows no error.

**C12 — Saved queries / dashboards / dock parity.** `queries` leaf (saved
queries + base files + dashboards, pinning, rename/delete/export with the
canonical events), `savedQuery`/`dashboard` tab kinds over the existing
`WorkspaceItemKind` plumbing, dashboard editor overlay (sections with
saved-query picker, heading/view overrides, missing-section repair with
stale-section guard → `BasesDashboardSectionStale`), dock leaf following the
active note (500 ms debounce, identity-guarded against rename-as-retarget,
membership-baseline publish rules). Ephemeral query handles are never
edited. Export of saved queries is exclusive-create; out-of-vault targets
refuse with `BasesPathOutsideVault`.

**C13 — Availability gates fail closed and announce once.** Loading /
reopening / failed / missing states expose one canonical disabled reason.
RESOLVED (was "to verify"): the reasons are LABELS, not announcements —
mac posts no availability announcement for them post-#969, so Windows
delivers them as static control hints (`HelpText`, the TaskStatusPhrase
label category) while commands gray out through the shared CanExecute.
While unavailable: no sort affordance, no edit entry, no filter focus; the
header shows the recovery action (Retry) in place of Refresh. Every
menu/keyboard path that can reach a disabled action re-checks admission at
dispatch (the backstop), not only at UI-enable time.

**C14 — Export and copy consume core bytes.** CSV/Markdown export and
copy-as-Markdown call `BaseExport` and deliver core's string unmodified
(CRLF and quoting are core's). Delivery goes through the save-panel write
seam with the structural gates; success/failure announce the canonical
`BasesView*` events. The quick-filter scope prompt (filtered vs all rows)
is a modal choice whose cancel announces `BasesQuickFilterChoiceCanceled`.
*Note 2026-12-25 (plan 47 CB-46, part 46-47, #2056):* a refusal after the
scope question, the save dialog or the overwrite question is said too, as C13's
dispatch backstop says one before them. A vault change that reloads the base
while one of them is up can leave it loading or failed, or close its handle
before the compose takes it. `BaseDocumentViewModel.ExportText` hands each
refusal to its caller, which says it as its own failure: `BasesViewExportFailed`
for an export and `BasesViewCopyFailed` for Copy as Markdown, with "the base is
not ready" (`BaseDocumentViewModel.NotReadyDetail`, the backstops' words), or
with core's detail for a compose that threw. Before, the first two said nothing
and wrote nothing, and Copy's compose failure said the export's sentence. A
document shut down by a vault close still says nothing. The facts, in
`BasesExportTests`: `AnExportWhoseBaseFailedUnderTheDialogsLoopSaysSo` (the
production scheduling; the reload runs under a native message loop in a common
dialog's shape), `AnExportWhoseBaseFailedDuringTheSaveDialogSaysSo`,
`AnExportWhoseBaseFailedDuringTheOverwriteQuestionSaysSo`,
`AnExportOutsideTheVaultWhoseBaseFailedDuringTheSaveDialogSaysSo`,
`ACopyWhoseBaseFailedDuringTheScopeQuestionSaysSo`,
`ACopyWhoseComposeFailsSaysTheCopyFailed` and
`AnExportWhoseHandleClosedBeforeItsComposeSaysSo`; the guards
`AnExportWhoseComposeFailsSaysTheExportFailed` and
`AnExportComposedAcrossTheWorkspacesCloseSaysNothing`.
*Note 2026-12-25 (plan 47 CB-46, part 46-91, #2255):* a view the engine could
not run (its `view_error`) is no longer composed as its header row alone.
`base_export` refuses it with the engine's words, as `VaultError::InvalidArgument`,
and `slate query` already refused it. Export and Copy as Markdown say the refusal
as their own failure, `BasesViewExportFailed` or `BasesViewCopyFailed` with that
detail, and write nothing on either host. The Mac speaks the detail through
`vaultErrorDetail`, as Windows does through `BasePhrase.ErrorDetail`. A view the
engine ran that matches no note still exports its header row. The facts: in
core, `base_export_refuses_every_view_the_engine_could_not_run`, the guard
`base_export_of_a_view_with_no_rows_is_its_header_row`, and
`census_bases_read_only`, which pins the checked-in fixture views that refuse
(none); in `BasesExportTests` on both hosts,
`AnExportOfAViewTheEngineFailedSaysItCouldNotBeExported`,
`ACopyOfAViewTheEngineFailedSaysItCouldNotBeCopied` and the guard
`AnExportOfAViewWithNoRowsSaysExported`; on the Mac,
`testARefusedExportOrCopySpeaksCoresWordsNotTheBindingsFields`.

**C15 — Commands, chords, matrix.** All 24 static `slate.bases.*` commands +
the dynamic `savedQuery.run.*` family are registered palette commands with
mac's labels/hints verbatim, section `bases`, disabled-reason wiring per
C13. Mac binds no global chords; any Windows chord is a recorded G18
divergence and must pass the collision test. Grid-scoped gestures live on
the substrate's RoutedCommands (Ctrl+F, Ctrl+Alt+S). chords.json gains the
`bases` delivery group; `generate-parity-matrix.py` gains `#738`,
`W4_DELIVERED_COMMANDS`, and both `LEAF_DELIVERED` entries; `w_c_matrix.md`
gains the Bases row.

## Invariants

**INV-1** No `BasesResultSet` field is transformed before display — `Display`
strings, `AudioSummary`, `AudioDescription`, group labels, warnings, and
`ViewError` reach UIA byte-identical to the FFI payload.
**INV-2** Every opened handle is closed exactly once, including every
failure path and preview generation (balanced open/close is testable by
counting through a session probe).
**INV-3** A republished result never leaves a dangling selection, edit
request, or sort affordance pointing at a row/column id that is no longer
present.
**INV-4** No Bases surface ever announces on segment/tab switching alone
(§2.6 posture: reveal announces the leaf/tab, content does not speak
unsolicited).
**INV-5** Background work never publishes into a different vault session
than the one that started it (session identity re-checked at every
publication point; the W4-5 lesson).
**INV-6** The UI thread never blocks on FFI whose cost scales with vault or
result size, or that can wait on the per-document FFI lock behind an
execute: `base_execute`, `base_export`, `base_apply_edit(s)`,
`base_view_edit_query_json` all run off-dispatcher with cancel tokens where
the FFI accepts one. SCOPE REFINEMENT (red-team round 1): bounded registry
metadata CRUD (saved-query/dashboard list/get/save/rename/delete, the
parse-only DQL seed) runs synchronously on the dispatcher — it takes no
document lock and its cost is a small registry file, so moving it would buy
latency only at the cost of announcement-ordering complexity. If any of
these ever grows data-proportional, it moves behind the scheduler.

## Recorded divergences (Windows vs mac)

- **D-14** Cell writes to files open in a DIRTY tab refuse with the W4-4
  wording (mac writes regardless). Rationale: the Windows tab model already
  promises "your unsaved buffer will not be clobbered" (contract 8, W4-4);
  breaking it for Bases would be surprising in the shell where tabs are
  primary.
- **D-15** `.base` embeds layer (card + open affordance) instead of live
  embedded grids — G28; say-all integrity outranks visual parity.
- **D-16** Mac's ⌘F router picks the Bases filter only when the editor
  region owns focus; Windows scopes Ctrl+F by WPF focus within the grid
  (the substrate's existing gesture), the closest native analog.
- **D-17** `![[x.base#ViewName]]` anchored embeds: mac selects the named
  view; Windows renders the existing unresolved card. Core's
  `parse_embed_target` treats `#` as a heading anchor and a `.base` file
  has no sections, so honoring the view name host-side would mean
  re-implementing target parsing (decision 4). Fix belongs in core (an
  embed-resolution variant for bases); until then the unanchored form
  carries the full experience.
- **D-18** The Windows v1 builder is EXPRESSION-FIRST: condition rows
  are raw expressions validated through `ValidateBaseExpression` (the
  representation mac itself fails closed into), with one-level groups;
  structured property/operator/value pickers are follow-up presentation.
  Column-selection and group-by editing are not in the builder (they are
  not in the command matrix); they remain authorable in the `.base`
  file. Existing view filters enter as ONE preserved opaque row
  (core's Expr JSON has no text-rendering API): it can be kept
  verbatim or deleted, and save-to-view refuses to combine it with new
  rows (semantics are never silently rewritten — the C11 rule).
  Query-JSON provenance: the new-query seed is CORE-produced
  (`OpenDql` → `BaseViewQueryJson`), edits mutate that document at the
  JSON-node level, and every filter node is assembled from core-encoded
  `ExprJson` — the host never synthesizes schema.
- **D-19** Missing dashboard sections repair through the dashboard EDITOR
  (mac also offers inline per-section repair actions); the section banner
  points there.
- **D-20** Inline query fences (```base, ```slate-query, ```dataview) render
  as readable source code blocks in v1 — the tab, dock, dashboard, and
  `![[x.base]]` embed surfaces carry the executed experience. Executing
  fences in-range is follow-up work and must go through core's
  `ClassifySlateQueryFence` family (C10). Rationale: nothing is silently
  absent (the fence text stays fully readable in say-all), and G28 already
  rules out a live in-range grid, so the marginal v1 value is a summary
  card; deferred over destabilizing the W3-4 code-block pipeline late in
  the milestone.

## Accepted risks (off-limits for review re-litigation)

- **R1** No pagination on the FFI: a pathological base marshals every row.
  Mitigated by Standard-mode virtualization + the 10k-row conformance probe;
  matching mac, no host-side row cap (core's quick filter re-executes, it
  does not host-filter).
- **R2** `base_export` is not cancellable (fresh token inside core) — a huge
  export blocks its background thread, not the UI.
- **R3** The dashboards/dock refresh fan-out re-executes each visible
  surface once per in-app write funnel pass (no cross-write coalescing
  beyond the funnel's own scheduling), as on mac.
- **R4** `bases_generation` is not exposed; external-change staleness is
  handled by the existing vault-event refresh triggers, not a cheap probe.
- **R5** Warnings cross the FFI as flat strings (no structured kinds) and
  render verbatim.
- **R6** Dashboard sections execute SERIALLY inside one load body and the
  surface rebuilds wholesale per publish — accepted at dashboard scale
  (sections are few and bounded by the editor); revisit only if a real
  dashboard exceeds it.

## Verified during implementation (both flags resolved)

- Mac's four availability reasons post-#969 are LABEL/HINT copy, not
  announcements — resolution recorded in C13.
- `SetProperty` did NOT trigger any Bases refresh by itself: no vault-event
  arm existed until red-team round 1. The funnel is now explicit for cell
  writes and the vault-event arm (C9 delivery notes) covers every other
  write path, including tabless `SetProperty` from other surfaces.
