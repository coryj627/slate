# CB-38b: the editor popover is part of the modal surface

Plan 47, wave C15, Principal Q. Delivers #1665's first part (it stays open by the owner's answer of 2026-11-28; its remainder becomes CB-38c) by the owner's CD27 (2026-11-16, "The editor popover joins the modal surface"), a two-step row: the owner confirms in the PR whether an open popover counts as modal while the keys are elsewhere. Lane windows (gate: the popover journey). NVDA spot check. Size L.

Base: `main` ca5e04f3 (CB-39 merged); the branch is fast-forwarded to it. Step 0 and 0b ran on 20ca3fa8, step 0c on ca5e04f3. Every number below was measured in the real shell by probe facts unless it says "by reading".

## Goal

While the keys are inside an open editor popover (Ctrl+E's embed preview, Ctrl+Enter's citation popover, or a hovered citation's popover a reader has moved into), the shell treats it as a modal surface, as it treats a sheet: `OpenModalSurface` names it, the menu is disabled, the chords every sheet refuses do not act behind it, and an activation rescan does not run. Every surface still opens over it, as today, and gives the keys back to it when it is cancelled. Window chords that act behind every sheet today (contract 30 TR-7) act behind it too. A popover the keys are not in changes nothing.

## Step 0, as run (main 20ca3fa8, 2026-11-27)

86 and then 87 probe facts (`Cb38bStep0ProbeTests`, untracked, copy in `step0\`) in a shown `ShippedShellHost`, window active, popover opened with a real Ctrl+E, keys as routed events on the focused element, Alt through `InputManager.ProcessInput`, Tab as `MoveFocus`, the pointer as a hit test plus a synthetic press. States: P-in (popover open, keys inside), P-out (popover open, keys moved out), none. The runs agreed on every shared cell.

| Row | P-in | P-out | none |
|---|---|---|---|
| The 8 admissions (Ctrl+O, Ctrl+Shift+P, Ctrl+Shift+F, Ctrl+Shift+N, Ctrl+Shift+R, Ctrl+,, Ctrl+Shift+J; Move To by its toolbar command) | each opens over the popover, which stays drawn under it; after Escape the keys are on the popover's Close button | each opens; keys back where they were | each opens; keys back in the editor |
| F10, Alt, Alt+E | the menu opens; `IsModalSurfaceOpen` False; 6 of 6 menus enabled | same | same |
| F6, Shift+F6 | no-op, keys stay on Close, nothing said (the ring) | F6 to the tab bar, "Tab bar. source, tab 1 of 1." | F6 to the right pane, "Outline panel." |
| Ctrl+Shift+E | reading mode; the popover closes (CB-22) | same | reading mode |
| Ctrl+S | "Saved source.md."; popover stays | same | saves |
| Ctrl+W, Ctrl+F4 | tab closes, "Closed source."; keys on an unnamed `ContentControl` | tab closes | tab closes |
| Ctrl+F | the find bar opens and takes the keys | same | opens |
| Escape | the popover closes; keys to the editor | the popover closes too, and the keys are pulled from the Files filter box into the editor (the window's Escape `KeyBinding`, `MainWindow.xaml:111`) | nothing |
| Watcher run | its sentence is spoken (1); the same run closes the popover (`EditorInteractions.cs:1387`); keys fall to the editor | 1; popover closed | 1 |

The popover's own life: a hovered citation's popover sets `IsPopoverOpen` with no focus request, covers the editor with its layer, and closes about 990 ms after the pointer leaves; only one Ctrl+E popover can be open (changing the active group closes it); a Ctrl+E popover in one group and a hovered one in the other can be open together. Tab cycles 6 stops inside the popover; a press on the editor text lands on its layer.

## Step 0b and 0c: the design as trial patches

Variants (patches in `step0b\` and `step0c\`): A, the flag reads keyboard focus; A3, the flag also falls back to the window's logical focus when keyboard focus is null or the window (as CB-39's `RevealKeys()` does), plus a menu DataTrigger (A2); B, counts while the active tab's popover is open, whatever the keys; B′, counts while a Ctrl+E or Ctrl+Enter popover is open, hovered ones excluded. Step 0c used behaviour-neutral seams on `ForegroundRescanRoute` and `VaultLifecycleViewModel` (no reflection) and drove activation with `Support/WindowActivation` (`GoAway`, 2.3 s away, `ComeBack`).

**A real activation, keys in the popover, a watcher request queued while away (row 1):**

| | main | A | A3 |
|---|---|---|---|
| keys at `Activated` | nothing | nothing | nothing (logical focus: Close) |
| route | forwards the foreground rescan | forwards (the flag reads no keys there) | declines it (modal) |
| `IsModalSurfaceOpen` flips | 0 | 3 | 1 |
| what runs | one Foreground run | one Foreground run | the queued watcher request, as its own Watcher run |
| afterwards | popover closed, keys in the editor, 1 sentence | same | same |

So the fallback is needed, and it keeps the foreground rescan from running; a watcher request the absence queued still runs on return and, like every external change, closes the popover (by reading: `ReSync` > `InvalidateExternalState` > `ClosePopover`, `:1387`; the request from `ServeWatcherRequestOnActivation`, `Rescan.cs:149-154`).

**Chords from inside the popover, main against A3 (row 2, 49 chords; `r2-table-MS-vs-A3S.txt`):** A3 refuses seven that main acts on, saying nothing and leaving the keys on Close: Alt, Alt+E, F10, Ctrl+Alt+F, Ctrl+F, Ctrl+W, Ctrl+F4. Every other chord does the same on both:
- no effect: Ctrl+1, Ctrl+Alt+-, Ctrl+Alt+=, Ctrl+Alt+[, Ctrl+Alt+], Ctrl+Alt+Shift+Left/Right, Ctrl+E, Ctrl+G, Ctrl+J, Ctrl+N, Ctrl+Shift+G, Ctrl+Shift+T, Ctrl+Y, Ctrl+Z, Delete, F2, F6, Shift+F6;
- acts, keys stay: Ctrl+S ("Saved source.md."), Ctrl+Alt+I ("Right pane hidden."), Ctrl+Alt+Up and Down ("No pane above." / "No pane below.");
- acts and closes the popover: Ctrl+Tab, Ctrl+Shift+Tab, Ctrl+Shift+[ and ], Ctrl+T, Ctrl+\, Ctrl+Alt+\, Ctrl+Shift+E, Ctrl+Enter, Escape;
- opens a surface over it: Ctrl+O, Ctrl+Shift+P, Ctrl+Shift+F, Ctrl+Shift+N, Ctrl+Shift+J, Ctrl+,;
- takes the keys out and leaves the popover open (with the lifecycle wired): Ctrl+Alt+Left ("Files."), Ctrl+Alt+Right ("Outline panel."), Ctrl+R ("Tasks Review panel. | Tasks review. All."). On main, Alt, Alt+E, F10, Ctrl+Alt+F and Ctrl+F take them out too.

**Rule B′ (row 3):** after a press on a Files row, or Ctrl+Alt+Left, Ctrl+Alt+Right or Ctrl+R from the popover, the keys are outside it and F6 does nothing (handled, keys stay, nothing said), F10 is not handled, Ctrl+Alt+F does nothing, the menu is disabled; Ctrl+O still opens Quick Open. On main and under A, the same cells move on with speech ("Tab bar. source, tab 1 of 1.", "Status bar. No vault open.", "Right pane panels."), F10 opens the File menu, Ctrl+Alt+F reaches the filter, and the menu is enabled. A hovered citation does not count under B′. Under B (step 0b), a hovered citation alone made F6 a no-op from the editor and refused Ctrl+Alt+F.

**A hovered popover that takes the keys (row 4):** a press on its text does not give it the keys; a programmatic focus (as a screen reader's) does, and A3 counts it, and the hover timer closes it about a second later (989 to 1003 ms) with the keys inside, dropping them into the editor.

**Commit routes under a surface opened over the popover (row 5), main and A3 alike:** a template create, Quick Open opening another note, and the palette's History Back each replace the tab's coordinator and land the keys in the editor; the old coordinator still reports `IsPopoverOpen` True (A3 reads focus, so it does not count; whether the old layer stays drawn was not measured). After Move To moves the current note, the popover stays open and the keys return to Close.

**A context menu on a popover field (row 6):** Shift+F10 keeps the state modal through the menu; Escape closes the menu and the keys return to the field; the popover stays.

**The loading-to-loaded swap (row 7), main and A3 alike:** the keys land on `EditorInteractionPopoverHost`, not on Close or the new body.

**Transitions (row 8, A3):** a palette over the popover closing gives one render with `IsModalSurfaceOpen` False (frame 33) before the keys return (frame 34); a click out and back flips it twice; a real activation does not flip it; a held editor landing is withdrawn once when the keys come back in, on every variant, main included.

**The whole unit project on A3 (row 9):** 9,348 tests, 9,246 passed, 100 failed, 2 skipped (`LayoutItemsControlTests`, as on main). Every failure is a census needing the new member: `SheetOpeningTests` 89 (its `Opener` switch has no arm, CS8509 at `:475`, and its sheet count 17), `ModalSurfaceTests` 5, `OverlayElevationTests` 2, `SheetChordAdmissionTests` 1, `FocusIntegrityManifestCensus` 1 (the menu trigger needs a witness), `ShellSealAdmissionCensus` 2 (it refuses the trial's two window `AddHandler` lambdas; a production hook reuses an admitted observer).

**The gate (row 10):** `EditorPopover_F6AndShiftF6StayInsideIt` fails on A3 (`ShellAccessibilityTests.ShellRegions.cs:335-338`, "Ctrl+Alt+F did not move focus to the Files filter"); the three `TrashCancellation_WhileStructuralLockIsHeld_IsReachableAndPreservesFocus` rows and `FluentShell_UiaPatternsKeyboardFocusAndAxe_AreClean` pass on both.

## Current state on main ca5e04f3 (the drift check)

- Unchanged: the ring (`MainWindow.ShellRegions.cs:19-20`, `:25-34`, `RingIsModal` `:35-36`, the walk `:42-54`); the enum `ModalSurfaces.cs:38`; the eight tables at `:213`, `:284`, `:326`, `:358`, `:381`, `:409`, `:429`, `:456`, each ending in `_ => Refuse`; `AdmitWatcherSentence` (`VaultLifecycleViewModel.Rescan.cs:1154`, the sentence only); the Ctrl+F chord gate (`VaultLifecycleViewModel.cs:314`).
- `OpenModalSurface` is `MainWindow.Palette.cs:102`. 42 reads in `MainWindow*.cs` (8 admission calls, 34 others; the site table is in `step0b-report.md` and was rebuilt on ca5e04f3). CB-39 added `AnswerLateReveal` (`MainWindow.xaml.cs:807`, inside `FileSidebar_TreeSelectionRestored`).
- Delegate consumers needing no edit of their own: `ForegroundRescanRoute`, `VaultLifecycleViewModel` (`:190`); `CanvasSurfaceView.ShellOverlayIsOpen` (`:166`); `WorkspaceViewModel.Layout.cs:1028`, `:1088`, `:1117` (the ring).
- The popover is `EditorInteractionPopoverHost` inside an `AutomationLandmarkGrid` layer with `Panel.ZIndex="100"` in `WorkspaceTemplates.xaml:877-960`. Its open state is per editor session (`EditorInteractions.IsPopoverOpen`, `:689`); a reload replaces the session (`WorkspaceViewModel.cs:726-728`) without an `IsPopoverOpen` change.
- Contract 30 TR-7: window `InputBindings` and the Ctrl+Alt branches act behind every sheet; the central swallow was to be #1118's, which closed on 2026-08-22 on admission alone. Contract 40's W7-6 §4 note says the popover does not join `ModalSurface` (#1665).

## The owner's question, in plain words

When a Ctrl+E preview (or a citation popover) is open, when should Slate treat it like a dialog: locking the menu and the shortcuts that every dialog locks, and holding back a rescan?

- **Rule A (recommended): only while you are in it.** While your keys are in the popover, the menu (F10, Alt) does nothing, Ctrl+W, Ctrl+F and Ctrl+Alt+F do nothing, and switching back to Slate does not start a rescan. Every other surface still opens over it and gives your keys back to it. If you click elsewhere, or press Ctrl+Alt+Left, Ctrl+Alt+Right or Ctrl+R, the popover stays on screen and Slate behaves as it does today where you are: F6 moves on, the menu opens. A citation preview that appears under the mouse never counts unless you move into it.
- **Rule B: whenever any popover is showing, even one that appears under the mouse.** Measured: resting the mouse on a citation makes F6 from the editor do nothing and refuses Ctrl+Alt+F, for a reader whose keys never left the editor.
- **Rule B′: whenever a Ctrl+E or Ctrl+Enter popover is showing, but not a mouse preview.** Measured: the mouse preview changes nothing, but after you click into Files, or press Ctrl+Alt+Left, Ctrl+Alt+Right or Ctrl+R, your keys are outside the popover and F6 and F10 do nothing, Ctrl+Alt+F does nothing and the menu is disabled, with nothing said; Ctrl+O still opens Quick Open. The way back is to click into the popover again or close it.

Rule A's cost: the lock follows where the keys are, so it switches on and off as the reader moves in and out, and one census allows a flag that reads focus rather than a property.

## Design

1. **The member.** `ModalSurface.EditorPopover`, declared first (it paints inside the content pane, under every overlay `MainWindow.xaml` declares). `ModalSurfaceState` gains `bool EditorPopover = false`; `ModalSurfaces.IsOpen` maps it.
2. **Its flag (rule A).** `CurrentModalSurfaceState` sets it from the ring's walk, moved out of `RingIsModal`, over keyboard focus, or over the window's logical focus (`FocusManager.GetFocusedElement(this)`) when keyboard focus is null or the window. `RingIsModal` becomes `TopmostOpen(state) is not null`, the same answer. A popover the keys are not in never counts.
3. **The eight tables.** Each gets an explicit `ModalSurface.EditorPopover => PaletteOpenDecision.Open` arm: every surface opens over the popover, and its restore on cancel gives the keys back to Close with no edit (measured for all eight).
4. **The hook.** The window recomputes the presentation half of `ModalSource_PropertyChanged` (no opening landing, no `ModalOpened`) when the keys move and when a popover appears or goes. Keys: through an observer `ShellSealAdmissionCensus` already admits (the focus observer in `RegionFocusGuard.cs` or `EditorLandingSlot.cs`), not new window handlers. Popover presence: `EditorInteractionPopoverHost` raises one event when its own visibility or its `InteractionSession` changes, which covers a session a reload replaced without an `IsPopoverOpen` change.
5. **The menu, and only the menu.** `IsModalSurfaceOpen` keeps meaning a sheet or overlay is open (it drives the menu-row and status-row scrims and the title-bar and status-bar buttons, the DS-6 one-scrim design), so a click into or out of the popover flashes none of them. A new `IsEditorPopoverModal` drives one more `Menu.Style` DataTrigger, placed before CB-17b's `IsKeyboardFocusWithin` trigger (`MainWindow.xaml:240`, pinned by `TheMenusLastTriggerKeepsItOnWhileItHoldsTheKeys`), with its `focus_integrity_manifest.json` witness. The one render in which the menu reads enabled while a surface over the popover closes is recorded, not latched (Call 3).
6. **The censuses.** Rows for the new member in `EveryModalSurfaceHasADecision`, `EachSurfaceReadsItsOwnFlag` (`StateWithOnly` sets it), `SheetChordAdmissionTests.BothTablesAnswerEveryModalSurface`, `SheetOpeningTests` (the popover listed with the overlays, the `Opener` switch answered, the count), and `TheMenuDisablesUnderEveryModalSurface` (its row names the new trigger, and its path and converter checks gain a case for it). `EveryLiveStateFieldReadsThePropertyNamedAfterIt` gains one exception row naming the focus walk, so a second exception fails. `ModalSurfaceOrderMatchesTheXamlDeclarationOrder` asserts the popover is first and is declared in `WorkspaceTemplates.xaml`, without its no-ZIndex rule there. `OverlayElevationTests` exempts the popover by name (it draws its own frame; no workspace scrim or shadow).
7. **What the 34 other reads answer, with no edit** (site table): the restores give the keys back to Close; `sheetOwnsKeys` refuses Ctrl+Alt+F and Ctrl+1 to 9; the DS-8 guard refuses Ctrl+W and Ctrl+F4, which ends main's stranding on an unnamed `ContentControl`; `ModalSurfaceOwnsEscape` (`:2280`) stops Escape cancelling an import behind the popover (by reading); the canvas overlay probe reads True, so a canvas or graph tooltip in another split group hides while the keys are in the popover (recorded); the activation rescan is declined and not replayed, as under every surface (Call 7); `ArmSidebarRename` (`:872`) stands down, so a palette-run create's rename hand-off is dropped while the keys are in the popover, as under every sheet; **CB-39's late seat** (`AnswerLateReveal`, `:807`) ends a late Reveal's wait while the keys are in the popover, where main selects the row silently: a silent select behind the popover would retarget the palette and Move To, which open over it, to a row the reader never saw selected. The sites in `FileSidebar_TreeSelectionRestored` (`:685`, `:707`, `:807`) and `ArmSidebarRename` answer right with no edit in those methods (by reading).
8. **The hovered popover a reader moves into** (Call 6): the hover timer stands down while the keys are inside it, so it does not close under the reader; it closes when the reader leaves it or presses Escape, as a Ctrl+E popover does.
9. **The loading swap** (Call 8): when a preview resolves while the keys are on the loading body, they land on the new body, so they are not left on the host element.
10. **Not in this chunk, filed** (Calls 4, 5, 9): an external change closes the popover under the reader (every route: a watcher run or the change feed through `InvalidateExternalState`, a clean tab's reload replacing the session, a text replacement through `HighlightInvalidated`, and a loading request retired first); the window's Escape binding closing the popover from outside it; TR-7's `InputBindings` half, which no open issue carries.

## Tests (each red first on main's code, then green)

Windowless:
- `ThePopoverIsTheLowestSurfaceAndEverySurfaceOpensOverIt` (`ModalSurfaceTests`): `TopmostOpen` with only the popover is EditorPopover; with any other surface it is the other; each table answers Open (red: no member; then, with the member and no arms, each refuses).
- The census rows of Design 6, each red first by the census itself.

Hosted, a shown shell under the desktop lock, a new `ModalPopoverTests.cs` built on seams (no reflection; the step 0 probe is not committed):
- `WithTheKeysInThePopoverTheMenuIsDisabled`: `OpenModalSurface` is EditorPopover; `MainMenu.IsEnabled` False; a press on a Files row takes the keys out and the menu is enabled, F6 moves on. (Read `IsEnabled`, which holds on a hosted runner; a positive control that F10 opens the menu with no popover carries the #1680 skip.)
- `EverySurfaceOpensOverThePopoverAndGivesTheKeysBack` (theory over the eight): opens; Escape; keys on Close; the menu disabled again.
- `TheChordsEverySheetRefusesAreRefusedInThePopover` (theory: Alt+E, Ctrl+Alt+F, Ctrl+F, Ctrl+W, Ctrl+F4): refused, keys stay on Close.
- `ARealActivationDoesNotRescanWhileTheKeysAreInThePopover`: `WindowActivation.GoAway`, `ComeBack`; the foreground route declines (a seam's count); the flag never reads False at `Activated`.
- `AHoveredPopoverChangesNothingUntilTheKeysEnterIt`: F6 moves, the menu enabled; then a programmatic focus into it: modal, and the hover timer leaves it open (Call 6).
- `ThePresentationFollowsAPopoverThatGoesUnderTheKeys`: a reload replaces the session while the keys are in the popover; the menu re-enables.
- `TheKeysLandOnTheBodyWhenAPreviewResolves` (Call 8).
- `AContextMenuOnAPopoverFieldKeepsItModal`: Shift+F10, Escape, keys back on the field.
- `ALateRevealEndsWhileTheKeysAreInThePopover` (CB-39's harness).
Mutations: drop the logical-focus fallback; drop the presence event; drop the menu trigger; drop one table arm; drop the hover stand-down; drop the swap landing; each turns a fact red.

The gate: `EditorPopover_F6AndShiftF6StayInsideIt` leaves the popover by UI Automation `SetFocus` on the Files filter instead of Ctrl+Alt+F (which rule A refuses), and keeps its F6 checks; a new partial `ShellAccessibilityTests.EditorPopoverModal.cs` opens the popover with Ctrl+E, reads the menu bar's items as not enabled, opens the palette over it, Escape returns the keys to Close, Escape closes it, and the menu reads enabled. The axe scan around `editor-citation-popover` (`ShellAccessibilityTests.cs:545`) is rechecked with the menu disabled.

## Expected NVDA phrases (spot check, base and head, recorded in the PR)

1. In the popover (Ctrl+E on an embed, keys on Close), F10. Base: the menu bar, "File". Head: nothing.
2. Alt+E. Base: "Editor", "Find…". Head: nothing.
3. Ctrl+Shift+P, then Escape. Both: the palette's sentences, then the popover's name and "Close button".
4. Ctrl+W. Base: "Closed source." Head: nothing.
5. Ctrl+F. Base: the find field. Head: nothing.
6. Ctrl+Alt+Left. Both: "Files." (the popover stays open behind).
7. Switch away and back with Alt+Tab. Base: the window's title, then possibly a refresh sentence. Head: the window's title and "Close button", no rescan.
8. Ctrl+Shift+E. Both: reading mode (TR-7; CB-22 closes the popover).
9. A hovered citation, keys in the editor, F6. Both: the next region.

## Files it edits

`ModalSurfaces.cs`; `MainWindow.Palette.cs` (the state); `MainWindow.ShellRegions.cs` (the ring, the recompute, the new flag); `MainWindow.xaml` (the menu trigger); `RegionFocusGuard.cs` or `EditorLandingSlot.cs` (the admitted focus observer); `EditorInteractionPopoverHost.cs` (the presence event, the swap landing); `EditorInteractions.cs` (the hover stand-down); `focus_integrity_manifest.json`; tests: `ModalSurfaceTests.cs`, `SheetChordAdmissionTests.cs`, `SheetOpeningTests.cs`, `OverlayElevationTests.cs`, a new `ModalPopoverTests.cs`, `ShellAccessibilityTests.ShellRegions.cs` (the journey's route out), a new gate partial; contract 40 (a dated amendment after the W7-6 §4 note: the rule, the arms, TR-7 inherited, the declined rescan, what external changes still do; and an R-9 addendum for the declined rescan); contract 28 (one dated line that each admission table answers the popover with Open). `MainWindow.xaml.cs` needs no edit; `CommandPaletteViewModel.cs` does not change. `EditorInteractions.cs`, `EditorInteractionPopoverHost.cs`, `RegionFocusGuard.cs`/`EditorLandingSlot.cs` and `focus_integrity_manifest.json` are outside the lead's list (Calls).

## Overlap

- CB-39 merged; its two methods are not edited, and its late seat's answer changes as Design 7 says.
- CB-26 (this wave) may add a gate journey, in a different partial; CB-37 edits the canvas peer tests only.
- CB-22: Ctrl+Shift+E still acts from inside the popover (TR-7), so its NVDA step 5 keeps its route; the plan's note that "Ctrl+Shift+E does not run while it is open" is not met by this chunk (Call 9).

## #1954 and #1955

- #1954: the Mac's embed preview is a SwiftUI `.popover` (`NoteContentView.swift:455`), dismissed by a click outside or Esc. Whether the Mac's menu key equivalents act while it is shown was not checked (no Mac here).
- #1955: a canvas or graph tooltip in another split group hides while the keys are in the popover; the menu reads enabled for one render while a surface over the popover closes.

## Found on the way

| # | Find | Size | What happens to it |
|---|---|---|---|
| 1 | An external change closes the popover under the reader and drops the keys to the editor: a watcher run or the change feed (`InvalidateExternalState`, 8 callers), a clean tab's reload, a text replacement, a retired loading request; a watcher request queued while away runs on return | High (crosses `EditorInteractions`, `WorkspaceViewModel`, the lifecycle) | Filed (Call 4) |
| 2 | The window's Escape binding closes the popover from outside it and pulls the keys into the editor; the trash Cancel button's Escape relies on it | Medium, entangled with the Escape chain | Filed (Call 5) |
| 3 | Ctrl+W from inside the popover strands the keys on an unnamed `ContentControl` | Fixed by the modal posture (DS-8) | Pinned by the chord fact |
| 4 | Escape during an import cancels it behind an open popover | Fixed by the modal posture (by reading) | A hosted fact if cheap |
| 5 | A hovered popover a reader moves into closes under them a second later | Small, in the feature | Fixed here (Call 6) |
| 6 | When a preview resolves, the keys are left on the popover host | Small, in the feature | Fixed here (Call 8) |
| 7 | TR-7's `InputBindings` half is carried by no open issue (#1118 closed on admission) | High (every sheet) | Filed (Call 9) |

## Calls for the lead

1. **The owner's question (CD27's second step).** Recommended: rule A, "only while you are in it", for the measurements above: rule B makes a mouse resting on a citation lock the window; rule B′ strands a reader who clicks into Files or uses Ctrl+Alt+Left, Ctrl+Alt+Right or Ctrl+R, with F6, F10 and the menu dead and nothing said. Owner-only.
2. **An explicit Open arm in all eight tables.** Recommended: yes (today's admission kept; keys back to the popover on cancel, measured). Alternative: a "dismiss the popover, then open" decision, which loses the popover.
3. **The menu alone follows the popover.** Recommended: a new flag drives one menu trigger; the scrims and the title-bar and status-bar buttons keep following sheets only, so nothing flashes as the reader moves in and out; the one render of an enabled menu while a surface over the popover closes is recorded. Alternative: everything follows `IsModalSurfaceOpen` (measured: it flips on every click in or out, and the scrims would show and hide with it). Cost: `MainWindow.xaml` and the manifest.
4. **External changes still close the popover; filed, not built.** Recommended: file one issue (bug, a11y, windows) with every route, record it in contract 40, and name it under not delivered: #1665 asked that the watcher's sentence be held, and it is not, because the run closes the popover first. Alternative: build the spare here, which reaches more than three other files across subsystems (High by AGENTS.md).
5. **The Escape binding: filed.** Recommended: file (bug, windows) with the trash journey as its context; not changed here.
6. **The hover stand-down, here.** Recommended: yes, small, red first; `EditorInteractions.cs` is outside your list.
7. **The activation rescan is declined and not replayed** while the keys are in the popover, as under every surface. Recommended: accept and record (the next activation or Refresh reconciles).
8. **The swap landing, here.** Recommended: yes, small, red first; `EditorInteractionPopoverHost.cs` is outside your list.
9. **TR-7: the popover inherits it, recorded; its untracked half filed.** Recommended: record in contract 40 that window chords acting behind every sheet act behind the popover (Ctrl+S, Ctrl+R, Ctrl+Alt+arrows and I, the tab and split chords, Ctrl+Shift+E), which leaves the plan's Ctrl+Shift+E note unmet; file TR-7's `InputBindings` half (High: a central swallow for every sheet).
10. **Does this PR close #1665?** Recommended: yes, with Call 4's issue named: CD27's decision is delivered for admission, the menu, the ring, the chords every sheet refuses and the activation rescan; the external-change half is its own defect. Alternative: keep #1665 open until Call 4's issue lands.
11. **Size L.** 42 reads (34 answer with no edit), eight arms, seven census groups, a focus fallback, two hooks, two small popover fixes, a gate journey rewritten and one added, an NVDA spot check.

## The owner's answers and the lead's rulings (2026-11-28)

The owner, verbatim:
- Call 1, the modal rule: "Only while you are in it (Recommended)". Rule A.
- The remainder (outside changes close the popover, so "hold the watcher's sentence" is not delivered): "New plan chunk, #1665 stays open (Recommended)". This PR references #1665 and does not close it: no close, fix or resolve word stands before the number in the title, body or commits, and `closingIssuesReferences` is empty at READY. No issue is filed for the remainder; the lead adds it to the plan as CB-38c ("the popover survives an outside change, keeping the reader's element and focus"), and the same list goes on #1665 as a comment.

The lead:
- Call 2: an explicit Open arm in all eight tables.
- Call 3: only the menu follows the popover, by a new flag and one trigger; `MainWindow.xaml` and `focus_integrity_manifest.json` accepted as §6 exceptions. The one render in which the menu reads enabled while a surface over the popover closes is recorded, and a fact pins it at one render so a regression to more is seen.
- Calls 4 and 10: superseded by the owner's answer.
- Call 5: the window's Escape binding is filed, with the trash journey as context.
- Call 6: fixed here, red first; `EditorInteractions.cs` accepted.
- Call 7: accepted and recorded; the owner's-eye list names that a rescan a reader expected on return does not run until the next trigger.
- Call 8: fixed here, red first; `EditorInteractionPopoverHost.cs` accepted. Where the keys land goes to the lead before it is built (below).
- Call 9: the popover inherits TR-7, recorded in contract 40; TR-7's untracked `InputBindings` half filed as one issue; the plan's note that Ctrl+Shift+E does not run while the popover is open is a plan correction the lead records, and goes under not delivered.
- Call 11: size L.
- The focus hook rides `EditorLandingSlot.cs`: one per window, class handlers for `GotKeyboardFocus` and `LostKeyboardFocus` on every input element with handled events included (so a popup or a context menu counts), and already the window's modal hooks (`ModalOpened`, `WindowDeactivated`); the census admits both events there (`ShellSealAdmissionCensus.cs:122-123`). `MainWindow.xaml.cs` stays untouched.
- NVDA owed: the popover from inside (the refused chords, what is said or not), a surface opened over it and closed, activation away and back; base and head.

Call 8's landing, proposed: when an embed resolves while the keys are on the loading body ("Preview content", `WorkspaceTemplates.xaml:929-941`), the body collapses and `EditorEmbedPreviewView` replaces it; the keys land on the preview's first stop, the element that replaced the one the reader was on, so the reader hears the content they waited for (AGENTS.md's republish rule keeps the reader's element; its successor is the new body). Landing on Close would say "Close button" and send them back with Shift+Tab. Keys anywhere else in the popover (Close, Open Source) stay where they are. A preview that resolves to text, an image or a failure keeps the same body, so nothing moves.

The lead's ruling on Call 8 (2026-11-28): the preview's first stop, as recommended; AGENTS.md's republish rule decides it. Conditions: only when the keys were on the loading body at the swap; keys on Close or elsewhere in the popover stay put; if the resolved preview has no focusable stop, the keys go to the body element itself, never to the host and never out of the popover. A fact for each arm, red first; the NVDA pass records what is spoken at the swap, base and head; the owner's-eye list names it as a thing the owner can object to.

## What delivery changed

- **The menu fact.** The render pin became a check on cause (the lead's ruling, after the diff red team's F1): the restore runs before an Input item queued as the menu turns on, and a close that never turns it on passes. There is no latch, and contract 40 states the order.
- **The F4 mechanism.** Moving the window's remembered focus with `FocusManager.SetFocusedElement` while away could activate the window from the background (Codex round 1, delta red team D1). It became no focus call while away, plus a `RegionFocusGuard` landing on the popover host (the card's first stop, else the card, else Close). That landing also covers a return from another window, a palette dismissed over a loading popover, and Move To's cancel. Every surface's restore now falls back through the scopes it was in (Codex round 2's high, closed as a class).
- **The shared walk.** It counts only a loaded, shown host with a live open session, of this window. Its away rule became "keys on nothing, or on the window while it is not active" (the second delta red team's E1: keys stranded on the active window had made Quick Open's and Search's restores stand down, a regression against main).
- **The hover stand-down.**
  - It survives a surface opened over the popover, the window going away, and another window of the app holding the keys.
  - The host re-reads the keys when the window regains them, so a direct return to the editor releases the hold (Codex round 4, fixed on the lead's ruling).
  - A closed popover never holds the keys. The entry check is kept as the invariant's guard; it is unreachable by construction, so no fact can kill it.
- **The F11 window-closed guard** is kept with a comment, and the redundant unsubscribe was dropped.
- **The seal census** reaches the hosts' walk, and admits one `KeysMoved` subscriber and one `PresenceChanged` subscriber.
- **Files beyond the first list, accepted by the lead as §6 exceptions:** `MainWindow.MoveTo.cs`, `ShellSealAdmissionCensus.cs`, `Support/ShownShellSidebar.cs` (an optional parameter) and `CommandPaletteTests.ShellKeys.cs` (a helper made internal). `RegionFocusGuard.cs` was not needed.
- **The NVDA pass** confirmed F9: F10 and Alt enter Windows' system-menu mode under the popover, as under every sheet. Filed as #2103.
- **Filed:** #2097 (the Escape binding), #2098 (TR-7's `InputBindings` half), #2103 (F9). #1665 stays open, and its remainder is CB-38c (the row text was sent to the lead, and the list is posted on #1665).
- **Runs:**
  - the whole unit project on 58118749: 9,416 passed, 0 failed, 2 skipped;
  - the targeted run on 56d1ba5e: 2,350 of 2,350 unit tests and 6 of 6 gate journeys;
  - Codex: five rounds, the last two approving (rounds 3 and 5);
  - red teams: spec, diff, and two deltas.
- **PR #2104** opened at 56d1ba5e.
- **CI, first run (56d1ba5e):** two facts that hand the keys to another window failed a premise on a runner that refuses the foreground.
- **The fix, fe50ad40 (test file only):** such premises now skip by #1680's mechanism. A local edit that left the return undone skipped five facts and failed none.
- **CI on fe50ad40:** green. 21 pass, 16 skip, 0 fail; the Windows app tests passed 9,273 with 148 skipped and 0 failed, and the shell accessibility gate passed 244 of 244. The PR is CLEAN, and `closingIssuesReferences` is empty.

### The merge judge's round (2026-11-29)

- **The verdict:** the merge judge on fe50ad40 said MERGE, 0 blockers, 0 majors, 1 minor, 7 nits.
- **Minor 1, measured:** after 2.3 s in the Table window, the keys were still on that window's text box at the shell's `Activated`, with the shell already active. The rescan ran and closed the popover. So keys in another window of the app now count as away whatever this window's state, by one shared rule (`TheKeysAreAway`) for the walk and the hover hold. The new fact `AReturnFromAnotherWindowOfTheAppDoesNotRescanWhileTheKeysAreInThePopover` was red first, and its mutation turned it red.
- **Nit 4:** the Alt row asserts the menu is disabled.
- **Nits 6 and 7, and the R-9 sentence:** in contract 40.
- **Nits 1 to 3:** on #1955. Nit 5 is noted in the PR body.
- **The census reading change** (the lead's option (a), then the fail-safe G1): the KeysMoved walk follows the getter alone only for a provable plain read, and every accessor otherwise. Depth 9; visited by accessor. The planted rows: the setter write is caught, the tuple-deconstruction write is caught (red first), and the getter-only read is admitted.
- **Delta red team 3:**
  - G1, fail-safe, and G6 and G7 were taken.
  - G2 to G5 are on #1955, with G5 unconfirmed.
- **The hook:** it refused the worker's edits twice after its session's directory changed. By the owner's answer of 2026-11-29, "Principal Q makes them (Recommended)", I made G1, G6 and G7 myself.
- **The merge:** `main` a038581a (CB-37) merged cleanly as 5d07083a. The targeted run there passed 2,354 of 2,354 unit tests and 6 of 6 gate journeys.
- **The final head 6e81139e:** the popover classes and every census passed 1,731 of 1,731, and all the gates are clean. Pushed.
- **CI on 6e81139e:** green. 21 pass, 16 skip, 0 fail. The Windows app tests passed 9,341 with 149 skipped and 0 failed, and the shell accessibility gate passed 244 of 244. The PR is CLEAN, and `closingIssuesReferences` is empty.

### Merged and closed out (2026-11-29)

- **Merged:** #2104 squashed at 6e81139e as 7c4e0e23, with the lead's explicit squash subject and the PR body as the message. #1665 stays open, by the owner's answer, and its remainder is plan 47's CB-38c (the row text went to the lead; the list is on #1665). The judge's delta verdict on fe50ad40..6e81139e was MERGE, 0 blockers, 0 majors, 0 minors, 5 nits.
- **#1955 comments**, four in all:
  - the first judge's nits 1 to 3;
  - the last delta red team's G2 to G5 (G5 unconfirmed);
  - the delta verdict's ring-fact nit and the first verdict's nit 5.
- **Cleanup:**
  - The Codex broker for `plan-47-cb38b` was shut down first (pid 48024). The base worktree `plan-47-cb38b-base` had no broker.
  - Removed: `plan-47-cb38b-base`; `plan-47-cb38b`'s contents and its git entry; the local branch (the remote one was already gone); `target-plan-47-cb38b` (2.23 GB); the NVDA vaults, launch roots and app-data backup (`%LOCALAPPDATA%\Slate` matched the backup exactly, 48,156 files, before the backup was removed).
  - Left in place: the empty worktree folder `plan-47-cb38b`, held as this session's start directory, with no process naming it, not forced; the NVDA pass's Alt+Tab target file in the principal's working notes, open in a tab of the owner's Notepad, which is not to be touched; the NVDA logs and scripts, as evidence.
  - Not touched: the NVDA worker's harness transcript, which is the owner's.
  - The old `plan-47-cb38` folder was removed earlier in C15.

## Red team record

2026-11-28, a fresh Opus agent at xhigh effort, by `docs/plans/24_red_team_protocol.md`, against the first draft. It read the code at ca5e04f3, the step 0b report, the patches and logs, and ran nothing. Three blockers, seven majors, nine minors, three notes; all folded in, the measurable ones measured in step 0c.

| # | Sev | Finding | What changed here |
|---|---|---|---|
| F1 | Blocker | A real activation leaves the keys on nothing; the probe's reflection hid it, so the flag would forward the rescan | Step 0c row 1 measured it; Design 2's logical-focus fallback; the activation fact |
| F2 | Blocker | The gate's popover journey leaves by Ctrl+Alt+F, which rule A refuses | Row 10 measured it; the journey leaves by UIA `SetFocus` |
| F3 | Blocker | Scoping the Escape binding leaves Escape dead on the trash Cancel button | Call 5: withdrawn, filed |
| F4 | Major | More census rows; the suite run covered 8 classes | Row 9 ran the whole project; Design 6 lists them all |
| F5 | Major | The watcher spare covers one of several close routes | Find 1; Call 4 files every route |
| F6 | Major | A replaced session raises no `IsPopoverOpen` change; the plumbing was unnamed | Design 4: the host's presence event; the reload fact |
| F7 | Major | Window chords act from inside the popover (TR-7); the Goal overclaimed | Row 2 measured 49 chords; the Goal and the owner question corrected; Call 9 |
| F8 | Major | The owner question compared against a weak rule B | Rule B′ measured (row 3) and shown |
| F9 | Major | The row scrims would follow every click; a one-render flip on a surface's close | Row 8 measured it; Design 5 keeps the scrims on sheets; Call 3 |
| F10 | Major | Menu-refusal facts pass on CI whatever | Facts read `MainMenu.IsEnabled`; a #1680-marked positive control |
| F11 | Minor | The Ctrl+Shift+E guard was one chord of TR-7 | Withdrawn; Call 9 records TR-7 |
| F12 | Minor | The menu trigger's place | Design 5: before CB-17b's trigger |
| F13 | Minor | `ModalOpened` on re-entry | Row 8: withdrawn on main too; Design 4 leaves `ModalOpened` out of the recompute |
| F14 | Minor | Commit routes unmeasured | Row 5 measured four; the Goal says "cancelled" |
| F15 | Minor | A hovered popover can take the keys | Row 4 measured it; Design 8, Call 6 |
| F16 | Minor | NVDA phrases missing | Phrases 6 to 8 added |
| F17 | Minor | A context menu on a popover field | Row 6 measured it; a fact |
| F18 | Minor | The order census's no-ZIndex rule must not reach `WorkspaceTemplates.xaml` | Design 6 |
| F19 | Minor | More records to update | Files: contract 40's amendment and R-9 addendum; Call 10 on closing #1665 |
| F20 | Note | The loading swap falls under the republish rule | Row 7 measured it; Design 9, Call 8 |
| F21 | Note | Keep the probe out of the commit; no reflection | The hosted facts are built on seams |
| F22 | Note | The gate's axe scan with a popover open | Rechecked in the gate |
