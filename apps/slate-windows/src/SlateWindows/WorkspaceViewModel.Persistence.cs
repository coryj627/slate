// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.IO;
using uniffi.slate_uniffi;

namespace SlateWindows;

/// <summary>
/// Owns workspace restore, mutation batching, and persisted snapshot
/// serialization. Layout behavior and command policy remain in other partials.
/// </summary>
internal sealed partial class WorkspaceViewModel
{
    private readonly WorkspacePersistence _persistence;
    private readonly Func<IReadOnlyList<string>> _expandedDirectoryPaths;
    private bool _restoring;
    private int _persistenceBatchDepth;
    private bool _persistencePending;

    /// <summary>Test seam (#1934): how many saves this workspace refused because
    /// the open's layout read gave up on a sharing violation, and how many
    /// times it logged that. Production never reads them.</summary>
    internal int LayoutHeldRefusalsForTests { get; private set; }

    internal int LayoutHeldLogsForTests { get; private set; }

    /// <summary>#1934: the open's layout read gave up on a sharing violation,
    /// another process's open that the read could not share, so the layout on
    /// disk is unknown. A save would write this session's arrangement over it;
    /// the session saves none.</summary>
    private readonly IOException? _layoutHeld;
    private bool _layoutHeldLogged;

    private (WorkspacePaneNodeViewModel Root, WorkspaceGroupViewModel Active) Restore(
        WorkspaceSnapshot? snapshot)
    {
        _restoring = true;
        try
        {
            if (snapshot is null)
            {
                var group = new WorkspaceGroupViewModel(this, Guid.NewGuid());
                return (new WorkspacePaneNodeViewModel(group), group);
            }

            bool graphRestored = false;
            WorkspacePaneNodeViewModel restored = RestoreNode(snapshot.Root, ref graphRestored);
            WorkspacePaneNodeViewModel root = PruneEmptyRestoreGroups(restored, allowEmptyRoot: true)
                ?? new WorkspacePaneNodeViewModel(
                    new WorkspaceGroupViewModel(this, Guid.NewGuid()));
            root.Weight = 1;
            WorkspaceGroupViewModel active = EnumerateGroups(root)
                .FirstOrDefault(group =>
                    group.Id == snapshot.ActiveGroup
                    && (group.ActiveTab is not null || GroupsHaveNoTabs(root)))
                ?? EnumerateGroups(root).First();
            _activeLeaf = Leaves.FirstOrDefault(leaf => leaf.Id == snapshot.ActiveLeaf) ?? Leaves[0];
            return (root, active);
        }
        finally
        {
            _restoring = false;
        }
    }

    private WorkspacePaneNodeViewModel RestoreNode(WorkspaceNodeState state, ref bool graphRestored)
    {
        if (state is WorkspaceGroupState groupState)
        {
            var group = new WorkspaceGroupViewModel(this, groupState.Id);
            foreach (WorkspaceTabState tabState in groupState.Tabs)
            {
                if (tabState.Item.Kind == WorkspaceItemKind.Graph)
                {
                    if (graphRestored)
                    {
                        continue;
                    }

                    graphRestored = true;
                }

                var restoredTab = new WorkspaceTabViewModel(
                    _session,
                    tabState,
                    MirrorSamePathDocumentState,
                    OpenEditorNavigation,
                    ActivateEditorTag,
                    ActivateReadingTag,
                    _announce,
                    EditorPreferences,
                    startInteractionBackgroundWork: _startInteractionBackgroundWork,
                    interactionBackgroundFaultForTests: InteractionBackgroundFaultForTests,
                    // WB-29 §5: a kept note whose file is no longer the
                    // baseline reads nothing, so it never reports a failed
                    // load before its text lands.
                    preloadedTextForRestore: _hotExitPlan?.PreloadFor(tabState.Id))
                {
                    TaskRepairs = _taskIndexRepairs,
                    SaveCoordinator = _saves,
                };
                AttachTabDocumentsIfNeeded(restoredTab);
                group.Tabs.Add(restoredTab);
            }

            WorkspaceTabViewModel? active = group.Tabs.FirstOrDefault(tab => tab.Id == groupState.ActiveTab)
                ?? group.Tabs.FirstOrDefault();
            group.RestoreActive(active);
            return new WorkspacePaneNodeViewModel(group);
        }

        var splitState = (WorkspaceSplitState)state;
        var split = new WorkspacePaneNodeViewModel(splitState.Axis);
        for (int index = 0; index < splitState.Children.Count; index++)
        {
            WorkspacePaneNodeViewModel child = RestoreNode(
                splitState.Children[index],
                ref graphRestored);
            child.Weight = splitState.Weights[index];
            split.Children.Add(child);
        }

        return split;
    }

    private static WorkspacePaneNodeViewModel? PruneEmptyRestoreGroups(
        WorkspacePaneNodeViewModel node,
        bool allowEmptyRoot)
    {
        if (node.Group is WorkspaceGroupViewModel group)
        {
            return group.Tabs.Count > 0 || allowEmptyRoot ? node : null;
        }

        WorkspacePaneNodeViewModel[] children = node.Children.ToArray();
        node.Children.Clear();
        foreach (WorkspacePaneNodeViewModel child in children)
        {
            WorkspacePaneNodeViewModel? retained = PruneEmptyRestoreGroups(
                child,
                allowEmptyRoot: false);
            if (retained is not null)
            {
                node.Children.Add(retained);
            }
        }

        if (node.Children.Count == 0)
        {
            return null;
        }

        if (node.Children.Count == 1)
        {
            WorkspacePaneNodeViewModel only = node.Children[0];
            only.Weight = node.Weight;
            return only;
        }

        NormalizeWeightRatios(node);
        return node;
    }

    private static bool GroupsHaveNoTabs(WorkspacePaneNodeViewModel root) =>
        !EnumerateGroups(root).SelectMany(group => group.Tabs).Any();

    private void RunWorkspaceMutation(Action action)
    {
        _persistenceBatchDepth++;
        try
        {
            action();
        }
        finally
        {
            _persistenceBatchDepth--;
            if (_persistenceBatchDepth == 0 && _persistencePending)
            {
                _persistencePending = false;
                PersistCore();
            }
            // #1280: a mutation that pumped (a save-before-close, a dirty
            // gate's save) can outlive the workspace — a vault close ran
            // inside its frame. The layout was persisted; the boundary's
            // panel, mount and graph work belongs to a live workspace only.
            if (_persistenceBatchDepth == 0 && !_workspaceDisposed)
            {
                // Mutations can replace the active tab's item in place
                // (current-tab navigation) — re-derive the panels'
                // note once per outermost mutation. W6-2 PR B (rule C,
                // Term 3) and B2 (IGL-2): the leaf's root is RECORDED
                // through this sync and reconciled ONCE with the mutation's
                // final root — never an older candidate replayed over it —
                // then a pane reveal the mutation performed is consumed with
                // the final leaf.
                SyncPanelsAtTheBoundary();
                ConsumePendingMount();
                // W6-2 PR A (rule L, Term 5): the outermost boundary
                // clears a graph cause the transition did not consume.
                ClearGraphCauseAtMutationBoundary();
            }
        }
    }

    private void Persist()
    {
        if (_restoring)
        {
            return;
        }

        if (_persistenceBatchDepth > 0)
        {
            _persistencePending = true;
            return;
        }

        PersistCore();
    }

    internal void PersistLayoutWeights() => Persist();

    /// <summary>Per-tab state that changes outside a workspace
    /// mutation (W4-4: properties-header expansion).</summary>
    internal void PersistTabState() => Persist();

    private void PersistCore()
    {
        if (_restoring)
        {
            return;
        }

        if (_layoutHeld is not null)
        {
            LayoutHeldRefusalsForTests++;
            // Logged once, with the read's own exception, not at every save.
            if (!_layoutHeldLogged)
            {
                _layoutHeldLogged = true;
                HostLog.Write(HostDiagnosticEvent.WorkspacePersistFailed, _layoutHeld);
                LayoutHeldLogsForTests++;
            }

            return;
        }

        try
        {
            var snapshot = new WorkspaceSnapshot(
                WorkspacePersistence.SchemaVersion,
                ActiveGroup.Id,
                SnapshotNode(Root),
                ActiveLeaf.Id,
                _expandedDirectoryPaths());
            _persistence.Save(snapshot);
            PersistedForTests?.Invoke(snapshot);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            HostLog.Write(HostDiagnosticEvent.WorkspacePersistFailed, exception);
        }
    }

    private static WorkspaceNodeState SnapshotNode(WorkspacePaneNodeViewModel node)
    {
        if (node.Group is WorkspaceGroupViewModel group)
        {
            return new WorkspaceGroupState(
                group.Id,
                group.ActiveTab?.Id,
                group.Tabs.Select(tab => tab.Snapshot()).ToArray());
        }

        double total = node.Children.Sum(child => child.Weight);
        return new WorkspaceSplitState(
            node.Axis!,
            node.Children.Select(child => child.Weight / total).ToArray(),
            node.Children.Select(SnapshotNode).ToArray());
    }
}
