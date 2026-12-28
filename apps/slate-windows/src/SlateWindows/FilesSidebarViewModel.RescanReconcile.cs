// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.ObjectModel;
using System.Diagnostics;

namespace SlateWindows;

/// <summary>
/// Plan 43 PR 20b (#1267), #1515 and plan 44 WB-6 (#1522): every publication
/// of the tree — a rescan's (a watcher run's, a Refresh's, a foreground
/// rescan's) and an organic one's — keeps every row whose file, folder or
/// date group is still there, at every level the tree shows.
/// </summary>
/// <remarks>
/// <para>
/// A publication used to replace every node, so every row the reader or a
/// scan held let go of its container, and UI Automation then read a row the
/// tree no longer had: no rectangle, no place in its set, and its item's type
/// name for its name. The shell gate met both halves on 2026-10-18: axe-windows
/// read such a row mid-scan in the Templates journey, where the journey's own
/// template file started a watcher run under the open picker, and the shell
/// journey's held note row refused SetFocus. With the vault watcher a
/// publication can come at any moment — under a reader on a row, or under an
/// open dialog.
/// </para>
/// <para>
/// So a publication reconciles the tree in place, level by level. A
/// row the fresh listing still shows — the same path, name, kind, level and
/// expansion — stays the same node, so its row stays and so does its UI
/// Automation element, which the tree's peer, and an open folder's, key by
/// item. A row whose file changed outside Slate is updated in place: it takes
/// the fresh summary and folder-note state, with a change for each property
/// that reads them (<see cref="FileTreeNodeViewModel.TakeRowStateOf"/>). An
/// open folder's rows are reconciled the same way, recursively, so one note
/// changed inside an open folder no longer replaces the folder's subtree; a
/// kept collapsed folder takes the fresh listing's state
/// (<see cref="FileTreeNodeViewModel.AdoptChildStateOf"/>), since nothing
/// below it is shown. Rows that are new or gone are inserted or removed; a
/// placeholder (the loading, error and overflow rows) is never kept, and a
/// date group's header is kept like a folder's row (WB-6). A kept row moves
/// only when its place in the fresh
/// order changed — a title or a modified time it sorts by — and the rows
/// that stay are the longest run already in that order, through the selected
/// row, the tree's own selected row and the folders they are in: a row that
/// moves gets a new container, which the keys would not follow, so the
/// reader's row never moves. Plan 47 CB-40 (#1669): the row the keys are on,
/// selected or not, and the folders it is in anchor their levels too, after
/// the selection's rows; one that cannot keep the order with them moves, and
/// the keys land on it again.
/// </para>
/// <para>
/// The tree keeps a kept row's container through the publication's first
/// layout pass too: its recycling panel used to recycle the last rows it had
/// realized when a row was inserted above them, and an open folder recycled
/// that way gave every row under it a new element (#1515; see
/// <see cref="RealizedRowHold"/>).
/// </para>
/// <para>
/// Plan 44 WB-6 (#1522, #1515) made the rule total. Every publication keeps
/// the rows it did not change — an organic one (after Slate's own mutation)
/// too, whose pending selection and focus restores find kept and fresh rows by
/// path alike — and a date group's header is a kept row like a folder's,
/// keyed within its level by its label (<see cref="LevelKey"/>), its
/// expansion the published row's. Only a publication that keeps no root row
/// replaces the tree; plan 47 CB-40 (#1669) made that hold whatever holds the
/// selection, a list's row (a dual-pane row, a filter result) included.
/// </para>
/// <para>
/// A selected row the reconcile cannot keep lets go of the selection, both
/// halves, before its container leaves (<see cref="DeselectBeforeRemoval"/>):
/// WPF's tree selects its first row when the selected row's container leaves
/// the tree in place (<c>TreeView.OnItemsChanged</c>), and a selection opens
/// its note — on the Windows lane in 20b's scratch run of 2026-10-19 the keys
/// fell to the first row. Where the selection and the keys land is the
/// publication's last step, after a mutation's named successor is seated: a
/// row of the same key the publication rebuilt (its date group changed, the
/// grouping changed) is re-selected silently, and only a row that is gone
/// hands the keys to the nearest survivor, read from the row's place before
/// anything moved (<c>ReconcileSelectionAfterPublication</c>).
/// </para>
/// </remarks>
internal sealed partial class FilesSidebarViewModel
{
    /// <summary>The tree identity of a node a reconcile let go of: no child
    /// load starts for it, as for a node of a replaced tree.</summary>
    private static readonly object ReleasedRow = new();

    /// <summary>Publish <paramref name="fresh"/> over the published tree,
    /// keeping every row it still shows (see the remarks).</summary>
    /// <param name="keysRow">Plan 47 CB-40 (#1669, D4): the published row the
    /// keys are on, read before anything moves; null when they are not on a
    /// tree row.</param>
    /// <returns>Plan 47 CB-40: the kept rows the reconcile moved, each of
    /// which left its container; empty when the publication replaced the
    /// tree.</returns>
    private HashSet<FileTreeNodeViewModel> PublishKeepingUnchangedRows(
        ObservableCollection<FileTreeNodeViewModel> fresh,
        FileTreeNodeViewModel? keysRow)
    {
        // Decided before anything moves: the replacing path must find the
        // published tree as it was.
        var kept = new Dictionary<FileTreeNodeViewModel, FileTreeNodeViewModel>(ReferenceEqualityComparer.Instance);
        PlanLevel(RootNodes, fresh, kept);
        var moved = new HashSet<FileTreeNodeViewModel>(ReferenceEqualityComparer.Instance);
        // Plan 47 CB-40 (#1669, D1): only a publication that keeps no root
        // row replaces the tree, whatever holds the selection. WB-6's S2
        // replaced it while a list's row held the selection and re-bound that
        // selection onto the tree by path, which later publications then read
        // as a tree row (Codex round 3); a publication no longer moves a
        // list's selection (D2), so the keep path needs no tree selection.
        if (kept.Count == 0)
        {
            RootNodes = fresh;
            return moved;
        }

        // The selected row and the folders it is in anchor their levels:
        // read while the selection still names them. Plan 47 CB-40 (D4): the
        // row the keys are on, and the folders it is in, anchor theirs after
        // them.
        HashSet<FileTreeNodeViewModel> readerRows = ReaderRows();
        HashSet<FileTreeNodeViewModel> keysRows = RowAndFoldersOf(keysRow);
        DeselectBeforeRemoval(kept);

        bool? selectedHadFolderNote = SelectedNode?.HasFolderNote;
        ReconcileLevel(RootNodes, fresh, kept, readerRows, keysRows, moved, RootNodes);
        if (SelectedNode?.HasFolderNote != selectedHadFolderNote)
        {
            // The folder-note verbs read the selected row's state.
            RaiseCommandStates();
        }

        return moved;
    }

    /// <summary>WB-6 (#1515 case 3): every selected row the reconcile could
    /// not keep lets go of the selection before its container leaves — the
    /// node's own half first, which the container's two-way binding follows,
    /// then the sidebar's — so WPF's tree has no selected container to
    /// replace with its first row. The tree's own selected row is not always
    /// the sidebar's selection (Codex round 1): a delete lets go of the
    /// sidebar's selection before its refresh, and the dual pane's selection
    /// is a row of its own listing, while the tree's container stays
    /// selected. Where the selection and the keys land is the publication's
    /// last step (<c>ReconcileSelectionAfterPublication</c>), after a
    /// mutation's named successor is seated.</summary>
    /// <remarks>Plan 47 CB-40 (#1669, D2 (a)): the sidebar's half lets go here
    /// only when it is a tree row. A list's row (a dual-pane row, a filter
    /// result) is never one the reconcile keeps, and is not the tree's to let
    /// go of: it keeps the selection unless its file is gone
    /// (<c>ReconcileSelectionAfterPublication</c>).</remarks>
    private void DeselectBeforeRemoval(Dictionary<FileTreeNodeViewModel, FileTreeNodeViewModel> kept)
    {
        foreach (FileTreeNodeViewModel row in Flatten(RootNodes).Where(row => row.IsSelected && !kept.ContainsKey(row)).ToList())
        {
            row.IsSelected = false;
        }

        if (SelectedNode is { } selected
            && !kept.ContainsKey(selected)
            && InTree(selected)
            && SetField(ref _selectedNode, null, nameof(SelectedNode)))
        {
            RaiseCommandStates();
        }
    }

    /// <summary>WB-6 (#1522): a row's key within its level — a file's or a
    /// folder's path, or a date group's label behind a NUL, which no path
    /// holds (every group's path is empty).</summary>
    internal static string LevelKey(FileTreeNodeViewModel row) =>
        row.IsGroupHeader ? GroupKeyPrefix + row.Name : row.Path;

    private const string GroupKeyPrefix = "\u0000group:";

    /// <summary>Find each row of the published level <paramref name="rows"/>
    /// that the fresh level <paramref name="fresh"/> still shows, and recurse
    /// into each kept open folder: <paramref name="kept"/> maps every kept row,
    /// at any level, to its fresh row.</summary>
    private static void PlanLevel(
        IEnumerable<FileTreeNodeViewModel> rows,
        IEnumerable<FileTreeNodeViewModel> fresh,
        Dictionary<FileTreeNodeViewModel, FileTreeNodeViewModel> kept)
    {
        var byPath = new Dictionary<string, FileTreeNodeViewModel>(StringComparer.Ordinal);
        foreach (FileTreeNodeViewModel row in rows)
        {
            if (IsKeyedRow(row))
            {
                _ = byPath.TryAdd(LevelKey(row), row);
            }
        }

        foreach (FileTreeNodeViewModel candidate in fresh)
        {
            if (IsKeyedRow(candidate)
                && byPath.Remove(LevelKey(candidate), out FileTreeNodeViewModel? row)
                && IsTheSameRow(row, candidate))
            {
                kept[row] = candidate;
                if (ListsItsRowsAgain(row))
                {
                    PlanLevel(row.Children, candidate.Children, kept);
                }
            }
        }
    }

    /// <summary>A row the reconcile keys (<see cref="LevelKey"/>): a file's,
    /// a folder's or a date group's header (WB-6), never a
    /// placeholder.</summary>
    private static bool IsKeyedRow(FileTreeNodeViewModel row) =>
        row is { IsPlaceholder: false };

    /// <summary>Whether the published <paramref name="row"/> is
    /// <paramref name="candidate"/>'s row: the same key, name, kind, level
    /// and expansion, and, open, a fresh folder that listed its rows. Its
    /// summary and folder note are taken in place. A date group's expansion
    /// is the published row's: a fresh group is always built open, and a
    /// group the reader collapsed stays collapsed (WB-6, #1522).</summary>
    private static bool IsTheSameRow(FileTreeNodeViewModel row, FileTreeNodeViewModel candidate) =>
        string.Equals(row.Name, candidate.Name, StringComparison.Ordinal)
        && row.IsDirectory == candidate.IsDirectory
        && row.Level == candidate.Level
        && (row.IsGroupHeader || row.IsExpanded == candidate.IsExpanded)
        && (!row.IsDirectory || !row.IsExpanded || candidate.ChildLoadState == FileTreeChildLoadState.Loaded);

    /// <summary>A kept open folder or date group whose rows the reconcile
    /// lists again: not a folder whose own load is still running, which
    /// publishes them itself.</summary>
    private static bool ListsItsRowsAgain(FileTreeNodeViewModel row) =>
        row is { IsExpanded: true }
        && (row.IsDirectory || row.IsGroupHeader)
        && row.ChildLoadState != FileTreeChildLoadState.Loading;

    /// <summary>Make the published level <paramref name="rows"/> the fresh
    /// level <paramref name="fresh"/>: every kept row stays, updated in place
    /// and, an open folder, reconciled in turn; the rest leave (released) or
    /// arrive (attached to <paramref name="tree"/>); and a kept row moves only
    /// when its place changed — never one of <paramref name="readerRows"/>,
    /// and one of <paramref name="keysRows"/> only when it cannot keep the
    /// order with them.</summary>
    /// <param name="moved">Plan 47 CB-40 (#1669): gathers every kept row that
    /// moved, so left its container.</param>
    private static void ReconcileLevel(
        ObservableCollection<FileTreeNodeViewModel> rows,
        IReadOnlyList<FileTreeNodeViewModel> fresh,
        Dictionary<FileTreeNodeViewModel, FileTreeNodeViewModel> kept,
        HashSet<FileTreeNodeViewModel> readerRows,
        HashSet<FileTreeNodeViewModel> keysRows,
        HashSet<FileTreeNodeViewModel> moved,
        object tree)
    {
        var rowFor = new Dictionary<FileTreeNodeViewModel, FileTreeNodeViewModel>(ReferenceEqualityComparer.Instance);
        foreach (FileTreeNodeViewModel row in rows)
        {
            if (kept.TryGetValue(row, out FileTreeNodeViewModel? candidate))
            {
                rowFor[candidate] = row;
            }
        }

        // The fresh order, each kept row in its fresh row's place.
        List<FileTreeNodeViewModel> desired =
        [
            .. fresh.Select(candidate => rowFor.TryGetValue(candidate, out FileTreeNodeViewModel? row) ? row : candidate),
        ];
        foreach ((FileTreeNodeViewModel candidate, FileTreeNodeViewModel row) in rowFor)
        {
            row.TakeRowStateOf(candidate);
            if (!row.IsDirectory && !row.IsGroupHeader)
            {
                continue;
            }

            if (!row.IsExpanded)
            {
                if (!HasTheSameUnopenedListing(row, candidate))
                {
                    row.AdoptChildStateOf(candidate, ReleasedRow);
                }
            }
            else if (ListsItsRowsAgain(row))
            {
                ReconcileLevel(row.Children, candidate.Children, kept, readerRows, keysRows, moved, tree);
                row.TakeChildLoadStateOf(candidate);
            }
        }

        for (int index = rows.Count - 1; index >= 0; index--)
        {
            FileTreeNodeViewModel row = rows[index];
            if (!kept.ContainsKey(row))
            {
                rows.RemoveAt(index);
                row.AttachToTree(ReleasedRow);
            }
        }

        OrderLevel(
            rows,
            desired,
            readerRows,
            keysRows,
            moved,
            row =>
            {
                if (!kept.ContainsKey(row))
                {
                    row.AttachToTree(tree);
                }
            });
    }

    /// <summary>Plan 47 CB-41 (#1668): the move step a publication, a pin and
    /// the filter's results share. Make <paramref name="rows"/>, every one of
    /// which <paramref name="desired"/> holds, the level
    /// <paramref name="desired"/>: the rows that need not move
    /// (<see cref="RowsThatStay"/>) stay; each other row leaves and is put back
    /// in its place, so WPF gives it a new container; and each row of
    /// <paramref name="desired"/> the level did not hold is inserted.</summary>
    /// <param name="moved">Gathers every row that left and was put back;
    /// null to gather none.</param>
    /// <param name="attachNew">Called for each row just before it is
    /// inserted, a moved row's return among them; null for none.</param>
    private static void OrderLevel(
        ObservableCollection<FileTreeNodeViewModel> rows,
        IReadOnlyList<FileTreeNodeViewModel> desired,
        IReadOnlySet<FileTreeNodeViewModel> readerRows,
        IReadOnlySet<FileTreeNodeViewModel> keysRows,
        HashSet<FileTreeNodeViewModel>? moved,
        Action<FileTreeNodeViewModel>? attachNew)
    {
        Debug.Assert(
            rows.All(new HashSet<FileTreeNodeViewModel>(desired, ReferenceEqualityComparer.Instance).Contains),
            "every row the level holds has a place in its new order");
        // A row whose place changed leaves here and is put back below: either
        // way WPF gives it a new container.
        HashSet<FileTreeNodeViewModel> staying = RowsThatStay(rows, desired, readerRows, keysRows);
        for (int index = rows.Count - 1; index >= 0; index--)
        {
            if (!staying.Contains(rows[index]))
            {
                _ = moved?.Add(rows[index]);
                rows.RemoveAt(index);
            }
        }

        for (int index = 0; index < desired.Count; index++)
        {
            FileTreeNodeViewModel row = desired[index];
            if (index < rows.Count && ReferenceEquals(rows[index], row))
            {
                continue;
            }

            attachNew?.Invoke(row);
            rows.Insert(index, row);
        }
    }

    /// <summary>Plan 47 CB-41 (#1668, CD29): a pin or an unpin of the note at
    /// <paramref name="path"/> reorders the one level that holds its row, in
    /// memory, by the publication's move rule (<see cref="OrderLevel"/>). The
    /// pinned row, the folders above it and every row it does not move past
    /// keep their containers, and their UI Automation elements: the selected
    /// row and the tree's own selected row anchor, so neither leaves and WPF
    /// selects nothing; only the rows the note moves past are put back. The
    /// keys stay where they are, or, on a row the pin moved, land on it once.
    /// A pin used to clear and refill every level (with grouping off) or ask a
    /// refresh (grouped): the first gave every row a new container, the keys'
    /// among them, and WPF selected the first row of a level whose selected
    /// container left, which turned a pin from a list into the tree row's
    /// selection.</summary>
    /// <remarks>
    /// <para>
    /// While a publication is still to come, the pin changes nothing in memory
    /// and asks the refresh again, which lists with the pin: the publication
    /// to come captured the order before the pin, and would put the note back.
    /// The tree may also be in a shape the ordering no longer gives (a sort or
    /// a grouping change's refresh in flight). The pin asks the refresh too
    /// when the tree shows an ordering other than the settings gave before
    /// this pin (<see cref="TreeShowsTheOrderingBesides"/>), because a change's
    /// refresh failed or was cancelled (Codex rounds 2 and 3): a step here
    /// would reorder one level and leave every other level in the order it
    /// showed, which the next listing would move again.
    /// </para>
    /// <para>
    /// The level's order is chosen by its shape, not by the grouping: a level
    /// that holds a note holds no group header (every note under a grouped
    /// level sits in a date group). Its rows sort as a listing sorts them, with
    /// the pins as they now are, and its placeholders (the overflow row, a
    /// loading or failure row) follow in their order, so the overflow row
    /// stays last. A collapsed folder's loaded rows are reordered too, so
    /// opening it shows the pin. A note the tree has not listed has no row;
    /// its folder's next listing sorts it, and a listing in flight is put in
    /// the pins' order as it lands (<see cref="SortListedRows"/>).
    /// </para>
    /// <para>
    /// It runs inside <see cref="Commands.CommandKeysFirst.Hold"/>, as a
    /// publication does: each command is raised once, at the step's end, for
    /// the state the pin ends in. Unpin all reads the pins, and no selection
    /// moves now to raise it, so the step raises the commands itself.
    /// </para>
    /// </remarks>
    private void ReorderForPin(string path)
    {
        using IDisposable held = Commands.CommandKeysFirst.Hold();
        RaiseCommandStates();
        if (IsTreePublicationPending || !TreeShowsTheOrderingBesides(path))
        {
            Refresh();
            return;
        }

        if (_shownOrdering is not null)
        {
            // The note's row, if the tree has one, is in the one level the
            // step below reorders, so from here the tree shows the pins as
            // they now are.
            _shownOrdering = CaptureDirectoryOrdering();
        }

        if (LevelHolding(RootNodes, path) is not { } level)
        {
            // Plan 47 CB-46 (46-50b, #2110): the dual pane can list a folder
            // the tree has not, so its row of the note moves all the same.
            ReorderThePaneForPin(path);
            return;
        }

        // The reader's rows, read before anything moves, as a publication
        // reads them (ApplyTreeRefresh).
        SelectionPlace? place = SnapshotSelectionPlace(SelectedNode);
        SelectionPlace? treeRow = Flatten(RootNodes).FirstOrDefault(row => row.IsSelected) is { } selectedRow
            && !ReferenceEquals(selectedRow, SelectedNode)
                ? SnapshotSelectionPlace(selectedRow)
                : null;
        SelectionPlace? keysRow = KeysRowProbe?.Invoke() is { } focused
            && SnapshotSelectionPlace(focused) is { InTree: true } keysPlace
                ? keysPlace
                : null;
        List<FileTreeNodeViewModel> desired =
        [
            .. SortNodes(level.Where(row => !row.IsPlaceholder)),
            .. level.Where(row => row.IsPlaceholder),
        ];
        var moved = new HashSet<FileTreeNodeViewModel>(ReferenceEqualityComparer.Instance);
        OrderLevel(level, desired, ReaderRows(), RowAndFoldersOf(keysRow?.Row), moved, attachNew: null);
        // Plan 47 CB-46 (46-50b, #2110): the dual pane lists its folder in the
        // tree's order, so it follows the level the step just ordered.
        ReorderThePaneForPin(path);
        ReconcileSelectionAfterPublication(place, treeRow, keysRow, listRowFile: null, moved);
    }

    /// <summary>Plan 47 CB-41 (#1668, Codex round 4): a folder's rows that a
    /// load listed with <paramref name="listedWith"/>, put in the order the pins
    /// now give, at every level under them, before they are published. A
    /// folder's load and an Expand Loaded Folders run list with the ordering at
    /// their start; a pin made while they ran (from the dual pane or the
    /// filter's results, whose step found no row of the folder) landed in the
    /// order before it, and the next pin or unpin in the folder moved rows it
    /// does not pass. A sort or grouping change asks a refresh, which ends
    /// those loads unpublished, so only the pins can differ here. The rows
    /// have no containers yet, so the moves cost nothing.</summary>
    private void SortListedRows(IList<FileTreeNodeViewModel> rows, DirectoryOrdering listedWith)
    {
        Debug.Assert(
            listedWith.SortMode == SortMode && listedWith.GroupByDate == GroupByDate,
            "a sort or grouping change's refresh ended the load");
        // The levels are cleared and refilled below, which the focus-integrity
        // census does not see through IList (the diff red team's Nit 5): a
        // caller that passed rows the tree holds would rebuild what a reader
        // holds.
        Debug.Assert(
            !Flatten(RootNodes).Any(rows.Contains),
            "the rows are a load's, which the tree does not hold yet");
        if (listedWith.Pinned.SetEquals(_pinned))
        {
            return;
        }

        DirectoryOrdering now = CaptureDirectoryOrdering();
        SortLevelAndBelow(rows);

        void SortLevelAndBelow(IList<FileTreeNodeViewModel> level)
        {
            // A level that holds a date group keeps its own order (its
            // folders, then its groups); its notes are in the groups.
            if (!level.Any(row => row.IsGroupHeader))
            {
                FileTreeNodeViewModel[] desired =
                [
                    .. SortNodes(level.Where(row => !row.IsPlaceholder), now),
                    .. level.Where(row => row.IsPlaceholder),
                ];
                if (!desired.SequenceEqual(level))
                {
                    level.Clear();
                    foreach (FileTreeNodeViewModel sorted in desired)
                    {
                        level.Add(sorted);
                    }
                }
            }

            foreach (FileTreeNodeViewModel parent in level.Where(row => row.IsDirectory || row.IsGroupHeader).ToArray())
            {
                SortLevelAndBelow(parent.Children);
            }
        }
    }

    /// <summary>Plan 47 CB-41 (#1668, Codex round 7): a folder's level, listed
    /// with <paramref name="listedWith"/> and put in the order the pins now
    /// give, has been published on its own (a folder's load, an Expand Loaded
    /// Folders run). When that is not the ordering the tree records, the tree
    /// shows levels in two orderings: a sort or grouping change whose refresh
    /// failed, a folder opened under it, then a change back whose refresh
    /// failed too leaves the record matching the settings while the folder
    /// shows the other ordering. The record cannot say which levels are stale,
    /// so the tree is marked mixed until its next whole-tree publication, and
    /// a pin asks the refresh until then. After a stale-pin prune the record
    /// still holds the pin the prune dropped (CB41-1), so a level published
    /// then marks the tree mixed too; the next pin asked that refresh
    /// already. Plan 47 CB-46 (46-50b, #2110): the dual pane, when it lists
    /// <paramref name="folder"/> or a folder under it, takes the order the
    /// level shows.</summary>
    private void NoteLevelPublished(string folder, DirectoryOrdering listedWith)
    {
        if (_paneFolder is { } listed
            && (string.Equals(listed, folder, StringComparison.Ordinal)
                || listed.StartsWith(folder + "/", StringComparison.Ordinal)))
        {
            FollowTheTreesOrder();
        }

        if (_shownOrdering is { } shown
            && (shown.SortMode != listedWith.SortMode
                || shown.GroupByDate != listedWith.GroupByDate
                || !shown.Pinned.SetEquals(_pinned)))
        {
            _treeShowsMixedOrderings = true;
        }
    }

    /// <summary>Plan 47 CB-41 (#1668, Codex rounds 2 and 3): whether the tree
    /// shows the ordering the settings give, but for the pin or unpin of the
    /// note at <paramref name="path"/>: the sort and the grouping of its latest
    /// publication, and the pins that publication listed with, as each pin
    /// stepped in memory since changed them. A sort, a grouping, Unpin all, a
    /// pin asked of a refresh, or pins adopted from the settings file whose
    /// refresh failed or was cancelled leave it showing another, and so does a
    /// folder's level published since in another ordering
    /// (<see cref="NoteLevelPublished"/>). True before the first publication:
    /// no row can be out of order.</summary>
    private bool TreeShowsTheOrderingBesides(string path)
    {
        if (_treeShowsMixedOrderings)
        {
            return false;
        }

        if (_shownOrdering is not { } shown)
        {
            return true;
        }

        if (shown.SortMode != SortMode || shown.GroupByDate != GroupByDate)
        {
            return false;
        }

        var differ = new HashSet<string>(shown.Pinned, StringComparer.Ordinal);
        differ.SymmetricExceptWith(_pinned);
        differ.Remove(path);
        return differ.Count == 0;
    }

    /// <summary>The level of <paramref name="rows"/>, or of any level under
    /// them, shown or not, that holds the note at <paramref name="path"/>;
    /// null when the tree has no row for it.</summary>
    private static ObservableCollection<FileTreeNodeViewModel>? LevelHolding(
        ObservableCollection<FileTreeNodeViewModel> rows,
        string path)
    {
        if (rows.Any(row => row is { IsDirectory: false, IsPlaceholder: false, IsGroupHeader: false }
            && string.Equals(row.Path, path, StringComparison.Ordinal)))
        {
            return rows;
        }

        foreach (FileTreeNodeViewModel row in rows)
        {
            if (LevelHolding(row.Children, path) is { } level)
            {
                return level;
            }
        }

        return null;
    }

    /// <summary>The kept rows of one level that need not move: the reader's
    /// rows of the level that can keep their order (the anchors), and in each
    /// gap between two anchors, and before the first and after the last, the
    /// longest run of rows already in the fresh order there.</summary>
    /// <remarks>Plan 47 CB-40 (#1669, D4 (c)): every reader row anchors, not
    /// only the first in published order. The selection's rows come first (a
    /// selected container that leaves makes WPF select, and open, the first
    /// row); then the row the keys are on, or the folder it is in, when its
    /// fresh place keeps the order with the anchors already taken. Anchoring
    /// only the first let a selected row below the keys' row move (the red
    /// team's Minor 6).</remarks>
    /// <param name="rows">The level's kept rows, in their published order.</param>
    /// <param name="desired">The level in its fresh order.</param>
    /// <param name="readerRows">The selected row and every folder it is in.</param>
    /// <param name="keysRows">The row the keys are on and every folder it is
    /// in.</param>
    private static HashSet<FileTreeNodeViewModel> RowsThatStay(
        IReadOnlyList<FileTreeNodeViewModel> rows,
        IReadOnlyList<FileTreeNodeViewModel> desired,
        IReadOnlySet<FileTreeNodeViewModel> readerRows,
        IReadOnlySet<FileTreeNodeViewModel> keysRows)
    {
        var place = new Dictionary<FileTreeNodeViewModel, int>(ReferenceEqualityComparer.Instance);
        for (int index = 0; index < desired.Count; index++)
        {
            place[desired[index]] = index;
        }

        var anchors = new List<int>();
        foreach (IReadOnlySet<FileTreeNodeViewModel> reader in new[] { readerRows, keysRows })
        {
            for (int index = 0; index < rows.Count; index++)
            {
                if (reader.Contains(rows[index]) && !anchors.Contains(index) && KeepsTheOrder(index))
                {
                    anchors.Add(index);
                }
            }
        }

        anchors.Sort();
        var staying = new HashSet<FileTreeNodeViewModel>(ReferenceEqualityComparer.Instance);
        int from = 0;
        int after = int.MinValue;
        foreach (int anchor in anchors)
        {
            int pivot = place[rows[anchor]];
            staying.UnionWith(LongestRisingRun(rows.Skip(from).Take(anchor - from), place, after, pivot));
            _ = staying.Add(rows[anchor]);
            from = anchor + 1;
            after = pivot;
        }

        staying.UnionWith(LongestRisingRun(rows.Skip(from), place, after, int.MaxValue));
        return staying;

        bool KeepsTheOrder(int index) =>
            anchors.TrueForAll(anchor => (anchor < index) == (place[rows[anchor]] < place[rows[index]]));
    }

    /// <summary>The longest run of <paramref name="rows"/>, in their order,
    /// whose places rise — among the rows placed strictly between
    /// <paramref name="after"/> and <paramref name="before"/>.</summary>
    private static HashSet<FileTreeNodeViewModel> LongestRisingRun(
        IEnumerable<FileTreeNodeViewModel> rows,
        Dictionary<FileTreeNodeViewModel, int> place,
        int after,
        int before)
    {
        FileTreeNodeViewModel[] candidates = [.. rows.Where(row => place[row] > after && place[row] < before)];
        // ends[length - 1]: the candidate ending the run of that length whose
        // last place is lowest so far; previous[i]: the candidate before i in
        // its run.
        var ends = new List<int>();
        int[] previous = new int[candidates.Length];
        for (int index = 0; index < candidates.Length; index++)
        {
            int value = place[candidates[index]];
            int low = 0;
            int high = ends.Count;
            while (low < high)
            {
                int middle = (low + high) / 2;
                if (place[candidates[ends[middle]]] < value)
                {
                    low = middle + 1;
                }
                else
                {
                    high = middle;
                }
            }

            previous[index] = low > 0 ? ends[low - 1] : -1;
            if (low == ends.Count)
            {
                ends.Add(index);
            }
            else
            {
                ends[low] = index;
            }
        }

        var run = new HashSet<FileTreeNodeViewModel>(ReferenceEqualityComparer.Instance);
        for (int index = ends.Count > 0 ? ends[^1] : -1; index >= 0; index = previous[index])
        {
            _ = run.Add(candidates[index]);
        }

        return run;
    }

    /// <summary>The selected row and every folder it is in, in the published
    /// tree; empty with nothing selected. The tree's own selected row counts
    /// too (WB-6, the red team's M1): when a list's row holds the sidebar's
    /// selection (the filter results, the dual pane), the tree still shows
    /// its own row selected, and a row that moves leaves its container —
    /// WPF would then select its first row, which opens its note.</summary>
    private HashSet<FileTreeNodeViewModel> ReaderRows()
    {
        var rows = new HashSet<FileTreeNodeViewModel>(ReferenceEqualityComparer.Instance);
        if (SelectedNode is { } selected)
        {
            _ = CollectRowAndFolders(RootNodes, selected, rows);
        }

        foreach (FileTreeNodeViewModel row in Flatten(RootNodes).Where(row => row.IsSelected).ToList())
        {
            _ = CollectRowAndFolders(RootNodes, row, rows);
        }

        return rows;
    }

    /// <summary>Plan 47 CB-40 (#1669, D4 (c)): <paramref name="row"/> and every
    /// folder it is in, in the published tree; empty for null or a row the
    /// tree does not hold.</summary>
    private HashSet<FileTreeNodeViewModel> RowAndFoldersOf(FileTreeNodeViewModel? row)
    {
        var rows = new HashSet<FileTreeNodeViewModel>(ReferenceEqualityComparer.Instance);
        if (row is not null)
        {
            _ = CollectRowAndFolders(RootNodes, row, rows);
        }

        return rows;
    }

    /// <summary>Adds <paramref name="target"/> and every folder above it in
    /// <paramref name="level"/> to <paramref name="rows"/>; answers whether
    /// the level holds it.</summary>
    private static bool CollectRowAndFolders(
        IEnumerable<FileTreeNodeViewModel> level,
        FileTreeNodeViewModel target,
        HashSet<FileTreeNodeViewModel> rows)
    {
        foreach (FileTreeNodeViewModel row in level)
        {
            if (ReferenceEquals(row, target) || CollectRowAndFolders(row.Children, target, rows))
            {
                _ = rows.Add(row);
                return true;
            }
        }

        return false;
    }

    /// <summary>Two collapsed folders list alike when neither holds a real
    /// row: both still unloaded behind the same placeholder, or both loaded
    /// and empty.</summary>
    private static bool HasTheSameUnopenedListing(FileTreeNodeViewModel row, FileTreeNodeViewModel candidate) =>
        row.ChildLoadState == candidate.ChildLoadState
        && row.Children.Count == candidate.Children.Count
        && row.Children.All(child => child.IsPlaceholder)
        && candidate.Children.All(child => child.IsPlaceholder);
}
