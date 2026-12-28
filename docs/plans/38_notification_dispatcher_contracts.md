# W7-2 notification dispatcher contracts (#748)

This contract-only commit precedes implementation and review.
Scope: [W7 executable spec](18_windows_port/specs/w7_spec.md) section 3. The dispatcher is the only UIA raiser;
core owns copy and priority, while hosts own delivery timing.

## Contracts

**D-1 — Exact native delivery.** Every Medium event uses Other / All;
every High event uses Other / ImportantMostRecent. Both preserve the
rendered text and activity ID `slate-accessibility-announcement`; a line
whose processing asks for every notification (All or ImportantAll, every
Medium line) carries `slate-accessibility-announcement.<n>`, n the
dispatcher's monotonic sequence, whether the drain replays it (D-2) or it
is raised while ready, so no two such lines ever share an ID. NVDA's UIA
rate limiter coalesces notifications that share a sender, kind, processing
and activity ID, and loses lines of such a burst. A superseding line
(MostRecent or ImportantMostRecent, every High line) keeps the shared ID
(W7-7, #1244). There
are exactly two priority enum values today; an exhaustive fact must fail
when another is introduced. Test the arguments reaching the native peer
boundary, not a second mapping implementation. Both Post overloads share
that boundary, and typed Post renders once through core.

**D-2 — One production raiser.** AccessibilityNotificationDispatcher is
the sole authored RaiseNotificationEvent caller. Extend the existing
AnnouncementSeamCensus: the real MainWindow still passes both typed and
rendered seams into the workspace and all family announcers retain the
same production destination. No default no-op sink can satisfy a test.
Amended by W7-7 (#1244; contract 40 R-1, owner decision OD-7): the one
raiser calls AutomationInteropProvider.RaiseAutomationEvent with
NotificationEvent on the status peer's connected provider, and no
authored shell code calls RaiseNotificationEvent, which WPF gates on a
listener map that only a UIA advise fills. MainWindow's dispatcher is the
window's only one. A line is raised only when readiness holds — a
listening client (ClientsAreListening), a connected provider, and either
the Notification advise in that map or the client and provider present
together for 3 s without it, all asked on every check, in every phase —
and is otherwise queued, the queue keeping the last 16. A raise before the
advise is delivered only sometimes, so a pair present before the advise
holds the queue for it; a client that never advises hears it when the hold
runs out, and each drain logs which released it. While
lines are queued and readiness is false a 250 ms poll on the UI thread
checks again (the only wake-up; it stops when the queue empties), and the
first ready check, a tick or a post, raises each queued line once, in
order, through the same raiser, with D-1's activity ID: the drain raises
back to back, as a launch ready at its first line does without one, and
NVDA's UIA rate limiter loses lines of a burst that shares one. Every
queued line is dropped 30 s after
its own post, never raised late and never in a wholesale clear, so the
poll always ends. The launch phase is bookkeeping only and moves forward
once: Unadvised, then Done when readiness is first observed, or Expired
when 30 s pass after the window's first frame without it — which is only
the launch lines, posted by the first frame, reaching their own deadline.
Neither raises without readiness: a client that stops listening or a
provider lost after Done queues the line again, and a client or provider
that returns is held afresh. Whenever a pair is held some periodic check
samples it — the poll while lines wait, a 1 s epoch watch while nothing is
queued — so a reader restarted while the peer stays connected, idle or not,
waits for its own advise when it was the only client listening; with
another UIA client listening throughout, UIA's aggregate never goes absent
and the hold does not restart (contract 40 AR-27). AnnouncementSeamCensus
pins the raise, the readiness inputs, the one construction and the
forbidden gated call.

**D-3 — Typed scan identity and copy.** VaultScanStarted(total_files),
VaultScanProgress(indexed,total), VaultScanFinished(files_indexed) are
Medium core events. Their copy is exactly Scanning vault. N file/files to
index.; Indexed I of T file/files.; Scan complete. N file/files indexed.
Core owns singular/plural grammar. Windows and Mac construct the same
events and render through the existing funnel. Cancelled/failed scan
progress remains silent; existing failure UI is separate.
Amended by W7-7 PR 7 (#1252; contract R-9 in
`40_nvda_matrix_remediation_contracts.md`; OD-6): VaultScanFinished is
(files_seen, files_changed) and its copy is Scan complete. N file/files,
M new or changed. — files_changed is core's hash-authoritative count
(new rows plus rows whose committed content hash differs), never
files_indexed, which counts reads, so a touched-but-unchanged vault says
"0 new or changed". Both hosts pass both counts from the report (a
cross-host signature change; the Mac post site and its distinct-count
fact move with it), and the Windows status line reads Scan finished: N
files, M new or changed. A rescan of the open vault (Windows: Files
Sidebar Refresh and the foreground rescan) never speaks this family: it
posts exactly one Medium completion sentence, VaultRescanFinished(reason,
changed, removed) — Files refreshed. C new or changed, R removed. / Files
refreshed. No changes. — or, when the walk was partial, any file or delta
page failed, or the scan call threw, VaultRescanIncomplete(errors) —
Files refreshed with errors. E error/errors; results may be incomplete.
An explicit Refresh always speaks; a foreground rescan only when
something changed or the scan was incomplete. Mac has no rescan trigger
in this wave (the two events are recorded Windows-only designations).
Amended by plan 43 PR 19 (#1333; contract 40 R-9's mac half): mac posts
both, on the same policy and with the same words, from
`AppState+Rescan.swift` (Files Sidebar Refresh, `slate.sidebar.refresh`,
and the foreground rescan when the app becomes active after at least two
seconds away), and never speaks this family for a rescan either; the two
designations are retired and the ledger names the mac sites. Amended by
plan 43 PR 21c (#1293; contract 40's change feed on mac): mac also posts
VaultRescanFinishedUncounted(reason, changed, removed) — Files refreshed.
C new or changed, R removed; changes from other Slate sessions were not
counted. / Files refreshed. No changes found; changes from other Slate
sessions were not counted. — with its own scan's counts when the change
feed's window is a gap or over its row limit, always for an explicit
Refresh and otherwise only when those counts are not zero; an explicit
Refresh's VaultRescanFinished counts include other Slate sessions'
changes, a foreground or watcher run's only its own scan's (the owner's
decision Q2). The mac designation is retired and the ledger names the
mac site.

**D-4 — Host timing remains host timing.** The injected-clock minimum
interval suppresses only progress. Start/finish always fire and advance the
guard; Reset re-arms it. No timer or wall-clock policy moves into core.
Existing progress mailbox ordering/bounding remains intact. Amended after
the #1234 review: the Windows interval is 2.5 s, not mac's 350 ms. Under
D-1 a Medium line queues (NVDA's All handler never cancels the current
line), so a progress line must be able to finish before the next may queue
behind it, or a large vault's "Scan complete" arrives minutes after the
sidebar is usable; 2.5 s is about one line at stock reader rates. Mac keeps
350 ms, where its announcer coalesces.

**D-5 — Per-family etiquette.** Audit all nine families against their
actual Mac paths. Pin scan, canvas, graph, sidebar, palette, search,
Quick Open and Bases with deterministic production-mode facts; list the
sync-marker watcher as refresh timing already owned by its existing tests.
Preserve per-surface cancellation/publication rules, and add no global
announcement scheduler. Sidebar dedup uses query and total. Palette text
includes query, so different queries with equal counts are different
announcements; an unchanged state must be silent. Amended after the #1234
review: the count speaks once for the latest query after a 150 ms trailing
window, the search overlay's shape, because a per-keystroke Medium count
queues under All as a trail of stale counts. Search already dedups
summary text. Quick Open needs an injected delay to exercise its 60 ms
ranking window deterministically. Bases dedups text within one refresh
funnel and clears it for the next funnel.

**D-6 — One core coalescing-class inventory.** Canvas/graph class keys
remain defined by a11y.rs and its mirror checks. This change adds no
new coalescing class or duplicated classifier.

**D-7 — Complete trigger ledger.** Derive all top-level A11yEvent kinds
from the generated binding; Canvas and Graph refer to their existing
structural ledgers rather than duplicating them. Each remaining row has
role, both host construction members, Windows facts, observation class
and explicit designation where one platform has no construction. Validate
member-level evidence and missing/stale coverage in both directions.
Posted, label and dialog-copy are distinct; a corpus-render fact cannot
be mislabeled as a production user-journey observation. Generator output
and the committed table must agree. No generated binding is host evidence.

**D-8 — Exhaustive residue register.** Every HostComposed construction
is either removed by the scan conversion or names its existing engine
and accepted decision. Count actual sites separately from residue markers:
the binding-aware Windows baseline has 77 constructions (the initial
unqualified-spelling inventory missed ReadingSurface's fully qualified site)
and 52 markers, because family markers cover several sites. Scan conversion
removes 3 of each: 74 constructions and 49 markers. Mac's marker pin drops
28 to 27. Every designation is explicit and stale rows fail; this
is no blanket exemption for future sites.

**D-9 — Deliberate corpus delta.** Add singular/plural corpus rows for
all three scan events, regenerate the canonical JSON, then run clean.
Update the UniFFI enum/conversion plus both host mirrors in the same PR.
Rebuild Release DLL and generated bindings before Windows tests so they
exercise the new core rather than an old native binary.

## Upstream behavior pinned for D-1

NVDA 2026.1.1 release commit
`0af636a2f11d7aca74210fbf5f214a5aa41fab13`,
[source/NVDAObjects/UIA/__init__.py](https://github.com/nvaccess/nvda/blob/0af636a2f11d7aca74210fbf5f214a5aa41fab13/source/NVDAObjects/UIA/__init__.py#L2305).
Its event_UIA_notification branch explicitly selects:

```python
if notificationProcessing in (
    UIAHandler.NotificationProcessing_ImportantMostRecent,
    UIAHandler.NotificationProcessing_MostRecent,
):
```

That branch uses NOW during Say All, otherwise cancelSpeech, before
ui.message. All bypasses it. Human audible behavior under stock NVDA and
licensed JAWS stays in the separate checklist; a UIA parameter fact is
not a human listening result. Braille is owner-deferred; Narrator is W8.

## Etiquette evidence register (D-5)

| Family | Mac site | Windows site | Rule | Deterministic evidence |
|---|---|---|---|---|
| Scan | AppState.handleScanProgress / announceScan | ScanAnnouncementGate | 2.5 s progress guard on Windows (mac 350 ms) so a line finishes before the next may queue under All; forced start/finish; Reset re-arms | `ScanAnnouncementGateTests`; `UiProgressListenerTests` |
| Canvas | CanvasAnnouncer | Canvas/CanvasAnnouncer | 200 ms latest per class; High drops pending polite classes | `CoalescingCollapsesRapidNavigationAndTheFinalStateWins`; `AnErrorIsAssertiveAndDropsPendingNavigationRatherThanFlushingIt`; `CanvasAnnouncerCensus` |
| Graph | GraphAnnouncer | Graph/GraphAnnouncer | 200 ms latest; filter condition checked at fire; settle retirement remains separate | `NavigationCoalescesLatestWinsWithinTheWindow`; `TheFilterCountsGateIsStoredWithTheLineAndReadAtFire`; `AQueuedSettleLineIsDroppedAloneByTheDocumentsDrop`; `GraphAnnouncerCensus` |
| Sidebar | SidebarFilterModel.commit / runQuery | FilesSidebarViewModel.Filter.ScheduleFilter / ApplyFilterOutcome | 200 ms query window; dedup on successful query/total; retain last key across clear, matching Mac; mutation status reassertion remains silent | `DebouncedPublicationDedupsQueryAndTotalAcrossRefreshes`; existing `FileManagementTests` mutation reassertion facts |
| Palette | CommandPaletteModel.handleQueryChange / CommandPaletteView.onChange | CommandPaletteViewModel.Query / Rebuild | 150 ms trailing window on the latest query (the search overlay's shape); unchanged state silent; a new query with equal count remains distinct speech (A-6/P10) | `UnchangedFilterStateIsSilentButANewQueryWithTheSameCountIsAnnounced`; `FilterCountFiresOnEveryNonEmptyKeystrokeAndIsSuppressedOnEmptyQuery` |
| Search | SearchOverlay | Search/SearchOverlayViewModel | 150 ms query debounce; last-summary dedup | `DebounceCoalescesKeystrokesIntoOneTrailingSearch`; `DuplicateSummaryIsNotReAnnouncedButAChangedSummaryIs` |
| Quick Open | QuickSwitcherModel | QuickSwitcherViewModel.RankAsync / ApplyRanked | 60 ms ranking window; publish count once initially and once for latest query | `RankingWindowCollapsesKeystrokesAndPublishesTheInitialCountOnce` |
| Bases | AppState+Bases refresh funnel | WorkspaceViewModel.Bases.OnBaseMembershipChanged / CompleteBasesWrite | Summary-text dedup within one funnel; cleared for next funnel | `FunnelRefreshesEveryDocumentAndAnnouncesMembershipOnce` |
| Sync marker | SyncMarkerWatcher | SyncMarkerWatcher | 2.5 s quiet period, 4x ceiling; refresh timing, outside announcement coalescing | Existing `SyncMarkerWatcherTests` (not a new notification claim) |
| Editor-focus navigation outcome (#1472) | AppState.postNavigationOutcome, from navigate and openSearchResult | WorkspaceViewModel.OpenEditorNavigation; VaultLifecycleViewModel.Search_OpenRequested | Mac posts no `InternalNavigated` / `SearchResultOpened` when the opened note's editor takes keyboard focus (its focus claim lands); held while that claim is pending, posted when the claim ends unlanded or no editor can take it; Windows posts both | `EditorFocusReturnTests` (six outcome facts); the 2026-10-18 speech-queue field log (below) |

The new Sidebar and Quick Open facts run the production asynchronous path
with cancellation-aware injected delays. Safety timeouts bound a hung test;
no wall-clock sleep decides the behavior under test. Canvas/Graph keep their
existing scheduling and class inventories. The Mac sidebar key resets on
vault close, not ordinary clear: source inspection corrected the preliminary
read-only preparation note before the implementation was tested.

## Dispatcher test boundary investigation

WPF AutomationPeer.RaiseNotificationEvent is public nonvirtual (verified
Microsoft reference assembly XML and API documentation). A subclass cannot
record it by overriding. The implementation uses a narrow constructor-injected native raise
delegate: the production FrameworkElement constructor supplies the only
RaiseNotificationEvent call and resolves its current peer at posting time;
the test constructor records the exact same argument tuple. No optional
no-op/default sink. Extend the existing source seam census to bind that
production constructor and ensure all MainWindow dispatchers use it.
Mapping tests cover every priority and both overloads. A corpus dispatch
fact may assert every canonical event's emitted tuple against the golden,
explicitly classified unit-observed at the dispatcher boundary rather than
claiming every user trigger was exercised. Existing per-family trigger
facts and actual journeys keep their narrower source/behavior role.


## Accepted scope and evidence rules

- A-1: Medium queues with All; High retains ImportantMostRecent. No new
  activity IDs beyond D-1's per-line sequence suffix for All lines, and no
  global scheduler, priority tier or coalescing class.
- A-2: Stock NVDA and licensed JAWS are independent human acceptance runs.
  Narrator belongs to the W8 smoke pass. Braille is owner-deferred as of
  2026-09-18; no braille or human audible result is inferred from automation.
- A-3: Existing platform differences remain explicit: W3 printing waiver,
  W8-owned help, contracts22 property source/recovery exclusions, contracts25
  D-18/D-19/D-20 builder/dashboard/fence decisions. Ledger designations must
  cite the applicable decision and shipped replacement route; unclassified
  missing constructions fail instead of acquiring a generic exemption.
- A-4: Engine-composed availability, recovery, structural-mutation and
  dialog-guidance residue is enumerated per site with its named engine.
  The register freezes current scope; new sites require a deliberate row.
  Scan progress is converted, not designated.
- A-5: Source evidence proves declarations and construction membership.
  Tests separately prove behavior and dispatch arguments. A unit-observed
  dispatcher tuple is labeled as such, never as a user-journey or audible
  result. The Mac parser retains the recorded SwiftSource/#1108 boundary;
  generated codecs and comments cannot manufacture host sites.
- A-6: Palette count copy includes the query. Equal counts for different
  queries remain different announcements under P10; the change-only check
  applies to the rendered state. No numeric-count-only suppression.

## Planned validation

AccessibilityNotificationDispatcherTests pins both Post overloads, every
priority tuple and the full canonical corpus at the native raise boundary.
AnnouncementSeamCensus extends its production-constructor proof and sole
raiser inventory. ScanAnnouncementGateTests retain timing and add typed
identity; the Rust corpus and both host mirrors pin singular/plural copy.
A11yTriggerParityCensus validates ledger coverage, source/fact references,
roles, designations and every residue site, with mutation witnesses.
The etiquette table names deterministic facts for every in-scope family.
The W-C notification cells and W7-2 human checklist are reconciled only
against the evidence actually collected.

## Review record

Contracts-only commit: `637b20f5`, pushed before implementation.
Local implementation pass: 75 targeted Windows unit/census checks passed;
26 Rust a11y checks passed after the deliberate six-row fixture regeneration.
Release native DLL and C# bindings were rebuilt before Windows validation.
The full Release app suite passed 3,075 tests before the source-census-only
repair below. The repaired inventory, boundary witnesses, dispatcher and seam
checks passed all 31 targeted tests. Final-head review and CI remain pending.

Round 1, fixed implementation `f570c498` (independent Spec and Standards):
Standards found one P2 construction-coverage boundary; Spec found that same
boundary and one P2 member-ownership boundary. No runtime findings. Ordinary
Swift switch bodies on a case's line, array elements and implicit returns
must count; patterns must not. Member ownership must end at the closing
brace, restoring the enclosing member after a nested function. Repair design:
use balanced lexical delimiters for case-pattern and member scope boundaries,
retain the accepted #1108 type-inference/quoted-code limits, and pin each
reported construction and cross-scope movement with mutation witnesses.
This is the complete round-1 repair set, recorded before implementation.
The whole-tree check also exposed the same ownership flaw in the shipped
`NoteEditorView.Coordinator`: its eight-space members had been attributed to
`updateNSView`. The repair removes the indentation ceiling, keeps balanced
member extents, and re-generates the actual member citations. This changes
source evidence, not the host's runtime behavior or designation reasons.

Round 2, fixed `2c3f856b`: both reviewers found the same remaining P2
ownership boundary, with no other actionable findings. A local function in
a parenthesized closure argument starts at nonzero delimiter depth; matching
its body only at absolute depth zero lets ownership survive its closing brace.
This remains the original ownership class. Take a design checkpoint before
more code: every function's body is relative to its containing lexical brace,
at that brace's delimiter depth. Default-argument closures open at a deeper
delimiter depth and are excluded; the body's matching closing brace ends
ownership and restores the enclosing function. Exercise the same cross-scope
mutation directly, in a closure argument, inside an array of closures, and
with a closure-valued default argument. The source inventory and all actual
member citations must remain stable after this boundary repair. No new host
behavior, accepted limitation, or owner designation is introduced.
Standards also found the related local-type boundary: a function must not
own a field initializer inside a type declared within that function. The
scope model therefore records type bodies as ownership barriers. Within the
innermost type, choose the innermost active function; if none exists, choose
the containing field/property initializer. Peer declarations are identified
by their containing brace, not indentation. Add a field-to-field movement
witness and a local-variable control so the barrier repair cannot relabel
ordinary function-local construction as a field. This completes the round-2
design pass before its implementation.
Four new scope witnesses failed at `2c3f856b` while the direct-nesting
control passed. After implementing the lexical-parent model, all 35 affected
checks pass and the production inventory remains 300 Windows / 273 Mac
constructions with identical member identities. The full mandatory desktop
suite passed all 52 journeys on the unchanged runtime build. Final fixed-head
reviews and CI remain required.

Round 3, fixed `d6830eb4`: Spec PASS and Standards PASS, no actionable
findings in either independent integration review. Codoki requested explicit
tab/mixed-whitespace controls and an explanation of the removed indent
capture; add those controls to the existing nested-type boundary theory.
Indentation has no role in the lexical-parent ownership model.
The added space/tab/mixed cases and full affected suite pass: 37 tests.

Inventory repairs in this slice also route Windows VaultOpened and
RemovedRecentVault through their existing typed events, and Mac template
picker/create completion through TemplatePickerOpened/TemplateNoteCreated.
Their core text/priority is unchanged; template guidance retains its one
registered residue adapter. No new enum keys beyond the three scan events.

## Owner decision and recovery-announcement amendment (2026-09-19)

The owner explicitly answered **"approve the package"** after the four-part
decision walkthrough. This approves the seven routine platform adaptations
(font size, welcome/focus, Bases preview/copy, selection validation and heading
scrolling), the enumerated 74 Windows / 27 Mac residue constructions, and
deferral of a sidebar-settings retry flow to
[#1230](https://github.com/coryj627/slate/issues/1230). Existing cited decisions
remain recorded. The approval also requires explicit save-failure,
missing-file reopen and dashboard-load failure announcements before merge;
it does not approve leaving those failure paths silent. No additional
HostComposed site is authorized by this amendment.

**D-10 — Failed saves speak at the save boundary.** Each failed
WorkspaceTabViewModel.Save attempt posts one High NoteSaveBlocked(filename,
detail) after publishing its existing inline status. Both editor-integrity
and core save failures retain the current buffer, dirty state and save/repair
semantics. This covers explicit Save, Save All and save-before-close/navigation
without repeating the announcement at each caller. Success remains on the
existing NoteSaved path. Core owns the failure sentence; the detail is the
original error, with no Mac overwrite/reload-dialog instruction.
Amended by W7-7 (#1249, 2026-09-23): a write conflict instead posts High
NoteSaveConflict(filename), mac's conflict sentence without its dialog
clause. Every other core save failure's detail is core's rendering of the
error (`vault_error_detail`, exported through the binding: the words of
mac's `humanReadableVaultError`, with Io and Db passing their own text
through), and an editor that yields no verified snapshot posts
NoteSaveBlocked with core's integrity sentence (`editor_integrity_detail`);
never host copy, an exception's text, the binding's field-labelled message,
a content hash or a modification time. Every failed save's inline status
is the rendered announcement. Current evidence is hosted
(`ConflictingSaveSpeaksTheConflictSentence`,
`AFailedSaveSpeaksItsReasonWithoutBindingFieldLabels`,
`AnEditorIntegrityFailureShowsTheSentenceItSpeaks`, and the
`VaultErrorDetailCensus` provenance facts); no journey raises a failed
save, so its delivery is witnessed by those hosted facts alone.
Amended by #1280 (2026-09-26; locked decision 05 §4.1; codex design rounds 1,
2a and 2b, the last with the owner's decision): the core write no longer runs
on the dispatcher. A save snapshots the editor on the dispatcher when it
starts, runs CreateExclusive/SaveText on a worker, and publishes state, status
and its one D-10 outcome back on the dispatcher — only to the tab and item it
was requested for: a tab disposed or re-pointed meanwhile takes no state and
says nothing, a write that landed before a rename is adopted silently as the
renamed tab's baseline, and a tab whose file was deleted under the write keeps
its missing-file status. Saves run one after another per tab and per file
(every tab on it; a rename carries the file's chain to the new path), each
starting from the hash the previous one published. The explicit Save (Ctrl+S,
the menu, the palette) requests the save and returns without waiting: per tab
at most one save writes and one waits, a request made while one waits joins
it, the waiting save captures the editor when it starts, and its one
publication serves every joined request with one NoteSaved. A refused write is
spoken once by its publication (NoteSaveConflict or NoteSaveBlocked as above).
A fault past those outcomes is logged once, as VaultCommandFailed, by the save
it failed — whoever waited on it — and is never an unobserved task; it adds no
spoken line (R-7: no host copy), and a caller that waited on it treats it as
not saved. Only a caller that needs a yes/no waits, in a nested dispatcher
frame that keeps input, focus and notifications flowing: close tab, close
pane, the replace gate, and vault teardown with its Save All. Each re-reads
the workspace after every frame, and a save that failed or faulted refuses it
— nothing is closed or replaced; teardown's existing "Vault remains open
because one or more notes could not be saved." is the only line. A save that
faulted after its write was adopted leaves the tab clean, so the fault is kept
with the item: a gate that would pass the clean tab without asking (close
tab, close pane, replace, vault close) refuses it until a later successful
save of the item or an item change (codex round 4). A dirty tab's
admission settles the tab's admitted saves before it asks and again before it
accepts Discard, and Discard is accepted only for exactly the documents and
edit revisions read before the prompt opened — a rename keeps a document,
re-pointing the tab does not — and anything else that changed while it was up
is asked about again. Teardown settles every admitted save before it evaluates
what is dirty. The close line belongs to the explicit close alone (mac parity:
`closeVaultFromUserAction` and its resolvers): Close Vault speaks exactly one
of VaultClosed — nothing was left unsaved, a save the teardown settled
included — VaultClosedAllSaved or VaultClosedChangesDiscarded, once the vault
is closed. A vault switch speaks none — the open speaks VaultOpened, as mac's
switch does (`switchToRecent`, `completesVaultSwitch`) — and neither does the
application closing (mac's quit posts nothing): every close-family sentence
ends "Returned to the welcome screen.", which is false for both. Intended
change from main: a switch or application close from a dirty vault no longer
speaks VaultClosedAllSaved or VaultClosedChangesDiscarded. An edit made during
the write stays dirty; the snapshot is what reached disk. Evidence:
`SaveOffDispatcherTests` and `PumpedSaveReentrancyTests` (every waiting caller
and the Save command against every mutation that can land while a write is
parked; an injected fault through each waiting caller; the close, switch and
application-close routes; and the named facts).

**D-11 — Reopen describes the actual file outcome.** Keep the Windows tab and
its recovery UI. For file-backed tabs, use core's existing CanonicalPath
query (live provider, not index metadata) to identify a missing path and post
ReopenTargetMissing instead of ReopenedFile. If that query fails or the
Markdown load failed while the path exists, post High FileReopenFailed(filename,
detail). Preserve the load outcome separately from mutable status text and
reset it for each load. Successful file, registry-item and graph reopen
behavior stays unchanged. No parsing of error messages and no host filesystem
existence rules. The async Base/Canvas document load paths keep their existing
failure handling; this amendment does not redesign those documents.

**D-12 — Dashboard load failure is audible when published.** In
DashboardViewModel.LoadBody, a failed GetDashboard retains the visible failed
section and posts High BasesDashboardLoadFailed(name,detail) from the same
owner-context publication. Generation and shutdown guards suppress retired
results. The generic failure event deliberately covers both missing registry
entries and unreadable/corrupt registry data without guessing from exception
text. A failed individual saved-query section keeps its existing behavior.

The three new events are core/UniFFI vocabulary with deliberate corpus rows
and both host mirrors. Mac retains its existing save-conflict/error UI,
ReopenTargetMissing refusal and DashboardDocument failed state; those are
explicit platform designations for these Windows recovery notifications.
Windows SaveConflict and BasesDashboardMissing designations now cite the
new typed replacement outcomes. Windows ReopenTargetMissing ceases to be a
missing-trigger designation. Remaining approved proposals become recorded.

Validation before merge: demonstrate the actual save/reopen/dashboard
failure paths red with regression tests, including data preservation and
success controls; exercise dashboard publication through its production
asynchronous scheduler, stale generation and shutdown. Regenerate bindings,
corpus and trigger ledger, validate dispatcher tuples and mirrors, run both
independent review axes and final-head CI/Codoki. Human AT remains separate.
This design amendment is committed before its implementation.

### Recovery implementation evidence (2026-09-19)

`RecoveryAnnouncementTests` first produced seven failures and three passing
controls against the old behavior. All ten cases pass with the implementation,
including Save / Save All / save-before-close data preservation, missing and
unreadable reopen, and production-async dashboard publication / reload / shutdown.
The final affected run passed 34 recovery, corpus, dispatcher and ledger checks;
the regenerated ledger covers 205 event kinds and the corpus has 534 samples.
All 74 Windows and 27 Mac residue rows are recorded; no new site was added.

The full Release app run passed 3,096 of 3,098 tests. Its unchanged clipboard
test hit `CLIPBRD_E_CANT_OPEN`, and the unchanged graph warm-tick test took
140.9 ms against a 100 ms budget while Rust tests ran concurrently. Both passed
three consecutive isolated runs; no source change was made for either failure.
The Windows CI core selection passed 2,031 library tests (one existing ignored
test), plus its integration suites. An extra broad local Rust sweep exercised
directory censuses that Windows CI excludes: their generated filenames fail
with Windows error 123. Validation follows the existing platform CI selection;
the full cross-platform censuses remain on the Rust CI runner.

### Recovery amendment independent review

Reviewed pushed implementation `6b3589b37103cd9d84249553f066ca660c040ebd`
against base `12878e180c9d5f9d49dc820d34137c4ac443e1d7`, with the
owner-approved contracts amendment `cb0a4f1d` preceding implementation.

- Standards: PASS; no actionable documented-standard violations or heuristic
  findings. The shared save boundary, live core path query and guarded
  publication follow the recorded contracts; vocabulary and mirrors agree.
- Spec: PASS; no actionable findings against D-10–D-12 or the reviewed
  integration. Recovery behavior, explicit designations and reconciliation
  evidence agree. Human AT acceptance remains a separate release residual.

Both independent passes were source-only and made no edits or UI actions.
No findings required another implementation change. The exact Windows Rust
core/integration/CLI selection and all 90 UniFFI tests passed. Release solution
build, native bindings, format, clippy, benchmark compilation, license headers
and both generators passed. Desktop and final-head CI results are recorded on
PR #1229; no human listening result is inferred from these checks.

W7 wave reconciliation (#750) is included in this #748 PR, matching the
committed W7-4 instrument rule and the owner's one-PR-per-issue instruction.
Human NVDA/JAWS/IME acceptance remains a release residual; braille is deferred.

## Sidebar-settings retry amendment (#1230, 2026-09-20)

Supersedes the deferral recorded in the 2026-09-19 amendment above. The
owner approved the design in chat before implementation. Amended
2026-10-18 by the owner's decision in #1514: the retry replays the
outage's renames and moves onto the repaired file before adopting it;
until then it adopted the file wholesale and spoke the stale-references
outcome for any rewrite the outage had kept only in memory.

**D-13 — Sidebar-settings retry is a synchronous re-adoption, with the
outage's renames and moves replayed first.**
A read-only `.slate/sidebar.json` stands in the Files pane as a notice
(`SidebarSettingsNotice`, the store's reason verbatim) with a Retry button
beside it (`SidebarSettingsRetry`, "Retry sidebar settings", mac's help
text). The row is present exactly while a reason stands: raised by the
constructor's load or by a later write that finds the file blocked under
its lock; removed by a successful retry. Retry calls the same store's
`Load()` again, synchronously on the UI thread and bounded by the existing
2 MiB read cap — the call the constructor made — so there is no pending
state for a vault close or replacement to race; the button leaves the tree
with the pane's DataContext, and the lifecycle already drops the old
sidebar. Windows does not adopt mac's worker-threaded retry with its
generation guard: the constructor already reads synchronously, and the
guard would add races to test with no user-visible gain.

Outcomes, all Medium and all core vocabulary:

- Still blocked (malformed, newer version, over the cap, unreadable): the
  notice carries the new reason, in-memory state is untouched, the store
  stays read-only. Post `SidebarSettingsStillDefaults(detail: reason)`.
- Readable: replay the renames and moves made during the outage — the
  entries the sidebar write journal (the #1435 amendment below) holds for
  this session, with any an earlier launch left waiting for a readable
  file — onto the file's pins, shortcuts and Recents, in recorded order
  and by the rule an open's replay uses (#1514; mac's Retry replays its
  structural journal the same way, FL-06). Then adopt the file's sort,
  grouping, pins and shortcuts, discarding the pin, unpin and shortcut
  edits made during the outage (each was reported as a failed save when
  made, and the file is the authority — the mac round-8 rule against
  partial salvage), and write what the replay changed, which settles its
  entries. Republish the tree. Post `SidebarSettingsReloaded`, or
  `SidebarSettingsReloadedStaleRefs` when a rewrite could not be carried
  over: the divergence memory is set, or a replay write failed (the
  failure is reported after the outcome, and the entries wait for the next
  write that lands, or the next retry).
- The divergence memory is Windows' twin of mac's journal-overflow arm: it
  is set when a rewrite no journal entry carries — a trash's (#1505), or a
  rename's or move's the journal could not record — did not reach the
  file, and cleared when a later structural transform lands both sections
  or a retry adopts the file. A journaled rename or move whose write
  failed is not a divergence: its entry carries it to the next write that
  lands, or to the retry's replay. No existence probing of pins or
  shortcuts: that would be a host rule with no mac twin.
- (2026-10-28, WB-12, #1505) The retry still probes nothing. Outside it, a
  stale pin is now pruned lazily on a complete level fetch: once per folder
  per session, never on a read-only file. A worker proves absence with an
  error-aware probe. A commit on the dispatcher re-checks it under the
  store lock, in one turn with its memory publication, and only while no
  pin edit has landed since the fetch, so the file and memory always agree.
  This is the Windows twin of mac's `pruneStaleSidebarPins`, so the rule
  above no longer lacks a mac twin. Shortcuts are not pruned.

The three events become both-host rows in the ledger; their Windows
designations are removed. The construction sites are the three arms of
`FilesSidebarViewModel.RetrySettings@1`; the residue register is unchanged.
Facts: `SidebarSettingsRetryTests` (blocked read stands as a notice; repair
then retry adopts and speaks Reloaded; still-blocked keeps defaults and
speaks the reason; newer version until downgraded; a rename during the
outage is carried over — the pin follows the note, a pin made then is
discarded — and speaks Reloaded; a move during the outage carries the
shortcut in its slot; a rename the journal could not record speaks stale
references; a replay write that fails speaks stale references and keeps
the entry for the next write; the memory belongs to the outage that made
it; retry unavailable and silent while writable; a mid-life blocked write
raises the notice). Journey:
`SidebarSettings_RetryRecoversAReadOnlyFileReachably` (notice text, Invoke,
keyboard reachability, both status sentences, the row leaving the tree,
axe clean). Human NVDA/JAWS listening for the three sentences joins the
release residual with the rest of W7.

## Editor-focus navigation outcome (#1472, owner decision 2026-10-18)

When a link or embed followed from the editor, or a search result (#1378),
puts keyboard focus in the opened note's editor, the mac host does not post
core's outcome: `InternalNavigated` ("Opened <file>.") or
`SearchResultOpened` ("Opened <file>, line N: …"). The editor's own read
names the note, and the line, at once. Windows keeps posting both; the
owner's call records that NVDA queues them.

Evidence: the #1473 field pass, 2026-10-18, on the dev bundle with a
scratch vault. VoiceOver's `last phrase` records what VoiceOver was given,
not what it said. A low-priority announcement posted 60 ms into a
high-priority one showed there 48 ms later, but was spoken only when the
first had finished, about 5 s later. So the pass read VoiceOver's speech
queue from the unified log (the `CoreSynthesizer`, `TTSSpeechQueue` and
`AudioQueue` categories; runbook §3, gotcha 7). Every read VoiceOver makes
stops the phrase in progress. With the outcome posted:

- **A followed link.** "Opened Target note.md." was stopped 9 to 14 ms in,
  in 5 of 5 logged runs. The editor's "Note content for Target note.md.
  edit text Line 1 …" finished in all five.
- **A search result.** "Opened Target note.md, line 3: …" was stopped
  before any audio played, in 2 of 2 logged runs. The editor's "… Line 3
  …" finished.

None of these kept the outcome:

- posting the editor's focused-element notification 600 or 1500 ms later;
- cycling first responder;
- holding the editor's text, label and editability through the load;
- giving up first responder before the swap;
- posting the outcome only after the claim landed.

VoiceOver re-reads the kept editor itself when its text is swapped.

Rule, in `AppState.postNavigationOutcome`:

- While the editor focus claim for the navigated note is pending, the
  outcome is held on it.
- The claim's landing (the editor applies it) drops the outcome.
- Any other end posts it: another note or tab is chosen, the navigation is
  refused, the note fails to load, the tab leaves editing, or a new claim
  replaces it.
- An outcome that arrives after its claim landed is dropped. A search
  result announces once its note has loaded.
- With no claim, or one no editor can take (reading mode, a canvas, a
  base), the outcome is posted as before, so nothing goes silent.

The construction sites are unchanged (`AppState.swift#navigate@1`,
`AppState.swift#openSearchResult@1`), so the ledger rows and the trigger
census inputs stay as they are. A designation records a platform with no
construction, and this is not one.

Facts in `EditorFocusReturnTests`:

- a followed link whose editor takes focus posts no outcome;
- a search result whose editor takes focus posts none;
- an open no editor claims still posts it;
- a search result in reading mode still posts it;
- a claim that ends before landing posts it;
- a claimed note that fails to load posts it.

## Sidebar write-ahead journal amendment (#1435, 2026-10-18)

The Windows twin of mac's sidebar write journal (#944, plan 43 PR 23,
merged as #1440), its structural half. Windows writes `.slate/sidebar.json`
synchronously and speaks an organization command only after its write
landed, so mac's intent half has nothing to keep here.

**Rule.** A rename or move (Rename, Move To, a batch move, and the
structural undo and redo of each) journals the renames it implies before
core is called: one per item, and a folder rename adds its note's rename
under the new name. The line is flushed to disk on the journal's lane while
the UI thread waits, bounded at 5 s (past that the operation proceeds
without its durable record, and the line still lands in order). When core
reports, the entry records what committed (a batch's standing changes), or
is settled when nothing did. A single operation core refused settles; a
batch that threw, or a mutation core reports incomplete, stays as
anticipated. The entry is settled once a pins write and a shortcuts write
that carry it have landed. A failed write leaves it unsettled, so the
divergence survives a quit, and the next pins or shortcuts write that lands
carries it. D-13's retry replays the outage's entries onto the repaired
file before adopting it (#1514, 2026-10-18; until then it adopted the file
wholesale, discarded the transforms the outage had kept only in memory,
and `SidebarSettingsReloadedStaleRefs` said so), together with the entries
an earlier launch left, which waited because the file was read-only at
open, as an open's replay would; the replay's writes settle them.

**Replay.** The next open of the same vault replays every unsettled entry
onto the settings file's pins, shortcuts and Recents before they are
adopted, in the order the entries were recorded, then writes what changed
and settles. The same vault is the same volume serial and 128-bit file id
(`FILE_ID_INFO`, the identity `ExternalLinkPolicy` trusts): core observes
no root identity on Windows, so the host reads it. An entry recorded before
core was known to have committed replays only the renames whose source is
definitely gone: the parent is walked from the root by exact name, and a
link or an unreadable folder is uncertainty, so that rename does not
replay. A read-only settings file adopts nothing from the journal.

**Format.** As mac's: one file per identity, `<device>-<inode>.journal`
under `%LOCALAPPDATA%\Slate\sidebar-write-journal` (any process the app
did not start, a test host included, journals into a private temporary
folder); lines `<crc32> <json>`, version 1; a header, then `put` and
`settle`, with the transform in mac's Codable shape. A torn or damaged line
is dropped and announced; a newer version is never touched; a header that
names this identity with another birth time belongs to a replaced vault and
is announced and removed. Entries are never evicted: one older than 30 days
is announced and settled instead of replayed.

**Announcements.** The notices are mac's host-composed sentences, verbatim,
at Medium: "Some sidebar changes saved before Slate last quit could not be
read, so they were not applied.", "The vault at this location changed, so
a queued sidebar settings write was discarded.", and "A sidebar change
waiting more than 30 days to be saved was not applied." ("N sidebar changes
… were not applied." for more than one). They post through one new residue
site, `FilesSidebarViewModel.WriteJournal.cs#FilesSidebarViewModel.AnnounceWriteJournalNotice@1`,
after the open's first publication or after the retry's outcome, so the
status line keeps them. A replay that lands is silent, as mac's structural
replay is; a replay write that fails reports through the existing
`FilesSidebarViewModel.ReportFailure@1` copy.

Facts in `SidebarWriteJournalTests`:

- the journal is written before a structural commit;
- a rename that commits after its vault closed (here: the process ends
  between core's commit and the pins write) replays on the next launch;
- a pending rename that never committed is not replayed;
- a torn tail is dropped and surfaced, and earlier records still replay;
- a replaced vault never matches its journal;
- a failed pins write after a rename replays on the next open;
- a failed write is carried until the next pins and shortcuts writes land;
- a committed rename replays where its source is back, and a pending one
  does not;
- a pending batch replays only the renames that stood;
- a batch move records its standing and replays only what stood;
- a folder rename with its note journals its fix-up and replays it;
- a journal that cannot write never stops a rename;
- an aged-out rename is surfaced, not replayed;
- a retry after repair replays what waited for a readable file;
- the record format is checksummed, line-delimited and versioned;
- settled lines are reclaimed and only live entries stay;
- a test process never journals into the user's app data.

## Close-after-save amendment (#1573, #1590, plan 45 XD1, 2026-10-24)

The owner decided XD1 on 2026-10-24, as recommended (plan 45 §3). On
Windows, a vault close used to refuse whenever a file-tree read was in
flight. That includes the read Slate's own save schedules 150 ms later. The
refusal spoke `ReportTerminalStatus`'s host-composed sentence "File tree
refresh cancellation requested. Close the vault again after the current
directory read finishes." (`VaultLifecycleViewModel.cs#VaultLifecycleViewModel.ReportTerminalStatus@1`,
Medium). So the user had to close twice for a refresh Slate started itself.

Since XB-11:

- **The save's own refresh.** A close that has begun skips the tree refresh
  a file change would schedule (`HandleFileChange`, immediate or debounced).
- **A read already in flight.** The close cancels it and waits for it,
  pumping where it has a dispatcher, for at most
  `TreeRefreshCloseBound` (5 s). That holds whoever started the read: a user
  who pressed Refresh and then Close wants the close.
- **When the sentence is spoken.** Only when the read outlives the bound.
  The words and the priority are unchanged, and no new speech is added.
- **A close that stays open.** For a later reason (the dirty-tab prompt's
  Cancel included), it re-issues the one refresh it skipped or cancelled.
  A close refused past the bound re-issues nothing, as before: a vault
  whose reads are slow would only hand the next close another one.
- **A rescan's refresh.** It still refreshes at once inside a close
  (W7-7 PR 7, F2), so a rescan's sentence never precedes a Slate write.
- **Unchanged.** Folder expansion, import and filter still refuse the close
  with their own sentences, because those are work the user started.
  Cancelling a tree read also cancels its bulk and child expansions, as it
  always did.

Facts:

- `CloseAfterSaveTests`: `ACloseInsideTheSavesDebounceWindowClosesWithoutARefusal`,
  `ACloseDuringTheSavesTreeReadAwaitsTheReadThenCloses`,
  `ACloseWhoseTreeReadOutlivesTheBoundIsRefusedWithTheSentence` (the
  sentence word for word, at Medium) and
  `ARefusedCloseReissuesTheRefreshItSkipped`, and
  `FileExitInsideTheWindowsOwnCloseDoesNotThrow` (the close's wait pumps with
  the window enabled, so File > Exit inside it is answered by the close
  already deciding).
- `W1HardeningTests.APendingTreeRefreshIsAwaitedByApplicationClose`.
- *Addendum 2026-10-27 (#1684):* an open builds its workspace and publishes it once the Files tree's first read has published, so that read runs inside the open, while the close is still refused as it is during the scan. The open waits for it no longer than this bound (`VaultLifecycleViewModel.FirstTreePublicationBound`, 5 s): a slower read is published around, and the close then cancels and awaits it as above. `APendingTreeRefreshIsAwaitedByApplicationClose` now holds a later refresh; `AnOpenWhoseFirstTreeReadOutlivesTheBoundPublishesAndTheCloseAwaitsTheRead` holds the open's own.

## Save-chain admission amendment (#1322, #1325, plan 44 WB-2, 2026-10-26)

The owner answered WD2 on 2026-10-21: wait, and the property write waits for
the header refresh (plan 44 §3.1). D-10 said a reload must never retire an
admitted save's publication, and #1309 made the two re-seats keep a tab with
an admitted save. Three paths still acted on a note while its save was
admitted: the History restore (its write and its reload), a template's
same-path reload, and a property write from a peer tab.

Since WB-2:

- **One admission primitive.** `WorkspaceSaveCoordinator.Admit(path, operation)`
  always takes a ticket under the file's chain, an idle chain included. The
  operation runs once every earlier save has completed, and the ticket
  completes only when the operation's Task does. So a save requested after
  the operation waits for it, in both directions.
- **The restore** is one admitted operation: its write and its continuation.
  When it starts it re-applies the stage-time rules. A tab dirty by then gets
  the D-14 line once and nothing is written. The CAS basis is a live
  Markdown tab's saved hash, else the hash staged for the path, never null.
  Its continuation reloads through `ReloadOpenTabFromDiskAdmitted`, which
  keeps a save queued behind it by re-stamping it to the reloaded item
  (`ReloadKeepingQueuedSave`). The guarded `ReloadOpenTabFromDisk` keeps the
  D-10 guard for unadmitted callers. The restore always ends: a fault its
  worker meets outside `VaultException` (a core panic) is a failed restore,
  the existing "Restore failed" alert, never a ticket left holding the chain.
- **The template sweep** is an admitted operation too: it re-checks a tab's
  dirtiness and text when it runs, and reloads keeping the queued save.
- **A property write** is admitted behind the save. A first write then
  waits until a header has published the saved bytes
  (`NotePropertiesViewModel.WhenPublished`, which always ends: published,
  failed or abandoned). It takes its CAS token from that fresh read, the
  header staying the single hash authority (W4-4 contract 4). It also
  re-validates the edited row, whose committed value must be unchanged, or
  the existing conflict path runs. A Keep Mine retry is admitted the same
  way and reads its fresh hash on the worker.
- **No new sentence.** The restore's start-time refusal is the D-14 line,
  now spoken from `WorkspaceViewModel.History.cs#WorkspaceViewModel.AnnounceRestoreNeedsSave@1`
  (the construction site moved out of `RequestRestoreVersion`; one site, both
  callers). The property outcomes reuse the dirty-tab line,
  `PropertyEditConflict`, `PropertyEditFailed`, `PropertyChanged` and the
  sheet's `AddFailedDraftKept`.
- **Teardown.** Every admitted operation's worker is tracked, so
  `CloseAndJoinWorkers` joins it, without a bound, before the session goes.
  A write waiting on its header ends abandoned when the tab's header shuts
  down.

Facts: `SaveChainAdmissionTests` (seventeen), `WorkspaceSaveCoordinatorTests`
(three), `NotePropertiesTests.WhenPublished…` (four) and
`HistoryPanelTests.BaseFileRestoreWithItsTabOpenKeepsTheStagedHeadHash`.

*Addendum 2026-11-16 (CB-9a, #1889, plan 47, CD5):* three more routes are
admitted operations, through the same primitive. No sentence is added or
reworded.

- **A deleted file's recovery** joins the chain of the path it creates. It
  re-checks nothing on the host at its turn. Core's exclusive create is the
  check: a file a save ahead of it created answers `DestinationExists`, the
  row opens Restore As, and nothing is spoken. `RestoredFile` is spoken from
  `WorkspaceViewModel.FinishRecover`. A recover queued behind another
  recover of the same path finds the deleted file's history gone, so core
  answers `InvalidArgument` and the reader hears the existing "Can't
  restore" alert. On success the recover reloads every clean Markdown tab
  on the path inside its ticket, before it speaks, keeping a save queued
  on it. The `Created`
  event's re-seat now runs under the recover's ticket, so it keeps the
  buffer and only marks the tab back on disk; without the reload a tab
  that was missing would keep its old document and file identity over a
  file created anew. A dirty tab is not reloaded.
- **A Bases cell edit on a note with no tab** holds the note's property
  lease from the request to the operation's end. At its turn the route is
  decided again. A Markdown tab on the note by then takes the open-note
  route's gates on that tab: the dirty-note line, `PropertyEditConflict`, or
  a write on the tab's saved hash. With still no tab it writes with no
  expected hash, which core applies as one read, edit and write under its
  lock, so it lands on the bytes the save ahead of it published. Its
  publication reconciles a tab that opened while the write ran: a clean one
  is rebaselined, and a dirty one hears "Properties changed on disk, but the
  editor no longer matches it. Save or reopen the note to reconcile.", an
  existing sentence at a new occasion. The operation ends when
  `CompleteBasesWrite` returns, never on the funnel refresh's publication:
  a base document that shuts down drops that continuation unrun, and a
  ticket waiting on it would hold the note's chain for good. So the outcome
  sentence (`BasesCellSaved`, `BasesCellCleared`,
  `BasesCellRowNoLongerMatches`) is spoken after the operation has ended,
  as on the open-note route, and a save queued behind the write can speak
  before it.
- **A Tasks Review toggle on a note with no tab** is admitted through
  `INoteSaveChain`, which only the workspace's coordinator implements. At
  its turn the route is decided again: a tab that opened on the note takes
  the toggle through its own admitted route, or refuses with that route's
  sentence. One of those is heard later than before: "A task update is
  already in progress.", after the wait and not at the press, when that
  tab has a toggle of its own in flight at this turn. Otherwise core's
  compare-and-swap on the row's snapshot hash is
  the re-check, and a note that changed while the toggle waited is refused
  with `TaskToggleConflict`. `DiskWriteLanded` runs inside the ticket, so a
  save queued behind the toggle starts against a tab already reconciled.
- **Each of the three ends.** A worker fault is the route's failed outcome
  ("Can't restore", `BasesCellEditFailed`, `TaskToggleFailed`), given once. A
  worker that ends without posting its publication still ends the
  operation: each of the three routes has a backstop on its worker's task
  for a fault its catch leaves alone (out of memory, stack overflow, access
  violation), and the toggle's also covers a body its scheduler skipped.
  The open-note Bases cell write has the same backstop now; its worker is
  a tab's property write, and it had none (found and fixed here). The
  properties header's own writes go through that worker with no backstop
  yet, which is a deferred find. A backstop speaks the route's same
  failure, in a `try`, and the recover's answers its row that nothing
  happened. A publication that throws still ends the operation too, and a
  sentence that throws in one skips no state step of it: the tabs' reload
  or reconcile, the row's answer, the Deleted list's or the rows' reload
  and the task index's repair are each attempted, and the operation ends
  carrying the first fault. The open-note Bases cell write's completion is
  held to the same.
- **A failed recover ends its operation before its alert.** The "Can't
  restore" alert is a modal box. A close that arrives inside its loop
  settles the saves from a frame above the box, and that settle could not
  return while the recover's ticket was open. Nothing was written on a
  failed recover, so the operation ends first, then the alert is shown,
  then the row is answered, once, even when the alert throws. A save
  queued behind may start while the alert stands. Success and
  `DestinationExists` publish inside the ticket. Each worker is tracked,
  so teardown joins it before the session goes, and the save settle waits
  for it. A route still queued when the coordinator closes never runs.
- **The rescan's reload** of a changed note asks the chain
  (`HasAdmittedSaveFor`) beside the property lease, the toggle flag and each
  tab's own saves. Under any admitted operation a clean tab keeps its buffer
  and its document and is marked stale against the index hash, and the next
  rescan reloads it (contract 40 R-9's addendum).
- **The exclusive creates stay outside the chain, as a class** (CD5(c)):
  Restore As a version, Restore As a deleted file, the template and sidebar
  creates, the import, and the Bases export's create arm. The create is its
  own check. Core refuses an occupied path, and a tab that names the path
  and holds no hash saves by create too, so whichever lands second is
  refused and neither overwrites the other
  (`AnExclusiveCreateAndAGhostTabsSaveNeverOverwriteEachOther`). Both
  Restore As workers now answer their row on any fault.
- **The census.** `SaveChainAdmissionCensus` binds the shell's sources and
  holds every call to a session method that rewrites a note, and every
  reload of a tab from outside the tab, to an admission. A route that still
  stands outside is a dated row with what ends it: the bulk property rename
  and its reconcile, the sidebar's tag edit and the saved-query export
  (CB-9b); the link rewrites of a rename or a move (accepted, CD5(b)); and
  the Bases view export onto an existing file (accepted until the owner
  answers in CB-46's table).

Facts: `SaveChainAdmissionTests` (the rescan fact; eighteen for the recover,
the cell edit and the toggle; the create-class theory; seven for faults,
teardown and the settle; four for a sentence that throws in a
publication; the Restore As and repair-lease theories) and
`SaveChainAdmissionCensus`.

*Addendum 2026-11-17 (CB-9b, #1889, plan 47, CD5):* the bulk property
rename's apply and the Files sidebar's tag edit are admitted operations too,
over every note each may write. A link rewrite brings clean tabs up to the
rewritten bytes, outside the chain. No clean tab keeps an undo step back
across another writer's bytes. No sentence is added or reworded; existing
sentences are heard at new occasions, as the plan lead ruled (rulings 2, 3
and 5).

- **One admission over several notes.**
  `WorkspaceSaveCoordinator.Admit(paths, operation)` takes one ticket under
  the chain of each distinct folded path. The operation runs once every save
  and operation admitted for any of them before it has completed, and each
  chain is held until the operation's Task ends. An empty set holds no chain
  and still counts for the settle.
- **The bulk rename's apply** is admitted over the armed preview's candidate
  paths: its affected, skipped and failed rows (ruling 4). Core picks the
  files at the apply's turn, from the index, so a note that gained the key
  after the preview is not held; that leftover race ends in one refused
  write and no overwrite. The preview is not admitted: its `dryRun` is the
  constant true, and core writes nothing. At its turn the apply ends unrun on
  a torn-down workspace or a closed chain, refuses with "Apply or discard
  uncommitted property changes before renaming properties." when a header
  draft went dirty while it waited (ruling 2(d)), and otherwise starts its
  worker through `StartTrackedWork` and hands it to `TrackWorker`. A token
  cancelled while it waited still runs: core answers at once with every
  candidate cancelled, as Escape did before. Its publication runs inside the
  ticket as steps that each run even when one before throws: the reconcile
  of the renamed notes' tabs, the catch-up, `RenameSummary`, then the sheet's
  own publication. A worker that ends without reporting ends the apply as one
  that did not run, silently. A dirty save asked during an apply that
  rewrites its note waits, and is refused after it: the property sentence,
  the summary, then "Save blocked. … was modified externally. Your edits
  remain in the editor." (ruling 5, on WB-2's precedent).
- **The catch-up.** While an admitted operation holds a note, the rescan's
  reload marks a clean tab on it stale and keeps its bytes, and a re-seat
  marks a returning tab back on disk with its old bytes; nothing reloads
  either afterwards. So the apply's and the tag edit's publications bring
  every clean Markdown tab with no save pending on a note they held, whose
  saved hash is not the index's, up to the disk from a read made then. The
  catch-up speaks no sentence of its own; a reading-mode tab it brings up
  re-speaks the reading view's notice (below). A tab whose read fails is
  left as it was: a stale one stays stale, and a clean one keeps its old
  hash, so its next save is refused by the hash compare.
- **The tag edit** is admitted over the checked notes and runs at its turn
  on the dispatcher, as it did, so on an idle chain it runs in the turn of
  the press. Core's report names no file it wrote, so the turn reads the
  index's hash of each checked note with an open Markdown tab before and
  after the core call, in slices of core's bound, each read with a token of
  its own, and reconciles the tabs of the notes whose hash moved by the
  property write's rule. A read that fails reconciles those notes' tabs from
  a read of the disk instead. A core call that throws anything but the three
  fatal faults is the existing "Tag edit failed: " sentence with the fault's
  message (ruling 2(c)). Core's summary is spoken whatever the reads did. A
  dirty tab on a tagged note now hears "Properties changed on disk, but the
  editor no longer matches it. Save or reopen the note to reconcile." before
  the summary (ruling 2(a)). A rescan that re-indexes a checked note between
  the two reads makes it look written: its clean tab is brought up to the
  disk, and a dirty one hears the property sentence. A tag edit queued
  behind a save when Close Vault starts runs inside the close's settle and
  speaks its summary before the close's sentence. A tag edit still queued
  when the workspace is torn down never runs.
- **Teardown.** `SettleSaves` cancels every admitted apply before it pumps,
  and an apply admitted inside its frame is cancelled at admission, so the
  settle waits for at most one file's write of each and its publication. The
  reader hears the apply's summary, which counts the files the cancel
  stopped as failed (#1992), before the close's own sentence (ruling 3).
  `Dispose` cancels every admitted apply and the sheet's run above the join,
  so the join waits for at most one file's write, and a running preview
  joins the workspace's bounded pre-session drain. The drain is bounded
  (five seconds, the INV-2 and INV-6 policy that forfeits the ordering
  rather than the UI), so a preview blocked in a read past the bound can
  still be running when the session is disposed; that is memory-safe, and
  the preview is a dry run that writes nothing.
- **A link rewrite** made by a rename, a move, a batch move, or the undo or
  redo of one stays outside the chain (CD5(b)): core rewrites and reports
  each note in the same dispatcher turn. The sidebar hands the report's
  rewrites to `WorkspaceViewModel.RebaselineCleanTabsAfterLinkRewrite` after
  the moved pairs are retargeted, so a tab on a note inside a moved folder
  already carries its new path. Per note, from the first outcome's hash
  before to the last outcome's hash after (one note can be rewritten twice,
  chained), each clean tab with no save pending that holds the bytes from
  before the rewrite takes a read made then, when the read holds the bytes
  after it. A note with a save or an operation admitted is left to it: the
  rebaseline asks `HasAdmittedSaveFor` first. A dirty tab and a tab on other
  bytes are left to the change event, which marks them stale. No sentence is
  spoken for a tab it brings up, beyond the reading view's notice (below):
  the change's own sentence already counts the notes whose links it updated.
- **The reading view's notice** (the plan lead's ruling on the red team's
  M1, option B). A reading-mode tab over the reading view's 2,000-block
  ceiling re-projects when another writer's bytes land in it, and the reader
  hears its notice again: "Reading view shows the first 2,000 blocks of this
  note. Switch to the editor for the full text." Main already spoke it after
  a property write, the bulk rename's reconcile and a Bases cell write.
  CB-9b adds three occasions: after a tag edit, after a link rewrite, and at
  the bulk rename's catch-up. The remedy is filed as #1999.

  Plan 47 CB-46 (the owner's call of 2026-12-24 on #1999: once a tab, since
  the reader has heard it). The tab's reading model says the notice the
  first time it shows the note past the ceiling, and every later projection
  shows the notice without saying it: another writer's bytes, a watcher's
  refresh, a math or code preference change, and the rebuild when the reader
  comes back to the tab. The reader's own switch into reading mode says it
  again when that switch builds the projection again; a switch over an
  unchanged note builds nothing and says nothing, as before, and leaves the
  notice heard. So does a switch whose refresh fails before it builds, with
  the long projection kept on screen (Codex round 1): the switch asks for
  the notice and never clears the heard state, and the next projection the
  model completes, a memo hit or a terminal failure answers the ask. A
  superseded or drifted refresh leaves the ask to the refresh after. The
  reader leaving the tab, or going back to the editor, before the switch's
  projection lands drops the ask (Codex round 2): the return's fast path
  shows the complete projection without a refresh, a rebuild on the return
  says nothing, and a projection that lands in the editor says nothing. A
  split or a collapse mounts the tab's reading view again with the tab
  still shown, which is no leave: the ask stays, and the rebuild in the
  view mounted again answers it, as does the re-fetch of a rebind that
  finds the projection from before the switch. A note opened in the
  tab, a restored tab and a reopened tab
  each have a new model, which says it once; a rescan's reload has a new
  model too, which shows the notice under the rescan's one sentence and
  counts it as heard. Facts: `ReadingViewTests` (eight) and
  `ReadingShellToggleTests` (four).
- **No undo step back across another writer's bytes** (the plan lead's word
  of 2026-11-17; ruling 8). A property write, a bulk rename, a Bases cell
  write, a tag edit, a link rewrite and the catch-up put the new bytes into
  a clean tab, and into each same-path peer, as one replace that empties the
  tab's undo history and makes the bytes its saved baseline
  (`AvalonDocumentBufferSession.ReplaceAsSavedBaseline`). The caret keeps its
  line and column where the new text allows, as the rescan's reload keeps
  it; a line past the new end clamps to the last line. Before this, an Undo
  and then a save wrote the replaced bytes back. The reader's own edits keep
  the peers' undo doctrine. The task toggle's splice is the one route of the
  class left, for the owner (#1991).
- **The saved-query export** cannot write a note. Core refuses a path that
  does not end in `.base`, case-insensitively, with `InvalidArgument` "Base
  paths must end in .base", as Save As base does, and Windows hears "Saved
  query could not be exported: Base paths must end in .base". An existing
  `.base` is still replaced, which no note save holds.
- **The census** reads the apply, the tag edit and their publications as
  admitted, the preview's dry run as no write, the link rewrite's rebaseline
  as a reload that asks the chain first, and the export as a base writer held
  by its core and Windows facts. Five rows stand outside the chain, each with
  a reason, a date and what ends it: the link rewrites in four sidebar
  members (accepted, CD5(b)), and the Bases view export onto an existing
  file (accepted until the owner answers in CB-46's table). The navigation
  re-point stays in its own class.

Facts: `SaveChainAdmissionTests` (thirty-six: the undo, caret and
transient-tab theories; fourteen for the apply, the catch-up whose read
fails among them; four for teardown; nine for the tag edit; two theories
for the link rewrite; four for #1955's items 1 and 3),
`WorkspaceSaveCoordinatorTests` (the admission over several notes),
`BulkRenameTests`,
`BasesRedTeamRegressionTests.TheSavedQueryExportCannotNameANote`, core's
`export_saved_query_as_base_refuses_a_path_that_does_not_end_in_base`, and
`SaveChainAdmissionCensus`.

## Hot-exit amendment, Mac (plan 43 PR 29, #1525, 2026-11-13)

The seven hot-exit events (`UnsavedNotesRestored`, the four
`RestoredNote…` notices, `UnsavedNotesNotKept`, `UnsavedNotesNotDiscarded`)
gain Mac construction sites; their Mac designations are withdrawn. The Mac
host's rules, from `43_mac_backlog_delivery/specs/pr29_hot_exit_mac_half.md`
§4 and §5:

- **A kept quit or switch is silent and asks nothing.** ⌘Q and a vault
  switch settle the vault's kept copies (at most 4 s) and close without a
  prompt once every dirty tab is kept; a quit adds no line, as on `main`,
  and a switch speaks the opened vault's line as today.
- **A close that cannot keep says why, then asks as today.** It posts
  `UnsavedNotesNotKept` (High) with core's reason, then presents today's
  prompt. An uninstalled store (XCTest, previews) keeps today's prompt
  silently.
- **Close Vault still asks.** Its Discard All, and the fallback prompt's,
  waits for the store's discard before anything is reverted; a discard or a
  retirement the store has not confirmed opens the discard-pending alert,
  whose message is `UnsavedNotesNotDiscarded` and whose three buttons are
  core's labels (Try again, Close and keep the copies, Cancel). Nothing else
  is posted for it. Close and keep the copies reverts nothing and speaks
  `VaultClosed`, as a plain close does, so `VaultClosed` gains that site.
- **The restore speaks once, after the opening line.** `UnsavedNotesRestored`
  and each non-`Restore` notice follow `VaultOpened` from one seam
  (`AppState.announceVaultOpened`), which both opening sites call, so the
  `VaultOpened` Mac site moves there.

## Landed-unindexed toggle amendment (plan 47 CB-14, #1660, #1395, CD8, 2026-11-18)

A task toggle whose bytes landed but whose index commit failed
(`VaultError::SavedButUnindexed`) is a commit, and says so. Core's
`TaskToggledUnindexed { completed, detail }` (Medium) renders the toggle's
own sentence, then the save twin's clause: "Task completed. Saved, but not
indexed yet: database is locked. It will appear after the next scan." The
reason is the innermost error's own message: the sentence drops the Display
wrappers core puts in front of an inner error ("database error: ",
"sqlite error: ", "io error: "). Every other reader of the detail keeps it
verbatim, `vault_error_detail` included. That clause, there and in
`CreatePublishedUnindexed`, closes a reason that has no terminal
punctuation once before "It will appear …" (#1395). Every other toggle
failure still speaks `TaskToggleFailed`.

The Windows host speaks it on every route that publishes, after the
reconcile sentence, not before it:

- **The Tasks panel, and the Tasks Review through an open tab.** The tab
  sets its status to the new sentence and says nothing. The completion
  repairs the index, reconciles every tab on the note ("Task toggled on
  disk, but the editor no longer matches it. Reopen the note before
  editing.", High, one line per tab, unchanged), and then speaks the new
  sentence. A tab renamed or moved while the write ran is no longer at the
  path the completion reconciles, so it reconciles itself first.
- **The editor's Activate at Cursor and the reading view.** No completion
  follows. The tab reconciles itself through the same
  `ReconcileAfterExternalTaskWrite`, and other tabs on the note mirror its
  stale state silently. Then it speaks the new sentence. This route had no
  reconcile before.
- **A Tasks panel or Tasks Review tab closed, or moved to another note,
  while the write ran.** The completion reconciles the note's other tabs
  at the path the toggle wrote, and then speaks the new sentence.
- **The Tasks Review with no tab.** `PublishDirectToggle` runs, in order:
  - the failure sentence (`TaskToggleFailed`, for every other failure);
  - the index repair, when the disk moved or its hash is unknown;
  - when the disk moved, the reconcile through `DiskWriteLanded` of a tab
    that opened on the note while the write ran (High, one line per tab);
  - the new sentence (this failure only);
  - the rows' reload, only when the repair succeeded.

  When the read-back cannot be read, the hash the landed write names
  stands in, so the disk counts as moved and that tab is still marked.
  With no such tab the new sentence is spoken alone.

A failure that is not `SavedButUnindexed`, but whose read-back shows the
write landed anyway, now reconciles on every route. On the editor's
Activate at Cursor and the reading view, and for a tab renamed or moved
while the write of a Tasks panel toggle ran (or of a Tasks Review toggle
made through an open tab), the tab says the toggle failed
(`TaskToggleFailed`, High), then reconciles itself, and its peers mirror
its stale state. That is the rule the completion follows for the tabs at
the path it wrote. Before this, those tabs stayed clean over the changed
disk. Under NVDA the reconcile line (High) cuts the failure sentence
(High), as it does on `main`'s Tasks panel route, and the reader hears
that the toggle is on disk and to reopen the note. That is accepted: only
a failure raised after core's write reaches it.

A toggle that succeeds, whose tab was renamed or moved before it
published, reconciles the same way, without the failure sentence. Before
this, it said the editor changed and left its tabs clean over the changed
disk.

Three residuals are accepted:

- On the Tasks Review with no tab, a tab that opens on the note while the
  write runs and is then renamed before the toggle publishes is reconciled
  by the old path and missed. It takes two races at once.
- A rename between core's write and the read-back leaves the read-back
  unreadable. For a failure that is not `SavedButUnindexed` the outcome is
  then unknown, as on `main`: no tab is reconciled, and the routes that
  repair the index still do.
- On the Tasks panel, or the Tasks Review through an open tab, the tab
  that sent the toggle is closed, or navigates to another note, while the
  write runs, and the note is renamed before the publication. A split tab
  now at the new path is missed: the completion reconciles by the old
  path only, so that tab stays clean over the changed disk and no
  reconcile line is spoken for it. Its save and its next toggle are still
  refused, because core's compare-and-swap check fails. The gap is in
  what the reader is told only, and before CB-14 it was the same.

**The order departs from CD8's wording.** CD8 says the reconcile sentence
"still follows". Under NVDA a High notification cancels speech raised just
before it. Measured on `main` and on prototypes (NVDA 2026.3.1, the
playback levels of the output device):

- The new sentence followed by the High reconcile is silent on the panel
  route, as `main`'s failure sentence is today.
- The reconcile first (High), then the new sentence (Medium), plays both in
  full on the editor, panel and review routes. With the note in two split
  tabs, one reconcile line is heard, then the new sentence.

The lead ruled for that order (2026-11-18): it gives CD8's intent, both
sentences heard, without editing the reconcile code CD8 left alone. Facts:

- `TasksPanelTests`: `ATabToggleSpeaksCoresEvents`,
  `TheNotesTabsAreReconciledBeforeTheLandedSentenceOnThePanelRoute` and
  `AClosedTabsLandedUnindexedToggleSaysItLandedAfterThePeersReconcile`.
- `SaveChainAdmissionTests`:
  `TheEditorsLandedUnindexedToggleReconcilesTheNotesTabsThenSaysItLanded`,
  `APanelToggleWhoseNoteIsRenamedBeforeItPublishesStillReconcilesTheRenamedTab`,
  `ATablessReviewToggleThatLandedReconcilesATabThatOpenedBeforeItSaysItLanded`
  and
  `ATablessReviewToggleThatLandedReconcilesATabThatOpenedWhenItsReadBackFails`.
- `ReadingViewTests.ATaskCheckboxThatLandedUnindexedSaysItLanded`.
- `TasksReviewTests.AReviewToggleSpeaksCoresEvents`.
- For a failure that is not `SavedButUnindexed` but landed:
  `SaveChainAdmissionTests.ATaskToggleWhoseWorkerThrowsEndsAndFreesTheNotesChain`
  (`afterTheWrite: true`) and
  `SaveChainAdmissionTests.APanelToggleThatFailsAfterItsWriteStillReconcilesATabRenamedBeforeItPublishes`.
- For a toggle that succeeds:
  `SaveChainAdmissionTests.APanelToggleThatSucceedsStillReconcilesATabRenamedBeforeItPublishes`.

No toggle clears the undo stack or rebaselines a tab (the owner's ruling
of 2026-11-18 on a toggle made through a tab;
`ASuccessfulToggleThroughATabStaysOnItsUndoStack`). An edit made before a
landed toggle still undoes, on the tab and on its mirrored peer
(`AnEditsUndoHistorySurvivesALandedUnindexedToggleOnTheTabAndItsPeer`).
The Mac posts `taskToggleFailed` on this error until it adopts the event
(#1954; the ledger's designation below).

## Work-still-running amendment (plan 47 CB-17b, #1866, CD11, 2026-11-21)

On Windows, Bulk Rename's Preview and the Files pane's Expand Loaded
Folders stay available while the work their press started runs, so the
keys stay on them. A press made while that work is
still running starts nothing and speaks one sentence (the owner's answer
to CD11: stay, and speak on a press; wording approved 2026-11-21). Core's
`WorkStillRunning { work }` (High, the arm of `PaletteCommandUnavailable`)
renders it, and `RunningWork` names the work:

| `RunningWork` | Sentence |
|---|---|
| `BulkRenamePreview` | "The preview is still running." |
| `BulkRenameApply` | "The rename is still running." |
| `ExpandLoadedFolders` | "Folders are still expanding." |

Windows posts it from Bulk Rename's Preview, while a preview or an apply
runs (Enter in the sheet's fields reaches the same press), and from Expand
Loaded Folders, while its run goes on; the palette's and the menu's rows of
that command are the same press. The Mac's adoption is owed on #1954, with
a VoiceOver pass; until then its bulk rename sheet turns Preview and Apply
off while a rename is in flight, and its Expand Loaded Folders starts over
on a second press (the ledger's Mac designation below).

## Import events amendment (plan 47 CB-16, #1830, CD10, 2026-11-16)

The owner's answer to CD10 (2026-11-16): the import's sentences are core
events, not the host's; the cancel is spoken at once. Its wording,
"Cancelling import…", is the owner's answer of 2026-11-24.

- `ImportFinished { copied_files, copied_folders, moved_items,
  reconciled_items, destination, cancelled, not_imported, warnings,
  stopped_at_entry_limit }` (Medium) is the import's summary, for both
  hosts' importers: below 1,000 it renders each host's sentence as it was,
  and every count takes core's grouping ("1,032").
- `ImportCancelling` (High) is "Cancelling import…", the line
  `import_status_line(ImportPhase::Cancelling)` gives the status bar. It
  answers a press at once, at the tier of `WorkStillRunning`, and so cuts
  the focus line the press moved: at Medium the NVDA spot heard it about
  11 s after a press of the status bar's Cancel, queued behind the status
  bar's own focus line and its help text (the lead's ruling, 2026-11-25).

On Windows a press of Cancel import, from any route, says `ImportCancelling`
at once and turns Cancel import off; the summary follows when the import
settles, with what was copied and "Import cancelled; completed copies
remain." when the copy was cut short. A cancel that lands after the copy
ended reports the full copy. An import that ends while the keys are on a
Cancel that goes off with it says the summary before the keys move, as the
trash does: a focus change inside the window drops only NVDA's stale focus
speech, never a notification, so the summary is heard at once and the focus
line of where the keys land follows it (said after the move, the NVDA spot
heard it 11.4 s late, behind the status bar's own focus line). A vault
close that stops an import says its own refusal line instead of
`ImportCancelling`, and the summary still follows; a session shutdown says
nothing. Escape during the pick, the one press that reaches an import not
yet copying, cancels it without `ImportCancelling`; a pick that still
chooses sources says the summary. The Mac's adoption of both
events and of `import_status_line` is owed on #1954, with a VoiceOver pass;
until then `importBatchAnnouncement` composes its summary and a cancel
speaks nothing at the press (the ledger's Mac designations below).

<!-- a11y-trigger-ledger:start -->

## Whole-corpus trigger ledger (D-7)

Generated by `scripts/a11y_trigger_ledger.py`. `@N` identifies each construction
of that key inside the member; no sites are elided. C# sites bind to the
generated event type. Swift sites use the recorded #1108 lexical boundary.
The unit-observed column proves dispatcher arguments for each corpus event;
it does not claim that every listed user trigger or AT listening route was run.
Canvas and Graph retain their separate structural-key and journey censuses.

| Key | Role | Mac site(s) | Windows site(s) | Windows fact(s) | Observed by | Designation |
|---|---|---|---|---|---|---|
| `AccentChosen` | posted | — | `SettingsSheetViewModel.cs#SettingsSheetViewModel.SelectedAccent@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | Mac recorded: DS-11: the accent setting is Windows only; the Mac has no accent setting. [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) |
| `AddPropertySheetShown` | posted | `AddPropertySheet.swift#body@1` | `Panels/AddPropertyViewModel.cs#AddPropertyViewModel.SheetShown@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `BaseQueryPreviewFailed` | posted | `Bases/BaseQueryBuilderModel.swift#accessibilityEvent@1` | `Bases/BaseQueryBuilderViewModel.cs#BaseQueryBuilderViewModel.AnnouncePreview@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `BaseQueryPreviewIdle` | posted | `Bases/BaseQueryBuilderModel.swift#accessibilityEvent@1` | `Bases/BaseQueryBuilderViewModel.cs#BaseQueryBuilderViewModel.AnnouncePreview@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `BaseQueryPreviewLoading` | posted | `Bases/BaseQueryBuilderModel.swift#accessibilityEvent@1` | `Bases/BaseQueryBuilderViewModel.cs#BaseQueryBuilderViewModel.AnnouncePreview@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `BaseQueryPreviewReady` | posted | `Bases/BaseQueryBuilderModel.swift#accessibilityEvent@1` | `Bases/BaseQueryBuilderViewModel.cs#BaseQueryBuilderViewModel.ReadyEvent@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `BaseQuickFilterResult` | posted | `Bases/BaseDocument.swift#quickFilterResultEvent@1`; `Bases/BaseDocument.swift#quickFilterResultEvent@2`; `Bases/BaseEmbedDocument.swift#quickFilterResultEvent@1`; `Bases/BaseEmbedDocument.swift#quickFilterResultEvent@2` | `Bases/BaseDocumentViewModel.cs#BaseDocumentViewModel.ExecuteBody@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `BaseRefreshed` | posted | `Bases/AppState+Bases.swift#basesRefresh@1` | `Bases/BaseDocumentViewModel.cs#BaseDocumentViewModel.AnnounceRefreshed@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `BaseResultsPopover` | posted | `Bases/AppState+Bases.swift#basesResultsPopover@1` | `Bases/BaseDocumentViewModel.cs#BaseDocumentViewModel.ResultsPopoverEvent@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `BaseRowReorderAtBoundary` | posted | `Bases/BaseQueryBuilderSheet.swift#perform@1` | — | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | Windows recorded: D-18: expression-first builder has no structured condition-row move actions. [25_bases_grid_contracts](../../docs/plans/25_bases_grid_contracts.md) |
| `BaseRowReorderMoved` | posted | `Bases/BaseQueryBuilderSheet.swift#perform@1` | — | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | Windows recorded: D-18: expression-first builder has no structured condition-row move actions. [25_bases_grid_contracts](../../docs/plans/25_bases_grid_contracts.md) |
| `BaseRowReorderRefused` | posted | `Bases/BaseQueryBuilderSheet.swift#perform@1` | — | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | Windows recorded: D-18: expression-first builder has no structured condition-row move actions. [25_bases_grid_contracts](../../docs/plans/25_bases_grid_contracts.md) |
| `BaseSortSavedToView` | posted | `Bases/BaseDocument.swift#saveSortToView@1` | `Bases/BaseDocumentViewModel.cs#BaseDocumentViewModel.SaveSortToView@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `BaseSortedByColumn` | posted | `Bases/BaseDocument.swift#sortFocusedColumn@1` | `Bases/BaseDocumentViewModel.cs#BaseDocumentViewModel.SortBody@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `BaseViewMode` | posted | `Bases/AppState+Bases.swift#setActiveBaseRendererOverride@1` | `WorkspaceViewModel.Bases.cs#WorkspaceViewModel.BasesViewAsListCommand@1`; `WorkspaceViewModel.Bases.cs#WorkspaceViewModel.BasesViewAsTableCommand@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `BaseViewSwitcher` | posted | `Bases/AppState+Bases.swift#basesOpenViewSwitcher@1` | `WorkspaceViewModel.Bases.cs#WorkspaceViewModel.BasesViewSwitcherCommand@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `BaseWhereAmI` | posted | `Bases/BaseDocument.swift#whereAmIEvent@1` | `Bases/BaseDocumentViewModel.cs#BaseDocumentViewModel.WhereAmIEvent@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `BasesBacklinksFor` | posted | `Bases/AppState+Bases.swift#basesShowBacklinks@1` | `WorkspaceViewModel.Bases.cs#WorkspaceViewModel.BasesShowBacklinksCommand@1`; `WorkspaceViewModel.Bases.cs#WorkspaceViewModel.InstallBaseDocumentSeams@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `BasesBuilderSaved` | posted | `Bases/AppState+Bases.swift#basesBuilderSaveToView@1` | `Bases/BaseQueryBuilderViewModel.cs#BaseQueryBuilderViewModel.SaveToView@1`; `Bases/BaseQueryBuilderViewModel.cs#BaseQueryBuilderViewModel.SaveToView@2` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `BasesCellCleared` | posted | `Bases/AppState+Bases.swift#basesApplyProperty@1` | `WorkspaceViewModel.Bases.cs#WorkspaceViewModel.AnnounceBasesCellOutcome@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `BasesCellEditCanceled` | posted | `Bases/BaseContainerView.swift#resultGrid@1` | `Bases/BaseSurfaceView.cs#BaseSurfaceView.CommitCellEdit@1`; `Bases/BaseSurfaceView.cs#BaseSurfaceView.RenderGrid@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `BasesCellEditFailed` | posted | `Bases/AppState+Bases.swift#basesApplyProperty@1` | `WorkspaceViewModel.Bases.cs#WorkspaceViewModel.BasesCellWriteAdmitted@1`; `WorkspaceViewModel.Bases.cs#WorkspaceViewModel.BasesCellWriteAdmitted@2`; `WorkspaceViewModel.Bases.cs#WorkspaceViewModel.BasesTablessWriteBody@1`; `WorkspaceViewModel.Bases.cs#WorkspaceViewModel.EndCellWriteIfTheWorkerFaults@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `BasesCellMustBeBoolean` | posted | `Bases/BaseCellEditPolicy.swift#propertyValue@1` | `Bases/BaseCellEditPolicy.cs#BaseCellEditPolicy.PropertyValueFor@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `BasesCellMustBeDate` | posted | `Bases/BaseCellEditPolicy.swift#propertyValue@1` | `Bases/BaseCellEditPolicy.cs#BaseCellEditPolicy.PropertyValueFor@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `BasesCellMustBeFiniteDecimal` | posted | `Bases/BaseCellEditPolicy.swift#propertyValue@1` | `Bases/BaseCellEditPolicy.cs#BaseCellEditPolicy.PropertyValueFor@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `BasesCellMustBeFiniteNumber` | posted | `Bases/BaseCellEditPolicy.swift#propertyValue@1` | `Bases/BaseCellEditPolicy.cs#BaseCellEditPolicy.PropertyValueFor@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `BasesCellMustBeWholeNumber` | posted | `Bases/BaseCellEditPolicy.swift#propertyValue@1` | `Bases/BaseCellEditPolicy.cs#BaseCellEditPolicy.PropertyValueFor@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `BasesCellReadOnly` | posted | `Bases/BaseCellEditPolicy.swift#readOnlyEvent@1` | `Bases/BaseCellEditPolicy.cs#BaseCellEditPolicy.ReadOnlyEvent@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `BasesCellRowNoLongerMatches` | posted | `Bases/AppState+Bases.swift#basesApplyProperty@1` | `WorkspaceViewModel.Bases.cs#WorkspaceViewModel.AnnounceBasesCellOutcome@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `BasesCellSaved` | posted | `Bases/AppState+Bases.swift#basesApplyProperty@1` | `WorkspaceViewModel.Bases.cs#WorkspaceViewModel.AnnounceBasesCellOutcome@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `BasesDashboardDeleteFailed` | posted | `Bases/AppState+Bases.swift#deleteDashboard@1` | `WorkspaceViewModel.Bases.cs#WorkspaceViewModel.DeleteDashboard@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `BasesDashboardDeleted` | posted | `Bases/AppState+Bases.swift#deleteDashboard@1` | `WorkspaceViewModel.Bases.cs#WorkspaceViewModel.DeleteDashboard@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `BasesDashboardEditFailed` | posted | `Bases/AppState+Bases.swift#dashboardForEditing@1` | `WorkspaceViewModel.Bases.cs#WorkspaceViewModel.OpenDashboardEditor@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `BasesDashboardLoadFailed` | posted | — | `Bases/DashboardViewModel.cs#DashboardViewModel.LoadBody@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | Mac recorded: D-12 owner-approved Windows announcement of the published failed dashboard section. Mac DashboardDocument.load retains its failed state and the pre-dock BasesDashboardMissing check. [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) |
| `BasesDashboardMissing` | posted | `Bases/AppState+Bases.swift#dockDashboardToSidebar@1` | — | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | Windows recorded: Owner approved D-12 (2026-09-19): Windows retains its failed dashboard section and posts BasesDashboardLoadFailed from the current load publication. Mac checks the registry before docking and posts BasesDashboardMissing. [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) |
| `BasesDashboardNameNeeded` | posted | `Bases/AppState+Bases.swift#saveDashboard@1`; `Bases/AppState+Bases.swift#updateDashboard@1` | `WorkspaceViewModel.Bases.cs#WorkspaceViewModel.SaveDashboardEditor@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `BasesDashboardSaveFailed` | posted | `Bases/AppState+Bases.swift#saveDashboard@1` | `WorkspaceViewModel.Bases.cs#WorkspaceViewModel.SaveDashboardEditor@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `BasesDashboardSaved` | posted | `Bases/AppState+Bases.swift#saveDashboard@1` | `WorkspaceViewModel.Bases.cs#WorkspaceViewModel.SaveDashboardEditor@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `BasesDashboardSectionRemoveFailed` | posted | `Bases/AppState+Bases.swift#removeMissingDashboardSection@1` | — | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | Windows recorded: D-19: missing sections are repaired through the dashboard editor, not Mac inline remove/replace actions. [25_bases_grid_contracts](../../docs/plans/25_bases_grid_contracts.md) |
| `BasesDashboardSectionReplaceFailed` | posted | `Bases/AppState+Bases.swift#replaceMissingDashboardSection@1` | — | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | Windows recorded: D-19: missing sections are repaired through the dashboard editor, not Mac inline remove/replace actions. [25_bases_grid_contracts](../../docs/plans/25_bases_grid_contracts.md) |
| `BasesDashboardSectionStale` | posted | `Bases/AppState+Bases.swift#removeMissingDashboardSection@1`; `Bases/AppState+Bases.swift#replaceMissingDashboardSection@1` | `WorkspaceViewModel.Bases.cs#WorkspaceViewModel.SaveDashboardEditor@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `BasesDashboardUpdateFailed` | posted | `Bases/AppState+Bases.swift#updateDashboard@1` | `WorkspaceViewModel.Bases.cs#WorkspaceViewModel.SaveDashboardEditor@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `BasesDashboardUpdated` | posted | `Bases/AppState+Bases.swift#updateDashboard@1` | `WorkspaceViewModel.Bases.cs#WorkspaceViewModel.SaveDashboardEditor@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `BasesDataviewConversionSaveFailed` | posted | `Bases/BaseEmbedView.swift#convertDataview@1` | — | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | Windows recorded: D-20: query fences remain readable source; there is no inline Dataview conversion trigger. [25_bases_grid_contracts](../../docs/plans/25_bases_grid_contracts.md) |
| `BasesDataviewConverted` | posted | `Bases/BaseEmbedView.swift#convertDataview@1` | — | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | Windows recorded: D-20: query fences remain readable source; there is no inline Dataview conversion trigger. [25_bases_grid_contracts](../../docs/plans/25_bases_grid_contracts.md) |
| `BasesDockUpdatedForNote` | posted | `Bases/AppState+Bases.swift#refreshBasesDockTarget@1` | `WorkspaceViewModel.Bases.cs#WorkspaceViewModel.BasesDockFollowBody@1`; `WorkspaceViewModel.Bases.cs#WorkspaceViewModel.SetBasesDockTarget@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `BasesEditingFilters` | posted | `Bases/AppState+Bases.swift#basesEditViewFilters@1` | `WorkspaceViewModel.Bases.cs#WorkspaceViewModel.EditViewFilters@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `BasesFiltersOpenFailed` | posted | `Bases/AppState+Bases.swift#basesEditViewFilters@1` | `WorkspaceViewModel.Bases.cs#WorkspaceViewModel.BasesNewQueryCommand@1`; `WorkspaceViewModel.Bases.cs#WorkspaceViewModel.EditViewFilters@1`; `WorkspaceViewModel.Bases.cs#WorkspaceViewModel.EditViewFilters@2` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `BasesLinkCopied` | posted | `Bases/AppState+Bases.swift#basesCopyLink@1` | `WorkspaceViewModel.Bases.cs#WorkspaceViewModel.BasesCopyLinkCommand@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `BasesNewQueryBuilder` | posted | `Bases/AppState+Bases.swift#basesNewQuery@1` | `WorkspaceViewModel.Bases.cs#WorkspaceViewModel.BasesNewQueryCommand@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `BasesNoEditableProperty` | posted | `Bases/AppState+Bases.swift#basesEditSelectedProperty@1` | `Bases/BaseSurfaceView.cs#BaseSurfaceView.OnEditSelectedPropertyRequested@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `BasesPathOutsideVault` | posted | `Bases/AppState+Bases.swift#exportSavedQueryUsingSavePanel@1` | `WorkspaceViewModel.Bases.cs#WorkspaceViewModel.ExportSavedQueryAsBase@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `BasesPreviewFailed` | posted | `Bases/AppState+Bases.swift#basesBuilderPublishPreviewFailure@1` | — | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | Windows recorded: The builder preview publishes BaseQueryPreviewFailed through BaseQueryBuilderViewModel.PreviewAnnouncement; the Mac AppState failure envelope additionally uses BasesPreviewFailed. Retain the existing single Windows outcome. [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) |
| `BasesQueriesRefreshFailed` | posted | `Bases/AppState+Bases.swift#refreshBaseQueries@1` | `WorkspaceViewModel.Bases.cs#WorkspaceViewModel.RefreshBaseQueriesBody@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `BasesQuickFilterChoiceCanceled` | posted | `Bases/AppState+Bases.swift#baseExportQuickFilterChoice@1` | `WorkspaceViewModel.Bases.cs#WorkspaceViewModel.BasesResolveExportScope@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `BasesRefreshUpdated` | posted | `Bases/AppState+Bases.swift#appendMembershipChange@1` | `WorkspaceViewModel.Bases.cs#WorkspaceViewModel.OnBaseMembershipChanged@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `BasesRowSelectionNeeded` | posted | `Bases/AppState+Bases.swift#basesCopySelectedLink@1`; `Bases/AppState+Bases.swift#basesEditSelectedProperty@1`; `Bases/AppState+Bases.swift#basesOpenSelectedRow@1`; `Bases/AppState+Bases.swift#basesShowSelectedBacklinks@1` | `Bases/BaseSurfaceView.cs#BaseSurfaceView.OnEditSelectedPropertyRequested@1`; `WorkspaceViewModel.Bases.cs#WorkspaceViewModel.BasesRowCommand@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `BasesSavedQueryCreateFailed` | posted | `Bases/AppState+Bases.swift#basesBuilderSaveAsSavedQuery@1` | `Bases/BaseQueryBuilderViewModel.cs#BaseQueryBuilderViewModel.SaveAsSavedQuery@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `BasesSavedQueryCreated` | posted | `Bases/AppState+Bases.swift#basesBuilderSaveAsSavedQuery@1` | `Bases/BaseQueryBuilderViewModel.cs#BaseQueryBuilderViewModel.SaveAsSavedQuery@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `BasesSavedQueryDeleteFailed` | posted | `Bases/AppState+Bases.swift#deleteSavedQuery@1` | `WorkspaceViewModel.Bases.cs#WorkspaceViewModel.DeleteSavedQuery@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `BasesSavedQueryDeleted` | posted | `Bases/AppState+Bases.swift#deleteSavedQuery@1` | `WorkspaceViewModel.Bases.cs#WorkspaceViewModel.DeleteSavedQuery@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `BasesSavedQueryEditFailed` | posted | `Bases/AppState+Bases.swift#editSavedQueryInBuilder@1` | `WorkspaceViewModel.Bases.cs#WorkspaceViewModel.EditSavedQueryInBuilder@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `BasesSavedQueryEditing` | posted | `Bases/AppState+Bases.swift#editSavedQueryInBuilder@1` | `WorkspaceViewModel.Bases.cs#WorkspaceViewModel.EditSavedQueryInBuilder@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `BasesSavedQueryExportFailed` | posted | `Bases/AppState+Bases.swift#exportSavedQuery@1` | `WorkspaceViewModel.Bases.cs#WorkspaceViewModel.ExportSavedQueryAsBase@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `BasesSavedQueryExportPathNeeded` | posted | `Bases/AppState+Bases.swift#exportSavedQuery@1` | `WorkspaceViewModel.Bases.cs#WorkspaceViewModel.ExportSavedQueryAsBase@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `BasesSavedQueryExported` | posted | `Bases/AppState+Bases.swift#exportSavedQuery@1` | `WorkspaceViewModel.Bases.cs#WorkspaceViewModel.ExportSavedQueryAsBase@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `BasesSavedQueryMissing` | posted | `Bases/AppState+Bases.swift#dockSavedQueryToSidebar@1`; `Bases/AppState+Bases.swift#exportSavedQueryUsingSavePanel@1`; `Bases/AppState+Bases.swift#runSavedQuery@1` | `WorkspaceViewModel.Bases.cs#WorkspaceViewModel.RunSavedQuery@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `BasesSavedQueryNameNeeded` | posted | `Bases/AppState+Bases.swift#basesBuilderSaveAsSavedQuery@1` | `Bases/BaseQueryBuilderViewModel.cs#BaseQueryBuilderViewModel.SaveAsSavedQuery@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `BasesSavedQueryReferenceMissing` | posted | `Bases/AppState+Bases.swift#openBaseEmbedDestination@1` | — | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | Windows recorded: D-17: anchored Base embeds remain unresolved cards; Windows does not open the Mac saved-query reference route from a card. [25_bases_grid_contracts](../../docs/plans/25_bases_grid_contracts.md) |
| `BasesSavedQueryRenameFailed` | posted | `Bases/AppState+Bases.swift#renameSavedQuery@1` | `WorkspaceViewModel.Bases.cs#WorkspaceViewModel.RenameSavedQuery@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `BasesSavedQueryRenameNameNeeded` | posted | `Bases/AppState+Bases.swift#renameSavedQuery@1` | `WorkspaceViewModel.Bases.cs#WorkspaceViewModel.RenameSavedQuery@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `BasesSavedQueryRenamed` | posted | `Bases/AppState+Bases.swift#renameSavedQuery@1` | `WorkspaceViewModel.Bases.cs#WorkspaceViewModel.RenameSavedQuery@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `BasesSavedQueryUpdateFailed` | posted | `Bases/AppState+Bases.swift#basesBuilderUpdateSavedQuery@1`; `Bases/AppState+Bases.swift#basesBuilderUpdateSavedQuery@2` | `Bases/BaseQueryBuilderViewModel.cs#BaseQueryBuilderViewModel.UpdateSavedQuery@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `BasesSavedQueryUpdated` | posted | `Bases/AppState+Bases.swift#basesBuilderUpdateSavedQuery@1` | `Bases/BaseQueryBuilderViewModel.cs#BaseQueryBuilderViewModel.UpdateSavedQuery@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `BasesSortSaveFailed` | posted | `Bases/AppState+Bases.swift#basesSaveSortToView@1` | `Bases/BaseDocumentViewModel.cs#BaseDocumentViewModel.SaveSortToView@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `BasesViewCopiedAsMarkdown` | posted | `Bases/AppState+Bases.swift#basesCopyViewAsMarkdown@1` | `WorkspaceViewModel.Bases.cs#WorkspaceViewModel.BasesCopyMarkdownCommand@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `BasesViewCopyFailed` | posted | `Bases/AppState+Bases.swift#basesCopyViewAsMarkdown@1` | `WorkspaceViewModel.Bases.cs#WorkspaceViewModel.BasesCopyMarkdownCommand@1`; `WorkspaceViewModel.Bases.cs#WorkspaceViewModel.BasesCopyMarkdownCommand@2`; `WorkspaceViewModel.Bases.cs#WorkspaceViewModel.BasesCopyMarkdownCommand@3` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `BasesViewCopyNoActiveBase` | posted | `Bases/AppState+Bases.swift#basesCopyViewAsMarkdown@1` | — | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | Windows recorded: The Windows copy command is disabled without an active executable Base; Mac also has a defensive no-active-base invocation outcome. [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) |
| `BasesViewExportFailed` | posted | `Bases/AppState+Bases.swift#basesExportToSavePanel@1`; `Bases/AppState+Bases.swift#basesExportToSavePanel@2` | `WorkspaceViewModel.Bases.cs#WorkspaceViewModel.BasesDeliverExport@1`; `WorkspaceViewModel.Bases.cs#WorkspaceViewModel.BasesDeliverExport@2`; `WorkspaceViewModel.Bases.cs#WorkspaceViewModel.BasesDeliverExport@3`; `WorkspaceViewModel.Bases.cs#WorkspaceViewModel.DeliverBasesExportIntoTheVault@1`; `WorkspaceViewModel.Bases.cs#WorkspaceViewModel.DeliverBasesExportIntoTheVault@2`; `WorkspaceViewModel.Bases.cs#WorkspaceViewModel.DeliverBasesExportIntoTheVault@3` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `BasesViewExported` | posted | `Bases/AppState+Bases.swift#basesExportToSavePanel@1` | `WorkspaceViewModel.Bases.cs#WorkspaceViewModel.BasesDeliverExport@1`; `WorkspaceViewModel.Bases.cs#WorkspaceViewModel.DeliverBasesExportIntoTheVault@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `BasesViewSaveFailed` | posted | `Bases/AppState+Bases.swift#basesBuilderSaveToView@1` | `Bases/BaseDocumentViewModel.cs#BaseDocumentViewModel.ApplyBuilderEdits@1`; `Bases/BaseDocumentViewModel.cs#BaseDocumentViewModel.ApplyBuilderEdits@2`; `Bases/BaseDocumentViewModel.cs#BaseDocumentViewModel.ApplyBuilderEdits@3`; `Bases/BaseQueryBuilderViewModel.cs#BaseQueryBuilderViewModel.RefuseSaveToView@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `BasesViewSelected` | posted | `Bases/AppState+Bases.swift#basesSelectNextView@1`; `Bases/AppState+Bases.swift#basesSelectPreviousView@1` | `Bases/BaseDocumentViewModel.cs#BaseDocumentViewModel.AnnounceViewSelected@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `BatchCheckStarted` | posted | `AppState.swift#beginSidebarActionValidation@1` | — | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | Windows recorded: Mac has an asynchronous sidebar action-validation admission phase. Windows materialized checkbox selection publishes ItemsSelected/SelectionCleared and has no matching validation-start phase. [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) |
| `BulkRenameSheetShown` | posted | `BulkRenameSheet.swift#body@1` | `Panels/BulkRenameViewModel.cs#BulkRenameViewModel.SheetShown@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `Canvas` | family-ref | [Canvas ledger](34_canvas_contracts.md) | [Canvas ledger](34_canvas_contracts.md) | `Censuses/CanvasTriggerParityCensus.cs#TheLedgerHasARowForEveryStructuralKeyAndNoOther` | Existing family ledger | Folded by reference; no duplicate family rows |
| `CitationDetailsShown` | posted | — | `Panels/CitationDetailsViewModel.cs#CitationDetailsViewModel.FromEntry@1`; `Panels/CitationDetailsViewModel.cs#CitationDetailsViewModel.FromRendered@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | Mac recorded: W7-7 (#1251): the Windows citation details sheet opens on Close, where its name is not read, so it announces what it expanded. Mac's CitationPopover carries that summary as its accessibility label and moves VoiceOver focus to the title on appear; Mac constructs no such event in this wave and its owner decides. Windows evidence is hosted (`OpeningCitationDetailsAnnouncesTheExpandedCitation`) and end to end: `CitationSurfaces_GridsSheetsAndChords_AreClean` hears core's rendering through PR 1's desktop listener (#1244) exactly once when Enter on the resolved citation's row opens the sheet, kind Other, ImportantMostRecent, with the shared activity ID (D-1), besides the sheet's placement and focus. [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) |
| `CitationDetailsUnresolved` | posted | — | `Panels/CitationDetailsViewModel.cs#CitationDetailsViewModel.FromRendered@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | Mac recorded: W7-7 (#1251): the Windows citation details sheet opens on Close, where its name is not read, so a key no bibliography holds announces as unresolved, in mac CitationPopover's own label sentence moved into core. Mac carries that sentence as the popover's accessibility label and moves VoiceOver focus to the unresolved notice on appear; Mac constructs no such event in this wave and its owner decides. Windows evidence is hosted (`OpeningCitationDetailsAnnouncesTheExpandedCitation`) and end to end: `CitationSurfaces_GridsSheetsAndChords_AreClean` opens the unresolved key's details (its Ctrl+J miss leg) and hears core's rendering through PR 1's desktop listener (#1244) exactly once, kind Other, ImportantMostRecent, with the shared activity ID (D-1), besides the sheet's name, which is the same rendering. [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) |
| `CitationInsertUnavailable` | posted | `BibliographyPanel.swift#entryRow@1` | `WorkspaceViewModel.Citations.cs#WorkspaceViewModel.AnnounceInsertCitationUnavailable@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `CitationNotLoaded` | posted | `AppState+EditorActivation.swift#openEditorCitation@1`; `Reading/ReadingLinkRouter.swift#live@1` | `EditorInteractions.cs#EditorInteractionCoordinator.ShowCitation@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `CitationPopoverShown` | posted | — | `EditorInteractions.cs#EditorInteractionCoordinator.PresentCitation@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | Mac recorded: W7-7 (#1251): a screen reader does not read a pane's name when focus lands inside it, so the Windows citation popover announces its outcome on activation. Mac's CitationPopover carries the same summary as its accessibility label and moves VoiceOver focus to the title or unresolved notice on appear; Mac constructs no such event in this wave and its owner decides. Windows evidence is hosted (`ActivatingACitationAnnouncesCoresSentenceAndNamesThePopoverWithIt`, `HoveringACitationShowsThePopoverWithoutAnnouncing`) and end to end: `FluentShell_UiaPatternsKeyboardFocusAndAxe_AreClean` registers PR 1's desktop listener (#1244) around Ctrl+Enter and hears core's rendering exactly once, kind Other, ImportantMostRecent, with the shared activity ID (D-1), besides asserting the popover's name (the same rendering) and focus. [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) |
| `CitationStyleChanged` | posted | `AppState.swift#switchActiveStyle@1` | — | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | Windows recorded: The bibliography settings/style picker is deferred to W8-1; citation contract D-2 records the absent settings pane. [23_citation_surfaces_contracts](../../docs/plans/23_citation_surfaces_contracts.md) |
| `CitationSummaryShown` | posted | — | `Panels/CitationSummaryViewModel.cs#CitationSummaryViewModel.SheetShown@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | Mac recorded: W7-7 (#1251): the Windows summary sheet opens on its Walk/Done button, where its name is not read, so it announces its counts. Mac's CitationSummarySheet carries the summary in its accessibility label so VoiceOver reads it on appear; Mac constructs no such event in this wave and its owner decides. Windows evidence is hosted (`OpeningTheSummaryAnnouncesItsCounts`) and end to end: `CitationSurfaces_GridsSheetsAndChords_AreClean` hears core's rendering through PR 1's desktop listener (#1244) exactly once when Ctrl+Shift+J opens the sheet, kind Other, ImportantMostRecent, with the shared activity ID (D-1), besides the sheet's appearance and axe scan. [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) |
| `CitationWalkThrough` | posted | `CitationSummarySheet.swift#body@1` | `Panels/CitationSummaryViewModel.cs#CitationSummaryViewModel.WalkThrough@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `CitationsCount` | posted | `CitationsPanel.swift#announceIfNeeded@1` | `Panels/CitationsPanelViewModel.cs#CitationsPanelViewModel.Publish@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `CodeCopied` | posted | `CodeBlockView.swift#copyCode@1` | `Reading/ReadingContentViewModel.cs#ReadingContentViewModel.CopyCode@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `CodePreambleVerbosity` | posted | `AppState.swift#codePrefs@1` | `EditorInteractions.cs#EditorPreferencesViewModel.EditorPreferencesViewModel@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `CommandPaletteNeedsVault` | posted | `AppState.swift#requestCommandPalette@1` | `CommandPaletteViewModel.cs#CommandPaletteViewModel.Open@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `CreatePublishedUnindexed` | posted | `AppState+CreateReporting.swift#publishedUnindexedCaveat@1` | `CreateOutcomes.cs#CreateOutcomes.PublishedUnindexedEvent@1`; `WorkspaceViewModel.Bases.cs#WorkspaceViewModel.PublishBasesExport@1`; `WorkspaceViewModel.cs#WorkspaceTabViewModel.WriteForSave@1`; `WorkspaceViewModel.cs#WorkspaceTabViewModel.WriteForSave@2`; `WorkspaceViewModel.cs#WorkspaceViewModel.LandedCaveat@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `DataviewConversionFailed` | posted | `Bases/BaseEmbedView.swift#convertDataview@1` | — | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | Windows recorded: D-20: query fences remain readable source; there is no inline Dataview conversion trigger. [25_bases_grid_contracts](../../docs/plans/25_bases_grid_contracts.md) |
| `DiagramSourceSpoken` | posted | — | `Reading/ReadingSurface.cs#ReadingSurface.AnnounceDiagramSource@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | Mac recorded: Plan 47 CB-20b (CD12(d), the twin of #1591): the Windows reading view's Ctrl+Shift+Enter speaks a diagram's source on request, at the caret or on a focused diagram, since Tab and focus speak its description, and line reading reads its source only where it is shown as text. Mac offers the source on request as "Source" in VoiceOver's More Content menu (MermaidView.swift), which VoiceOver reads itself; no Mac construction site. [39_at_navigation_contracts](../../docs/plans/39_at_navigation_contracts.md) |
| `DuplicateFilesOnly` | posted | `AppState.swift#duplicateSelectedCommand@1` | `FilesSidebarViewModel.FileManagement.cs#FilesSidebarViewModel.DuplicateSelected@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `EditorPaneFocused` | posted | `AppState.swift#announcePaneFocus@1` | `WorkspaceViewModel.Layout.cs#WorkspaceViewModel.AnnounceActivePane@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `EditorTextSize` | posted | `AppState.swift#setEditorTextScale@1` | — | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | Windows recorded: Windows editor preferences use absolute WPF font points (EditorPreferencesViewModel.FontSize); Mac uses percentage scale. Keep the existing points announcement in the explicit preference residue register. [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) |
| `EmbedPreviewShown` | posted | — | `EditorInteractions.cs#EditorInteractionCoordinator.PublishEmbedPreview@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | Mac recorded: W7-7 (#1251): the Windows embed preview opens on Close, where its name is not read, so it announces the landed result: the event carries what the embed resolved to, `ResolvedEmbed` (note, section, block, image, base), and core words the card title (`resolved_embed_title`, #1278), which the Windows popover reuses for its visible header and UIA Name and the reading view for its card headers, the `.base` summary card included. An image carries `{ target_path, alt }`, not the filed `{ descriptor }`: the path and alt are the semantic data, and the descriptor the title shows (the trimmed alt, else the file name) is core's rendering of them. Mac removed its own preview-opened announcement (audit #211) because VoiceOver reads the popover's accessibility label; Mac constructs no such event in this wave and its owner decides. Mac's card LABELS diverged too, until #1286: `EmbedView` (and `BaseEmbedDocument` for a base) composes them in Swift instead of calling `resolved_embed_title`, so a mac-only difference is observable (core bounds a heading or alt over 4 096 characters; Swift does not) and no test ties the Swift note, section and block labels to core's words — accepted as AR-23 (contract 40), mac follow-up #1286; closed on mac by #1286 (plan 43 PR 8): the labels are core's `resolved_embed_title` (a `.base` card adds a host-built view suffix); the query-block base cards remain host-composed (#1388). Windows evidence is hosted (`AResolvedEmbedAnnouncesItsPreviewWhenTheResultLands`, every resolved kind, and the `EmbedPreviewTitleCensus` provenance facts) and end to end: `FluentShell_UiaPatternsKeyboardFocusAndAxe_AreClean` registers PR 1's desktop listener (#1244) around Ctrl+E and hears core's rendering exactly once, kind Other, ImportantMostRecent, with the shared activity ID (D-1), besides asserting the preview's name, focus and second-line read. The title's provenance has two witnesses: `EmbedTitleRealizedSurfaceTests` (primary) realizes the popover, the embeds leaf and the reading card inside the real MainWindow — its live resource instances and ancestors — in every theme, a corrupt image's warning and nested section, block and image cards included, and reads what a reader gets against core's rendering computed at test time; `EmbedPreviewTitleCensus` names a host composition at its sink from the source. A route a static reading cannot enumerate — a name or header rewritten outside the renderer, a style, template or DataTemplate applied from code or by a key it cannot resolve, a template inside the Expander's own template — is the census's accepted residue, covered by the runtime witness (beside AR-23); what the witness itself cannot see, a rewrite deferred to focus, idle or a later event among it, is owner-accepted as AR-28, AR-29 and AR-53 (contract 40). [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) |
| `EmbedPreviewUnavailable` | posted | — | `EditorInteractions.cs#EditorInteractionCoordinator.PresentUnavailableEmbed@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | Mac recorded: W7-7 (#1251): the Windows embed preview opens on Close, where its name is not read, so it announces an unresolved result, handing core the resolver's semantic reason to word. Mac removed its own preview-opened announcement (audit #211) because VoiceOver reads the popover's accessibility label; Mac constructs no such event in this wave and its owner decides. Current Windows evidence is hosted (`AnUnresolvedEmbedIsWordedByCoreOnEverySurface`, `EveryUnavailableReasonIsOneCoreRenderingOnEverySurface`, `TheUnavailableSurfacesConsumeTheRenderedCoreEvent`); no journey opens an unavailable preview, so its delivery is witnessed by those hosted facts alone. [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) |
| `ExternalLinkFailed` | posted | `AppState.swift#openLink@1` | `EditorInteractions.cs#EditorInteractionCoordinator.FollowLink@1`; `Panels/RightPanePanelsViewModel.cs#RightPanePanelsViewModel.OpenExternal@1`; `Reading/ReadingActivation.cs#ReadingActivation.Activate@1`; `WorkspaceViewModel.Citations.cs#WorkspaceViewModel.OpenCitationLink@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `ExternalLinkOpened` | posted | `AppState.swift#openLink@1` | `EditorInteractions.cs#EditorInteractionCoordinator.FollowLink@1`; `Panels/RightPanePanelsViewModel.cs#RightPanePanelsViewModel.OpenExternal@1`; `Reading/ReadingActivation.cs#ReadingActivation.Activate@1`; `WorkspaceViewModel.Citations.cs#WorkspaceViewModel.OpenCitationLink@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `ExternalLinkUnsupported` | posted | `AppState.swift#openLink@1` | `EditorInteractions.cs#EditorInteractionCoordinator.FollowLink@1`; `Panels/RightPanePanelsViewModel.cs#RightPanePanelsViewModel.OpenExternal@1`; `WorkspaceViewModel.Citations.cs#WorkspaceViewModel.OpenCitationLink@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `FileListCount` | posted | `FileTreeSidebar.swift#body@1` | `FilesSidebarViewModel.Filter.cs#FilesSidebarViewModel.ApplyFilterOutcome@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `FileReopenFailed` | posted | — | `WorkspaceViewModel.Layout.cs#WorkspaceViewModel.ReopenFileAnnouncement@1`; `WorkspaceViewModel.Layout.cs#WorkspaceViewModel.ReopenFileAnnouncement@2`; `WorkspaceViewModel.cs#WorkspaceTabViewModel.Load@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | Mac recorded: D-11 owner-approved Windows failed-load notification while retaining the recovery tab. Mac refuses missing paths with ReopenTargetMissing and retains its existing open-error handling. [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) |
| `FilesRegionFocused` | posted | `AppState.swift#focusPane@1` | `WorkspaceViewModel.Layout.cs#WorkspaceViewModel.AnnounceShellRegion@1`; `WorkspaceViewModel.Layout.cs#WorkspaceViewModel.FocusDirectionalPane@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `FilesSidebarHidden` | posted | — | `WorkspaceViewModel.SidebarWidths.cs#WorkspaceViewModel.IsFilesSidebarVisible@1`; `WorkspaceViewModel.SidebarWidths.cs#WorkspaceViewModel.StepFilesSidebar@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | Mac recorded: DS-7: the Files sidebar's toggle is Windows only; the Mac's sidebar has no such state, and AppState.toggleRightPane is only its right pane. [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) |
| `FilesSidebarShown` | posted | — | `WorkspaceViewModel.SidebarWidths.cs#WorkspaceViewModel.IsFilesSidebarVisible@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | Mac recorded: DS-7: the Files sidebar's toggle is Windows only; the Mac's sidebar has no such state, and AppState.toggleRightPane is only its right pane. [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) |
| `Graph` | family-ref | [Graph ledger](35_graph_contracts.md) | [Graph ledger](35_graph_contracts.md) | `Censuses/GraphTriggerParityCensus.cs#TheLedgerHasARowForEveryStructuralKeyWithItsRoleAndNoOther` | Existing family ledger | Folded by reference; no duplicate family rows |
| `GraphOpensSinglePane` | posted | `AppState.swift#splitActivePane@1` | `WorkspaceViewModel.Layout.cs#WorkspaceViewModel.AddSplitWithItem@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `GridCellMoved` | posted | `AccessibleDataGrid.swift#cellMoveEvent@1`; `AccessibleDataGrid.swift#cellMoveEvent@2` | `Grids/AccessibleDataGrid.cs#AccessibleDataGrid.OnCurrentCellChanged@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `GridGroup` | label | `AccessibleDataGrid.swift#accessibilityLabel@1` | `Grids/AccessibleDataGrid.cs#AccessibleDataGrid.ComposeGroupHeading@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `GridRowMoved` | posted | `AccessibleDataGrid.swift#rowMoveEvent@1` | `Grids/AccessibleDataGrid.cs#AccessibleDataGrid.OnCurrentCellChanged@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `GridSorted` | posted | `AccessibleDataGrid.swift#applySort@1`; `Graph/AppState+GraphTable.swift#announceGraphTableSortAdoption@1` | `Graph/GraphTableView.cs#GraphTableView.OnPublicationInstalled@1`; `Grids/AccessibleDataGrid.cs#AccessibleDataGrid.ApplySort@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `HeadingNotFound` | posted | `Canvas/AppState+CanvasExtras.swift#canvasOpenFileAtHeading@1`; `NoteEditorView.swift#scrollToHeadingAnchor@1` | `WorkspaceViewModel.cs#WorkspaceTabViewModel.PublishAnchorNavigation@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `HeadingScrollFailed` | posted | `NoteEditorView.swift#scrollToHeadingAnchor@1` | — | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | Windows recorded: Mac updateNSView can fail an AppKit scroll request after locating a heading. Windows uses core offsets and the editor navigation request, with HeadingNotFound at failed resolution; it has no AppKit scroll-failure stage. [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) |
| `HelpFailed` | posted | `AppState.swift#openHelp@1` | — | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | Windows recorded: Help delivery remains assigned to W8-6 (#756); no Windows help-opening trigger is claimed. [parity_matrix](../../docs/plans/18_windows_port/parity_matrix.md) |
| `HelpOpened` | posted | `AppState.swift#openHelp@1` | — | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | Windows recorded: Help delivery remains assigned to W8-6 (#756); no Windows help-opening trigger is claimed. [parity_matrix](../../docs/plans/18_windows_port/parity_matrix.md) |
| `HistoryPanelShown` | posted | `AppState+History.swift#showHistoryPanel@1` | `WorkspaceViewModel.History.cs#WorkspaceViewModel.ShowHistoryPanel@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `HostComposed` | posted | `AddPropertySheet.swift#commit@1`; `AppState+History.swift#handleVaultEvent@1`; `AppState.swift#announceSidebarWriteDiscardedForReplacedVault@1`; `AppState.swift#announceSyncFindingsIfNeeded@1`; `AppState.swift#announceTemplate@1`; `AppState.swift#bindSidebarFilterModel@1`; `AppState.swift#dispatchSidebarNavigationAction@1`; `AppState.swift#dispatchSidebarNavigationAction@2`; `AppState.swift#dispatchSidebarNavigationAction@3`; `AppState.swift#handleCommit@1`; `AppState.swift#handleCommit@2`; `AppState.swift#handleCommit@3`; `AppState.swift#invokeSidebarKeyboardAction@1`; `AppState.swift#invokeSidebarKeyboardAction@2`; `AppState.swift#jumpToBibliographyFromExpandedCitation@1`; `AppState.swift#mutationAnnouncementEvent@1`; `AppState.swift#performPropertyEdit@1`; `AppState.swift#postSidebarOrganizationAnnouncement@1`; `AppState.swift#reconcileSidebarOrganizationFromDisk@1`; `AppState.swift#rejectOpenSelectionConfirmation@1`; `AppState.swift#retrySidebarVaultPreferences@1`; `AppState.swift#setViewMode@1`; `AppState.swift#splitActivePane@1`; `AppState.swift#surfaceSidebarActionBackgroundFailure@1`; `FileTreeSidebar.swift#announceFocusedFileSelection@1`; `NoteEditorView.swift#performKeyEquivalent@1`; `Sidebar/FilenameAdvisory.swift#body@1` | `EditorInteractions.cs#EditorInteractionCoordinator.AnnounceReloadBeforeInteraction@1`; `EditorInteractions.cs#EditorInteractionCoordinator.AnnounceSaveBeforeInteraction@1`; `EditorInteractions.cs#EditorInteractionCoordinator.EnsureArtifactCacheReady@1`; `EditorInteractions.cs#EditorInteractionCoordinator.EnsureCitationCacheReady@1`; `EditorInteractions.cs#EditorInteractionCoordinator.EnsureMathRangesReady@1`; `EditorInteractions.cs#EditorInteractionCoordinator.PublishArtifactCache@1`; `EditorInteractions.cs#EditorInteractionCoordinator.PublishCitationCache@1`; `EditorInteractions.cs#EditorInteractionCoordinator.PublishMathRefreshFailure@1`; `EditorInteractions.cs#EditorPreferencesViewModel.EditorPreferencesViewModel@1`; `EditorInteractions.cs#EditorPreferencesViewModel.EditorPreferencesViewModel@2`; `EditorInteractions.cs#EditorPreferencesViewModel.EditorPreferencesViewModel@3`; `EditorInteractions.cs#EditorPreferencesViewModel.EditorPreferencesViewModel@4`; `EditorInteractions.cs#EditorPreferencesViewModel.FontSize@1`; `FileManagement/MoveToPickerViewModel.cs#MoveToPickerViewModel.RebuildRows@1`; `FilesSidebarViewModel.FileManagement.cs#FilesSidebarViewModel.AnnounceUndoResidue@1`; `FilesSidebarViewModel.FileManagement.cs#FilesSidebarViewModel.ConsumeStructuralReport@1`; `FilesSidebarViewModel.FileManagement.cs#FilesSidebarViewModel.OpenMoveTo@1`; `FilesSidebarViewModel.FileManagement.cs#FilesSidebarViewModel.ReportMutationResult@1`; `FilesSidebarViewModel.MoveToLoading.cs#FilesSidebarViewModel.LoadMoveToFoldersAsync@1`; `FilesSidebarViewModel.MoveToLoading.cs#FilesSidebarViewModel.LoadMoveToFoldersAsync@2`; `FilesSidebarViewModel.WriteJournal.cs#FilesSidebarViewModel.AnnounceWriteJournalNotice@1`; `FilesSidebarViewModel.cs#FilesSidebarViewModel.AnnounceSort@1`; `FilesSidebarViewModel.cs#FilesSidebarViewModel.PublishTagEdit@1`; `FilesSidebarViewModel.cs#FilesSidebarViewModel.ReportFailure@1`; `FilesSidebarViewModel.cs#FilesSidebarViewModel.ReportResult@1`; `FindInNoteViewModel.cs#FindInNoteViewModel.Speak@1`; `MainWindow.Citations.cs#MainWindow.TryClearTheWayForCitationSummary@1`; `MainWindow.MoveTo.cs#MainWindow.TryClearTheWayForMoveTo@1`; `MainWindow.Properties.cs#MainWindow.TryClearTheWayForBulkRename@1`; `MainWindow.Templates.cs#MainWindow.TryClearTheWayForTemplates@1`; `MainWindow.xaml.cs#MainWindow.AnnounceNoPaneInDirection@1`; `Panels/AddPropertyViewModel.cs#AddPropertyViewModel.Add@1`; `Panels/BulkRenameViewModel.cs#BulkRenameViewModel.AnnounceDirtyDrafts@1`; `Panels/TasksReviewViewModel.cs#TasksReviewViewModel.OpenRow@1`; `Panels/TasksReviewViewModel.cs#TasksReviewViewModel.OpenRow@2`; `QuickSwitcherViewModel.cs#QuickSwitcherViewModel.RankAsync@1`; `Reading/ReadingActivation.cs#ReadingActivation.Activate@1`; `Reading/ReadingContentViewModel.cs#ReadingContentViewModel.CopyCode@1`; `Reading/ReadingContentViewModel.cs#ReadingContentViewModel.FinishPublish@1`; `Reading/ReadingContentViewModel.cs#ReadingContentViewModel.PublishTerminalFailure@1`; `Reading/ReadingContentViewModel.cs#ReadingContentViewModel.ToggleTaskAt@1`; `Reading/ReadingSurface.cs#ReadingSurface.AnnounceMathBraille@1`; `Templates/TemplatePickerViewModel.cs#TemplatePickerViewModel.Load@1`; `Templates/TemplatePickerViewModel.cs#TemplatePickerViewModel.Load@2`; `VaultLifecycleViewModel.cs#VaultLifecycleViewModel.ReportTerminalStatus@1`; `VaultLifecycleViewModel.cs#VaultLifecycleViewModel.RestateOpeningStatus@1`; `WorkspaceTabViewModel.Properties.cs#WorkspaceTabViewModel.MarkPropertyStale@1`; `WorkspaceViewModel.Citations.cs#WorkspaceViewModel.JumpToBibliography@1`; `WorkspaceViewModel.History.cs#WorkspaceViewModel.AnnounceHistoryCompactionFailure@1`; `WorkspaceViewModel.History.cs#WorkspaceViewModel.AnnounceRestoreNeedsSave@1`; `WorkspaceViewModel.Layout.cs#WorkspaceViewModel.AddSplitWithItem@1`; `WorkspaceViewModel.Layout.cs#WorkspaceViewModel.AnnouncePaneResize@1`; `WorkspaceViewModel.Layout.cs#WorkspaceViewModel.FocusDirectionalPane@1`; `WorkspaceViewModel.Properties.cs#WorkspaceViewModel.AnnounceDirtyTabPropertyRefusal@1`; `WorkspaceViewModel.Properties.cs#WorkspaceViewModel.AnnounceWriteInFlightRefusal@1`; `WorkspaceViewModel.Properties.cs#WorkspaceViewModel.CommitAddProperty@1`; `WorkspaceViewModel.Properties.cs#WorkspaceViewModel.CommitAddProperty@2`; `WorkspaceViewModel.Properties.cs#WorkspaceViewModel.EnsureActiveTabProperties@1`; `WorkspaceViewModel.Properties.cs#WorkspaceViewModel.RequestPanelPropertyDelete@1`; `WorkspaceViewModel.SyncDiagnostics.cs#WorkspaceViewModel.AnnounceSyncFindingsIfNeeded@1`; `WorkspaceViewModel.Templates.cs#WorkspaceViewModel.CreateFromTemplate@1`; `WorkspaceViewModel.cs#WorkspaceTabViewModel.PublishAnchorNavigation@1`; `WorkspaceViewModel.cs#WorkspaceTabViewModel.PublishAnchorNavigation@2`; `WorkspaceViewModel.cs#WorkspaceTabViewModel.PublishTaskToggleThroughTab@1`; `WorkspaceViewModel.cs#WorkspaceTabViewModel.PublishTaskToggleThroughTab@2`; `WorkspaceViewModel.cs#WorkspaceTabViewModel.ReconcileAfterExternalTaskWrite@1`; `WorkspaceViewModel.cs#WorkspaceTabViewModel.ToggleTask@1`; `WorkspaceViewModel.cs#WorkspaceViewModel.InvalidatePath@1`; `WorkspaceViewModel.cs#WorkspaceViewModel.ScrollToPanelTaskIfCurrent@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `ImportCancelling` | posted | — | `FilesSidebarViewModel.Import.cs#FilesSidebarViewModel.RequestImportCancellation@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | Mac recorded: Plan 47 CB-16 (#1830, CD10): the Mac's adoption is owed on #1954; until then a cancel speaks nothing at the press and the strip's title says Cancelling import. [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) |
| `ImportFinished` | posted | — | `FilesSidebarViewModel.Import.cs#FilesSidebarViewModel.ReportImportFinished@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | Mac recorded: Plan 47 CB-16 (#1830, CD10): the Mac's adoption is owed on #1954; until then importBatchAnnouncement composes the summary, in the same words below 1,000. [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) |
| `InternalNavigated` | posted | `AppState.swift#navigate@1` | `Panels/RightPanePanelsViewModel.cs#RightPanePanelsViewModel.OpenBacklink@1`; `Panels/RightPanePanelsViewModel.cs#RightPanePanelsViewModel.OpenEmbedSource@1`; `Panels/RightPanePanelsViewModel.cs#RightPanePanelsViewModel.OpenOutgoingLink@1`; `WorkspaceViewModel.cs#WorkspaceViewModel.OpenEditorNavigation@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `ItemsSelected` | posted | `FileTreeSidebar.swift#applyMultiSelectClick@1`; `FileTreeSidebar.swift#handleSelectionKeyAction@1` | `FilesSidebarViewModel.cs#FilesSidebarViewModel.BatchSelectionChanged@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `LeafPanelShown` | posted | `AppState.swift#focusPane@1`; `Workspace/RightPaneView.swift#activate@1` | `WorkspaceViewModel.Layout.cs#WorkspaceViewModel.AnnounceShellRegion@1`; `WorkspaceViewModel.Layout.cs#WorkspaceViewModel.FocusDirectionalPane@1`; `WorkspaceViewModel.cs#WorkspaceViewModel.ActiveLeaf@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `LinkUnresolved` | posted | `AppState+EditorActivation.swift#followEditorLinkByTarget@1`; `AppState+EditorActivation.swift#followEditorLinkByTarget@2`; `AppState+EditorActivation.swift#followEditorLinkByTarget@3`; `AppState.swift#openLink@1`; `AppState.swift#openLink@2`; `Reading/ReadingLinkRouter.swift#live@1`; `Reading/ReadingLinkRouter.swift#live@2`; `Reading/ReadingLinkRouter.swift#live@3` | `EditorInteractions.cs#EditorInteractionCoordinator.FollowLink@1`; `EditorInteractions.cs#EditorInteractionCoordinator.FollowLink@2`; `Panels/RightPanePanelsViewModel.cs#RightPanePanelsViewModel.OpenOutgoingLink@1`; `Reading/ReadingActivation.cs#ReadingActivation.ActivateRecord@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `MathBrailleCode` | posted | `AppState.swift#announceMathPrefsDiff@1` | `EditorInteractions.cs#EditorPreferencesViewModel.EditorPreferencesViewModel@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `MathSourceSpoken` | posted | — | `Reading/ReadingSurface.cs#ReadingSurface.AnnounceMathSource@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | Mac recorded: Plan 45 XB-9 (#1591): the Windows reading view's Ctrl+Shift+Enter speaks a math block's source on request, since line reading and focus speak the MathCAT speech. Mac offers the source on request as "Source" in VoiceOver's More Content menu (MathView.swift), which VoiceOver reads itself; no Mac construction site. [39_at_navigation_contracts](../../docs/plans/39_at_navigation_contracts.md) |
| `MathSpeechStyle` | posted | `AppState.swift#announceMathPrefsDiff@1` | `EditorInteractions.cs#EditorPreferencesViewModel.EditorPreferencesViewModel@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `MathVerbosity` | posted | `AppState.swift#announceMathPrefsDiff@1` | `EditorInteractions.cs#EditorPreferencesViewModel.EditorPreferencesViewModel@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `NoEmbedAtCursor` | posted | `NoteEditorView.swift#openEmbedPreviewAtCursor@1` | `EditorInteractions.cs#EditorInteractionCoordinator.TryReplayPendingEmbedPreview@1`; `EditorInteractions.cs#EditorInteractionCoordinator.TryReplayPendingEmbedPreview@2` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `NoItemsSelected` | posted | `FileTreeSidebar.swift#applyMultiSelectClick@1`; `FileTreeSidebar.swift#handleSelectionKeyAction@1` | `FilesSidebarViewModel.cs#FilesSidebarViewModel.BatchSelectionChanged@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `NoResolvedEmbedAtCursor` | posted | `AppState.swift#requestEmbedPreview@1` | `EditorInteractions.cs#EditorInteractionCoordinator.PreviewEmbed@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `NoSplitPanesToResize` | posted | `AppState.swift#adjustFocusedPane@1` | `WorkspaceViewModel.Layout.cs#WorkspaceViewModel.ResizeActivePane@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `NoteChangedAgain` | posted | `AppState.swift#performPropertyEdit@1`; `AppState.swift#resolvePropertyEditConflictReloadFromDisk@1`; `AppState.swift#retryActivePropertyPublication@1`; `AppState.swift#useCurrentVersionForActivePropertyPublication@1` | — | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | Windows recorded: Mac body-only property reconciliation/publication recovery has no identical Windows trigger: Windows uses whole-file dirty/stale refusal, PropertyConflict and PropertiesReloaded/PropertiesReloadFailed. [22_property_panel_contracts](../../docs/plans/22_property_panel_contracts.md) |
| `NoteSaveBlocked` | posted | — | `WorkspaceViewModel.cs#WorkspaceTabViewModel.PublishSave@1`; `WorkspaceViewModel.cs#WorkspaceTabViewModel.StartSave@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | Mac recorded: D-10 owner-approved Windows inline save-failure notification. Mac retains SaveConflict with its dialog and the existing save-error UI; no change to Mac recovery behavior is claimed. [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) |
| `NoteSaveConflict` | posted | — | `WorkspaceViewModel.cs#WorkspaceTabViewModel.PublishSave@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | Mac recorded: D-10 as amended (W7-7, #1249): Windows has no resolve dialog, so a write conflict speaks mac's conflict sentence without the dialog clause. Mac keeps posting SaveConflict with its Keep mine / Reload dialog; no change to Mac recovery behavior is claimed. Current Windows evidence is hosted (`ConflictingSaveSpeaksTheConflictSentence`); no journey raises a write conflict, so its delivery is witnessed by that hosted fact alone. [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) |
| `NoteSaved` | posted | `AppState.swift#performSave@1` | `WorkspaceViewModel.cs#WorkspaceTabViewModel.PublishSave@1`; `WorkspaceViewModel.cs#WorkspaceTabViewModel.PublishSaved@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `NothingToActivateAtCursor` | posted | `AppState+EditorActivation.swift#announceNothingToActivateAtCursor@1` | `EditorInteractions.cs#EditorInteractionCoordinator.NothingToActivate@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `OpenedAtLine` | posted | `AppState.swift#openTaskRow@1`; `Bases/AppState+Bases.swift#basesOpen@1` | `Panels/TasksReviewViewModel.cs#TasksReviewViewModel.OpenRow@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `OpenedFile` | posted | `Bases/AppState+Bases.swift#basesOpen@1` | `Graph/WorkspaceViewModel.Graph.cs#WorkspaceViewModel.OpenGraphRowFromSurface@1`; `WorkspaceViewModel.Bases.cs#WorkspaceViewModel.BasesOpenRow@1`; `WorkspaceViewModel.Connections.cs#WorkspaceViewModel.OpenConnectionsRowFromSurface@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `OutlineCount` | posted | `OutlineSidebar.swift#announceIfNeeded@1` | `Panels/RightPanePanelsViewModel.cs#RightPanePanelsViewModel.PublishOutline@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `PaletteChoiceFilterCount` | posted | — | `CommandPaletteViewModel.cs#CommandPaletteViewModel.Publish@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | Mac recorded: DS-10: Switch Theme… is Windows only; the Mac has no palette level of choices and no theme setting. [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) |
| `PaletteChoiceSelected` | posted | — | `CommandPaletteViewModel.cs#CommandPaletteViewModel.SetSelection@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | Mac recorded: DS-10: Switch Theme… is Windows only; the Mac has no palette level of choices and no theme setting. [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) |
| `PaletteChoicesOpened` | posted | — | `CommandPaletteViewModel.cs#CommandPaletteViewModel.EnterChoices@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | Mac recorded: DS-10: Switch Theme… is Windows only; the Mac has no palette level of choices and no theme setting. [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) |
| `PaletteCommandFailed` | posted | `CommandPaletteModel.swift#failureAnnouncement@1`; `CommandPaletteModel.swift#failureAnnouncement@2` | `CommandPaletteViewModel.cs#CommandPaletteViewModel.Invoke@1`; `CommandPaletteViewModel.cs#CommandPaletteViewModel.Invoke@2` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `PaletteCommandNotFound` | posted | `CommandPaletteModel.swift#failureAnnouncement@1` | `CommandPaletteViewModel.cs#CommandPaletteViewModel.Invoke@1`; `FailureDetail.cs#FailureDetail.Of@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `PaletteCommandSelected` | posted | `CommandPaletteView.swift#body@1`; `CommandPaletteView.swift#selectionAnnouncement@1` | `CommandPaletteViewModel.cs#CommandPaletteViewModel.BackOrDismiss@1`; `CommandPaletteViewModel.cs#CommandPaletteViewModel.SetSelection@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `PaletteCommandUnavailable` | posted | `CommandPaletteModel.swift#failureAnnouncement@1`; `CommandPaletteView.swift#invoke@1` | `CommandPaletteViewModel.cs#CommandPaletteViewModel.Invoke@1`; `CommandPaletteViewModel.cs#CommandPaletteViewModel.Invoke@2`; `FilesSidebarViewModel.cs#FilesSidebarViewModel.RefuseWhileTheKeysRowIsGone@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `PaletteFilterCount` | posted | `CommandPaletteModel.swift#handleQueryChange@1` | `CommandPaletteViewModel.cs#CommandPaletteViewModel.Publish@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `PaneResized` | posted | `AppState.swift#adjustFocusedPane@1` | `WorkspaceViewModel.Layout.cs#WorkspaceViewModel.ResizeActivePane@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `PrintDialogOpened` | posted | `AppState+Print.swift#printCurrentNote@1` | — | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | Windows recorded: W3 printing waiver: Windows has no print command or dialog; no corresponding announcement trigger. [parity_matrix](../../docs/plans/18_windows_port/parity_matrix.md) |
| `PrintNeedsNote` | posted | `AppState+Print.swift#printCurrentNote@1` | — | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | Windows recorded: W3 printing waiver: Windows has no print command or dialog; no corresponding announcement trigger. [parity_matrix](../../docs/plans/18_windows_port/parity_matrix.md) |
| `PropertiesReloadFailed` | posted | `AppState.swift#resolvePropertyEditConflictReloadFromDisk@1` | `Panels/NotePropertiesViewModel.cs#NotePropertiesViewModel.PublishProperties@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `PropertiesReloaded` | posted | `AppState.swift#retryActivePropertyPublication@1` | `Panels/NotePropertiesViewModel.cs#NotePropertiesViewModel.PublishProperties@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `PropertiesReloadedBodyChanged` | posted | `AppState.swift#resolvePropertyEditConflictReloadFromDisk@1` | — | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | Windows recorded: Mac body-only property reconciliation/publication recovery has no identical Windows trigger: Windows uses whole-file dirty/stale refusal, PropertyConflict and PropertiesReloaded/PropertiesReloadFailed. [22_property_panel_contracts](../../docs/plans/22_property_panel_contracts.md) |
| `PropertiesSourceRejected` | posted | `AppState.swift#performPropertyEdit@1` | — | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | Windows recorded: YAML source mode is explicitly deferred; the Windows property header has no source-mode commit/discard trigger. [22_property_panel_contracts](../../docs/plans/22_property_panel_contracts.md) |
| `PropertiesUpdated` | posted | `AppState.swift#performPropertyEdit@1` | — | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | Windows recorded: Windows successful property writes post PropertyChanged with the committed key (WorkspaceViewModel.Properties AddWriteCompletion/CommitPanelProperty); generic Mac PropertiesUpdated is the same completion family. [22_property_panel_contracts](../../docs/plans/22_property_panel_contracts.md) |
| `PropertyChanged` | posted | `AppState.swift#performPropertyEdit@1` | `WorkspaceViewModel.Properties.cs#WorkspaceViewModel.AddWriteCompletion@1`; `WorkspaceViewModel.Properties.cs#WorkspaceViewModel.PropertyWriteCompletion@1`; `WorkspaceViewModel.Properties.cs#WorkspaceViewModel.PublishALandedPropertyWrite@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `PropertyEditConflict` | posted | `AppState.swift#performPropertyEdit@1` | `WorkspaceViewModel.Bases.cs#WorkspaceViewModel.BasesApplyPropertyEdit@1`; `WorkspaceViewModel.Bases.cs#WorkspaceViewModel.BasesCellWriteAdmitted@1`; `WorkspaceViewModel.Bases.cs#WorkspaceViewModel.BasesCellWriteAdmitted@2`; `WorkspaceViewModel.Properties.cs#WorkspaceViewModel.AddWriteCompletion@1`; `WorkspaceViewModel.Properties.cs#WorkspaceViewModel.AnnounceAddConflict@1`; `WorkspaceViewModel.Properties.cs#WorkspaceViewModel.AnnouncePropertyConflict@1`; `WorkspaceViewModel.Properties.cs#WorkspaceViewModel.PropertyWriteCompletion@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `PropertyEditFailed` | posted | `AppState.swift#performPropertyEdit@1` | `WorkspaceViewModel.Properties.cs#WorkspaceViewModel.AddAdmitted@1`; `WorkspaceViewModel.Properties.cs#WorkspaceViewModel.AddWriteCompletion@1`; `WorkspaceViewModel.Properties.cs#WorkspaceViewModel.PropertyWriteCompletion@1`; `WorkspaceViewModel.Properties.cs#WorkspaceViewModel.RowWriteAfterHeaderWait@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `PropertyLoadCurrentFailed` | posted | `AppState.swift#useCurrentVersionForActivePropertyPublication@1` | — | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | Windows recorded: The retained-update recovery suite is explicitly deferred; Windows uses the PropertiesReloadFailed containment state. [22_property_panel_contracts](../../docs/plans/22_property_panel_contracts.md) |
| `PropertyRecoveryUnverified` | posted | `AppState.swift#announceInactivePropertyPublicationRecovery@1` | — | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | Windows recorded: The retained-update recovery suite is explicitly deferred; Windows uses the PropertiesReloadFailed containment state. [22_property_panel_contracts](../../docs/plans/22_property_panel_contracts.md) |
| `PropertyReloadStillFailed` | posted | `AppState.swift#retryActivePropertyPublication@1` | — | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | Windows recorded: The retained-update recovery suite is explicitly deferred; Windows uses the PropertiesReloadFailed containment state. [22_property_panel_contracts](../../docs/plans/22_property_panel_contracts.md) |
| `PropertyRetainedCopied` | posted | `AppState.swift#copyActivePropertyPublicationRecovery@1` | — | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | Windows recorded: The retained-update recovery suite is explicitly deferred; Windows uses the PropertiesReloadFailed containment state. [22_property_panel_contracts](../../docs/plans/22_property_panel_contracts.md) |
| `PropertyRetainedDiscarded` | posted | `AppState.swift#useCurrentVersionForActivePropertyPublication@1` | — | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | Windows recorded: The retained-update recovery suite is explicitly deferred; Windows uses the PropertiesReloadFailed containment state. [22_property_panel_contracts](../../docs/plans/22_property_panel_contracts.md) |
| `PropertyRetainedReapplyFailed` | posted | `AppState.swift#reapplyActivePropertyPublication@1` | — | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | Windows recorded: The retained-update recovery suite is explicitly deferred; Windows uses the PropertiesReloadFailed containment state. [22_property_panel_contracts](../../docs/plans/22_property_panel_contracts.md) |
| `QuickSwitcherCount` | posted | — | `QuickSwitcherViewModel.cs#QuickSwitcherViewModel.ApplyRanked@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | Mac recorded: Mac constructs SwitcherRecentCount, SwitcherNoMatches and SwitcherMatchCount in QuickSwitcherModel.publishAnnouncement; Windows QuickSwitcherCount renders the same three state templates. [w1_spec](../../docs/plans/18_windows_port/specs/w1_spec.md) |
| `ReadingCalloutToggled` | posted | — | `Reading/ReadingContentViewModel.cs#ReadingContentViewModel.ToggleCallout@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | Mac recorded: Plan 47 CB-26 (#1775, CD17, the owner's answer 5): the Windows reading view folds a callout marked + or - with Enter or Space on its title line, a click on its arrow, or its element's Expand, Collapse and Invoke, and says "Collapsed." or "Expanded.", since the keys stay on the text and a reader hears nothing of the fold otherwise. The Mac shows a callout's title on a quote row and folds nothing until plan 43 adopts the callout (#1954); no Mac construction site. [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) |
| `ReadingNavLanded` | posted | — | `Reading/ReadingNavigator.cs#ReadingNavigator.Navigate@1`; `Reading/ReadingSurface.cs#ReadingSurface.AnnounceMathSpeech@1`; `Reading/ReadingSurface.cs#ReadingSurface.TryActivateAtCaret@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | Mac recorded: G21/G23: Windows app-owned reading navigation chords provide guaranteed structural movement/landing speech. Mac uses native VoiceOver reading navigation; these Windows command triggers do not exist on Mac. [gap_analysis](../../docs/plans/18_windows_port/specs/gap_analysis.md) |
| `ReadingNavNoTarget` | posted | — | `Reading/ReadingNavigator.cs#ReadingNavigator.NoTargetEvent@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | Mac recorded: G21/G23: Windows app-owned reading navigation chords provide guaranteed structural movement/landing speech. Mac uses native VoiceOver reading navigation; these Windows command triggers do not exist on Mac. [gap_analysis](../../docs/plans/18_windows_port/specs/gap_analysis.md) |
| `RecentSearchFocused` | posted | — | `Search/SearchOverlayViewModel.cs#SearchOverlayViewModel.NotifyRecentRowFocused@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | Mac recorded: #1412: on Mac, keyboard focus moves onto the recent-search row and VoiceOver reads the row's own label (Recent search: {query}) on every move; posting RecentSearchFocused as well spoke the row twice or cut the read short (VoiceOver pass 2026-10-16). [29_search_overlay_contracts](../../docs/plans/29_search_overlay_contracts.md) |
| `RemovedRecentVault` | posted | `WelcomeView.swift#body@1` | `VaultLifecycleViewModel.cs#VaultLifecycleViewModel.RemoveRecentVault@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `RenameFailed` | posted | `AppState.swift#performRename@1` | `Panels/BulkRenameViewModel.cs#BulkRenameViewModel.PublishFailure@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `RenameReloadFailed` | posted | `AppState.swift#performRename@1` | `WorkspaceViewModel.Properties.cs#WorkspaceViewModel.ReconcileTabsAfterBulkRename@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `RenameSummary` | posted | `AppState.swift#renameSummaryEvent@1` | `Panels/BulkRenameViewModel.cs#BulkRenameViewModel.PublishApply@1`; `Panels/BulkRenameViewModel.cs#BulkRenameViewModel.PublishPreview@1`; `WorkspaceViewModel.Properties.cs#WorkspaceViewModel.FinishBulkRenameApply@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `ReopenTargetMissing` | posted | `AppState.swift#reopenClosedTab@1` | `WorkspaceViewModel.Layout.cs#WorkspaceViewModel.ReopenFileAnnouncement@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `ReopenedFile` | posted | `AppState.swift#reopenClosedTab@1` | `WorkspaceViewModel.Layout.cs#WorkspaceViewModel.ReopenFileAnnouncement@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `ReopenedGraph` | posted | `AppState.swift#reopenClosedTab@1` | `WorkspaceViewModel.Layout.cs#WorkspaceViewModel.ReopenClosedTab@1`; `WorkspaceViewModel.Layout.cs#WorkspaceViewModel.ReopenClosedTab@2` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `ReopenedNamed` | posted | `AppState.swift#reopenClosedTab@1`; `AppState.swift#reopenClosedTab@2` | `WorkspaceViewModel.Layout.cs#WorkspaceViewModel.ReopenClosedTab@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `RestoredFile` | posted | `AppState+History.swift#requestRecoverDeleted@1` | `WorkspaceViewModel.History.cs#WorkspaceViewModel.FinishRecover@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `RestoredFileAs` | posted | `AppState+History.swift#commitRestoreAs@1` | `WorkspaceViewModel.History.cs#WorkspaceViewModel.CommitRestoreAsDeleted@1`; `WorkspaceViewModel.History.cs#WorkspaceViewModel.CommitRestoreAsVersion@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `RestoredNoteChangedOnDisk` | posted | `AppState+HotExit.swift#restoreNotice@1` | `WorkspaceViewModel.HotExit.cs#WorkspaceViewModel.LandHotExitEntry@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `RestoredNoteExistsOnDisk` | posted | `AppState+HotExit.swift#restoreNotice@1` | `WorkspaceViewModel.HotExit.cs#WorkspaceViewModel.LandHotExitEntry@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `RestoredNoteMissingOnDisk` | posted | `AppState+HotExit.swift#restoreNotice@1` | `WorkspaceViewModel.HotExit.cs#WorkspaceViewModel.LandHotExitEntry@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `RestoredNoteRecovered` | posted | `AppState+HotExit.swift#restoreNotice@1` | `WorkspaceViewModel.HotExit.cs#WorkspaceViewModel.LandHotExitEntry@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `RestoredVersionFrom` | posted | `AppState+History.swift#performRestore@1` | `WorkspaceViewModel.History.cs#WorkspaceViewModel.FinishRestore@1`; `WorkspaceViewModel.History.cs#WorkspaceViewModel.FinishRestore@2` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `RightPaneHidden` | posted | `AppState.swift#toggleRightPane@1` | `WorkspaceViewModel.cs#WorkspaceViewModel.IsRightPaneVisible@1`; `WorkspaceViewModel.cs#WorkspaceViewModel.StepRightPane@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `RightPaneShown` | posted | `AppState.swift#toggleRightPane@1` | `WorkspaceViewModel.cs#WorkspaceViewModel.IsRightPaneVisible@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `RowSelected` | posted | `QuickSwitcherView.swift#body@1` | `FileManagement/MoveToPickerViewModel.cs#MoveToPickerViewModel.SelectedRow@1`; `FilesSidebarViewModel.cs#FilesSidebarViewModel.SaySelectionAndOpen@1`; `QuickSwitcherViewModel.cs#QuickSwitcherViewModel.SelectedRow@1`; `Search/SearchOverlayViewModel.cs#SearchOverlayViewModel.SelectedIndex@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `SaveConflict` | posted | `AppState.swift#performSave@1` | — | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | Windows recorded: Owner approved D-10 (2026-09-19): Windows retains the unsaved buffer and inline status and posts from the save boundary; a write conflict posts NoteSaveConflict (D-10 as amended by W7-7, #1249), mac's sentence without its dialog clause. Mac SaveConflict refers to its overwrite/reload dialog, which Windows does not have. [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) |
| `ScrolledToHeading` | posted | `NoteEditorView.swift#scrollToHeadingAnchor@1` | `WorkspaceViewModel.cs#WorkspaceTabViewModel.PublishAnchorNavigation@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `ScrolledToLine` | posted | `AppState.swift#openTaskRow@1` | `Panels/TasksReviewViewModel.cs#TasksReviewViewModel.OpenRow@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `SearchFailed` | posted | `AppState.swift#runSearch@1` | `Search/SearchOverlayViewModel.cs#SearchOverlayViewModel.PublishError@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `SearchNeedsVault` | posted | `AppState.swift#requestSearchOverlay@1` | `Search/SearchOverlayViewModel.cs#SearchOverlayViewModel.Open@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `SearchResultOpened` | posted | `AppState.swift#openSearchResult@1` | `VaultLifecycleViewModel.cs#VaultLifecycleViewModel.Search_OpenRequested@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `SearchResultsSummary` | posted | `AppState.swift#runSearch@1` | `Search/SearchOverlayViewModel.cs#SearchOverlayViewModel.PublishResults@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `SelectionCopied` | posted | `AppState.swift#completeSidebarCopy@1` | `FilesSidebarViewModel.FileManagement.cs#FilesSidebarViewModel.CopyPathSelected@1`; `FilesSidebarViewModel.cs#FilesSidebarViewModel.CopyWikilink@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `SettingsSheetShown` | posted | — | `VaultLifecycleViewModel.Settings.cs#VaultLifecycleViewModel.OpenSettings@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | Mac recorded: DS-10: on the Mac, Settings is a window of its own, whose title VoiceOver reads; the Windows sheet is a pane NVDA doesn't read. [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) |
| `ShellRegionFocused` | posted | — | `WorkspaceViewModel.Layout.cs#WorkspaceViewModel.AnnounceShellRegion@1`; `WorkspaceViewModel.Layout.cs#WorkspaceViewModel.AnnounceShellRegion@2`; `WorkspaceViewModel.Layout.cs#WorkspaceViewModel.AnnounceShellRegion@3`; `WorkspaceViewModel.Layout.cs#WorkspaceViewModel.AnnounceShellRegion@4` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | Mac recorded: W7-6 (#1240): Mac has no F6 / Shift+F6 shell-region cycling and navigates panes directionally only; ShellRegionFocused is a recorded Windows-only affordance with no Mac construction site. [w7_6_f6_region_cycling_spec](../../docs/plans/18_windows_port/specs/w7_6_f6_region_cycling_spec.md) |
| `ShowingNote` | posted | `NoteContentView.swift#announceIfNeeded@1` | — | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | Windows recorded: Windows tab/pane activation posts TabFocused/EditorPaneFocused with the note title; Mac NoteContentView separately posts ShowingNote on appearance. Retain one Windows focus route. [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) |
| `SidebarFilterCleared` | posted | — | `FilesSidebarViewModel.Filter.cs#FilesSidebarViewModel.ShowAndSpeakFilterCleared@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | Mac proposed: W7-7 R-3 (#1250, codex PR 2 round 1): Windows keeps one always-visible sidebar status line, so a clear - Clear Sidebar Filter or the field emptied by the user - replaces the cleared filter's summary with this sentence and speaks it once. Mac's filter overlay, with its summary, disappears on Escape, which stays silent; no Mac construction site. [fl4_spec](../../docs/plans/15_files_sidebar/specs/fl4_spec.md) |
| `SidebarResized` | posted | — | `WorkspaceViewModel.SidebarWidths.cs#WorkspaceViewModel.StepSidebar@1`; `WorkspaceViewModel.SidebarWidths.cs#WorkspaceViewModel.StepSidebar@2` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | Mac recorded: W7-7 PR 4b (#1247, AR-38): the keyboard sidebar resize is a Windows-only affordance — Windows' splitters left the Tab order (R-5) and the Widen/Narrow Files Sidebar and Right Pane commands are the keyboard's route; mac's sidebars resize by pointer, so SidebarResized has no Mac construction site. [w7_7_nvda_matrix_remediation_spec](../../docs/plans/18_windows_port/specs/w7_7_nvda_matrix_remediation_spec.md) |
| `SidebarSettingsReloaded` | posted | `AppState.swift#retrySidebarVaultPreferences@1` | `FilesSidebarViewModel.cs#FilesSidebarViewModel.RetrySettings@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `SidebarSettingsReloadedStaleRefs` | posted | `AppState.swift#retrySidebarVaultPreferences@1` | `FilesSidebarViewModel.cs#FilesSidebarViewModel.RetrySettings@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `SidebarSettingsStillDefaults` | posted | `AppState.swift#retrySidebarVaultPreferences@1` | `FilesSidebarViewModel.cs#FilesSidebarViewModel.RetrySettings@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `SourceChangesDiscarded` | posted | `NotePropertiesHeader.swift#body@1`; `NotePropertiesHeader.swift#sourceEditor@1` | — | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | Windows recorded: YAML source mode is explicitly deferred; the Windows property header has no source-mode commit/discard trigger. [22_property_panel_contracts](../../docs/plans/22_property_panel_contracts.md) |
| `SpellCheckToggled` | posted | `AppState.swift#toggleEditorSpellCheck@1` | `EditorInteractions.cs#EditorPreferencesViewModel.EditorPreferencesViewModel@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `SwitcherMatchCount` | posted | `QuickSwitcherModel.swift#publishAnnouncement@1` | — | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | Windows recorded: QuickSwitcherCount is the Windows canonical envelope for the same recent/no-match/match states; a11y.rs renders it through the same vocabulary templates. [w1_spec](../../docs/plans/18_windows_port/specs/w1_spec.md) |
| `SwitcherNoMatches` | posted | `QuickSwitcherModel.swift#publishAnnouncement@1` | — | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | Windows recorded: QuickSwitcherCount is the Windows canonical envelope for the same recent/no-match/match states; a11y.rs renders it through the same vocabulary templates. [w1_spec](../../docs/plans/18_windows_port/specs/w1_spec.md) |
| `SwitcherRecentCount` | posted | `QuickSwitcherModel.swift#publishAnnouncement@1` | — | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | Windows recorded: QuickSwitcherCount is the Windows canonical envelope for the same recent/no-match/match states; a11y.rs renders it through the same vocabulary templates. [w1_spec](../../docs/plans/18_windows_port/specs/w1_spec.md) |
| `TabClosed` | posted | `AppState.swift#performCloseTab@1` | `WorkspaceViewModel.Layout.cs#WorkspaceViewModel.CloseTab@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `TabFocused` | posted | `AppState.swift#announceActiveTab@1` | `WorkspaceViewModel.Layout.cs#WorkspaceViewModel.Activate@1`; `WorkspaceViewModel.Layout.cs#WorkspaceViewModel.AnnounceShellRegion@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `TaskToggleConflict` | posted | `AppState.swift#performToggleCurrentTask@1` | `Panels/TasksReviewViewModel.cs#TasksReviewViewModel.PublishDirectToggle@1`; `WorkspaceViewModel.cs#WorkspaceTabViewModel.PublishTaskToggleThroughTab@1`; `WorkspaceViewModel.cs#WorkspaceTabViewModel.StartAdmittedTaskToggle@1`; `WorkspaceViewModel.cs#WorkspaceViewModel.TaskToggleCompletion@1`; `WorkspaceViewModel.cs#WorkspaceViewModel.TogglePanelTask@1`; `WorkspaceViewModel.cs#WorkspaceViewModel.TryToggleTaskInOpenTab@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `TaskToggleFailed` | posted | `AppState.swift#performToggleCurrentTask@1` | `Panels/TasksReviewViewModel.cs#TasksReviewViewModel.DirectToggleAtItsTurn@1`; `Panels/TasksReviewViewModel.cs#TasksReviewViewModel.PublishDirectToggle@1`; `WorkspaceViewModel.cs#WorkspaceTabViewModel.PublishTaskToggleThroughTab@1`; `WorkspaceViewModel.cs#WorkspaceTabViewModel.StartAdmittedTaskToggle@1`; `WorkspaceViewModel.cs#WorkspaceViewModel.TaskToggleCompletion@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `TaskToggleUnsaved` | posted | `AppState.swift#toggleCurrentTask@1`; `AppState.swift#toggleVaultTask@1` | `EditorInteractions.cs#EditorInteractionCoordinator.ActivateAt@1`; `EditorInteractions.cs#EditorInteractionCoordinator.TryToggleTaskAt@1`; `Reading/ReadingContentViewModel.cs#ReadingContentViewModel.ToggleTaskAt@1`; `WorkspaceViewModel.cs#WorkspaceTabViewModel.StartAdmittedTaskToggle@1`; `WorkspaceViewModel.cs#WorkspaceViewModel.TogglePanelTask@1`; `WorkspaceViewModel.cs#WorkspaceViewModel.TryToggleTaskInOpenTab@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `TaskToggled` | posted | `AppState.swift#performToggleCurrentTask@1` | `Panels/TasksReviewViewModel.cs#TasksReviewViewModel.PublishDirectToggle@1`; `WorkspaceViewModel.cs#WorkspaceTabViewModel.PublishTaskToggleThroughTab@1`; `WorkspaceViewModel.cs#WorkspaceViewModel.TaskToggleCompletion@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `TaskToggledUnindexed` | posted | — | `Panels/TasksReviewViewModel.cs#TasksReviewViewModel.PublishDirectToggle@1`; `WorkspaceViewModel.cs#WorkspaceTabViewModel.PublishTaskToggleThroughTab@1`; `WorkspaceViewModel.cs#WorkspaceViewModel.TaskToggleCompletion@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | Mac recorded: Plan 47 CB-14 (#1660, CD8): the Mac's adoption is owed on #1954; until then performToggleCurrentTask posts taskToggleFailed on this error with its own copy of the save sentence. [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) |
| `TasksFilterSet` | posted | `AppState.swift#applyTaskReviewFilter@1` | `Panels/TasksReviewViewModel.cs#TasksReviewViewModel.ApplyFilter@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `TasksReviewShown` | posted | `AppState.swift#openTasksReview@1` | `WorkspaceViewModel.cs#WorkspaceViewModel.OpenTasksReview@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `TemplateNoteCreated` | posted | `AppState.swift#performCreateNoteFromTemplate@1` | `WorkspaceViewModel.Templates.cs#WorkspaceViewModel.CreateFromTemplate@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `TemplatePickerOpened` | posted | `AppState.swift#startTemplateAvailabilityLoad@1` | `Templates/TemplatePickerViewModel.cs#TemplatePickerViewModel.Load@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `ThemeChosen` | posted | — | `SettingsSheetViewModel.cs#SettingsSheetViewModel.SelectedTheme@1`; `VaultLifecycleViewModel.Settings.cs#VaultLifecycleViewModel.ThemeChoices@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | Mac recorded: DS-10: Switch Theme… is Windows only; the Mac has no palette level of choices and no theme setting. [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) |
| `TreeFolderSelected` | posted | `FileTreeSidebar.swift#handleTypeSelect@1` | `FilesSidebarViewModel.cs#FilesSidebarViewModel.SaySelectionAndOpen@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `UnsavedNotesNotDiscarded` | posted | `AppState+HotExit.swift#presentHotExitDiscardPending@1` | `MainWindow.xaml.cs#MainWindow.ConfirmDiscardPending@1`; `VaultLifecycleViewModel.cs#VaultLifecycleViewModel.AskDiscardPending@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `UnsavedNotesNotKept` | posted | `AppState+HotExit.swift#admitHotExitTermination@1`; `AppState+HotExit.swift#beginHotExitSwitch@1`; `AppState+HotExit.swift#runHotExitQuit@1`; `AppState+HotExit.swift#runHotExitSwitch@1` | `VaultLifecycleViewModel.cs#VaultLifecycleViewModel.PostNotKept@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `UnsavedNotesRestored` | posted | `AppState+HotExit.swift#installHotExitRestore@1` | `WorkspaceViewModel.HotExit.cs#WorkspaceViewModel.InstallHotExit@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `VaultClosed` | posted | `AppState+HotExit.swift#hotExitCloseKeepingCopies@1`; `AppState.swift#closeVaultFromUserAction@1` | `VaultLifecycleViewModel.cs#VaultLifecycleViewModel.AnnounceTeardown@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `VaultClosedAllSaved` | posted | `AppState.swift#resolveVaultCloseSaveAll@1` | `VaultLifecycleViewModel.cs#VaultLifecycleViewModel.AnnounceTeardown@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `VaultClosedChangesDiscarded` | posted | `AppState.swift#performVaultCloseDiscardAll@1` | `VaultLifecycleViewModel.cs#VaultLifecycleViewModel.AnnounceTeardown@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `VaultOpened` | posted | `AppState+HotExit.swift#announceVaultOpened@1` | `VaultLifecycleViewModel.cs#VaultLifecycleViewModel.OpenVaultAsync@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `VaultRescanFinished` | posted | `AppState+Rescan.swift#runOneRescan@1` | `VaultLifecycleViewModel.Rescan.cs#VaultLifecycleViewModel.RunOneRescanAsync@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `VaultRescanFinishedUncounted` | posted | `AppState+Rescan.swift#runOneRescan@1` | `VaultLifecycleViewModel.Rescan.cs#VaultLifecycleViewModel.RunOneRescanAsync@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `VaultRescanIncomplete` | posted | `AppState+Rescan.swift#runOneRescan@1`; `AppState+Rescan.swift#runOneRescan@2` | `VaultLifecycleViewModel.Rescan.cs#VaultLifecycleViewModel.PostRescanIncomplete@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `VaultScanFinished` | posted | `AppState.swift#handleScanProgress@1` | `ScanAnnouncementGate.cs#ScanAnnouncementGate.Finished@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `VaultScanProgress` | posted | `AppState.swift#handleScanProgress@1` | `ScanAnnouncementGate.cs#ScanAnnouncementGate.FileIndexed@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `VaultScanStarted` | posted | `AppState.swift#handleScanProgress@1` | `ScanAnnouncementGate.cs#ScanAnnouncementGate.Started@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | — |
| `WelcomeShown` | posted | `WelcomeView.swift#body@1` | — | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | Windows recorded: The Mac sentence promises Command-O and Open Vault focus. Windows uses native welcome controls and their focus/name semantics; do not post the platform-specific Mac sentence. [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) |
| `WorkStillRunning` | posted | — | `FilesSidebarViewModel.cs#FilesSidebarViewModel.FilesSidebarViewModel@1`; `Panels/BulkRenameViewModel.cs#BulkRenameViewModel.RunPreview@1` | `Censuses/A11yCorpusCensus.cs#EveryCorpusEventRendersTheCommittedIdentityTextAndPriority` | unit-observed: `AccessibilityNotificationDispatcherTests.cs#EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority` | Mac recorded: Plan 47 CB-17b (#1866, CD11): the Mac's adoption is owed on #1954; until then its bulk rename sheet turns Preview and Apply off while a rename is in flight, and its Expand Loaded Folders starts over on a second press. [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) |

## Host-composed residue register (D-8)

Every row names one construction and its producing engine. These are
explicit scope decisions; a new or removed site fails the census. Marker
counts differ from construction counts because one family marker can cover
several sites. The binding-aware inventory found 69 Windows constructions
after scan conversion (the earlier unqualified-spelling scan missed one),
and 27 Mac constructions. Each site's decision status is recorded below.

| Platform | Site | Engine | Decision source | Status |
|---|---|---|---|---|
| Windows | `EditorInteractions.cs#EditorInteractionCoordinator.AnnounceReloadBeforeInteraction@1` | Editor interaction cache admission/publication and D-14 save/reload refusal | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Windows | `EditorInteractions.cs#EditorInteractionCoordinator.AnnounceSaveBeforeInteraction@1` | Editor interaction cache admission/publication and D-14 save/reload refusal | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Windows | `EditorInteractions.cs#EditorInteractionCoordinator.EnsureArtifactCacheReady@1` | Editor interaction cache admission/publication and D-14 save/reload refusal | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Windows | `EditorInteractions.cs#EditorInteractionCoordinator.EnsureCitationCacheReady@1` | Editor interaction cache admission/publication and D-14 save/reload refusal | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Windows | `EditorInteractions.cs#EditorInteractionCoordinator.EnsureMathRangesReady@1` | Editor interaction cache admission/publication and D-14 save/reload refusal | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Windows | `EditorInteractions.cs#EditorInteractionCoordinator.PublishArtifactCache@1` | Editor interaction cache admission/publication and D-14 save/reload refusal | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Windows | `EditorInteractions.cs#EditorInteractionCoordinator.PublishCitationCache@1` | Editor interaction cache admission/publication and D-14 save/reload refusal | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Windows | `EditorInteractions.cs#EditorInteractionCoordinator.PublishMathRefreshFailure@1` | Editor interaction cache admission/publication and D-14 save/reload refusal | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Windows | `EditorInteractions.cs#EditorPreferencesViewModel.EditorPreferencesViewModel@1` | Editor preference state (font points, platform spell-check availability, reading-link and History toggles) | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Windows | `EditorInteractions.cs#EditorPreferencesViewModel.EditorPreferencesViewModel@2` | Editor preference state (font points, platform spell-check availability, reading-link and History toggles) | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Windows | `EditorInteractions.cs#EditorPreferencesViewModel.EditorPreferencesViewModel@3` | Editor preference state (font points, platform spell-check availability, reading-link and History toggles) | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Windows | `EditorInteractions.cs#EditorPreferencesViewModel.EditorPreferencesViewModel@4` | Editor preference state (font points, platform spell-check availability, reading-link and History toggles) | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Windows | `EditorInteractions.cs#EditorPreferencesViewModel.FontSize@1` | Editor preference state (font points, platform spell-check availability, reading-link and History toggles) | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Windows | `FileManagement/MoveToPickerViewModel.cs#MoveToPickerViewModel.RebuildRows@1` | Structural mutation/import/Move To/undo outcome builder | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Windows | `FilesSidebarViewModel.FileManagement.cs#FilesSidebarViewModel.AnnounceUndoResidue@1` | Structural mutation/import/Move To/undo outcome builder | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Windows | `FilesSidebarViewModel.FileManagement.cs#FilesSidebarViewModel.ConsumeStructuralReport@1` | Structural mutation/import/Move To/undo outcome builder | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Windows | `FilesSidebarViewModel.FileManagement.cs#FilesSidebarViewModel.OpenMoveTo@1` | Structural mutation/import/Move To/undo outcome builder | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Windows | `FilesSidebarViewModel.FileManagement.cs#FilesSidebarViewModel.ReportMutationResult@1` | Structural mutation/import/Move To/undo outcome builder | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Windows | `FilesSidebarViewModel.MoveToLoading.cs#FilesSidebarViewModel.LoadMoveToFoldersAsync@1` | Structural mutation/import/Move To/undo outcome builder | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Windows | `FilesSidebarViewModel.MoveToLoading.cs#FilesSidebarViewModel.LoadMoveToFoldersAsync@2` | Structural mutation/import/Move To/undo outcome builder | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Windows | `FilesSidebarViewModel.WriteJournal.cs#FilesSidebarViewModel.AnnounceWriteJournalNotice@1` | Sidebar write-journal replay notices (mac's journal copy) | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Windows | `FilesSidebarViewModel.cs#FilesSidebarViewModel.AnnounceSort@1` | Sidebar sort/result/failure and core tag-edit report adapter | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Windows | `FilesSidebarViewModel.cs#FilesSidebarViewModel.PublishTagEdit@1` | Sidebar sort/result/failure and core tag-edit report adapter | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Windows | `FilesSidebarViewModel.cs#FilesSidebarViewModel.ReportFailure@1` | Sidebar sort/result/failure and core tag-edit report adapter | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Windows | `FilesSidebarViewModel.cs#FilesSidebarViewModel.ReportResult@1` | Sidebar sort/result/failure and core tag-edit report adapter | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Windows | `FindInNoteViewModel.cs#FindInNoteViewModel.Speak@1` | Find in note (WB-22, #1112): the find bar's count, step, replace and refusal lines (FindInNotePhrase); no mac twin, AppKit's find bar announces nothing | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Windows | `MainWindow.Citations.cs#MainWindow.TryClearTheWayForCitationSummary@1` | Citation modal admission and bibliography jump/filter guidance | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Windows | `MainWindow.MoveTo.cs#MainWindow.TryClearTheWayForMoveTo@1` | Structural mutation/import/Move To/undo outcome builder | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Windows | `MainWindow.Properties.cs#MainWindow.TryClearTheWayForBulkRename@1` | Property dirty/stale/in-flight refusal, modal guidance and draft-revert builder | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Windows | `MainWindow.Templates.cs#MainWindow.TryClearTheWayForTemplates@1` | Template availability/modal-admission builder and core landed-create caveat adapter | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Windows | `MainWindow.xaml.cs#MainWindow.AnnounceNoPaneInDirection@1` | Workspace pane/focus/anchor/missing-file availability and editor tag activation | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Windows | `Panels/AddPropertyViewModel.cs#AddPropertyViewModel.Add@1` | Property dirty/stale/in-flight refusal, modal guidance and draft-revert builder | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Windows | `Panels/BulkRenameViewModel.cs#BulkRenameViewModel.AnnounceDirtyDrafts@1` | Property dirty/stale/in-flight refusal, modal guidance and draft-revert builder | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Windows | `Panels/TasksReviewViewModel.cs#TasksReviewViewModel.OpenRow@1` | Task write/reconciliation/readiness and stale/dirty navigation outcomes | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Windows | `Panels/TasksReviewViewModel.cs#TasksReviewViewModel.OpenRow@2` | Task write/reconciliation/readiness and stale/dirty navigation outcomes | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Windows | `QuickSwitcherViewModel.cs#QuickSwitcherViewModel.RankAsync@1` | Quick Open ranking terminal failure | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Windows | `Reading/ReadingActivation.cs#ReadingActivation.Activate@1` | Reading projection load/clipboard/readiness and canonical citation/math content adapter | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Windows | `Reading/ReadingContentViewModel.cs#ReadingContentViewModel.CopyCode@1` | Reading projection load/clipboard/readiness and canonical citation/math content adapter | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Windows | `Reading/ReadingContentViewModel.cs#ReadingContentViewModel.FinishPublish@1` | Reading projection load/clipboard/readiness and canonical citation/math content adapter | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Windows | `Reading/ReadingContentViewModel.cs#ReadingContentViewModel.PublishTerminalFailure@1` | Reading projection load/clipboard/readiness and canonical citation/math content adapter | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Windows | `Reading/ReadingContentViewModel.cs#ReadingContentViewModel.ToggleTaskAt@1` | Reading projection load/clipboard/readiness and canonical citation/math content adapter | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Windows | `Reading/ReadingSurface.cs#ReadingSurface.AnnounceMathBraille@1` | Reading projection load/clipboard/readiness and canonical citation/math content adapter | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Windows | `Templates/TemplatePickerViewModel.cs#TemplatePickerViewModel.Load@1` | Template availability/modal-admission builder and core landed-create caveat adapter | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Windows | `Templates/TemplatePickerViewModel.cs#TemplatePickerViewModel.Load@2` | Template availability/modal-admission builder and core landed-create caveat adapter | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Windows | `VaultLifecycleViewModel.cs#VaultLifecycleViewModel.ReportTerminalStatus@1` | Vault lifecycle terminal failure/cancellation and close-plan guidance | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Windows | `VaultLifecycleViewModel.cs#VaultLifecycleViewModel.RestateOpeningStatus@1` | Vault lifecycle opening-status restatement for a press on Open or a recent vault during a running open | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Windows | `WorkspaceTabViewModel.Properties.cs#WorkspaceTabViewModel.MarkPropertyStale@1` | Property dirty/stale/in-flight refusal, modal guidance and draft-revert builder | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Windows | `WorkspaceViewModel.Citations.cs#WorkspaceViewModel.JumpToBibliography@1` | Citation modal admission and bibliography jump/filter guidance | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Windows | `WorkspaceViewModel.History.cs#WorkspaceViewModel.AnnounceHistoryCompactionFailure@1` | History D-14 dirty restore refusal and core compaction-error adapter | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Windows | `WorkspaceViewModel.History.cs#WorkspaceViewModel.AnnounceRestoreNeedsSave@1` | History D-14 dirty restore refusal and core compaction-error adapter | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Windows | `WorkspaceViewModel.Layout.cs#WorkspaceViewModel.AddSplitWithItem@1` | Workspace pane/focus/anchor/missing-file availability and editor tag activation | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Windows | `WorkspaceViewModel.Layout.cs#WorkspaceViewModel.AnnouncePaneResize@1` | Workspace pane/focus/anchor/missing-file availability and editor tag activation | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Windows | `WorkspaceViewModel.Layout.cs#WorkspaceViewModel.FocusDirectionalPane@1` | Workspace pane/focus/anchor/missing-file availability and editor tag activation | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Windows | `WorkspaceViewModel.Properties.cs#WorkspaceViewModel.AnnounceDirtyTabPropertyRefusal@1` | Property dirty/stale/in-flight refusal, modal guidance and draft-revert builder | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Windows | `WorkspaceViewModel.Properties.cs#WorkspaceViewModel.AnnounceWriteInFlightRefusal@1` | Property dirty/stale/in-flight refusal, modal guidance and draft-revert builder | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Windows | `WorkspaceViewModel.Properties.cs#WorkspaceViewModel.CommitAddProperty@1` | Property dirty/stale/in-flight refusal, modal guidance and draft-revert builder | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Windows | `WorkspaceViewModel.Properties.cs#WorkspaceViewModel.CommitAddProperty@2` | Property dirty/stale/in-flight refusal, modal guidance and draft-revert builder | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Windows | `WorkspaceViewModel.Properties.cs#WorkspaceViewModel.EnsureActiveTabProperties@1` | Property dirty/stale/in-flight refusal, modal guidance and draft-revert builder | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Windows | `WorkspaceViewModel.Properties.cs#WorkspaceViewModel.RequestPanelPropertyDelete@1` | Property dirty/stale/in-flight refusal, modal guidance and draft-revert builder | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Windows | `WorkspaceViewModel.SyncDiagnostics.cs#WorkspaceViewModel.AnnounceSyncFindingsIfNeeded@1` | Core sync-detection report AudioSummary adapter | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Windows | `WorkspaceViewModel.Templates.cs#WorkspaceViewModel.CreateFromTemplate@1` | Template availability/modal-admission builder and core landed-create caveat adapter | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Windows | `WorkspaceViewModel.cs#WorkspaceTabViewModel.PublishAnchorNavigation@1` | Workspace pane/focus/anchor/missing-file availability and editor tag activation | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Windows | `WorkspaceViewModel.cs#WorkspaceTabViewModel.PublishAnchorNavigation@2` | Workspace pane/focus/anchor/missing-file availability and editor tag activation | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Windows | `WorkspaceViewModel.cs#WorkspaceTabViewModel.PublishTaskToggleThroughTab@1` | Task write/reconciliation/readiness and stale/dirty navigation outcomes | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Windows | `WorkspaceViewModel.cs#WorkspaceTabViewModel.PublishTaskToggleThroughTab@2` | Task write/reconciliation/readiness and stale/dirty navigation outcomes | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Windows | `WorkspaceViewModel.cs#WorkspaceTabViewModel.ReconcileAfterExternalTaskWrite@1` | Task write/reconciliation/readiness and stale/dirty navigation outcomes | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Windows | `WorkspaceViewModel.cs#WorkspaceTabViewModel.ToggleTask@1` | Task write/reconciliation/readiness and stale/dirty navigation outcomes | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Windows | `WorkspaceViewModel.cs#WorkspaceViewModel.InvalidatePath@1` | Workspace pane/focus/anchor/missing-file availability and editor tag activation | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Windows | `WorkspaceViewModel.cs#WorkspaceViewModel.ScrollToPanelTaskIfCurrent@1` | Task write/reconciliation/readiness and stale/dirty navigation outcomes | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Mac | `AddPropertySheet.swift#commit@1` | Property disabled/validation guidance | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Mac | `AppState+History.swift#handleVaultEvent@1` | Core history compaction-error message adapter | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Mac | `AppState.swift#announceSidebarWriteDiscardedForReplacedVault@1` | Sidebar action-validation, organization persistence, filter summary and structural-admission guidance | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Mac | `AppState.swift#announceSyncFindingsIfNeeded@1` | Core sync-detection report AudioSummary adapter | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Mac | `AppState.swift#announceTemplate@1` | Template availability and flow-admission guidance | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Mac | `AppState.swift#bindSidebarFilterModel@1` | Sidebar action-validation, organization persistence, filter summary and structural-admission guidance | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Mac | `AppState.swift#dispatchSidebarNavigationAction@1` | Sidebar action-validation, organization persistence, filter summary and structural-admission guidance | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Mac | `AppState.swift#dispatchSidebarNavigationAction@2` | Sidebar action-validation, organization persistence, filter summary and structural-admission guidance | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Mac | `AppState.swift#dispatchSidebarNavigationAction@3` | Sidebar action-validation, organization persistence, filter summary and structural-admission guidance | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Mac | `AppState.swift#handleCommit@1` | Sidebar action-validation, organization persistence, filter summary and structural-admission guidance | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Mac | `AppState.swift#handleCommit@2` | Sidebar action-validation, organization persistence, filter summary and structural-admission guidance | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Mac | `AppState.swift#handleCommit@3` | Sidebar action-validation, organization persistence, filter summary and structural-admission guidance | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Mac | `AppState.swift#invokeSidebarKeyboardAction@1` | Sidebar action-validation, organization persistence, filter summary and structural-admission guidance | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Mac | `AppState.swift#invokeSidebarKeyboardAction@2` | Sidebar action-validation, organization persistence, filter summary and structural-admission guidance | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Mac | `AppState.swift#jumpToBibliographyFromExpandedCitation@1` | Citation bibliography jump/filter guidance | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Mac | `AppState.swift#mutationAnnouncementEvent@1` | Core structural-mutation announcement builder adapter | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Mac | `AppState.swift#performPropertyEdit@1` | Property disabled/validation guidance | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Mac | `AppState.swift#postSidebarOrganizationAnnouncement@1` | Sidebar action-validation, organization persistence, filter summary and structural-admission guidance | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Mac | `AppState.swift#reconcileSidebarOrganizationFromDisk@1` | Sidebar action-validation, organization persistence, filter summary and structural-admission guidance | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Mac | `AppState.swift#rejectOpenSelectionConfirmation@1` | Sidebar action-validation, organization persistence, filter summary and structural-admission guidance | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Mac | `AppState.swift#retrySidebarVaultPreferences@1` | Sidebar action-validation, organization persistence, filter summary and structural-admission guidance | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Mac | `AppState.swift#setViewMode@1` | Workspace view-mode/structural admission guidance | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Mac | `AppState.swift#splitActivePane@1` | Workspace view-mode/structural admission guidance | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Mac | `AppState.swift#surfaceSidebarActionBackgroundFailure@1` | Sidebar action-validation, organization persistence, filter summary and structural-admission guidance | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Mac | `FileTreeSidebar.swift#announceFocusedFileSelection@1` | Sidebar action-validation, organization persistence, filter summary and structural-admission guidance | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Mac | `NoteEditorView.swift#performKeyEquivalent@1` | Editor read-only command refusal | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |
| Mac | `Sidebar/FilenameAdvisory.swift#body@1` | Filename advisory dialog guidance | [38_notification_dispatcher_contracts](../../docs/plans/38_notification_dispatcher_contracts.md) | recorded |

<!-- a11y-trigger-ledger:end -->
