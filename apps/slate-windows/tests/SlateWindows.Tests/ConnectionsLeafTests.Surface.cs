// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Reflection;
using System.Runtime.CompilerServices;
using SlateWindows.Graph;
using uniffi.slate_uniffi;

namespace SlateWindows.Tests;

/// <summary>
/// W6-2 PR B, slice B1 (#746): SPEAKING at apply (Term 2), the view-local
/// state (B-6, Term 2), focus entry (Term 9), the row copy and actions
/// (B-8, B-9), the three commands (B-14) and the label inventory (B-16).
/// </summary>
public sealed partial class ConnectionsLeafTests
{
    // --- SPEAKING is decided at apply (Term 2; IGH-14) ------------------------------

    [Fact]
    public void ASwitchAwayThenBackBeforeTheCompletionSpeaksAndAHideThenAwayDoesNot()
    {
        using GraphVault vault = GraphVault.Copy("speaking-at-apply");
        PumpedDispatcher.Run(() =>
        {
            using var host = new Host(vault.Root);
            ConnectionsLeafViewModel leaf = host.Leaf;
            host.ActivateLeaf();
            host.OpenNote(Hub);
            host.Settle();
            host.Clear();

            // Away then back before the completion lands: SPEAKING at apply.
            ParkedFetch parked = Park(leaf);
            using (parked)
            {
                host.Workspace.ShowConnections();
                Assert.True(parked.Reached.Wait(TimeSpan.FromSeconds(10)), "the load never reached the gate");
                host.Workspace.ActiveLeaf = Host.OutlineLeaf;
                host.ActivateLeaf();
                parked.Gate.Set();
                host.Settle();
                Assert.False(parked.TimedOut, "the parked fetch was to be held until its release, and its 30 s bound ran out first");
                Assert.Equal([PanelLine(), Summary(leaf)], host.RelayLines);
                Assert.Equal(["LeafPanelShown", "LeafPanelShown"], host.ShellEvents.Select(e => e.GetType().Name));
            }

            // Hide then away: not ACTIVE at apply — silent, whatever MOUNTED.
            host.Clear();
            ParkedFetch parked2 = Park(leaf);
            using (parked2)
            {
                host.Workspace.ShowConnections();
                Assert.True(parked2.Reached.Wait(TimeSpan.FromSeconds(10)), "the load never reached the gate");
                host.Workspace.IsRightPaneVisible = false;
                host.Workspace.ActiveLeaf = Host.OutlineLeaf;
                parked2.Gate.Set();
                host.Settle();
                Assert.False(parked2.TimedOut, "the parked fetch was to be held until its release, and its 30 s bound ran out first");
                Assert.Equal([PanelLine()], host.RelayLines);
                Assert.Equal(ConnectionsLoadState.Ready, leaf.Publication.State);
            }
        });
    }

    // --- The view-local state (B-6, Term 2) -----------------------------------------

    [Fact]
    public void TheSelectionIsScopedByTheRootAndTheMountAndPrunedByARefresh()
    {
        using GraphVault vault = GraphVault.Copy("selection");
        PumpedDispatcher.Run(() =>
        {
            using var host = new Host(vault.Root);
            ConnectionsLeafViewModel leaf = host.Leaf;
            host.ActivateLeaf();
            host.OpenNote(Hub);
            leaf.SetDepth(2);
            host.Settle();
            GraphConnectionRow nested = leaf.Publication.Tree!.Outgoing.First(row => row.Level == 2);
            leaf.SelectedOccurrence = nested.Id;

            // A depth change prunes: the level-2 occurrence vanishes at depth 1.
            leaf.SetDepth(1);
            host.Settle();
            Assert.Null(leaf.SelectedOccurrence);

            // A surviving occurrence stays through a same-root refresh.
            GraphConnectionRow first = leaf.Publication.Tree!.Outgoing.First();
            leaf.SelectedOccurrence = first.Id;
            host.Workspace.ShowConnections();
            host.Settle();
            Assert.Equal(first.Id, leaf.SelectedOccurrence);

            // A root change clears, even when the new root shares the neighbour's id.
            host.OpenNote(Two);
            Assert.Null(leaf.SelectedOccurrence);
            host.Settle();
            leaf.SelectedOccurrence = leaf.Publication.Tree!.Outgoing.First().Id;

            // The pane collapse clears (the mac's destruction); the document survives.
            ConnectionsPublication held = leaf.Publication;
            host.Workspace.IsRightPaneVisible = false;
            Assert.Null(leaf.SelectedOccurrence);
            Assert.Same(held, leaf.Publication);
            Assert.Equal(Two, leaf.Root);
        });
    }

    [Fact]
    public void TwoRootsSharingANeighbourReuseTheOccurrenceIdAcrossTheClear()
    {
        using GraphVault vault = GraphVault.Copy("shared-neighbour");
        PumpedDispatcher.Run(() =>
        {
            using var host = new Host(vault.Root);
            ConnectionsLeafViewModel leaf = host.Leaf;
            host.ActivateLeaf();
            host.OpenNote(Two);
            host.Settle();
            // 2 → hub is an outgoing occurrence "out/<key of hub>"; hub → 2 is
            // "out/<key of 2>" — the id names the path from the first hop,
            // not the root (B-6), so the SAME string can appear under two
            // roots; the view keys by (root, id) and clears on the change.
            string fromTwo = leaf.Publication.Tree!.Outgoing.Single(row => row.Path == Hub).Id;
            leaf.SelectedOccurrence = fromTwo;
            host.OpenNote(Hub);
            Assert.Null(leaf.SelectedOccurrence);
            host.Settle();
            Assert.Contains(leaf.Publication.Tree!.Incoming, row => row.Id == fromTwo || row.Path == Two);
        });
    }

    // --- Focus entry (Term 9) ----------------------------------------------------------

    [Fact]
    public void FocusEntrySpeaksThePresentationOnceAndIsSilentOnErrorNoNoteAndRows()
    {
        using GraphVault vault = GraphVault.Copy("focus-entry");
        PumpedDispatcher.Run(() =>
        {
            using var host = new Host(vault.Root);
            ConnectionsLeafViewModel leaf = host.Leaf;
            host.ActivateLeaf();

            // NoNote: nothing.
            leaf.FocusEntered();
            Assert.Empty(host.RelayLines);

            // Loading: the loading status.
            host.OpenNote(Hub);
            leaf.FocusEntered();
            Assert.Equal([LoadingLine()], host.RelayLines);
            host.Settle();
            host.Clear();

            // Ready with rows: nothing — the row reads.
            leaf.FocusEntered();
            Assert.Empty(host.RelayLines);

            // STALE: the loading status.
            host.Workspace.ActiveLeaf = Host.OutlineLeaf;
            host.OpenNote(Two);
            host.Clear();
            leaf.FocusEntered();
            Assert.Equal([LoadingLine()], host.RelayLines);
            host.ActivateLeaf();
            host.Settle();

            // Error: nothing — the static label reads.
            host.Workspace.OpenPath("missing-note.md", WorkspaceOpenTarget.NewTab);
            host.Settle();
            Assert.Equal(ConnectionsLoadState.Error, leaf.Publication.State);
            host.Clear();
            leaf.FocusEntered();
            Assert.Empty(host.RelayLines);
        });
    }

    [Fact]
    public void FocusEntryOnTheEmptyNeighbourhoodSpeaksNoConnections()
    {
        using GraphVault vault = GraphVault.Copy("focus-empty");
        PumpedDispatcher.Run(() =>
        {
            using var host = new Host(vault.Root);
            ConnectionsLeafViewModel leaf = host.Leaf;
            File.WriteAllText(Path.Combine(vault.Root, "lonely.md"), "# Lonely\n");
            using (var cancel = new CancelToken())
            {
                host.Session.ScanInitial(cancel);
            }
            host.ActivateLeaf();
            host.OpenNote("lonely.md");
            host.Settle();
            Assert.True(leaf.Publication.HoldsTree);
            Assert.False(leaf.Publication.HasRows);
            host.Clear();

            leaf.FocusEntered();

            Assert.Equal([NoConnectionsLine()], host.RelayLines);
        });
    }

    // --- The row copy and the actions (B-8, B-9) -----------------------------------

    [Fact]
    public void TheRowsNameIsCoresCopyAndItsHintIsItsActivations()
    {
        using GraphVault vault = GraphVault.Copy("row-copy");
        PumpedDispatcher.Run(() =>
        {
            using var host = new Host(vault.Root);
            ConnectionsLeafViewModel leaf = host.Leaf;
            host.ActivateLeaf();
            host.OpenNote(Hub);
            host.Settle();
            GraphConnectionRow note = leaf.Publication.Tree!.Outgoing.First(row => row.Kind == GraphNodeKind.Note);
            GraphConnectionRow ghost = leaf.Publication.Tree!.Outgoing.First(row => row.Kind == GraphNodeKind.Ghost);

            Assert.Equal(
                Render(new GraphA11yEvent.GraphRow(GraphVerbosity.Standard, ConnectionsLeafViewModel.RowCopy(note))),
                leaf.RowName(note));
            // W7-7 R-13 (#1257; contract 35 B-9's hint, amended): a file-backed
            // row's hint says BOTH of its activations — the inventory's T16a
            // (B-16 as amended, #1274), its chord the row's through
            // NavigationHelp, never a literal. A ghost keeps T15.
            Assert.Equal(ConnectionsLabelInventory.NoteRowHint(), leaf.RowHint(note));
            Assert.Equal(ConnectionsPhrase.GhostHint, leaf.RowHint(ghost));
            Assert.Equal(ghost.References, ConnectionsLeafViewModel.RowCopy(ghost).References);

            // B-9: Show connections is listed and, since B2 (B-D6 withdrawn),
            // ENABLED for a file-backed row through the workspace's funnel;
            // it carries no reason, and the row's hint is its activation's.
            Assert.Contains(leaf.ActionSpecs(GraphNodeKind.Note), spec => spec.Action == GraphRowAction.ShowConnections);
            Assert.True(leaf.IsActionEnabled(GraphRowAction.ShowConnections, note));
            Assert.Null(leaf.ActionDisabledReason(GraphRowAction.ShowConnections));
            Assert.False(leaf.ActionAppliesTo(GraphRowAction.ShowConnections, GraphNodeKind.Ghost));
            Assert.True(leaf.IsActionEnabled(GraphRowAction.Open, note));
            Assert.True(leaf.IsActionEnabled(GraphRowAction.Reveal, note));
            Assert.False(leaf.IsActionEnabled(GraphRowAction.Open, ghost));
            Assert.True(leaf.IsActionEnabled(GraphRowAction.CreateNote, ghost));
            Assert.Equal(3, leaf.CrossingsForTests["graph_row_actions"]);
        });
    }

    [Fact]
    public void OpenFromTheLeafOpensInTheActivePaneAndPostsTheShellsLine()
    {
        using GraphVault vault = GraphVault.Copy("open-row");
        PumpedDispatcher.Run(() =>
        {
            using var host = new Host(vault.Root);
            ConnectionsLeafViewModel leaf = host.Leaf;
            host.ActivateLeaf();
            host.OpenNote(Hub);
            host.Settle();
            GraphConnectionRow note = leaf.Publication.Tree!.Outgoing.First(row => row.Path == Two);
            host.Clear();

            leaf.Activate(note, newTab: false);

            Assert.Equal(Two, host.Workspace.ActiveGroup.ActiveTab!.Path);
            Assert.Contains(host.ShellEvents, e => e is A11yEvent.OpenedFile);
            // The root followed the open (Term 3(d)) and loaded audibly.
            Assert.Equal(Two, leaf.Root);
            host.Settle();
            Assert.Contains(Summary(leaf), host.RelayLines);
        });
    }

    /// <summary>W7-7 R-13 (#1257): the gesture the row's hint names — an
    /// activation with Control opens the note in a NEW tab of the active
    /// pane (contract 35 B-9's Open in a new tab), leaving the tab that was
    /// in view where it was; like the plain activation it never re-roots —
    /// no pin, no Back step (only Show connections re-roots).</summary>
    [Fact]
    public void ActivationWithControlOpensTheNoteInANewTabAndNeverReRoots()
    {
        using GraphVault vault = GraphVault.Copy("open-row-new-tab");
        PumpedDispatcher.Run(() =>
        {
            using var host = new Host(vault.Root);
            ConnectionsLeafViewModel leaf = host.Leaf;
            host.ActivateLeaf();
            host.OpenNote(Hub);
            host.Settle();
            GraphConnectionRow note = leaf.Publication.Tree!.Outgoing.First(row => row.Path == Two);
            WorkspaceTabViewModel inView = host.Workspace.ActiveGroup.ActiveTab!;
            int tabs = host.Workspace.ActiveGroup.Tabs.Count;
            host.Clear();

            leaf.Activate(note, newTab: true);

            Assert.Equal(tabs + 1, host.Workspace.ActiveGroup.Tabs.Count);
            Assert.Equal(Two, host.Workspace.ActiveGroup.ActiveTab!.Path);
            Assert.Contains(inView, host.Workspace.ActiveGroup.Tabs);
            Assert.Equal(Hub, inView.Path);
            Assert.Contains(host.ShellEvents, e => e is A11yEvent.OpenedFile);
            Assert.Null(leaf.Pin);
            Assert.Empty(leaf.BackStack);
            host.Settle();
            Assert.DoesNotContain(ReRooted(Two), host.RelayLines);
        });
    }

    // --- The commands (B-14) and the labels (B-16) -------------------------------------

    [Fact]
    public void TheThreeCommandsAreRegisteredChordlessAndAlwaysEnabled()
    {
        using GraphVault vault = GraphVault.Copy("commands");
        PumpedDispatcher.Run(() =>
        {
            using var host = new Host(vault.Root);
            Assert.True(host.Workspace.ShowConnectionsCommand.CanExecute(null));
            Assert.True(host.Workspace.ConnectionsDeeperCommand.CanExecute(null));
            Assert.True(host.Workspace.ConnectionsShallowerCommand.CanExecute(null));
            // Without a root: no load, no line (Term 3(e)).
            host.Workspace.ConnectionsDeeperCommand.Execute(null);
            host.Workspace.ConnectionsShallowerCommand.Execute(null);
            Assert.Equal(0, host.Loads);
            Assert.Empty(host.RelayLines);
            Assert.Equal(1u, host.Leaf.Depth);
        });
    }

    /// <summary>The label inventory's entries, one theory row per (member,
    /// case) — <see cref="ConnectionsLabelInventory"/> is the data.</summary>
    public static TheoryData<string, string> LabelInventory()
    {
        var rows = new TheoryData<string, string>();
        foreach ((string _, string member, string @case, string _, Func<string> _) in ConnectionsLabelInventory.Entries)
        {
            rows.Add(member, @case);
        }
        return rows;
    }

    /// <summary>B-16 as amended (#1274): every inventory entry byte for byte —
    /// the mac's T1–T17 with their substitutions, and T16a, the Windows-only
    /// composed hint (0a-12's W1), with a substituted chord and with the one
    /// its chord row speaks through <c>NavigationHelp</c>.</summary>
    [Theory]
    [MemberData(nameof(LabelInventory))]
    public void EveryConnectionsLabelIsTheInventorys(string member, string @case)
    {
        (string item, string _, string _, string expected, Func<string> actual) = Assert.Single(
            ConnectionsLabelInventory.Entries, entry => entry.Member == member && entry.Case == @case);
        Assert.True(expected == actual(), $"{item} ({member}, {@case}): \"{actual()}\" is not the inventory's \"{expected}\"");
    }

    /// <summary>B-16's other direction (#1274): the inventory and the phrase
    /// class name the SAME members — a string site added to
    /// <c>ConnectionsPhrase</c> without an inventory entry (as T16a once was),
    /// or an entry whose member is gone, fails here. The inventory keys its
    /// entries by member NAME, so the phrase class declares each name once
    /// (#1274 review): an overload would be a second string site that no
    /// entry exercises.</summary>
    [Fact]
    public void TheInventoryAndThePhraseClassNameTheSameMembers()
    {
        const BindingFlags Declared = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly;
        string[] declared = [.. typeof(ConnectionsPhrase).GetMembers(Declared)
            .Where(member => member is FieldInfo or PropertyInfo || member is MethodInfo { IsSpecialName: false })
            .Where(member => !member.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false))
            .Select(member => member.Name)
            .Order(StringComparer.Ordinal)];
        Assert.NotEmpty(declared);
        string[] overloaded = [.. declared.GroupBy(name => name, StringComparer.Ordinal).Where(group => group.Count() > 1).Select(group => group.Key)];
        Assert.True(overloaded.Length == 0, $"ConnectionsPhrase overloads {string.Join(", ", overloaded)}; each string site is one inventory member");
        Assert.Equal(
            declared,
            ConnectionsLabelInventory.Entries.Select(entry => entry.Member).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
    }

    /// <summary>The static loading and empty labels and the leaf's posted
    /// statuses render the same sentences (0a-D3: the statuses are
    /// Windows's).</summary>
    [Fact]
    public void TheLoadingAndEmptyLabelsAreThePostedStatusesSentences()
    {
        Assert.Equal(ConnectionsPhrase.LoadingAccessible, LoadingLine());
        Assert.Equal(ConnectionsPhrase.Empty, NoConnectionsLine());
    }
}
