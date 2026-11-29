# CB-39: a Reveal in File Tree into an unlisted folder seats when the folder lists, and the newest intent wins

Issues: Closes #1670. Size M as planned; the logic stays in the Files sidebar's partials, and two one-line reaches leave them (Calls 1 and 5). Lanes: windows (unit facts on the lifted Files pane and on the shown shell; one gate journey). AT: an NVDA spot check, owed by the row. Wave: C14, slot 1. Decision: none (the row has no decision row; CD28 makes CB-40 build on this chunk). Review: an Opus xhigh red team on v1 (2 blockers, 7 majors, 9 minors, all folded in; record at the end), then a red team on the diff, Codex adversarial-review rounds until it approves, and the lead's merge judge. Spec revised after its red team (2026-11-27); v1 is `cb39_reveal_seats_when_the_folder_lists_v1_before_red_team.md` beside it.

Plan row, verbatim (`docs/plans/47_windows_core_closeout_plan.md:649`): "A Reveal in File Tree into an unlisted folder seats when the folder lists, and the newest intent wins".

Every `path:line` is as of `main` at 998db5dc, read on 2026-11-26 and 2026-11-27. `S/` is `apps/slate-windows/src/SlateWindows/`, `T/` is `apps/slate-windows/tests/SlateWindows.Tests/`, `G/` is `apps/slate-windows/tests/SlateWindows.AccessibilityTests/`. The step 0 probe (`Cb39Step0Probe.cs`, never committed) and its raw results (`cb39-probe-results-run1.txt`, `-run2.txt`, `-run3.txt`) stay in the principal's working notes, outside the repository.

## Step 0, as run

**The probe.** 40 cases on the shown shell (`ShownShell`, off screen, never activated), each with a real `FilesSidebarViewModel` attached through the lifecycle's own `FileSidebar` setter, as `ShownShellSidebar` does, so the window observes it and wires its tree restore. The Reveal went through `Workspace.RevealConnectionsRowFromSurface` (the Connections leaf's seam), through `RevealGraphRowFromSurface` on an open graph tab (L2), or through a header folder segment's Invoke pattern (H, L3); every route reaches the `GraphRevealInSidebar` delegate, bound to `SelectPathFromSurface` as `VaultLifecycleViewModel.cs:1689` binds it. Opens were forwarded to `Workspace.OpenPath` as `VaultLifecycleViewModel.FileSidebar_OpenTargetRequested` (`:2311-2320`) does, so the workspace switched tabs as in the app. Announcements were rendered with `A11yRender`. The vault: `a.md`, `b.md`, `docs/n.md`, `docs/other.md`, `deep/mid/n2.md`, `deep/sibling.md`, `park/here.md`, and for run 3 `fn/sub/sub.md` (the folder note of `fn/sub`) and `fn/sub/x.md`. Three runs under the desktop lock (2026-11-26 23:25 and 23:27, 2026-11-27 00:00); no app data changed. Run 1's E1 to E4 parked the keys with a dispatcher drain between the mutation and the Reveal, which let the mutation publish first; run 2 reran them with the Reveal in the mutation's own turn. Run 3 measured the landing's order and Group by date (the red team's B1 and B2): "land first" and "land after" call the window's own `LandNearVanishedSelection` (by reflection) before or after `SelectPathFromSurface` inside the Reveal's delegate, which is the order Design 4 changes, without touching product code. The asynchronous load is the app's (the tree context is the dispatcher's, `VaultLifecycleViewModel.cs:262-263`); the synchronous one is the headless fallback no shipped window takes (`S/FilesSidebarViewModel.ChildExpansion.cs:59-63`). "Keys outside Files" means the open note's editor (a permanent tab), the graph's table (L2) or a header segment (H, L3); no other place was measured.

Each folder's own load listed its rows 9 to 22 ms after the request.

| Case | Selection, view model half / tree half | Keys (focus changes after the gesture) | Opened | Said |
|---|---|---|---|---|
| R0 control: Reveal of listed `b.md`, keys in an editor | `b.md` / `b.md`, at once | to the new tab's header (`NoteHeaderSource`), never the tree (1) | `b.md`, current tab, no editor focus, a second tab | "Selected: b.md" |
| R0t control: the same, keys on tree row `a.md` | `b.md` / `b.md`, at once | to `b.md`'s row (1) | `b.md` | "Selected: b.md" |
| A1 async, `docs/n.md`, keys in an editor | none / none for 1.5 s after the folder listed; `docs/n.md` / `docs/n.md` only at the next whole-tree publication | to the new tab's first folder segment, not the tree (1) | `docs/n.md`, at that publication | "Selected: n.md", then |
| A2 async, keys on `a.md` | stays `a.md` after the folder listed; `docs/n.md` at the next whole-tree publication | to `n.md`'s row (1) | `docs/n.md`, then | "Selected: n.md", then |
| A3 synchronous, keys in an editor | `docs/n.md` / `docs/n.md` at the request (the load runs inside the request's expansion loop, before its consume at `SurfaceNotes.cs:81`) | to the new tab's first folder segment (1) | `docs/n.md` | "Selected: n.md" |
| A4 synchronous, keys on `a.md` | `docs/n.md` at the request; tree half null until layout | to `n.md`'s row (1) | `docs/n.md` | "Selected: n.md" |
| B1 async, `deep/mid/n2.md` | never: `deep` listed `deep/mid` collapsed and unlisted, and two whole-tree publications later it still was | none (0) | nothing | nothing |
| B2 synchronous, the same | never | none | nothing | nothing |
| H header segment `mid` of the open `deep/mid/n2.md` (the folder `deep/mid`, no folder note) | none after `deep` listed; `deep/mid` at the next whole-tree publication | stay on the `mid` segment (0) | nothing | "Selected: mid, folder", then |
| C the reader focuses `a.md`'s row while the Reveal waits, then a whole-tree publication | `a.md`, then taken back: `docs/n.md` | the reader's move to `a.md` (1; `a.md` opened in a new tab and the keys stayed on the row), then from `a.md` to `n.md` (1) | `a.md`, then `docs/n.md` | "Selected: a.md", then "Selected: n.md" |
| D1 New Canvas while it waits (keys on `a.md`) | `docs/n.md` at the canvas's publication | to `n.md`'s row, then an editor (2) | the canvas in a new tab, then `docs/n.md` in the current tab: the active tab is `docs/n.md`, not the canvas | "Created canvas "Untitled Canvas".", then "Selected: n.md" |
| D2 a graph create's `NoteLanded`, then the funnel's open of `g.md` | `docs/n.md` | row, then editor (2) | `docs/n.md` over `g.md` | "Selected: n.md" |
| D3 a canvas Convert to Note's `NoteLanded` | `docs/n.md` | to `n.md`'s row (1) | `docs/n.md` | "Selected: n.md" |
| D4 a template create (the lifecycle handler's barrier and Refresh, then the flow's open of `t.md`) | `docs/n.md` | row, then editor (2) | `docs/n.md` over `t.md` | "Selected: n.md" |
| D5 New Note landing with a caveat (core's after-write fault seam) | `docs/n.md` | row, then editor (2) | `Untitled.md` (editor focus), then `docs/n.md` over it | the created line, the caveat, then "Selected: n.md" |
| D6 Duplicate landing with a caveat | `docs/n.md` | to `n.md`'s row (1) | `docs/n.md` | the duplicated line, the caveat, then "Selected: n.md" |
| E1 a duplicate of `a.md`, then in its turn a Reveal of listed `b.md` (keys in an editor) | `b.md` at the Reveal, then the duplicate's publication re-seats `a copy.md` / `a copy.md` | none (0) | `b.md` stays open while the tree selects `a copy.md` | "Selected: b.md" |
| E2 the same with unlisted `docs/n.md` | `a copy.md`; the Reveal never seats: the publication replaced the `docs` row the Reveal had opened with the fresh, collapsed one (read before the Reveal), so its load never published, and a later whole-tree publication did not list it either | none | nothing | nothing |
| E3 a rename of `a.md` to `aa.md`, then in its turn a Reveal of listed `b.md` | `b.md`, then re-seated `aa.md` | none | `b.md` stays open | "Selected: b.md" |
| E4 the same with unlisted `docs/n.md` | `aa.md`; the Reveal never seats (as E2) | none | nothing | nothing |
| E5 WB-6's order: a Reveal of `docs/n.md` asked during a trash's work | `docs/n.md` at the trash's publication | none (0, keys in an editor) | `docs/n.md` | the trash's lines, then "Selected: n.md" |
| E6 a rename, then in its turn the reader focuses `b.md` | `b.md`, then taken back: `aa.md` | to `b.md`, then to `aa.md` (2) | `b.md` stays open while the tree selects `aa.md` | "Selected: b.md" |
| E7 a duplicate, then in its turn the reader focuses `b.md` | `b.md`, then taken back: `a copy.md` | to `b.md`, then to `a copy.md` (2) | `b.md` stays open | "Selected: b.md" |
| F a whole-tree Refresh in the Reveal's own turn | the folder's load is cancelled and its row reads "Folder loading was canceled. Collapse and expand to retry." until the publication, which lists it and seats `docs/n.md` | to the new tab's header (1) | `docs/n.md` | "Selected: n.md" |
| K the reader collapses `docs` while the Reveal waits, expands it by hand (no new load: the folder kept its rows), then a whole-tree publication | none until that publication; then `docs/n.md` | to the new tab's header (1) | `docs/n.md` | "Selected: n.md" |
| M a Reveal of `docs/missing.md`, which does not exist; the note is written later and a rescan publishes | none after `docs` listed; `docs/missing.md` at the rescan's publication | to the new tab's header (1) | `docs/missing.md` | "Selected: missing.md" |

**Run 3: the landing's order (B1) and Group by date (B2).** Each row lists main, then "land after" (the window's landing run after the seat), then "land first" (the landing, then the seat).

| Case | main | land after | land first |
|---|---|---|---|
| L1 listed `b.md`, keys in `park/here.md`'s editor (a permanent tab) | 1 change, to the new tab's `Source` radio | 2: `Source`, then `b.md`'s row | 1: `b.md`'s row, no header stop |
| L2 the graph tab's Reveal of `b.md`, keys in the graph table | 1, to the new tab's `Source` radio | 2: `Source`, then the row | 1: the row, no header stop |
| L3 the header segment `sub` of `fn/sub/x.md`, `fn/sub` listed, with its folder note `fn/sub/sub.md` (the folder note opens in a new tab) | 1, to the new tab's `fn` segment | 2: `fn` segment, then the row | 1: the row, no header stop |

In every order the selection reached both halves, the note (or folder note) opened once with no editor focus, and one "Selected: …" was said. Land first is the only order that puts the keys on the row in one change.

| Case | Result |
|---|---|
| G1 Group by date on: Reveal `docs/n.md`, keys in an editor | `docs` lists its files under a date group header (its rows: `group 'Today'`), so `docs/n.md` is not a row of `docs`'s own level; main seats it only at the next whole-tree publication (found through `Flatten`), keys to the new tab's `docs` segment |
| G2 main: the root "Today" group collapsed, Reveal of listed `a.md` | seated on both halves at once, the row hidden; keys to the new tab's `Source` radio (1) |
| G2 land first | the landing cannot realize a row under a collapsed group and falls to the tree's first row: the keys on `deep`, unselected (1, the wrong row) |
| G2 expand the group, then land first | "Today" expanded; 1 change, to `a.md`'s row, selected |
| G2 land on the group's header first | 1 change, to the "Today" header, unselected; `a.md` selected and hidden; the group stays collapsed |

**What main does, in one paragraph.** A Reveal seats only where its row is already listed at the request (R0, and A3's headless load, which lists inside the request). Otherwise it waits for the next whole-tree publication, which can be any later refresh: a rescan, the watcher's debounced refresh after a Slate write, or a mutation's publication. That publication seats it over whatever the reader did since (C), over what a mutation just opened (D1, D2, D4, D5), or minutes later for a note that did not exist (M). Two unlisted levels never seat (B1, B2), and a Reveal asked while a mutation's publication is pending is either overridden by the older mutation's row (E1, E3) or lost with its folder collapsed under it (E2, E4); in E2 and E4 the pending path stays set, so a hand expansion and any later publication would still seat it. A mutation's pending row also takes the selection and the keys back from the reader (E6, E7). With the keys in an editor, the graph table or a header segment, the keys never reach the tree: the selection-open shows the note or folder note in a new tab and the keys fall to that tab's first header stop (R0, A1, L1 to L3), or stay where they were (H). Contract 35 A-8 says the Reveal "expands the ancestors, selects the node and focuses the tree" (`docs/plans/35_graph_contracts.md:3544-3548`), and the Mac's `revealInFileTree` expands every ancestor by path and moves focus to the tree region (`apps/slate-mac/Sources/SlateMac/Graph/AppState+GraphTable.swift:806-819`).

**Not measured in step 0.** NVDA (owed at delivery, Call 11); keys outside Files in any place but an editor, the graph table and a header segment; a Reveal while a modal surface is open; a folder load that fails for real (only the cancel was seen, F; the worker seam at `T/W1ChildExpansionTests.cs:625-640` can fail one, and fact H13 uses it); a cancel with no publication after it (M1, read, not run); Expand loaded folders while a Reveal waits; a filtered tree (read: Design 4); a hidden Files pane during a wait; a load slow enough for a reader to act in it by hand (every load took about 10 to 20 ms, so C, D and K hold the wait by asking for nothing until the publication; the facts hold it with a held tree worker).

## Drift check

| Claim | On `main` 998db5dc |
|---|---|
| reading 08 `:173`: `SurfaceNotes.cs:67-82`, `SelectPathFromSurface` stores the path, counts, expands the listed ancestors, seats at `:81` | holds (`:70`, `:71`, `:72-80`, `:81`) |
| reading `:174`: `ConsumePendingSurfaceSelection` `:85-100`, two callers, `:81` and `TreeOperations.cs:649` | `:85-100` holds; it matches any non-placeholder row at any depth through `Flatten` (`:91-92`); the second caller moved to `TreeOperations.cs:685` |
| reading `:175`: the synchronous load publishes at `ChildExpansion.cs:213`, the asynchronous at `:307` | `:213` holds; the asynchronous apply moved to `:310` |
| reading `:176`: `DropWaitingReveal` `FileManagement.cs:598-604`, `RequestInlineRenameAt` `:582-586`, `RequestSelectionAt` `:622-627` | moved: `:703-709`, `:687-691`, `:727-732` |
| reading `:176`: the trash flows read the Reveal count at `FilesSidebarViewModel.cs:1980`, `:2364` | moved: `:2051`, `:2462`; they drop at their later request (`:2092`, `:2507`), not at the gesture (M5) |
| reading `:177`: `NoteLanded`, `SurfaceNotes.cs:50-55`, calls `Refresh()` only | holds (after `StructuralHistoryBarrier()`); a second one, the canvas's `NoteLanded(path, caveat)` at `CanvasNotes.cs:50-59`, is not named |
| reading `:178`: the one caller of `SelectPathFromSurface` is the graph's Reveal, `VaultLifecycleViewModel.cs:1658` | wrong: it is bound at `:1689` to `WorkspaceViewModel.GraphRevealInSidebar`, which three routes call: the graph tab (`Graph/WorkspaceViewModel.Graph.cs:613-623`, bound `:346`), the Connections leaf (`WorkspaceViewModel.Connections.cs:423-433`, bound `:105`) and the note header's folder segments (`RevealFolderFromHeader`, `:437`, clicked at `NoteHeaderView.cs:389` and `:411`; DS-15, #1816). The header reveals a folder, and it is the route a reader meets most |
| reading `:179`: the ancestor loop `:72-80` runs once, so two unlisted levels wait | holds, measured (B1, B2): they never seat |
| reading `:182`: the seat goes at `ChildExpansion.cs:213`, `:307` | `:213`, `:310`; a third folder publication the reading does not name: `ExpandLoadedAsync`'s `node.ReplaceChildren` (`TreeOperations.cs:897`) |
| reading `:183`: `TreeOperations.cs:645-650`, the order of the three consumes | moved: `:681-686` |
| reading `:184`: `ApplyTreeRefresh` `TreeOperations.cs:620-650` | moved: `:650-779` |
| reading `:185`: the neighbours in `FilesRegionLandingTests.Publication.cs` | hold: `:868-892`, `:928-959`; their helper `WaitForAReveal` (`:964-976`) asserts main's wait as a premise (`:975`), and both drop facts select by setting `SelectedNode` after it (`:872-874`, `:902-904`, through `FilesRegionLandingTests.Rescan.cs:224`), which Design 1 counts as the reader's selection (M4) |
| reading `:187`: one journey belongs in `ShellAccessibilityTests.FilesTree.cs` | the partial holds one journey today (`FilesTree_ArrowsKeepFocusEnterOpens`, `:39`) |
| reading `:322`: #1670 before #1669 and #1668, none in one wave | holds; CD28 (`:404`) |
| issue: "The folder's own load (`LoadChildrenAsync`, `LoadChildrenSynchronously`) publishes the row but never seats the Reveal" | the asynchronous half holds (A1); wrong for the synchronous load of one level, which lists inside the request and seats there (A3); right for it two levels down (B2) |
| issue: the later publication "selects the note on both halves, then opens it, announces it and moves the keys to it" | holds with the keys in the tree (A2); from an editor, the keys go to the new tab's header, not the row (A1, R0, L1) |
| issue: "A Reveal asked while a mutation's publication is pending is overridden by that mutation's successor" | holds for a listed row (E1, E3); for an unlisted row the Reveal is lost and its folder collapsed (E2, E4) |
| issue comment: New Canvas, a create or duplicate with a caveat, a template create and a surface's `NoteLanded` refresh without naming a row | hold: `FilesSidebarViewModel.cs:1956-2018` (Refresh `:1997`, the new tab `:2012`), `:1910-1913`, `FileManagement.cs:1392-1395`, `VaultLifecycleViewModel.cs:2331-2339`, `SurfaceNotes.cs:50-55`, `CanvasNotes.cs:50-59`; measured D1 to D6 |
| v1 Design 2: "a level completely listed without the next segment ends the wait" | wrong under Group by date: every level lists its files under date group headers (`FilesSidebarViewModel.cs:1376-1385`, `:1407-1417`; G1), so the rule ended every file Reveal at its folder's load (B2) |
| v1 Design 2: "a collapsed folder: expand it and wait" | wrong for a folder listed and then collapsed: it keeps its rows and `Loaded` state (`FilesSidebarViewModel.cs:262-272`), and expanding starts no load (`PrepareChildLoad` refuses `Loaded`, `:246-251`; K) (M3) |
| v1: WPF's first-row selection is at `LandingTree.cs:81`, prevented by WB-6's deselect | corrected: `LandingTreeView.OnItemsChanged` (`:81-103`) only lands the keys and selects nothing; the first-row selection is the base `TreeView.OnItemsChanged` it calls (`:83`), and WB-6's deselect guards only the reconcile's in-place removals (`RescanReconcile.cs:128-141`) |
| contract 35 A-8: the Reveal "focuses the tree" | not on main from an editor, the graph table or a header segment (R0, A1, H, L1 to L3) |
| contract 40, WB-6's section (`40_nvda_matrix_remediation_contracts.md:985-999`): "The wait itself is #1670." (`:991`) | holds; the record that governs the Files tree's intents. Its last section is #1666's, ending at `:1003` |
| plan `:828`, `:835`, `:404`, `:711` | hold. `:837` gives `MainWindow*.cs` to CB-38 in C14 and does not list CB-39 (Call 1) |

**The callers and paths the brief asks for.**

- `SelectPathFromSurface`: one binding (`VaultLifecycleViewModel.cs:1689`), three routes (above). Tests reach it directly at `T/FilesRegionLandingTests.Publication.cs:944`, `:970`.
- `ConsumePendingSurfaceSelection`: `SurfaceNotes.cs:81` and `TreeOperations.cs:685`.
- `DropWaitingReveal`: `RequestInlineRenameAt` (`FileManagement.cs:690`) and `RequestSelectionAt` (`:731`). `RequestInlineRenameAt` is called by Create Folder (`FilesSidebarViewModel.cs:1844`) and New Note without a caveat (`:1912`). `RequestSelectionAt` is called with a row by rename (`FileManagement.cs:364`), undo and redo (`:617`, `:631`), move (`:1257`) and duplicate without a caveat (`:1394`); with null by undo's changed-files leg (`:578`), the move's failure (`:1271`), the delete (`FilesSidebarViewModel.cs:2092`, with its gesture's count), the folder-note create and delete (`:2134`, `:2174`), the batch move (`:2445`) and the batch trash (`:2507`, with its gesture's count).
- **Whole-tree publications.** `ApplyTreeRefresh` (`TreeOperations.cs:650-779`), from `Refresh`'s synchronous arm (`:299`) and its posted apply (`:456`); inside it `PublishKeepingUnchangedRows` (`RescanReconcile.cs:86-115`) replaces the tree (`:99`) or reconciles it (`ReconcileLevel`, `:216`; a kept open folder lists again, `:252-256`; a collapsed kept folder takes its fresh rows through `AdoptChildStateOf`, `FilesSidebarViewModel.cs:361-378`; a date group keeps its expansion, `RescanReconcile.cs:196-201`). `Refresh` restores every expanded folder (`TreeOperations.cs:267-272`, `:609-648`) and is called by the constructor (`FilesSidebarViewModel.cs:722`), the sort and group setters (`:768`, `:792`), the Refresh command when no rescan is wired (`:1103`), a pin under date groups (`:1480`), every create, delete, rename, move, duplicate, undo and import (`:1845`, `:1915`, `:1997`, `:2094`, `:2135`, `:2175`, `:2271`, `:2336`, `:2446`, `:2509`, `FileManagement.cs:365`, `:579`, `:619`, `:632`, `:1258`, `:1272`, `:1397`, `Import.cs:340`), the settings retry (`:2838`), both `NoteLanded`s, the awaited refreshes (`TreeOperations.cs:90`, `:120`, the rescan's), the watcher (`VaultLifecycleViewModel.cs:1197`, `:1225`), a refused close's re-issue (`:1891`) and the template handler (`:2338`).
- **A folder's rows.** `LoadChildrenSynchronously` (`ChildExpansion.cs:213`), the asynchronous apply (`:310`), `ExpandLoadedAsync` (`TreeOperations.cs:897`), and `RestoreExpansionsForRefresh` (`:632`, on the worker, inside a whole-tree or folder outcome). A pin or unpin with date groups off re-adds listed rows (`Resort`, `FilesSidebarViewModel.cs:1476-1499`) and lists nothing new. A folder's placeholder changes at `PrepareChildLoad` (`:246-260`), `FailChildLoad` (`:277-281`) and `CancelChildLoad` (`:283-289`). A folder's load is cancelled by `Refresh` (`TreeOperations.cs:264-265`), Collapse all (`:820-828`), Expand loaded folders (`:832-833`), `LoadChildren`'s own reload of the same folder (`ChildExpansion.cs:65-66`), a collapse (`FilesSidebarViewModel.cs:169-173`), a refused close (`VaultLifecycleViewModel.cs:2166-2174`), a close's `CancelTreeRefresh` (`:2076-2101`, `TreeOperations.cs:781-798`) and the session's shutdown (`FilesSidebarViewModel.SessionWork.cs:51-54`). A cancelled Expand loaded folders run leaves folders expanded and `Unloaded` (`MarkExpandedWithoutLoading`, `FilesSidebarViewModel.cs:227-230`).
- **The reader's own selection reaches `SelectedNode`** (`FilesSidebarViewModel.cs:802-853`) only through the window's three handlers: `FilesTree_SelectedItemChanged` (`MainWindow.xaml.cs:1906-1922`, wired at `MainWindow.xaml:1450`), `FilterResults_SelectionChanged` (`:1924-1931`) and `DualPaneFiles_SelectionChanged` (`:1933-1940`). The tree's handler hears an arrow (WPF's, or `LandingTreeViewItem.OnKeyDown`, `LandingTree.cs:220-239`), a click, a row taking the keys (`TreeViewItem.OnGotFocus` selects; a landing's `FocusUnselected`, `LandingTree.cs:182-194`, does not), letter type-ahead (`TextSearch.TextPath`, `MainWindow.xaml:1449`), UI Automation's SelectionItem.Select or SetFocus on a row, and the node's two-way `IsSelected` (`:1467`) when code sets it. The setter's other callers are not the reader: `SelectOnBothHalves` (`FileManagement.cs:1091-1095`, for the rename arm `:1083` and the Reveal `SurfaceNotes.cs:98`), the delete's `SelectedNode = null` (`FilesSidebarViewModel.cs:2091`), and the base `TreeView.OnItemsChanged`'s first-row selection when a selected container leaves (reached from `LandingTree.cs:83`). `SelectSilently` (`:884-914`) writes the field without the setter. XAML binds nothing to `SelectedNode`.
- **The sidebar's own explicit opens** (gestures it hears that name no tree row): `RequestOpen` with editor focus (`FilesSidebarViewModel.cs:2605-2641`) for Enter and Ctrl+Enter on a row, the Open buttons and palette rows, shortcuts and recents, and `History` (`:2651-2658`). Quick Open, an editor link and a modal opening are not heard by the sidebar.

## Design

**1. One ordering: an intent number.** `_revealRequests` (`SurfaceNotes.cs:21`) becomes the sidebar's intent counter. An intent is a gesture that names what the tree selects or what the workspace shows, and it takes the next number at its gesture:

| Intent | Where | Seats |
|---|---|---|
| a Reveal | `SelectPathFromSurface` | its row (Design 4) |
| a mutation's named row | `RequestSelectionAt(path)`; a create's rename arm, `RequestInlineRenameAt` | its row at the publication, as today |
| a gesture that names no row | New Canvas (`FilesSidebarViewModel.cs:1997`), New Note and Duplicate landing with a caveat (`:1910-1915`, `FileManagement.cs:1392-1397`), the graph's and the canvas's `NoteLanded` (`SurfaceNotes.cs:50-55`, `CanvasNotes.cs:50-59`), the template create (`VaultLifecycleViewModel.cs:2331-2339`, Call 5), every `RequestSelectionAt(null)` restore, a trash at its gesture, and the sidebar's own explicit opens (`RequestOpen` with editor focus and `History`; Call 3) | nothing |
| the reader's own selection | the setter, when the value is a different, non-null row and no seat of the sidebar's own is running (a flag around `SelectOnBothHalves`) | itself, at once |

The pending intent is one slot: its kind, its path and its number. An intent installs only when its number is above the newest number ever taken (a watermark), so a mutation that awaited between its gesture and its request installs nothing if anything newer came since. A publication or a folder load seats only the slot's intent, so an older intent never seats after a newer one. A trash installs its row-less intent at its gesture (`FilesSidebarViewModel.cs:2051`, `:2462`), dropping a Reveal asked before it then, not at its later request; its request after the work installs nothing unless it is still the newest (M5; contract 40 `:991`). The focus-restore flag `_pendingTreeFocusRestore` (`FileManagement.cs:720`) stays separate: it only asks the window's guarded restore to rescue stranded keys. A refresh no gesture names (a rescan, the watcher, sort, group, pin, the Refresh command, the settings retry, an import's end) takes no number and seats a waiting Reveal when it lists the Reveal's row (Call 3).

What each new intent does to a pending one: a Reveal replaces a pending named row or rename arm (E1 to E4) and an older Reveal; the reader's selection drops a waiting Reveal (C) and a pending named row or rename arm (E6, E7); a gesture that names no row drops a waiting Reveal (D1 to D6) and, under the strict slot, an older pending named row too (Call 2). Two asynchronous creates (both `NoteLanded`s and the template handler) can only take their number when they complete, not at the gesture, so a Reveal asked while one runs is dropped by the older create (a #1955 line).

**2. The folder's own load seats the Reveal and expands the next ancestor.** One step, `AdvanceWaitingReveal()`:

- **The target test is any depth.** The Reveal's row is listed when any non-placeholder row anywhere in the tree has its path, as `Flatten` finds it today (`SurfaceNotes.cs:91-92`), under a date group or a collapsed folder included. Then it seats (Design 4).
- **Otherwise the walk** goes down the path from the root. At each level it matches the next segment among the level's rows and, under Group by date, among the rows of the level's date group headers (G1: a folder's files sit under its own headers). For each folder on the path:
  - collapsed and already loaded (it was listed and then collapsed; K): expand it and go on in the same call, since expanding starts no load (M3);
  - collapsed and not loaded: expand it, which starts its load, and wait;
  - expanded and `Unloaded` (a cancelled Expand loaded folders run leaves this): call `LoadChildren` for it and wait;
  - expanded and loading: wait.
- **A level is completely listed** when `HasLoadedChildren` is true (`FilesSidebarViewModel.cs:202-204`: loaded, and no placeholder row). A completely listed level without the next segment, a failed level, or a truncated level without it ends the wait (Design 3).
- **A collapsed date group holding the target** is expanded before the landing (Call 14): a row under a collapsed group cannot take the keys (`SelectorFocus.cs:900-919`), and the landing would fall to the tree's first row, unselected (`MainWindow.ShellRegions.cs:1225-1229`, `SelectorFocus.cs:769`; G2 measured it on `deep`).

The step replaces the request's ancestor loop (`SurfaceNotes.cs:72-81`), so the request seats a listed row, expands an already-listed collapsed chain in one call and starts the first unlisted load. It runs again at the end of each folder publication: the synchronous load (`ChildExpansion.cs:213-225`), the asynchronous apply (`:310-323`), and in `ApplyTreeRefresh` in place of `ConsumePendingSurfaceSelection` (`TreeOperations.cs:685`), so a whole-tree publication is one more listing step (F seats, and E2's re-collapsed folder is expanded again). Expand loaded folders seats at each folder it publishes (`TreeOperations.cs:897`) without expanding (its run opens folders itself, and `LoadChildren` cancels a bulk run, `ChildExpansion.cs:65`), then runs the full step once when it ends.

**3. The four ends of a wait.** A waiting Reveal ends, unseated, at the first of:

1. **A newer intent** (Design 1).
2. **A collapse of a folder on its path that is still attached to the tree** (`IsAttachedToTree`): `FileTreeNodeViewModel.IsExpanded`'s false arm tells the owner (`FilesSidebarViewModel.cs:169-173`). A reconcile that replaces a folder's node does not collapse the attached node, so E2's case goes on.
3. **A load on its path that ends without listing**: a real failure (`ReportChildExpansionFailure` and its posted twin, `ChildExpansion.cs:382-447`), or a cancel by code that will not list the folder itself (M1): a refused close (`VaultLifecycleViewModel.cs:2166-2174`), a close's `CancelTreeRefresh` (`:2076-2101` through `TreeOperations.cs:781-798`), the session's shutdown (`FilesSidebarViewModel.SessionWork.cs:51-54`) and Collapse all. A cancel by code that lists the folder itself keeps the wait: `Refresh` (it restores every expanded folder), Expand loaded folders (it relists the folder, and the step runs at its end) and `LoadChildren`'s reload of the same folder (`ChildExpansion.cs:66`). (Call 15.)
4. **A completely listed level without the next segment, or a truncated level without it**, applied only when no whole-tree refresh is pending (`IsRefreshingTree` false) and the tree has published once (M2): a `NoteLanded` starts a refresh that will list the new note (`SurfaceNotes.cs:50-55`), and before the first publication the root is empty (`FilesSidebarViewModel.cs:722`).

Nothing is spoken when a Reveal ends unseated (Call 4). The pending path is cleared, so a later hand expansion and publication never seat it (K, M, M1).

**4. Land first, then select.** The seat records the Reveal's landing and raises `TreeSelectionRestored` before `SelectOnBothHalves`: the window lays out the tree and focuses the listed row unselected (`LandNearVanishedSelection`, `MainWindow.ShellRegions.cs:1225-1229`), taking the keys from wherever they are unless a modal surface is open; then the selection and the open arrive with the keys already on the row, and the tab switch moves nothing (case C, and L1 to L3's "land first": one change, to the row, no header stop). Landing after the seat gives two changes, the new tab's header and then the row (L1 to L3's "land after"), which is the red team's B1. The order lives in the sidebar; the window's change is one condition in `FileSidebar_TreeSelectionRestored` (`MainWindow.xaml.cs:639-661`): `VanishedSelection` gains a `Reveal` flag, and a Reveal's landing is taken whether or not the keys are in the tree (Call 1). With the keys already in the tree, the landing moves them to the row and the selection then finds them there: still one change. The keys stay where they are while a load runs and move once at the seat (Call 6).

When the row cannot take the keys, the seat still selects and opens, and the keys:
- under an active filter (`IsFilterActive`, `Filter.cs:112`; an editor tag's scope too), the tree is hidden and the landing's fallback reaches `LandOnSidebarTree`, which focuses the filter field (`MainWindow.ShellRegions.cs:1179-1180`): Call 13 decides, and a guard fact holds that a Reveal never lands the keys in the filter field;
- with the Files pane hidden after the request (the Reveal shows it at the request, `WorkspaceViewModel.Connections.cs:430`), stay where they are (a #1955 line);
- under a modal surface, stay where they are, as today's restore does.

**5. Not changed.** WB-6's reconcile, `ReconcileSelectionAfterPublication`, the named rows' silent seat and their successor landing, every sentence and every `A11yEvent` construction site (the seat reaches the setter's existing `RowSelected` and `TreeFolderSelected` sites), the FFI, core, and the Mac. `SelectOnBothHalves` keeps its body and gains the flag of Design 1 around it.

What a reader gets. A Reveal from the note header, the Connections leaf or the graph tab selects its row and lands the keys on it as soon as its folders list, at any depth and under date groups, in one focus change, saying "Selected: …" once. Nothing seats later over a selection the reader made, a document a mutation opened, or a mutation's row; and a mutation's pending row no longer takes the selection back from a reader who moved, or from a newer Reveal.

## Facts (each red on `main`'s product code first)

Two homes:
- **The lifted Files pane** (a new partial `T/FilesRegionLandingTests.Reveal.cs` on the existing `Host`, whose `MainWindow` observes the sidebar and lands the keys, as WB-6's facts rely on): the ordering and the ends of a wait, where no tab switches. The `Host` gains an optional tree worker (`FilesRegionLandingTests.cs:748`) a fact can hold (a gate) or fail (the seam `W1ChildExpansionTests.cs:625-640` uses). "Keys outside Files" is the host's `Above` button. The reader's selection is always a real container focus, as the probe's C did, never a write of `SelectedNode`; each fact selects and lands before it asks the Reveal (M4).
- **The shown shell** (a new `T/RevealInFilesTests.cs`, with the probe's setup: a real sidebar attached through the lifecycle's setter, opens forwarded as the lifecycle forwards them, a permanent tab with the keys in its editor): every fact where the tab switch matters. The `Host` never switches tabs, so it cannot see B1.

Each fact asserts both halves (`SelectedNode`, the node's and its container's `IsSelected`, `Tree.SelectedItem`), the focus-change log, the opened paths and the announcements. "One change" means exactly one entry in the log, to the row; on the shown shell it also means no `NoteHeaderView` element in the log.

| # | Fact | Pins | Red on `main` by (and on a wrong implementation) |
|---|---|---|---|
| H1 | `ARevealIntoAnUnlistedFolderSeatsWhenTheFolderLists` | asynchronous load, keys on `Above`: after the folder's load alone, `docs/n.md` on both halves, its container keyboard-focused, one change, opened `[docs/n.md]` with no editor focus, one "Selected: n.md" | A1 |
| H2 | `ARevealIntoAnUnlistedFolderSeatsWhenItListsSynchronously` | the same with no tree context | A3 (the keys) |
| H3 | `ARevealTwoUnlistedFoldersDownSeats` (both loads) | `deep/mid/n2.md` seated after two loads, both folders expanded | B1, B2 |
| H4 | `ARevealIntoAnUnlistedFolderSeatsUnderDateGroups` | H1 with Group by date on: the note under `docs`'s "Today" header | G1 (and v1's design: its absent end fired at the load) |
| H5 | `ARevealIntoAListedCollapsedFolderSeatsAtTheRequest` | `docs` listed, then collapsed: seated at the request, one change | the keys (main seats through `Flatten`; v1's design: never) |
| H6 | `ARevealUnderAListedCollapsedFolderSeatsAfterOneLoad` | `deep` listed and collapsed, `deep/mid` unlisted: seated after one load | B1's shape (never) |
| H7 | `TheReadersOwnSelectionDropsAWaitingReveal` | held load; the reader focuses `a.md`'s row; released; a whole-tree publication: `a.md` on both halves, one change (the reader's), opened `[a.md]`, only "Selected: a.md" | C |
| H8 | `ARowlessGestureDropsAnOlderWaitingReveal` (a theory: New Canvas, New Note with a caveat, Duplicate with a caveat, the graph's `NoteLanded`, the canvas's `NoteLanded`, an explicit open by Enter on a row) | `a.md` selected and landed first; held load; the gesture; released; settled: `docs/n.md` never selected on either half, never opened, never said, the keys never on its row | D1 to D6; the Enter arm by reading (`RequestOpen`'s explicit arm drops nothing today) |
| H9 | `ARevealAskedWhileAMutationPublishesWins` (a theory: duplicate and rename, a listed and an unlisted target) | the Reveal in the mutation's own turn: the revealed row on both halves at the end, the mutation's row not selected, one change, opened once, said once, no selection change after the Reveal's seat | E1 to E4 |
| H10 | `TheReadersOwnSelectionWinsOverAPendingMutationsRow` (a theory: rename, duplicate) | the reader's row stays selected with the keys, one change | E6, E7 |
| H11 | `ACollapseEndsAWaitingReveal` | held load; `docs` collapsed, then expanded by hand; a whole-tree publication: nothing seated | K |
| H12 | `ACancelThatListsNothingEndsAWaitingReveal` | held load; `CancelChildExpansions()` as the refused close calls it; released; a later `Refresh`: nothing selected, opened or said, no focus change | read (M1): main's later `Refresh` relists the expanded folder and seats, as F shows |
| H13 | `ARealLoadFailureEndsAWaitingReveal` | the worker fails `docs`'s load; a later `Refresh`: nothing seated | read: main's `Refresh` relists the failed expanded folder and seats |
| H14 | `ARevealOfAMissingNoteEndsWhenItsFolderLists` | the folder lists without the note; the note is written and a rescan publishes: nothing seated or opened | M |
| H15 | `ARevealOfANoteAPendingRefreshWillListSeatsAtIt` (a guard) | `NoteLanded("g.md")`, then a Reveal of `g.md` in its turn: seated at that publication | green on main; red on an absent end with no pending-refresh guard (M2) |
| H16 | `ARevealBeforeTheFirstPublicationSeatsAtIt` (a guard) | a Reveal asked before the constructor's refresh publishes: seated at it | green on main; red on an absent end with no published-once guard (M2) |
| H17 | `AWholeTreeRefreshInTheRevealsTurnSeatsIt` | F's shape: seated at the publication, keys on the row, one change | F (the keys) |
| H18 | `ARevealedRowKeepsItsElementAndTheKeysThroughARescan` | the AGENTS.md republish rule: after H1's seat, a rescan keeps the row's peer and container, the keys, and says and opens nothing | its premise (no seat at the load) |
| H19 | `ASecondRevealReplacesAWaitingOne` | `docs/n.md` held, then a Reveal of listed `b.md`; released: `b.md` seated with one change, `docs/n.md` never | the keys (main's second Reveal seats without them); red on a slot that keeps the first |
| H20 | `ATrashDropsARevealAskedBeforeItsGesture` (a guard) | held load released inside `TrashStagedForTesting`: `docs/n.md` never selected, opened or said | green on main; red on folder-load seating without M5's gesture drop |
| S1 | `ARevealOfAListedNoteFromAnEditorLandsOnItsRowOnce` | L1: one change, to `b.md`'s row, no header stop, both halves, opened once, said once | L1 main (the header); L1 land after (two changes) |
| S2 | `AGraphTabsRevealLandsOnItsRowOnce` | L2, the same asserts | L2 main; L2 land after |
| S3 | `ARevealIntoAnUnlistedFolderFromAnEditorLandsOnItsRowOnce` | A1 on the shown shell, after the folder's load | A1; land after (L1's mechanism) |
| S4 | `AFolderSegmentRevealsAnUnlistedFolderOnItsRow` | Invoke `mid` on `deep/mid/n2.md`'s header: `deep/mid` on both halves after `deep` lists, one change, "Selected: mid, folder" once, nothing opened | H |
| S5 | `AFolderSegmentOfAFolderWithAFolderNoteLandsOnItsRowOnce` | L3: one change, to `fn/sub`'s row, no header stop, `fn/sub/sub.md` opened once | L3 main; L3 land after |
| S6 | `ARevealOfANoteInACollapsedDateGroupLandsOnItsRow` | G2: Group by date, "Today" collapsed, keys in an editor: "Today" expanded, one change, to `a.md`'s row, selected (Call 14's recommendation) | G2 main (the header); G2 land first without the expansion (the keys on `deep`) |
| S7 | `TheTemplateCreateDropsAnOlderWaitingReveal` | the lifecycle's `Workspace_TemplateNoteWritten` subscribed by reflection, as `ShownShell.RelayFocusBoundaries` does (`ShownShell.cs:176-185`), and `TemplateNoteWritten` raised: `docs/n.md` never seated | D4 |
| S8 | `ARevealNeverLandsTheKeysInTheFilterField` (a guard) | a filter active, a Reveal of a listed note: the keys never in `SidebarFilterTextBox`, and Call 13's chosen behaviour | green on main (the keys do not move); red on a land-first whose fallback reaches `LandOnSidebarTree` |

WB-6's facts change (M4, M5): `WaitForAReveal` (`Publication.cs:964-976`) holds the folder's load instead of asserting main's wait; `ADuplicateAfterAWaitingRevealSeatsTheCopyAndDropsTheReveal` and `ACreateAfterAWaitingRevealSeatsTheNewRowAndDropsTheReveal` select and land on `a.md` before the Reveal, so no reader intent drops it before their mutation, and keep their assertions; `ARevealAskedDuringATrashSeatsWhenTheTrashPublishes` holds the load until the trash's publication, so it seats at one point only (the publication's `Refresh` cancels the held load and lists the folder itself).

Mutations, each seen red and reverted: the step removed from the asynchronous apply (H1, H3), from the synchronous load (H2), from `ApplyTreeRefresh` (H17); the group descent removed (H4); the loaded-folder continuation removed (H5, H6); the next-ancestor expansion removed (H3); the setter's reader intent removed (H7, H10); each row-less site's intent removed (its row of H8, S7); the Reveal no longer replacing a pending named row (H9's listed rows); the publication seating a pending row regardless of its number (H9, H10); the collapse end removed (H11); the cancel end removed (H12); the failure end removed (H13); the absent end removed (H14); either absent-end guard removed (H15, H16); the trash's gesture drop moved back to its request (H20); land after in place of land first (S1, S2, S3, S5); the group expansion removed (S6); the window's Reveal condition reverted (H1, H2, H5, H17, S1 to S6 on the keys).

**Gate journey (proposed).** `FilesTree_AFolderSegmentRevealsAnUnlistedFolderOnItsRow` in `G/ShellAccessibilityTests.FilesTree.cs`: a vault with `learning/maths/Lecture.md` and `a.md`; Quick Open "Lecture" (the `QuickOpen` helper, as `ShellAccessibilityTests.NoteHeader.cs:155` uses it), so `learning` is collapsed and unlisted; focus the header's `maths` segment and press Enter; within 5 s the focused element is the Files tree's `maths` row, its SelectionItem selected and `learning` expanded; the window scans clean. Red on main: H. It cannot see B1 (`maths` has no folder note, so nothing switches tabs); S1 to S5 carry B1. CB-39 is the only chunk in C14 that edits a gate partial (§6 `:828`). Cost: one journey, about 30 s on the lane.

## Files and overlap

Non-test: `S/FilesSidebarViewModel.SurfaceNotes.cs` (the request, the step, the counter and slot), `S/FilesSidebarViewModel.ChildExpansion.cs` (the two publication points, the failure and cancel ends), `S/FilesSidebarViewModel.TreeOperations.cs` (`ApplyTreeRefresh`'s step, Expand loaded folders, the close's cancel end), `S/FilesSidebarViewModel.FileManagement.cs` (the slot in `RequestSelectionAt`, `RequestInlineRenameAt` and their consumes; Duplicate's caveat arm; `VanishedSelection`'s flag; land first), `S/FilesSidebarViewModel.cs` (the setter's reader intent, the explicit opens, New Canvas and New Note's caveat arm, the trash gestures, the collapse end in `FileTreeNodeViewModel`), `S/FilesSidebarViewModel.CanvasNotes.cs`, `S/VaultLifecycleViewModel.cs` (the template handler, one line; Call 5), `S/MainWindow.xaml.cs` (the restore's condition; Call 1): eight, unchanged by the red team. The refused close's and shutdown's cancels reach the sidebar through methods it already owns (`CancelChildExpansions`, `CancelTreeRefresh`, `BeginSessionShutdownAndCaptureWork`), so `VaultLifecycleViewModel.cs` gains no second line. Docs: contract 40 (below). Test: `T/FilesRegionLandingTests.Reveal.cs` (new), `T/RevealInFilesTests.cs` (new), `T/FilesRegionLandingTests.cs` (the held or failing worker), `T/FilesRegionLandingTests.Publication.cs` (`WaitForAReveal` and three facts), `G/ShellAccessibilityTests.FilesTree.cs`.

- `FilesSidebarViewModel*.cs` (§6 `:835`): CB-39, then CB-40 (C16), CB-41 (C17), CB-18 (C18). CB-40 builds its list-selection provenance on this chunk's intent slot (CD28; reading 08 `:184`): the slot's "reader's own selection" is where #1669's list provenance attaches.
- `MainWindow*.cs` (§6 `:837`): CB-38 holds C14's slot. CB-39 needs one condition in `FileSidebar_TreeSelectionRestored` (`MainWindow.xaml.cs:639-661`), a method CB-38's routes do not name (Call 1).
- `VaultLifecycleViewModel.cs` (§6 `:836`): no C14 chunk is named there; one line (Call 5).
- Contract 40: CB-38 may append its #1694 record in C14 (§6 `:841`); both append dated sections, and the second to merge rebases and keeps both.
- `RevealInFilesTests.cs` and `FilesRegionLandingTests*.cs` have no §6 row.
- No trigger ledger change (no `A11yEvent` construction site added or moved), no parity matrix change (no command, chord or verb), no census-path or Mac file.

## Screen-reader phrases owed

**NVDA spot (the row's), base and head**, the app launched with `-Root` and app data backed up. On head, land first means NVDA hears the row as the keys land (focus, before the selection) and then the selection line; the spot check records exactly what it speaks, including whether the row is read as unselected first.

| Case | Base (measured in the view model and the shell) | Head (expected) |
|---|---|---|
| Quick Open "Lecture"; Shift+Tab to the header's `maths`; Enter (`learning` unlisted) | the keys stay on `maths`; nothing selected, nothing said until a later refresh, then "Selected: maths, folder" with the keys still on the header | the `maths` row read once as the keys land, "Selected: maths, folder" once, no second move |
| The Connections leaf's "Reveal in File Tree" on a note in an unlisted folder | nothing until a later refresh; then the note opens, "Selected: …", and the keys fall to the new tab's header | the note's row read once, "Selected: …" once, the note shows, the keys on the row |
| The graph tab's "Reveal in File Tree" on a listed note | "Selected: …", and the keys fall to the new tab's `Source` radio (L2) | the row read once, "Selected: …" once, the keys on the row |
| The header's `sub` on a folder with a folder note, `fn` unlisted (row 4) | nothing (NVDA base session, 2026-11-27): the Reveal waits, and no refresh came within 5 s | the row read once, "Selected: sub, folder" once, the folder note shows, the keys on the row |
| The same with `fn/sub` already listed (row 4b) | the folder note opens and the keys fall to its tab's first segment (L3) | as row 4 |
| The header's `c` on `a/b/c/Note.md`, `a` and `a/b` unlisted | nothing, ever (B1) | lands on `c` as in the first row |

## Contract records

Contract 40's WB-6 section ends "The wait itself is #1670." (`40_nvda_matrix_remediation_contracts.md:991`). CB-39 appends a dated section after the last one (#1666's, ending at `:1003`), headed "Plan 47 CB-39, #1670", that records: the intents and their one number with its watermark; the trash's drop at its gesture; the folder's load seats and expands the next ancestor through listed and date-grouped levels, and a whole-tree publication is one more listing step; the four ends of a wait; a Reveal lands the keys on its row before it selects, from anywhere outside a modal surface, and expands a collapsed date group holding it (per Call 14). The frozen rows above stay as they are. Contract 35 A-8 already says the Reveal expands the ancestors and focuses the tree; it is not edited, and the PR names it as delivered on Windows.

## #1954 and #1955

- #1954: none. The Mac's Reveal expands every ancestor by path, opens and focuses the tree region at once (`AppState+GraphTable.swift:806-819`), so it has no waiting Reveal to order.
- #1955 lines:
  - a whole-tree refresh cancels every running folder load and leaves "Folder loading was canceled. Collapse and expand to retry." on each until it publishes (F, measured; Call 9);
  - a Reveal that ends unseated says nothing (Call 4);
  - gestures the sidebar does not hear (Quick Open, an editor link, a modal opening) are not intents: a seat after one opens its note over the reader's, says "Selected: …" (under a modal too, where only the landing is withheld) and, outside a modal, takes the keys; the window is a load's length, tens of milliseconds here, longer on a large folder or a network share;
  - the two asynchronous creates (`NoteLanded`, the template handler) take their number at completion, so a Reveal asked while one runs is dropped by the older create;
  - a seat during an inline rename (slow loads only) overwrites the name field (`FilesSidebarViewModel.cs:830`) and takes the keys out of it;
  - with the Files pane hidden during a wait, the seat selects and opens but the keys stay where they are.

## Calls for the lead

1. **The landing touches `MainWindow.xaml.cs`, in CB-38's wave.** From an editor, the graph table or a header segment the keys never reach the tree on main (R0, A1, H, L1 to L3), and the issue's "Done when" and contract 35 A-8 need them there. (a) CB-39 takes one condition in `FileSidebar_TreeSelectionRestored`, with the land-first order in the sidebar, named to CB-38, and the second to merge rebases; (b) CB-39 ships without the landing and a later `MainWindow` slot adds it, leaving the "one focus move" unmet; (c) CB-39 moves to a wave with no `MainWindow` chunk, and C15 and C16 both have one. Recommended: (a), which needs the lead's sign-off on the §6 exception. Cost: two chunks in one wave touch `MainWindow*.cs`, in methods neither shares.
2. **The slot is strict, with a watermark.** A gesture that names no row, made inside an older mutation's pending publication, drops that mutation's named row too, and WB-6's resolver then clears the selection; an intent installs only above the newest number ever taken. Recommended: strict with the watermark. Cost: a selection lost in a window of tens of milliseconds a reader cannot reach by hand.
3. **Which gestures are intents.** Recommended: the six row-less mutations of the issue's comment, every `RequestSelectionAt(null)` restore, a trash at its gesture, and the sidebar's own explicit opens (`RequestOpen` with editor focus: Enter and Ctrl+Enter on a row, the Open buttons and palette rows, shortcuts, recents; and `History`). Not intents: pin and unpin (they re-sort and open nothing), sort, group, the Refresh command, the settings retry, a rescan, the watcher, an import's end. Cost: one line in `RequestOpen`'s explicit arm and `History`; Quick Open and links stay unheard (a #1955 line).
4. **A Reveal that ends unseated says nothing.** A reason would be a new sentence, which core owns (an FFI change). Recommended: silent, with a #1955 line. Cost: a Reveal of a gone note or a failed folder does nothing audible beyond the folder's own failure line.
5. **The template create's line in `VaultLifecycleViewModel.cs`**, which no §6 row gives CB-39: the handler calls one sidebar method (barrier, intent, refresh) in place of its two calls. Recommended: yes, pinned by S7's reflection fact. Cost: one line in a file outside the chunk's rows.
6. **Where the keys wait during the load.** Recommended: where they are, landing first and once at the seat (the issue's "one focus move"), where the Mac moves them to the tree at once; with the wider #1955 line for gestures the sidebar does not hear. Cost: a key pressed during the load goes to the old place, and a document opened by Quick Open during it is replaced by the revealed note.
7. **The reader's selection against a pending mutation's row (E6, E7)** is in scope: the issue's "an older intent never seats after a newer one" covers it. Recommended: yes. Cost: H10.
8. **The issue's synchronous-load claim is wrong for one level** (A3 seats at the request). The synchronous load is the headless fallback no shipped window takes. Recommended: keep H2 and H3's synchronous arm. Cost: two cheap facts of low value.
9. **The cancelled-load row a refresh leaves (F)** could be fixed here as small (`ChildExpansion.cs` is changed already). Recommended: a #1955 line, since it changes cancellation on shutdown paths too. Cost: the row stays for the length of a refresh.
10. **The gate journey** on the header route. Recommended: keep it as the end-to-end check of the route; it cannot catch B1, which rests on S1 to S5. Cost: about 30 s on the lane.
11. **The NVDA spot**, five rows (the graph tab's route added), base and head, recording what land first speaks. Recommended: yes. Cost: about 40 minutes of locked desktop.
12. **Size.** Eight non-test files, six of them partials of one class, unchanged by the red team; the facts grew from 13 to 28 and the test files from four to five. Recommended: M as planned. Cost: a longer fact list to write red first.
13. **A Reveal while a filter or tag scope is active** (M6): the tree is hidden, and the landing's fallback would focus the filter field. (a) Clear the filter and its tag scope, as Clear filter does, then land; (b) land on the same path's filter result row when the results hold it, else seat without landing; (c) seat without landing while a filter is active. Recommended: (a): a Reveal asks to see the row in the tree, and the tree is what the filter hides; S8 also holds that the keys never land in the filter field. Cost: the reader's filter text and tag scope are gone after a Reveal, with whatever Clear filter says today; (c) is the conservative alternative, at the cost of A-8's "focuses the tree" under a filter.
14. **A target inside a collapsed date group** (B2): (a) expand the group holding it, then land first: one change, to the row, selected (G2 measured); (b) land on the group's header, unselected, leaving the row selected and hidden (`ShownRowHolding`, `FileManagement.cs:966-996`; G2 measured one change). Recommended: (a): contract A-8 says the Reveal "expands the ancestors", the Mac expands them, and a Reveal asks to show the row; WB-6 keeps a collapsed group collapsed through a publication, which asks for nothing. Cost: a date group the reader collapsed opens on a Reveal into it.
15. **Which cancels end a wait** (M1). Recommended: every cancel of a load on the path ends it except one whose canceller lists the folder itself: `Refresh`, Expand loaded folders and `LoadChildren`'s reload of the same folder. So a refused close, a close's cancelled refresh, the shutdown and Collapse all end it. Cost: a Reveal whose load a refused close cancelled does nothing, and the reader asks again.

## Red team record

An Opus xhigh red team read v1, the probe and its results, and main's code (no window, no lock, no build). It found 2 blockers, 7 majors and 9 minors, all folded in. Run 3 of the probe measured B1 and B2 under the lock.

- **B1, the landing came after the open.** v1 seated (selecting and opening) and then landed, and the open's tab switch moves the keys to the new tab's header first: two changes on the graph tab's route and on a folder with a folder note. The `Host` never switches tabs, so v1's facts could not see it. Run 3 measured it (L1 to L3: main one change to the header, land after two, land first one, to the row). Changed: Design 4 lands first, then selects; the order lives in the sidebar and the window keeps one condition; facts S1 to S5 on the shown shell assert one change and no header stop, red on main and red on land after; the gate journey's limit is named (Call 10).
- **B2, Group by date.** Every level lists its files under date group headers, so v1's absent end ended every file Reveal at its folder's load, and a target in a collapsed group cannot take the keys (the landing falls to the first root row). Run 3 measured both (G1; G2 land first on `deep`). Changed: Design 2's any-depth target test, its descent through a level's group headers and the expansion of a collapsed group holding the target; Call 14; facts H4 and S6.
- **M1, a cancel with nothing listing after it kept the wait**, so a refresh minutes later seated it. Changed: Design 3's third end, with the cancels that list the folder themselves excepted; Call 15; fact H12.
- **M2, the absent end fired while a refresh was pending** (a `NoteLanded`'s note) and before the first publication. Changed: Design 3's fourth end applies only with no pending refresh and after the first publication; guard facts H15 and H16.
- **M3, a folder listed and then collapsed never seated**, since expanding it starts no load. Changed: Design 2 goes on in the same call through a loaded folder it expands; facts H5 and H6.
- **M4, WB-6's two drop facts became vacuous**, since their `SelectedNode` write after the Reveal counts as the reader's selection under Design 1, and H8's duplicate arm had the same trap. Changed: they select and land before the Reveal; every reader selection in the facts is a real container focus.
- **M5, the trash dropped an older Reveal only at its request**, so with folder loads seating, a Reveal asked before the trash's gesture seated during its work and stayed. Changed: Design 1 installs the trash's intent at its gesture, and its later request installs nothing unless still the newest; guard fact H20; `ARevealAskedDuringATrashSeatsWhenTheTrashPublishes` holds its load so it seats at one point.
- **M6, a filter hides the tree**, and the landing's fallback focuses the filter field. Changed: Design 4's fallback list, Call 13, guard fact S8.
- **M7, three behaviours had no fact.** Changed: H13 (a real failure, through the worker seam), H19 (two Reveals in a row), S7 (the template handler's line, through the lifecycle's own handler subscribed by reflection).
- **Minors.** (1) The sidebar's own explicit opens become intents (Design 1, Call 3), and the #1955 line for unheard gestures widens from the keys to the open and the sentence. (2) The asynchronous creates' numbers at completion are said, with a #1955 line. (3) Citations corrected: `LandingTree.cs:81` lands the keys and selects nothing, the first-row selection is the base `TreeView.OnItemsChanged` and WB-6's deselect guards only the reconcile's in-place removals; the cancel list gained the shutdown (`FilesSidebarViewModel.SessionWork.cs:51-54`); Design 5 says `SelectOnBothHalves` gains a flag; the contract section goes after `:1003`. (4) "Completely listed" is `HasLoadedChildren`, and an expanded `Unloaded` folder gets `LoadChildren` (Design 2). (5) The collapse end counts only an attached node (Design 3). (6) A seat during an inline rename overwrites the name field and takes the keys: a #1955 line. (7) The slot has a watermark (Design 1, Call 2). (8) "From outside the tree" is scoped to the places the probe parked the keys (Step 0, "What main does", "Not measured"). (9) A Files pane hidden during a wait is named (Design 4, #1955).
- **The red team's call amendments**, taken: Call 1 (land first in the sidebar; the §6 exception needs the lead), Call 2 (the watermark), Call 3 (the explicit opens; pin decided), Call 5 (pinned by S7), Call 6 (the wider #1955 line), Call 10 (the journey cannot catch B1), Call 11 (the graph tab's row; what land first speaks), Call 12 (the counts). New Calls 13 to 15.

## Rulings (2026-11-27)

The owner answered two calls on 2026-11-27:
- **Call 13**, verbatim: "Clear the filter, land (Recommended)". A Reveal clears the filter text and its scope, then lands. If clearing speaks anything today (a count, or a "filter cleared" line), what NVDA hears on a Reveal under a filter is measured and brought at READY as an owner's-eye item. No new sentence is added.
- **Call 4**, verbatim: "Silent now, file an issue (Recommended)". CB-39 adds no sentence. One issue is filed for a core sentence when a Reveal cannot seat (an FFI change), and it names the refused-close case (Call 15). This is not a #1955 line.

The lead's rulings:
- **Call 1:** (a), signed off. One condition in `MainWindow.xaml.cs`, in `FileSidebar_TreeSelectionRestored` only. CB-38 stays out of that method. Whoever merges second merges main in. The lead records the §6 exception.
- **Calls 2, 3, 5, 6, 7, 8, 9, 10, 11 and 12:** as recommended.
  - Call 3 carries the #1955 line for Quick Open and links.
  - Call 5's one line in `VaultLifecycleViewModel.cs` is pinned by fact S7; the lead records the §6 row.
  - Call 6 carries its #1955 line, and the Quick Open replacement is named under owner's-eye at READY.
  - Call 9 is a #1955 line.
  - Call 10 keeps the gate journey on the header route.
  - Call 11: five NVDA rows, base and head.
  - Call 12: M.
- **Call 14:** expand the group, then land. An owner's-eye item at READY: a group the reader collapsed opens on a Reveal into it.
- **Call 15:** as recommended. The refused-close case is an owner's-eye item and falls under the Call 4 issue.
- **Not measured:** the list goes under not delivered, unless a fact or the NVDA rows cover an item. H13 through the worker seam covers the real load failure.

- Call 4's issue is filed as #2084 (enhancement, a11y, rust, windows). It names the refused-close case.

## Rulings (2026-11-28)

In order:
1. **The first merge judge's HOLD on 33a592f7.** The lead reversed Call 6. A late seat takes no keys once the reader has moved: with the keys moved it selects silently (ruling (a)), and an open from elsewhere ends the wait.
2. **The class rule.** Every place that can move the keys or the selection after a wait either stands down when a newer intent has been taken or cannot act after one. The deferred-work table below is that sweep. W7 (an open's queued editor landing) and W4 (Move To's focus return) were fixed under it, and an independent Opus xhigh red team tried the sites.
3. **The owner, on Codex round 12's finding 1,** verbatim: "Record it, stop the loop (Recommended)". The Codex loop ends at round 12. The narrow window's Find race is on #1955 (issuecomment of 2026-11-28, 14:58 UTC).
4. **W4's confirm ordering** is kept as written. No fact tells it apart, because WPF's focus scope already returns the keys when the sheet collapses. The mutation that does not bite is named under not delivered.
5. **Filed outside CB-39:** #2092 (close restores), #2093 (the Files boundary's modal check), #2094 (the dirty-tab gate's gap, which needs `WorkspaceViewModel.cs`), #2095 (a right-pane landing flake).
6. **The second merge judge on 5a47db61:** MERGE (0 blockers, 0 majors, 3 minors, 5 nits).
   - The minors are defects in this PR's own feature, and go on the branch, each red first with a mutation.
   - Nit 1 is taken. Nits 2 and 3 are dated contract wording. Nits 4 and 5 are noted only.
   - There is no new Codex loop. An Opus xhigh red team reads the delta before the push. A new NVDA pass is owed only if a spoken line or its order changes.
7. **Minor 1.** The place is the region plus the item in it that held the keys. For the editor's text area, a caret offset change or any text change since the gesture counts as moved.
8. **Minor 2.** The lead reversed the earlier "or on the Files tree" clause. Keys that came into the tree after the gesture answer End. The contract's sentence is corrected with a dated line.
9. **Minor 3: (a), both arms, on this branch.** The intent order is this PR's own feature, and the pass-through is mechanical.
   - The lead records a §6 exception for `FileManagement/SurfaceNoteCreation.cs`, `WorkspaceViewModel.GraphCreate.cs`, `Canvas/CanvasNoteCreation.cs` and `Canvas/CanvasDocumentViewModel.cs`, plus the test fakes.
   - Conditions:
     - the number is taken only on the UI thread at the gesture, and only read on the worker;
     - `NoteLanded` compares it and never takes one;
     - a create whose number is no longer the newest lands its note on disk and in the tree, takes no selection, opens nothing and says nothing beyond its own path's lines.
   - One failing fact per arm.
   - Accepted with one fact of its own: a canvas convert the funnel refuses has taken its number, so it ends an older waiting Reveal, as a trash that fails does.
10. **CB-38b's worktree** (Principal Q) touched neither canvas file on 2026-11-28. It had no commits, and its one untracked probe reads `CanvasSurfaceView` only.
11. **Round 19's departure, accepted.**
    - The gesture keeps a weak reference to the element that held the keys. The held item is compared only while that element is in the window and, for a row, holds the same item; otherwise the region decides. The Files tree step does not compare the tab. "Not kept" names the fallback.
    - The changed fact `ALateRevealWithTheKeysOnAnotherFilesRowEndsUnseated` is accepted; it is rule 2.
12. **The canvas reconciliation table.** `python -I scripts/canvas_reconciliation.py --check` passes with contract 34's table as it is, so the document stays.
13. **One cheap gap closed.** A fact moves the keys from one Files row to another after a gesture on a Files row, with a mutation that makes every Files row's item one constant. The fact is a guard; the red team's second read found it guards the tree step's compare, not the path arm itself.
14. **The items held for the lead** stay as recorded on #1955 and in the PR body, with no new work: the W4 confirm exemption, and Codex round 12's finding 1.
15. **The red team's read of round 19 (f491d6d6).**
    - Its minor 1, the narrow window's handoff comparing the element and not the item, is taken in `MainWindow.xaml.cs` only, with the typing fact, the caret-only fact and a mutation.
    - Its minor 2, the region deciding when the holder was discarded or recycled by the reader's own scrolling or rebuilt by the header, is (b): recorded. The Not-kept line is widened, and #1955 has the sequences, the reason plain value comparison fails, and the shape of the real fix (issuecomment-7244315817). It counts as deferred.
    - Its nits 1 to 3 are taken (a hidden holder, the catch ends the wait, three facts). Nit 4 is noted only.
    - This is the last round of findings on the branch short of a blocker or major.
16. **The red team's second read (f491d6d6..0a6f0c4f),** 0/0/1/3. All four are recorded, not fixed, under rule 15:
    - the reader's collapse hides the holder, and the region decides;
    - the catch can end a newer Reveal asked inside the throwing seat's open;
    - the Files-row guard's scope;
    - the contract's two fallback sentences, made consistent in c41c9934.
17. **The delta judge on 5a47db61..c41c9934:** MERGE (0 blockers, 0 majors, 1 minor, 2 nits).
    - Merged as ca5e04f3, pinned to c41c9934. #1670 is closed.
    - The close-out comment on #1955 (issuecomment-7247345922) records the collapse case, the catch's newer-Reveal case, and its nit 1: the contract's line on a throwing step reads broader than the code. The lead's next docs change corrects that line.

## §6 exception files

The chunk's own rows were the Files sidebar's partials and contract 40. The lead recorded these exceptions:

| File | What CB-39 changes there | Recorded |
|---|---|---|
| `MainWindow.xaml.cs` | `FileSidebar_TreeSelectionRestored`: the Reveal's landing, the gesture's place and its item, the handoff capture, the late seat's answer, and the restore's queued fallback. `ArmSidebarRename`: a create's queued rename focus gives way to a newer intent and to a modal. The open's queued editor landing (about `:1005`) gives way to a newer seat that landed. | Call 1 (2026-11-27), widened by the rulings on rounds 9 and 19 |
| `MainWindow.MoveTo.cs` | Move To's focus return gives way to a newer intent; a confirm takes its successor's number before the sheet closes | the lead, round 9 |
| `VaultLifecycleViewModel.cs` | the template handler's create takes its intent through the sidebar; `Workspace_FileOpened` ends a waiting Reveal | Call 5 (2026-11-27), and the open-from-elsewhere ruling |
| `FileManagement/SurfaceNoteCreation.cs`, `Canvas/CanvasNoteCreation.cs` | `TakeCreateIntent()`, and `NoteLanded` carries the number | minor 3, (a) |
| `WorkspaceViewModel.GraphCreate.cs` | takes the number at the gesture; opens the note only while the landing is the newest intent | minor 3, (a) |
| `Canvas/CanvasDocumentViewModel.cs` | Convert to Note takes the number after its own checks, before the funnel | minor 3, (a) |
| `HostLog.cs` | one diagnostic event, `SidebarRevealSeatFailed` (nit 1) | within the lead's limit of three files beyond the set |
| `docs/plans/38_notification_dispatcher_contracts.md` | the generated trigger ledger, regenerated when two constructions moved into `SaySelectionAndOpen` | generated |

## What delivery changed

Against this spec as first written:
- **Files.** The plan was eight non-test files. The merge has 14:
  - the eight;
  - `MainWindow.MoveTo.cs`;
  - the two note-creator seams and their two gestures;
  - `HostLog.cs`.
  It also has contract 38's generated ledger beside contract 40, and the test files the plan named plus the five whose note-creator fakes changed and `ShownShell.cs`.
- **The late seat.** Call 6's "where they are, landing first at the seat" became a three-way answer from the window: land, select silently, or end.
  - A late seat lands only while the keys are on the item the gesture left them on, in the same region and on the same tab, or are stranded. Otherwise it selects silently.
  - It ends under a modal, in the Files pane's fields and buttons, under an active filter where it would be silent, and when the keys came into the Files tree since the gesture.
  - The narrow window's handoff is recorded by a one-shot Background capture and compared by its item too.
- **More intents.** F2 and a create's rename hand-off, opening Move To, a Files filter change (which keeps a rename's or move's named row), and an open from elsewhere all became intents.
- **The async creates** take their number at their gesture (minor 3), not at completion as the spec's #1955 line said.
- **Queued work.** The restore's fallback, the rename focus, the open's editor landing and Move To's focus return capture the newest intent and stand down.
- **The seat's speech.** A re-Reveal of a silently seated row opens it and says "Selected: …" once (`SaySelectionAndOpen`).
- **Throws.** A throw in the folder load publication's step is caught, logged, keeps the folder listed and ends the waiting Reveal.
- **#1955.** Instead of the spec's six lines, #1955 carries:
  - the narrow window's Find race;
  - the whole-tree refresh's cancelled-load rows;
  - the surface outside the place list;
  - the region fallback (rebuilt, rebound, recycled, discarded or hidden, with the reader's scrolling and collapse);
  - the catch's newer-Reveal case;
  - the throwing step's reach.
  The spec's lines on unheard gestures, an inline rename and a hidden Files pane were closed by the late-seat rules. Its line on the async creates was fixed in round 19.
- **NVDA.** Rows 1 to 5 were run on base and on three heads, the last 5a47db61. The slow-load rows could not be produced by hand and are covered by facts. Round 19 changed no wording. Its four slow-path outcome changes are covered by facts, with no new NVDA row.
- **Count:** found 16, fixed here 3, deferred 5, filed 8.
- **Reviews.** Codex ran rounds 1 to 12 and was stopped by the owner. There were two merge judges (HOLD, then MERGE twice) and Opus xhigh red teams on the spec, the diff, each hold's delta, the queued-work table and round 19, twice.

## Deferred work (final, at 23d912e3; the code is unchanged through c41c9934 and the merge ca5e04f3)

# CB-39: deferred work that can move the keys or the selection

Plan 47 CB-39 (#1670), PR #2090. Head 23d912e3. Line numbers are 23d912e3's; since f491d6d6 only `MainWindow.xaml.cs` and `FilesSidebarViewModel.ChildExpansion.cs` changed among the product files (round 19i), so every other file's lines are as at f491d6d6. Round 19 (the second merge judge's batch) and round 19i (the red team's read of round 19, with the lead's rulings) changed:
- `MainWindow.xaml.cs` from `:642` to `:860` (the gesture's record, `HeldIn`, `SamePlace` and `AnswerLateReveal`); lines after it moved by 67 from 5a47db61;
- `FilesSidebarViewModel.SurfaceNotes.cs` from `:201` (`TakeCreateIntent` and `NoteLanded`); lines after `:219` moved by 10;
- `FilesSidebarViewModel.ChildExpansion.cs` from `:347` to `:364` (nit 1's try, which since round 19i also ends the Reveal); lines after it moved by 14;
- the async creates (I3): `FilesSidebarViewModel.CanvasNotes.cs`, `WorkspaceViewModel.GraphCreate.cs`, `Canvas/CanvasDocumentViewModel.cs`, `FileManagement/SurfaceNoteCreation.cs`, `Canvas/CanvasNoteCreation.cs`;
- `HostLog.cs` (one event, `SidebarRevealSeatFailed`).

`FilesSidebarViewModel.cs`, `FileManagement.cs`, `TreeOperations.cs`, `MainWindow.MoveTo.cs` and the other files are as at 5264f11c.

Scope:
- the Files sidebar (`FilesSidebarViewModel*.cs`);
- the window's code that handles the sidebar's events (`MainWindow*.cs`): the Reveal landing and the late seat's answer, the restores and their fallback, `ArmSidebarRename`, the Move-To restore, and the editor landing an open queues;
- the shared landing helpers those paths call;
- since round 19, the graph's and the canvas's create landings, which take the sidebar's intent (I3).

A site is listed when it queues work for later that can move keyboard focus or change the tree's selection: `Dispatcher.BeginInvoke` or `InvokeAsync` at any priority, a continuation after `await`, `ContinueWith`, a `SynchronizationContext.Post`, or a timer.

Two counters:
- "The intent" is the sidebar's newest intent number (`FilesSidebarViewModel.NewestIntent`, `SurfaceNotes.cs:51`).
  - The one slot (`InstallIntent`, `SurfaceNotes.cs:118`) holds a waiting Reveal, a mutation's named row or a create's rename arm.
  - Installing any intent drops the other two.
  - Installing also retires an older mutation's pending focus restore.
- "The landing" is the number of seats that landed the keys (`NewestLanding`, `SurfaceNotes.cs:92`, advanced at `:494`). Only W7 reads it (round 16, the red team's item 7).

"Independently checked" marks a row the round-15 red team (Opus, xhigh) held without a finding.

## Sites that act on the tree's selection or the keys after a wait

### S1. Tree refresh publication

- **Where:** `FilesSidebarViewModel.TreeOperations.cs:455`, posted on the tree's UI context; it runs `ApplyTreeRefresh` at `:462` (the synchronous path is `:301`). Normal dispatcher priority (the UI context's post).
- **Moves or selects:** nothing itself. Its four steps follow, as S1a to S1d.

### S1a. The create's rename arm

- **Where:** `ConsumePendingRenameArm`, called at `TreeOperations.cs:692`, defined at `FileManagement.cs:1100`.
- **Moves or selects:** selects the created row and raises `InlineRenameRequested` (`FileManagement.cs:1121`, which goes to W2). When the row did not materialize, it raises `TreeSelectionRestored` instead (`:1116`, which goes to W1).
- **When:** inside S1.
- **Guard:**
  - The arm lives in the one slot. Any newer intent drops it (`InstallIntent`), an open from elsewhere among them since round 16 (I2).
  - So does a filter change (`FilterChanged`, `SurfaceNotes.cs:153`).
  - F2 or the hand-off itself drops it (`RenameArmed`, `SurfaceNotes.cs:169`, taking the slot).
- **Facts:** `F2AfterAHeldCreateRenamesTheReadersRow`; `AFilterKeystrokeDuringACreatesPublicationDropsItsRenameArm`; `AnOpenFromElsewhereDropsACreatesRenameArm` (I2).
- **Mutation:** `slot-keeps-rename-arm` (InstallIntent keeps an older arm): bites, 1 red of 172 (`F2AfterAHeldCreateRenamesTheReadersRow`), round 13.

### S1b. The mutation's named row and its focus restore

- **Where:** `ConsumePendingSelection`, called at `TreeOperations.cs:693`, defined at `FileManagement.cs:733`.
- **Moves or selects:** selects the named row silently, sets its Successor landing, and raises `TreeSelectionRestored` (`FileManagement.cs:756`, which goes to W3 or W1).
- **When:** inside S1.
- **Guard, three parts:**
  - The named row lives in the slot, so any newer intent drops it (`InstallIntent`).
  - The restore flag is retired by any newer intent (`InstallIntent`).
  - A stale request installs nothing and arms nothing (`RequestSelectionAt`, `FileManagement.cs:716`: its gesture's number is checked against the watermark first).
- **Facts:**
  - Named row: `ATrashAfterTheReadersSelectionNeverSeatsAnOlderRenamesRow`; `TheReadersOwnSelectionWinsOverAPendingMutationsRow`; `F2AfterAHeldDuplicateRenamesTheReadersRow`.
  - Retirement: `AnEndedRevealLeavesAHeldDuplicatesRestoreRetired`; `ALateRevealAfterAHeldDuplicateAndClearedKeysStaysSilent`.
  - Stale request: `AStaleTrashRequestUnderAnEndedRevealLandsNothing`; `AStaleTrashRequestLeavesOnlyTheNewerRevealsOutcome`.
- **Mutations (round 13):**
  - `slot-keeps-named-row`: bites, 1 red (`ATrashAfterTheReadersSelectionNeverSeatsAnOlderRenamesRow`).
  - `install-keeps-restore`: bites, 1 red (`AnEndedRevealLeavesAHeldDuplicatesRestoreRetired`).
  - `stale-request-arms`: bites, 1 red (`AStaleTrashRequestUnderAnEndedRevealLandsNothing`).

### S1c. The waiting Reveal's step and its seat

- **Where:** `AdvanceWaitingReveal`, called at `TreeOperations.cs:698`.
- **Moves or selects:** seats the Reveal (`SeatReveal`, `SurfaceNotes.cs:467`): it lands, selects silently, or ends, as the window answers (A1).
- **When:** inside S1.
- **Guard:** the Reveal is the slot, so any newer intent ends it. A seat that selects takes an intent of its own (`:483`); a seat that lands also counts a landing (`:494`).
- **Facts:** `ARowlessGestureDropsAnOlderWaitingReveal` (8 gestures); `TheReadersOwnSelectionDropsAWaitingReveal`; `ATrashDropsARevealAskedBeforeItsGesture`; `TheTemplateCreateDropsAnOlderWaitingReveal`; and the others under the mutation.
- **Mutation:** `slot-keeps-reveal` (round 13): bites, 14 red: RevealInFilesTests.F2InTheRevealsPublicationPassEndsTheReveal; RevealInFilesTests.TheTemplateCreateDropsAnOlderWaitingReveal; FilesRegionLandingTests.ACreateAfterAWaitingRevealSeatsTheNewRowAndDropsTheReveal; FilesRegionLandingTests.ADuplicateAfterAWaitingRevealSeatsTheCopyAndDropsTheReveal; FilesRegionLandingTests.ARowlessGestureDropsAnOlderWaitingReveal (CanvasNoteLanded, GraphNoteLanded, ShortcutOpen, NewCanvas, HistoryBack, NewNoteWithACaveat, EnterOnARow, DuplicateWithACaveat); FilesRegionLandingTests.ATrashDropsARevealAskedBeforeItsGesture; FilesRegionLandingTests.TheReadersOwnSelectionDropsAWaitingReveal.

### S1e. A landing seat on a row a silent seat selected

- **Where:** `SeatReveal`'s landing (`SurfaceNotes.cs:514-524`); the claim is set by the silent seat (`:488`) and held in `_silentSeat` (`:100`). Round 18, Codex round 11.
- **The defect:** a silent seat selects its row through `SelectSilently`, which opens nothing and says nothing. A later Reveal of the same note lands the keys, but its `SelectOnBothHalves` finds the row selected already. The setter returns at once, so the note never opened and no "Selected:" was said.
- **What I chose:** a claim the silent seat records (the row's path, and the note its selection opens: none for a folder without a folder note). It is ended by:
  - any new selection (the setter, `FilesSidebarViewModel.cs:821`);
  - an open of that note from anywhere (`NoteOpenedInTheWorkspace(path)`, `SurfaceNotes.cs:414-417`, which sees the sidebar's own opens and the workspace's).
- **Why not every open:** an open of another note leaves the silently selected row's note unopened. A Reveal of the row then still owes the reader its open and its line.
- **The landing:** a seat that lands on that very node, still selected and still claimed, runs the selection's own effects once (`SaySelectionAndOpen`, `FilesSidebarViewModel.cs:858`, the setter's tail moved into a method the setter also calls). The claim is held by path, because a publication re-seats the selection with a new node of the same path. The landing compares the node itself, because the setter already runs everything for a different node.
- **Facts:**
  - `ARevealOfASilentlySeatedRowOpensItAndSaysItOnce`: one move to the row, docs/n.md opened once, "Selected: n.md" once. Red on 45312525: nothing opened and nothing was said.
  - `ARevealOfARowWhoseSelectionHadItsSaySaysNothingAgain`, each case one move, no open, no line (green on 45312525 as on the fix):
    - `the reader selected it`: row 4b's case.
    - `its note opened since`: a workspace open of docs/n.md after the silent seat.
    - `the selection came back to it`: a silent seat on the folder deep/mid, then the reader selects deep and deep/mid.
- **Contract 38:** the move put the `RowSelected` and `TreeFolderSelected` constructions in `SaySelectionAndOpen`. The generated trigger ledger was regenerated with `python scripts/a11y_trigger_ledger.py --write` (5a47db61), and `--check` reports "A11y ledger current: 243 top-level keys." The round 18 census run had failed on `A11yTriggerParityCensus.EveryBindingKeyAndEveryConstructionIsCoveredInBothDirections` before it (Codex round 12, finding 2).
- **Mutations:**
  - `silent-flag-ignored`: bites, 1 red of 191 (`ARevealOfASilentlySeatedRowOpensItAndSaysItOnce`).
  - `selected-row-always-reopens` (the claim not checked): bites, 3 red of 191 (all three guard cases).
  - `open-keeps-silent-flag`: bites, 1 red of 191 (`its note opened since`).
  - `selection-keeps-silent-flag`: bites, 1 red of 191 (`the selection came back to it`).

### S1d. The selection reconcile (independently checked)

- **Where:** `ReconcileSelectionAfterPublication`, called at `TreeOperations.cs:699`, defined at `FileManagement.cs:786`.
- **Moves or selects:** re-seats the current selection by its key. When the row holding the keys was removed, it lands them on the nearest survivor (`FileManagement.cs:846`, which goes to W3 or W1).
- **When:** inside S1.
- **No guard needed:** it acts only on the selection and the keys as they stand at the publication. It never acts on an older intent's target.
- **Facts:** WB-6's publication and rescan facts (`FilesRegionLandingTests`), unchanged here.
- **Mutation:** none (no guard).

### S2. A folder's own load publication

- **Where:** `FilesSidebarViewModel.ChildExpansion.cs:320`, posted on the tree's UI context; it runs `AdvanceWaitingReveal` at `:358`. Normal priority.
- **Moves or selects:** the waiting Reveal's step: seat, next folder or end.
- **Guard:** the slot, as in S1c.
- **A step that throws (round 19, the second merge judge's nit 1; round 19i, the red team's nit 2):** the step runs in a local try (`:356-364`). Its catch writes `HostDiagnosticEvent.SidebarRevealSeatFailed` (a new value in `HostLog.cs`, the one file this needs beyond the PR's own) and, since round 19i, ends the waiting Reveal (`EndWaitingReveal()`, `:363`).
  - Before round 19, the throw reached the post's outer catch: the load's task faulted, `SidebarChildExpansionFailed` was logged, and `ReportChildExpansionFailureAsync` put the folder in its failure state and said the folder's failure line, though its rows had already been published.
  - Round 19's catch left the Reveal waiting. A throw inside the seat had already ended it (`SeatReveal` clears the waiting path first), but a throw in the walk before the seat did not: the walk opens the next folder (`folder.IsExpanded = true`), and a handler that throws there stops the load from starting (the setter raises its change before it calls `LoadChildren`). The Reveal then waited with no load in flight, and the next whole-tree refresh, which restores every open folder, listed its row and seated it.
- **Facts:** as in S1c, plus `ARevealIntoAnUnlistedFolderSeatsWhenTheFolderLists` and `ASeatThatThrowsLeavesItsFolderListed`, a theory since round 19i:
  - `(the seat)`: a `TreeSelectionRestored` handler the test installs throws inside the seat's question. The folder stays `Loaded` with docs/n.md listed, and no "Could not load" line is said. Red on 5a47db61: the folder's load state was `Failed`.
  - `(the next folder)`: a Reveal of deep/mid/n2.md; when deep lists, a handler on deep/mid's row throws as the walk opens it. deep stays `Loaded` with deep/mid listed, no failure line; then a whole-tree refresh (`Refresh()`) lists deep/mid/n2.md, and the keys stay on a.md and the Reveal never seats. Red on e70ec163 (52933e20's product code): the keys went to deep/mid/n2.md's row.
  - Both cases end with the same refresh and the same assertions.
- **Mutations:** `slot-keeps-reveal`; `seat-throw-not-caught` (the catch skipped): bites, 1 red of 201 (`ASeatThatThrowsLeavesItsFolderListed`), round 19; round 19i: bites, 2 red of 210 (both cases). `seat-throw-keeps-wait` (round 19i: the catch does not end the Reveal): bites, 1 red of 210 (`(the next folder)`).

### S3. Expand loaded folders

- **Where:** `FilesSidebarViewModel.TreeOperations.cs:877`, `:896`, `:901` and `:939`: continuations on the UI context, after awaits and `Task.Yield`.
- **Moves or selects:** each listed level runs `AdvanceWaitingReveal(mayExpand: false)` (`:938`), and the run's end runs `AdvanceWaitingReveal()` (`:971`).
- **Guard:** the slot, as in S1c.
- **Facts:** `ExpandLoadedFoldersKeepsAndSeatsAWaitingReveal`; `AnUnrelatedFailingExpansionThatCancelsExpandLoadedLeavesTheRevealItsOwnWalk`.
- **Mutation:** `slot-keeps-reveal`.

### S4. The trash's request at the end of its work

- **Where:** `FilesSidebarViewModel.cs:2135` (single trash) and `:2558` (batch trash), continuations after `await` (`:2099`, `:2113`, `:2518`, `:2531`).
- **Moves or selects:** `RequestSelectionAt(null, trashIntent)` arms the focus restore for the trash's publication.
- **Guard:** the number taken at the gesture (`:2094`, `:2513`). A newer intent taken during the work makes the request stale, and it installs and arms nothing (`FileManagement.cs:716`). Since round 16 an open from elsewhere during the work is such an intent (I2).
- **Facts:** `AStaleTrashRequestUnderAnEndedRevealLandsNothing`; `AStaleTrashRequestLeavesOnlyTheNewerRevealsOutcome`; `ARevealAskedDuringATrashSeatsWhenTheTrashPublishes`.
- **Mutation:** `stale-request-arms`.

### A1. The late seat's answer

- **Where:** `MainWindow.xaml.cs:805`, `AnswerLateReveal`, called synchronously from the seat's question (`FileSidebar_TreeSelectionRestored`, `:676-682`; asked by `SurfaceNotes.cs:565`). The gesture's record is made at `:642-673`.
- **The gesture's place (round 19, the second merge judge's minor 1):** `RevealPlaceOf` (`:726`) records three things:
  - the region holding the keys: the editor's text area, a note header, a table, a tree or a list (else the keys' own element);
  - what holds the keys in that region (`HeldIn`, `:737`), as a value a rebuild keeps:
    - a graph row by `GraphTableRow.StableKey`, a Files row by its path, a Connections row by its id, any other row by its data item;
    - a header control by its automation id, name and text;
    - the editor by its document, the document's version and the caret's offset, so any caret move or text change is a move;
  - the active tab.
  Before round 19 the place was the region and the tab. A move to another row of the same list, table or header, or typing in the same editor, still counted as the gesture's place, and the seat landed there.
- **The holder kept (a departure from the judge's shape, needed by three existing facts):**
  - The gesture also records the element that held the keys: a row's container, else the element (a weak reference, `:671-672`).
  - The held item counts only while that holder is still in the window, shown (since round 19i), and, for a row container, still holds the same item (`heldKept`, `:819-825`).
  - When a publication rebuilt the holder away or bound it to another item, or the holder was hidden, the window moved the keys, not the reader, and the region decides as before. Three cases: a Connections leaf republish; a rename's publication that moves the selected row to its new path; and, since round 19i (the red team's nit 1), a note header stop that gave way. The header's `FitStops` (`NoteHeaderView.cs:269-287`) moves the keys off a stop it hides (to the checked switch option, else into the note) and collapses the stop without taking it out of the window, so before round 19i the hidden "…" still held its item and the seat selected silently where it should land.
  - Round 19's first form compared the held item always (and the tab in the tree). Three existing facts went red on it (19ab): `ALateRevealAfterTheLeafRepublishesLandsOnce`, `FilesRegionLandingTests.ARevealAskedWhileAMutationPublishesWinsWithTheKeysOnTheMutatedRow(mutation: "rename")`, and `ARevealAskedFromTheSeatsOwnLandingSeatsAfterIt` (the tab, step 3 below).
- **What it decides:** whether a seat after its gesture's turn lands the keys, selects its row silently, or ends. In order:
  1. A modal surface open or a modal loop running: End (`:807-810`). Added in round 16, the red team's item 3.
  2. Files hidden: SelectSilently (`:812-815`).
  3. The keys in the Files tree (`:826-834`): Land only on the item the gesture left them on (the same region, and the same held item while the holder is kept; the tab is not compared). Keys anywhere else in the tree: End. Round 19, the second merge judge's minor 2; before, any keys in the tree landed.
     - Why End, not SelectSilently: the tree is one for every tab, and a silent select there would move WPF's focus to the selected row, taking the keys from the reader's row.
     - Why the tab is not compared here: a seat lands the keys in the tree first, then its selection opens its note and switches the tab. A Reveal asked from inside that landing records the tree row and the old tab; when it seats, the keys are still on that row, under the tab the open switched to (`ARevealAskedFromTheSeatsOwnLandingSeatsAfterIt`).
  4. The keys in the Files pane outside the tree: End (`:836-839`).
  5. Stranded keys (nothing, the window, or an element gone from it): Land (`:841-844`).
  6. The gesture's own place gone from view on the same tab, with the keys still on the element WPF's handoff put them on and on the same item there: Land (`:846-854`). Added in round 16, the red team's item 2: a narrow window steps the right pane aside to show Files, and WPF hands the keys to the editor. Limited in round 17, Codex round 10: the gesture records that handoff (`:653-665`). Keys the reader moved on from the handoff's target are the reader's, and step 7 decides. Limited again in round 19i, the red team's minor 1: the handoff also records what the handed keys hold there (`HeldIn(handedTo).Held`, `:661`), and step 6 lands only while the keys still hold it (`:851`). Before, it compared only the element, so typing or an arrow in the handed-off editor still had the keys taken. How the handoff is recorded:
     - Since round 18: a one-shot capture at Background priority (`:656-664`), which runs after WPF's Input-priority handoff. If the gesture's place is hidden by then, it records where the keys are, on which tab, and (since round 19i) the item they hold there. It listens to no input.
     - The handoff box's one producer is this capture and its one consumer is step 6; `heldKept` and the recorded place read only the box's type, not its value.
     - Round 17 used a one-shot window handler on the next keyboard focus change (`handledEventsToo`). Two shell-seal censuses failed on it: `ShellSealAdmissionCensus.NothingInTheShellListensPastAHandledInputOrAheadOfTheRoutes` and `.EveryInputHandlerTheWindowDeclaresIsTheAdmission`. Round 18 replaced it rather than reshape the call around the census's reading.
  7. The same place as the gesture's (region, held item while the holder is kept, and tab): Land; anywhere else: SelectSilently (`:856-858`).
- **When:** inside the seat, so inside S1, S2 or S3.
- **Facts:**
  - Step 1: `ALateRevealUnderAModalEndsUnseated(palette)` and `(modal loop)`. The selection stays a.md, and afterwards Copy path copies `a.md` and Duplicate copies a.md (the lead's addition). Both red on 2e944e73: the seat selected docs/n.md (silently under the palette; landing the keys under the loop).
  - Step 3, round 19 (minor 2):
    - `ALateRevealWithTheKeysOnAnotherFilesRowEndsUnseated`, the one in-Files fact this round changed. It was `ALateRevealWithTheKeysOnAnotherFilesRowLandsThemOnce` (the red team's minor 5), which asserted that the late seat landed the keys once on docs/n.md, opened it and said "Selected: n.md". Now the keys stay on a.md, the selection does not change, no focus change, nothing opens, nothing is said, and the Reveal never seats. Red on 5a47db61: the keys went to docs/n.md.
    - `ALateRevealAfterTheKeysCameIntoFilesEndsUnseated(F2)` and `(Delete)`: a.md selected, the keys parked in the editor, a Reveal of docs/n.md waiting; the reader's region landing (`LandOnFilesTree`) puts the keys on a.md. When the folder lists, the keys and the selection stay on a.md, nothing opens or is said; F2 then arms a.md's rename (the name field has the keys, with a.md's name), and Delete trashes a.md and leaves docs/n.md. Both red on 5a47db61: the keys were on docs/n.md.
    - `ALateRevealAfterTheKeysMovedToAnotherFilesRowEndsUnseated` (round 19h, the lead's item 4): a.md selected and holding the keys when the Reveal of docs/n.md is asked, docs held unlisted; the keys then go to b.md's row unselected, as a landing puts them. When docs lists, the keys stay on b.md, the selection on a.md, no focus change, nothing opens or is said, and the Reveal never seats. Green on f491d6d6 (the rule already held): a guard, proved by its mutation. An arrow or a click cannot make this move: each selects b.md (WPF's `TreeViewItem` selects itself as it takes the keys, and `LandingTreeViewItem`'s own Up and Down do the same), and the selection setter takes an intent (`FilesSidebarViewModel.cs:829`), which ends the Reveal at once through the slot (`TheReadersOwnSelectionDropsAWaitingReveal`), opens b.md and says its line. The late seat then never asks, and `HeldIn` is not reached.
  - Step 7, round 19 (minor 1): `ALateRevealAfterTheReaderMovesOnInsideItsPlaceSelectsSilently`, four moves after the Reveal is asked: to another Connections row, to another graph row, to another header control, and typing in the editor after a Reveal invoked as UI Automation invokes it (the keys stay in the editor). Each time the keys stay where the reader took them, docs/n.md is selected silently, and the tabs are unchanged. All four red on 5a47db61: the late seat took the keys.
    - Round 19i (the red team's nit 3) adds a fifth move, `an arrow in the editor`: the caret moves one character by the command an arrow key runs (`EditingCommands.MoveRightByCharacter`, else `MoveLeftByCharacter`), and the fact's premise asserts the offset changed and the document's version did not. Green on e70ec163 (the rule already held): a guard, proved by `held-no-caret`.
  - A rebuilt holder still lands: `ALateRevealAfterTheLeafRepublishesLandsOnce` (unchanged) and `FilesRegionLandingTests.ARevealAskedWhileAMutationPublishesWinsWithTheKeysOnTheMutatedRow(mutation: "rename")` (unchanged).
  - A hidden holder no longer decides, round 19i (nit 1): `ALateRevealWhoseHeaderStopGaveWayLandsOnItsRow`. Files hidden, park/here.md open, its header narrowed to 500 DIP (compact) and the keys on "…"; a Reveal of docs/n.md, docs held, shows Files. Then the header narrows to its switch's width plus 4 DIP, as `NoteHeaderTests.AStopThatGivesWayHandsOnTheKeys` narrows it: "…" gives way, still in the window, and `FitStops` hands the keys to the checked switch option. When docs lists, the seat lands once on docs/n.md, opens it and says "Selected: n.md". Red on e70ec163: the keys stayed on the Source option (the seat selected silently). The rig narrows the header by its width, after the Reveal has shown Files; it does not rely on showing Files alone to narrow it.
  - Step 6's item, round 19i (minor 1): `ALateRevealAfterTheReaderWorksInTheHandedOffEditorSelectsSilently(typing)` and `(an arrow)`. The stepped-aside fact's setup; after the handoff the reader types a letter, or moves the caret one character with no text change. The keys stay in the editor, nothing opens, nothing is said, and docs/n.md is selected silently with the tabs unchanged. Both red on e70ec163: the late seat took the keys to the docs/n.md row. `ALateRevealWhoseConnectionsPaneSteppedAsideLandsOnItsRow` and `ALateRevealAfterTheReaderLeavesTheHandoffSelectsSilently` stay green.
  - The spoken change in round 19i: a narrow window's late seat after the reader typed or arrowed in the handed-off editor used to land and say "Selected: n.md" (and open docs/n.md); it is now silent and opens nothing. A late seat after a header stop gave way used to be silent; it now lands, opens docs/n.md and says "Selected: n.md" once, as any landing seat does. No line's wording changed.
  - Step 6: `ALateRevealWhoseConnectionsPaneSteppedAsideLandsOnItsRow`. A window row of 700 DIP, Connections shown alone, a Reveal of docs/n.md from its Connections row; Files shows and the right pane steps aside. Red on 2e944e73: the keys stayed in the editor. It stays green with round 17's limit: the reader does nothing after the handoff.
  - Step 6's limit: `ALateRevealAfterTheReaderLeavesTheHandoffSelectsSilently`. The same narrow handoff, then the reader opens Find in note and puts the keys in its query. The query keeps the keys, nothing opens, nothing is said, and docs/n.md is selected silently. Red on 0b166a12: the late seat took the keys to the docs/n.md row.
  - The other steps: the late-seat facts of rounds 9 to 12 (`ALateReveal...`).
- **Mutations:**
  - `late-ignores-modal-surface`: bites, 1 red of 186 (`ALateRevealUnderAModalEndsUnseated(palette)`).
  - `late-ignores-modal-loop`: bites, 1 red of 186 (`ALateRevealUnderAModalEndsUnseated(modal loop)`).
  - `hidden-place-not-taken`: bites, 1 red of 186 (`ALateRevealWhoseConnectionsPaneSteppedAsideLandsOnItsRow`), round 16; round 17: bites, 1 red of 187 (the same fact); round 18, with the capture: bites, 1 red of 191 (the same fact).
  - `hidden-place-permanent` (step 6 lands wherever the keys are, as in round 16): bites, 1 red of 187 (`ALateRevealAfterTheReaderLeavesTheHandoffSelectsSilently`), round 17; round 18, with the capture: bites, 1 red of 191 (the same fact).
  - Round 19, each on the CB-39 facts (201):
    - `place-held-ignored` (`SamePlace` never compares the held item): bites, 4 red (`ALateRevealAfterTheReaderMovesOnInsideItsPlaceSelectsSilently`, all four moves).
    - `held-kept-always` (the holder always counts as kept): bites, 2 red (`ALateRevealAfterTheLeafRepublishesLandsOnce`; `FilesRegionLandingTests.ARevealAskedWhileAMutationPublishesWinsWithTheKeysOnTheMutatedRow(mutation: "rename")`).
    - `tree-keys-always-land` (step 3 lands any keys in the tree, as before round 19): bites, 3 red (`ALateRevealAfterTheKeysCameIntoFilesEndsUnseated`, F2 and Delete; `ALateRevealWithTheKeysOnAnotherFilesRowEndsUnseated`).
    - `tree-compares-tab` (step 3 compares the tab too): bites, 1 red (`ARevealAskedFromTheSeatsOwnLandingSeatsAfterIt`).
    - `held-no-text` (the editor's held value is null): bites, 1 red (the move `typing in the editor`).
    - `held-no-header` (a header control's held value is null): bites, 1 red (the move `another header control`).
    - Round 19h (the lead's item 4), on 202 facts: `files-row-held-constant` (a Files row's held value is one constant, so every Files row compares equal): bites, 1 red of 202 (`ALateRevealAfterTheKeysMovedToAnotherFilesRowEndsUnseated`: the keys went to docs/n.md's row).
    - `held-no-row` (a row's held value is null): bites, 2 red (the moves `another graph row` and `another Connections row`). It nulls every row kind at once.
  - Round 19i, each on the CB-39 facts (210), with round 19's and 19h's run again on the same build:
    - `handoff-held-ignored` (step 6 compares the element, not the item, as before round 19i): bites, 2 red (`ALateRevealAfterTheReaderWorksInTheHandedOffEditorSelectsSilently`, typing and an arrow).
    - `heldkept-ignores-visibility` (a hidden holder counts as kept): bites, 1 red (`ALateRevealWhoseHeaderStopGaveWayLandsOnItsRow`).
    - `held-no-caret` (the editor's held value drops the caret's offset): bites, 2 red (the in-place move `an arrow in the editor`; the handed-off editor's `an arrow`).
    - `hidden-place-not-taken`: bites, 1 red (`ALateRevealWhoseConnectionsPaneSteppedAsideLandsOnItsRow`). `hidden-place-permanent` (step 6 lands wherever the keys are, neither element nor item compared): bites, 3 red (`ALateRevealAfterTheReaderLeavesTheHandoffSelectsSilently`; the handed-off editor's typing and an arrow).
    - Round 19's and 19h's: `place-held-ignored` bites, 6 red (the five in-place moves; `ALateRevealAfterTheKeysMovedToAnotherFilesRowEndsUnseated`); `held-kept-always` bites, 3 red (the leaf republish; the rename; `ALateRevealWhoseHeaderStopGaveWayLandsOnItsRow`); `tree-keys-always-land` bites, 4 red (F2, Delete, the Files-row fact, the keys moved to another Files row); `tree-compares-tab` bites, 1 red (`ARevealAskedFromTheSeatsOwnLandingSeatsAfterIt`); `held-no-text` bites, 4 red (the in-place typing and arrow; the handed-off editor's typing and arrow); `held-no-header` bites, 1 red (`another header control`); `held-no-row` bites, 3 red (another graph row, another Connections row, the keys moved to another Files row); `files-row-held-constant` bites, 1 red (`ALateRevealAfterTheKeysMovedToAnotherFilesRowEndsUnseated`).
- **Why step 6 checks the tab:** with another tab active, a place gone from view is the reader's own move (a tab switch), which stays silent (`ALateRevealAfterATabSwitchSelectsItsRowSilently`).

### W1. The restore's fallback

- **Where:** `MainWindow.xaml.cs:698`, in `FileSidebar_TreeSelectionRestored`.
- **Moves or selects:** `LandOnFilesTree()` when the keys are stranded (`:712`).
- **When:** `InvokeAsync`, Input priority.
- **Guard:** captures `_observedFileSidebar` and its `NewestIntent` when queued (`:696-697`). It stands down when either has changed (`:701-702`). Added in round 13, Codex round 8.
- **Fact:** `ARestoresQueuedFallbackGivesWayToANewerReveal`.
- **Mutation:** `fallback-ignores-intent` (round 13): bites, 1 red (`ARestoresQueuedFallbackGivesWayToANewerReveal`).

### W2. The inline rename's name field

- **Where:** `MainWindow.xaml.cs:887`, in `ArmSidebarRename` (`:865`).
- **Moves or selects:** `SidebarMutationNameTextBox.Focus()` (`:902`).
- **When:** `InvokeAsync`, Input priority.
- **Guard, two parts:**
  - `RenameArmed` takes the slot first, then the method captures the sidebar and its `NewestIntent` (`:886`). The callback stands down when the intent has changed (`:889`).
  - The callback stands down while a modal loop runs (`:897`). Added in round 16, the red team's item 4. A modal surface needs no check of its own: the name field cannot take the keys from an open surface (the palette case below passed on 2e944e73 too), so that half would be unreachable.
- **Facts:** `ACreatesQueuedRenameFocusGivesWayToANewerReveal`; `F2InTheRevealsPublicationPassEndsTheReveal`; `F2AfterAHeldDuplicateRenamesTheReadersRow`; `F2AfterAHeldCreateRenamesTheReadersRow`; `ARenamesQueuedFocusGivesWayToALaterModal(modal loop)` (red on 2e944e73: the name field took the keys under the loop) and `(palette)` (a pin, green on 2e944e73 as well).
- **Mutations:**
  - `rename-ignores-newer` (round 13): bites, 1 red (`ACreatesQueuedRenameFocusGivesWayToANewerReveal`).
  - `rename-focus-ignores-modal-loop`: bites, 1 red of 186 (`ARenamesQueuedFocusGivesWayToALaterModal(modal loop)`).

### W4. The Move-To sheet's focus return

- **Where:** `MainWindow.MoveTo.cs:154`, `RestoreFocusAfterMoveTo`, queued by the sheet's close (`:87`).
- **Moves or selects:** focuses the element the sheet opened over (`:178`), or `LandOnFilesTree()`.
- **When:** `InvokeAsync`, Input priority.
- **Guard:** captures the sidebar's `NewestIntent` at the close (`:152`). It stands down when a newer intent was taken before it runs (`:173`), after the existing sidebar check, the topmost-search backstop and the modal check. Added in round 15, Codex round 9.
- **The move's own successor, captured at the right point (not exempted):**
  - The confirm takes the move's own number before the sheet closes (`FileManagement.cs:1275`, before `MoveToSheet = null` at `:1276`), so the close captures it.
  - The move's request names its row with that number and takes no newer one: `:1318` for one row, `:1332` on a failure, `FilesSidebarViewModel.cs:2493` for checked rows.
  - Both move paths are synchronous between the close and the request.
  - The batch verb outside the sheet still takes its number at its request.
- **Cancel:** the close through the picker's `cancelled` callback (`FileManagement.cs:1236`) takes no intent. The open's (I1) is the one captured.
- **Facts:**
  - `MoveTosQueuedFocusReturnGivesWayToANewerReveal(cancel)`: Move To opened from the File actions pane's Move to button, then a cancel and a Reveal of the listed b.md before the return. The keys stay on b.md's row. Red on 62ca54d7: the keys went back to the button.
  - `(confirm)` and `(confirm checked)`: the return still runs. The keys are on the button after it and after the publication, and the moved row is selected. Green on 62ca54d7 and after the fix.
  - Round 14's `MoveToOpenedWhileARevealWaitsEndsIt(cancel|confirm)`.
  - Since f491d6d6 these facts wait up to 30 s for the picker's folders (`PumpedDispatcher.PumpUntil(() => picker.IsReady, ...)`) before their premise, which a slower runner needs (CI run 46164985078). Both theories, five runs under the lock: 25 of 25 cases passed.
- **Mutations:**
  - `moveto-return-no-guard` (the guard removed): bites, 1 red of 179 in round 15 (`MoveTosQueuedFocusReturnGivesWayToANewerReveal(cancel)`); round 16: bites, 1 red of 186 (the cancel case).
  - `move-number-after-close` (the confirm's number taken after the close, as before round 15): **does not bite**, 0 red of 179 (round 15). See "Open: the confirm's exemption" below.
- **In the PR:** yes since round 15 (`MainWindow.MoveTo.cs`, the lead's §6 exception).

### W7. The open's editor landing

- **Where:** `MainWindow.xaml.cs:1131`, in `Workspace_EditorPaneFocusRequested` (`:1109`), through `_focusRequests` (`FocusRequestArbiter`).
- **Moves or selects:** `LandEditorForRoute` (`:1143`): the keys into the active group's editor.
- **When:** the arbiter's `InvokeAsync`, Input priority. It runs only while it is the latest request the arbiter holds.
- **Why it needs a guard:** a Reveal of a listed row lands on the row and opens its note as a selection (`fromSelection`). That open posts no focus request, so the arbiter still treats the older editor request as current, and its callback would move the keys back into the editor.
- **Guard:** captures the observed sidebar and its `NewestLanding` when queued (`:1129-1130`). It stands down when that same sidebar has landed a seat since (`:1136-1138`). When the window observes another sidebar by then, the landing runs as before. Added in round 15 (Codex round 9) on `NewestIntent`; moved to `NewestLanding` in round 16 (the red team's item 7).
- **Why the landing counter, not the intent:**
  - A silent seat takes an intent (W1 and W2 must give way to its selection), but it moves no keys; reading the intent, W7 stood down a newer pane move, tab switch or view switch.
  - The workspace asks for an open's editor landing inside its open, before `FileOpened` (`WorkspaceViewModel.Layout.cs:341`, then `WorkspaceViewModel.cs:3564`). Since round 16 that `FileOpened` takes an intent (I2), so reading the intent would stand down every open's own landing.
  - Only a seat that lands advances the counter. F2's rename arm does not: its name-field focus is queued after any earlier editor landing, so it takes the keys last either way.
- **Facts:**
  - `AnOpensQueuedEditorLandingGivesWayToANewerReveal(reveal)`: `OpenCurrentCommand` on a.md, then a Reveal of the listed b.md before the drain. The keys stay on b.md's row. Red on 62ca54d7: the keys went into the editor.
  - `(nothing)`: with nothing after the open, the landing still puts the keys in the editor.
  - `ASilentSeatLeavesANewerPaneLandingToRun`: two panes, the keys in the left editor, a Reveal of docs/n.md waiting, then a move to the right pane; the folder's publication is queued ahead of the pane's landing. The seat selects docs/n.md silently and the keys land in the right editor. Red on 2e944e73: the keys stayed in the left editor.
  - `AnOpenFromElsewhereDropsACreatesRenameArm`: the keys start in the Files filter field, so the open's own landing must move them into its editor; a guard on the intent stands that landing down. (Strengthened in 16d: in 16c the keys were already in the shared editor, and the check passed under `w7-reads-newest-intent`.)
- **Mutations:**
  - `editor-landing-no-guard`: bites, 1 red of 179 in round 15 (the reveal case); round 16: bites, 1 red of 186 (the reveal case).
  - `w7-reads-newest-intent`: bites, 1 red of 186 in 16c (`ASilentSeatLeavesANewerPaneLandingToRun`); in 16d, with item 1's fact strengthened: bites, 2 red of 186 (`AnOpenFromElsewhereDropsACreatesRenameArm`, `ASilentSeatLeavesANewerPaneLandingToRun`).
  - `landing-seat-counts-none` (the landing seat does not count): bites, 1 red of 186 (`AnOpensQueuedEditorLandingGivesWayToANewerReveal(reveal)`).
- **In the PR:** yes (`MainWindow.xaml.cs`'s third method, the lead's §6 exception).

## Gestures that take an intent

### I1. Opening Move To

- **Where:** `FilesSidebarViewModel.FileManagement.cs:1196`, in `OpenMoveTo`, after the admission check (`:1184-1188`) and before the picker is built. Added in round 14.
- **What it takes:** a no-row intent (`StateIntentNamingNoRow`, `SurfaceNotes.cs:138`), as F2 (`RenameArmed`) and an open do. Installing it ends a waiting Reveal, drops a mutation's named row or a create's rename arm, and retires a pending focus restore.
- **What it keeps:** the selected row, which is the move's own subject. The open sets no selection.
- **Why here:** the sheet is modal, so no other surface gesture is taken while it is open. Before round 14, a Reveal still waiting when the sheet opened seated silently under the sheet (the keys were in the sheet), and the selection was left on the revealed row while W4 returned the keys to the row they left.
- **Not admitted, no intent:** a refused open (shutdown, a sheet already open, or the window's admission says no) and an open with no targets return before the call, so they leave a waiting Reveal as it was.
- **After a confirm:** the confirm takes the move's own number before the sheet closes (`:1275`, round 15), newer than the open's. The move's `RequestSelectionAt(movedPath, moveIntent)` (`:1318`) names the moved row with it, and the publication seats the moved row as before.
- **Facts:** `MoveToOpenedWhileARevealWaitsEndsIt(cancel)` and `(confirm)`. Both red on 9dfb9113.
- **Mutation:** `moveto-open-no-intent`: bites, 2 red of 174 (round 14).

### I2. An open from elsewhere

- **Where:** `FilesSidebarViewModel.SurfaceNotes.cs:409`, `NoteOpenedInTheWorkspace(path)`, called by the lifecycle's `Workspace_FileOpened` (`VaultLifecycleViewModel.cs:2327`). Round 16, the red team's item 1.
- **What it takes:** a no-row intent (`:421`), where it only ended a waiting Reveal before. Since round 18 it receives the opened path, and an open of a silently seated row's own note ends that row's claim (`:414-417`, S1e). A create's rename arm and a mutation's named row drop with it, so their publication neither selects their row over the reader's note nor takes the keys into the name field.
- **The sidebar's own opens take none:** `RequestOpen` marks them (`_sidebarOpening`, `FilesSidebarViewModel.cs:2693`, around the one `OpenTargetRequested` raise at `:2696`). Each took its intent at its own gesture: a row's open (`OpenNode`), a selection's (the setter), a seat's, a create's own open (which must keep its rename arm). The earlier `_seatOpening` flag is folded into this one and removed: a seat's open goes through `RequestOpen`.
- **Facts:**
  - `AnOpenFromElsewhereDropsACreatesRenameArm`: New note's publication held, then park/here.md opened as Quick Open opens a note (`Workspace.OpenPath`, which is what `QuickSwitcher_OpenRequested` calls). The active tab stays park/here.md, the created row is not selected, the name field does not have the keys, and the keys are in park's editor. Red on 2e944e73: the active tab became `Untitled.md`.
  - The exemption: the create facts above (S1a) and `ARevealAskedFromTheSeatsOwnLandingSeatsAfterIt` (the seat's own open).
- **Mutations:**
  - `open-elsewhere-no-intent` (only ends the Reveal, as before): bites, 1 red of 186 (`AnOpenFromElsewhereDropsACreatesRenameArm`).
  - `sidebar-open-not-exempt` (the sidebar's own opens take one too): bites, 2 red of 186 (`ACreatesQueuedRenameFocusGivesWayToANewerReveal`, `ARevealAskedFromTheSeatsOwnLandingSeatsAfterIt`).
- **Remaining gap, measured (not fixed; it needs a hook in `WorkspaceViewModel.cs`, outside the PR):**
  - The workspace raises `FileOpened` after `TryOpenItem`, whose dirty-tab gate shows a modal dialog that pumps. Work published inside that loop runs before this intent.
  - A probe (not committed) held New note's publication, made the created tab dirty, and released the publication inside the gate's decision under `ComponentDispatcher.PushModal`, then answered Discard.
  - Inside the loop the create's rename arm still ran. The tree's selection moved from the reader's a.md to `Untitled.md`, opened as a selection. The File actions pane expanded with `Untitled.md` in the name field. The name field did not take the keys (W2's modal-loop check).
  - After the dialog, park/here.md was the only tab and held the keys, but the tree's selection stayed `Untitled.md`.
  - User impact: after an open that goes through the unsaved-changes dialog while a create's publication is pending, the Files selection, the name field and the File actions commands (Duplicate, Delete, Copy path) point at the created note instead of the reader's row. The keys and the editor are right.
  - A waiting Reveal published inside the same loop ends there (A1, step 1).

### I3. The surfaces' async creates (round 19, the second merge judge's minor 3, ruled (a))

- **The defect:** the graph's create (a Connections ghost row, or a graph tab's create) and the canvas's Convert Card to Note write their note off the dispatcher and land later. Each took its intent number at its landing (`NoteLanded`). A Reveal asked while the work ran was therefore older than the landing: the landing ended it, and the graph create then opened its note over it.
- **Where the number is taken now, on the UI thread at the gesture:**
  - The graph: `WorkspaceViewModel.GraphCreate.cs:72`, in `StartGraphNoteCreation`, before `_graphNoteCreation.Run` (`:73`). The worker never takes one.
  - The canvas: `Canvas/CanvasDocumentViewModel.cs:4116`, in `CanvasConvertToNote`, past the verb's own checks (not ready, nothing selected, not a text card, a path not ending in `.md`, `:4091-4110`) and before `Funnel.Apply` (`:4145`). A convert the funnel refuses has still taken it, as a trash that fails has.
  - Both through `long TakeCreateIntent()` on `ISurfaceNoteCreator` (`FileManagement/SurfaceNoteCreation.cs:24`) and `ICanvasNoteCreator` (`Canvas/CanvasNoteCreation.cs:21`). The sidebar's is `SurfaceNotes.cs:206`: `StateIntentNamingNoRow()`, so an older waiting Reveal or pending row drops at the gesture.
- **The landing compares and never takes:**
  - `bool ISurfaceNoteCreator.NoteLanded(string path, long intentAtGesture)` (`SurfaceNotes.cs:208-219`): the barrier, `newest = intentAtGesture == _intentsTaken`, `InstallIntent(NoRow, null, intentAtGesture)` (which installs nothing when a newer number was taken), the refresh, and `newest` back.
  - `void ICanvasNoteCreator.NoteLanded(string path, string? caveat, long intentAtGesture)` (`CanvasNotes.cs:50-63`): the same without the answer. The canvas opens nothing on a landing.
  - The graph's completion (`GraphCreate.cs:122-126`) opens the note only when `current && GraphCreateSourceIsCurrent(source)`.
- **What a superseded create still does:** its note is written and listed in the tree; it takes no selection, opens nothing, and says only its own lines: the graph's "Created note made.md." (and its caveat, when there is one); the canvas's confirmation, and its caveat or retarget failure line, when there are.
- **When:** the graph's completion runs on the dispatcher after the worker's create; the canvas's landing is posted by the operation's completion (`:4129`).
- **§6 exception:** `SurfaceNoteCreation.cs`, `GraphCreate.cs`, `CanvasNoteCreation.cs`, `CanvasDocumentViewModel.cs`, `SurfaceNotes.cs`, `CanvasNotes.cs` and the test fakes (the lead's). `CanvasPromptViewModel.cs` is unchanged.
- **The test fakes:** `TakeCreateIntent() => 0` and the new `NoteLanded` on `CanvasDocumentTests.RecordingNoteCreator`, `CanvasFailureDetailTests.UnreachedCreator`, `RecoveredCanvasTests.RefusedNoteCreator`, `ConnectionsLeafTests.Ghost`'s two creators and `GraphDocumentTests`' creator (a fake's landing answers `true`, so the facts on it keep their open; the failing creator still throws), and `ConnectionsLeafTests.Model`'s `ParkedCreator` (delegates). `FilesRegionLandingTests.Reveal.cs`'s direct landings (`GraphNoteLanded`, `CanvasNoteLanded` and two more) take `TakeCreateIntent()` before the create, as the real gestures do. No fact's assertions changed.
- **Facts:**
  - `AGraphCreateLandingAfterANewerRevealLeavesTheRevealToSeat`: ghosting.md links to [[made]]; the keys on a.md, unselected; a create from the Connections ghost row, then a Reveal of docs/n.md while the create runs, the folder held. made.md is written and listed, no tab holds it, and the Reveal seats (the keys and the selection on docs/n.md, docs/n.md opened once, "Selected: n.md" once). Red on 9bcd6b88: a tab held made.md.
  - `ACanvasConvertLandingAfterANewerRevealLeavesTheRevealToSeat`: a canvas of one text card; the convert, then a Reveal of docs/n.md before its landing runs. carded.md is written and listed, and the Reveal seats. Red on 9bcd6b88: the keys stayed on a.md (the landing had ended the Reveal).
  - `ACanvasConvertTheFunnelRefusesStillEndsAnOlderWaitingReveal` (the lead's): a Reveal of docs/n.md waits, then a convert the funnel refuses (a mode holds the canvas, `Funnel.SetModeToken`). The funnel's ModeBusy line is said, no note is written, the keys stay on a.md, the Reveal never seats, and no row selection is said. Red on 9bcd6b88: the Reveal seated (the keys on docs/n.md).
- **Mutations (on the CB-39 facts, 201):**
  - `landing-takes-new-number` (both `NoteLanded`s take a new number again, as before): bites, 2 red (`AGraphCreateLandingAfterANewerRevealLeavesTheRevealToSeat`, `ACanvasConvertLandingAfterANewerRevealLeavesTheRevealToSeat`).
  - `graph-open-ignores-current` (the `current &&` comes out): bites, 1 red (`AGraphCreateLandingAfterANewerRevealLeavesTheRevealToSeat`).
  - `canvas-take-after-admission` (the lead's: the number taken only when the funnel admits): bites, 1 red (`ACanvasConvertTheFunnelRefusesStillEndsAnOlderWaitingReveal`). Round 19i, on 210: bites, 1 red (`ACanvasConvertTheFunnelRefusesStillEndsAnOlderWaitingReveal`).
  - `landing-takes-new-number`, round 19i, on 210: bites, 2 red (the graph and canvas landings after a newer Reveal). `graph-open-ignores-current`, round 19i, on 210: bites, 1 red (`AGraphCreateLandingAfterANewerRevealLeavesTheRevealToSeat`).
- **Facts and mutations added in round 19i (the red team's nit 3):**
  - `AGraphCreateNothingSupersedesOpensItsNote`: the graph fact's setup without the Reveal, on the production sidebar. made.md is written and listed, and it is the active tab. The fakes elsewhere always answer `true`, so no fact showed the real `NoteLanded` answering it. Green on e70ec163 (a guard). Mutation `landing-answers-false` (the real `NoteLanded` always answers `false`): bites, 1 red of 210 (`AGraphCreateNothingSupersedesOpensItsNote`).
  - `ACanvasConvertItsOwnChecksRefuseLeavesAWaitingRevealToSeat(a path not ending in .md)` and `(a card that is not text)`: a canvas of a text card and a file card; a Reveal of docs/n.md waits, then a convert its own checks refuse (`carded.txt` for the text card, or the file card). The refusal is said (`NotePathMustEndInMd`, or `OnlyTextCardsConvert`), no note is written, and the Reveal seats when docs lists. Green on e70ec163 (a guard). Mutation `canvas-take-before-checks` (the number taken before the verb's own checks): bites, 2 red of 210 (both refusals).
- **Generators and censuses on f491d6d6:**
  - Contract 38: `python scripts/a11y_trigger_ledger.py --check` exits 0, "A11y ledger current: 243 top-level keys." The ledger needed no regeneration in round 19.
  - The graph ledger (`scripts/graph_trigger_ledger.py`): its output is byte-for-byte the same as on 5a47db61 (26 lines). `NoteCreated` still names `WorkspaceViewModel.GraphCreate.cs#GraphNoteCreationCompleted`, as `AnnouncementSeamCensus` does (`:1032`).
  - The canvas ledger (`scripts/canvas_trigger_ledger.py`): one row differs from 5a47db61's output. `CanvasBlocked/ModeBusy`'s facts column ends "(+2)" instead of "(+1)", because `ACanvasConvertTheFunnelRefusesStillEndsAnOlderWaitingReveal` constructs `CanvasBlockedReason.ModeBusy`. The pasted table in `docs/plans/34_canvas_contracts.md` (`:3621`) still says "(+1)". That table already differs from the generator's output in 23 rows on 5a47db61, and `CanvasTriggerParityCensus` checks the keys, sites and facts, not the count, so it passes. The doc is not edited here.
  - Every census (`SlateWindows.Tests.Censuses.`, `ReadingDoctrineCensusTests`, `GraphConfigMutationCensus`, `tier=census`), among them `AnnouncementSeamCensus`, `GraphTriggerParityCensus`, `CanvasTriggerParityCensus`, `A11yTriggerParityCensus` and `ShellSealAdmissionCensus`: 1675 of 1675 passed.
- **What a superseded create says, measured (a probe, never committed, on f491d6d6 ("new") and with the product code and fakes of ab643813, which are 9bcd6b88's ("base"); the same steps as the two facts above; lines per channel, in order):**

  | Arm | Code | Sidebar | Workspace | Rendered (canvas announcer, Connections leaf summary) | Keys; selection; tabs |
  |---|---|---|---|---|---|
  | Graph | base | (none) | "Created note made.md." | "made: 1 links in, 0 links out. Showing 2 notes within 1 links." | made.md's editor; none; made.md (it replaced ghosting.md) |
  | Graph | new | "Selected: n.md" | "Created note made.md.", "Outline, 1 heading." | "n: 1 links in, 0 links out. Showing 2 notes within 1 links." | docs/n.md's row; docs/n.md; ghosting.md, docs/n.md (active) |
  | Canvas | base | (none) | (none) | "Converted to note carded.md. The card now points at it." | a.md's row; none; cards.canvas |
  | Canvas | new | "Selected: n.md" | "Outline, 1 heading." | "Converted to note carded.md. The card now points at it." | docs/n.md's row; docs/n.md; cards.canvas, docs/n.md (active) |

  - The create's own lines are the same on both: "Created note made.md." and the convert's confirmation. What changed is what follows them: on the base, the graph opened made.md (its leaf summary) and the Reveal was dropped; on the new code, the Reveal seats and says its own lines ("Selected: n.md", docs/n.md's outline line, docs/n.md's leaf summary), as any landing Reveal of docs/n.md does.
  - Order across channels is not measured: the probe records each channel's lines in order. The graph's "Created note made.md." is said in its landing, which the probe drains before the folder lists, so it comes before the Reveal's lines. The canvas's confirmation goes through the canvas's own announcer, which the probe flushes only at its end.
  - A create no Reveal supersedes (the same probe without the Reveal) is identical on the base and the new code in every channel, the keys, the selection and the tabs: the graph says "Created note made.md.", opens made.md (its leaf summary "made: 1 links in, 0 links out. Showing 2 notes within 1 links."), and the keys land in its editor; the canvas says its confirmation, and the keys stay on a.md.

## Sites that wait but move neither the keys nor the tree's selection (independently checked)

| Site | What it does | Why it needs no guard |
|---|---|---|
| `ChildExpansion.cs:197` (post) | A cancelled folder load's placeholder (`CancelChildLoad`) | No selection, no focus |
| `ChildExpansion.cs:439` (post) | A failed folder load: its failure state, `EndWaitingRevealThrough`, the failure line | Ends a wait; selects nothing |
| `TreeOperations.cs:428` (post) | A refused refresh's status line | Status only |
| `TreeOperations.cs:547` (post) | A failed refresh: `EndWaitingReveal`, the failure line | Ends a wait; selects nothing |
| `TreeOperations.cs:164` (`ContinueWith`) | Disposes a cancellation registration | Nothing visible |
| `Filter.cs:396` (`Task.Delay` debounce, the timer at `FilesSidebarViewModel.cs:570`), `Filter.cs:418` and `:484` (posts) | The filter's results list and its failure line | Replaces `FilterResults`. It sets no selection; the list's own selection is the reader's, and an intent. The window keeps the keys in the list through the shared helpers (W6). |
| `Import.cs:234` (continuation) | `Refresh()` after an import (`Import.cs:340`) | Selection only through S1's reconcile |
| `MoveToLoading.cs:194` (post) | The Move-To picker's own rows | Inside the modal sheet; not the tree |
| `PinPrune.cs:120` (post) | The pins list | Not the tree, not focus |

## Window and shared sites without an intent guard

Round 15 corrected the W4 and W7 rows (Codex round 9): both sites now carry a guard, and their rows are with the guarded sites above.

### W3. The synchronous landings in FileSidebar_TreeSelectionRestored (independently checked)

- **Where:** `MainWindow.xaml.cs:639-691`. This covers the Reveal's landing, the named row's Successor landing, the removed row's landing, the late Reveal's question (A1) and the gesture's question.
- **Moves or selects:** the keys, synchronously (`LandNearVanishedSelection`, `:689`).
- **Why no guard:** each runs inside the operation that raised it (the seat or the publication), so nothing can come between.
- **In the PR:** yes.

### W5. The workspace's Files boundary (its ordering independently checked)

- **Where:** `MainWindow.xaml.cs:1359`, `ViewModel_WorkspaceFocusBoundaryRequested` (`:1355`): `_focusRequests.Post` at Normal priority, then `LandOnFilesTree()`.
- **Why no guard:**
  - It is the workspace's request (F6 ring, Show Files), not a sidebar event.
  - The window's arbiter lets a later request supersede it.
  - It lands on the sidebar's selection as it is when it runs.
  - Its gesture is newer than any waiting Reveal.
- **In the PR:** yes. No change.

### W6. The shared re-landing helpers (independently checked)

- **Where:**
  - `SelectorFocus.cs:210` (`SeatLater`, Background);
  - `SelectorFocus.cs:598` (Normal) and `:624` (Loaded): the keep-keys re-landings, which cover the filter's results list;
  - `LandingTree.cs:91` (`LandingTreeView.OnItemsChanged`, Loaded).
- **Why no intent guard:** each is state-guarded.
  - It acts only while the keys are exactly where they were when it was queued (`SeatLater`), or still on the list, notice or bare tree it repairs.
  - A newer seat that moved the keys retires it.
  - Keys left stranded on the bare tree get the same repair a late Reveal answers Land for.
- **In the PR:** no (`SelectorFocus.cs`, `LandingTree.cs`). No change.

## Outside CB-39, filed

- The red team's item 5: filed as #2092.
- The red team's item 6: filed as #2093.

## Open: the confirm's exemption (W4)

- The `move-number-after-close` mutation does not bite: with the confirm's number taken after the close, W4's return stands down on every confirm, and every fact still passes.
- Why: the Move-To overlay is its own focus scope (`FocusManager.IsFocusScope`, as every overlay is). When it collapses, WPF returns the keys to the window scope's logical focus, which is the element the return would focus. When that element is gone at the close, the move's own request has armed the restore, and W1 lands the keys after the publication.
- No real input found where the confirm's return does something those two do not: Move To opens from the tree, the File actions buttons, a row's context menu (which hands the keys to its owner first), the palette, Quick Open or Search, and each overlay is a focus scope.
- Options:
  - (a) Remove the exemption: the confirm takes its number at its request again, as before round 15, and W4 stands down on every confirm. Nothing observable changes in any input found, but it departs from the brief's "must not stop the confirm's focus return".
  - (b) Keep it, unreached by any fact.
- The head keeps (b) until Principal O or the lead decides.

## Facts or census

- Round 19i's runs on 23d912e3, each under the lock and one project at a time: red first on e70ec163 (52933e20's product code), 4 red of 15 (the handed-off editor's typing and arrow, the header stop, the walk that throws), the guards green; the CB-39 facts with `NewNoteFromTheTreeShowsFiles` 210 of 210; 20 mutations, each biting; then the clean build's CB-39 facts 210 of 210, the neighbours 982 of 982, the extra neighbours 1360 of 1360, every census 1675 of 1675, and `a11y_trigger_ledger.py --check` "A11y ledger current: 243 top-level keys."
- Every guarded site above, and the intents I1, I2 and I3, are pinned by behaviour facts on ShownShell (`RevealInFilesTests`) or on the lifted Files pane (`FilesRegionLandingTests`).
- No census is used: each guard's removal turns at least one behaviour fact red (results above), except the open item in W4.
- Three guards were not reached by any fact once W1's guard landed, because W1 masked them: the restore's retirement, the stale request's rejection, the named row's drop. Round 13 added the inputs that reach them (an ended Reveal for the first two; a later trash that re-arms the restore for the third).

## Held: the handoff capture's priority (Codex round 12, finding 1)

- The narrow window's handoff capture (`MainWindow.xaml.cs:656-664`) runs at Background priority. Reader input queued between WPF's Input-priority handoff and that capture (Find opened at once) would be recorded as the handoff, and the late seat would then land over the query.
- Held by Principal O for the lead; not changed in round 18.
