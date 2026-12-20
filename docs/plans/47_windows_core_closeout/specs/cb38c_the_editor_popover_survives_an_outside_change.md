# CB-38c: the editor popover survives an outside change

Plan 47, Principal V, worker V1. Closes #1665 (its remainder after CB-38b, by the owner's answer of 2026-11-28, "New plan chunk, #1665 stays open (Recommended)"; the list is #1665 comment 7248735469). Decision: CD27 (answered 2026-11-16 and 2026-11-28; rule A, "Only while you are in it"). Lane: windows (unit; no gate journey proposed, Call 9). AT: NVDA spot check, a watcher run with the keys in the popover, base and head; a full pass only if Call 1 is answered D. Size L (Call 10). Review: the Run process (the spec's red team is folded in below; then the diff's red team, Codex rounds until approve, and the lead's merge judge).

**Evidence removed (noted 2026-12-08, round 3's E15).** A cleanup of the Temp scratch folder removed raw evidence this spec cites, before it was moved here: the `step0`, `step0b` and `step0c` folders' contents (the probe's copy, `probe-full1.txt`, `probe-main2.txt`, `summary-main.txt` and the step 0b and 0c raw outputs), the trial patches, the NVDA pass scripts of phases 1 and 2 with their vaults and roots' contents, the step logs `nvda\logs\base-steps.txt`, `trial-steps.txt`, `refresh-steps.txt`, `base2-steps.txt`, `optionb-steps.txt`, `base3-steps.txt` and `head-steps.txt` (with the `*-steps-attempt1.txt` copies), `build\summary-green-head1.txt`, `build\run-facts.ps1`, and the first `%LOCALAPPDATA%\Slate` snapshot and backup. Where a line below names one of these, the file is gone: the numbers and phrases recorded here were written from it while it existed and stand as recorded, and nothing can be checked against it now. What survives is in this folder: `build\` (the mutation and regression scripts, logs and TRX from 2026-12-05 on), `nvda\drv.ps1`, `run.ps1`, `make-vault.ps1` and `pass3.ps1` (rebuilt on 2026-12-08), `nvda\logs\head3-steps.txt`, and `tools\`.

Base: `main` da29bf10 (CB-26 merged). Steps 0, 0b and 0c and the NVDA passes ran on it on 2026-11-30. Every number below was measured unless it says "by reading". Status: phase 2, the build, on `main` f46dfe88 (CB-45b and CB-43 merged; since da29bf10 only `QuickSwitcherViewModel.cs` changed under `apps/slate-windows/src`, so the line references below still hold for the files this chunk edits). The lead's rulings are recorded next and govern where the draft below differs.

## Rulings (the lead, 2026-11-30, after taking Call 1 to the owner)

1. **Call 1, the owner's answer, verbatim: "Refresh where the keys are not (Recommended)".** Option B: with the keys on Close or Open source the card follows the change at once, with nothing said; with the keys inside the card it waits until they leave; a target that is gone shows core's unavailable text with Open source kept. No new sentence. Option A is not a fallback the build may take: if B proves unbuildable, the build stops and tells Principal V.
2. **Call 2:** a popover the keys are not in still closes on an outside change (rule A).
3. **Call 3:** the reload carries the popover into the new coordinator through its own four writers, silently, with its own keys flag, for the rescan's same-item replace and `ReseatMissingTabs` only. Both re-seats were designed and not trialled: each has a fact, red first (F5b, F5c).
4. **Call 4:** a preview still loading is asked for again from the embed as the note has it now.
5. **Call 5, accepted:** the queued request's watcher sentence is held and its counts are not carried, as under every sheet; recorded in contract 40 and on the owner's-eye list.
6. **Call 6:** contract 40 is appended only, after CB-45b's R-9 addendum and AR-84 (both on main since fd9d3cb5), with a dated correction under CB-38b's section naming the bullet it replaces.
7. **Call 7:** find 1 (the silent Tab stop on the embed card's own view) goes to #1955; not fixed here.
8. **Call 8, fixed here.** Open source and Jump to source check the target first (core's `CanonicalPath` on the pool, back at Input priority). A target that is gone is not opened; the card turns to core's unavailable outcome and the existing `EmbedPreviewUnavailable` sentence is said. A nested card's Jump to source on a gone target says the same sentence for the nested target, with the card unchanged; that is a new construction site, so contract 38's ledger gains its generated row (`python scripts/a11y_trigger_ledger.py --write`, then `--check`). The phrase is recorded base and head, a #1954 line is added, and it is on the owner's-eye list. The press and the refresh name the same target text (the trial's press dropped the heading; the build settles one reason for both).
9. **Call 9:** no gate journey; core's real watcher stays in the NVDA pass.
10. **Call 10:** size L.
11. **Call 11:** the PR closes #1665 (`Closes #1665`).
12. **Call 12, admitted as §6 exceptions:** `EditorInteractionPopoverHost.cs`, `EditorEmbedPreview.cs`, contract 38's one generated row, and the new `EditorPopoverOutsideChangeTests.cs`. CB-38b's one shared rule for "the keys are in the popover" stays the single rule; the keys-in-the-card signal builds on it and does not fork it. Any other non-test file is a stop-and-ask.
13. **The four routes without a fact of their own** (core's watcher delivery, the feed's rename, a stale tab in a run, a Slate-owned Modified) are accepted as covered by the fact that drives their mechanism; each is named below and under "not delivered" in the PR body.
14. **Found on the way 3 is withdrawn:** it is #2115; Principal V comments there.

**The owner's-eye list (the PR body carries it):** the card follows silently where the keys are not; a card the keys are inside waits until they leave; a target that is gone shows core's unavailable text with Open source kept, and its press says the unavailable sentence and opens nothing; the queued request's sentence is held on return (a reader returning to Slate inside the popover hears no "Files refreshed" for changes made while away); a nested Jump to source on a gone target says the unavailable sentence for the nested target.

## Goal

While the keys are inside an open editor popover (Ctrl+E's embed preview, Ctrl+Enter's citation popover, or a hovered citation's popover a reader has moved into), a change the reader did not make with the keys there leaves the popover open and the keys on the element they were on: a Watcher, Foreground or Refresh run, the change feed of a Slate write, a clean tab's reload of the note, a missing note's re-seat, another writer's bytes adopted, a same-path peer mirrored, a task toggle's splice, a rename or delete of the note or of what it embeds, a property write's failed read-back, an unspliced task toggle, and a watcher request queued while the window was away. The watcher's sentence is then held, as under every sheet. A preview still loading is asked for again from the embed as the note has it now, and lands as a preview does. What a card shows afterwards is Call 1 (recommended: it follows its target only where the keys are not). A popover the keys are not in closes as it does today (rule A).

## Step 0, as run (main da29bf10, 2026-11-30)

A probe, `Cb38cStep0ProbeTests` (untracked; copy in `step0\`), 39 cases, then 3 more. The bench is the shipped window opened on a fixture vault through the lifecycle's real open (`WelcomeShell`): the file-change listener and the change feed are live, and core's watcher is live for the one case that lifts `VaultWatcherSwitch`. Ctrl+E and Ctrl+Enter are real key events raised on the editor's text area; the window's activation goes through `WindowActivation` (`GoAway`, 2.3 s away, `ComeBack`); a Watcher run is `RescanAsync(RescanReason.Watcher)`, the call `HandleExternalChange` makes (the watcher's cooldown flag does not apply to Watcher). Recorded per case: every keyboard focus change in the shell, every line the window posted (the announcer's `PostedForTests`, chained), every open-state change of the tab's popover on the old and new coordinator, the coordinator swap, the status line, and each answer the lifecycle's modal read gave (`ModalSurfaceOpen` wrapped, behaviour unchanged). No private field was read or written. Raw: `step0\probe-full1.txt` (the 39), `step0\probe-main2.txt` (the 3), summary `step0\summary-main.txt`.

The keys on the popover's Close after a real Ctrl+E, unless the row says otherwise. "Body" is the card's first stop, the expander header named "Embedded section: Destination from target.md".

| Route | The popover | The keys afterwards (focus changes) | The coordinator | What was posted (the modal read) |
|---|---|---|---|---|
| A Watcher run after another program wrote `other.md` (Close, body, citation, a hovered popover focused in) | closes 3 to 85 ms after the run starts | the editor's `TextArea` (1) | same | "Files refreshed. 1 new or changed, 0 removed." (False) |
| The same, from core's real watcher | closes 4.9 s after the write | `TextArea` (1) | same | the same (False) |
| A Watcher run with nothing changed | closes | `TextArea` (1) | same | nothing (no change to say) |
| An explicit Refresh, nothing or `other.md` changed | closes | `TextArea` (1) | same | "Files refreshed. No changes." or "... 1 new or changed, 0 removed." (not read: Refresh is not gated) |
| A Foreground run (forwarded past the 5 s cooldown) | closes | `TextArea` (1) | same | nothing |
| A real activation, nothing queued | stays (CB-38b) | Close (1, the restore) | same | nothing; no run |
| A watcher request queued while the window was away (Close, citation) | closes 4 ms after the return | Close, then `TextArea` (2) | same | "Files refreshed. 1 new or changed, 0 removed." (False) |
| A clean tab's reload: another program wrote `source.md` (Close, body, citation, loading) | the layer collapses: the new coordinator's popover is closed | `TextArea` (1), 1 ms after the post | replaced; the old one disposed, still saying open | posted at 13 ms with the keys still on Close (False: the host's session is the new, closed one) |
| Another program wrote `target.md` only (Close, body) | closes | `TextArea` (1) | same | posted (False) |
| Another program renamed `source.md` | closes; the tab is marked missing (an outside rename is Deleted + Created, AR-8) | `TextArea` (1) | same | "Files refreshed. 1 new or changed, 1 removed." (False) |
| Another program deleted `source.md` | closes; the tab is marked missing | `TextArea` (1) | same | "Files refreshed. 0 new or changed, 1 removed." (False) |
| Another program renamed or deleted `target.md` | closes | `TextArea` (1) | same | posted (False) |
| Another tab's save of `target.md` (the change feed of a Slate write: `HandleFileChange`) | closes 49 ms after the save starts | `TextArea` (1) | same | "Saved target.md." only; the funnel speaks nothing |
| Another writer's bytes adopted (`RebaselineToRead`, CB-9b's catch-up; Close, body) | closes at 2 to 9 ms | `TextArea` (1) | same | nothing |
| A same-path peer in another split group adopts another writer's bytes, mirrored | closes | `TextArea` (1) | same | nothing |
| A same-path peer's edit, mirrored | closes; the tab is dirty | `TextArea` (1) | same | nothing |
| A task toggle through the tab (`ToggleTask`, the Tasks panel's route) | closes at 137 ms (the splice) | `TextArea` (1) | same | "Task completed." |
| Ctrl+S from Close | stays | Close (0) | same | "Saved source.md." A clean tab's save writes nothing (`WorkspaceViewModel.cs:1169-1175`), so no file change follows, and a preview needs a clean tab (`EditorInteractions.cs:1015-1022`). |
| A preview still loading (its resolve parked), a Watcher run with nothing changed (Close, the loading body) | closes; the request is retired; nothing publishes after the park is released | `TextArea` (1) | same | nothing |
| A watcher run with the palette open over the popover | closes under the palette | the palette's Escape lands them in `TextArea` (2 in all) | same | nothing (True: the palette) |
| Control, rule A: the keys out by Ctrl+Alt+Right (the right pane) or a hovered popover with the keys in the editor | closes | where they were (0) | same | posted (False) |
| Control: Ctrl+E on a dirty tab | no popover | the editor | none | "Save source.md before using this interaction." |

So every route closes a popover the keys are in, drops the keys into the editor in one focus change, and, because the run closes the popover before it posts, the modal read answers False and the watcher's sentence is spoken. The reload is the one route that answers False with the keys still on Close: the host already holds the new, closed session.

Also measured on main: Tab from Close visits Open source, then `EditorEmbedPreviewView` itself (no automation peer: UI Automation reports the window, and NVDA says nothing there; find 1), then the expander header, the card's content box, "Jump to source: target.md", and Close again.

## Step 0b: the design as trial patches

Two trial patches, measured with the same probe against main's code, kept as `step0b\vS.patch` and `step0b\vR.patch` and never committed. Main's sources were restored after (git status shows only the untracked probe).

- **vS (survive, carry, ask again).** `EditorInteractions.cs`: `InvalidateExternalState` and `EditorSession_HighlightInvalidated` keep the popover while `IsPopoverOpen && _popoverHoldsTheKeys` (CB-38b's bridge), dropping the caches as before; a preview still loading keeps its link and source line and is asked for again a dispatcher turn later. `WorkspaceViewModel.cs`: a rescan's same-item `ReplaceItem` takes the old coordinator's popover (title, body, name, image, card, source path, hovered offset, a loading link) before it disposes it, and hands it to the new coordinator after `InitializeEditorSession()` and before `OnPropertyChanged(nameof(EditorInteractions))`.
- **vR (vS, and the card refreshed).** After an outside change, an embed card the keys are in is resolved again from the note as it is now and, when what it resolves to differs (title, name, and a structural signature of the card), replaced in place with nothing said.

Raw: `step0\probe-vS1.txt`, `step0\probe-vS2.txt`, `step0\probe-vR1.txt`; summaries `summary-vS.txt`, `summary-vR.txt`. vS passed 39 of 39 and 2 of 2, vR 41 of 41.

| Route | main | vS | vR |
|---|---|---|---|
| Watcher run (other.md; Close, body, citation, hovered focused in; core's real watcher) | closes; keys to `TextArea` (1); sentence posted | stays; keys where they were (0); modal read True; nothing posted | same as vS |
| Watcher, Foreground, Refresh with nothing changed | closes (1) | stays (0); Refresh still says its sentence | same as vS |
| Queued while away, the return | closes (2); posted | stays; keys back on Close (1, the restore); modal read True; nothing posted | same as vS |
| Clean tab's reload (Close, body, citation) | collapses (1); posted | stays; coordinator replaced, old disposed; keys on the same element (0); modal read True at the post; nothing posted | same as vS |
| Rename or delete of the note | closes (1) | stays (0); the tab is marked missing; nothing posted | same as vS |
| `target.md` changed (Close; body) | closes (1) | stays (0); the card still shows the old section | stays; the card shows the new section; Close: 0 focus changes; body: the keys land on the new card's first stop (1) |
| `target.md` renamed or deleted | closes (1) | stays (0); the old card and Open source stay | stays (0); the body becomes core's unavailable sentence and Open source hides |
| Open source pressed right after `target.md` was deleted | unreachable (closed) | the tab navigates in place to `target.md` and posts "Could not reopen target.md: The system cannot find the file specified. (os error 2)" (High); keys to `TextArea` | the same when pressed within the ~25 ms before the refresh lands (the probe pressed it at 7 ms; find 2) |
| Adopted bytes, a peer's adopt or edit mirrored, a task toggle's splice | closes (1) | stays (0); the toggle still says "Task completed." | same as vS |
| Change feed: another tab's save of `target.md` | closes (1) | stays (0) | stays; the card refreshes |
| Loading, Watcher run (Close; loading body) | closes (1); nothing publishes | stays; asked again; resolves; its sentence once, "Embed preview for target. Embedded section: Destination from target.md."; Close kept (0); loading body: the keys land on the card's first stop (1, CB-38b's swap landing) | same as vS |
| Loading, reload | collapses (1) | stays; the new coordinator asks again and resolves; the sentence once (0) | same as vS |
| Palette over the popover, a watcher run, then Escape | the popover closes under it; Escape lands the keys in `TextArea` | stays; Escape gives the keys back to Close | same as vS |
| Controls: keys out, a hovered popover with the keys in the editor | closes; keys stay; posted | unchanged from main | unchanged from main |

The trials ran the probe only; neither ran the census or the trigger ledger, which step 0c did (R1).

## Step 0c: the red team's questions, measured (2026-11-30)

A third trial, **vB** (`step0b\vB.patch`, never committed), built on vS's keep with the red team's fixes: the presentation as its own record; the carry through the popover's own writers with nothing said and its own keys flag (an environment switch, read only by the trial, turned the flag off for R2's control); the follow in the note as it is now (R3); option B's refresh (compared by record, structure, text and pixels; deferred while the keys are inside the card; Open source kept on an unavailable refresh; the expansion kept across a rebuild); Call 8's check on Open source and Jump to source; requests through `_embedResolve`, span-keyed and counted by `IsBackgroundIdle`. It touches four files: `EditorInteractions.cs`, `WorkspaceViewModel.cs`, `EditorInteractionPopoverHost.cs` (the keys-in-the-card signal) and `EditorEmbedPreview.cs` (the expansion). Run in one hold of the desktop lock by `step0c\run-0c.ps1` (02:16:13 to 02:21:18), main restored and built at its end; results in `step0c\run-0c.txt`, raw in `step0c\`.

**a. The census and the trigger ledger (R1).** `dotnet test --filter FullyQualifiedName~EmbedPreviewTitleCensus` (76 facts; it reads the sources, so each variant's sources were swapped in) and `python scripts/a11y_trigger_ledger.py --check` (which builds the test project):

| Variant | `EmbedPreviewTitleCensus` | `--check` |
|---|---|---|
| main | 76 of 76 | current, 244 keys |
| vS | 73 of 76: `TheTitleSinkPopulationIsPinned` (the carry's fifth writer of the header and the name) and two of `AValueNamedLikeAnInlineIsNotInlineText`'s planted rows, which fail with it | current |
| vR | 71 of 76: the same three, `ThePreviewSpeaksNamesAndTitlesItFromWhatItResolvedTo` (a second `EmbedPreviewShown`) and `EveryTitleSinkReceivesCoresTitleAlone` (a header composed outside the locator) | stale: `EmbedPreviewShown` and `EmbedPreviewUnavailable` each gain a site, `PublishRefresh@1` |
| vB | 76 of 76 | current, 244 keys |

So a carry and a refresh that present through the four existing writers with a silent flag keep the census green and the ledger unmoved, with no census change; neither `EmbedPreviewTitleCensus*.cs` nor doc 38 is edited.

**b. A reload under a surface over the popover, with and without the carry's own keys flag (R2).** The palette open over the popover, another program writes `source.md`, a Watcher run, then the palette's Escape:
- main: the new coordinator's popover is closed; the palette's Escape lands the keys in `TextArea`.
- vB without the flag: the carried popover opens, and the same run's resync closes it 3 ms later (`IsPopoverOpen False` at 622 ms, the coordinator replaced at 619 ms); the palette's Escape lands the keys in `TextArea`.
- vB with the flag: the popover stays; the modal read True; nothing posted; the palette's Escape gives the keys back to Close.

**c. Follow the embed in the note as it is now (R3).**
- Another program renames `target.md` to `renamed.md` and rewrites the embed to `![[renamed#Destination]]` while the window is away; the return. main: closes, the keys in `TextArea` (2 focus changes), "Files refreshed. 2 new or changed, 1 removed." vB: stays; the card names `renamed.md` ("Embed preview for renamed. Embedded section: Destination from renamed.md."), Open source opens `renamed.md`; 1 focus change (the restore onto Close); nothing posted.
- The embed's line removed: main closes. vB: stays and keeps the card it showed; no request is made (the follow finds no embed).
- Two lines inserted above the embed: main closes. vB: stays; the header says "source line 8"; the keys stay on Close (0 focus changes).

**d. Option B (Call 1), trialled.**
- The keys on Close, the shown section changed: the card shows the new section; 0 focus changes; nothing posted.
- The keys in the card's content box, the section changed: 1.5 s later the card is unchanged and the keys are on the same box; the keys moved to Close (the reader's move): the card shows the new section at once; that one focus change is the reader's own. The keys on the card's header (also inside the card): the card unchanged, the keys on the same header, 0 focus changes.
- The reader collapsed the card's expander, the section changed: the rebuilt card's expander is a new element and still collapsed.
- `pic.png` (embedded as an image) changed to another colour: the card's picture changed (pixel hash 896032802F72 to 4814092EEEDB); 0 focus changes; main closed the popover.
- `target.md` deleted, the keys on Close: the card becomes core's unavailable text ("Embed preview for target. Target not found: target.") 33 ms after the run, Open source still shown; 0 focus changes. Open source pressed: it does not navigate; "Embed preview for target. Target not found: target." posted at High; the tab is still `source.md`.
- A preview still loading when a Watcher run with nothing changed lands: the first vB run left it on its loading body after the park was released, because the follow took the request in flight for its own while the run had moved the session's interaction generation, so that request's publication was refused. With the follow comparing the whole request key (generation included) and the carried replay's key given Ctrl+E's span shape (R20), the fixed vB (`step0c\run-vB2.ps1`, 02:39:54 to 02:44:10, with the NVDA pass below) resolved it: "Embed preview for target. Embedded section: Destination from target.md." once; the keys on Close kept, or, from the loading body, landed on the card's first stop (1). The fixed vB also passed the census (76 of 76), `--check` (current), the step 0c cases (11 of 11) and the regression subset (30 of 30: every in-scope route of step 0b kept the popover and the keys; the controls closed as on main).

**e. A Foreground run that found a change, the keys in the popover (R8).** main: closes; "Files refreshed. 1 new or changed, 0 removed." posted. vB: stays; the same sentence posted (only Watcher runs pass the modal gate, `VaultLifecycleViewModel.Rescan.cs:1132-1141`, as the code says).

**f. The base NVDA phrase with the keys on Open source for the reload (R16).** A fresh pass on main (`nvda\logs\base2-steps.txt`, 02:32 to 02:33, the session's first watcher sentence): the keys on Open source ("Open source, button"), another program writes `source.md` at 02:33:08.436; at +1.17 s "source.md editor, document, link, ![[target#Destination]]", then "Files refreshed. 1 new or changed, 0 removed."; the popover closed, the keys in the editor.

The probe's two step 0c cases that need the popover open after the change ("expansion-kept" and "target-only-then-leave") fail their premise on main, where the change closes the popover.

## NVDA (2026-11-30, NVDA 2026.3.1, OneCore voice; the speech from its log)

Each pass under the desktop lock, launched by `scripts/windows/launch-for-field-pass.ps1 -Root` on a vault of its own (`nvda\vault-*`: source.md with the embed and a citation, target.md, other.md, 50 filler notes), outside writes made from PowerShell so core's real watcher ran each Watcher run. Steps: `nvda\logs\base-steps.txt`, `trial-steps.txt` (vS), `refresh-steps.txt` (vR), `base2-steps.txt` (main again) and `optionb-steps.txt` (the fixed vB), with a raw log per step.

**Base (main da29bf10).**
1. Ctrl+E on the embed: "Close, button", "Embed preview for target. Embedded section: Destination from target.md."
2. The keys on Close, another program writes `other.md` (00:36:21.888): at +1.11 s "source.md editor, document, link, ![[target#Destination]]", then 4 ms later "Files refreshed. 1 new or changed, 0 removed."; the popover closed, the keys in the editor. This is the spot check's base.
3. The keys on Open source, another program writes `target.md` 22 s later: the editor line only; the popover closed. The sentence was held by the watcher's 60 s spacing (`WATCHER_SENTENCE_SPACING_MS`), not by the popover.
4. The keys on Close, another program writes `source.md` (the reload): "Files refreshed. 1 new or changed, 0 removed.", then the editor line.
5. The keys on Close, Alt+Tab to the pass's own window, `other.md` written, Alt+Tab back: the window's title, "Workspace tabs, tab control", "source, tab, selected, 1 of 1", the editor line, "Files refreshed. 1 new or changed, 0 removed."
6. Ctrl+Enter on the citation ("Citation: doe", "Close, button"), then `other.md` written: "source.md editor, document, A citation, link, [@doe], here.", then "Files refreshed. 1 new or changed, 0 removed."

**The vS trial (head as this spec proposes it, content kept).**
1. The keys on Close, `other.md` written (the session's first watcher sentence, so the spacing did not hold it): nothing; the keys on Close, the popover open. Tab: "Open source, button".
2. The keys on Open source, `source.md` written (the reload): nothing; the keys still on Open source; Shift+Tab: "Close, button".
3. Away and back with `other.md` written while away: the window's title, "Workspace tabs, tab control", "source, tab, selected, 1 of 1", "Close, button"; no sentence.
4. Escape: "source.md editor, document, link, ![[target#Destination]]" (the caret kept its line through the reload).

**The vR trial (the card refreshed).**
1. The keys on Close, the shown section changed in `target.md`: nothing.
2. The keys in the card's content box, the section changed again: at +1.07 s "Embedded section: Destination from target.md, grouping, expanded" (the keys landed on the new card's first stop).
3. The keys on Open source, `target.md` deleted: at +1.04 s "Close, button" (Open source hid and the keys landed on Close); the dialog's name became "Embed preview for target. Target not found: target#Destination.", which NVDA did not say; Tab: "Preview content, edit, read only, Embed preview for target. Target not found: target#Destination."
4. Tab from Open source once stopped on `EditorEmbedPreviewView`: NVDA said nothing, and UI Automation reported the window as focused (find 1, the same stop as main's).

**Base again, the keys on Open source for the reload (R16; `base2-steps.txt`).** "Open source, button"; another program writes `source.md` (02:33:08.436, the session's first watcher sentence): at +1.17 s "source.md editor, document, link, ![[target#Destination]]", then "Files refreshed. 1 new or changed, 0 removed."; the popover closed, the keys in the editor.

**The fixed vB trial, option B (`optionb-steps.txt`).**
1. The keys on Close, the shown section changed in `target.md`: nothing. Tab to the card's content box and Down twice: "The first line, changed by another program." (the card had followed).
2. The keys in the card's content box, the section's second line changed: nothing. Down: " / The second line under the destination heading." (the card did not change under the keys).
3. Shift+Tab three times to Open source: "Embedded section: Destination from target.md, grouping, expanded", then nothing (the card's own view, find 1), then "Open source, button"; nothing else was said as the card followed behind.
4. Tab three times back into the card and Down three times: "The first line, changed by another program.", then " / The second line, changed too." (the card had followed once the keys left it).
5. The keys on Open source, `target.md` deleted: nothing; the keys stay on Open source; the dialog's name became "Embed preview for target. Target not found: target#Destination.", not said.
6. Enter on Open source: at +30 ms "Embed preview for target. Target not found: target."; no navigation; the keys stay on Open source. Tab: "Preview content, edit, read only, Embed preview for target. Target not found: target." (The press's sentence names the link's target without its heading, the refresh's with it: one reason to build, the build's to settle.)
7. Escape: "source.md editor, document, link, ![[target#Destination]]".

`%LOCALAPPDATA%\Slate` was backed up before the passes (`appdata-backup`, 48,156 files) and its listing (path, size, write time) matched the snapshot taken before step 0 after every probe run and every pass, the second draft's included: 0 differences.

## The drift check (claims against da29bf10)

| Claim | Where it was made | On main |
|---|---|---|
| `InvalidateExternalState` and its 8 callers, `EditorInteractions.cs:1436` | §5's row | Holds. The method is `:1412-1439`; `:1435` is `RetireEmbedRequest()`, `:1436` is `ClosePopover(requestFocus: false)`. 8 call sites: `WorkspaceTabViewModel.Properties.cs:199` (`AdoptAnotherWritersRead`), `:269` (`MarkPropertyStale`); `WorkspaceViewModel.cs:838` (`RetargetPath`), `:880` (the tab's wrapper), `:2178` (`ReconcileAfterExternalTaskWrite`), `:4594` (`InvalidateModifiedPath`), `:4624` (`InvalidateAllInteractionStates`); `WorkspaceViewModel.Rescan.cs:837` (stale tabs). |
| `ReplaceItem`, `WorkspaceViewModel.cs:726-728` | §5's row; #1665's comment; CB-38b's spec | Moved by 3 (CB-26's `ClearCalloutFolds`, `:716-719`, only on an item change). `ReplaceItem` is `:699-811`: the coordinator disposed `:729`, nulled `:731`, the session disposed `:732`, the new ones at `InitializeEditorSession()` `:771` (`:2306-2320`), `OnPropertyChanged(nameof(EditorInteractions))` `:805`. |
| `HighlightInvalidated`, `EditorInteractions.cs:4289-4299` | §5's row | Holds (`:4289-4300`). Raised by `AvalonDocumentBufferSession.Document_Changed` (`:705-735`, the raise at `:734`) on every document change. |
| `RetireEmbedRequest`, `EditorInteractions.cs:1435` | §5's row | Holds (the call); the method is `:1554-1562`. |
| `ServeWatcherRequestOnActivation`, `VaultLifecycleViewModel.Rescan.cs:266-275`; the join `:149-154` | §5's row | Holds. |
| `AdmitWatcherSentence`, `VaultLifecycleViewModel.Rescan.cs:1154` | §5's row; #1665's comment; CB-38b's spec | Holds: the method `:1152-1167`, the modal read `:1154`; its caller `PostRescanOutcome` `:1132-1141` gates Watcher runs only. |
| `ClosePopover(requestFocus: false)` `:1387`; `RetireEmbedRequest()` `:1386`; `HighlightInvalidated` `:4240-4250` | #1665's comment (written before CB-38b's merge) | Each moved by 49 (CB-38b): `:1436`, `:1435`, `:4289-4300`. |
| "a watcher request queued while the window was away ... (`ServeWatcherRequestOnActivation`, `VaultLifecycleViewModel.Rescan.cs:149-154`)" | #1665's comment | `:149-154` is the join into the foreground request; the method is `:266-275`. |
| `IsPopoverOpen`, `EditorInteractions.cs:689` | CB-38b's spec | `:690-710`. |
| The popover layer, `WorkspaceTemplates.xaml:877-960`; the loading body `:929-941` | CB-38b's spec | Hold (`:877-961`; `:929-941`). The layer's `Visibility` binds to `EditorInteractions.IsPopoverOpen` (`:880`), and the host's `InteractionSession` to `EditorInteractions` (`:889`), so a new coordinator whose popover is closed collapses the layer. |
| CB-38b's one rule: `TheKeysAreAway` `:218`, `PopoverHolding` `:349-355`, `KeysAreInAnOpenPopover` `:324-329`; the bridge `PopoverKeysEntered` `:1235`, `PopoverKeysLeft` `:1248` | Principal V's notes | Hold (`EditorInteractionPopoverHost.cs:218-221`, `:349-350` and `:355-389`, `:324-330`; `EditorInteractions.cs:1235-1241`, `:1248-1260`). |
| The rescan's resync drops the caches on every run, `WorkspaceViewModel.Rescan.cs:919` | Principal V's notes | Holds: `ReSyncDependentsAsync` (`:912`) calls `InvalidateAllInteractionStates()` first, every run, and its remarks say the shell gate's citation popover relies on that drop. |
| The modal predicate the lifecycle reads | #1665's body (`MainWindow.xaml.cs:160` feeding `:1093`) | Now `MainWindow.xaml.cs:190` (`OpenModalSurface is not null \|\| ComponentDispatcher.IsThreadModal`), installed at `:196`; the lifecycle's read is `VaultLifecycleViewModel.Rescan.cs:1154`. |
| Contract 40's CB-38b R-9 addendum: a queued watcher request "closes the popover like every outside change, and speaks its sentence" | contract 40, line 31 | Holds on main (step 0). This chunk amends it. |
| "the pending Ctrl+E is still dropped" by `InvalidateExternalState` | this spec's first draft (R21) | Wrong: only `HighlightInvalidated` cancels it (`EditorInteractions.cs:4293`); `InvalidateExternalState` (`:1412-1439`) never did. Corrected in Design 1. |

## The routes, complete (main da29bf10)

Every path that closes an open editor popover or replaces its coordinator. "Outside" is in scope; "the reader's" is unchanged.

**Closes in `EditorInteractions.cs`.**

| Site | Reached from | Class |
|---|---|---|
| `ClosePopoverCommand` (`:671-673`, `ClosePopover(requestFocus: true)`) | the Close button (`WorkspaceTemplates.xaml:956`); the host's Escape (`EditorInteractionPopoverHost.cs:429`); the editor's Escape (`SlateTextEditor.cs:256-263`, keys in the editor); the window's Escape binding (`MainWindow.xaml:111`, #2097) | the reader's |
| `OpenEmbedSource` (`:4258-4262`) | Open source (`:4248`); a nested card's source button (`EditorEmbedPreview.cs:185`) | the reader's |
| `CloseHoveredCitation` (`:1192-1205`) from `CitationCloseTimer_Tick` (`:1207-1221`) | the pointer leaving a hovered citation (stands down while the keys are in it, CB-38b) | the hover's own life |
| `CloseTransientUi` (`:1342-1351`) | `EditorSurfaceChanged` (`:934-942`, from the reading toggle, `WorkspaceViewModel.cs:489`); `WorkspaceTabViewModel.Deactivate` (`WorkspaceViewModel.cs:1500`), from a group's active-tab change (`:2500`) and the active group's change (`WorkspaceViewModel.Layout.cs:45`) | the reader's: Ctrl+Shift+E, the tab and split chords, a Files selection opening a transient tab (measured: a focus on a Files row closed it this way), a navigation. By reading, no outside change makes the popover's tab inactive: the rescan closes only Base tabs (`WorkspaceViewModel.Bases.cs:1098`, `:1736`), and a group's active-tab change deactivates only that group's tab. |
| `InvalidateExternalState` (`:1412-1439`; `:1435-1436`) | the 8 call sites in the drift table: a Slate write the reader did not make, adopted (`Properties.cs:199`); a property write's failed read-back (`:269`); a rename, Slate's (`VaultLifecycleViewModel.FileChanges.cs:42` > `WorkspaceViewModel.RetargetPath(old, new)` `:3740`) or the feed's (`WorkspaceViewModel.Rescan.cs:272`) or a re-seat's respelling (`:656`, `:716`, `WorkspaceViewModel.cs:3854`); a landed but unspliced task toggle (`:2178`); a stale clean or dirty tab in a run (`Rescan.cs:837`); a Slate-owned Modified (`FileChanges.cs:49` > `:4594`); every Slate-owned change (`FileChanges.cs:64` > `:4624`); every rescan run of every reason (`Rescan.cs:919` > `:4624`) | outside |
| `EditorSession_HighlightInvalidated` (`:4289-4300`) | every `Document.Changed`: the reader typing, undoing or replacing in this editor (the keys are in the editor, so a popover there does not hold them: rule A); another writer's bytes (`AvalonDocumentBufferSession.ReplaceAsSavedBaseline` `:323`, from `Properties.cs:226`); a same-path peer's state (`SynchronizeFromPeer` `:355`, from `WorkspaceViewModel.cs:923`) or edits (`ApplyPeerEdit` `:471`, from `:954`); a task toggle's splice (`WorkspaceViewModel.cs:2085`); the `Text` setter (`:614`) | outside while the popover holds the keys (below) |
| `RetireEmbedRequest` (`:1554-1562`) with the popover still open | `InvalidateExternalState` (`:1435`), `HighlightInvalidated` (`:4292`), `Dispose` (`:1335`, from `ReplaceItem`) | outside |

**Coordinator swaps** (`_editorInteractions` replaced; the old one is disposed still saying open, the new one is closed).

| Site | Reached from | Class |
|---|---|---|
| `ReplaceItem` (`WorkspaceViewModel.cs:699-811`) through `ReplaceItemWithReadText` (`:2361-2390`) | `ReloadKeepingCaretLine` (`WorkspaceViewModel.Rescan.cs:1422-1439`, from `:845`: a clean tab's reload in a run); the run's re-seat of a missing tab (`:719`) | outside |
| `ReplaceItem` from `ReseatMissingTabs` (`WorkspaceViewModel.cs:3856`) | a Slate-owned Created or Renamed brings a missing tab's file back (`FileChanges.cs:58-61`) | outside (reachable once a deleted note's popover survives) |
| `ReplaceItem` through `ReloadKeepingQueuedSave` (`:823-830`) | a History restore admitted (`WorkspaceViewModel.History.cs:404`, `:726`); a template's sweep (`WorkspaceViewModel.Templates.cs:289`) | the reader's (from a panel or a surface opened over the popover) |
| `ReplaceItem` from `ReloadOpenTabFromDisk` (`History.cs:378`) | a History restore | the reader's |
| `ReplaceItem` with another item (`WorkspaceViewModel.Layout.cs:370`) | a navigation in place: Quick Open, the palette's History Back, a link (CB-38b row 5) | the reader's |
| The tab's `Dispose` (`WorkspaceViewModel.cs:1459-1482`) | closing the tab; the workspace's dispose | the reader's |

**The watcher request queued while away** closes nothing itself: `ServeWatcherRequestOnActivation` (`Rescan.cs:266-275`) starts a Watcher run on return when the route forwarded no Foreground request (with the keys in the popover it forwards none, CB-38b), and that run's resync closes the popover (`:919`). Under every sheet the same run happens and its sentence is held.

**Which document changes count as outside.** While the popover holds the keys, the reader cannot be typing, undoing or replacing in that editor, so every change to its document is outside: measured, another writer's bytes, a peer's adopt or edit mirrored, and a task toggle's splice. A change while the keys are anywhere else falls under rule A and closes the popover as today. The rule is the coordinator's own `_popoverHoldsTheKeys`, so no source has to be told apart.

**Reachability with the keys in the popover (R15).** The probe drove some routes programmatically. Which a reader meets with the keys in the popover:
- Reached by any reader: every rescan route (another program's write, rename or delete; a queued request at the return), a clean tab's reload, the change feed of a Slate write already under way (a save, a property write, a Bases edit, a rename's link rewrite started before the popover opened), and a Slate-owned re-seat.
- Reached only by a program or by UI Automation acting without moving the keys: a same-path peer's edit (a reader's own keys would be in the peer, so rule A would already have closed this popover), and a task toggle through the tab (from the Tasks panel the keys would have left the popover; a screen reader's Invoke on a Tasks row without moving focus reaches it).
- A peer's edit leaves the popover open on a dirty tab. The answer (Design 4): the card keeps what it shows; a loading preview is asked for again against the saved note, as the link cache describes the saved file.

## Design

Builds on CB-38b's one rule for where the keys are and does not fork it: the host's `ReadTheKeys` (`EditorInteractionPopoverHost.cs:163-206`) reads `TheKeysAreAway` and `PopoverHolding` and tells the coordinator through `PopoverKeysEntered`/`PopoverKeysLeft`, which set `_popoverHoldsTheKeys`. That flag stays set while the keys are away from the window or in a surface opened over the popover, and clears on close (measured: the queued and under-palette rows).

1. **The rule.** `InvalidateExternalState` and `EditorSession_HighlightInvalidated` keep an open popover that holds the keys (`IsPopoverOpen && _popoverHoldsTheKeys && !_disposed`). Every cache still drops (R-9: the editor caches drop on every run, and the gate's citation popover relies on it); the pending hover is still dropped, the pending Ctrl+E is still cancelled where it is today (only `HighlightInvalidated` cancels it, `:4293`; `InvalidateExternalState` never did), and math ranges still refresh. A popover the keys are not in closes as today (rule A, Call 2).
2. **What the popover presents is a record of its own** (`_presentation`: the kind, loading, card, unavailable or citation; the embed's link, its source line and its span; the outcome shown; a citation's offset, its preview and whether it was hovered). It is set by the four members that write the popover's header and name (`PreviewEmbed`, `PublishEmbedPreview`, `PresentUnavailableEmbed`, `PresentCitation`) and cleared on close. Loading is its own kind, never inferred from the request key (R7).
3. **The reload: carry the popover into the new coordinator, through the popover's own writers** (Call 3, R1, R2). Scope: a same-item replace while the old coordinator's popover holds the keys, from the rescan (`ReplaceItemWithReadText`: the clean tab's reload and the run's re-seat) or from `ReseatMissingTabs` (a Slate-owned Created or Renamed bringing a deleted note back); every other replace is the reader's and unchanged (R9). The old coordinator hands over its presentation before `_editorInteractions?.Dispose()` (`WorkspaceViewModel.cs:729`). The new one, after `InitializeEditorSession()` (`:771`) and before any `OnPropertyChanged` (`:798-810`):
   - opens its popover with no focus request;
   - sets its own keys flag (the host's re-read against the new session waits and returns while the keys are away or in a surface over the popover, `EditorInteractionPopoverHost.cs:177-182`, `:198-202`, so without this the same run's resync closes the carried popover; step 0c b measures both);
   - presents again through the existing writer for the kind, with nothing said: a card or an unavailable outcome through `PublishEmbedPreview` (the same outcome object, so the card's view keeps its root and the keys stay on its elements), a citation through `PresentCitation` (keeping whether it was hovered), a loading preview through `PreviewEmbed` (which asks for it again);
   - and follows the embed once its links are read (item 4).
   No fifth writer of the header or the name, no second `EmbedPreviewShown`, and the locator keeps its one caller (step 0c a measures the census and the trigger ledger).
4. **Follow the embed in the note as it is now** (R3). After any outside change that keeps the popover, an embed popover follows its embed once the note's link cache publishes (`PublishArtifactCache`): the embed with the same target nearest its old place, else an embed on its old line (a link the rename's rewrite changed), else none. When it is found, a loading preview is asked for again with the found link, line and span; a card or an unavailable outcome is resolved again with them (item 5). When the note no longer embeds what the popover shows, the popover keeps what it shows and stops following it (Call 1 lists the alternatives). A tab made dirty by a mirrored peer edit keeps its card; a loading preview there is asked for again against the saved note (R15). A citation keeps what it shows (R14; its refresh by key is on #1955).
5. **What a card shows after its source changed** is Call 1. *[Superseded in part by round 2 (D2, D3, D7, D8, D11): the signal is the popover's whole content, not the card alone, and the comparison is a hash of core's resolved data, not pixels; and by round 3 (E11): the hash also counts each image's decode outcome. See "The fixes" under round 2 and the round 3 record.]* Recommended: option B, refresh only where the keys are not. The resolved outcome is compared with what is shown (the resolved data as a record, the card's structure and text, each image's pixels); when it differs it is presented through `PublishEmbedPreview` or `PresentUnavailableEmbed` with nothing said, unless the keys are inside the card, in which case it waits until they leave the card (the host tells the coordinator, from a `GotKeyboardFocus` handler and its own focus-within change, whether the keys are inside `EditorEmbedPreviewView`). An unavailable refresh keeps Open source shown, so no button goes off under the keys, and Open source's press answers (item 7). A rebuild keeps each expander's state at the same place in the card (R4).
6. **Every request is one request** (R6, R20): the follow, the ask-again and the refresh go through `_embedResolve`, so `RetireEmbedRequest` and `Dispose` cancel each walk (#1279); each worker is tracked (`TrackWorker`), so the close's drain waits for it; and every request key keeps Ctrl+E's span shape, so a later Ctrl+E on the same embed is recognized. (Build note: the draft also had `IsBackgroundIdle` count a follow still waiting on the links. By reading, no path leaves that wait without other work the predicate already counts: after `InvalidateExternalState` the link load is in flight until the follow runs at its publication, and after a document change the math refresh is pending for 250 ms while the follow runs a dispatcher turn later. So the build leaves `IsBackgroundIdle` unchanged, and the drain fact is that the follow's resolve is a tracked worker.)
7. **Open source and Jump to source check their target first** (Call 8, R13). A press runs `CanonicalPath` (core's filesystem check, "null when nothing exists there") on the pool, never on the dispatcher, and comes back at Input priority: a target that exists is opened as today; one that is gone is not navigated to, and the card turns to core's unavailable outcome through `PresentUnavailableEmbed`, said (the reader pressed a button, so the outcome is owed), with Open source still shown. The same check covers the card's own Jump to source buttons, root and nested (`OpenEmbedSource`, `EditorEmbedPreview.cs:181-191`). As ruled (Call 8): a root target that is gone turns the card unavailable as above; a nested target that is gone is not opened and the existing `EmbedPreviewUnavailable` is said for the nested target, with the card unchanged (a new construction site of the event, so doc 38's generated ledger gains one row). The build settles the reason: the root press presents `TargetNotFound` with the embed's whole target, its anchor included (`ComposeAnchoredTarget`), which is the reason core's resolve gives for a target that is not there (`session.rs`, `TargetNotFound { target }` with the target as written), so the press and the refresh say the same sentence ("Embed preview for target. Target not found: target#Destination."). A nested card's target as its embed wrote it comes from core's `NestedEmbed.RawTarget`, carried on the card's node (`EditorEmbedPreviewNode.NestedTarget`, a property set where nested nodes are built), so the nested sentence names it in both places ("Embed preview for inner. Target not found: inner."). A `VaultException` from the check opens the target as before (the workspace's open says what failed).
8. **The watcher's sentence: no edit.** `AdmitWatcherSentence`'s existing modal read (`VaultLifecycleViewModel.Rescan.cs:1154`) answers True once the popover stays (measured in every in-scope route, the reload's post and the queued return included), so a Watcher run's sentence is held, as under every sheet, and a held sentence does not start the spacing window. During a reload the read sees the new coordinator open, because the carry runs before the property change and the run posts after it.
9. **What still speaks with the keys in the popover** (R8), each unchanged by this chunk: a Refresh's sentence (the reader asked; not gated); a Foreground run's sentence when it found changes (only Watcher runs pass the gate, `:1132-1141`; step 0c e); a property write's failed read-back, "Properties changed on disk, but the editor no longer matches it. Save or reopen the note to reconcile." (High, `WorkspaceTabViewModel.Properties.cs:270-275`); a landed but unspliced task toggle, "Task toggled on disk, but the editor no longer matches it. Reopen the note before editing." (High, `WorkspaceViewModel.cs:2179-2180`); a Slate-owned delete of the note, "{name} is missing from disk. Open editor content was preserved." (High, outside a rescan's silent reconciliation; `WorkspaceViewModel.cs` `InvalidatePath`, by reading); a save's "Saved {name}."; a task toggle's "Task completed."; an asked-again preview's own outcome when it lands (`EmbedPreviewShown` or `EmbedPreviewUnavailable`, High, as any preview's); and Call 8's unavailable sentence on a press.
10. **The queued request** needs nothing of its own: it runs on return as before, keeps the popover, and its sentence is held; its counts are not carried to a later run (R-9's watcher paragraph), as under every sheet (Call 5).
11. **Not changed:** `VaultLifecycleViewModel.Rescan.cs` and `VaultLifecycleViewModel.FileChanges.cs` need no edit (no trial touched either). Every reader's close route in the routes table is unchanged, the History restore and the template's sweep included (R9), and so is the hover's timer.

## Facts (each red first on main's code)

Hosted, on the shipped window opened through the lifecycle's real open (`WelcomeShell`), under the desktop lock, in a new `EditorPopoverOutsideChangeTests.cs`: real Ctrl+E and Ctrl+Enter raised on the editor's text area; the window's activation by `WindowActivation` (WM_ACTIVATE and WM_SETFOCUS, no desktop foreground); the posted lines through the announcer's `PostedForTests` (chained); the modal read through the lifecycle's `ModalSurfaceOpen` (wrapped, unchanged); a Watcher run as `RescanAsync(RescanReason.Watcher)`, the call `HandleExternalChange` makes. No reflection of the facts' own and no private field. Each asserts the popover open, the same element holding the keys (by reference), the focus changes in the shell from the route's start (zero unless the row says otherwise), and no watcher sentence posted.

**Hosted runners (R11).** None of these facts needs the desktop's foreground (the probe ran every case without it): the window is activated by its own messages, the keys move by WPF focus inside one window, and no fact hands the keys to another window, which is what failed CB-38b's first CI run. So none carries #1680's skip. *[Superseded by round 3 (E8): the context menu facts, `ARefreshWaitsWhileTheKeysAreInAContextMenuOnTheCard` (D8) and round 3's `ARefreshWaitsWhileTheKeysAreInAContextMenuOnTheUnavailableBody` and `...OnANestedCard`, call `KeysFirstRecorder.SkipWhereTheDesktopRefusesTheMenu` and skip where the desktop refuses a menu the keys, as on the hosted runners (#1680). The context menu places are measured locally only; the PR body says so.]* Core's real watcher (`VaultWatcherSwitch.Lift`) is not driven by any fact: step 0 saw a run 4.9 s after the write, and a hosted runner's timing is unknown, so that case stays in the NVDA pass, where it ran (the base's and the trials' every watcher step).

| # | Fact | Routes it drives (the routes table's sites) |
|---|---|---|
| F1 | `AWatcherRunKeepsTheReadersElementAndFocus` (theory: Close, Open source, the card's first stop, the card's content box, the citation popover's Close, a hovered citation's popover focused in). AGENTS.md's republish fact | a Watcher run after another program wrote a note; `Rescan.cs:919` > `WorkspaceViewModel.cs:4624` > `:880` > `EditorInteractions.cs:1436` |
| F2 | `EveryRunReasonKeepsThePopover` (theory: Watcher with nothing changed, Foreground with nothing changed and with a change (its sentence posted), Refresh (its sentence posted)) | the same mechanism for each reason; R8's Foreground row |
| F3 | `AWatcherRequestQueuedWhileAwayKeepsThePopover` (`GoAway`, a note written, a Watcher request, `ComeBack`): one focus change, the restore onto Close; the modal read True; nothing posted | `ServeWatcherRequestOnActivation` and its run |
| F4 | `AReloadCarriesThePopoverIntoTheNewSession` (theory: Close, Open source, the card's first stop, the citation, a loading preview; and the palette open over the popover, its Escape giving the keys back to Close): the coordinator replaced and the old one disposed; the host's session the new one; the layer's `IsVisible` true at every sample; the menu stays off | `ReloadKeepingCaretLine` > `ReplaceItemWithReadText` > `ReplaceItem`; R2's palette row |
| F5 | `ARenameOrDeleteKeepsThePopover` (theory: the note renamed and deleted by another program; the target renamed and deleted) | the run's missing paths (`InvalidatePaths`) and the resync |
| F5b | `AMissingNoteBackOnDiskCarriesThePopover` (the note deleted with the popover kept, then written back; a run re-seats it) | the run's re-seat, `WorkspaceViewModel.Rescan.cs:719` |
| F5c | `ASlateOwnedReseatCarriesThePopover` (the note deleted, written back, then `ReseatMissingTabs`, the call the funnel makes on a Slate-owned Created or Renamed, `FileChanges.cs:58-61`) | `WorkspaceViewModel.cs:3856` |
| F6 | `ATextReplacementKeepsThePopover` (theory: another writer's bytes adopted; a same-path peer's adopt mirrored; a peer's edit mirrored; a task toggle's splice) | `Properties.cs:199`, `:226`; `WorkspaceViewModel.cs:923`, `:954`, `:2085`; `HighlightInvalidated` |
| F7 | `TheChangeFeedOfASlateWriteKeepsThePopover` (another tab's save of the target) | `HandleFileChange` > `ApplyFileChangeEffects` > `FileChanges.cs:49` and `:64` |
| F8 | `ALoadingPreviewIsAskedForAgain` (theory: a Watcher run, a reload; the keys on Close and on the loading body): resolves; its sentence once; Close kept, the loading body's keys on the card's first stop | `RetireEmbedRequest` at `:1435` and `:4292`, `Dispose` at `:1335` |
| F9 | `ASlateRenameOfTheNoteKeepsThePopover` (`Workspace.RetargetPath(old, new)`, the call the funnel makes on a Slate-owned Renamed, `FileChanges.cs:42`) | `WorkspaceViewModel.cs:3740` > `:838` |
| F9b | `AnOutsideChangeUnderASurfaceKeepsThePopover` (the palette over the popover, a Watcher run, Escape): the keys back on Close | the resync under a surface |
| F10 | `TheEmbedFollowsALinkRewrite` (another program renames the target and rewrites the link while the window is away; the return): the card names the new target; Open source opens it | R3; `Properties.cs:179`'s rebaseline after a rename's rewrite drives the same follow (named, for the lead) |
| F11 | `ARemovedEmbedKeepsWhatThePopoverShows` (the embed's line removed by another program): the popover open, its card as it was, no request made | R3 |
| F12 | `AMovedEmbedKeepsItsCardAndItsLine` (two lines inserted above the embed): the header names the new line; the card's root is the same object; the keys stay | R3 |
| F13 | `APropertyReadBackFailureKeepsThePopover` (`MarkPropertyStaleAfterAFailedReadBack`): kept; its High sentence posted | `Properties.cs:269` |
| F14 | `AnUnsplicedTaskToggleKeepsThePopover` (`ReconcileAfterExternalTaskWrite`): kept; its High sentence posted | `WorkspaceViewModel.cs:2178` |
| F15 | `ThePopoverTheKeysAreNotInStillCloses` (theory: the keys out by Ctrl+Alt+Right; a hovered popover with the keys in the editor): closes, the keys stay, the sentence posted. Green on main and on head; it pins rule A | rule A |
| F16 | Call 1's facts, for option B: `TheCardFollowsItsTargetWhereTheKeysAreNot` (the target's section changed: the card's text follows, the keys stay on Close, nothing said); `ACardRefreshWaitsForTheKeysToLeaveTheCard` (the keys in the card's content box: the card unchanged and the keys on the same box; the keys moved to Close: the card follows); `AVanishedTargetKeepsOpenSourceAndItsPressAnswers` (deleted: the card unavailable, Open source shown, the keys on it; its press says core's sentence and opens nothing); `AnUnchangedCardIsNotRebuilt` (the same root object and the keys on its elements); `ARefreshKeepsTheReadersExpansion`; `AChangedPictureIsRefreshed`; and, as ruled for Call 8, `ANestedJumpToSourceOnAGoneTargetSaysItsSentence` (the nested target deleted, the root shown: the nested press opens nothing, says `EmbedPreviewUnavailable` for the nested target, and leaves the card's root the same object) | Call 1 B; Call 8 |

Routes without a fact of their own, each named with the fact that drives its mechanism, for the lead to accept (R5):
- **Core's watcher itself** (`OnExternalChange` > `HandleExternalChange`): F1 drives `RequestRescan(Watcher)`, the same call; the watcher's own delivery is plan 43's (its facts), and the NVDA passes ran it.
- **The change feed's rename** (`WorkspaceViewModel.Rescan.cs:272`): it calls `tab.RetargetPath`, which F9 drives; a feed rename needs another Slate session's rename on the same vault.
- **A stale tab in a run** (`WorkspaceViewModel.Rescan.cs:837`, a clean tab under an admitted save or an unvouched read): it calls the tab's wrapper (`WorkspaceViewModel.cs:880`), which F1 and F2 drive through `:4624`.
- **A Slate-owned Modified on the note** (`FileChanges.cs:49` > `WorkspaceViewModel.cs:4594`): the same wrapper, which F7 drives in the same funnel through `:64`.

Windowless, in the coordinator's fact class (`W2EditorInteractionTests`, R6): `AnOutsideChangeKeepsOnlyAPopoverThatHoldsTheKeys` (an open popover that holds the keys, `PopoverKeysEntered`, is kept across `InvalidateExternalState` and a document change, and one that does not is closed); `AFollowsResolveIsTrackedAndCancelledWhereEveryRequestIs` (the follow's resolve is a tracked worker the close's drain waits for, and a close and `Dispose` each cancel its walk, `EmbedResolvesCancelledForTests`); `AFollowedOrCarriedRequestKeepsCtrlEsSpanKey` (after a follow and after a carried reload, Ctrl+E on the same embed is the request shown: nothing asked for, nothing said). A superseded follow was dropped from the list: a follow whose embed is the request in flight keeps it, so there is no second walk to cancel.

Mutations, each turning a fact red: drop the keep in `InvalidateExternalState` (F1); drop it in `HighlightInvalidated` (F6); drop the carry (F4); carry after the property change (F4: the layer collapses, the keys leave); drop the carry's keys flag (F4's palette row: the popover closes under the palette); keep regardless of the keys (F15); drop the follow (F10, F12); follow by the old link only (F10: the card turns unavailable); drop the ask-again (F8); refresh without the comparison (F16's unchanged card is rebuilt); refresh under the keys (F16's content-box row); hide Open source on an unavailable refresh (F16's vanished row); start the follow's resolve untracked (the windowless drain fact); drop the press's check (F16's press row navigates); turn the whole card unavailable on a nested press (F16's nested row: the root changes).

## Files it edits (size L, file by file)

| File | What | In the row? | Estimate |
|---|---|---|---|
| `EditorInteractions.cs` | the keep (Design 1); the presentation record (2); the carry's two ends with its flag (3); the follow (4); the compared, deferred, silent refresh through `PublishEmbedPreview` and `PresentUnavailableEmbed` (5); requests through `_embedResolve`, tracked, span-keyed, counted by `IsBackgroundIdle` (6); the press's check (7); the silent flags on `PublishEmbedPreview`, `PresentUnavailableEmbed` and `PresentCitation` | yes | about 350 lines with comments (vB's patch: 581 changed lines in this file, comments and trial counters included) |
| `WorkspaceViewModel.cs` | `ReplaceItem`: take the presentation before `:729`, give it after `:771`; `ReseatMissingTabs` re-seats through a carrying replace | yes (`ReplaceItem`); `ReseatMissingTabs` is the same file | about 30 lines; its mixed line endings kept (R19) |
| `EditorInteractionPopoverHost.cs` | option B: tells the coordinator whether the keys are inside the card (a `GotKeyboardFocus` handler and its focus-within change) | no: the lead's ruling | about 45 lines |
| `EditorEmbedPreview.cs` | option B: a rebuild keeps each expander's state at the same place | no: the lead's ruling | about 40 lines |
| `EditorPopoverOutsideChangeTests.cs` (new) | F1 to F16 with F5b, F5c and F9b, hosted, with a bench like the probe's | tests | about 900 lines |
| the coordinator's windowless fact class | the keep, the drain, the cancellations, the key shape | tests | about 120 lines |
| `EmbedPreviewTitleCensus*.cs` | no change: the census stays green with the silent replay (step 0c a) | not needed | 0 |
| `docs/plans/38_notification_dispatcher_contracts.md`, `a11y_trigger_designations.json` | no change for Calls 1 to 7: no `A11yEvent` construction is added or moved (`--check` current on vB, step 0c a); one regenerated row (`--write`) for Call 8's nested answer, as ruled | admitted (Call 12) | one generated row |
| contract 40 | the appended addendum after R-9 and the dated correction under CB-38b's section | yes | about 25 lines |
| `focus_integrity_manifest.json` | no change: option B moves no keys and turns no control off under them | not needed | 0 |
| `VaultLifecycleViewModel.Rescan.cs`, `VaultLifecycleViewModel.FileChanges.cs` | none (measured: no trial needed them) | yes (row) | 0 |

So: two product files in the row and two outside it for option B (none outside it for option A), about 500 product lines, about 1,000 test lines, nineteen hosted facts (several of them theories) and four windowless, fourteen mutations, the contract text and an NVDA spot pass on base and head. The row's M to L becomes L.

## Contract 40 (appended, R10)

An addendum after R-9, dated, stating that it replaces the last sentence of the CB-38b addendum (line 31). It states: the rule (an open popover the keys are in survives an outside change; the keys stay where they were; rule A for every other popover); every route by name (a Watcher, Foreground or Refresh run; the change feed of a Slate write; a clean tab's reload; the run's re-seat and `ReseatMissingTabs`; another writer's bytes, a peer mirrored and a task toggle's splice; a Slate rename, a property read-back failure and an unspliced toggle; a rename or delete of the note or its target; a loading preview; a watcher request queued while away); the carry, with its own keys flag, through the popover's own writers; the follow in the note as it is now, and what happens when the note no longer embeds what the popover shows; the ask-again; Call 1's answer; the watcher's sentence held on every route, the reload's post and the queued return included, and its counts not carried; what still speaks (Design 9); Call 8's check and its outcome; and the witnesses by name (F1 to F16). A dated correction under CB-38b's section names the bullet it replaces ("What an outside change still does") and points at the addendum.

## Overlap

- CB-45b (wave C16) adds an addendum after contract 40's R-9; the second to merge rebases and keeps both (§6). Doc 38's generated ledger does not move (step 0c a), so there is no regeneration overlap with CB-45b or any chunk.
- CB-40 (wave C16, Principal U) edits contract 40, `ShellAccessibilityTests.Rescan.cs` and the `MainWindow*.cs` files; this chunk adds no gate journey and touches no `MainWindow*.cs` file (find 1's whole fix would, which is one reason it goes to #1955).
- CB-26 merged; its `ClearCalloutFolds` runs only on an item change, and the carry is same-item only.
- CB-38b merged; its rule, its bridge and its swap landing are used unchanged; `EditorInteractionPopoverHost.cs` (its file) is edited only for option B's signal.

## Expected NVDA phrases (spot check, base and head, recorded in the PR)

1. The popover open (Ctrl+E on the embed, the keys on Close), another program writes a note. Base: about a second later "source.md editor, document, link, ![[target#Destination]]" and "Files refreshed. 1 new or changed, 0 removed." (measured). Head: nothing; the keys on Close (measured on vS and vB).
2. The keys on Open source, another program writes the note itself (the reload). Base: "source.md editor, document, link, ![[target#Destination]]" and "Files refreshed. 1 new or changed, 0 removed." (measured, `base2`). Head: nothing; Shift+Tab says "Close, button" (measured on vS).
3. Away and back with a note written while away. Base: the window's title, "Workspace tabs, tab control", "source, tab, selected, 1 of 1", the editor line, "Files refreshed. 1 new or changed, 0 removed." (measured). Head: the same first three, then "Close, button", and no sentence (measured on vS).
4. Option B: the shown section changed with the keys on Close: nothing; with the keys in the card's content box: nothing, and the reader reads the old text until the keys leave the card; back in the card: the new text (measured on vB). Base: the popover closes and the editor line and the sentence are said.
5. Option B and Call 8: the target deleted with the keys on Open source: nothing; Enter on Open source: "Embed preview for target. Target not found: target." and no navigation (measured on vB). Base: the popover closes at the run (the editor line and the sentence).

## #1954 and #1955

- #1954: the Mac's embed and citation previews are SwiftUI popovers (`NoteContentView.swift:455`, CB-38b's line). Whether the Mac's watcher run (plan 43 PR 20c) or foreground rescan dismisses an open one, whether VoiceOver hears the watcher's sentence under it, and what the Mac's open-source action does for a target that has gone (Call 8's new occasion for `EmbedPreviewUnavailable`) were not checked (no Mac here). Parity is owed where they differ.
- #1955: find 1 (the silent Tab stop, the embeds leaf and the right pane's landing named, Call 7); a citation popover's refresh by its key (R14); the nested Jump to source answering with the nested outcome alone (Call 8's alternative); a refresh deferred while the keys are in a surface opened over the popover from the card (by reading, the deferred card is rebuilt behind the surface and its restore lands through CB-38b's landing) *[superseded: round 2 fixed it here (D3, `ARefreshWaitsWhileTheKeysAreInASurfaceOverTheCard`, M25), and round 3 added the surface over the unavailable body, over a nested card, and across a reload (E4, E10); it is not on #1955]*; the queued request's counts not carried, if the lead wants it tracked (Call 5).

## Found on the way

| # | Find | Size | What happens to it |
|---|---|---|---|
| 1 | The embed card's own view, `EditorEmbedPreviewView`, is a Tab stop between Open source and the card's header, with no automation peer: UI Automation reports the window and NVDA says nothing there (main: the probe's Tab walk; NVDA on vR and vB). The same view is the right pane's embeds leaf (`MainWindow.xaml:1918`), where the ring's landing (`MainWindow.ShellRegions.cs:907-915`) and `SelectorFocus.FirstFocusableWithin` (`SelectorFocus.cs:427-441`) read `Focusable` | Medium, reaching a `MainWindow*.cs` file CB-40 holds; `Focusable` false would break CB-38b's `card.Focus()` fallback | #1955 (Call 7) |
| 2 | Open source on a target that has gone navigates the reader's tab in place to the missing file and says "Could not reopen target.md: The system cannot find the file specified. (os error 2)" at High, replacing the reader's note (vS; reachable on main between a deletion and the next run, and wherever the watcher is off) | Small, in the feature (`EditorInteractions.cs`) | Fixed here (Design 7, Call 8) |
| 3 | The root of find 2: the workspace's in-place navigation to a note that is gone replaces the reader's note with a failed load and a sentence carrying the operating system's error text; a link whose cache is stale reaches it too (`FollowLink`, by reading) | High (the workspace's navigation, another subsystem) | Withdrawn: already #2115 (Principal V comments there) |
| 4 | An outside rename of the open note marks its tab missing rather than following it | Not a defect: AR-8 (an outside rename is Deleted + Created) | Recorded |
| 5 | The trial patches flattened `WorkspaceViewModel.cs`'s mixed line endings (R19; vB: 58 changed lines, 28 ignoring line ends) | The build's hazard | The build keeps them; `dotnet format --verify-no-changes` and `git diff --ignore-cr-at-eol` before the push |

## Not measured, and why

- The citation popover's refresh by key (R14): not specified here; on #1955.
- The keeper inside the card for option C (the element at the same place in the new card): option C is not recommended, so it was not built.
- What VoiceOver does: no Mac here.
- A Bases cell edit or a tag edit on the popover's note, and a property write's own completion: each ends in `RebaselineToRead` (measured through the catch-up's call, F6) or `MarkPropertyStale` (F13, by reading until the build's fact).
- `ReseatMissingTabs` and the run's re-seat with a popover kept over a deleted note: designed (Design 3), not trialled; F5b and F5c are red first on main (the popover closes at the deletion) and green on head.
- A refresh deferred while the keys are in a surface opened over the popover from the card: by reading (#1955). *[Superseded: measured and fixed in round 2 (D3) and round 3 (E4, E10).]*
- An activation's Foreground run with the keys out: the cooldown skipped it in step 0 (the open's scan had ended less than 5 s before); the direct Foreground rows cover what a run does.
- The trial's environment switch for R2 is a trial seam only; the build's fact drives the same state with no switch (the palette over the popover with the carry, and the mutation that drops the flag).

## Calls for the lead

1. **What an open card shows after its target or its note changed.** Four options, each measured (step 0b, step 0c d, the NVDA passes). A and B add no sentence and are the lead's to rule; C and D would go to the owner.
   - **A, keep what it showed (vS), with Call 8.** The card keeps the text it was opened with until the reader closes and reopens it. Cost: it can show text the target no longer has, or a target that is gone, with nothing saying so; Open source then answers by Call 8's check instead of opening a missing note. No key moves and nothing is said (measured on vS: zero focus changes in every route). Files: `EditorInteractions.cs`, `WorkspaceViewModel.cs`.
   - **B, refresh only where the keys are not (recommended).** With the keys on Close or Open source the card follows its target at once, with nothing said; with the keys inside the card it waits until they leave the card; Open source stays shown when the target is gone, and its press answers (Call 8); a rebuild keeps the reader's expansion; a changed picture is seen by its pixels. Cost: the card can still show old text while the reader reads inside it; one resolve per run while the keys are in the popover; a fourth file (`EditorInteractionPopoverHost.cs`, the keys-in-the-card signal) and a fifth (`EditorEmbedPreview.cs`, the expansion), both outside the row. Measured: step 0c d's table and the vB NVDA pass.
   - **C, refresh with landings (vR).** The card follows at once wherever the keys are. Cost: the keys move and NVDA speaks, a departure from AGENTS.md's republish rule that, like CB-38b's Call 8, needs the lead's ruling and then the owner's: measured, the keys in the card's content box landed on the new card's header, "Embedded section: Destination from target.md, grouping, expanded", and the keys on Open source landed on Close when the target went, "Close, button", with nothing saying why; Open source going off under the keys is a new driver of a self-disabling control (CB-17a's keys-first rule; `focus_integrity_manifest.json:321` witnesses only the reader's press); a rebuild reset each expander.
   - **D, a new sentence** ("The preview changed on disk."). The owner's wording, a new core event, an FFI change, a Mac ledger line and a full screen-reader pass (AGENTS.md). Not recommended for this chunk.
   Why B over A: B keeps the card current for a reader on Close or Open source, the common case after a Ctrl+E, at no cost in movement or speech, and turns a target that has gone into core's own unavailable text where the reader will meet it; A costs less (two files) and is the fallback if the lead rules the host and view files out.
   The owner question, worded in case the lead takes it to the owner: "You are reading a preview of an embedded note when another program changes that note. Should the preview: update itself, but only when your keys are not inside the preview's text, so your keys never move and nothing is said (Recommended); keep showing what it showed until you close it; update at once, which can move your keys and make your screen reader read where they land; or update and say that it changed?"
2. **A popover the keys are not in.** Recommended: it closes as today (rule A; the controls measured on main and on every trial). Alternative: every open popover survives. Cost of the alternative: a hovered citation or a Ctrl+E popover the reader has left shows stale content over the editor until its timer or an Escape.
3. **The reload.** Recommended: carry the popover into the new coordinator through its own writers, with its own keys flag, for the rescan's same-item replace and `ReseatMissingTabs` (measured: zero focus changes; the modal read True; under a palette, without the flag the popover closes). Alternatives: defer the reload while the popover holds the keys (the tab shows old bytes and is marked stale, its identity guards refuse, and the reload owed at the close needs a trigger of its own); keep the coordinator and rebind it to the new session (its revision-keyed caches, the math ranges first, would have to be reset, since a new session's revisions start again).
4. **A preview still loading.** Recommended: ask again, from the embed found in the note as it is now (measured). Alternative: say it is unavailable, a speech change on a route the reader did not cause.
5. **The queued request's sentence is held and its counts are not carried,** as under every sheet. Recommended: accept and record in contract 40. A reader who comes back to the popover hears nothing about what changed while away, until the next Refresh or run.
6. **Contract 40.** Recommended: appended only (R10): a dated addendum after R-9 that says it replaces the last sentence of CB-38b's addendum (line 31), and a dated correction under CB-38b's section naming the bullet it replaces ("What an outside change still does", line 1074). The addendum's content is listed under "Contract 40".
7. **Find 1, the silent Tab stop.** Recommended: #1955, not here. The stop is `EditorEmbedPreviewView` itself, the same view as the right pane's embeds leaf (`MainWindow.xaml:1918`), where the ring's right-pane landing (`MainWindow.ShellRegions.cs:907-915`) and `SelectorFocus.FirstFocusableWithin` (`SelectorFocus.cs:427-441`) read `Focusable`, not `IsTabStop`; `IsTabStop` false would quiet Tab and leave a landing on the silent view, and `Focusable` false would break CB-38b's fallback (`LandInside`'s `card.Focus()`). A whole fix touches a `MainWindow*.cs` file, which CB-40 holds this wave.
8. **Find 2, Open source on a target that is gone.** Recommended: here, as Design 7 (measured in step 0c d on vB). It covers Open source and the card's Jump to source buttons; the check is `CanonicalPath` on the pool, back at Input priority, so a press waits one pool hop. For a nested card's Jump to source, the trial turned the whole popover unavailable and named the root's target, which is wrong for a nested target (by reading). Recommended for the build: a nested target that is gone does not navigate and says the existing `EmbedPreviewUnavailable` for the nested target without changing the card; that is a second construction of the event, which moves the trigger ledger (a regenerated doc 38 row) and is a ruling of its own. Alternative: the nested button refuses with nothing said and the root card unchanged. The root defect, the workspace navigating in place to a note that is gone ("Could not reopen target.md: The system cannot find the file specified. (os error 2)", replacing the reader's note), is also reachable from a link with a stale cache: to file (found on the way 3), not fixed here.
9. **No gate journey.** Recommended: the hosted facts drive the lifecycle's real open and the real file-change listener; core's real watcher stays in the NVDA pass. Alternative: one journey in `ShellAccessibilityTests.EditorPopoverModal.cs`.
10. **Size L** (the row says M to L), file by file under "Files it edits".
11. **This PR closes #1665.** Recommended: yes, with `Closes #1665`.
12. **The files outside the row** (each listed under "Files it edits"): `EditorInteractionPopoverHost.cs` and `EditorEmbedPreview.cs` for option B; `EmbedPreviewTitleCensus.Sinks.cs` only if the lead prefers a pinned carry member to the silent replay (not needed, measured); the new test file.

## Red team record

2026-11-30, a fresh Opus agent run by Principal V, by reading, against the first draft (`redteam-spec.md`): 1 blocker, 5 majors, 12 minors, 3 notes. Each is taken or answered with evidence below; the measurable ones were measured in step 0c.

| # | Sev | Finding | What changed |
|---|---|---|---|
| R1 | Blocker | The trialled carry and refresh fail `EmbedPreviewTitleCensus` and move the trigger ledger; the census, doc 38 and the designations were missing from the files | Step 0c a ran the census and `--check` on vS, vR, vB and main; the design carries and refreshes through the four existing writers with a silent flag (Design 3, 5); Files names the census and doc 38 |
| R2 | Major | The carry's own keys flag is load-bearing and unstated | Design 3 states it; step 0c b measured with and without it; F4's palette row and its mutation |
| R3 | Major | The ask-again and the refresh resolve the link captured at Ctrl+E | Design 4 follows the embed in the note as it is now; step 0c c measured a link rewrite while away, a removed embed and a moved embed; F10 to F12 |
| R4 | Major | Refresh in place moves the keys and makes NVDA speak, against the goal and the republish rule | Call 1 is four options with measured costs; B (refresh only where the keys are not, Open source kept, its press answers, images by pixels, expansion kept) was trialled (step 0c d) and is recommended; C is presented as a departure |
| R5 | Major | One fact per route is not met | The facts table maps every route; four are named with the fact that drives their mechanism, for the lead |
| R6 | Major | The ask-again and refresh escape the close's drain, and the refresh's walk is never cancelled | Design 6; windowless facts and a mutation |
| R7 | Minor | Loading inferred from the request key | Design 2: loading is its own kind |
| R8 | Minor | The list of what still speaks is incomplete | Design 9; F2's Foreground row; step 0c e; the addendum |
| R9 | Minor | The widened carry scope is unmeasured and its beneficiaries do not arise | Scoped to the rescan's replace and `ReseatMissingTabs` (Design 3, 11) |
| R10 | Minor | Contract 40 edited in place; the addendum unspecified | Appended only; the addendum's content is listed |
| R11 | Minor | No hosted-runner classification | The facts' preamble; the real watcher stays in the NVDA pass |
| R12 | Minor | Find 1's fix reaches the embeds leaf, where the stop is still a landing | Find 1 and Call 7 name the leaf and the landing (`MainWindow.ShellRegions.cs:907-915`, `SelectorFocus.cs:427-441`); deferred to #1955 |
| R13 | Minor | Call 8's timing and reach unspecified | Design 7: `CanonicalPath` on the pool, back at Input priority; both buttons; a #1954 line; the workspace's own navigation to a missing note named as found on the way 3, to file |
| R14 | Minor | A citation refresh cannot use the existing entry points | A citation keeps what it shows; its refresh by key on #1955 |
| R15 | Minor | Some measured routes are not reachable with the keys in the popover; one leaves a popover on a dirty tab | The routes table's reachability column; Design 4's dirty-tab answer |
| R16 | Minor | NVDA phrase 2's base was not like for like | Measured on main with the keys on Open source (step 0c f) |
| R17 | Minor | The owner question's wording | Reworded: the keys' movement, "the note the preview shows", "(Recommended)" |
| R18 | Minor | Size M undercounts | Re-estimated file by file: L |
| R19 | Note | The trial patches flattened `WorkspaceViewModel.cs`'s mixed line endings | Confirmed (vB: 58 changed lines, 28 ignoring line ends); the implementation keeps them and runs `dotnet format --verify-no-changes` |
| R20 | Note | The asked-again key drops the span | Design 6 keeps Ctrl+E's span shape for every request |
| R21 | Note | `InvalidateExternalState` never cancelled the pending Ctrl+E | Corrected in Design 1 |

## Build record (phase 2, 2026-11-30)

Built on `main` f46dfe88, bindings regenerated in this worktree's own cargo target folder, `target-plan-47-cb38c` beside the repository (CARGO_BUILD_JOBS 4) and the solution built in Release. Commits on `claude/plan-47-cb38c`, not pushed: 0e62f8ce (the facts), 334b047a (the product code), 64073c11 (contract 40).

**Departures from the draft, each by reading or by a census, none from a ruling.**
- One construction of `EmbedPreviewUnavailable`, not two. `EmbedUnavailableSurfaceCensus.TheUnavailableSurfacesConsumeTheRenderedCoreEvent` pins `PresentUnavailableEmbed` as the event's only construction in `EditorInteractions.cs`. The nested press says its sentence through that presenter with a mode that leaves the card as it is (`onTheCard: false`), so the census holds unchanged and doc 38's generated ledger is current without a new row (`--write` then `--check`: "A11y ledger current: 244 top-level keys"; doc 38 has no diff). Ruling 8 expected one generated row; the sentence, its occasion and the card left unchanged are as ruled.
- The host's card-keys signal listens to the host's own `GotKeyboardFocus` (bubbling), not past handled: `ShellSealAdmissionCensus` names any `GotKeyboardFocusEvent` listener with `handledEventsToo`.
- `IsBackgroundIdle` is unchanged (Design 6's build note).
- The press's reason is core's for a target that is not there, with the embed's anchor (Design 7's build note); a nested target's text comes from `NestedEmbed.RawTarget` on the card's node.
- The `PopoverPresentation` record holds the outcome and the citation preview as `object` (both private types of the coordinator).
- The test bench leaves its gates to the collector (`TestWaitCensus`).

**Files against the rulings (ruling 12).** `EditorInteractions.cs` and `WorkspaceViewModel.cs` (the row; `WorkspaceViewModel.cs`'s 15 CRLF lines kept: 31 changed lines with and without `--ignore-cr-at-eol`); `EditorInteractionPopoverHost.cs` and `EditorEmbedPreview.cs` (admitted); `EditorPopoverOutsideChangeTests.cs` (admitted, new) and `W2EditorInteractionTests.cs` (the coordinator's fact class); contract 40 (appended). No other file.

**Facts, red on main and green on head.** `dotnet test apps/slate-windows/tests/SlateWindows.Tests/SlateWindows.Tests.csproj -c Release --no-build` with the filter `FullyQualifiedName~EditorPopoverOutsideChangeTests|` the three windowless facts, under the lock (`build\run-facts.ps1`): on main f46dfe88's product code (the facts commit built over it), 57 cases, 53 failed and 4 passed (the 4 are rule A's controls: F15's two rows and the windowless fact's two rows without the keys); every failure is the popover closing (the layer hidden, the keys to `TextArea`, and for the runs the watcher sentence posted with the modal read False), or, for Call 8, the press navigating (`target.md`, `inner.md`). On head: 57 of 57 passed (`build\summary-green-head1.txt`). Then the censuses (`FullyQualifiedName~SlateWindows.Tests.Censuses|tier=census`) and 21 classes that touch the popover, the card, the reload and the re-seat: 2,608 cases, 3 failed, each a census naming this build (`EmbedUnavailableSurfaceCensus`, `ShellSealAdmissionCensus`, `TestWaitCensus`), fixed as recorded above; the rerun of the censuses and the popover classes: 1,901 of 1,901 passed.

**Mutations** (`build\mutate.ps1`; each applied to head's source, built with a fresh mtime and a changed `SlateWindows.dll` checked, run, recorded, and the original bytes written back; after each batch the rebuilt DLL's hash equals the batch's starting hash):

| Mutation | Turned red |
|---|---|
| M1 no keep in `InvalidateExternalState` | F1, all six rows |
| M2 no keep on a document change | F6, all four rows |
| M3 no carry | F4, all five rows |
| M4 the carry after `OnPropertyChanged(EditorInteractions)` | F4, all five rows |
| M5 the carry without its keys flag | F4's palette row |
| M6 keep regardless of the keys | F15, both rows |
| M7 no follow | F10, F12 |
| M8 follow by the old link only | F10 |
| M9 no ask-again from the follow | F8's two Watcher rows (the reload row asks again through the carry) |
| M10 refresh without the comparison | `AnUnchangedCardIsNotRebuilt` |
| M11 refresh under the keys | `ACardRefreshWaitsForTheKeysToLeaveTheCard` |
| M12 Open source hidden on an unavailable refresh | `AVanishedTargetKeepsOpenSourceAndItsPressAnswers` |
| M13 the follow's resolve untracked | `AFollowsResolveIsTrackedAndCancelledWhereEveryRequestIs`, both rows |
| M14 no check on the press | `AnOpenSourcePressOnAGoneTargetOpensNothing` |
| M15 a nested press turns the card unavailable | `ANestedJumpToSourceOnAGoneTargetSaysItsSentence` |
| M16 a rebuild forgets the expansion | `ARefreshKeepsTheReadersExpansion` |
| M17 a refresh key of another shape | `AFollowedOrCarriedRequestKeepsCtrlEsSpanKey`, both rows |
| M18 a refresh that speaks | `TheCardFollowsItsTargetWhereTheKeysAreNot` |

**The facts on the restored head** (after both mutation batches, `SlateWindows.dll` C1F700D7A31A at 64073c11): 57 of 57 passed.

**NVDA spot pass (NVDA 2026.3.1, OneCore; `nvda\pass2.ps1`, steps in `nvda\logs\base3-steps.txt` and `head-steps.txt`; one hold, 11:49:35 to 11:52:15).** Base is main f46dfe88's app, copied aside from this worktree's Release build before head was built (the four files this chunk edits did not change between da29bf10 and f46dfe88). A first attempt in the 11:34 hold is void: Enter reached Quick Open before its row, so no note opened and every step drove Quick Open (kept as `*-steps-attempt1.txt`; nothing was typed into a note).
- Base. Ctrl+E (11:49:55.7): "Close, button", "Embed preview for target. Embedded section: Destination from target.md." The keys on Close, another program writes `other.md` (11:49:58.6): at +1.11 s "source.md editor, document, link, ![[target#Destination]]", then "Files refreshed. 1 new or changed, 0 removed."; the popover closed. Ctrl+E again, the nested card expanded and its "Jump to source: inner.md" focused by UI Automation, another program deletes `inner.md` (11:50:12.7): at +1.07 s "source.md editor, document, link, ![[target#Destination]]" (the sentence held by the 60 s spacing); the popover closed, so the press is not reachable.
- Head. Ctrl+E (11:50:42.3): the same two phrases. Keys on Close, `other.md` written (11:50:45.1): nothing; the popover open, the keys on Close. Tab: "Open source, button"; `source.md` written, the reload (11:50:54.7): nothing; Shift+Tab: "Close, button". Keys on Close, the shown section changed (11:51:04.3): nothing; Tab four times and Down twice: "The first line, changed by another program." (the card had followed). Keys in the card's content box, the section changed again (11:51:17.1): nothing; Down: " / The second line under the destination heading." (not rebuilt under the keys). Shift+Tab three times: the header, nothing (the card's own view, #1955), "Open source, button"; Tab three times back and Down three times: " / The second line, changed too." (it had followed once the keys left). Keys on Open source, `target.md` deleted (11:51:37.1): nothing; the dialog's name became "Embed preview for target. Target not found: target#Destination." Enter on Open source (11:51:45.2): at +34 ms "Embed preview for target. Target not found: target#Destination."; no navigation; the keys on Open source. `target.md` written back (11:51:47.5): nothing; the card back. The nested card's Jump to source focused, `inner.md` deleted (11:51:58.7): nothing. Enter (11:52:06.8): at +19 ms "Embed preview for inner. Target not found: inner."; no navigation; the card unchanged; the keys on the button. Escape: "source.md editor, document, link, ![[target#Destination]]".
- Held input after each pass: none. `%LOCALAPPDATA%\Slate`: 0 differences from the snapshot.

## Round 2: the diff red team (`redteam-diff.md`, 2026-11-30) and the lead's rulings on it

The lead's rulings (through Principal V): the nested press keeps the one construction of `EmbedPreviewUnavailable` (ruling 8's expected ledger row did not come about; the PR body says why); the untracked probe is deleted from the test project (git status clean); every finding is in this PR's own feature and is fixed on the branch with its fact first, D2 to D4 as one class (nothing a refresh or a press does may collapse or rebuild what holds the keys, wherever in the popover they are, a surface over it included), with one fact per place the keys can rest when a refresh or a press lands.

**The places, each with its own fact** (in `EditorPopoverOutsideChangeTests`; "red on 64073c11" is the committed head before this round, with the test seams added):

| Place | Fact | Red on 64073c11 |
|---|---|---|
| Close | `ARefreshKeepsTheKeysOnClose` (changed, deleted): the refresh lands at once | green (already held) |
| Open source | `ARefreshKeepsTheKeysOnOpenSource` (changed, deleted): lands at once, Open source kept | green |
| the card's own view (the silent stop, find 1) | `ARefreshWaitsWhileTheKeysAreOnTheCardsOwnView` | green |
| the card's header | `ARefreshWaitsWhileTheKeysAreOnTheCardsHeader` | green |
| the card's content box | `ARefreshWaitsWhileTheKeysAreInTheCardsContentBox` (replaces `ACardRefreshWaitsForTheKeysToLeaveTheCard`) | green |
| the card's own Jump to source (refresh; and its press on a gone target, D4) | `ARefreshOrAPressWaitsWhileTheKeysAreOnTheCardsJumpToSource` (changed, deleted, pressed) | the pressed row red: the keys moved to Close |
| a nested card's header | `ARefreshWaitsWhileTheKeysAreOnANestedCardsHeader` | green |
| a nested card's content box | `ARefreshWaitsWhileTheKeysAreInANestedCardsContentBox` | green |
| a nested card's Jump to source (its press: `ANestedJumpToSourceOnAGoneTargetSaysItsSentence`) | `ARefreshWaitsWhileTheKeysAreOnANestedCardsJumpToSource` | green |
| the unavailable body (D2) | `ARefreshWaitsWhileTheKeysAreOnTheUnavailableBody` | red: the keys moved to the card's header |
| a context menu on a field of the card (D8) | `ARefreshWaitsWhileTheKeysAreInAContextMenuOnTheCard` (back to the field; out to the editor) | the first row green; the second added with the fix |
| a surface opened over the popover from the card (D3) | `ARefreshWaitsWhileTheKeysAreInASurfaceOverTheCard` | red: the card rebuilt behind the palette |
| the card's field the window remembers while away (D7) | `ARefreshWaitsWhileTheWindowIsAwayWithTheKeysInTheCard` | red: the card rebuilt under the remembered field |
| the loading body | `ALoadingPreviewIsAskedForAgain` (watcher and reload rows with the keys on the body): the preview's first outcome lands the keys on the card's first stop, CB-38b's ruled landing, not a refresh | green |

Other facts added: `TheFollowKeepsTheSectionTheReaderOpened` (D1, red: the popover switched to the other section), `ALoadingPreviewWhoseEmbedIsGoneIsAskedForAgain` (D6, removed and deleted rows, both red: stayed loading), `AnOpenSourceCheckThatThrowsOpensTheSourceAsBefore` (D10, red: opened nothing), `APressAnsweredAfterAReloadIsAnsweredByTheNewSession` (D25, red: the press dropped). Changed: F4, F5b and F5c assert that nothing was posted (D5), F4 that the menu stays off (D14); F8 gained its reload row with the keys on the loading body (D14); `ARemovedEmbedKeepsWhatThePopoverShows` and `AnUnchangedCardIsNotRebuilt` wait on the follow's and the refresh's own completion through the coordinator's seams (`FollowsSettledForTests`, `RefreshesSettledForTests`, `SourceChecksAnsweredForTests`, `RefreshWaitsForTheKeysForTests`) instead of 1.5 s (D12). `TestWaitCensus` passed on this file before and after (its clock rule does not read the bench's `PumpUntil(() => false)`; the fixed waits left are after a route, before the condition waits). *[Superseded by round 3 (E2): that account was not true. The bench's `Wait(int)` was a pump that cannot succeed, under a name the census does not read, called 24 times in facts and 3 in the bench, and most calls stood before plain assertions, not before condition waits. Round 3 replaced every call: with `Quiesce` (no run active, the coordinator idle, what it posted drained), `WaitForTheFollow`, `WaitForTheCheck` and the palette's own conditions; the two waits whose time is the scenario (the 5 s Foreground cooldown in F2, the 2 s away in `AwayAndBack`) are calls of a pump named `PumpFor`, which the census reads, each listed in its fixed delays with its reason.]*

**The fixes.** D1 and D19: the follow matches the anchored target (`ComposeAnchoredTarget`), then the occurrence among embeds of that anchored target when their number is unchanged, then the distance; the line fallback orders by distance; `SameOutcome` compares the anchored target. D2, D3, D4, D7, D8: the host reports the keys in the popover's content (the card's view or any text field in the popover, through a context menu's placement target) through CB-38b's walk, from one entry point (`ReadTheKeys` reads CB-38b's rule and the content); in a surface over the popover the content signal stays as it was; away, the window's remembered element answers; the carry carries the content flag; a refresh, and a root press's card turning unavailable, wait (`_whenTheKeysLeave`) while the keys are in the content; a root press from inside the content says its sentence at once. D6: a kept loading preview is asked for again at once with the embed it shows, a dispatcher turn after the change. D9: `ReseatInPlace` is in `SaveChainAdmissionCensus`'s reload methods (the guarded call passes). D10: the check catches every non-fatal exception and opens as before. D11 and D23: `SameOutcome` compares a hash of core's resolved data (each resolution's targets, headings and text, each image's source bytes by hash, each nested reason), computed with the card on the worker; measured before the change, the pixel signature took 9.1 to 11.9 ms per refresh on the UI thread for 9.6 MB of decoded pixels (the largest card the fixture could make: 2 of 12 pictures of 2400 by 2400 decoded within the card's budget). D17: the waiting refresh keeps its session generation. D18: the kept expansion is matched by nested target and occurrence, only when the card is built again for the same target. D21: the carry's always-true flag is gone; the record's comment names where it is set. D22: a carry that throws is dropped (`CloseTransientUi`). D24: contract 40 ends with a newline. D25: an answer that returns after a reload goes to the tab's current coordinator. D15: contract 40's addendum says what the code does and names each witness.

**Not fixed, with the reason:** D20, the nested sentence's first slot keeps the nested target with its anchor; the host has no parser of core's to split a raw target and composes nothing itself (recorded in contract 40). The occurrence part of D1's match has no fact that tells it from distance (two embeds of the same anchored target show the same content); the anchored match has (`TheFollowKeepsTheSectionTheReaderOpened`, mutation M23). *[Superseded by round 3 (E5): the reason was not true, since the header names the found embed's line; `TheFollowKeepsTheOccurrenceTheReaderOpened` pins the occurrence rule, mutation M33.]*

**Round 2 runs, each with the build it ran on** (the SDK embeds the commit id, so a DLL's hash is tied to the commit it was built from):
- Red, on 64073c11 plus the test seams (uncommitted; `SlateWindows.dll` 51F071E23971; 2026-11-30 12:31 to 12:34): 85 cases of the facts class and the three windowless facts, 9 red (D1, D2, D3, D4's press, D6 both rows, D7, D10, D25), 76 green; and the D11 probe.
- Green, on the fixes uncommitted (DB4874D181EB; 12:38 to 12:40): 85 of 85.
- Committed 470bdd72 (20303DC17816; 12:43 to 13:00): ledger `--check` current (244 keys); the censuses (`FullyQualifiedName~SlateWindows.Tests.Censuses|tier=census`) and 24 classes (the 21 of the first regression run, the facts class, `ModalPopoverTests`, `W2EditorInteractionTests`): 2,637 cases, 1 failed, `W2EditorInteractionTests.Disposal_StopsAllWorkerRetryLoopsWithoutTerminalAnnouncement`, which walks every `EditorInteractionWorkerKind` and had no case for the new `SourceCheck` (fixed in db563f34 with a case that presses Open source).
- Committed db563f34 (227AD6E7F7D7; 2026-12-05 19:17 to 19:35): ledger `--check` current (244 keys); the same set: 2,637 cases, 2,636 passed, 1 skipped (`EditorPopoverPresenceAndSwapTests.APreviewThatResolvesBehindAnotherAppLeavesTheWindowAloneAndTheKeysLandOnTheCardOnReturn`, which skips when the desktop refuses the foreground, #1680), 0 failed.

**Round 2 mutations** (`build\mutate.ps1`, on db563f34; first half 2026-12-05 19:40 to 19:46, second half 2026-12-08 20:27 to 20:32; each applied to the committed source, built with a fresh mtime and a changed `SlateWindows.dll` checked, run against its facts, and the original bytes written back; after each half the rebuilt DLL's hash equals db563f34's, 227AD6E7F7D7). Every one turned its facts red:

| Mutation | Turned red |
|---|---|
| M1 no keep in `InvalidateExternalState` | F1, all 6 rows |
| M2 no keep on a document change | F6, all 4 rows |
| M3 no carry (D13: also against F5b, F5c and F8's reload rows) | F4 (5 rows), F5b, F5c, F8's two reload rows; F8's two watcher rows, which do not reload, stay green |
| M4 the carry after `OnPropertyChanged(EditorInteractions)` | F4, all 5 rows |
| M5 the carry without its keys flag | F4's palette row |
| M6 keep regardless of the keys | F15, both rows |
| M7 no follow | F10, F12 |
| M8 follow by the old link only | F10 |
| M9 no ask-again at all (the follow's and the shown embed's) | F8's two watcher rows (the reload rows ask again through the carry) |
| M9b no ask-again with the shown embed (D6) | `ALoadingPreviewWhoseEmbedIsGoneIsAskedForAgain`, both rows |
| M10 refresh without the comparison | `AnUnchangedCardIsNotRebuilt` |
| M11 refresh under the keys | `ARefreshWaitsWhileTheKeysAreInTheCardsContentBox`, both rows |
| M12 Open source hidden on an unavailable refresh | `ARefreshKeepsTheKeysOnOpenSource` (deleted), `AVanishedTargetKeepsOpenSourceAndItsPressAnswers` |
| M13 the follow's resolve untracked | `AFollowsResolveIsTrackedAndCancelledWhereEveryRequestIs`, both rows |
| M14 no check on the press | `AnOpenSourcePressOnAGoneTargetOpensNothing` |
| M15 a nested press turns the card unavailable | `ANestedJumpToSourceOnAGoneTargetSaysItsSentence` |
| M16 a rebuild forgets the expansion | `ARefreshKeepsTheReadersExpansion` |
| M17 a refresh key of another shape | `AFollowedOrCarriedRequestKeepsCtrlEsSpanKey`, both rows |
| M18 a refresh that speaks | `TheCardFollowsItsTargetWhereTheKeysAreNot` |
| M19 a carried replay that speaks (D5) | F4's card rows, F5b, F5c (6 of 7; the citation row's carry presents through `PresentCitation`, killed by M20) |
| M20 a citation carry that asks for the keys and speaks (D5) | F4's citation row |
| M21 the funnel's re-seat without the carry (D13) | F5c |
| M22 the run's replace without the carry (D13) | F4, F5b, F8's reload rows (8 of 10) |
| M23 follow by the unanchored target (D1) | `TheFollowKeepsTheSectionTheReaderOpened` |
| M24 the content is the card alone (D2) | `ARefreshWaitsWhileTheKeysAreOnTheUnavailableBody` |
| M25 a surface over the popover reads as out (D3) | `ARefreshWaitsWhileTheKeysAreInASurfaceOverTheCard` |
| M26 away, the content flag neither carried nor remembered (D7) | `ARefreshWaitsWhileTheWindowIsAwayWithTheKeysInTheCard` |
| M27 a press collapses the card under the keys (D4) | `ARefreshOrAPressWaitsWhileTheKeysAreOnTheCardsJumpToSource` (pressed) |
| M28 a press answer after a reload dropped (D25) | `APressAnsweredAfterAReloadIsAnsweredByTheNewSession` |
| M29 a check that throws faults the worker (D10) | `AnOpenSourceCheckThatThrowsOpensTheSourceAsBefore` |
| M30 CB-38b's waits do not read the content (D8) | `ARefreshWaitsWhileTheKeysAreInAContextMenuOnTheCard` (out to the editor) |

**NVDA addendum for D2 and D4, head only** (db563f34's Release app, 227AD6E7F7D7; NVDA 2026.3.1; `nvda\pass3.ps1`, steps in `nvda\logs\head3-steps.txt`; one hold, 2026-12-08 20:34:22 to 20:35:33; the pass scripts were rebuilt after the Temp cleanup removed the first ones, and keep NVDA's speech lines only, not its raw log). Ctrl+E (20:34:44.1): "Close, button", "Embed preview for target. Embedded section: Destination from target.md."
- D2. The keys on Close, another program deletes `target.md` (20:34:46.9): nothing said; the dialog's name became "Embed preview for target. Target not found: target#Destination.". Tab twice: "Open source, button", then "Preview content, edit, read only, Embed preview for target. Target not found: target#Destination.". Another program writes `target.md` back (20:34:57.1): nothing said; the keys stay on the body, which still shows the unavailable text (Down: "Embed preview for target. Target not found: target#Destination."). Shift+Tab: "Open source, button", and the card is back behind it (the dialog's name "Embed preview for target. Embedded section: Destination from target.md."), nothing else said. Tab from Open source: the card's own view, silent, UI Automation reporting the window (find 1, #1955).
- D4. The card's own "Jump to source: target.md" focused by UI Automation ("Embedded section: Destination from target.md, grouping, expanded", "Jump to source: target.md, button"); another program deletes `target.md` (20:35:13.7): nothing said; the card unchanged under the keys. Enter (20:35:21.8): at +34 ms "Embed preview for target. Target not found: target#Destination."; nothing opened; the keys stay on the button and the card stays. The keys moved to Close: "Close, button", and the card turned unavailable behind them with nothing more said. Escape: "source.md editor, document, link, ![[target#Destination]]".
- No watcher sentence was said at any step. Held input after the pass: none. `%LOCALAPPDATA%\Slate`: 0 differences from a snapshot taken on 2026-12-08 (48,156 files; the first snapshot and backup were removed by the Temp cleanup; a new backup is in the scratch folder). One Windows notification from another application, spoken mid-pass, is redacted from the step log.

## Round 3: the delta red team (`redteam-delta.md`, 2026-12-08) and Principal V's order

0 blockers, 0 majors, 4 minors (E1 to E4), 12 lows (E5 to E16), on 64073c11..db563f34. Principal V's order: the minors, each red first; the lows; E16 (the NVDA tooling); then the merge of `main` 030147ca (E3); then Codex. One ruling on the way: E14's diagnostic needs a closed event id, and `HostDiagnosticEvent` had none that fits. Principal V first ruled to leave the catch without one; the lead overturned that and admitted `HostLog.cs` as a §6 exception for CB-38c, for one new event (as CB-39 added `SidebarRevealSeatFailed`): `EditorPopoverCarryFailed`, logged with the exception's type alone. No census reads `HostDiagnosticEvent`; `W1HostLoggingPrivacyTests` walks every member and covers the new one.

| # | What was done | Fact (red first) and mutation |
|---|---|---|
| E1 | A request's key holds the editor's revision (`RequestKey`, one helper for Ctrl+E, the follow, the refresh and the carry), so a change that moves only the editor's text makes the request in flight another request: the ask-again and the follow ask again, and the loading preview lands. The comments at `FollowAfterAnOutsideChange` and `FollowTheEmbed` and contract 40's loading sentence now say so | F8 `ALoadingPreviewIsAskedForAgain` gained two rows, a same-path peer's edit mirrored with the keys on Close and on the loading body: both red with the fix reverted (stayed "Resolving embedded content"); M31 |
| E2 | The bench's `Wait(int)` is gone. Every call is a condition wait: `Quiesce` (no run active, the coordinator idle by `IsBackgroundIdle`, what it posted drained, read again after the drain), `WaitForTheFollow` (with an option for a parked resolve), `WaitForTheRefresh`, `WaitForTheCheck` (the three press facts), the palette's own conditions (its field holds the keys; the keys back in the popover). The two waits whose time is the scenario are calls of `PumpFor`, which `TestWaitCensus` reads, each listed in its fixed delays with a reason: F2's 5.2 s ("timeout-under-test: past the open scan's 5 s Foreground cooldown") and `AwayAndBack`'s 2.3 s ("timeout-under-test: away past `ForegroundRescanRoute.MinimumAway`"). My windowless fact's `PumpUiFor(400 ms)` (another hidden fixed pump) became a wait on `IsBackgroundIdle`. The spec's line on it is marked superseded | `TestWaitCensus` green on the round's tree (hold B) |
| E3 | At the merge (below) | |
| E4 | No code change: the carried flag was right, unpinned | `ARefreshWaitsWhileTheKeysAreInASurfaceOverTheCardAcrossAReload` (keys in the card's text, the palette over the popover, another program writes the note and its target, a reload): green with the round's fixes reverted (a pin); M32, the carry saying `false`, turns it red |
| E5 | No code change; the spec's reason is marked superseded | `TheFollowKeepsTheOccurrenceTheReaderOpened` (one section embedded twice, the second opened, a long paragraph added between): a pin; M33, the nearest instead of the occurrence, turns it red |
| E6 | `PopoverPresentation` records how many embeds its source line held (`LineEmbeds`, carried with every request and through the reload); the line fallback takes an embed only when the old line holds as many embeds as it did (a rewritten link, not a removed one), else the popover keeps what it shows | `AnEmbedRemovedFromALineThatHoldsAnotherKeepsWhatThePopoverShows` (two embeds on a line, the second opened, removed by another program): red with the fix reverted (switched silently to the neighbour); M34. F10's rewrite still follows |
| E7 | A press carries its opening (`_pressScope`, a new object at each `OpenPopover`, carried through a reload) and the anchored target the popover showed. The answer is acted on only in that opening while the popover shows that embed; otherwise it is dropped with nothing said. `SourceChecksAnsweredForTests` counts every answer that arrives, acted on or dropped | `APressAnsweredAfterTheCardWasRetargetedIsDropped` (a slow check, the target renamed and the link rewritten, a reload): red with the fix reverted (said "Target not found: renamed#Destination" and turned the new card unavailable); M35. `APressFromAPopoverClosedSinceIsDropped` (a slow check, a reload, the popover closed and Ctrl+E again): red with the fix reverted (the stale "there" answer closed the new popover and opened `target.md`); M36 |
| E8 | The spec's R11 line is marked superseded: the context menu facts skip where the desktop refuses a menu the keys (#1680), so those places are measured locally only; contract 40 and the PR body say so | |
| E9 | The bench's `MainMenu` is the window's own field (`Shell.MainMenu`), never a lookup: the menu sets no automation id, so the old lookup found nothing and F4's menu assertions measured nothing. The Witness always watches it. F4's assertion now carries the witness's trace | M37 (`IsEditorPopoverModal` never true) turns F4 red |
| E9's find | With the menu watched, F4's four rows without the palette went red: the menu turned on for a moment during the reload (D14's "the menu stays off" was never measured). A temporary stack trace at the flip (test-only, removed) showed the cause: `ReplaceItem` notifies its item (`NotifyItemChanged`) after disposing the old coordinator and before the carry is adopted and the host sees the new one; the workspace relays it to the window's modal read, which counts no disposed session as open (CB-38b's Codex round 2 guard), so the menu turned on, and off again when the host saw the new coordinator, in the same dispatcher turn. Fixed here, in this PR's own feature: a coordinator whose `CarryForReload` handed the popover on (`PopoverHandedOn`) still counts in `KeysAreInAnOpenPopover` until the host sees its replacement; a disposed session that handed nothing on still does not count | F4's rows red on the round's tree before this fix, green after; M47 (a handed-on session reads as closed) |
| E10 | Five facts, one per place that had none | `ARefreshWaitsWhileTheKeysAreInAContextMenuOnTheUnavailableBody`, `...InAContextMenuOnANestedCard`, `...InASurfaceOverTheUnavailableBody`, `...InASurfaceOverANestedCard`, `AReloadKeepsTheKeysOnACitationsBody`: pins; M43 (the content is the card alone), M44 (the waits do not read the content), M45 (a surface reads as out), M46 (no carry) |
| E11 | The signature writes a nested reason field by field (`AppendReason`), adds each image's alt, and counts the built card's decode outcome node by node (`AppendBuilt`: picture or none, warning or not, and each part's text, which names the image's type or why it is not shown). No card title is read | `ACardsSignatureTellsApartReasonsAndDecodeOutcomes` (two reasons whose fields join to the same text; one image decoded and failed): red with the fix reverted; M38, M39 |
| E12 | The remark and contract 40 say "the same note" (two sections of one note keep expansions matched by nested target); no code change | `ARefreshKeepsANestedCardsExpansionByItsTarget` (the reader's nested card open, another embed added before it): a pin; M40 (kept by position) turns it red |
| E13 | `PopoverContentKeys` ignores the host while the popover is closed | `AClosedPopoverHoldsNoKeysInItsContent` (windowless): red with the fix reverted; M41 |
| E14 | `ReplaceItem`'s catch writes `HostDiagnosticEvent.EditorPopoverCarryFailed` with the exception's type alone, then drops the popover as before; its comment says why it is dropped (no half-adopted popover stays open, and the tab's notifications still run). A tab-level seam (`PopoverCarryFaultForTests`) throws inside the carry's try | `ACarryThatFailsIsLoggedAndThePopoverClosed` (windowless; the line, the popover closed, no path in any line): red with the fix reverted; M42 |
| E15 | A dated note at the top lists what the Temp cleanup removed and says the lines that cite it name evidence that is gone; the superseded lines (Design 5, R11's line, #1955's surface line, the "not measured" surface line, round 2's fixed-wait line and D1's occurrence reason) are marked; the target folder is named, not written as an absolute path | |
| E16 | `nvda\drv.ps1`: a step log keeps only what NVDA logged between the step's two marks (its log's length at the step's start and at the end of its wait), and of that only speech lines and Slate's own UI Automation notifications (activity ID `slate-accessibility-announcement`); another program's notification is dropped with the first speech line that says its text, and only their number is written; the focus and its chain are written only while the focused element is in Slate's process. Checked on a made-up excerpt, not on NVDA's log. What it cannot tell apart is written in its header and here: speech another program causes without a UI Automation notification (a Windows notification read from its own window, another window's live region or name change, NVDA's own messages); a notification from another program that uses Slate's activity ID; the first speech of a text that both Slate and another program's notification said in one step; the speech of a foreign notification whose line this reader cannot parse; and speech NVDA logs after a step's end mark. NVDA's own log is only read; the driver never writes, rotates or deletes it. No log line was copied into anything that reaches the PR | |
| E6, E7, E12 | Fixed or pinned as above; none left for a ruling | |

**Files against the rulings.** The round touched `EditorInteractions.cs`, `WorkspaceViewModel.cs` (its 15 CRLF lines kept; edited byte by byte), `EditorInteractionPopoverHost.cs` (`KeysAreInAnOpenPopover`'s guard), `EditorEmbedPreview.cs` (the remark only), `HostLog.cs` (one enum member, admitted by the lead), `EditorPopoverOutsideChangeTests.cs`, `W2EditorInteractionTests.cs`, `TestWaitCensus.cs` (two fixed-delay entries) and contract 40 (this PR's own addendum). No other file.

**Round 3 runs, each with the build it ran on** (`build\mutate-delta.ps1`, `build\run-filter.ps1`, `build\hold-a.ps1` to `hold-c2.ps1`; summaries in `build\mutations-delta.txt` and `build\runs-delta.txt`):
- Red first (R0: every fix of the round reverted at once, the test seams kept; db563f34 plus the round's uncommitted edits, `SlateWindows.dll` 1545B8235D0D; 2026-12-08 21:24 to 21:26): the 15 new facts, 20 cases: 8 red (E1's two peer-edit rows, E6, E7's two, E11, E13, E14), 12 green (the pins of E4, E5, E10 and E12, and F8's four old rows).
- Green on the restored tree (7F519D9D1BEB; 21:25 to 21:26): 20 of 20. Then the facts class, `W2EditorInteractionTests` and five censuses (`TestWaitCensus`, `EmbedPreviewTitleCensus`, `EmbedUnavailableSurfaceCensus`, `ShellSealAdmissionCensus`, `SaveChainAdmissionCensus`; 21:28 to 21:31): 882 cases, 878 passed, 4 failed, F4's four rows without the palette (E9's find, above). One diagnostic run of F4 with a temporary stack trace at the flip (21:33; the trace is gone from the source).
- After the handed-on fix (DDCFFC284674; 21:36 to 21:40): the same classes and censuses plus CB-38b's `EditorPopoverPresenceAndSwapTests` and `ModalPopoverTests`: 937 of 937 passed.
- `dotnet format apps/slate-windows/SlateWindows.slnx --verify-no-changes --include` the nine C# files the branch changes: exit 0 on the round's tree, and exit 0 on the merged head.
- Committed 3a08a202 (the code and the facts) and a5f801f8 (contract 40); `SlateWindows.dll` 1615A045453F. Line endings: every changed file has the same numstat with and without `--ignore-cr-at-eol`; `WorkspaceViewModel.cs` keeps its 15 CRLF lines.

**Round 3 mutations** (on a5f801f8, 21:42 to 21:46, and M48 at 21:54; each applied, built with a changed `SlateWindows.dll`, run against its facts, and the original bytes written back; after each batch the rebuilt DLL equals 1615A045453F):

| Mutation | Turned red |
|---|---|
| M31 a request key without the revision (E1) | F8's two peer-edit rows (its four other rows stay green) |
| M32 the carry says the keys were not in the content (E4) | `ARefreshWaitsWhileTheKeysAreInASurfaceOverTheCardAcrossAReload` |
| M33 the nearest, not the occurrence (E5) | `TheFollowKeepsTheOccurrenceTheReaderOpened` |
| M34 the line fallback takes a neighbour (E6) | `AnEmbedRemovedFromALineThatHoldsAnotherKeepsWhatThePopoverShows` |
| M35 a press answers whatever the popover shows (E7) | `APressAnsweredAfterTheCardWasRetargetedIsDropped` |
| M36 a press answers a popover opened since (E7) | `APressFromAPopoverClosedSinceIsDropped` |
| M37 the menu stays on under the popover (E9) | F4's four rows without the palette (under the palette the palette turns the menu off) |
| M38 a nested reason as one string (E11) | `ACardsSignatureTellsApartReasonsAndDecodeOutcomes` |
| M39 the signature without the decode outcome (E11) | `ACardsSignatureTellsApartReasonsAndDecodeOutcomes` |
| M40 the expansion kept by position (E12) | `ARefreshKeepsANestedCardsExpansionByItsTarget` |
| M41 a closed popover takes the keys (E13) | `AClosedPopoverHoldsNoKeysInItsContent` |
| M42 a failed carry leaves no trace (E14) | `ACarryThatFailsIsLoggedAndThePopoverClosed` |
| M43 the content is the card alone (E10) | the unavailable body's menu and surface facts |
| M44 the waits do not read the content (E10, M30's edit) | none: `ARefreshWaitsWhileTheKeysAreInAContextMenuOnANestedCard` stays green, since the content flag stays true from the field the menu was opened on and this edit changes no read on that path. Recorded as the wrong mutation for this place; M48 is the right one |
| M45 a surface over the popover reads as out (E10) | the surface facts over the unavailable body and over a nested card |
| M46 no carry (E10) | `AReloadKeepsTheKeysOnACitationsBody` |
| M47 a handed-on session reads as closed (E9's find) | F4's four rows without the palette |
| M48 the content walk stops at a context menu (E10) | `ARefreshWaitsWhileTheKeysAreInAContextMenuOnANestedCard`, `...OnTheUnavailableBody` |

**The merge (E3).** `origin/main` d153d44c merged as a merge (24246aca). Contract 40 conflicted only at CB-38b's last line: the correction bullet stays inside CB-38b's section, after "Not changed here" and before "### Plan 47 CB-40"; CB-40's section and its dated line (#2121) are as on main; the R-9 addendum stays at line 35, after CB-45b's (Principal V's reading of ruling 6, 2026-12-08); the file ends with a newline. `SaveChainAdmissionCensus.cs` merged with both sides (`GetFileSummary` and `ReseatInPlace`), and `TestWaitCensus.cs` with both. Bindings regenerated in this worktree's own cargo target folder (CARGO_BUILD_JOBS 4; cargo had nothing to rebuild, no crate changed since f46dfe88) and the solution built in Release: `SlateWindows.dll` 69EE995EDCD2 at 24246aca.

**On the merged head** (24246aca, `SlateWindows.dll` 69EE995EDCD2, clean tree; `build\regress5.ps1` inside a hold of the desktop lock, 2026-12-08 22:04 to 22:20, no key held after it): the trigger ledger `--check` exit 0 (244 top-level keys); then every census (`tier=census`) and the 22 classes that touch the editor popover, the embed card, the reload, the re-seat, the right pane and the rescan (the list is in the script): 2,653 of 2,653 passed, none skipped. `GraphSearchFailureDetailTests` is not in that filter.

## Codex round 1's C1-1, fixed (2026-12-08)

**The rule** (Principal V, 2026-12-08): the follow moves to another embed only when it can prove it is the same one; anything else keeps what is shown. The fix closes the class, not the spelling: every route by which the follow or a refresh chooses an embed is checked against it below.

**What changed** (`EditorInteractions.cs` only, and the facts):
- A popover's presentation keeps where it took its embed: an `EmbedPlace` (the editor's text then, the embed's UTF-16 span in it, and how many embeds its line held). It replaces the occurrence, the count of occurrences and the line count. Its printed form leaves the text out.
- `FindTheShownEmbed` takes the place and the text now and returns an embed only through one of three proofs, the first that finds an embed exactly where it points: (1) the embed's line is kept by a patience line diff (the lines both texts share at either end; between them, the lines each side holds exactly once, in the longest order both keep; the same again between the two of those around the line; at most 64 rounds, then nothing is proved), and an embed sits at the same columns of the line it is kept as; (2) nothing outside the embed changed, and an embed sits at exactly the span its rewrite takes; (3) nothing outside its line changed, the line held that embed alone, and what replaced the line holds exactly one embed. The occurrence match, the nearest-embed choice and the line-number fallback are gone (`OccurrenceOf`, `NearestTo`).
- A dirty tab keeps what it shows for every kind (before: a loading preview there was followed against the saved note's link bytes, which do not describe the editor's text). The ask-again has already asked for the embed it shows.
- `ShownEmbedKey`: a request a popover asks for again with the embed it shows (a reload's carried card presented again, a preview still loading asked for again) is keyed as Ctrl+E's only while the editor's text is the one the embed was taken from; once the text has changed the key is set apart (`unproved:`), so Ctrl+E on whatever sits at the old place now is asked for, not swallowed as the request the popover shows.

**Every route, against the rule:**

| Route | How it meets the rule | Facts (mutation that turns them red) |
|---|---|---|
| The occurrence match after D1 | Replaced by proof (1): the line is the same line by the diff, the embed at the same columns of it | D1 `TheFollowKeepsTheSectionTheReaderOpened`, E5 `TheFollowKeepsTheOccurrenceTheReaderOpened`, F12 `AMovedEmbedKeepsItsCardAndItsLine` (M51 the first line of the same text: E5; M52 a line kept only at its number: D1) |
| The line fallback | Replaced by proofs (2) and (3): nothing outside the embed, or nothing outside its line, changed | F10 `TheEmbedFollowsALinkRewrite`; new `AnEmbedRewrittenBesideAnotherIsFollowed` (M54 no second proof); new `AnEmbedWhoseLineIsRewrittenIsFollowed` (M55 the first proof that points decides); C1-1's new `ADeletedLineKeepsWhatThePopoverShows` (close, card-text, loading-close; red with the fix reverted, and M49 the third proof by line number); E6 `AnEmbedRemovedFromALineThatHoldsAnotherKeepsWhatThePopoverShows` (M50 the third proof without "the line held it alone") |
| `SameOutcome`'s comparison | Chooses no embed: it compares the outcome of the embed a proof found with what is shown and decides only whether the card is rebuilt; its unchanged branch records the proved place | `AnUnchangedCardIsNotRebuilt`, F12, `ACardsSignatureTellsApartReasonsAndDecodeOutcomes` |
| The carried replay after a reload | Presents what the old coordinator showed, choosing no new embed; its request key had claimed the old span in the new text, unproved, so Ctrl+E on what now sat there was taken for it. Now keyed apart once the text changed; the follow then proves the place or keeps | new `CtrlEOnTheEmbedNowAtTheShownPlaceIsAskedFor` (close row) (M53 a carried request keyed as Ctrl+E's) |
| The ask-again of a preview still loading | Asks for the embed it shows (its own link), never another; the same key claim, the same fix | `CtrlEOnTheEmbedNowAtTheShownPlaceIsAskedFor` (loading-close row) (M53); F8 `ALoadingPreviewIsAskedForAgain`, D6 `ALoadingPreviewWhoseEmbedIsGoneIsAskedForAgain` |
| A dirty tab's loading preview | Followed before against link bytes that describe the saved note, not the editor's text; now it keeps what it shows | F8's peer-edit rows (the ask-again resolves the shown embed) |
| A press (Call 8) | Chooses no embed: acted on only in its own opening while the popover shows the embed it showed (E7) | `APressAnsweredAfterTheCardWasRetargetedIsDropped`, `APressFromAPopoverClosedSinceIsDropped` |

**The conservative cost, taken on purpose:** a rewrite of the shown embed's line together with any other change in the same write keeps the old card (so does an embed whose line both moved and changed, and a line the diff cannot place, one neither shared at the note's ends nor held once between the lines around it); the card shows what it showed, its Open source answers by Call 8's check, and Ctrl+E on the embed asks for it afresh. Recorded in contract 40's addendum.

**Runs** (`build\r2.ps1` inside one hold of the desktop lock, 2026-12-08 22:37 to 22:46, no key held after it; summaries in `build\runs-delta.txt` and `build\mutations-r2.txt`):
- Green on the working tree (24246aca plus the fix, `SlateWindows.dll` 0CB7509F4B59): the facts class, `W2EditorInteractionTests`, CB-38b's `EditorPopoverPresenceAndSwapTests` and `ModalPopoverTests`, and the five censuses of hold B: 944 of 944 passed.
- Red first (R1: HEAD's `EditorInteractions.cs` put back whole, the new facts kept; 69EE995EDCD2): of 13 cases, 4 red: `ADeletedLineKeepsWhatThePopoverShows`'s three rows, and `CtrlEOnTheEmbedNowAtTheShownPlaceIsAskedFor`'s loading row (before the fix the follow took the rewritten embed, whose span equals the shown one's, and its key equality kept the request in flight for the shown link: the same class, already there). Green on R1: the close row (the old fallback followed the rewrite, so Ctrl+E was the request shown), `AnEmbedRewrittenBesideAnotherIsFollowed` and `AnEmbedWhoseLineIsRewrittenIsFollowed` (the old fallback also followed these), and the pins F10, F11, F12, D1, E5, E6.
- `dotnet format --verify-no-changes --include` both changed C# files: exit 0. Trigger ledger `--check`: exit 0 (244 keys).

**Round 2 mutations** (each applied, built with a changed `SlateWindows.dll`, run against its facts, and the original bytes written back; afterwards the rebuilt DLL equals 0CB7509F4B59). M33 and M34 of the delta round find code this fix removed; M51 and M50 take their places.

| Mutation | Turned red | Stayed green |
|---|---|---|
| M49 the third proof by line number | `ADeletedLineKeepsWhatThePopoverShows`, all three rows | |
| M50 the third proof without "the line held it alone" | E6 | |
| M51 the first line of the same text | E5 | |
| M52 a line kept only at its number | D1 | F12 and E5: their insertions touch the shown line, so the third proof (nothing outside the line changed, one embed in what replaced it) proves the same embed; D1's insertion is apart from it |
| M53 a carried request keyed as Ctrl+E's | `CtrlEOnTheEmbedNowAtTheShownPlaceIsAskedFor`, both rows | |
| M54 no second proof | `AnEmbedRewrittenBesideAnotherIsFollowed` | F10 (the third proof also proves it: its line held that embed alone) |
| M55 the first proof that points decides | `AnEmbedWhoseLineIsRewrittenIsFollowed` | |
- Committed c63123ba (the fix and the facts) and d4d11764 (contract 40); pushed fast-forward. Every census (`tier=census`) on d4d11764 (`SlateWindows.dll` 0CB7509F4B59) inside a hold, 22:48 to 22:51: 310 of 310 passed, no key held after it.
- Codex round 2 on d4d11764: no finding against this fix; one finding elsewhere (C2-1, a press's answer after a refresh moved the card to another file), recorded in `codex-r2.md`.

### C2-1 (Codex round 2): a press acts only while the popover points where it was pressed (2026-12-08)

Principal V's go: fix it in `EditorInteractions.cs` only; a press's answer acts only while the popover still points where the press pointed; otherwise it is dropped, silently.

**The fix** (`AnswerTheSourceCheck`, new `PointsWhereThePressPointed` and `HoldsNestedCard`): for the popover's own card (Open source, or the card's own Jump to source, `nestedTarget` null) `PopoverSourcePath` must still equal, ordinal, the path the press checked; for a nested card's Jump to source the shown card (`PopoverEmbedRoot`, every nested level) must still hold a nested card with that `NestedTarget` whose `SourcePath` is that path. A refresh that finds the target gone keeps `PopoverSourcePath` (Call 8), and a reload's replay keeps the carried path, so the gone-target answers and D25's answer still act. Cost, recorded in contract 40: paths compare as the card spells them, so a rename that changes only a path's case drops a press made before it; the reader presses again.

**Facts** (in `EditorPopoverOutsideChangeTests`):
- (a) `AnOpenSourcePressOnATargetThatMovedSaysNothing`, rows `moved` (`target.md` moved to `b/target.md`) and `sibling` (`a/target.md` deleted with `b/target.md` present): Open source's check parked, the refresh moves the card to `b/target.md`, the check released: nothing said, the card and `PopoverSourcePath` on `b/target.md`, Open source shown, the keys kept.
- (b) `AnOpenSourcePressOnATargetANearerNoteReplacedOpensNothing`: the card on `b/target.md`; a nearer `target.md` appears and the card follows it; the check of `b/target.md` (still there) released: nothing opens, nothing said.
- (c) `ANestedJumpToSourceOnANoteThatMovedSaysNothing`: the nested card's Jump to source pressed with the check parked, the keys back to Close, `inner.md` moved to `b/inner.md` and the card built again with the nested card there: nothing said, nothing opens.

**Runs** (`build\r3.ps1` inside one hold of the desktop lock, 2026-12-08 23:02:34 to 23:11:19, the lock file gone after the release, no key held; summaries in `build\mutations-r3.txt` and `build\runs-delta.txt`; `%LOCALAPPDATA%\Slate` unchanged before and after):
- Red first, R3 (`build\mutate-r3.ps1`: d4d11764's `EditorInteractions.cs` put back whole, the new facts kept; `SlateWindows.dll` A62DBEB07CCD): 4 of 4 red. (a) both rows: the card turned to "Embed preview for target. Target not found: target#Destination." after it had followed to `b/target.md`; (b): the active tab was `b/target.md`; (c): "Embed preview for inner. Target not found: inner." was said.
- M56 the guard without the path (the root's comparison replaced by `PopoverSourcePath is not null`, the nested card's by `nested.SourcePath is not null`; F39C1FA75040): 4 of 4 red, each with the same message as R3.
- Restored and rebuilt: `SlateWindows.dll` 7D2710D5ABF7, equal to the working tree's.
- Green on the working tree (7D2710D5ABF7): hold B's classes (the facts class, `W2EditorInteractionTests`, `EditorPopoverPresenceAndSwapTests`, `ModalPopoverTests` and five censuses): 948 of 948 passed, among them the four new rows, D25 `APressAnsweredAfterAReloadIsAnsweredByTheNewSession`, `AVanishedTargetKeepsOpenSourceAndItsPressAnswers`, `AnOpenSourcePressOnAGoneTargetOpensNothing`, `ANestedJumpToSourceOnAGoneTargetSaysItsSentence`, `ARefreshOrAPressWaitsWhileTheKeysAreOnTheCardsJumpToSource` (three rows), E7's two facts and D10.
- Every census (`tier=census`), same build: 310 of 310 passed.
- `dotnet format apps/slate-windows/SlateWindows.slnx --verify-no-changes --include` the two C# files: exit 0.
- Committed 0dc991bf (the fix and the facts) and fd75c52b (contract 40); pushed fast-forward.
- Codex round 3 on fd75c52b: needs-attention, two findings outside the C2-1 guard (C3-1 a reload's carry drops a press's deferred turn; C3-2 a loading preview's ask-again is skipped when the keys leave before it runs), both confirmed by reading, recorded in `codex-r3.md`; no finding against C2-1's fix. Not fixed; they wait for Principal V.

### C3-1 and C3-2 (Codex round 3): work that waits, across a reload and wherever the keys go (2026-12-08)

Principal V's go on both, each closed as a class: C3-1, deferred work lost across the coordinator swap; C3-2, queued work gated by where the keys are when it runs rather than by the opening it was queued in. For C3-2 the owner's call stands: ask again in the same opening, never close (CB-38c exists so the popover survives an outside change; a loading preview that resolves while the keys are away is "refresh where the keys are not" applied). `EditorInteractions.cs`, the facts file and contract 40's addendum only.

**C3-1, every piece of state the coordinator holds that a later moment acts on, and its answer at a reload:**

| State | What acts on it later | Pending at a reload? | Answer |
|---|---|---|---|
| A press's turn of the card to unavailable (now `_pendingTurn`; before, a closure chained into `_whenTheKeysLeave`) | the keys leaving the content | Yes: Codex's schedule | **Carried as data**: `PopoverCarry.Turn` (`CarriedTurn`: the anchored target and path the press checked, and the reason said), handed on only while it belongs to the presentation's outcome object and to the opening. Checked again at adoption (the replayed presentation holds the carried outcome object, the same anchored target, `PointsWhereThePressPointed(path)`) and again when it would act (`TurnTheCardOnItsPress`: `StillTheOpening`, the outcome object, the anchored target, the path). |
| A refresh's outcome waiting for the keys (`_whenTheKeysLeave`) | the keys leaving the content | Yes | **The data it came from is carried and checked again; the outcome is not.** The shown embed's link and place are in `PopoverCarry.Presentation`; the new coordinator's follow checks them against the note as it is now (the opening, `_followOpening`; the embed proved by the text, `FindTheShownEmbed`) and asks for the refresh again, whose outcome is compared (`SameOutcome`, by the anchored target and what core resolved) and waits for the keys as before. The old outcome itself publishes only for the note's saved bytes, the editor's revision and the session generation it was resolved at (`PublishEmbedPreview`'s guard), so one coordinator also drops it once the note's text moves; carrying it would present across a reload what one coordinator does not. Where nothing is proved the card keeps what it shows, as in one coordinator. |
| A refresh in flight (`_embedResolve`, `_embedRequestKey`, `_requestIsRefresh`) | its outcome publishing | Yes | As the row above: the old coordinator's publish returns on `_disposed`; the follow asks again from the carried presentation where the text proves the embed. |
| A preview still loading (its request in flight) | its outcome publishing | Yes | Carried as the presentation (link, line, span, place); the adoption asks for it again at once (`AdoptCarriedPopover`'s loading branch, D6), in the carried opening, said only if the keys are in the popover when it lands (C3-2). |
| A queued ask-again (`AskAgainForTheLoadingPreview`, Background) | the dispatcher | Yes, when queued just before the reload | On the old coordinator it does nothing (`StillTheOpening` is false once disposed); the adoption asks again itself (row above). |
| A follow waiting for the links (`_followOpening`; before, `_followPending`) and a queued `FollowTheEmbed` | the links' publication | Yes | Set again by the adoption to the carried opening; the old coordinator's publication returns on `_disposed` and its queued follow on `StillTheOpening`. |
| A press's check out on the pool (`OpenSourceAfterACheck`) | its answer at Input priority | Yes | Already forwarded to the tab's current coordinator (D25), checked there by the opening, the anchored target and the path (E7, C2-1). |
| The popover's focus request (`_popoverFocusPending`) | the host, on open or on its Loaded | No | The host takes it at the open when loaded (`Interaction_PopoverFocusRequested`) or at its Loaded (`PopoverHost_Loaded`); the keys can be in the popover only once its host is loaded, so a carried popover has none pending. |
| The hovered citation's close timer | its tick | Not deferred work for the carried popover | It stands down while the keys are in the popover; the carried citation's coordinator holds the keys flag and starts it when they leave (`PopoverKeysLeft`). |
| A Ctrl+E waiting for the links (`_pendingEmbedPreview`), a hover waiting for them (`_pendingHoverUtf16`, `_pendingHoveredCitationByteOffset`), the math refresh, the close's focus request | the links, the timer, the dispatcher | Not popover state | No popover the keys are in belongs to them: a pending Ctrl+E is the editor's request (a popover it opens is a new opening), cancelled when the coordinator is disposed (`Dispose`) and checked against the editor's revision when it is taken; the hovers are cleared by `Dispose` and `InvalidateExternalState`; the math refresh is editor decoration; the close's focus request follows a close. Outside the carry. |

**C3-1, a decision of mine for Principal V to check:** a new request (`TakeRequest`) no longer drops a press's turn; it drops only a waiting refresh outcome, as before. Before, a follow's refresh started after the press cleared the turn with `_whenTheKeysLeave`; a refresh that then never presented (dropped by `PublishEmbedPreview`'s guard because the note's text moved again before it landed) lost the turn in one coordinator too, the same class. Now the turn waits, is taken after any outcome that waited with it, and checks the outcome object: a newer outcome presented first replaces it, and the turn is dropped with nothing said. This is also what makes the re-check row below reach the check at all.

**C3-2, every callback the coordinator queues at Background priority, and its gate:**

| Callback | Queued by | Gate when it runs | Answer |
|---|---|---|---|
| `AskAgainForTheLoadingPreview` | `FollowAfterAnOutsideChange` | was the keys in the popover now (`KeepsPopoverOverAnOutsideChange`) | **Fixed**: the opening the change kept (`StillTheOpening(opening)`, captured when queued). A followed `PreviewEmbed` keeps that opening (`OpenPopover(newOpening: false)`), so the follow queued with it still acts. Its outcome is said only if the keys are in the popover when it lands (`_requestAskedAgain`). |
| `FollowTheEmbed` | `FollowAfterAnOutsideChange`; also called from `PublishArtifactCache`, itself queued at Background | was the keys in the popover now | **Fixed**, same class: the opening (`_followOpening`, set by the change or the adoption, cleared on close and when the links fail). |
| `PublishEmbedPreview` | `ResolveEmbedPreview` | the request's generation and key, the tab's path and saved bytes, the editor's revision, the session generation | Not gated by the keys. Where the keys are when it lands decides only whether a refresh waits (the content) and whether an asked-again outcome is said, by design. |
| `PublishArtifactCache` | `QueueArtifactCacheRefresh`'s worker | generation, path, saved bytes, session | Not gated by the keys. |
| `PublishCitationCache` | `QueueCitationCacheRefresh`'s worker | the same; a pending hover's offset | Not gated by the keys. |
| `PublishMathRanges`, `PublishMathRefreshFailure` | the math worker | the revision | Not popover work. |
| `ClosePopover`'s focus restore | `ClosePopover(requestFocus: true)` | the focus request's generation and the popover closed | Not gated by the keys. |
| The hovered citation's close timer (a `DispatcherTimer` at Background) | the hover and `PopoverKeysLeft` | the keys in the popover at the tick | Gated by the keys on purpose (CB-38b Design 8): a hovered citation closes only when the keys are not in it, judged when it would close. Not work an outside change queued. |
| (Input priority) the press's answer | `OpenSourceAfterACheck` | the opening, the anchored target, the path | Already the opening (E7, C2-1). |

**The fix** (`EditorInteractions.cs`): C3-1, the turn as data (`_pendingTurn`: a `PendingTurn` of the outcome object shown when the press was answered, the opening, and a `CarriedTurn`); `AnswerTheSourceCheck`'s deferred branch sets it; `PopoverContentKeys` takes it when the keys leave, after any refresh outcome that waited with it; `TurnTheCardOnItsPress` checks the opening, the outcome object, the anchored target and the path before it turns the card, silently; `CarryForReload` hands it on in `PopoverCarry.Turn` while it belongs to the presentation's outcome and the opening; `AdoptCarriedPopover` keeps it only where the replayed presentation holds that outcome, the same anchored target and `PointsWhereThePressPointed(path)`, and takes it at once when the keys are not in the content; `TakeRequest` no longer drops it; closing and a new opening do. C3-2, `StillTheOpening(opening)` (not disposed, open, the same `_pressScope`) gates the ask-again (the opening captured when it is queued) and the follow (`_followOpening` in place of `_followPending`, set by the change and by the adoption); a followed `PreviewEmbed` keeps the opening while the popover is open (`OpenPopover(newOpening: false)`); `_requestAskedAgain` makes an asked-again outcome silent when it lands with the keys out of the popover.

**Facts** (in `EditorPopoverOutsideChangeTests`):
- C3-1, `APressTurnThatWaitsForTheKeysIsCarriedAcrossAReload`, rows `removed` (the embed's paragraph removed) and `rewritten` (its line rewritten together with a line added at the end): the keys on the card's own Jump to source, `target.md` deleted, the press answered (the sentence said once, the card kept, the turn waiting); the write and a Watcher run reload the note into a new coordinator (the follow proves nothing); the keys to Close: the card turns to the not-found card, the keys stay on Close, nothing more is said.
- C3-1, the re-check after the reload fails, `ACarriedPressTurnOnAPopoverThatNowPointsElsewhereIsDropped`: the same press, then the line rewritten to `![[inner]]`; the follow after the reload proves the embed and its refresh resolves `inner`, waiting for the keys; the keys to Close: the card for `inner` is shown, the carried turn finds another outcome and another target and is dropped, nothing more is said.
- C3-2, `ALoadingPreviewIsAskedForAgainWhereverTheKeysWent`, rows `automation` (a UI Automation focus move to the editor's text area) and `input` (Ctrl+Alt+Left from Close queued at Input priority, a window chord that gives the keys to the Files region): a loading preview, the keys on its Close, a same-path peer's edit mirrored (the ask-again queued at Background), the keys moved out before it runs; the resolve released: the card is shown, the popover stays open, the keys stay where they went, and nothing is said beyond the move's own region sentence.
- C3-2, the opening closed before the callback, `AnAskAgainQueuedForAPopoverClosedSinceAsksForNothing`: the same edit, then Close's command before the queued ask-again runs: no request, the popover stays closed, nothing said.
- C3-2, the follow, `AFollowActsInItsOpeningWhereverTheKeysWent`: the keys on Close, two lines inserted above the embed and the note reloaded with the new coordinator's link read parked; the keys moved to the editor by UI Automation; the links released: the header names source line 8, the popover stays open, the keys stay in the editor, nothing said.

**The input row's first schedule, found false and replaced.** It used Ctrl+Alt+Right from Close; in the peer bench that gives the keys to the peer's pane, whose tab's activation closes the popover (`Deactivate`, `CloseTransientUi`) on any build, so the row was red on R4 and M59 for that reason and red on the fixed build too (`green-r4`: 954 of 955, only that row). It now uses Ctrl+Alt+Left (the pane is the leftmost), and R4 and M59 were run again on it.

**Runs** (`build\mutate-r4.ps1`, summaries in `build\mutations-r4.txt` and `build\runs-delta.txt`, logs `build\r4-<name>.log`; each entry applied to the working tree's source, built with a changed `SlateWindows.dll`, run against its facts, and the original bytes written back with a fresh mtime; the working tree's `SlateWindows.dll` is 78B0E92398BD before and after each pass):

| Entry | Turned red (how it died) | Stayed green |
|---|---|---|
| R4, fd75c52b's `EditorInteractions.cs` put back whole, the new facts kept (C89238F636F2; first hold 23:44, the input row again in the second hold 00:21) | `APressTurnThatWaitsForTheKeysIsCarriedAcrossAReload` both rows ("the card did not turn to the not-found card once the keys left": the card still "Embedded section: Destination from target.md" after the reload, with the sentence said once before it); `ALoadingPreviewIsAskedForAgainWhereverTheKeysWent` both rows ("the preview never resolved: 'Loading embed preview, source line 5'", the keys in the editor, or in the Files region after its "Files." sentence); `AFollowActsInItsOpeningWhereverTheKeysWent` ("the header does not name the embed's new line": still source line 5) | `ACarriedPressTurnOnAPopoverThatNowPointsElsewhereIsDropped` (the old carry drops the turn, so nothing turns the card; it guards the re-check, M58), `AnAskAgainQueuedForAPopoverClosedSinceAsksForNothing` (the old gate also asks nothing of a closed popover) |
| M57 the carry hands on no turn (`? pending.Checked` to `? null` in `CarryForReload`; E726C88B8586) | `APressTurnThatWaitsForTheKeysIsCarriedAcrossAReload` both rows, the same message as R4 | the re-check row |
| M58 the turn acts unchecked (the outcome, anchored-target and path checks in `TurnTheCardOnItsPress` replaced by `outcome is null`; 2035880FD7D2) | `ACarriedPressTurnOnAPopoverThatNowPointsElsewhereIsDropped`: "Embed preview for inner. Target not found: target#..." (the carried turn turned the `inner` card into target's not-found card) | both main C3-1 rows |
| M59 queued work gated by the keys again (`StillTheOpening(opening)` back to `KeepsPopoverOverAnOutsideChange` in the ask-again and in the follow; A8BF8C303A49) | `ALoadingPreviewIsAskedForAgainWhereverTheKeysWent` both rows and `AFollowActsInItsOpeningWhereverTheKeysWent`, the same messages as R4 | `AnAskAgainQueuedForAPopoverClosedSinceAsksForNothing` |
- Green on the working tree (`SlateWindows.dll` 78B0E92398BD), hold B's classes (the facts class, `W2EditorInteractionTests`, `EditorPopoverPresenceAndSwapTests`, `ModalPopoverTests` and five censuses): first hold 954 of 955 (only the input row's first schedule, above); second hold, with the input row on Ctrl+Alt+Left, 955 of 955 passed, among them the seven new rows, D25, D4's `ARefreshOrAPressWaitsWhileTheKeysAreOnTheCardsJumpToSource` (three rows), F8, D6, E7's two facts and C2-1's four rows.
- Every census (`tier=census`), same build: 310 of 310 passed in each hold.
- Holds of the desktop lock: `build\r4.ps1` 2026-12-08 23:43:12 to 23:54:13 and `build\r4b.ps1` 2026-12-09 00:19:43 to 00:30:36 (taken by `build\wait-then-hold.ps1` once the lock had been absent 125 s, after Principal W's team's hold and worker V3's); the lock file gone after each release; no key held after each; `%LOCALAPPDATA%\Slate` 48156 files, 0 differences, before and after.
- `dotnet format apps/slate-windows/SlateWindows.slnx --verify-no-changes --include` the two C# files: exit 0. `python scripts/a11y_trigger_ledger.py --check`: "A11y ledger current: 244 top-level keys.", exit 0.
- Committed 9bd5929c (the fix and the facts) and c24d33c8 (contract 40's addendum: the C3-1 and C3-2 rules, the evidence names and the witnesses); pushed fast-forward from fd75c52b.
- Codex round 4 on c24d33c8: approve, no material findings ("No supported blocker found across the branch diff"), recorded in `codex-r4.md`.

## Round 5: the second delta red team (`redteam-delta2.md`, 2026-12-09) and Principal V's rulings

The lead ordered a fresh delta red team on 24246aca..7d640101 before the whole run. It found 0 critical, 0 high, 2 medium and 7 low. Principal V ruled each one, and ruled again on three points I raised during the fold (L5's number, M64's survival, R0). This round folds them, red first. Files: `EditorInteractions.cs`, the two fact files and contract 40 only.

**M1, fixed: the newer state wins.** A press's turn is stamped with the request generation (`_embedGeneration`) when the press is answered (`AnswerTheSourceCheck`), or when a reload's adoption keeps a carried turn (`AdoptCarriedPopover`, after its replay). In `PublishEmbedPreview`, after the guard that drops an outcome whose note bytes, editor revision or session generation have moved, an outcome that shows the target (`Shown`), for a request asked after the stamp, drops the turn before any branch: unchanged, moved, waiting for the keys, or presented. An `Unavailable` outcome agrees with the press and keeps it. Contract 40's rule sentence and its reason now say this, in the same words.

Why the stamp is sound: an outcome lands only while the session generation it was asked at still stands, and every scan moves that generation. A change the press's check could see (the target back) reaches the coordinator only through a run, whose follow asks for the embed at the run's new generation, after the answer. So the outcome that decides is a request with a generation above the stamp. The bound: a request asked between the press and its answer (the check is one `CanonicalPath` call off the dispatcher, and its answer comes back at Input priority, ahead of Background work) carries a generation at or below the stamp, and its outcome is not counted as newer. That needs a run to land inside the check, with the target back between the check's read and the resolve's read; it is named here and in contract 40, not tested.

**R0, ruled by Principal V: kept as it is, and pinned.** A refresh asked before the press, whose outcome shows a changed target and waits for the keys; then the press on a target deleted since (its sentence said once); then the keys leave: the older outcome is presented first, and the turn, checked again, finds another outcome shown and is dropped. The deletion the press found also starts a Watcher run, whose refresh resolves the target as gone and is presented with nothing said once the keys are away, so the card reaches the not-found card within that run. Contract 40 states it beside M1's rule: a press's turn yields to a refresh outcome on either side of it, and the next run brings the card to what the vault holds. The fact, `APressTurnYieldsToARefreshAskedBeforeItAndTheNextRunCatchesUp`, drives that schedule whole and shows the deletion's run does turn the card, so R0 is a cost, not a defect. It is the one schedule where `TurnTheCardOnItsPress`'s outcome-identity check decides: M58 below.

**L1, under M1's rule.** A refresh outcome that shows the target and waits for the keys has dropped the turn before it waits, so a reload that drops the waiting outcome carries no turn. `CarryForReload` is unchanged. The C3-1 inventory gains the inverse row:

| State | What acts on it later | Pending at a reload? | Answer |
|---|---|---|---|
| A press's turn together with a refresh outcome that waits for the keys and shows the target | the keys leaving the content | Yes: the red team's L1 | **Not carried.** The outcome, asked after the press, dropped the turn when it landed (M1), before it waited; the waiting outcome itself is not carried (the row for `_whenTheKeysLeave` above). The new coordinator's follow asks again where the text proves the embed; where it proves nothing, the card keeps what it showed, the cost below. An unavailable outcome that waits keeps the turn, and the turn is carried (`APressTurnWhoseTargetIsStillGoneIsCarriedAcrossAReload`). |

**M2, fixed.** After a follow that proves nothing, the note's text then, and the session generation, become the baseline (`_unprovedFollow`). A later follow that finds the note's text still that text, at a new session generation (a later run), resolves the shown link again in place, by its anchored target, with the span and place the popover shows and a key set apart from Ctrl+E's (`ShownEmbedKey`, `RefreshTheShownLinkInPlace`, `StartRefresh`'s new key argument), as the loading ask-again does; its outcome is compared and handled as every refresh. It is the same link, so the card cannot move to another embed. A follow in the same run (the same session generation) asks for nothing, so the write that proved nothing asks for nothing itself (`AnUnprovedWriteAsksForNothingAtASecondFollowInItsRun`, added for M64). A follow that proves its embed clears the baseline; so do a close and a new opening. A preview still loading is not refreshed here: `FollowAfterAnOutsideChange` has queued its ask-again already. `ADeletedLineKeepsWhatThePopoverShows` and `AnEmbedRemovedFromALineThatHoldsAnotherKeepsWhatThePopoverShows` are unchanged and green.

The cost, as contract 40 now states it: an unproved write keeps the card as it was, the line in its header from before the write, and its place (the text it was taken from); a change to the target that the write's own run brought is not shown. A later run that leaves the note's text as that write left it (its target changed, deleted or written back, or another note changed) is followed. A later change to the note's own text is followed only where the texts prove the embed from that older place, which the unproved write usually defeats; where it proves nothing its text becomes the new baseline, and runs after it that leave the note alone follow the target again.

**L2.** `ALoadingPreviewWhoseEmbedMovedWithoutAReloadNamesItsNewLine` drives the adopt-source route with two lines added above, indexed first (`VaultSession.Rescan`, which the host does not hear) and then adopted in place (`RebaselineToRead`), so one coordinator runs the ask-again and then the follow; M67 (`newOpening: true`) turns it red. `ALoadingPreviewOnADirtyTabResolvesTheEmbedItShows` tells apart the dirty-tab return from its old condition (`IsDirty && Kind is not Loading`): a peer's mirrored edit removes the note's first embed, of another note and spelled at the same length, so the shown embed now sits at the first one's old place; the saved note's links put the other note's embed there, which the old condition follows (M68). The asked-again silence was mutated and run (M69).

**L3, guards with no reachable schedule, kept and not counted as tested:**
- `AdoptCarriedPopover`: the take-at-once branch (`if (!_contentHoldsTheKeys) TakeThePendingTurn()`): a carried turn implies the keys were in the content at the carry. Its three re-checks after the replay (the replayed outcome object, the anchored target, `PointsWhereThePressPointed`) are true right after the replay.
- `CarryForReload`: the two identity checks (the turn's outcome object is the presentation's, the turn's opening is the popover's): a close and a new opening clear the turn, and no presentation with another outcome is made while a turn waits and the keys are in the content (a refresh waits; a Ctrl+E opens anew).
- `TurnTheCardOnItsPress`: the opening, anchored-target and path checks are implied by the outcome-identity check.

What M58 proves, restated: the outcome-identity check in `TurnTheCardOnItsPress` only. Since M1, `ACarriedPressTurnOnAPopoverThatNowPointsElsewhereIsDropped` no longer reaches that check (M1 drops the turn first), so M58 survived it in the first pass; R0's fact is the reachable schedule, and M58 dies on it.

**L4.** `ACarriedPressTurnOnAPopoverThatNowPointsElsewhereIsDropped` now asserts the reload put a new coordinator in place (`Assert.NotSame(before, bench.Interactions)`). With M1 the card for `inner`, asked after the carried turn's stamp, drops the turn when it lands, before it waits.

**L5.** A close now clears `_requestLink` and `_requestPlace` (the note's whole text). No fact can tell: both are read only when the current request's outcome publishes, and a close retires the request. Measured cost of one follow on the dispatcher, on a note of 10,005 lines with the embed near line 5,003, Release build (working tree's `SlateWindows.dll` 9A61144116D3), by a stopwatch around `FollowTheEmbed` in a probe that was never committed (`build\probe-l5.ps1`, run once in hold r5b and deleted after; numbers in `build\probe-follow-ms.txt`), three runs each, the first including JIT:
- a follow that proves the embed (a line added at the end): 11.00, 0.75, 0.68 ms;
- a follow that proves nothing (the embed's line rewritten together with another line): 14.33, 17.59, 4.74 ms;
- M2's baseline path (the note unchanged, the target changed): 0.24, 0.01, 0.01 ms.
One reading was over 16 ms, so I told Principal V before changing anything. Ruling: accept and record; the diff stays on the dispatcher. The cost is in `FindTheShownEmbed`'s unproved path (both texts split into lines, the line diff, two `Unchanged` spans), once per write that proves nothing; after M2 every later run that leaves the note alone takes the 0.01 ms path. This is a measured cost, not a finding left open.

**L6, fixed in `EditorInteractions.cs`.** When the follow proves the very embed the preview was asked for again with (the same span, line and anchored target) and the request in flight is the ask-again's (`ShownEmbedKey` of the shown place at the current revision and generation), it asks for nothing; the request's place becomes the one the follow proved (`_requestPlace = embed.Place`), which `AFollowThatProvesTheEmbedAskedForAgainAsksForNothingMore` observes (M66). Cost: none beyond the comparison; the resolve count did not grow (2 resolves for the ask-again and the Ctrl+E, not 3).

**L7.** `RefreshWaitsForTheKeysForTests` reports a waiting refresh outcome alone; `PressTurnWaitsForTheKeysForTests` reports a waiting turn.

**Runs** (`build\mutate-r5.ps1`, summaries in `build\mutations-r5.txt` and `build\runs-delta.txt`, logs `build\r5-<name>.log`; each entry applied to the working tree's source, built with a changed `SlateWindows.dll`, run against its facts, and the original bytes written back with a fresh mtime; the working tree's `SlateWindows.dll` is 9A61144116D3 before and after each pass):

| Entry | Turned red (how it died) | Stayed green |
|---|---|---|
| R5, 7d640101's `EditorInteractions.cs` put back whole with only the seam split (L7) applied, the new facts kept (23D7CCF8616F) | the six rows meant to be red: `APressTurnOnATargetBackUnchangedIsDropped` both rows and `APressTurnWhoseTargetCameBackIsNotCarriedAcrossAReload` (the card turned to "Target not found: target#Destination." once the keys left, where the card was expected); `ACardKeptOverAnUnprovedWriteFollowsItsTargetsChange` both rows ("the popover did not follow its target", the card still the not-found card, or still the unchanged card); `AFollowThatProvesTheEmbedAskedForAgainAsksForNothingMore` (3 resolves where 2 were expected) | the other 14 of the 20 it ran, among them `APressTurnWhoseTargetIsStillGoneIsCarriedAcrossAReload`, L4's fact and both L2 facts (they pin behaviour 7d640101 already had right) |
| M60 no newer outcome drops the turn (`generation > turn.Answered` to `<`; BC2654CFC24E) | `APressTurnOnATargetBackUnchangedIsDropped` both rows, `APressTurnWhoseTargetCameBackIsNotCarriedAcrossAReload` (the card turned to the not-found card) | the still-gone, carried and points-elsewhere facts |
| M61 an unavailable outcome drops the turn too (the `Shown` condition removed; 8A0E70334F64) | `APressTurnWhoseTargetIsStillGoneIsCarriedAcrossAReload` ("the card did not turn to the not-found card once the keys left") | the rest of M1's set |
| M62 only an unchanged outcome drops it (the drop limited to a refresh whose outcome is the same; 9DDAF065471A) | `APressTurnWhoseTargetCameBackIsNotCarriedAcrossAReload` (the card turned to the not-found card) | the rest of M1's set |
| M63 no baseline after an unproved follow (the baseline's text never matches; D678203FBFD0) | `ACardKeptOverAnUnprovedWriteFollowsItsTargetsChange` both rows ("the popover did not follow its target") | `ADeletedLineKeepsWhatThePopoverShows` (three rows), `AnEmbedRemovedFromALineThatHoldsAnotherKeepsWhatThePopoverShows` |
| M64 the unproved write asks again itself (a follow in the same run refreshes too; AFED8F20342B) | first pass: nothing (no fact held two follows in one run); after `AnUnprovedWriteAsksForNothingAtASecondFollowInItsRun` was added (hold r5c): that fact (2 resolves where 1 was expected) | M2's facts |
| M65 the follow asks again for the same embed (the L6 comparison never matches; 71C6503A11AF) | `AFollowThatProvesTheEmbedAskedForAgainAsksForNothingMore` (3 resolves where 2 were expected) | the L2 facts |
| M66 the proved place not kept (`_requestPlace = embed.Place;` removed; 8E14F56E1A5C) | `AFollowThatProvesTheEmbedAskedForAgainAsksForNothingMore` (more resolves than the 3 expected after the line's rewrite) | |
| M67 a preview asked again opens anew (`newOpening: true`; 2BBCC7A3E9DC) | `ALoadingPreviewWhoseEmbedMovedWithoutAReloadNamesItsNewLine` (the header still names source line 5) | the other L2 facts |
| M68 the old dirty-tab condition (`IsDirty && Kind is not Loading`; CF3A612A60AD) | `ALoadingPreviewOnADirtyTabResolvesTheEmbedItShows` (the preview resolved the other note's embed) | the other L2 facts |
| M69 an asked-again outcome said anywhere (`_requestAskedAgain` dropped from `silent`; 698CCA9C3231) | `ALoadingPreviewIsAskedForAgainWhereverTheKeysWent` both rows (the outcome's sentence said with the keys out of the popover) | the other L2 facts |
| M58 the turn acts unchecked, run again on the fold (DC8A943B25B1) | first pass: nothing (M1 drops the points-elsewhere turn first); after R0's fact was added (hold r5c): `APressTurnYieldsToARefreshAskedBeforeItAndTheNextRunCatchesUp` ("the older outcome was not presented": the turn turned the changed card to the not-found card) | the rest of M1's set |

- The fold's new facts on the working tree (`fold-r5-facts`, 9A61144116D3): 18 of 18 passed; R0's and M64's facts (`fold-r5c-facts`): both passed.
- Hold B's classes on the fold before R0's and M64's facts were added (`green-r5`, 9A61144116D3): 951 of 964 passed; 12 skipped where the desktop refused a menu or the foreground (Refs #1680: five `EditorPopoverPresenceAndSwapTests` facts, two `ModalPopoverTests` facts and five `EditorPopoverOutsideChangeTests` context-menu facts, all green in `green-r4b` at 00:27 on a connected desktop); 1 failed, `AChangedPictureIsRefreshed` ("the picture did not follow"). Both are what the disconnected session does, and nothing else failed or skipped.
- The picture fact, measured: it failed 7 of 7 on the working tree in hold r5c and 4 of 4 on 7d640101's own `EditorInteractions.cs` (seam split only, 23D7CCF8616F; entries P5-head-picture-1 to 4), so this round's code is not the cause. The owner's desktop session was disconnected (`query user`: session 2 "Disc", logon 05:11; the foreground window pid 0), and a windowless probe (`pwsh -STA`, a `DrawingVisual` rendered by `RenderTargetBitmap`, scratch only) gave all-zero pixels for red and SteelBlue alike, so the fact's `WritePicture` wrote the same blank PNG twice and there was no change to follow. Principal V passed it to the lead; the lead ruled a `BitmapSource.Create` writer after round 5, as a found-and-fixed line, with the probe before and after and the fact's red and green runs on a connected desktop.
- Principal V then ruled windowless work only until the reconnect: hold r5d (the final delta set) was stopped while it waited for V3's lock and never took it. Hold r5e on the final tree (`SlateWindows.dll` 9A61144116D3; the build had no product change since): every census (`tier=census`) 310 of 310 passed; `W2EditorInteractionTests` 67 of 67 passed. The final tree's hosted delta set waits for the reconnect.
- Holds of the desktop lock, each taken by `build\wait-then-hold.ps1` once the lock had been absent 125 s: r5a 06:10:23 to 06:11:35 (`build\r5a.ps1`: the fold's facts and R5), r5b 06:14:16 to 06:26:28 (`build\r5b.ps1`: M60 to M69, M58, the L5 probe, `green-r5`, `census-r5` 310 of 310), r5c 06:32:53 to 06:36:47 (`build\r5c.ps1`: R0's and M64's facts, the picture fact six more times, M64, M58, P5), r5e 06:43:35 to 06:47:18 (`build\r5e.ps1`); the lock file gone after each release; no key held after each; `%LOCALAPPDATA%\Slate` 48156 files, 0 differences, before r5b and after r5b, r5c and r5e.
- `dotnet format apps/slate-windows/SlateWindows.slnx --verify-no-changes --include` the three C# files: exit 0. `python scripts/a11y_trigger_ledger.py --check`: "A11y ledger current: 244 top-level keys.", exit 0.
- Committed 38a39bd6 (the fix and the facts) and 507babeb (contract 40's addendum); pushed fast-forward from 7d640101.

### Codex round 5 (base 7d640101) and its fold

Record: `codex-r5.md`; raw: `build\codex-r5.out`. Verdict needs-attention, one finding with reader impact.

**C5-1, fixed in `EditorInteractions.cs`.** L6 kept the ask-again's request after the follow proved the embed at the same span, line and anchored target, without comparing the link's display text, which core gives an image as its alt. A picture's alias rewritten at the same length during a load kept the old request, and the card and its one sentence named the old alt. The kept request now also matches the target as written and the display text: every input the resolve (`ResolveEmbedPreview`: path, anchored target, display text) and its publication read from the link. Otherwise the follow asks again with the proved embed. Fact: `W2EditorInteractionTests.AFollowThatProvesARewrittenAltAsksForTheEmbedAsItIsNow`. Codex also named a Markdown image's alt. Its test row failed its premise on every build ("Ctrl+E did not take the picture"): Ctrl+E previews only an embed span (`TryReplayPendingEmbedPreview` requires `EditorSpanKind.Embed`), and a Markdown image is an image span, followed as a link (`FollowLink`). The row was dropped, and contract 40 says a Markdown image has no such schedule.

**The alt cost (Principal V: accepted, recorded, uncounted like R0).** The ask-again asks first with the embed the popover shows. When a change during the load touches only an image's alt and that first outcome lands before the follow reads the note's links, the old alt is said once with the keys in the popover, and the follow's refresh then updates the card with nothing said. Contract 40 states it beside that rule; the PR body names it.

**Found on the way 4, the picture writer (the lead's go, after round 5).** `AChangedPictureIsRefreshed` drew each picture with RenderTargetBitmap, which renders every pixel zero on a disconnected desktop session, so both pictures were the same blank file and the fact failed for the bench's sake (hold r5c; P5 entries). The bench now sets the pixels with `BitmapSource.Create` (Bgra32, 24 by 24). The windowless probe (`build\probe-picture.ps1`, pwsh -STA; it hashes the decoded PNG's pixels as the fact does), over the Remote Desktop session (rdp-tcp#0, id 2, Active): before the change (06:48) and after it (07:17), the old and the new writer each give Firebrick 2AA0E2AFC34C and SteelBlue 0A68DECDCC89, differ True. On the disconnected session earlier, RenderTargetBitmap gave 0,0,0,0 for both colours. The lead's second condition, red where the picture does not follow (MP1: the image bytes taken out of the refresh's signature) and green on the head on a connected desktop, waits: the Active RDP session refuses the test host the foreground and menu keys (V3's check at 06:54: the same eight facts skip, Refs #1680), and Principal V ruled windowless work only until the desktop gives the test host the keys.

**Runs.** Each hold was taken by `build\wait-then-hold.ps1` once the lock had been absent 125 s; the lock file was gone after each release, and no key was held.
- Hold r5f (`build\r5f.ps1`, windowed) never ran: its wait for V3's whole run was stopped (07:02) when Principal V ruled windowless only; it never took the lock.
- Hold r5g, 07:04:24 to 07:09:15 (`build\r5g.ps1`): `dotnet format --verify-no-changes --include` the three C# files, exit 0; build exit 0 (working tree 91C91A7786BE). R6 (507babeb's `EditorInteractions.cs` put back whole, A0B81CCDAD56) and M70 (only the display-text comparison removed, 0108F167E61E) each turned the wiki-alias row red ("Expected: Image { TargetPath = photo.png, Alt = Profit 2026 } Actual: Image { TargetPath = photo.png, Alt = Profit 2025 }"), with `AFollowThatProvesTheEmbedAskedForAgainAsksForNothingMore` green under both; restored, the dll equal to the working tree's. The Markdown row failed its premise under both and on the working tree. `W2EditorInteractionTests` (`w2-r5g`): 68 of 69, the Markdown row the only failure. Censuses (`census-r5g`): 310 of 310.
- Hold r5h, 07:11:57 to 07:16:44 (`build\r5h.ps1`), the Markdown row dropped and the fact a single `[Fact]`: format exit 0; build exit 0 (91C91A7786BE); M70 turned the fact red again, the deduplication fact green; restored, the dll equal. `W2EditorInteractionTests` (`w2-r5h`): 68 of 68. Censuses (`census-r5h`): 310 of 310.
- `%LOCALAPPDATA%\Slate` after the holds: 48156 files, 0 differences from the round's snapshot.
- `python scripts/a11y_trigger_ledger.py --check`: "A11y ledger current: 244 top-level keys."
- Committed 87e5864c (C5-1's fix and fact), 24d1ae30 (the picture writer) and 6f63932c (contract 40); pushed fast-forward from 507babeb.
- Not run, waiting for a desktop that gives the test host the keys: the hosted delta set on this head, MP1 and the picture fact's green, the whole run and the NVDA pass. The first step of that hold is the eight #1680 facts, all passing.

### Codex round 6 (base 507babeb)

Record: `codex-r6.md`; raw: `build\codex-r6.out`. Verdict approve, "No material findings." One accepted-risk candidate with no reader impact, C6-1: contract 40's clause and the fact's comment say a Markdown image has no such schedule, which holds for Ctrl+E only. The follow can bring a Markdown image into a card: core marks it an embed (`links.rs`, `is_embed: true`), and `FindTheShownEmbed` reads every link whose key is an embed, so another program putting `![alt](photo.png)` in the shown wiki embed's place is followed by the alone-on-its-line proof. Its alt rewritten later during a load meets C5-1's comparison, so the reader meets the alt as the note has it. The C5-1 paragraph above is corrected by this: the dropped row shows only that Ctrl+E refuses a Markdown image. Recorded, not changed, under the stop rule; the text fix (contract 40 and the comment) and a possible witness go to Principal V. The Codex loop on the fold stops at round 6.

**C6-1's fold (Principal V: narrow the text and add the fact; no Codex round 7).** Contract 40's clause and the alias fact's comment now say Ctrl+E previews only an embed span, and the follow reads every link core marks as an embed, a Markdown image included, under the same comparison. `AFollowToAMarkdownImageAsksForItsRewrittenAlt` holds the follow to a Markdown image put in a loading picture's place and its alt rewritten while it loads. As a single fact (hold r5i) the image was as long as the picture's embed (26 bytes), so M70 killed it at the swap itself ("Alt = Profit 2025", the wiki alias) before the alt rewrite; it became a theory of two rows (hold r5j): `Revenue` (same length, dies at the swap) and `Sales` (24 bytes; dies at the alt rewrite, "Alt = Sales 2025"). Both green on the head. Hold r5j 07:33:30 to 07:37:56: format exit 0, W2 70 of 70, censuses 310 of 310; app data unchanged; ledger current. Committed e7a0ef49 and 2445151c; pushed fast-forward from 6f63932c. Record: `codex-r6.md`.
### Hold r5k, Codex round 7 and the whole run (head 2445151c, 2026-12-09)

**Hold r5k, 09:40:34 to 09:49:55, on the console desktop** (`build\r5k.ps1`; the owner at the console, session 1 Active):
- The picture probe rendered True.
- `dotnet format --verify-no-changes --include` exit 0, and build exit 0 (dll 02AC467D549A).
- The twelve #1680 facts that skip where the desktop refuses a menu or the foreground ran first and passed, 12 of 12 (`check-r5k-1680`).
- `AChangedPictureIsRefreshed` was green (`picture-r5k`, 1 of 1) and red under MP1 ("the picture did not follow").
- The facts class, the coordinator class, CB-38b's two popover classes and the censuses they touch ran 969 of 969, none skipped (`green-r5k`). The censuses ran 310 of 310 (`census-r5k`).
- App data showed 0 differences, the lock file was gone after the release, and no key was held.

**Codex round 7** (6f63932c..2445151c): approve, "No supported blocker or accepted-risk candidate in this delta." Record: `codex-r7.md`. The loop ends at round 7.

**The whole `SlateWindows.Tests` run** (`whole\hold-whole-r5.ps1`, the lead's go for a hold past 30 minutes):
- Hold and command:
  - It ran with `--blame-hang-timeout 30m`, recorded every process it started (`whole\pids.txt`), checked the console session every 20 s, and had a finally block that releases only when nothing recorded is alive.
  - Lock taken 10:05:02 and released 11:15:26 (70.4 min). The file was gone after release, and nothing was held.
- Results (`whole\analysis.txt`):
  - 9,811 results: 9,809 passed, 0 failed, 2 skipped. The two skips are the `LayoutItemsControlTests` facts that main's step 0 skips for the same reason.
  - The facts ran from 10:05:07 to 11:15:22, 70.3 min.
  - `GraphSearchFailureDetailTests.AFailedConnectionsLoadSaysCoresDetail` passed in 57 ms.
- #2126's Move To:
  - All ten facts passed, with none timed out.
  - Their median ratio to step 0 was 1.55, against 1.30 for the class's other facts. #2113's whole run gave 2.50 and 1.13.
- Check (a), the per-class compare with #2113's whole run (`whole\compare-classes.txt`):
  - The run took 70.3 min against 60.6.
  - Before the census window: summed ratio 0.71, median 0.95. After it: summed ratio 0.92, median 0.99. TheModelOf: 0.98.
- Memory (`whole\memory.txt`, Principal V's guard from 11:11:13):
  - Free commit never fell below 6 GB; its lowest reading was 10.60 GB at 11:11:33.
  - The test host peaked at 26.8 GB private and fell to 17.9 GB by 11:13:34.
  - The STA dump fact reported the host at 27,401 MB private at +67.0 min. #2113's whole run reported 1,540 MB at +21.3 min, and main's step 0 chunk 4 reported 748 MB at +2.4 min. The class order differed between the runs.
  - Whether CB-38c adds to the growth is not settled by one point per run. Principal V holds the question.
- The run's one dump was the designed `--normal` dump of `StaThreadTests.ATimedOutBodyThatDoesNotPumpLeavesADumpOfThisProcessWhereTheFolderSays` (47,848,310 bytes). The fact deleted it on pass. Details are in `whole\analysis.txt`.
- `%LOCALAPPDATA%\Slate` after the run: 48,156 files, 0 differences.

### NVDA spot pass on 2445151c, and the leak probe's heap dump (2026-12-09)

NVDA 2026.3.1, console desktop, the worktree's Release app (SlateWindows.dll 02AC467D549A), launched
with its own root so %LOCALAPPDATA%\Slate is untouched (48,156 files, 0 differences after each hold).
Slate's speech only; a Windows toast spoken during step 2 is not Slate's and is left out.

Holds: head5 11:41:30.96 to 11:45:02.36; head6 11:49:09.72 to 11:49:56.85; head7 11:53:24.41 to
11:54:11.86. Each released with the lock file gone and no key held.

Steps 1 to 3 (head5) stand:
- Ctrl+E on the embed: "Close, button", "Embed preview for target. Embedded section: Destination from target.md."
- Step 1, the keys on Close, another program changes the shown section: nothing said; the card refreshed.
  Enter on Close: "source.md editor, document, link, ![[target#Destination]]".
- Step 2, the keys on Open source, another program adds two lines above the embed (a reload): nothing
  said; the popover is carried with the keys on Open source. Enter on Open source: "source.md editor,
  document, heading level 1, # Target", "wikilink target.md.", "Outline, 3 headings."; the keys land in
  target.md's editor. The first phrase names the editor as source.md while it shows target.md (noted,
  not yet compared with base).
- Step 3, the keys on Open source, another program deletes target.md: nothing said; the card shows
  Target not found. Enter: "Embed preview for target. Target not found: target#Destination." once; the
  keys stay on Open source. target.md written back: nothing said; the card is back. Escape: "source.md
  editor, document, link, ![[target#Destination]]".

Step 4 ran once off-target (head5): the script found the nested card by a name prefix ("inner")
searched over the whole window, which matched the Files tree's "inner.md, file" first. The keys went
to the Files tree; the step's own outside change (deleting the pass vault's inner.md) ran with the
keys outside the popover, and its Enter opened other.md in a second tab. The script then stopped
before step 5. Nothing outside the pass vault changed (vault against a fresh seed: inner.md missing
from the step's own deletion, target.md from steps 1 and 3, Slate's .slate state; root and Recycle
Bin unchanged; the pass's host log empty).

head6 stopped at the new guard (every search inside the popover layer; every Enter and outside change
asserts where the keys are first): the nested card's UIA name is its title ("Embedded note: inner.md"),
which does not start with "inner", so no card was expanded and the keys stayed on Close.

head7 stopped at the same guard: the card was chosen by name, "Embedded note: inner.md", but its
Expand through UI Automation failed, so its Jump to source never appeared and the keys stayed on
Close. No key or file change went off target in head6 or head7. Steps 4 and 5 run after CB-44's
whole run.

Leak probe heap dump (case "in", 20 carried reloads, paused after six forced collections): session 19
and document 19 are held by one UI Automation ref counted handle, through WPF's ElementProxy and
W7-1's EditorHyperlinkPeer (._tree to EditorHyperlinkTree._session; ._document). CB-38c does not
change EditorHyperlinks.cs. Coordinator 19 has no root in the dump. Chains: probe\gcroot.txt. The
dump (218,042,139 bytes) was deleted at 11:52:34 and never copied.

Measured limit (Principal V's ruling, 2026-12-09): with the keys carried in the popover across
reloads, the latest replaced session and document stay reachable (1 of 20) through a UI Automation
reference to that generation's EditorHyperlinkPeer. Base (main at d153d44c) and the keys-out case
keep none (0 of 20). No fix and no committed fact in CB-38c: nothing of CB-38c's code is on the
chain. The link peer is filed as #2127 (by Principal V; bug, a11y, windows). The chain is in
probe\gcroot.txt; the probe's numbers are in probe\results.txt. Coordinator 19 (alive by weak
reference on head and base, in and out, with no root in the dump) is a #1955 line, counted as
deferred. The PR body counts the link peer as found on the way 5 (filed) and coordinator 19 as
found on the way 6 (deferred): found 63, fixed 58, deferred 3, filed 1, one more already filed.

Correction and the nvda7 hold (2026-12-09, after CB-44's whole run): head7's stop was not a failed
Expand. The pass script's Find-NestedCard wrote two log lines through Write-StepLog, which also
returns its text, so the function returned those strings with the card, and the expand was called
on a string (its catch logged "no expand pattern"). nvda7: lock 13:16:12.31 to 13:17:14.27, file
gone, no key held, app data 48,156 files and 0 differences. head8 (2445151c, fresh vault): Open
source with no outside change says "source.md editor, document, heading level 1, # Target",
"wikilink target.md.", "Outline, 3 headings.", the same as head5's carried case, with the keys in
target.md's editor. The run then stopped on the same script defect (the fallback's SetFocus on a
string) with the keys on Close after step 4's Ctrl+E, before any Space, Enter or outside change.
Part B (base d153d44c) was not reached; the base comparison stays open for Principal V's ruling.

The nvda8 hold (2026-12-09): lock 13:39:01.61 to 13:41:05.90, file gone, no key held, app data
48,156 files and 0 differences; pass8 exit 0 after 1.8 minutes. pass8 is pass7 with Find-NestedCard
returning the card alone, StrictMode Latest, the innermost exception logged, base first; it was
dry-run against stubs first (dryrun8: four scenarios, 45 checks, 0 failed after one fix) and its
real read-only helpers smoke-tested under StrictMode.
- Base d153d44c (base9), Open source with no outside change: "source.md editor, document, heading
  level 1, # Target", "wikilink target.md.", "Outline, 3 headings.", focus in target.md's editor.
  head5 (carried), head8 (no change) and base9 all say "source.md editor" first: older than
  CB-38c. Its disposition (#1955 line or issue) is Principal V's ruling.
- Head 2445151c (head9), step 4: the nested card expanded through UI Automation; keys on "Jump to
  source: inner.md, button"; inner.md deleted: nothing said; Enter: "Embed preview for inner. Target
  not found: inner." once, keys kept, card unchanged; Close: "Close, button"; inner.md back: nothing
  said; Escape: "source.md editor, document, link, ![[target#Destination]]".
- Step 5: keys on "Jump to source: target.md, button"; target.md deleted: nothing said; Enter:
  "Embed preview for target. Target not found: target#Destination." once, keys kept; target.md
  back with the same bytes: nothing said; Close: "Close, button", the card still showing the
  section, nothing more said; Escape: the editor line. Guards passed: 22. No other program's
  notification was dropped in either part.
- Principal V's ruling on the Open source phrase: older than CB-38c (base d153d44c says it too);
  a change to it changes what NVDA says and needs its own pass, so it is filed as #2129 ("windows:
  after Open source in an embed preview, the editor's first phrase names the note the reader left";
  bug, a11y, windows). The PR body counts it as found on the way 7, filed: found 64, fixed 58,
  deferred 3, filed 2, one more already filed.
