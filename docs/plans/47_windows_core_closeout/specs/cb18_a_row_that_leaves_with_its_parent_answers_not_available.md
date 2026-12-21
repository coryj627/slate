# CB-18 (#1671): a row that leaves with its parent answers "not available", never "unavailable"

Plan 47, wave C18, Principal A. Base: origin/main at dada884f. Branch
`claude/cb18-date-group-last-note`, worktree
`cb18-date-group-last-note`.

Status of this file: spec, before any product code, after its red team
(section 11). Step 0 is in three parts. The windowless part (W) is run: the
mechanism and the design are measured on stock WPF, not yet on the app. The
app under a UI Automation client (P1) and NVDA (P2) are "waiting for the
desktop".

## 1. Goal

A reader on the last note of a date group presses Delete. Today NVDA says
"unavailable" between the trash's report and the landing row. After CB-18:

- NVDA says the trash's report and then the landing row, once, with no
  "unavailable".
- The cause is named and recorded on #1671 before product code (plan 47 §10).
- A fact pins the dead row's element (it answers "element not available",
  never "enabled: false"), and a gate journey records the focus and selection
  events between the delete and the landing (the issue's "done when").

## 2. Step 0: diagnosis

### 2.1 What the issue measured (plan 44 WB-6, NVDA 2026.2, 2026-10-26)

Vault grouped by date, newest first: a.md and b.md in "Today", p.md alone in
"Older". Keys on p.md, Delete. Speech on main then: "Moved p.md to the Recycle
Bin.", "unavailable", the missing-tab line, then the landing row. Control (a
neighbour survives in the same group): the report, the missing-tab line, the
neighbour row, and no "unavailable".

### 2.2 Candidate cause C1 (WPF release/10.0, NVDA master; steps 3 to 5 measured by W)

Not measured on the app yet. The chain:

1. `DeleteSelectedAsync` (`FilesSidebarViewModel.cs:2193-2263`) trashes the
   file, then `Refresh()`. `ApplyTreeRefresh` (`TreeOperations.cs:706`) calls
   `PublishKeepingUnchangedRows` (`RescanReconcile.cs:97-135`).
2. The trigger. `DeselectBeforeRemoval` (`RescanReconcile.cs:153-167`) sets
   `row.IsSelected = false` on p.md while its container is still linked.
   WPF's `TreeView.ChangeSelection` raises the UIA event
   `SelectionItem.ElementRemovedFromSelection` from the row's data peer
   (`TreeView.cs:251-256`, `TreeViewItemAutomationPeer.cs:394-402`), the
   element NVDA holds as its focus object. NVDA maps that event to
   "stateChange", registers it globally, and redirects it to the focus object
   when the sender is the focus element (`UIAHandler/__init__.py:264, 290,
   613-619, 810-817`). The red team found this; my first draft named the
   `IsSelected` property change, which NVDA does not map and drops
   (`:228-240, 1003-1008`).
3. `ReconcileLevel` (`RescanReconcile.cs:246-314`) removes the "Older" group
   from `RootNodes`. The tree's generator unlinks the group's container and
   WPF calls `ItemsControl.ClearContainerForItem`:
   `ClearContainerForItemOverride`, then `TreeViewItem.ClearItemContainer`.
   That clears the row's container too. On a virtualizing tree the path is
   the panel's `OnClearChildren`, `CleanupContainers` and the generator's
   `Remove`. On a tree that does not virtualize it is the row's collection
   view being replaced (`ItemCollection.SetCollectionView`, `OnRefresh`,
   `RemoveAllInternal`). Either way p.md's item peer has no container
   (`ItemAutomationPeer.GetWrapper()` is null).
4. The tree's peer refreshes its children in the layout's automation pass and
   drops the group's peer. Nothing refreshes the group's own peers after
   that: they are out of the tree. Their children list still holds p.md's
   item peer at its index.
5. `ItemAutomationPeer.IsEnabledCore()`:

   ```csharp
   AutomationPeer wrapperPeer = GetWrapperPeer();
   if (wrapperPeer != null) return wrapperPeer.IsEnabled();
   else ThrowElementNotAvailableException();
   return false;
   ```

   `ThrowElementNotAvailableException()` throws only when
   `!IsItemInAutomationTree()`, and that test is
   `parent.Children[Index] == this`. The stale list makes it true. So the
   dead row's element answers `IsEnabled == false` with no error.
6. NVDA's stateChange speaks the focus object's changed states
   (`NVDAObjects/__init__.py:1338-1352`). `_get_states` reads
   `UIA_IsEnabledPropertyId` with "on error, enabled"
   (`NVDAObjects/UIA/__init__.py:2056-2062`): it adds "unavailable" only for
   an explicit False. NVDA's read is served by the app's dispatcher after the
   publication's turn, when the row is already stale. So it says
   "unavailable".

Why the control is silent: the group stays in the tree, the handler lays out
in the same turn (`MainWindow.xaml.cs:739`), the automation pass refreshes the
group's children, p.md's peer is no longer listed, the read throws "element
not available", and NVDA adds no state.

What I withdrew: route R2 (an `UpdatePeer` on the stale peer raising an
IsEnabled property change). `UpdateSubtree` never visits a peer its parent has
dropped (`AutomationPeer.cs:2093-2101`), so no IsEnabled event fires on main
by reading. P1 still records IsEnabled events to show it.

The class: any row whose ancestor row leaves the tree in the same publication.
The stale answer needs no selection. The spoken "unavailable" needs the event,
so it needs the keys on a selected row (the usual case: arrows select). Cases:
a date group emptied by a delete; a folder a rescan removes with the keys on a
row inside it; a nested folder; a publication that replaces every row. In the
last one (`kept.Count == 0`, `RescanReconcile.cs:112-116`, an `ItemsSource`
swap) `DeselectBeforeRemoval` does not run, and WPF raises the selection
events itself (`TreeView.OnItemsChanged` on Reset, `SelectFirstItem`,
`ChangeSelection`; `TreeView.cs:410-420, 443-455`). So no change to the view
model can avoid the event: a selected row's removal raises it either way.

Four trees are landing trees: the Files tree (`MainWindow.xaml:1461`,
Recycling), the Tags tree (`MainWindow.xaml:1314`, not virtualizing, cleared
and refilled on every refresh by `ApplyTags`, `FilesSidebarViewModel.cs:1785`),
the canvas outline (`Canvas/CanvasOutlineView.cs:171`, Standard) and the
Connections tree (`Graph/ConnectionsLeafView.cs:143`, Standard).

### 2.3 Predictions, written before any run, and what W measured

| Arm | Predicted `IsEnabled` of the dead row | W measured (stock WPF 10.0.16) |
|---|---|---|
| group (parent leaves, virtualizing) | false, no error | false, no error; still false after layout, the subtree update and a client walk |
| control (row leaves, parent stays) | element not available | false until the next layout, then element not available |
| nested (grandparent leaves) | false at both levels | false for the sub-folder, its row and the row's sibling |
| replaced (every root replaced) | false | a row under a root: false, for good. A root itself: false until layout, then not available |
| not virtualizing (the Tags tree's shape) | true (the detached container answers) | WRONG: false, no error, the same as virtualizing |
| group, after `ResetChildrenCache` on the leaving parent's peer | element not available | element not available |

Predictions for P1 and P2 (not run): group arm, one
`ElementRemovedFromSelection` from p.md's element, and a read of that
element's `IsEnabled` made when the client handles the event returns False;
NVDA says "unavailable". Control arm, the same event, the read throws; NVDA is
silent. Unselected arm (keys on an unselected row in a leaving group): no
event from the row, no "unavailable", and the element still reads False
afterwards. Replaced arm: the event comes from WPF's own selection change.

### 2.4 W: windowless probe on stock WPF (run 2026-12-20, four runs)

A PowerShell 7.6.11 script on .NET 10.0.16, the desktop runtime the app
targets (PresentationFramework file version 10.0.1626.57010). A stock
`TreeView` subclass with no window, measured and arranged by hand, with the
Files tree's virtualization settings and its two-way `IsSelected` and
`IsExpanded` bindings. The tree's peer is put on the layout manager's event
list, as a hosted root's is, so layout runs the peers' subtree update. The
probe walks the peers as a client would, holds a row's item peer, changes the
collection the way the publication does (deselect, then remove), and reads the
held peer after the change, after layout, after an explicit subtree update and
after a second client walk.

Files: `probe0\w-probe.ps1`; `probe0\w-probe.out.txt` (run 4, 440 lines, the
design as section 4.1 states it); `w-probe.run3.out.txt` (run 3) and
`w-probe.run1.out.txt` (run 1) for the earlier designs. The red team's own
probes with UIA listeners registered: `redteam\r1-probe.ps1`,
`redteam\r2-probe.ps1` and their outputs.

What it shows:

1. Steps 3 to 5 hold in stock WPF. When the group leaves, WPF clears the
   group's container and then the row's (`containers cleared: tree:Older,
   item:p`). The held row peer reads `IsEnabled=False`, its container gone,
   and it is still "listed by parent". Layout, the subtree update and a
   client walk do not change that. The tree no longer lists any peer named p
   or Older.
2. The control differs as C1 says: after layout the row is "not listed" and
   the read throws `ElementNotAvailableException`.
3. The class is as wide as read, and wider in one place. A grandparent that
   leaves strands every level under it. A replaced tree strands every row
   below the roots. A tree that does not virtualize behaves the same. My
   prediction for that arm was wrong, so the Tags tree has the defect in
   full. The red team's arms C1 to C3 show the same for an `ItemsSource` swap
   (the app's `RootNodes = fresh`).
4. Anatomy. The row's parent is the group's item peer. The group's item peer
   and the group container's own peer hold one shared children list.
   `ResetChildrenCache()` on the container's own peer makes the item peer
   list nothing (it has no container to ask), and the row then throws. When a
   row was listed by the container's own peer with no item peer (the "wrapper
   parent" arm), the same call refreshes that peer's list and the row throws.
   A reset of the item peer alone fixes the first shape and not the second.
5. The design works in every collection arm (the FIX rows): group, nested,
   replaced, wrapper parent, virtualizing and not. The dead row throws at
   once after the change, before any layout. Zero drains ran inside layout.
6. Two earlier shapes of the design failed and are kept as mutations. Run 1
   asked `ItemsControlFromItemContainer` whether a container was still
   linked; a cleared container is still a visual child of its owner's panel,
   so nested and replaced rows stayed false (M5). Runs 1 to 3 drained on a
   row's Reset; the red team showed that runs inside the generator's unlink
   and inside layout (their R1 arms A1 to A6, R2 arm S1), and my run 4
   counts it: one scroll of a recycling tree made 76 resets, 65 of them
   inside layout. The design as stated makes 0 resets on a scroll, drops 76
   records, and leaves the record empty.
7. A kept row that moves in one turn (CB-40 removes it and inserts it again;
   also `ObservableCollection.Move`). With and without the design, a fresh
   client walk after layout finds the same peers for the folder and its rows,
   they answer enabled, the rows under the folder are all there and the
   selection is kept. One difference: with the design, between the layout
   and the next walk or subtree update, the moved folder's sub-rows are "not
   listed" by their parent (they answer enabled, since their containers
   exist). After the subtree update they are listed again. Whether a client
   can see that window on the app is P1's moved arm and the existing client
   suites (section 5).
8. A row that left and comes back in a later turn (a layout between): stock
   WPF makes new peers for it. Without the design the old held folder peer
   still lists its old rows and they answer by item lookup; with the design
   the old folder peer lists nothing, and the old row peer still answers by
   item lookup. Old elements of a row that left are not promised by any
   contract; noted.
9. Cost: replacing 40 groups of 10 rows with 229 peers walked, twice each:
   8.3 and 6.9 ms without, 7.1 and 7.1 ms with (88 containers, 88 resets).
   Within the run-to-run spread. The red team measured the same with
   listeners registered (R1 arms E0 to E5, 76 resets).
10. Scrolling, without the design and with it: a held row under a
    scrolled-out parent reads `IsEnabled=False` until it scrolls back. That
    is stock WPF and CB-18 leaves it (section 9, F-3).

Limits of W, stated: no HWND, so no UIA client, no real events and no NVDA; a
stock tree, not `LandingTreeView`; the automation pass is stood in for by the
event-list call; my runs registered no listeners, so `UpdateSubtree` compared
no properties and raised no structure-changed events (the red team's R1 arms
E1 and E2 registered listeners in WPF's event table and agree with W); Clear
plus Add stood in for the `ItemsSource` swap (R1 arms C1 to C3 cover the
swap).

A boundary W shows and CB-18 does not move: a row that leaves alone under a
staying parent answers false between the removal and the next layout. That is
WPF's own in-tree refresh. In the delete path the window's handler lays out in
the same turn before the keys move, and the issue's control arm is silent. P1
records the control arm to confirm.

### 2.5 P1: hosted probe on main under a UI Automation client. Run 2026-12-20: it agrees

**Result.** P1 ran as the facts themselves on main's product file (the
`red-main` build), not as the separate probe partial planned below, and as the
gate journey on main's app. The cause is the one 2.2 names.

- Unit host, a client on other threads (`AClientHearingARowDeselectedNeverReadsItDisabled`,
  `run-red-main-client-20261220-111629.log`): the client heard
  `ElementRemovedFromSelection` from p.md's held row twice, and its read of the
  row's enabled state inside the handler was `False` both times. The element
  held from before the delete read `False`.
- In process (`run-red-main-files-20261220-111621.log`): the group arm, the
  folder arm, the replaced arm and the Tags arm each "answered enabled: False";
  the control arm (the row leaves alone) passed, "not available".
- The app, main's Release build under FlaUI, the Delete key
  (`gate-base-20261220-112218.log`): the in-handler read was `False`. The
  client also heard five focus events from "Today, group" with four from an
  element it could not read between them. On the head
  (`gate-head-20261220-112602.log`): "not available", one focus event.
- Not run: the unselected and moved arms as their own probes (the pin facts
  cover moved rows and pass at the head), and the structure-changed count.
  The record went on #1671 at 11:27 (issuecomment-7890290129), by ruling 3.

The plan as written before the run:

A probe partial `FilesRegionLandingTests.Cb18Step0Probe.cs`, never committed,
in the shape of CB-41's `Cb41Client`: a client on other threads with handlers
for focus, for the SelectionItem automation events (`ElementSelected`,
`ElementAddedToSelection`, `ElementRemovedFromSelection`), for property
changes (IsEnabled, IsSelected, ItemStatus, Name) and for structure changes.
In the selection handler the client reads the sender's `IsEnabled` at once and
records "False", "True" or "not available". That is the read NVDA makes.

Arms: group (the issue's vault, Delete on p.md); control; folder (a rescan
removes a folder with the keys on a selected row inside it); unselected;
replaced (grouping toggled with the keys on a row); moved (a pin that
displaces rows, with every row's element held, as `FilesPinRowsTests` does).

Recorded per arm: every event between the delete and the landing with runtime
id, kind, value and milliseconds; the read made in the selection handler; the
old row element's `IsEnabled` after the landing; the in-process
`rowPeer.IsEnabled()`; whether the row's container is null; the number of
focus changes. On the head: the same, plus the structure-changed events the
resets raise (Narrator and JAWS receive them; NVDA registers no handler for
them), and the time of the replaced arm.

### 2.6 P2: NVDA spot on main. Waiting for the desktop

NVDA with UIA debug logging in a copied profile, the group arm and the control
arm, speech and the `handleAutomationEvent` lines (the selection event) from
NVDA's log. Reuses the shapes of
`cb41\nvda\cb41lib.ps1` in Principal W's working notes and
`nvda-pass.ps1`. Under the desktop lock, launcher with `-Root`, no modifier
held. P2 cannot see structure-changed events; P1 does.

### 2.7 If it does not reproduce

If P1's selection-handler read is "not available" in the group arm on main and
P2 has no "unavailable", CB-40 and CB-41 removed the spoken defect on the way.
I send the lead the traces and stop before product code. The lead decides
whether #1671 closes by decision with the gate journey as its pin. W says the
stale element is still there in stock WPF, so I expect it to reproduce.

### 2.8 Ruled out as the cause, by reading

- #1955's deferred Files-tree items (comments 7279354013 and 7287169201): the
  results list's mark, the detached placeholder selection, a returning result
  listed unmarked, the detached-pick record, the dual pane not re-listing,
  the palette and sheet restore. None touches a tree row's enabled state.
- #2110 and #2111: results list and dual pane, not the tree's peers.
- The #1867 class (`CommandKeysFirst`): a trigger disabling a control under
  the keys. Nothing writes `IsEnabled` on a Files row
  (`MainWindow.xaml:1461-1489`).

## 3. Drift check (reading 04 at 1ec9bf31 against main at dada884f)

| Claim in `reading/04_focus_and_peers.md` | On main |
|---|---|
| `DeleteSelectedAsync` at `FilesSidebarViewModel.cs:1972-2039` | :2193-2263 |
| `ApplyTreeRefresh` at `TreeOperations.cs:620-650` | :706 onward |
| `PublishKeepingUnchangedRows` at `RescanReconcile.cs:86-115` | :97-135; takes `keysRow`, returns the moved rows |
| `DeselectBeforeRemoval` at :128-141 | :153-167 |
| `ReconcileSelectionAfterPublication` at `FileManagement.cs:687-735` | :799-883; new `keysRow`, `listRowFile`, `moved` parameters |
| `NearestSurvivor` at :923-952 | :1139-1168 |
| Window handler at `MainWindow.xaml.cs:619-641` | `FileSidebar_TreeSelectionRestored` :690-765 |
| `LandNearVanishedSelection` at `ShellRegions.cs:1183-1187` | :1303-1307 |
| `KeysOnARemovedFilesRow` at :1192-1195 | :1312-1315 |
| Tree XAML at `MainWindow.xaml:1428-1456` | :1461-1489 |

The red team spot-checked these lines and found them right.

The mechanism the reading describes still stands by reading: deselect before
removal, the group removed from `RootNodes`, the landing in the same turn.
New since the reading: the handler is raised twice in the delete case (first
by `ConsumePendingSelection` with nothing recorded, which queues the
Input-priority fallback; then by `RecordSelectionLanding`, which lands at
once). The keys still land once.

The reading's two candidate causes (the selection change on the focused row;
the end-of-layout automation pass) are both parts of C1: the first is the
trigger, the second is why the control case is silent. The reading's fix shape
("move the keys first, then let the row go") is option 3 below.

The plan's shared-file table names CB-18 for `FilesSidebarViewModel*.cs` and
`focus_integrity_manifest.json`. Under the recommended design CB-18 edits
neither (section 6).

## 4. Design

### 4.1 Recommended: option 2, the leaving parent forgets its rows

Make WPF's own "not available" logic apply. When a container leaves a landing
tree in a collection change, reset the children cache of that container's
peer, so a row peer under it is no longer "in the automation tree" and every
read of it throws `ElementNotAvailableException`, as it does when only the row
leaves.

In `LandingTree.cs`:

- Record. `ClearContainerForItemOverride(element, item)` on `LandingTreeView`
  and `LandingTreeViewItem`: call base, then record the leaving container
  with its own peer, if it has one (`UIElementAutomationPeer.FromElement`,
  which never creates one). WPF calls this for every leaving container,
  nested ones included (W: `tree:F, item:G, item:r, item:x`). A container
  with no peer has no row peer under it, since row peers are made by the
  parent container's peer. The record is per thread.
- Drain. `LandingTreeView.OnItemsChanged` on every action, and
  `LandingTreeViewItem.OnItemsChanged` on Remove, Replace and Move:
  after base, `ResetChildrenCache()` on each recorded peer whose container
  its owner's generator no longer knows
  (`ItemContainerGenerator.ItemFromContainer` is unset), then empty the
  record. These run in the turn of the view model's collection change, after
  the generator has finished unlinking. A client's read is served by the
  dispatcher, so it cannot land between the removal and the drain.
- Never on a row's Reset. A row's Reset is its own teardown (inside the
  owner generator's unlink) or a container being prepared (inside layout).
  The owner's change that follows drains what the teardown recorded.
- Drop. The first record of a turn queues one callback at Send priority that
  empties whatever no collection change drained (containers cleared by
  scrolling), with no reset. So the record never holds a container past its
  turn, and CB-18 changes nothing when no collection changes.

One reset per leaving container that has a peer, on the container's own peer
only (W, anatomy).

The reset is never made inside a peer override, inside layout or inside a
generator's unlink. WPF rejects a recursive peer call, and thrown during
layout that ended the app once (PR #1861, `AutomationLandmark.cs:440-463`).
W run 4 counts 0 drains inside layout in every arm.

What it keeps: the publication code is untouched, so the rules in contract 40
stand as written: deselect before removal, the keys move once, a gone row
lands on the nearest survivor unselected, `RealizedRowHold`, `KeysRowProbe`.
No new focus site, no new or changed spoken sentence, no FFI change.

Cost: one product file, about 70 lines. Risks:

- R-a: after the reset the row peer must throw, not answer. Measured by W in
  every arm, and by the red team with listeners registered.
- R-b: with a structure-changed listener, the reset raises structure-changed
  events (child removed, or bulk) from peers that left the tree. NVDA has no
  handler for them; Narrator and JAWS receive them. P1 records them. Not
  measured: whether either reader speaks anything for them.
- R-c: cost on a large publication. W: none measurable for 88 containers.
  P1 times the replaced arm on the app.
- R-d: the drain's sites. A tree-level change or a row's Remove, Replace or
  Move made inside layout or inside a peer's public call would put the reset
  there. By reading, the view models make those changes from dispatcher
  turns and commands only. The diff red team is asked to look for a
  counter-example, and the hosted suites run with the fix.
- R-e: a moved row's sub-rows are "not listed" by their parent between the
  layout and the next subtree update (W, point 7). The existing client
  suites that hold every row's element across a publication
  (`FilesPinRowsTests` with `TreeClient.AssertEveryHeldRowShown`, and the
  CB-40 publication and rescan landing suites in
  `FilesRegionLandingTests*.cs`) are required regression runs with the fix,
  and P1 has a moved arm.
- R-f: a row whose children are cleared while the row stays (a row-level
  Reset) is not drained. No landing tree does that today (the Files tree
  removes rows one by one or swaps the root; the Tags tree clears its root).
  Stated as a limit.

### 4.2 Option 1: item peers that throw when their container is gone. Rejected

Scope: every member of a custom data peer would need overriding (enabled,
name, patterns, bounds), on four trees and their subclasses. The first draft
also argued a crash risk (`UpdateSubtree` calling `IsEnabledCore` on a stale
peer); the red team showed `UpdateSubtree` never visits a peer its parent
dropped, so that risk was argued, not measured.

### 4.3 Option 3: move the keys first, then let the row go (the reading's shape)

Land the keys on the survivor before `DeselectBeforeRemoval` and the removal.
NVDA's focus object is then no longer the dead row when the selection event
arrives. Not recommended:

- It fixes NVDA by event order only. The dead element still answers
  "enabled: false" to any later read (object navigation, another reader).
- It cannot cover the replaced tree, where WPF raises the event itself.
- It is a change in the publication code CB-40 and CB-41 just rewrote
  (`RescanReconcile.cs`, `FileManagement.cs`, `TreeOperations.cs`,
  `MainWindow.xaml.cs`), with a new focus site and a manifest row.
- When a named successor or a Reveal's seat also lands, the keys would move
  twice. That breaks WB-6's "the keys move once".
- The survivor must be known before the publication, and `NearestSurvivor`
  runs after it.

Cost: 4 to 6 product files, size L.

The red team looked for a fourth option (view model, XAML, another WPF hook)
and found none that stands alone.

### 4.4 Scope

The fix sits in the shared base, so it covers the Files tree, the Tags tree,
the canvas outline and the Connections tree in one change. Each tree it
claims gets a fact seen red (section 5).

## 5. Facts (each seen red first on the head without the fix)

Hosted, in a new partial
`tests/SlateWindows.Tests/FilesRegionLandingTests.LeavingRows.cs`:

1. `ARowThatLeavesWithItsDateGroupAnswersNotAvailable`: the issue's vault,
   keys on p.md, the row's item peer held, Delete through the sidebar. After
   the landing: `rowPeer.IsEnabled()` throws `ElementNotAvailableException`;
   the keys are on "Today", unselected; nothing is selected.
2. `AClientHearingARowDeselectedNeverReadsItDisabled`: the same through an
   out-of-thread UI Automation client (the shape of
   `FilesPinRowsTests.TreeClient`, with a SelectionItem event handler): in
   the handler for `ElementRemovedFromSelection` the client reads the
   sender's `IsEnabled`; the read throws "not available" and is never False.
   The held element reads the same after the landing. One focus change, to
   the "Today" header.
3. `ARowInsideAFolderARescanRemovesAnswersNotAvailable`: a folder with a
   sub-folder, keys on a row in the sub-folder, the outer folder removed on
   disk, a rescan. The row's peer and the sub-folder's peer both throw.
4. `ARowThatLeavesAloneAnswersNotAvailable`: the control. Green on main; it
   pins the behaviour the fix copies. Labelled a control, not seen red.
5. `ARowOfAReplacedTreeAnswersNotAvailable`: grouping toggled with a row's
   peer held.

Hosted, in a new file `tests/SlateWindows.Tests/LandingTreeTests.cs`:

6. `ALandingTreesLeavingParentForgetsItsRows`: a theory over a bare
   `LandingTreeView`, `CanvasOutlineTree` and `ConnectionsTree` (each where
   it constructs bare; otherwise through its view), virtualizing and not,
   Remove, Reset and an `ItemsSource` swap, a row two levels down, and a row
   listed by the parent container's own peer with no item peer. Each read is
   made right after the collection change, before any pump or layout.
7. `AScrollResetsNothingAndKeepsNoRecord`: a tall landing tree with a client
   walk done, scrolled to the end and back: no peer is reset and the record
   is empty after the turn.

Hosted, beside the Tags tree's existing tests:

8. `ANestedTagThatLeavesOnARefreshAnswersNotAvailable`: keys on a nested
   tag, its peer held, a save's refresh (`ApplyTags`) that drops the parent
   tag. The held peer throws; the keys land by the tree's existing rule.

Gate, in `tests/SlateWindows.AccessibilityTests/ShellAccessibilityTests.FilesTree.cs`:

9. `FilesTree_DeletingAGroupsLastNoteLandsOnceAndNeverReadsUnavailable`: the
   issue's vault, Group by date, focus on p.md, the Delete key. A client
   records focus-changed and SelectionItem events from the key to the
   landing and writes them to the test output. Asserts: the element named by
   `ElementRemovedFromSelection`, read in the handler, is "not available"
   and never False; one focus change, to the "Today" header; the held p.md
   element reads "not available" after the landing. This is the issue's
   "done when" pin.

Required regression runs with the fix (existing suites, section 4.1 R-e):
`FilesPinRowsTests`, `FilesRegionLandingTests*`, and the whole unit project
before the push.

Mutations (each must turn the named facts red):

- M1: no drain in `LandingTreeView.OnItemsChanged`: 1, 2, 5, 6, 8, 9.
- M1b: no drain in `LandingTreeViewItem.OnItemsChanged`: 6 (a parent removed
  from inside a folder), and 3 if the rescan removes a nested folder.
- M2: no record in `LandingTreeViewItem` (nested containers): 3, 6.
- M3: the reset goes to the peer's `EventsSource` instead of the container's
  own peer: 6 (the arm with no item peer). W shows the other facts stay
  green under M3, so that arm is the only pin of the choice.
- M4: the tree's drain skips Reset: 5, 6, 8.
- M5: the still-linked test asks `ItemsControlFromItemContainer` instead of
  the owner's generator (W run 1): 3, 5, 6.
- M6: a row drains on its Reset (W runs 1 to 3): 7.
- M7: no drop callback: 7 (the record is not empty).

With the drop in place of a resetting backstop, nothing but the drain resets,
so no mutation is masked by a pump.

## 6. Files and overlap

Product:

- `apps/slate-windows/src/SlateWindows/LandingTree.cs`. No other product file.

Tests:

- `apps/slate-windows/tests/SlateWindows.Tests/FilesRegionLandingTests.LeavingRows.cs` (new).
- `apps/slate-windows/tests/SlateWindows.Tests/LandingTreeTests.cs` (new).
- The Tags tree's existing test file (named when the worktree build starts),
  one fact.
- `apps/slate-windows/tests/SlateWindows.AccessibilityTests/ShellAccessibilityTests.FilesTree.cs`.

New `.cs` files are `git add`ed and then given the header by
`python3 scripts/apply-license-header.py`.

Documents:

- `docs/plans/40_nvda_matrix_remediation_contracts.md`: a CB-18 section
  (appended; WB-6's, CB-40's and CB-41's sections untouched).
- `docs/plans/47_windows_core_closeout_plan.md`: §2.6/§3.1 record, by the
  lead's convention.

Not edited: any `FilesSidebarViewModel*.cs`, `MainWindow*.cs`,
`MainWindow.xaml`, `focus_integrity_manifest.json`. The manifest's census
scrapes state writes, items-source writes, removals on observed collections,
content swaps and commands; a peer reset and a plain list are none of them
(the red team checked `FocusIntegrityManifestCensus.cs:101, 490, 646-651`).
The trigger ledger and the parity matrix are untouched (no `A11yEvent` site,
no command). No new test reads a census-only path.

Overlap with Principal B (CB-45d): none. The lead confirmed B has no Windows
product file. Contract 40 is the only shared document I append to.

## 7. Screen-reader phrases owed (NVDA spot check, base and head)

Group arm, base (main), expected from the issue and CB-40's landing:
"Moved p.md to the Recycle Bin.", "unavailable", then
"Today, group, not selected, expanded, 1 of 1, level 1" once (and the
missing-tab line when the note is open).

Group arm, head: "Moved p.md to the Recycle Bin.", then the landing row once.
No "unavailable".

Control arm, base and head: the report, then the neighbour row. No
"unavailable".

Recorded from NVDA's log on base and head, 2026-12-20, NVDA 2026.3.1. No
sentence is added or changed, so the plan's NVDA spot check is the whole pass.

| Arm | Build | Spoken after "delete" and the two progress lines, in order |
|---|---|---|
| group | main (A58A0B907E08) | "Moved p.md to the Recycle Bin." / "unavailable" / "level 1, Today, group, not selected, expanded, 1 of 1" / "p.md is missing from disk. Open editor content was preserved." |
| group | head (D4E97D41169B) | "Moved p.md to the Recycle Bin." / "level 1, Today, group, not selected, expanded, 1 of 1" / "p.md is missing from disk. Open editor content was preserved." |
| control | main | "p.md is missing from disk. Open editor content was preserved." / "Moved p.md to the Recycle Bin." / "q.md, file, not selected, 1 of 1, level 2" |
| control | head | "Moved p.md to the Recycle Bin." / "q.md, file, not selected, 1 of 1, level 2" / "p.md is missing from disk. Open editor content was preserved." |

The order of the report and the missing-from-disk line differs between the
two control runs by a millisecond or two (two notifications raised 40 ms
apart); neither is this change's. "Today" is read once on main today, not
twice as the issue recorded: CB-40 and CB-41 changed that.

## 8. #1954 (Mac owed) and #1955 (deferred finds)

- #1954: nothing owed. The defect is a WPF automation peer answering for a
  row whose container was cleared. No core change, no FFI change, no spoken
  sentence added or changed. Not measured on Mac; nothing suggests VoiceOver
  has a twin.
- #1955: one candidate line, F-3 below, if the lead defers it there.

## 9. Found on the way

- F-1: the same stale answer for a row whose parent leaves in the Tags tree,
  the canvas outline and the Connections tree. W measured both shapes on
  stock WPF. The Tags tree clears and refills on every refresh, so it is the
  most exposed. Fixed here, same file (small), each with its fact seen red
  (facts 6 and 8).
- F-2: `ConsumePendingSelection` raises `TreeSelectionRestored` before
  anything is recorded, which queues an Input-priority fallback that later
  finds nothing to do. Harmless by reading. Not changed.
- F-3: a row under a parent that scrolled out of a virtualizing tree reads
  `IsEnabled=False` to a client that holds it, until it scrolls back (W run
  4, both virtualization modes, stock WPF). The keys' row is never
  virtualized, so a reader's focus object is not affected; object navigation
  on a held row could say "unavailable". Not fixed here: the only fix I see
  resets peers inside layout (M6). Call 8.
  **On the app (2026-12-20): not reproduced.** An out-of-process UI Automation
  client held a row inside an open folder and scrolled the Files tree to its
  end, with the folder as the first row and then as the second. The folder
  and its rows stayed in the UIA tree and the held row read enabled True
  throughout, on main's app and on the head's. So F-3 stands as "measured on
  stock WPF in process; not reproduced on the app by an out-of-process
  client". Not filed (the lead's call).

## 10. Calls for the lead

1. Which design. Recommend option 2. Cost: one product file, size S to M.
   Option 3 costs 4 to 6 files in the publication code, a second focus
   change in some paths, and does not cover a replaced tree.
2. Where the drain runs. Recommend: the tree on every change, a row on
   Remove, Replace and Move, never on a row's Reset, and leftovers dropped
   with no reset. Cost: rows cleared by a row-level Reset on a staying row
   are not covered (none exists today). The alternative (a resetting
   backstop at Send) covers that and F-3 in Standard mode, but resets peers
   on every scroll and, in Recycling mode, inside layout: the #1861 class.
3. The §10 record on #1671. Recommend: I post the diagnosis comment when W
   and P1 agree, with P1's event trace; P2's speech is added to the issue
   when the desktop is free. If you want the comment now (W only, marked as
   stock WPF and not yet the app), say so.
4. Scope. Recommend the fix covers every landing tree, with facts 6 and 8
   as their red-first tests. Cost: two facts. Alternative: claim the Files
   tree only in the PR and file the other three; the code would still change
   them, so I do not recommend it.
5. The focus manifest. Recommend no row (section 6). Confirm, since the
   plan's table names CB-18 for it.
6. Product code before the desktop is free. Hosted facts open a WPF window
   in the test process, so they are windowed runs. Recommend: I write the
   facts and the fix in the worktree and build, and run nothing hosted until
   you clear the desktop. If a build is also unwelcome now, I wait.
7. The gate journey's Delete sends one temporary note to the Recycle Bin of
   the machine that runs the gate (a job VM; locally, the desktop). If the
   app has no seam for that in the gate, recommend accepting it and emptying
   nothing. Alternative: the journey deletes the file on disk and lets the
   watcher publish, which exercises the same class without the trash's
   report.
8. F-3 (a scrolled-out parent's rows read disabled). Recommend: I confirm it
   on the app in P1 with one more arm, then file it as its own issue
   (pre-existing, stock WPF, needs a design that does not reset inside
   layout). Cost here: one probe arm.
9. If P1 or P2 does not reproduce on main: section 2.7. Recommend closing by
   decision with fact 9 kept as the pin, and still taking the peer fix if
   P1 shows the stale answer without speech.

No owner-only question. R-b (what Narrator and JAWS do with structure-changed
events from peers that left) is unmeasured; the plan asks CB-18 for an NVDA
spot check only. If the lead wants a Narrator spot on the head, that is one
more pass under the lock.

### The lead's rulings (2026-12-20)

1. Option 2: yes.
2. Drain sites as recommended: yes.
3. The #1671 record is posted after the app probe (P1) agrees, not before.
4. All four landing trees, each with a red-first fact.
5. No manifest row, provided the focus-integrity census passes unchanged at
   the head. If it asks for a row, add it.
6. Write the facts and the fix and build now, one `dotnet build` at a time
   with `MSBUILDDISABLENODEREUSE=1`. Nothing windowed or hosted, and no whole
   unit run, until the lead says the desktop is free.
7. The Recycle Bin is accepted. The PR names that a local gate run leaves one
   temporary note in this desktop's bin.
8. F-3: confirm on the app in P1, then file it. Not fixed here.
9. If it does not reproduce on main: bring the evidence. Closing by decision
   is the owner's call; the lead puts it to them with the gate journey as
   the pin.

Screen readers: the NVDA spot check is required. After it, one short Narrator
spot of the same steps if the desktop allows, since the reset raises
structure-changed events. JAWS goes under "not delivered".

## 11. Red team record (spec, Opus xhigh, 2026-12-20)

No blocker, five majors, four minors, two notes. All folded in.

| # | Finding | Severity | What changed |
|---|---|---|---|
| 1 | The trigger is the `ElementRemovedFromSelection` event, not the IsSelected property change; NVDA drops that property. P1, P2 and the gate fact could not see it. | major | §2.2 steps 2 and 6 rewritten; R2 withdrawn; P1 has SelectionItem handlers and reads in the handler; P2 reads `handleAutomationEvent`; facts 2 and 9 assert the in-handler read; the vacuous "no IsEnabled event" clause is gone; the unselected arm's prediction restated. I checked the two citations (`uia_handler.py:264`, `TreeView.cs:253-256`). |
| 2 | The drain ran inside the generator's unlink and inside layout (a row's Reset), against §4.1's own claim. | major | Drain sites changed (section 4.1); R-d rewritten; call 2 added; my run 4 reproduces it (65 of 76 resets inside layout on a recycling scroll) and shows 0 with the new sites. |
| 3 | The resetting backstop masked M1 and M4 and was pinned by nothing. | major | The backstop is a drop, not a reset; fact 7 and M6, M7 pin it; fact 6 reads before any pump. |
| 4 | "CB-40/CB-41 untouched" was unmeasured, and W's moved arms did not say what §2.4 said. | major | §2.4 points 7 and 8 corrected to the output; R-e added; the client suites are named as required runs; P1 has a moved arm. |
| 5 | F-1 was "fixed here" with no failing test per tree. | major | Facts 6 (three tree types) and 8 (Tags); call 4. The scroll cost the finding names is gone with the drop. |
| 6 | W's limits left out listeners, scrolling and the swap. | minor | Limits listed; R1 cited; a scroll arm added to W. |
| 7 | The replaced arm has a different trigger (WPF's own selection change). | minor | §2.2's class paragraph, §2.3's prediction, §4.3. |
| 8 | Option 1's crash reason was argued, not measured. | minor | §4.2 leads with scope. |
| 9 | Step 3's mechanism detail. | minor | §2.2 step 3. |
| 10 | Structure-changed events reach Narrator, JAWS and P1's client. | note | R-b, §2.5, §2.6, section 10's last paragraph. |
| 11 | `LandingTreeTests.cs` does not exist. | note | Section 6 says new, with the header step. |

Checked sound by the red team: the drift table's lines; W's numbers against
its output; `IsEnabledCore`, `ThrowElementNotAvailableException`,
`IsItemInAutomationTree`, `IgnoreUpdatePeer` as quoted; NVDA's "on error,
enabled" read; the design with listeners registered (no reset threw); the
`ItemsSource` swap; the manifest census; the ledger and the matrix.

Not checked by anyone yet: P1, P2, Narrator, JAWS; the app's own peers and
the existing suites under the fix; whether UIA core calls back into the
provider when a structure-changed event is raised; whether layout runs inside
a guarded peer call in this app (only the #1861 record says so).

The red team's files: `redteam\r1-probe.ps1`, `r1-probe.out.txt`,
`r2-probe.ps1`, `r2-probe.out.txt`, `r2-probe.err.txt`, `src\` (WPF sources),
`nvda\` (NVDA sources). It changed nothing in the repository.

## 12. Diff red team record

Round 1 (Opus xhigh, 2026-12-20, on `origin/main...9510abc8`, before any
fact had run; report `redteam-diff\report.md`, probes `redteam-diff\d-probe*.ps1`
with their outputs, stock WPF 10.0.16, windowless, the product's
`LeavingRowPeers` pasted in). Verdict: two facts fail by construction on the
head; the fix holds on what it measured.

| # | Finding | Kind | What I did |
|---|---|---|---|
| 1 | The 18 replace-nested arms of fact 6 fail on the head: a Replace reuses the container and clears nothing (`ItemContainerGenerator.OnItemReplaced`), so nothing is recorded (`d-probe.out.txt:42-63`) | measured | Taken, its option (a): no landing tree's rows are replaced or moved in place (`grep` for `.Move(` and an index write on the trees' collections finds none), so the row drains on a Remove only; the arm and the words "Replace or Move" are gone. The spec's design said Remove, Replace and Move: wrong for Replace, and unpinned for Move. A Move now behaves as main does |
| 2 | Fact 7's standard arm fails its premise: Standard mode clears containers in a later Background pass, and the drop empties the record before the drain returns, so `Held > 0` is never seen | measured | Taken: a `Recorded` witness; the fact reads the record after the turn (recorded rose, held 0, resets unchanged) |
| 3 | M5 (still-linked read from the panel alone) survives everything: a cleared container has left its panel by the drain | measured | Taken: M5 is recorded as an equivalent mutation on the facts' paths, the `IsLinked` comment no longer says the panel keeps a cleared container, and section 5's claim for M5 is withdrawn. What the generator test is for (a reused container is its new row's) has a fact of its own, `AChangeAfterAScrollLeavesAContainerThatServesAnotherRow`, and a mutation, M8 (the drain resets every recorded container) |
| 4 | A scrolled-out container is not always dropped unreset: a change to a landing tree's rows later in the same turn resets it (22 of 26 in the probe); and "never inside layout" is not guaranteed where a view clears its rows from a property callback during measure (suspected, no throw expected) | measured / suspected | Comment reworded to say so. The suspected half is not established and is under "not verified" |
| 5 | The client fact read a cached name in the handler; if UI Automation fills the cache after the turn, the event may come without it or not at all | suspected | Taken: no cache request; the sender is named by runtime id for the log, and the assertion is on the reads only |
| 6a | `Assert.All` on the focus changes passes on an empty list | read | Taken: `Assert.NotEmpty` first |
| 6b | The journey presses Delete without `ReassertForegroundForAChord` | read | Not taken: that helper calls `window.Focus()`, which can move the keys off the row the Delete must act on. The journey sets the foreground at its start and checks the keys are on p.md before it registers its listeners |

Its predictions, to be checked against the runs: facts 1, 3, 5, 8 and the
72 remaining arms of fact 6 red on main and green on the head; fact 4 green
on both; facts 2 and 9 green on the head by reading. Its kill matrix on stock
classes: M1 18 arms, M1b 6, M2 24, M3 9 (the container-reach arms only), M4
12, M6 the scroll arms and 6 arms, M7 the recycling scroll arm; M5 none.

Not checked by the red team: any hosted or windowed run, NVDA, Narrator and
JAWS speech, StructureChanged events from reset peers, whether any app path
drains inside layout.

## 13. Runs

| When | Command | Result |
|---|---|---|
| 2026-12-19 | `git fetch`; `git rev-parse origin/main` | dada884f |
| 2026-12-19 | `git diff --stat origin/main -- apps crates docs scripts` in the main checkout | empty: reading the checkout equals origin/main |
| 2026-12-19 | `git worktree add` | failed: no space on C: (0 bytes free); nothing deleted |
| 2026-12-20 | `git worktree add <main checkout>/.claude/worktrees/cb18-date-group-last-note claude/cb18-date-group-last-note` | made, at dada884f |
| 2026-12-20 | `pwsh` version and runtime | 7.6.11, .NET 10.0.16, STA |
| 2026-12-20 | `pwsh -NoProfile -STA -File probe0\w-probe.ps1`, run 1 | exit 0; group false and stays false; the first design failed the nested and replaced arms (still-linked test); `w-probe.run1.out.txt` |
| 2026-12-20 | the same, run 2 (generator test, more arms, anatomy) | exit 0; control throws after layout; every design arm throws; output replaced by run 3 |
| 2026-12-20 | the same, run 3 (own peer only, moved-row arms) | exit 0; the item-peer-only variant fails the wrapper-parent arm; `w-probe.run3.out.txt` |
| 2026-12-20 | red team: `redteam\r1-probe.ps1`, `redteam\r2-probe.ps1` | exit 0 both; with listeners the group arm reads false without the design and throws with it; a row's Reset drains inside unlink and layout |
| 2026-12-20 | the same as run 3, run 4 (drain sites after the red team, drop, scroll arms) | exit 0, 440 lines; every design arm throws at once; 0 drains inside layout; scroll: recorded 76, resets 0, dropped 76, record empty (both modes); the runs 1 to 3 design on a recycling scroll: 76 resets, 65 inside layout; timing 8.3/6.9 ms off, 7.1/7.1 ms on; `w-probe.out.txt` |
| 2026-12-20 | `./apps/slate-windows/generate-bindings.ps1 -Locked` with `CARGO_TARGET_DIR=<main checkout>/target-cb18-date-group-last-note`, `CARGO_BUILD_JOBS=6` | exit 0; `generate-bindings.log` |
| 2026-12-20 | `dotnet build apps/slate-windows/SlateWindows.slnx --configuration Release -m:4` (`MSBUILDDISABLENODEREUSE=1`), the fix and facts 1 to 9 in | exit 0, 0 errors, 8 warnings, all in files this branch does not touch; `build-1.log` |
| 2026-12-20 | `dotnet format apps/slate-windows/SlateWindows.slnx --verify-no-changes --no-restore --include` the six edited C# files | exit 0 |
| 2026-12-20 | base app: `git checkout origin/main -- apps/slate-windows/src/SlateWindows/LandingTree.cs`, `dotnet build apps/slate-windows/src/SlateWindows/SlateWindows.csproj --configuration Release --no-restore`, output copied to `main-app\`, file restored from HEAD | exit 0; `main-app\SlateWindows.dll` A58A0B907E08, no `LeavingRowPeers` in it; `build-base-app.log` |
| 2026-12-20 | `pwsh -NoProfile -File mutations\build-variants.ps1` at 0ffc92f5: the head, `red-main` (main's product file, facts in, the landing tree theory out), `red-off` (the record switched off) and M1, M1b, M2, M3, M4, M5, M6, M7, each built (`dotnet build` of the unit test project, one at a time) and its test output saved under `<main checkout>\target-cb18-date-group-last-note\cb18-builds\` | exit 0; twelve distinct `SlateWindows.dll` hashes, `red-main`'s equal to `main-app`'s; `mutations\mutation-builds.log` holds each diff and hash; worktree clean and rebuilt at the head after |
| 2026-12-20 | the test-wait census's gate list gains the journey's two fixed delays (registration, late arrival); `dotnet build` of the solution, `dotnet format --verify-no-changes --include` the census file | exit 0 both; commit 9510abc8; `head-app\` refreshed from the head's output (0CAE0BF8B1D7) |
| 2026-12-20 | NVDA pass scripts written by an Opus worker from CB-41's (`nvda\nvda-pass.ps1`, `cb18lib.ps1`, `lock.ps1`, `nvda-cfg\`), parse check only | 0 parse errors each; not run |
| 2026-12-20 | diff red team fold-in, commit 737cfa10; `build-variants.ps1` again (adds M8) | exit 0 |
| 2026-12-20 11:09 | `mutations\batch.ps1 -Runs red-main:files,red-main:client,head:cb18` (each `dotnet test <saved build>\SlateWindows.Tests.dll --filter <set>`, under the lock) | red-main files 4 of 5 failed, client failed (read False); head 79 of 81: two test defects of mine (the folder fact's vault had two root rows where the host wants three; the scroll fact read `Recorded` before Standard mode's later clearing pass). Fixed in de1f154b |
| 2026-12-20 11:11 | `build-variants.ps1` at de1f154b | exit 0; head SlateWindows.dll 144DA0CED641; `build-variants-3.out.txt` |
| 2026-12-20 11:16 | `batch.ps1 -Runs red-main:files,red-main:client,red-off:cb18,head:cb18,M1:cb18,...,M8:cb18` | red-main files: 4 failed (facts 1, 3, 5, 8, each "answered enabled: False"), the control passed; red-main client: failed, in-handler read False; red-off: 80 of 81 failed; **head: 81 of 81 passed**; M1 60 failed, M1b 18, M2 73, M3 27, M4 37, M5 0 (equivalent), M6 21, M7 2, M8 1 |
| 2026-12-20 11:23 | `mutations\gate.ps1 -App base` (the journey on main's app, A58A0B907E08) | failed as it should: in-handler read False; 5 focus events from "Today" and 4 unreadable; `gate-base-20261220-112218.log` |
| 2026-12-20 11:26 | `mutations\gate.ps1 -App head` (144DA0CED641) | passed; `gate-head-20261220-112602.log` |
| 2026-12-20 11:27 | `gh issue comment 1671` (the diagnosis record) | issuecomment-7890290129 |
| 2026-12-20 11:27 | `mutations\worktree-run.ps1 -Name censuses` (`FocusIntegrityManifestCensus`, `TestWaitCensus`) | 727 run, 1 failed: the gate-file rule refused `File.SetLastWriteTime` in the journey; now `File.SetLastWriteTimeUtc`, which the rule admits by name |
| 2026-12-20 11:31 | `worktree-run.ps1 -Name regress`, first try | stopped by me after 17 minutes: my filter took in `ConnectionsLeafTests.TheModelOf*` (minutes each); stack in `regress-hang-stack-79188.txt` |
| 2026-12-20 11:53 | `worktree-run.ps1 -Name regress` with `&FullyQualifiedName!~ConnectionsLeafTests.TheModelOf` (FilesPinRowsTests, FilesRegionLandingTests, SelectorLandingTests, ConnectionsLeaf*, CanvasOutline*, the CB-18 classes) | **515 of 515 passed**; `worktree-regress-20261220-115127.log` |
| 2026-12-20 11:58 | commit 05fca051 (contract 40, the matrix clause, the journey's time call); `dotnet build apps/slate-windows/SlateWindows.slnx --configuration Release --no-restore -m:2`; `dotnet format ... --verify-no-changes --include` the journey's file | exit 0 both; `build-5.log` |
| 2026-12-20 12:00 | `git merge origin/main` (21332644, documents only) into the branch: head 353a8534; the same build | exit 0; `build-6.log`; `head-app\` refreshed, SlateWindows.dll D4E97D41169B |
| 2026-12-20 12:01 | `worktree-run.ps1 -Name censuses` (`FocusIntegrityManifestCensus`, `TestWaitCensus`) at 353a8534 | **727 of 727 passed**; no focus manifest row was asked for; `worktree-censuses-20261220-120101.log` |
| 2026-12-20 12:01 | `python scripts/check_windows_census_trait.py`; `python scripts/generate-parity-matrix.py --check`; `python scripts/a11y_trigger_ledger.py --check` | exit 0 each (20 types, 21 tagged; matrix verified; ledger current, 244 keys) |
| 2026-12-20 12:02 | Codex round 1: `node .../codex-companion.mjs adversarial-review --wait --base origin/main --scope branch "<focus>"` at 353a8534 | **Verdict: approve**, no material findings; `codex\round-1.txt` |
| 2026-12-20 12:28 | `pwsh -NoProfile -File nvda\nvda-pass.ps1 -Build base -Sections G,C` (NVDA 2026.3.1, main's app A58A0B907E08) | group arm: "Moved p.md to the Recycle Bin.", **"unavailable"** (+164 ms), "level 1, Today, group, not selected, expanded, 1 of 1", the missing-from-disk line; control: the report, "q.md, file, not selected, 1 of 1, level 2"; app data listing equal before and after; `nvda\nvda-base-20261220-122856.txt` |
| 2026-12-20 12:42 | the same, `-Build head` (D4E97D41169B) | group arm: the report, "level 1, Today, group, not selected, expanded, 1 of 1", the missing-from-disk line; **no "unavailable"**; control as base; `nvda\nvda-head-20261220-123338.txt` |
| 2026-12-20 12:46 | `pwsh -NoProfile -File nvda\f3-probe.ps1 -Build base`, `-Build head`, then base again with the folder second (F-3 on the app; no keys) | F-3 not reproduced: the folder and its rows stayed in the UIA tree while scrolled out, and the held row read enabled True throughout; `nvda\f3-base-20261220-124602.txt`, `f3-head-20261220-124725.txt`, `f3-base-20261220-125148.txt` |
| 2026-12-20 12:53 | Narrator spot by an Opus worker: `pwsh -NoProfile -File nvda\narrator-pass.ps1 -Build base`, then `-Build head` (Narrator 10.0.26100.10075; started and stopped by Ctrl+Win+Enter; last phrase read by Narrator+Ctrl+X) | the same on both builds: before Delete "p.md, file, 1 of 1, selected"; 4 s after Delete the last phrase is the missing-from-disk line, the UIA focus "Today, group" unselected, selection empty; Up selects "Today", Down reaches b.md. Narrator's copy keeps only its last phrase, so whether it spoke the landing row, or anything before it, is not seen. `nvda\narr-base-20261220-125300.txt`, `narr-head-20261220-125455.txt` |
| 2026-12-20 12:57 | `mutations\gate.ps1 -App head`, then `-App base`, at 353a8534 (the journey with the Utc time call) | head passed; base failed as it should (in-handler read False); `gate-head-20261220-125756.log`, `gate-base-20261220-125932.log` |
| 2026-12-20 13:03 | `mutations\gate.ps1 -App head -Filter` the gate's `FilesTree_` journeys | 3 of 3 passed; `gate-head-20261220-130340.log` |
| 2026-12-20 14:32 | `worktree-run.ps1 -Name whole-unit` (the whole unit project at 353a8534) | stopped by me at 14:34 on the lead's hold (main's run on d1335cb7 was queued on the home VMs): 1,029 passed, 0 failed by then; not a result |
| 2026-12-20 14:35 | `git merge origin/main` (d1335cb7, one test file of CB-35b's): head 208e01c7; `dotnet build ... --no-restore -m:2` | exit 0; `build-7.log`; `head-app\` SlateWindows.dll 9ECC4B94716E |
| 2026-12-20 14:37 | `worktree-run.ps1 -Name censuses` at 208e01c7 | 727 of 727 passed; `worktree-censuses-20261220-143708.log` |
| 2026-12-20 14:38 | `worktree-run.ps1 -Name cb18-head` (`FilesLeavingRowClientTests`, `LandingTreeTests`, `FilesRegionLandingTests`) at 208e01c7 | 271 of 271 passed; `worktree-cb18-head-20261220-143822.log` |
| 2026-12-20 16:59 | `worktree-run.ps1 -Name whole-unit`, second start | stopped by me at 17:00: #2191's home jobs began a minute after it took the lock (374 passed, 0 failed; not a result) |
| 2026-12-20 18:24 | `mutations\auto-unit.ps1` (waits until no windows run is unfinished, then `worktree-run.ps1 -Name whole-unit`): the whole unit project at 208e01c7 | 10,464 run, 10,459 passed, 4 skipped, **1 failed**: `AnnouncementNameCensus.EveryShellJourneyRunsTheItemNameCensus` (my journey never ran the item-name census); 1.03 hours; `worktree-whole-unit-20261220-182454.log` |
| 2026-12-20 19:29 | commit a09a6c8a (`AssertItemNamesAreSpeakable(process, "files-last-of-group")` at the journey's landing); `dotnet build ... --no-restore -m:2`; `dotnet format ... --verify-no-changes --include` the journey's file | exit 0 both; `build-8.log`; `head-app\` 4E02E78F7DB8 |
| 2026-12-20 19:30 | `worktree-run.ps1 -Name all-censuses -Filter FullyQualifiedName~SlateWindows.Tests.Censuses` at a09a6c8a (the lead agreed this stands in for a second whole run) | 2,025 run, 2,024 passed, 1 skipped, 0 failed; `worktree-all-censuses-20261220-193018.log` |
| 2026-12-20 19:39 | `mutations\gate.ps1 -App head` at a09a6c8a | passed; `gate-head-20261220-193922.log` |
| 2026-12-20 19:43 | `git push -u origin claude/cb18-date-group-last-note`; `gh pr create` | PR #2193 at a09a6c8a; `closingIssuesReferences`: 1671 only |
| 2026-12-20 19:46 | Codoki on a09a6c8a | "Safe to merge", confidence 5/5, auto-approved; one note not taken (the client fact removes every UIA handler at its end; both client classes run in a collection with parallelization off); `codoki\round-1.json` |
| 2026-12-20 21:56 | the lane on a09a6c8a (`gh pr checks 2193`) | 23 pass, 15 skipped, 0 fail; the shell gate passed, the new journey with it; `mutations\pr-watch.log` |
| 2026-12-20 21:57 | `git merge origin/main` (ab7fb947, #2191), clean; commit 11fe7a14 (contract 40's scrolled-out sentence says what the app probe measured); `generate-bindings.ps1 -Locked` (3 cargo jobs); `dotnet build ... -m:2` | exit 0 each; `generate-bindings-2.log`, `build-9.log`; `head-app\` 2F82045FDA16 |
| 2026-12-20 21:58 | `worktree-run.ps1 -Name cb18-head` (the CB-18 classes, `FilesRegionLandingTests`, `FilesPinRowsTests`, `FocusIntegrityManifestCensus`, `TestWaitCensus`, `AnnouncementNameCensus`) at 11fe7a14; `gate.ps1 -App head` | 1,038 of 1,038 passed; the journey passed; `worktree-cb18-head-20261220-215855.log`, `gate-head-20261220-220129.log` |
| 2026-12-20 (late) | the lead: main green on ab7fb947; `git push` of 11fe7a14; `gh pr edit 2193 --body-file` | pushed; closingIssuesReferences 1671 only |
| 2026-12-20 23:53 | Codoki on 11fe7a14 | "Safe to merge", confidence 5/5, no new reviewable changes; `codoki\round-2-comment.md` |
| 2026-12-21 02:1x | the lane on 11fe7a14 (`gh pr checks 2193`; runs 50731227904 and 50731227926) | 23 pass, 15 skipped, 0 fail; the shell gate passed first time; the PR is 0 behind main (ab7fb947), merge state CLEAN, closingIssuesReferences 1671 only; `mutations\pr-watch.log` |
| 2026-12-21 06:20 UTC | the lead merged #2193 (squash) | main 10196534; #1671 closed by the merge |


## 14. What delivery changed

Delivered as PR #2193, merged 2026-12-21 as 10196534 (head 11fe7a14). The
design held: one product file, `LandingTree.cs`, and the record of leaving
rows drained at the tree's own item changes. What differs from sections 1
to 10 as first written is below, in the order it happened.

- Fact 2 is in a class of its own, `FilesLeavingRowClientTests`
  (`tests/SlateWindows.Tests/FilesLeavingRowClientTests.cs`, new), in the pin
  facts' collection: a connected client turns on what the process raises for
  listeners, so it must not run beside other classes. Its focus assertion is
  the gate journey's (fact 9); fact 1 asserts that every WPF focus change
  after the delete is the "Today" header's container.
- Fact 8 (the Tags tree) is in `FilesRegionLandingTests.LeavingRows.cs`,
  which reaches the Tags helpers of the same partial class.
- `LandOnRow` in `FilesRegionLandingTests.Rescan.cs` is internal, for the
  client fact.
- Fact 6's arms: tree class (bare, canvas outline, Connections) by rows kept
  (all, standard, recycling) by change (remove, clear, source swap, a nested
  remove, a nested replace) by where the client's walk started (the tree's
  element, or the leaving row's container with no item element): 90 arms.
- The helper is `LeavingRowPeers` (`Record`, `Forget`, and the witnesses
  `Held` and `Resets` that fact 7 reads).
- The test-wait census (`tests/SlateWindows.Tests/Censuses/TestWaitCensus.cs`)
  is edited: its gate list of fixed delays gains the journey's two (the
  listeners' registration settling, and the window in which a second focus
  event would arrive). Neither has a state to wait on: both wait for an
  event that must not come. The PR says so, as the census asks.
- The red builds are two: `red-main` is main's product file with the facts
  in and the landing tree theory left out (it reads `LeavingRowPeers`, which
  main does not have); `red-off` is the head with the record switched off,
  for the theory and the scroll fact.
- After the diff red team (section 12): a row drains on a Remove only (the
  spec said Remove, Replace and Move); fact 6 has 72 arms (no replace arm);
  fact 7 reads the record after the turn through a third witness,
  `Recorded`; a new fact, `AChangeAfterAScrollLeavesAContainerThatServesAnotherRow`,
  with mutation M8, pins the still-linked test; M5 is an equivalent mutation
  on the facts' paths; M6 is now "a row drains on a Reset too".
- The three new test files are LF, as the repo's C# is: the license header
  script wrote two of them CRLF on this machine.
- P1 ran as the facts on main's product file and the journey on main's app,
  not as a separate probe partial (section 2.5).
- The folder fact's vault has a third root row, w.md, and lands there: the
  unit host's premise wants three root rows.
- The scroll fact waits for the clearing pass before it reads `Recorded`: a
  tree with a container per row clears them in a later pass.
- The journey sets p.md's time with `File.SetLastWriteTimeUtc`: the gate-file
  rule admits that member and refuses `SetLastWriteTime`.
- Contract 40 has CB-18's section, and the matrix's Files tree row
  (`docs/plans/18_windows_port/w_c_matrix.md`) a clause. Both are edited
  files the spec's section 6 did not name for the matrix.
- The journey found a second thing on main: after the Delete a client hears
  five focus events from "Today" with four unreadable elements between; at
  the head it hears one.
- The journey runs the item-name census at its landing
  (`AssertItemNamesAreSpeakable`): the announcement-name census asks it of
  every journey that launches the shell. The whole unit run found the gap.
- F-3 is not filed: not reproduced on the app by an out-of-process client
  (section 9).
- Narrator: one spot on base and head, the same on both; its speech between
  the report and the landing cannot be read (section 13).
- Contract 40's sentence on a row under a scrolled-out parent was wrong
  against the app probe and was corrected in 11fe7a14: false on stock WPF
  read in process; on the app an out-of-process client holding such a row
  read it enabled throughout.
- Not delivered: JAWS. Not verified: Narrator's speech between the report
  and the landing; the whole unit project after a09a6c8a (every Censuses
  class and the lane's app job stood in).
- Count: found 3, fixed here 1, deferred 0, filed 0 (section 9): F-1, the
  other landing trees, fixed here; F-2, harmless by reading, not changed;
  F-3, recorded and not filed. The journey's missing item-name census call
  and main's repeated focus events after the Delete are the chunk's own.
