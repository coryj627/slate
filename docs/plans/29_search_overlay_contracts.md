# W5-2 — The vault search overlay (#742): contracts

Scope (spec §W5-2): the full-text-search overlay over `full_text_search`,
its result rendering, its announcements, and the §W-A golden extension.
Written BEFORE implementation per `24_red_team_protocol.md` §0. The
divergence (SD) and accepted-risk (SR) registers are deliberate
owner-recorded decisions and are **off-limits for review re-litigation** —
a reviewer may report that an entry is factually wrong, not that the
trade-off should be re-made.

Contract numbering is per-wave. "S3" here is unrelated to any other
document's contract 3.

## The finding that shapes this issue

**The issue's delivery spec asks for three things mac does not have.** The
spec text says the overlay needs "a scope selector covering exactly the
shipped scopes including tag scope", that "arrows move" through results,
and that "Esc closes and restores prior focus". Measured against
`apps/slate-mac/Sources/SlateMac/SearchOverlay.swift`:

| Spec asks for | mac ships |
|---|---|
| A scope selector | **No selector exists.** Tag scope is armed only by activating a tag in reading view (`ReadingLinkRouter.swift:243-258`); Folder scope is never constructed anywhere in the app. The overlay shows a read-only `Tag: {name}` chip with a clear button. |
| Arrow-key result navigation | **No arrow handling at all** (`SearchOverlay.swift` has no `onMoveCommand`, no arrow `onKeyPress`). Tab traversal only. The file's own header comment at `:28-29` claims arrows cycle; it is aspirational. |
| Esc restores prior focus | **Not implemented.** `SearchOverlay.swift:7-8` and `AppState.swift:9463-9464` both claim it; no first responder is captured and none is restored. Whatever AppKit does on teardown is what happens. |

A literal parity port would therefore ship **less** than the spec asks
for, and less than W5-1's palette already does on Windows. Each of the
three is resolved in the divergence register below rather than silently
inherited or silently improved.

**Find-in-note is not in this issue.** The parity matrix assigns
`slate.editor.findInNote` to #742, but it shares no surface with vault
search: mac implements it as AppKit's `NSTextView` find bar
(`NoteEditorView.swift:1128-1132`), and core's `SearchScope::File` is
reserved and unreachable (`search_db.rs:132-136`, `:194-196`). The Windows
equivalent was measured unusable as shipped — see the separate plan — so
it moves to its own issue and the matrix row is reassigned.

## Contracts

**S1 — Core searches, the host renders.** `full_text_search(query, scope,
cancel)` owns matching, ranking, snippet extraction and the result
summary. The host re-implements none of it. Specifically:

- Rows arrive **already sorted** by `bm25()` ascending, where lower is
  more relevant and values are negative (`search_db.rs:180`, `:191`,
  `:314`). The host never re-sorts and never presents `Score`.
- `QueryHit` carries exactly `path`, `snippet`, `score`
  (`search_db.rs:81-94`). There is deliberately **no line number** — it was
  removed in #92 item 1 because producing it means pulling `body_text`
  through SQLite per hit. The line shown after activation is derived
  host-side from the loaded note.
- `path` is **vault-relative with forward slashes on every platform**
  (`session.rs:297`). A Windows host that builds a `Folder` scope must
  convert `\` → `/` itself; core does not.

**S2 — The summary string is core's, consumed verbatim.**
`QueryResultSet.Summary` is composed by `search_db::summary_for`, which
renders **through the a11y vocabulary** (`search_db.rs:250-261` →
`a11y.rs:867-871`), so the displayed and the spoken string are one
template rather than two copies. This is the #969 residue conversion
completed by PR #1084 and it is the §W-D prerequisite this issue was
gated on.

The host therefore:
- **displays** `resultSet.Summary` verbatim, and
- **announces** by posting the typed `A11yEvent.SearchResultsSummary(count)`,
  which core renders from the same template.

The zero-result case follows mac exactly, and this is the place to
know it: the VISIBLE zero state is the mac-verbatim label
`No results.` (SearchOverlay.swift:391-397), while the SPOKEN string
is core's `Search returned no results.` — mac renders the visible
summary tally only when rows are non-empty and marks it AX-hidden
(SearchOverlay.swift:419-426), so on zero results no visible element
shows the Summary and that is PARITY, not a violation. A reviewer
reading the paragraph above literally has flagged this once (codex
round 2); the answer is recorded here rather than re-derived.

Composing either string in C# is forbidden. There is no host-side
"{n} results" anywhere in this feature.

**S3 — Snippet markers are the host's to split, and may be malformed.**
Core wraps matched tokens in STX (``) and ETX (``)
(`search_db.rs:110-111`). The constants **do not cross the FFI** — no
`uniffi::export`, nothing in the generated binding — so the host hardcodes
both and cites that line.

Nothing in the repository guarantees the markers are balanced or
non-nested; core inserts them via SQLite's `snippet()` and never validates
the output. Both existing consumers tolerate imbalance deliberately
(`crates/slate-cli/src/commands/search.rs:115-118`,
`SearchOverlay.swift:453-480`). The Windows splitter is a **toggle state
machine that cannot throw**: a stray ETX clears emphasis, a dangling STX
leaves the tail emphasised, a nested pair is treated as a no-op. An empty
snippet is legal and expected — every empty-query tag-scope row has one
(`search_db.rs:377`).

**S4 — One accessible name per result row (the P6 rule, restated).** Each
row publishes exactly one UIA stop whose name is:

```
{basename}: {snippet with both markers removed}
```

matching mac's `rowAccessibilityLabel` (`SearchOverlay.swift:519-524`).
The emphasised runs are **presentation only** and contribute no stops —
they use `AutomationPresentationTextBlock`, whose peer returns false from
both `IsControlElementCore` and `IsContentElementCore`
(`AutomationLandmark.cs:98-108`). The full path is a tooltip, not part of
the name.

Note mac's own comment at `SearchOverlay.swift:511` documents this label
as `"{filename}, line {N}: {snippet}"`. That is **stale** — the code three
lines below emits no line number. The Windows twin follows the code.

**S5 — The FFI call is synchronous; the host owns the thread hop.**
`FullTextSearch` blocks (`lib.rs:1349-1358`). It must never run on the
dispatcher. The host follows the Quick Open shape
(`QuickSwitcherViewModel.cs:295-346`): capture the UI `SynchronizationContext`,
debounce, run off-thread, marshal back, and **discard a stale result**.

Staleness is checked on **five** independent things, because three of them
have each shipped as a bug on mac and the fifth was found here: the
cancellation token is still the one this call minted, the session is still
the same session, the query is unchanged, the scope is still the scope the
search was dispatched under, and the overlay is still open. The session
check is not theoretical — mac added it after a direct vault switch
published vault A's rows into vault B's overlay (`AppState.swift:8934-8949`).

The scope arm (added in red-team round 1) closes a transient wrong-scope
publish the other four cannot catch: clearing the tag chip mid-flight
re-arms the wider search through the debounce, and until that window fires
the in-flight tag search's token is still current, the session unchanged,
the query identical, and the overlay open — so its rows would land under a
chip the user just dismissed. Scope is captured at dispatch and compared
structurally at publish (the generated `SearchScope` records carry value
equality; `Close`/`SetScope` construct fresh instances, so reference
identity would treat every publish as stale).

**S6 — `Cancelled` is not an error.** A cancelled search returns
`VaultError::Cancelled`, and the host **leaves the panel exactly as it
was**: no state change, no summary, no announcement
(`AppState.swift:8963-8968`). Cancellation is a user action, not a
failure. The other reachable variants are `Unsupported` (File scope only,
unreachable from this UI), `InvalidQuery`, and `Db`.

`InvalidQuery`'s message embeds a raw SQLite string and its classification
is deliberately string-sniffed (`search_db.rs:396-414`). The host **never
parses it** and never shows it verbatim as guidance; it announces through
`A11yEvent.SearchFailed(message)`, whose `"Search error: {message}"`
template lives at `a11y.rs:872`.
*Amended (plan 47 wave C8, 2026-11-20):* for a search, see SD-6's
amendment: an `InvalidQuery`'s message is core's plain sentence, which
the host shows verbatim, and the classifier is `map_fts5_error` in
`search_db.rs`.

**S7 — Debounce is 150 ms, trailing, and deliberately not deduplicated.**
Mac debounces at 150 ms on the main queue (`AppState.swift:8492-8497`)
with an explicit red-team decision **against** `removeDuplicates()`: its
memory is pipeline-lifetime, so re-arming the retained query after a
reopen emitted the same string and was silently swallowed, making the
re-arm dead code (`AppState.swift:8485-8491`). Announcement dedup lives at
the view instead, on the rendered string
(`SearchOverlay.swift:111-115`).

The Windows twin keeps both halves: no dedup on the query pipeline, dedup
on the announcement.

**S8 — Nothing is announced per keystroke beyond the count family.** The
only announcements this surface makes are `SearchNeedsVault`,
`SearchResultsSummary`, `SearchFailed`, `SearchResultOpened`, the
recent-row `RecentSearchFocused` (S14), and the selection-change
`RowSelected`. The transition into the searching state is silent. Verify
against mac before treating any silence as a defect — the recorded W4-5
lesson.

`RowSelected` speaks the row's **basename only** — mac's on-focus
announcement (`SearchOverlay.swift:537-552`: the full
`{basename}: {snippet}` label stays on the element; a selection move must
not read a paragraph of snippet). The publish-time auto-select of row 0 is
suppressed with the palette's P10 pattern so a result set never
double-speaks its top row over the summary announcement, and re-selecting
the same index does not re-announce. (Round-1 correction: this contract's
first draft listed `RowSelected` but nothing posted it — arrows moved the
selection silently.) *Note (#1412, 2026-10-16):* mac no longer makes that
on-focus announcement. VoiceOver's read of the focused row is its voice
(SD-1's voice note); Windows' `RowSelected` stays basename-only.

**S9 — Activation closes the overlay and is the only thing that records a
recent.** Enter on a row (or on the field, which activates the top result)
opens the target and closes the overlay. Recents are recorded **only**
here, never per keystroke (`AppState.swift:8614-8622`, `:9461`).
*Amended (#1121):* the overlay is closed BEFORE the shell opens the hit,
but its dismissal notification — the signal the shell queues its focus
restore on — is raised AFTER the open resolves (Quick Open's exact
shape). Raised before the open, the restore executed inside the
dirty-navigation prompt's nested pump against a disabled window; raised
after, it lands in an enabled window after any editor focus claim, and
the prompt's Cancel arm keeps its deterministic restore.

The ordering carries an exception contract, because focus depends on it:
**the dismissal is raised even when the open handler throws** (otherwise
the overlay is closed with keyboard focus stranded — silent for a
sighted user, a dead keyboard for an AT user), and **the open's
exception is the one that propagates** when both throw. It is captured
and rethrown with its original stack rather than left to a `finally`,
whose own exception would replace it and bury the failure that actually
explains the outcome. A dismissal failure on its own still propagates.

The query used for both the recent and the line lookup is the query that
**produced the visible rows**, not the live field text — the debounce
window means they differ (`AppState.swift:9445-9453`, mac's `lastResultsQuery`).

**S10 — Same tab by default.** `OpenTarget.CurrentTab` unless a modifier
selects otherwise (`AppState.swift:4240-4245`). Opening a file that is
already the selected file does not re-open it.

**S11 — Joining the modal-surface registry is mandatory, not optional.**
W5-1 made modal precedence a pure function over an exhaustive enum. A new
overlay adds a `ModalSurface` member at its correct paint position, a
field on `ModalSurfaceState`, an arm on `IsOpen` (omitting it is a **build
break** — CS8509 is promoted to an error, `SlateWindows.csproj:20`), an
arm on `DecidePaletteOpen`, a field read in `CurrentModalSurfaceState`,
and a scrim plus overlay declared in XAML paint order with no
`Panel.ZIndex`. `ModalSurfaceTests` gates every one of those.

The registry also owns the **menu**: the Menu's `IsEnabled` trigger list
disables it under EVERY `ModalSurface` member, not just the overlays —
mac parity, since AppKit disables the menu bar while a sheet is up, which
is why mac's unguarded menu commands are safe. Round 1 found the trigger
list covering only the three overlays, so Workspace ▸ Search Vault… (an
unguarded `Toggle` adapter, correctly so on mac) opened the overlay
invisibly beneath any of the seven sheets — and File ▸ Quick Open… had
carried the identical pre-existing gap since W1; this fix closes both.
`ModalSurfaceTests.TheMenuDisablesUnderEveryModalSurface` pins one
trigger per enum member, so surface #11 cannot be forgotten the way the
sheets were.

This fix also REVERSED a measured W3 behaviour: the round-4 W3 red team
had established that the Edit menu opens OVER the citation details sheet
(the evidence that Jump to Bibliography is usable), and the
`CitationSurfaces` journey pinned that measurement. Disabling the menu
under every surface flipped it, and the conflict surfaced only when the
FULL journey suite was re-run during the SD-5 pass — the round-1 fix had
shipped with only the shell and search journeys re-run. The journey now
asserts the S11 behaviour: the menu is disabled over the sheet, and the
Jump to Bibliography MENU ITEM — whose enable condition is the sheet
itself (`CitationDetails is not null`, the Windows twin of mac's
`expandedCitation`) — consequently has no reachable enabled state. It
stays in the menu as chord advertisement (present, correctly greyed,
`InputGestureText` Ctrl+J), and the chord, which fires with the sheet
open, is the working route the journey measures end to end. This is a
recorded consequence, not an oversight: the alternative — exempting the
citation surfaces from the menu disable — reopens the round-1 class for
every menu command that is not admission-gated. (On mac the menu works
over the citation POPOVER because AppKit only disables the menu bar for
true sheets; the Windows citation surfaces are modal-registry members,
so the stricter rule wins here.) Lesson recorded: a shell-wide
behavioural fix re-runs the whole journey suite, not the feature's own
journeys.

**S12 — The overlay owns a text field, so it needs the text-editing
allow-list.** A blanket shell-chord swallow kills Ctrl+A/C/V/Z and
Shift-selection inside the overlay's own box, because WPF runs
`InputBindings` only for unhandled keys. The overlay routes through
`TextEditingChords.Allows` exactly as the palette does
(`ModalSurfaces.cs:194-258`), including its AltGr arm.

**S13 — §W-A goldens are extended, never replaced.** `search.json` today
pins three queries under `Vault` scope and serialises **rows only** —
there is no `summary`, no error case, no empty-query case
(`SurfaceSerializer.cs:934-965`). Any addition is made to the C# and Swift
serializers **in the same commit**, in the same key order; the canonical
JSON rules are in `CanonicalJson.cs:11-20`. Goldens are regenerated by
pointing the Windows harness's `--out` at the golden directory — there is
no bless flag.

**S14 — Recents match mac, file format included.** Owner decision
2026-08-16, reversing the draft's accepted risk: recents ship in this
issue. The store is a **vault artifact** — `<vault>/.slate/search-recents.json`
— and vaults move between platforms, so the Windows store must
interoperate with mac's `SearchRecentsStore`
(`SearchRecentsStore.swift:33-124`), not merely imitate it:

- The format is a JSON array of raw query strings, most-recent-first.
- `maxEntries = 20`, enforced on load (dedupe, first occurrence wins,
  short-circuit at the cap) and on add.
- `maxFileBytes = 64 KiB`; load reads one byte past the cap and treats a
  larger file as malformed.
- A missing, malformed, oversized or unreadable file degrades to an
  **empty list, never an error** — the overlay must open regardless of
  recents state.
- Load tolerates (strips) a leading UTF-8 BOM before decoding; writes
  never emit one. Interop, not leniency: a Windows Notepad round trip
  prepends the BOM, mac's `JSONDecoder` accepts it, and `Utf8JsonReader`
  rejects it — without the strip, one Notepad edit silently forgets every
  recent on Windows only (round-1 finding).
- `add` is LRU: remove any equal entry, insert at front, cap, write
  atomically (temp-file-then-rename inside `.slate/`).
- `clear` persists an empty list rather than deleting the file, so the
  subsequent load path is identical.
- A recent is recorded ONLY on activation (S9), trimmed the way mac trims
  it (`.whitespacesAndNewlines`, `AppState.swift:8624`).

On Windows, reads and writes go through the W1 anchored-vault discipline:
`.slate/` files open fail-closed against external reparse points like
every other vault store. The recents store joins `sidebar.json` and
`workspace.json` under that hardening; it does not open the file naively.

The empty-query state therefore has two shapes, labels mac-verbatim:

- No recents: `Type to search.`
- With recents: a `Recent Searches` header (header trait), rows named
  `Recent search: {query}` whose activation re-runs that search and
  returns focus to the field, and a `Clear recent searches` button
  (hint: `Forgets every remembered search in this vault.`). Focus on a
  recent row announces through `A11yEvent.RecentSearchFocused`, which is
  already in the generated bindings.

**S15 — Pointer dismissal: the overlay carries mac's close button.** The
field row ends in a "Close search" button (`SearchOverlayClose`, hint
"Closes the search overlay and returns to the previous view." — mac's
label and hint verbatim, `SearchOverlay.swift:169-198`), in Quick Open's
close-button shape (`QuickSwitcherClose`). It runs the same `Close()` Esc
runs, so focus restore rides the ordinary `Dismissed` path. Added in
red-team round 1: Esc was the only dismissal for a surface the menu can
open by pointer. Note mac's field row also carries a separate
"Clear search text" button; that one is native `TextBox` chrome on
Windows (the Fluent clear button, #1106) and is not duplicated.

## The modal-stack invariants (written per stopping rule 4)

Codex rounds 2-5 each found a blocker in the modal-stack subsystem, so
per `24_red_team_protocol.md` rule 4 the design is stated here as one
model rather than discovered gap by gap:

1. **Paint order is the enum order**, declared once in `ModalSurface`;
   XAML declaration order matches and is census-pinned.
2. **Every picker open path consults a pure admission decision** —
   `DecidePaletteOpen`, `DecideSearchOpen`, `DecideQuickOpenOpen` — each
   total over the enum with an every-member theory: the three picker
   chords, the SD-4 view-model seam, and the menu (disabled under all
   ten surfaces, census-pinned). Two deliberate carve-outs, both
   recorded: the palette-invoked `slate.view.toggleSearch` is unguarded
   (P9 invokes before dismissing, so a decision-aware guard would
   refuse every palette invocation — the transient in invariant 6),
   and the two W4-era sheet-opening chords (Ctrl+Shift+R,
   Ctrl+Shift+J) predated admission entirely and could present a
   sheet beneath a higher sheet — a pre-existing defect this wave
   found and filed as
   [#1118](https://github.com/coryj627/slate/issues/1118). *Closed by
   #1118:* both openers now consult a window admission
   (`DecideBulkRenameOpen` / `DecideCitationSummaryOpen`, the
   template flow's arms) inside the workspace's open, so the chord,
   the menu item, and a palette row pass one gate; the Quick Open
   deny-list answers every Window KeyBinding chord. (This entry
   originally claimed "the chord, the menu, and command invocation
   are ALL gated paths"; the red team falsified the universal, and
   the fix made it true.)
3. **Key routing is by OWNERSHIP (topmost), not openness** —
   `SearchOwnsKeys`; a hidden surface never takes keys.
4. **Focus restore is a census with ordering**: every `Restore*Focus*`
   implementation in the shell is covered by the shared
   `TryFocusSearchIfTopmost` rule (which runs FIRST, beating even a
   restore that would succeed onto an element behind the overlay) or is
   exempt with a written reason.
5. **The pickers are mutually exclusive, both directions, with focus
   handoff**: whichever opens closes the other and adopts its captured
   pre-open focus, so the eventual restore lands on the element from
   before either picker. As of SD-5 the palette is in this exclusion
   too: opening it closes an open search overlay the same way.
6. **No persistent stacking** (SD-5, recorded after the round-10 root
   cause analysis; deferred-presentation arm added after round 11):
   between dispatcher turns, at most ONE of Quick Open, the search
   overlay and the palette is open, and sheets never coexist with any
   of them. This is enforced from BOTH ends, because admission at
   dispatch time alone cannot hold it: a sheet may present from a
   deferred continuation — the files-citing load, the bases edit-JSON
   fetch, a citation summary parked on `RowsPublished` — and a picker
   opened during that window would otherwise sit beneath the landing
   sheet (codex round 11's finding). So (a) the picker open paths
   consult admission at dispatch (invariant 2, with its recorded
   carve-outs), and (b) every sheet PRESENTATION clears the pickers
   reactively: the lifecycle observes the workspace's seven sheet
   properties and, in the same property-change notification that
   presents a sheet, SUPERSEDES an open search overlay (scope and
   query preserved, per SD-5's restoration promise) and dismisses
   Quick Open and the palette (`Workspace_SheetPresented`,
   census-pinned). The single sanctioned
   overlap is the TRANSIENT window inside a palette invoke — P9 runs
   the command before dismissing, so a command that opens a surface (a
   synchronous sheet, or the deliberately unguarded
   `slate.view.toggleSearch`) briefly holds it beneath the still-open
   palette until the same synchronous flow dismisses the palette; for
   synchronous sheets the presentation observer simply performs that
   dismissal a few statements early. Control never returns to the user
   inside that window. Every
   stacked-state mechanism the review rounds built — ownership routing
   (3), the topmost-search restore rule (4), the ranking in
   `TopmostOpen` — is retained as the invariant's BACKSTOP, not as a
   reachable feature: if a future path violates this invariant, those
   mechanisms degrade the failure instead of compounding it.

A new surface joins ALL SIX or fails a named gate.

## Divergence register (owner-recorded; off-limits for re-litigation)

- **SD-1 — Windows ships arrow-key result navigation; mac has none.**
  Up/Down move the selection, matching the W5-1 palette and Quick Open,
  both of which already do this on Windows. Matching mac's Tab-only
  traversal would make search the only list surface in the Windows app
  that arrows do not drive. Same shape as PD-1 in W5-1, and resolved the
  same way: ship it here, and file mac convergence so the divergence has a
  closing path rather than sitting open indefinitely. Each arrow move
  announces through `RowSelected` per S8 — an arrow model without a voice
  is exactly the silent-focus defect mac's `announceFocusedResult` exists
  to prevent (round-1 blocker: the first cut shipped the arrows silent).
  *Retired by #1113 (plan 43 PR 7, 2026-10-16):* mac's arrows drive its
  results too. Down moves keyboard focus from the field to the first
  row and on down the list. Up moves back, and from the first row to
  the field. The idle state's recent rows take the same walk. Each move
  is spoken once: keyboard focus lands on the row, and VoiceOver reads
  the row's own label (the voice note below).
  The arrows are bare only, handled in the overlay's key monitor beside
  Return (`SearchOverlay.route`), so Control-Option-arrows pass through.
  Two differences remain, recorded here rather than hidden. (1) Mac moves
  keyboard focus, where Windows keeps focus in the field and moves a
  selection. So mac's list does not wrap: Down holds on the last row,
  and Up on the field keeps its caret meaning. (2) Focus can reach the
  rows only with Keyboard navigation on, the system setting a plain
  button needs before it takes focus. VoiceOver turns it on for the app
  while it runs. With it off, the arrows stay the
  field's ([#1377](https://github.com/coryj627/slate/issues/1377)).
  Facts: `SearchOverlayKeyRoutingTests`.
  *Voice (#1412, VoiceOver pass 2026-10-16):* mac posts no announcement
  of its own on a focus move.
  - **Why Windows differs.** Windows' voice is `RowSelected` because its
    focus never leaves the field. On mac, keyboard focus moves onto the
    row, and VoiceOver reads it: "<file>.md: <snippet> button", or for a
    recent row "Recent search: <query> button". Each arrow, Tab and
    Shift-Tab move was heard exactly once.
  - **Why mac posts nothing.** Posting `RowSelected` or
    `RecentSearchFocused` as well spoke the row twice, or cut
    VoiceOver's read short.
  - **What the silence was.** The silence #1412 recorded was the result
    summary's re-announcement on every key and focus event, which drowned
    both voices. The summary was announced from a `.onReceive`
    subscription that SwiftUI rebuilt on each event, and each rebuild
    replayed `@Published`'s current value. It is now announced only when
    it changes (`.onChange`).
  - **Parity.** Both hosts speak each move exactly once. The words
    differ: Windows says the basename (S8), and mac reads the row's
    full label, which carries the snippet.

  Facts: `SearchOverlayVoiceTests`. The trigger ledger (contract 38 D-7)
  records mac's `RecentSearchFocused` designation and its `RowSelected`
  site change.
- **SD-2 — Windows restores focus on Esc; mac does not.** The W5-1 palette
  restores to the pre-open element and skips the restore when the invoked
  command claimed focus elsewhere (`MainWindow.Palette.cs:302-355`). The
  search overlay reuses that logic verbatim. Mac's two comments claiming
  it does this are aspirational; Windows makes them true rather than
  copying the gap. Recorded as a divergence rather than a bug fix because
  it is a behavioural difference a reviewer will otherwise flag.
  *Retired by #1113 (plan 43 PR 7, 2026-10-16):* mac captures the key
  window's first responder when the overlay opens. A sheet's key window
  resolves to the window it is attached to, so a palette-invoked Search
  Vault captures the element from before the palette opened. On the
  user's close (Esc, the close button, or the toggle) mac gives focus
  back on the next main-queue turn, after the overlay has left the view
  tree, if that element is still in its window
  (`AppState.dismissSearchOverlay`). It stands down as Windows does. A
  result opening drops the capture, and so does a close while the
  palette, Quick Open, a sheet or a modal window owns focus, whether at
  close time or by the time of the restore. One difference remains.
  Where Windows falls back to the editor when the restore fails, mac
  restores nothing rather than focus something else. After an
  activation the opened note's editor claims focus on both. On mac this
  is the editor focus claim of #1472, with the hit's line scroll placing
  the caret ([#1378](https://github.com/coryj627/slate/issues/1378);
  `EditorFocusReturnTests`). Before, focus stayed on the window. Facts:
  `SearchOverlayKeyRoutingTests`.
- **SD-3 — No scope selector, matching mac.** The spec's "scope selector"
  is NOT built. Mac has none, Folder scope is constructed nowhere in
  either app, and inventing a picker would ship a Windows-only affordance
  with no parity anchor and no core-side notion of which scopes are
  user-selectable. Tag scope is honoured when armed, and the overlay
  renders the read-only `Tag: {name}` chip and its clear button.

- **SD-4 — Reading-view tag activation is rerouted to this overlay.**
  This corrects an already-shipped divergence rather than creating one.
  Mac's reading-view tag click opens the search overlay in tag scope
  (`ReadingLinkRouter.swift:243-258`, ordered: clear query, open overlay,
  set scope). Windows routes the same gesture to the sidebar filter:
  `ReadingActivation.cs:69-70` → `WorkspaceViewModel.ActivateTagFromReading`
  (`:190-191`) → the shared `_activateTag` seam → `EditorTagActivated` →
  `FileSidebar.ActivateTag`.

  Without this reroute, tag scope would ship implemented, unit-tested and
  **unreachable** — code nothing can run. With it, SD-3's "no selector" is
  a complete design rather than a hole.

  Two things this must NOT disturb:

  - **The editor tag path stays on the sidebar.** Mac's editor is plain
    text with unclickable tags, so there is no mac twin for it; it is a
    Windows-only affordance either way. The shared `_activateTag` seam is
    therefore split — reading-view to search, editor to sidebar — and the
    comment at `WorkspaceViewModel.cs:185-186` claiming "one navigation
    path, one tag path" is updated to say why there are now two.
  - **The host-composed announcement.** `ActivateEditorTag` posts
    `A11yEvent.HostComposed($"Filtered files by tag {tag}.")`
    (`WorkspaceViewModel.cs:1768-1771`) — a §W-D residue string. The
    rerouted path must not keep speaking "Filtered files by tag" while
    opening a search overlay. It announces through the search vocabulary
    instead, and the residue marker count moves accordingly.

  Because this changes shipped W3 reading-view behaviour, it needs its own
  fact and a note in the W3 close-out record, not just a W5-2 fact.

- **SD-5 — The palette closes an open search overlay; mac stacks over
  it.** Owner decision 2026-08-16, replacing this contract's original
  S11 stacking arm after the root cause analysis of codex rounds 1–10:
  search was the app's first surface that deliberately REMAINED OPEN
  beneath another, and every subsystem — key routing, four focus-restore
  paths, chord admission, the ancestry walkers, view-model staleness,
  UIA exposure — embedded the assumption that no such surface exists.
  Ten consecutive review rounds were the census of those embeddings.
  Rather than keep servicing the violated assumption one site per round,
  the assumption is restored: Ctrl+Shift+P over an open search closes it
  with the same focus-lineage handoff Quick Open already performs
  (`DecidePaletteOpen` answers `DismissSearchThenOpen`), so the
  palette's eventual restore lands on the element from before search
  opened.

  This is also the app's OWN stated design: `28_palette_contracts.md`
  — "the palette chord refuses (or dismisses the incumbent, per
  surface) rather than stacking." The S11 stacking arm was the one
  exception to that rule, imported for mac parity. Mac's stacking is
  itself half-implemented (its Return monitor guards
  `!isCommandPaletteOpen` precisely because the stack misroutes keys
  there too; see the #1113 defect list), so the divergence cost is one
  observable: on Windows the overlay is closed while the palette is up,
  and Ctrl+Shift+F restores what the user had. Restoration is real,
  not approximate (red team after codex round 11 — the first draft
  claimed it with a plain `Close()`, which resets the scope, so the
  SD-4 tag flow lost everything and a refining query re-armed
  VAULT-wide on reopen): supersessions call `Supersede()`, which is
  `Close()` with the SCOPE preserved alongside the query, and `Open()`
  re-arms a preserved Tag scope even on an empty query (the tag
  listing returns with its chip). A USER close — Esc, the close
  button, activation — remains mac's `closeSearchOverlay` verbatim,
  scope reset included (`AppState.swift:8832-8846`): the armed-scope
  reset exists for overlays the user closed, not for overlays another
  surface borrowed the screen from. Convergence direction is noted on
  [#1113](https://github.com/coryj627/slate/issues/1113): mac adopting
  exclusivity is the cheaper end state for both platforms.

- **SD-6 — Windows says core's detail for a failed search; the Mac adds a lead of its own.** Owner decision CD9 (plan 47, 2026-11-16, #1890): the overlay's own error arms are gone, and `SearchFailed` carries the failure's detail through `FailureDetail.Of`: core's `vault_error_detail` for a vault error, and any other exception's own message. An `InvalidQuery` says core's message bare ("Search error: FTS5 could not parse …"), where the Mac's `humanReadable` adds "Search query is invalid: " (`AppState.swift:26018-26019`). The template S6 cites is now `a11y.rs:2155`. Convergence is the Mac adopting core's detail (#1527, #1954). Facts: `GraphSearchFailureDetailTests`.

  Amended (plan 47 wave C8, 2026-11-20). The owner's direction: "Plain words. Please change it." The lead's C8 rulings carry it out, and the PR's "For the owner" section shows each surface before and after: a search core's full-text index refuses as a query carries core's sentence, `a11y::SEARCH_QUERY_UNREADABLE`, as its `InvalidQuery` message, and the Mac's search says core's detail too (`vaultErrorDetail`), so both hosts say "Search error: Check the quotes, symbols and operators in your search." The refusals include a column filter, a hyphen, a date, a link and a NEAR distance, which were `Db` before. S6 no longer holds for a search on three points: the message embeds no SQLite text, the host shows it verbatim as guidance, and the classifier in `search_db.rs` (`map_fts5_error`) matches SQLite's own refusal texts on an SQLITE_ERROR only, so a damaged index or database schema is `Db`. A second refused search in an open overlay says the same line and is not announced again on either host, as S7 has it for equal summaries (a lead's ruling for this change; the per-query sentence is the recorded alternative). Facts: `GraphSearchFailureDetailTests`, core's `session::tests::search` and `a11y` tests, `bases_engine`'s `file_matches` facts, the CLI's `search_fts_syntax_error_exits_one_with_message`, and the Mac's `AppStateTests` and `SearchOverlayVoiceTests`.

  Amended (plan 47 row 46-76, #2026, 2026-12-28). The owner's direction: "Yes, but # means tag" (2026-12-24); on 2026-12-28 that a tag search includes the tags under it, as the Tag scope does, and "Simplify it" for the second reading. A query FTS5 reads runs as FTS5 reads it, so `x^2`, `10^6`, `2*3` and `salt + pepper` keep FTS5's meaning. A query FTS5 refuses is read once more as plain text: `AND`, `OR`, `NOT`, a quoted phrase and a trailing `*` keep their meaning; a `#tag` outside quotes, a trailing `,.;:!?` left off, is the Tag scope's predicate (the tag or a tag under it), joined with AND; every other symbol is plain text, brackets around plain words included. So ordinary text with a symbol, a colon, a hyphen, a date and a link run where they were refused, `foo -bar` finds the notes holding both words, a search of symbols alone finds nothing, and a tag alone lists its notes in path order with no snippet. Still refused with core's sentence: a NEAR group, brackets beside an operator, or an operator right before a `^` or a `{`, in a query with a symbol FTS5 refuses (in double quotes, the word with the symbol runs there); a tag beside an operator, in a query with an `OR` or after a `NOT`; more than 32 tags; an operator with nothing to join; an open quote; a group with an operator beside a word; FTS5's depth limits. Facts: core's `session::tests::search` and `search_db` tests, and `bases_engine`'s `file_matches` facts.

## Accepted-risk register (owner-recorded; off-limits for re-litigation)

- **SR-1 — The sidebar loses its reading-view tag entry point.** SD-4
  moves that gesture to the search overlay. The sidebar's tag filter
  remains reachable from the editor tag path and from the sidebar's own
  filter box, so no capability is lost — but a user who learned the
  reading-view route gets a different surface than before. This is a
  deliberate correction toward mac, not an accident, and it is the reason
  SD-4 carries its own fact rather than riding W5-2's.
- **SR-2 — The snippet is not truncated, matching mac's WCAG 1.4.4
  decision.** Mac deliberately sets no `lineLimit` because truncation
  broke at large Dynamic Type (`SearchOverlay.swift:490-496`). Windows
  wraps likewise, so a long snippet makes a tall row.
- **SR-3 — `SearchLineLocator` accepts three tokenizer nuances vs mac.**
  The line heuristic is mac's `firstTokenLineNumber`, but the two
  standard libraries disagree at the margins and the port does not chase
  byte-for-byte parity: **(1)** tokenization iterates UTF-16 code units
  where Swift iterates `Character` graphemes, so an astral-plane letter
  (a surrogate pair, e.g. 𝒜) never forms a token here — both halves fail
  `char.IsLetterOrDigit` — where mac tokenizes it; **(2)** numeric
  classification splits twice: the pure-numeric filter is `char.IsDigit`
  (decimal Nd) against mac's `isNumber` (Nd + Nl + No), and the
  tokenizer's `char.IsLetterOrDigit` excludes the letter-numbers Swift's
  alphabetic `isLetter` admits — so a Roman numeral or circled digit
  never forms a token here (splitting any mixed token it touches, whose
  letter fragments still anchor) while mac tokenizes it and then drops
  the pure-numeral token; **(3)** the body scan is ordinal
  (`IndexOf(…, StringComparison.Ordinal)`) where Swift's string search
  applies canonical equivalence, so a precomposed query misses a
  decomposed body (and vice versa) on Windows only. Every divergent case
  degrades to the documented no-match fallback — **line 1**, the top of
  the correct, already-opened note — never a throw and never a wrong
  file. Pinned by the `Sr3*` facts in `SearchLineLocatorTests` so a
  future parity chase is a deliberate revision of this entry, not drift.
- **SR-4 — The Jump to Bibliography MENU ITEM has no reachable enabled
  state.** Owner-recorded 2026-08-16, the S11 × W4-5 intersection
  detailed in S11: the item's enable condition is the citation details
  sheet, and S11 disables the menu exactly while that sheet is up. The
  item stays as chord advertisement (present, greyed, `InputGestureText`
  Ctrl+J); the chord, which fires with the sheet open, is the working
  route and is journey-measured end to end. The alternative — exempting
  the citation surfaces from the menu disable — was rejected because it
  reopens the round-1 class for every menu command that is not
  admission-gated.

## Mac defects found while reading it (not this issue's to fix)

Recorded so the Windows twin does not inherit them. Filed as
[#1113](https://github.com/coryj627/slate/issues/1113), which also carries
the SD-1 and SD-2 convergence items. All five, and both convergence
items, were delivered by #1113 (plan 43 PR 7, 2026-10-16). Each comment
now describes the code. For item 5 the guard changed, not the comment:
the monitor admits exactly ⌘ beside bare Return and keypad Enter, and
only on a focused result or recent row (plan 41 D2). The line numbers
below are the ones at filing.

1. `SearchOverlay.swift:28-29` — header claims arrow keys cycle results.
   No arrow handling exists.
2. `SearchOverlay.swift:511` — documents the row label as
   `"{filename}, line {N}: {snippet}"`. Line 523 emits
   `"{filename}: {snippet}"`.
3. `SearchOverlay.swift:11` — claims the field announces `"Search vault."`.
   The label at `:126` has no trailing period.
4. `SearchOverlay.swift:7-8` and `AppState.swift:9463-9464` — both claim
   Esc restores prior focus. No such code exists.
5. `AppState.swift:9467-9469` — claims ⌘Return opens in a new tab "through
   the overlay's key monitor". The monitor rejects every modified Return
   (`SearchOverlay.swift:571`), so only ⌘-click works.

Three core-side defects, filed as [#1114](https://github.com/coryj627/slate/issues/1114):

6. `crates/slate-uniffi/src/lib.rs:1346-1348` — says `File` and `Tag`
   scopes return `Cancelled` until they land. Both halves are wrong: `Tag`
   shipped in #567, and `File` returns `Unsupported`. The enum doc 1650
   lines below is correct.
7. `crates/slate-core/src/a11y.rs:2480` — claims a Windows test consumes
   `corpus.json`. None does.
8. `search_db.rs:148-153` — the Vault/Folder empty-query branch writes the
   literal `"Search returned no results."` instead of calling
   `summary_for(0)`. Byte-identical today, structurally outside the
   vocabulary.
