// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Windows;
using System.Windows.Input;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using SlateWindows.Graph;
using uniffi.slate_uniffi;

namespace SlateWindows.Tests;

/// <summary>
/// W6-2 PR B, slice B1 (#746), contracts B-6, B-8, B-9, B-13, B-16: the
/// leaf's view — the four patterns on the DATA peer at both nesting levels,
/// the occurrence as the identity, expansion restored across a refresh and
/// cleared on a root change, the model's release, the state labels per
/// state, the depth control, the row's Name / ItemStatus / HelpText, and
/// the row menu with Show connections disabled and its reason.
/// </summary>
public sealed class ConnectionsLeafViewTests
{
    private const string Hub = "hub.md";
    private const string Two = "2.md";
    private const string EmptyDestination = "empty-destination.md";
    private const string Quiet = "quiet.md";

    private sealed class Host : IDisposable
    {
        public string Root { get; }
        public VaultSession Session { get; }
        public WorkspaceViewModel Workspace { get; }
        public List<string> RelayLines { get; } = [];

        public Host(string label)
        {
            string source = Path.Combine(SourceText.RepoRoot(), "crates", "slate-core", "tests", "fixtures", "graph_vault");
            Root = Path.Combine(Path.GetTempPath(), $"slate-connections-view-{label}-{Guid.NewGuid():N}");
            foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
            {
                string target = Path.Combine(Root, Path.GetRelativePath(source, file));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file, target);
            }
            Session = VaultSession.OpenFilesystem(Root);
            using var cancel = new CancelToken();
            Session.ScanInitial(cancel);
            Workspace = new WorkspaceViewModel(
                Session,
                Root,
                () => [],
                _ => { },
                startInteractionBackgroundWork: false,
                announceRendered: line => RelayLines.Add(line.Text));
        }

        public ConnectionsLeafViewModel Leaf => Workspace.Connections;

        public void ActivateLeaf() =>
            Workspace.ActiveLeaf = WorkspaceViewModel.Leaves.First(leaf => leaf.Id == "connections");

        public void OpenNote(string path) => Workspace.OpenPath(path, WorkspaceOpenTarget.CurrentTab);

        public void Settle()
        {
            PumpedDispatcher.PumpUntilDrained(Leaf.WhenAllWorkDrained());
            PumpedDispatcher.Drain();
        }

        public void Dispose()
        {
            Workspace.Dispose();
            Session.Dispose();
            try
            {
                Directory.Delete(Root, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private static void RunSta(Action body) =>
        StaThread.RunPumped(body, TimeSpan.FromSeconds(120), "STA test body timed out.");

    /// <summary>W6-2 PR B2, B2-4 / B2-D11: the leaf's body owns Back's chord
    /// — Control alone, so the sidebar history's Ctrl+Alt+[ and Previous
    /// Tab's Ctrl+Shift+[ keep their owners — and handles it only when the
    /// workspace popped: with nothing to pop the chord falls through.</summary>
    [Fact]
    public void TheLeafBodyOwnsBacksChordWithControlAloneAndFallsThroughWithNothingToPop()
    {
        RunSta(() =>
        {
            using var host = new Host("back-chord");
            host.ActivateLeaf();
            host.Workspace.OpenPath("hub.md", WorkspaceOpenTarget.CurrentTab);
            PumpedDispatcher.PumpUntilDrained(host.Leaf.WhenAllWorkDrained());
            (Window window, ConnectionsLeafView view) = Show(host.Leaf);
            try
            {
                // FOLLOWING: nothing to pop, the chord falls through.
                Assert.False(view.TryHandleBackChord(Key.OemOpenBrackets, ModifierKeys.Control));

                Assert.True(host.Workspace.ReRootConnectionsOn("2.md"));
                PumpedDispatcher.PumpUntilDrained(host.Leaf.WhenAllWorkDrained());
                Assert.Equal("2.md", host.Leaf.Pin);
                // Other owners' chords fall through even while pinned.
                Assert.False(view.TryHandleBackChord(Key.OemOpenBrackets, ModifierKeys.Control | ModifierKeys.Alt));
                Assert.False(view.TryHandleBackChord(Key.OemOpenBrackets, ModifierKeys.Control | ModifierKeys.Shift));
                Assert.False(view.TryHandleBackChord(Key.OemCloseBrackets, ModifierKeys.Control));
                Assert.Equal("2.md", host.Leaf.Pin);
                // Back's chord pops and is handled.
                Assert.True(view.TryHandleBackChord(Key.OemOpenBrackets, ModifierKeys.Control));
                PumpedDispatcher.PumpUntilDrained(host.Leaf.WhenAllWorkDrained());
                Assert.Null(host.Leaf.Pin);
                Assert.Equal("hub.md", host.Leaf.Root);
                // The stack empty again: the chord falls through.
                Assert.False(view.TryHandleBackChord(Key.OemOpenBrackets, ModifierKeys.Control));
            }
            finally
            {
                window.Close();
            }
        });
    }

    /// <summary>#1273 (contract 39 N-3): the tree's keys are exactly its
    /// declared chords — Enter, Ctrl+Enter, Alt+Up, Alt+Down, each with its
    /// modifiers EQUAL — and no superset, subset or other key is the tree's:
    /// Shift+Enter, Alt+Enter, Ctrl+Shift+Enter, Ctrl+Alt+Down (the shell's
    /// pane focus) and the plain arrows (the tree's own walk) pass by.</summary>
    [Theory]
    [InlineData(Key.Return, ModifierKeys.None, "Activate")]
    [InlineData(Key.Return, ModifierKeys.Control, "ActivateInNewTab")]
    [InlineData(Key.Up, ModifierKeys.Alt, "PreviousGroup")]
    [InlineData(Key.Down, ModifierKeys.Alt, "NextGroup")]
    [InlineData(Key.Return, ModifierKeys.Shift, "None")]
    [InlineData(Key.Return, ModifierKeys.Alt, "None")]
    [InlineData(Key.Return, ModifierKeys.Control | ModifierKeys.Shift, "None")]
    [InlineData(Key.Return, ModifierKeys.Control | ModifierKeys.Alt, "None")]
    [InlineData(Key.Up, ModifierKeys.None, "None")]
    [InlineData(Key.Down, ModifierKeys.None, "None")]
    [InlineData(Key.Up, ModifierKeys.Alt | ModifierKeys.Shift, "None")]
    [InlineData(Key.Down, ModifierKeys.Control | ModifierKeys.Alt, "None")]
    [InlineData(Key.Left, ModifierKeys.Alt, "None")]
    [InlineData(Key.Space, ModifierKeys.None, "None")]
    [InlineData(Key.Apps, ModifierKeys.None, "None")]
    public void TheTreeKeysAreItsDeclaredChordsMatchedExactly(Key key, ModifierKeys modifiers, string action) =>
        Assert.Equal(action, ConnectionsLeafView.TreeKeyFor(key, modifiers).ToString());

    /// <summary>#1273: Alt+Up and Alt+Down seat the first row of the first
    /// and of the last group (the mac's `jumpSection`), and a superset of a
    /// tree chord is not handled — nothing moves, nothing opens.</summary>
    [Fact]
    public void AltArrowsJumpBetweenTheGroupsAndASupersetChordPassesBy()
    {
        RunSta(() =>
        {
            using var host = new Host("group-jumps");
            host.ActivateLeaf();
            host.OpenNote(Hub);
            host.Settle();
            (Window window, ConnectionsLeafView view) = Show(host.Leaf);
            try
            {
                ConnectionsRowViewModel firstIncoming = view.RootsForTests[0].Children[0];
                ConnectionsRowViewModel firstOutgoing = view.RootsForTests[1].Children[0];
                Assert.NotNull(firstIncoming.Row);
                Assert.NotNull(firstOutgoing.Row);
                ConnectionsRowViewModel last = view.RootsForTests[1].Children[^1];
                Assert.NotNull(view.RealizeContainer(last));
                last.IsSelected = true;

                Assert.True(view.TryHandleTreeKey(Key.Up, ModifierKeys.Alt));
                Assert.Same(firstIncoming, view.TreeForTests.SelectedItem);
                Assert.True(view.TryHandleTreeKey(Key.Down, ModifierKeys.Alt));
                Assert.Same(firstOutgoing, view.TreeForTests.SelectedItem);

                WorkspaceGroupViewModel group = host.Workspace.ActiveGroup;
                int tabs = group.Tabs.Count;
                foreach ((Key key, ModifierKeys modifiers) in new[]
                {
                    (Key.Up, ModifierKeys.Alt | ModifierKeys.Control),
                    (Key.Down, ModifierKeys.Alt | ModifierKeys.Shift),
                    (Key.Return, ModifierKeys.Shift),
                    (Key.Return, ModifierKeys.Alt),
                    (Key.Return, ModifierKeys.Control | ModifierKeys.Shift),
                    (Key.Return, ModifierKeys.Control | ModifierKeys.Alt),
                })
                {
                    Assert.False(view.TryHandleTreeKey(key, modifiers), $"{modifiers}+{key} was handled");
                }
                Assert.Same(firstOutgoing, view.TreeForTests.SelectedItem);
                Assert.Equal(tabs, group.Tabs.Count);
                Assert.Equal(Hub, group.ActiveTab!.Path);
            }
            finally
            {
                window.Close();
            }
        });
    }

    /// <summary>#1273 review: a ONE-SIDED graph — an outgoing-only note and
    /// an incoming-only note — lands both group jumps on its one group's
    /// first row, the pending focus delivered; an empty group's placeholder
    /// is no anchor (the mac's `jumpSection` drops an empty section).</summary>
    [Fact]
    public void AOneSidedGraphLandsBothGroupJumpsOnItsOnlyRow()
    {
        RunSta(() =>
        {
            using var host = new Host("one-sided-jumps");
            // outbound.md links out to the orphan and nothing links to it;
            // the orphan is then linked to and links nowhere.
            File.WriteAllText(Path.Combine(host.Root, "outbound.md"), "Out to [[orphan]].\n");
            using (var cancel = new CancelToken())
            {
                host.Session.ScanInitial(cancel);
            }
            host.ActivateLeaf();
            host.OpenNote("outbound.md");
            host.Settle();
            (Window window, ConnectionsLeafView view) = Show(host.Leaf);
            try
            {
                void JumpsLandOn(string path, int group)
                {
                    view.UpdateLayout();
                    Assert.Null(view.RootsForTests[1 - group].Children.Single().Row);
                    ConnectionsRowViewModel only = view.RootsForTests[group].Children.Single(row => row.Row?.Path == path);
                    foreach (Key key in new[] { Key.Up, Key.Down })
                    {
                        Assert.True(view.TryHandleTreeKey(key, ModifierKeys.Alt));
                        Assert.Same(only, view.TreeForTests.SelectedItem);
                        Assert.Null(view.PendingFocusForTests);
                        only.IsSelected = false;
                    }
                }

                // Outgoing only: Linked from is the placeholder.
                JumpsLandOn("orphan.md", group: 1);

                // Incoming only: Links to is the placeholder.
                host.OpenNote("orphan.md");
                host.Settle();
                JumpsLandOn("outbound.md", group: 0);
            }
            finally
            {
                window.Close();
            }
        });
    }

    /// <summary>W7-7 R-13 (#1257): the tree's key owner hands that decision
    /// to the selected row — with the modifiers the key handler reads
    /// injected, Control+Enter opens the note in a new tab and Enter opens
    /// the next in the current tab — and a real, plain Enter raised through
    /// the tree reaches that owner and opens the selected note in the current
    /// tab (#1273 review: a modifier held on the shared desktop is waited out
    /// first, so the event is always plain Enter and a tree whose KeyDown is
    /// not subscribed fails here). No activation moves the pin or the Back
    /// stack (only Show connections re-roots).</summary>
    [Fact]
    public void TheTreeOpensTheSelectedNoteInANewTabOnControlEnterAndInTheCurrentTabOnEnter()
    {
        RunSta(() =>
        {
            using var host = new Host("activation-keys");
            host.ActivateLeaf();
            host.OpenNote(Hub);
            host.Settle();
            // Pinned on the hub, as the checklist's route leaves it, so an
            // open keeps the hub's tree in view.
            Assert.True(host.Workspace.ReRootConnectionsOn(Hub));
            host.Settle();
            int backSteps = host.Leaf.BackStack.Count;
            (Window window, ConnectionsLeafView view) = Show(host.Leaf);
            try
            {
                WorkspaceGroupViewModel group = host.Workspace.ActiveGroup;
                WorkspaceTabViewModel hubTab = group.ActiveTab!;
                ConnectionsRowViewModel Select(string path)
                {
                    ConnectionsRowViewModel row = view.RootsForTests[1].Children.Single(r => r.Row?.Path == path);
                    Assert.NotNull(view.RealizeContainer(row));
                    row.IsSelected = true;
                    Assert.Same(row, view.TreeForTests.SelectedItem);
                    return row;
                }

                Select("10.md");
                int tabs = group.Tabs.Count;
                Assert.True(view.TryHandleTreeKey(Key.Return, ModifierKeys.Control));
                Assert.Equal(tabs + 1, group.Tabs.Count);
                Assert.Equal("10.md", group.ActiveTab!.Path);
                Assert.Contains(hubTab, group.Tabs);

                host.Settle();
                view.UpdateLayout();
                Select("010.md");
                WorkspaceTabViewModel inView = group.ActiveTab!;
                Assert.True(view.TryHandleTreeKey(Key.Return, ModifierKeys.None));
                Assert.Equal(tabs + 1, group.Tabs.Count);
                Assert.Same(inView, group.ActiveTab);
                Assert.Equal("010.md", inView.Path);

                // The key event's route: OnTreeKeyDown to the same owner, as a
                // plain Enter every time — a modifier held on the shared
                // desktop is waited out, and the thread pumps nothing between
                // that wait and the raise, so its key state cannot change.
                host.Settle();
                view.UpdateLayout();
                Select(Two);
                WorkspaceTabViewModel current = group.ActiveTab!;
                AwaitNoHeldModifier();
                var enter = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window)!, 0, Key.Return)
                {
                    RoutedEvent = Keyboard.KeyDownEvent,
                };
                view.TreeForTests.RaiseEvent(enter);
                Assert.True(enter.Handled, "a plain Enter raised through the tree went unhandled — its KeyDown does not reach OnTreeKeyDown");
                Assert.Equal(tabs + 1, group.Tabs.Count);
                Assert.Same(current, group.ActiveTab);
                Assert.Equal(Two, current.Path);

                Assert.Equal(Hub, host.Leaf.Pin);
                Assert.Equal(backSteps, host.Leaf.BackStack.Count);
            }
            finally
            {
                window.Close();
            }
        });
    }

    /// <summary>#1273 review, the Files tree facts' shape
    /// (<c>SidebarTreeKeysTests</c>): a raised key reads its modifiers off the
    /// real keyboard (<c>Keyboard.Modifiers</c>, the thread's key state), so a
    /// modifier held on the shared desktop is waited out before a plain key is
    /// raised; one still held fails here, by name.</summary>
    private static void AwaitNoHeldModifier() =>
        Assert.True(
            PumpedDispatcher.PumpUntil(() => Keyboard.Modifiers == ModifierKeys.None, TimeSpan.FromSeconds(5)),
            $"A real modifier key is held on this desktop ({Keyboard.Modifiers}); the fact raises a plain Enter.");

    /// <summary>A window hosts the view so containers realise and peers
    /// project (a detached control has no automation tree).</summary>
    private static (Window Window, ConnectionsLeafView View) Show(ConnectionsLeafViewModel model)
    {
        var view = new ConnectionsLeafView { Model = model };
        var window = new Window { Width = 400, Height = 600, Content = view, ShowInTaskbar = false, WindowStyle = WindowStyle.None };
        window.Show();
        view.UpdateLayout();
        return (window, view);
    }

    /// <summary>The ITEM peers a parent projects — the rows — apart from the
    /// container's own visuals (the expander toggle, the header text).</summary>
    private static List<AutomationPeer> DataPeers(AutomationPeer parent) =>
        [.. (parent.GetChildren() ?? []).OfType<ItemAutomationPeer>()];

    /// <summary>The four patterns as PROVIDERS — a peer that answers a
    /// pattern with an object that does not implement it answers nothing
    /// a UIA client can call.</summary>
    private static void AssertTheFourPatterns(AutomationPeer peer, string what)
    {
        Assert.IsType<ConnectionsRowDataPeer>(peer);
        Assert.IsAssignableFrom<System.Windows.Automation.Provider.IInvokeProvider>(peer.GetPattern(PatternInterface.Invoke));
        Assert.IsAssignableFrom<System.Windows.Automation.Provider.ISelectionItemProvider>(peer.GetPattern(PatternInterface.SelectionItem));
        Assert.IsAssignableFrom<System.Windows.Automation.Provider.IExpandCollapseProvider>(peer.GetPattern(PatternInterface.ExpandCollapse));
        Assert.IsAssignableFrom<System.Windows.Automation.Provider.IScrollItemProvider>(peer.GetPattern(PatternInterface.ScrollItem));
        Assert.True(peer.GetAutomationId().Length > 0, what + " has no automation id");
    }

    [Fact]
    public void TheFourPatternsAreOnTheDataPeerAtBothNestingLevelsAndTheOccurrenceIsTheIdentity()
    {
        RunSta(() =>
        {
            using var host = new Host("patterns");
            host.ActivateLeaf();
            host.OpenNote(Hub);
            host.Leaf.SetDepth(2);
            host.Settle();
            (Window window, ConnectionsLeafView view) = Show(host.Leaf);
            try
            {
                AutomationPeer treePeer = UIElementAutomationPeer.CreatePeerForElement(view.TreeForTests)!;
                Assert.Equal(AutomationControlType.Tree, treePeer.GetAutomationControlType());
                Assert.NotNull(treePeer.GetPattern(PatternInterface.Selection));
                Assert.Equal("ConnectionsTree", treePeer.GetAutomationId());

                // Two group rows at the top; each projects its children through
                // the item peer's factory — the same Invoke-carrying data peer.
                List<AutomationPeer> groups = DataPeers(treePeer);
                Assert.Equal(2, groups.Count);
                AutomationPeer outgoing = groups[1];
                AssertTheFourPatterns(outgoing, "the outgoing group");
                Assert.Equal(ConnectionsPhrase.GroupHeader(ConnectionsPhrase.OutgoingTitle, host.Leaf.Publication.Tree!.Outgoing.Count(r => r.Level == 1)), outgoing.GetName());

                // Every first-hop row realised: a top-level connection row.
                foreach (ConnectionsRowViewModel row in view.RootsForTests[1].Children)
                {
                    Assert.NotNull(view.RealizeContainer(row));
                }
                view.UpdateLayout();
                List<AutomationPeer> rows = DataPeers(outgoing);
                Assert.NotEmpty(rows);
                AutomationPeer first = rows[0];
                AssertTheFourPatterns(first, "the first row");
                GraphConnectionRow core = host.Leaf.Publication.Tree!.Outgoing.First(r => r.Level == 1);
                Assert.Equal(core.Id, first.GetAutomationId());
                Assert.Equal(host.Leaf.RowName(core), first.GetName());
                Assert.Equal(ConnectionsRowViewModel.Badge(core), first.GetItemStatus());
                Assert.Equal(host.Leaf.RowHint(core), first.GetHelpText());

                // A NESTED row (level 2) — the item peer's factory, one level down.
                ConnectionsRowViewModel? parentRow = view.RootsForTests[1].Children.FirstOrDefault(r => r.Children.Count > 0);
                Assert.NotNull(parentRow);
                Assert.NotNull(view.RealizeContainer(parentRow.Children[0]));
                view.UpdateLayout();
                AutomationPeer parentPeer = rows.Single(p => p.GetAutomationId() == parentRow.Id);
                List<AutomationPeer> nested = DataPeers(parentPeer);
                Assert.NotEmpty(nested);
                AssertTheFourPatterns(nested[0], "the nested row");
                Assert.Equal(parentRow.Children[0].Id, nested[0].GetAutomationId());
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void ExpansionSurvivesASameRootRefreshAndClearsOnARootChange()
    {
        RunSta(() =>
        {
            using var host = new Host("expansion");
            host.ActivateLeaf();
            host.OpenNote(Hub);
            host.Leaf.SetDepth(2);
            host.Settle();
            (Window window, ConnectionsLeafView view) = Show(host.Leaf);
            try
            {
                ConnectionsRowViewModel parentRow = view.RootsForTests[1].Children.First(r => r.Children.Count > 0);
                parentRow.IsExpanded = false;
                Assert.False(view.ExpansionForTests[parentRow.Id]);

                // A same-root refresh (a Show) rebuilds and RESTORES the memory.
                host.Workspace.ShowConnections();
                host.Settle();
                ConnectionsRowViewModel rebuilt = view.RootsForTests[1].Children.First(r => r.Id == parentRow.Id);
                Assert.False(rebuilt.IsExpanded);

                // A same-root refresh that makes the SELECTED occurrence vanish
                // prunes — the surviving parent's memory is kept (B-6): the
                // document's cleared selection is not a clear of the view.
                host.Leaf.SelectedOccurrence = parentRow.Children[0].Id;
                host.Leaf.SetDepth(1);
                host.Settle();
                Assert.Null(host.Leaf.SelectedOccurrence);
                Assert.True(view.ExpansionForTests.ContainsKey(parentRow.Id));

                // A root change CLEARS it (B-6).
                host.OpenNote(Two);
                host.Settle();
                Assert.Empty(view.ExpansionForTests);
                Assert.Null(view.PendingFocusForTests);

                // A collapse of the pane CLEARS it (Term 2).
                host.Leaf.SetDepth(2);
                host.Settle();
                ConnectionsRowViewModel other = view.RootsForTests.SelectMany(g => g.Children).First(r => r.Children.Count > 0);
                other.IsExpanded = false;
                Assert.NotEmpty(view.ExpansionForTests);
                host.Workspace.IsRightPaneVisible = false;
                Assert.Empty(view.ExpansionForTests);
            }
            finally
            {
                window.Close();
            }
        });
    }

    /// <summary>B-6: the occurrence id names the path from the first hop, not
    /// the root, so two roots sharing a neighbour reuse an id — a root
    /// change must CLEAR the memory, not prune it (the prune would keep the
    /// shared id's entry).</summary>
    [Fact]
    public void ARootChangeClearsTheExpansionEvenForAnOccurrenceTheNewRootShares()
    {
        RunSta(() =>
        {
            using var host = new Host("shared-clear");
            File.WriteAllText(Path.Combine(host.Root, "left.md"), "# Left\n\n[[shared]]\n");
            File.WriteAllText(Path.Combine(host.Root, "right.md"), "# Right\n\n[[shared]]\n");
            File.WriteAllText(Path.Combine(host.Root, "shared.md"), "# Shared\n\n[[hub]]\n");
            using (var cancel = new CancelToken())
            {
                host.Session.ScanInitial(cancel);
            }
            host.ActivateLeaf();
            host.OpenNote("left.md");
            host.Leaf.SetDepth(2);
            host.Settle();
            (Window window, ConnectionsLeafView view) = Show(host.Leaf);
            try
            {
                ConnectionsRowViewModel shared = view.RootsForTests[1].Children.Single(r => r.Row!.Path == "shared.md");
                Assert.NotEmpty(shared.Children);
                shared.IsExpanded = false;
                string sharedId = shared.Id;
                Assert.False(view.ExpansionForTests[sharedId]);

                host.OpenNote("right.md");
                host.Settle();

                // The same occurrence id under the new root — and no memory.
                ConnectionsRowViewModel again = view.RootsForTests[1].Children.Single(r => r.Row!.Path == "shared.md");
                Assert.Equal(sharedId, again.Id);
                Assert.True(again.IsExpanded);
                Assert.False(view.ExpansionForTests.ContainsKey(sharedId));
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void ReleasingTheModelDropsTheRowsAndTheStateLabelsFollowThePresentation()
    {
        RunSta(() =>
        {
            using var host = new Host("states");
            (Window window, ConnectionsLeafView view) = Show(host.Leaf);
            try
            {
                // NoNote: T1 on the state, the anchor visible, the tree not.
                Assert.Equal(ConnectionsPhrase.NoNote, view.StateForTests.Text);
                Assert.Equal(ConnectionsPhrase.NoNote, AutomationProperties.GetName(view.AnchorForTests));
                Assert.Equal(Visibility.Visible, view.AnchorForTests.Visibility);
                Assert.Equal(Visibility.Collapsed, view.TreeForTests.Visibility);
                Assert.Equal(ConnectionsPhrase.Title, view.HeadingForTests.Text);
                Assert.False(view.DepthForTests.IsEnabled);

                // Loading: T2 visible, T3 accessible.
                host.ActivateLeaf();
                host.OpenNote(Hub);
                Assert.Equal(ConnectionsPhrase.LoadingVisible, view.StateForTests.Text);
                Assert.Equal(ConnectionsPhrase.LoadingAccessible, AutomationProperties.GetName(view.StateForTests));
                Assert.Equal("hub.md", view.HeadingForTests.Text);
                host.Settle();

                // Ready: the tree, the summary region core's render.
                Assert.Equal(Visibility.Visible, view.TreeForTests.Visibility);
                Assert.Equal(
                    SlateUniffiMethods.A11yRender(new A11yEvent.Graph(new GraphA11yEvent.GraphNeighborhoodSummary(host.Leaf.Publication.Tree!.SummaryCounts))).Text,
                    view.SummaryForTests.Text);
                Assert.True(view.DepthForTests.IsEnabled);

                // Error: T5.
                host.Workspace.OpenPath("missing-note.md", WorkspaceOpenTarget.NewTab);
                host.Settle();
                Assert.Equal(ConnectionsPhrase.Error(host.Leaf.Publication.Failure!), view.StateForTests.Text);

                // Released: no rows, no crash, the labels neutral.
                view.Model = null;
                Assert.Empty(view.RootsForTests);
                Assert.Equal(ConnectionsPhrase.NoNote, view.StateForTests.Text);
            }
            finally
            {
                window.Close();
            }
        });
    }

    /// <summary>Codex post-implementation pass 3 (IPB-12; Term 2, B-6, B-9):
    /// a cached MENU item is inert after a collapse (the view's row actions
    /// are suspended until the next render) and after a root change the
    /// leaf did not load for (the document refuses a row of a tree that is
    /// not the current root's, the old tree staying rendered and STALE).</summary>
    [Fact]
    public void ACachedMenuItemIsInertAfterACollapseAndAfterAStaleRootChange()
    {
        RunSta(() =>
        {
            using var host = new Host("cached-menu");
            (Window window, ConnectionsLeafView view) = Show(host.Leaf);
            try
            {
                host.ActivateLeaf();
                host.OpenNote(Hub);
                host.Settle();
                ConnectionsRowViewModel row = view.RootsForTests
                    .SelectMany(group => group.Children)
                    .First(r => r.Row is { Kind: GraphNodeKind.Note, Path: not null } && r.Row.Path != Two);
                MenuItem open = view.BuildRowMenu(row).Items.OfType<MenuItem>().First(item => item.IsEnabled);

                // Collapsed: the rows stay until the next render, their actions
                // suspended — the item opens nothing.
                host.Workspace.IsRightPaneVisible = false;
                open.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                host.Settle();
                Assert.Equal(Hub, host.Workspace.ActiveGroup.ActiveTab!.Path);

                // Revealed: the mount's load re-renders and a fresh menu is built;
                // then the root moves while the leaf is INACTIVE — the old tree
                // stays rendered and stale — and the item is refused by the
                // document.
                host.Workspace.IsRightPaneVisible = true;
                host.Settle();
                ConnectionsRowViewModel again = view.RootsForTests
                    .SelectMany(group => group.Children)
                    .First(r => r.Row?.Id == row.Row!.Id);
                MenuItem fresh = view.BuildRowMenu(again).Items.OfType<MenuItem>().First(item => item.IsEnabled);
                host.Workspace.ActiveLeaf = WorkspaceViewModel.Leaves.First(leaf => leaf.Id == "outline");
                host.OpenNote(Two);
                host.Settle();
                Assert.True(host.Leaf.IsStale);
                // The view's wall: the root change re-rendered the stale tree
                // and released the cached row. The document's wall: the row's
                // core record is of a tree that is not the current root's.
                Assert.Null(again.Activate);
                Assert.False(host.Leaf.IsRowCurrent(again.Row!));
                fresh.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                host.Leaf.Activate(again.Row!, newTab: false);
                host.Settle();
                Assert.Equal(Two, host.Workspace.ActiveGroup.ActiveTab!.Path);
            }
            finally
            {
                window.Close();
            }
        });
    }

    /// <summary>Codex post-implementation pass 2 (IPB-6; B-9, B-13): a row
    /// the view dropped — after a root change, and after the model's
    /// release — is INERT for a cached automation peer: its activation
    /// delegate is gone, so invoking it opens nothing; its expansion
    /// handler is detached, so toggling it writes no expansion memory.</summary>
    [Fact]
    public void ADroppedRowIsInertForACachedPeer()
    {
        RunSta(() =>
        {
            using var host = new Host("dropped-row");
            (Window window, ConnectionsLeafView view) = Show(host.Leaf);
            try
            {
                host.ActivateLeaf();
                host.OpenNote(Hub);
                host.Settle();
                ConnectionsRowViewModel cached = view.RootsForTests
                    .SelectMany(group => group.Children)
                    .First(row => row.Row is { Kind: GraphNodeKind.Note, Path: not null } && row.Row.Path != Two);
                Assert.NotNull(cached.Activate);

                // The root moved: the old tree's rows were dropped.
                host.OpenNote(Two);
                host.Settle();
                Assert.Null(cached.Activate);
                cached.RaiseActivate();
                host.Settle();
                Assert.Equal(Two, host.Workspace.ActiveGroup.ActiveTab!.Path);
                Assert.Equal(Two, host.Leaf.Root);
                bool wasExpanded = cached.IsExpanded;
                cached.IsExpanded = !wasExpanded;
                // A fresh render of the same root keeps its own memory: the
                // detached row wrote none.
                host.Workspace.ConnectionsDeeperCommand.Execute(null);
                host.Settle();
                Assert.All(
                    view.RootsForTests.SelectMany(group => group.Children).Where(row => row.Row?.Id == cached.Row?.Id),
                    row => Assert.True(row.IsExpanded));

                // The model's release drops the live rows the same way.
                ConnectionsRowViewModel live = view.RootsForTests.SelectMany(group => group.Children).First(row => row.Row is not null);
                Assert.NotNull(live.Activate);
                view.Model = null;
                Assert.Null(live.Activate);
                live.RaiseActivate();
                Assert.Equal(Two, host.Workspace.ActiveGroup.ActiveTab!.Path);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void TheEmptyNeighbourhoodShowsT4UnderTheSummary()
    {
        RunSta(() =>
        {
            using var host = new Host("empty");
            File.WriteAllText(Path.Combine(host.Root, "lonely.md"), "# Lonely\n");
            using (var cancel = new CancelToken())
            {
                host.Session.ScanInitial(cancel);
            }
            host.ActivateLeaf();
            host.OpenNote("lonely.md");
            host.Settle();
            (Window window, ConnectionsLeafView view) = Show(host.Leaf);
            try
            {
                Assert.Equal(ConnectionsPhrase.Empty, view.StateForTests.Text);
                Assert.Equal(Visibility.Visible, view.SummaryForTests.Visibility);
                Assert.Equal(Visibility.Collapsed, view.TreeForTests.Visibility);
                Assert.True(view.FocusAnchor());
                Assert.True(view.AnchorForTests.IsKeyboardFocused);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void TheDepthControlIsNamedHintedAndMapsTagsToCoresDepth()
    {
        RunSta(() =>
        {
            using var host = new Host("depth");
            host.ActivateLeaf();
            host.OpenNote(Hub);
            host.Settle();
            (Window window, ConnectionsLeafView view) = Show(host.Leaf);
            try
            {
                ComboBox depth = view.DepthForTests;
                Assert.Equal(ConnectionsPhrase.DepthName, AutomationProperties.GetName(depth));
                Assert.Equal(ConnectionsPhrase.DepthHint, AutomationProperties.GetHelpText(depth));
                Assert.Equal("ConnectionsDepth", AutomationProperties.GetAutomationId(depth));
                Assert.Equal(ConnectionsPhrase.DepthTags, depth.Items.Cast<string>());
                Assert.Equal("Links", depth.SelectedItem);

                depth.SelectedItem = "2 links away";
                Assert.Equal(2u, host.Leaf.Depth);
                host.Settle();
                Assert.Equal(2u, host.Leaf.Publication.Tree!.Depth);

                // The model's own change (the palette's Deeper) follows back.
                host.Workspace.ConnectionsDeeperCommand.Execute(null);
                host.Settle();
                Assert.Equal("3 links away", depth.SelectedItem);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void TheRowMenuIsCoresInventoryWithShowConnectionsDisabledAndItsReasonOnTheAction()
    {
        RunSta(() =>
        {
            using var host = new Host("menu");
            host.ActivateLeaf();
            host.OpenNote(Hub);
            host.Settle();
            (Window window, ConnectionsLeafView view) = Show(host.Leaf);
            try
            {
                ConnectionsRowViewModel note = view.RootsForTests[1].Children.First(r => r.Row!.Kind == GraphNodeKind.Note);
                ContextMenu menu = view.BuildRowMenu(note);
                string[] titles = [.. menu.Items.Cast<MenuItem>().Select(i => (string)i.Header)];
                Assert.Equal(host.Leaf.ActionSpecs(GraphNodeKind.Note).Select(s => s.Title), titles);
                MenuItem show = menu.Items.Cast<MenuItem>().Single(i => (string)i.Header == host.Leaf.ActionSpecs(GraphNodeKind.Note).Single(s => s.Action == GraphRowAction.ShowConnections).Title);
                // Since B2 (B-D6 withdrawn): enabled, its help text the title.
                Assert.True(show.IsEnabled);
                Assert.Equal((string)show.Header, AutomationProperties.GetHelpText(show));
                // The ROW's hint is its activation's, never the action's reason
                // (B-9): the inventory's T16a (W7-7 R-13; B-16 as amended).
                Assert.Equal(ConnectionsLabelInventory.NoteRowHint(), note.Hint);
                MenuItem open = menu.Items.Cast<MenuItem>().First();
                Assert.True(open.IsEnabled);
            }
            finally
            {
                window.Close();
            }
        });
    }

    /// <summary>W6-2 PR B2 (T6, the journey's finding): the row menu EXISTS
    /// from construction as the tree's own — WPF opens the menu that exists
    /// when the Menu key, Shift+F10 or a right-click arrives, and a menu
    /// first assigned inside the opening event is too late for that request
    /// (the grid's rule) — its items rebuilt per request from the row in
    /// core's order; and the tree's own key handler leaves the Menu key to
    /// WPF (B1 answered it twice, and the two answers left nothing open).</summary>
    [Fact]
    public void TheRowMenuExistsFromConstructionAndTheMenuKeyIsWpfs()
    {
        RunSta(() =>
        {
            using var host = new Host("persistent-menu");
            host.ActivateLeaf();
            host.OpenNote(Hub);
            host.Settle();
            (Window window, ConnectionsLeafView view) = Show(host.Leaf);
            try
            {
                ContextMenu menu = view.RowMenuForTests;
                Assert.Same(menu, view.TreeForTests.ContextMenu);
                ConnectionsRowViewModel note = view.RootsForTests[1].Children.First(r => r.Row!.Kind == GraphNodeKind.Note);
                Assert.Equal(host.Leaf.ActionSpecs(GraphNodeKind.Note).Select(s => s.Title), view.RebuildRowMenuForTests(note));
                Assert.Same(menu, view.TreeForTests.ContextMenu);
                // A second request rebuilds the SAME menu: the items are new,
                // the menu is not.
                Assert.Equal(host.Leaf.ActionSpecs(GraphNodeKind.Note).Select(s => s.Title), view.RebuildRowMenuForTests(note));
                Assert.Same(menu, view.TreeForTests.ContextMenu);

                // The Menu key through the tree: not handled here — WPF's
                // popup service owns it.
                note.IsSelected = true;
                var apps = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window)!, 0, Key.Apps)
                {
                    RoutedEvent = Keyboard.KeyDownEvent,
                };
                view.TreeForTests.RaiseEvent(apps);
                Assert.False(apps.Handled);
                Assert.False(menu.IsOpen);
            }
            finally
            {
                window.Close();
            }
        });
    }

    /// <summary>Term 9's anchor with no rows — codex post-implementation
    /// pass 1, IPC-1: the state's host projects a UIA peer carrying the
    /// leaf's identity, the state's accessible text as its Name and its
    /// keyboard focusability, in EVERY no-row presentation — no note, the
    /// root's first load (Loading), a stale root, an error, and a tree with
    /// no rows — so a reader whose focus lands there reads the state, never
    /// the window.</summary>
    [Fact]
    public void TheNoRowAnchorProjectsAPeerNamedByTheStateInEveryNoRowPresentation()
    {
        RunSta(() =>
        {
            using var host = new Host("anchor-peer");
            (Window window, ConnectionsLeafView view) = Show(host.Leaf);
            try
            {
                AutomationPeer Peer()
                {
                    AutomationPeer? peer = UIElementAutomationPeer.CreatePeerForElement(view.AnchorForTests);
                    Assert.NotNull(peer);
                    Assert.IsType<ConnectionsAnchorAutomationPeer>(peer);
                    Assert.Equal("ConnectionsLeaf", peer.GetAutomationId());
                    Assert.Equal(AutomationControlType.Group, peer.GetAutomationControlType());
                    Assert.True(peer.IsControlElement());
                    Assert.True(peer.IsContentElement());
                    return peer;
                }

                // No note: the anchor shown, focusable, named by the state.
                Assert.Equal(Visibility.Visible, view.AnchorForTests.Visibility);
                Assert.Equal(ConnectionsPhrase.NoNote, Peer().GetName());
                Assert.True(Peer().IsKeyboardFocusable());
                Assert.True(view.AnchorForTests.Focus());
                Assert.True(view.AnchorForTests.IsKeyboardFocused);

                // The root's first load REJECTED at the receiver (the tree's
                // echo names another path): Loading, nothing in flight.
                host.ActivateLeaf();
                bool armed = true;
                host.Leaf.EnvelopeForTests = envelope =>
                {
                    if (!armed)
                    {
                        return envelope;
                    }
                    armed = false;
                    return envelope with { TreePath = "rejected.md" };
                };
                host.OpenNote(Hub);
                host.Settle();
                host.Leaf.EnvelopeForTests = null;
                Assert.Equal(ConnectionsLoadState.Loading, host.Leaf.Publication.State);
                Assert.Equal(Visibility.Visible, view.AnchorForTests.Visibility);
                Assert.Equal(ConnectionsPhrase.LoadingAccessible, Peer().GetName());
                host.Workspace.ConnectionsDeeperCommand.Execute(null);
                host.Settle();
                Assert.Equal(Visibility.Collapsed, view.AnchorForTests.Visibility);

                // A stale root: the note moved while the leaf was inactive.
                host.Workspace.ActiveLeaf = WorkspaceViewModel.Leaves.First(leaf => leaf.Id == "outline");
                host.OpenNote(Two);
                host.Settle();
                Assert.True(host.Leaf.IsStale);
                Assert.Equal(Visibility.Visible, view.AnchorForTests.Visibility);
                Assert.Equal(ConnectionsPhrase.LoadingAccessible, Peer().GetName());
                host.ActivateLeaf();
                host.Settle();

                // An error: the next fetch fails.
                int remaining = 1;
                host.Leaf.FetchGateForTests = () =>
                {
                    if (remaining-- > 0)
                    {
                        throw new InvalidOperationException("injected");
                    }
                };
                host.Workspace.ConnectionsDeeperCommand.Execute(null);
                host.Settle();
                Assert.Equal(Visibility.Visible, view.AnchorForTests.Visibility);
                Assert.Equal(ConnectionsPhrase.Error("injected"), Peer().GetName());

                // No rows: a note nothing links and that links nothing.
                host.OpenNote("orphan.md");
                host.Settle();
                Assert.Equal(Visibility.Visible, view.AnchorForTests.Visibility);
                Assert.Equal(ConnectionsPhrase.Empty, Peer().GetName());
                Assert.True(view.AnchorForTests.Focus());
                Assert.True(view.AnchorForTests.IsKeyboardFocused);
            }
            finally
            {
                window.Close();
            }
        });
    }

    /// <summary>The focus keep-alive's repair rule — codex post-implementation
    /// pass 1, IPC-3: focus counts as LOST on nothing, on the window, or on an
    /// element no longer visible; a live visible element elsewhere is the
    /// user's move and is left alone.</summary>
    [Fact]
    public void FocusCountsAsLostOnNothingTheWindowOrACollapsedElementOnly()
    {
        RunSta(() =>
        {
            var window = new Window { Width = 200, Height = 200, ShowInTaskbar = false, WindowStyle = WindowStyle.None };
            var visible = new TextBox();
            var collapsed = new TextBox { Visibility = Visibility.Collapsed };
            window.Content = new StackPanel { Children = { visible, collapsed } };
            window.Show();
            try
            {
                Assert.True(ConnectionsLeafView.FocusIsLost(null));
                Assert.True(ConnectionsLeafView.FocusIsLost(window));
                Assert.True(ConnectionsLeafView.FocusIsLost(collapsed));
                Assert.False(ConnectionsLeafView.FocusIsLost(visible));
            }
            finally
            {
                window.Close();
            }
        });
    }

    /// <summary>The keep-alive, integrated — codex post-implementation pass 2,
    /// IPC-10: a render that replaces the rows under keyboard focus lands
    /// focus back inside the leaf when focus was lost with them; but a
    /// handler that moved focus to a live sibling the moment the tree lost it
    /// keeps that focus — the immediate branch repairs only what it replaced
    /// or what is lost, never a live move elsewhere.</summary>
    [Fact]
    public void TheKeepAliveRepairsLostFocusAndLeavesALiveMoveElsewhere()
    {
        RunSta(() =>
        {
            using var host = new Host("keep-alive");
            host.ActivateLeaf();
            host.OpenNote(Hub);
            host.Settle();
            var view = new ConnectionsLeafView { Model = host.Leaf };
            var sibling = new TextBox();
            var window = new Window
            {
                Width = 400,
                Height = 600,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.None,
                Content = new StackPanel { Children = { sibling, view } },
            };
            window.Show();
            view.UpdateLayout();
            try
            {
                // Focus on a row; a root change replaces the rows: focus lands
                // back inside the leaf (its anchor while Loading, a row after).
                ConnectionsRowViewModel row = view.RootsForTests[1].Children.First(r => r.Row!.Kind == GraphNodeKind.Note);
                Assert.True(view.RealizeContainer(row)!.Focus());
                Assert.True(view.TreeForTests.IsKeyboardFocusWithin);
                host.OpenNote(Two);
                host.Settle();
                view.UpdateLayout();
                PumpedDispatcher.Drain();
                Assert.True(view.IsKeyboardFocusWithin, "the render replaced the rows and lost focus to the window");
                Assert.False(sibling.IsKeyboardFocused);

                // Focus on a row again; the moment the tree loses focus-within
                // (its rows replaced), a handler moves focus to the sibling:
                // the keep-alive leaves it there.
                ConnectionsRowViewModel again = view.RootsForTests[1].Children.First(r => r.Row!.Kind == GraphNodeKind.Note);
                Assert.True(view.RealizeContainer(again)!.Focus());
                void MoveToSibling(object sender, DependencyPropertyChangedEventArgs e)
                {
                    if (e.NewValue is false)
                    {
                        _ = sibling.Focus();
                    }
                }
                view.TreeForTests.IsKeyboardFocusWithinChanged += MoveToSibling;
                try
                {
                    host.OpenNote(Hub);
                    host.Settle();
                    view.UpdateLayout();
                    PumpedDispatcher.Drain();
                    Assert.True(sibling.IsKeyboardFocused, "the keep-alive took focus back from a live element the user had moved to");
                    Assert.False(view.IsKeyboardFocusWithin);
                }
                finally
                {
                    view.TreeForTests.IsKeyboardFocusWithinChanged -= MoveToSibling;
                }
            }
            finally
            {
                window.Close();
            }
        });
    }

    /// <summary>
    /// W7-7 PR 4 (#1247; codex round 7 finding 1): the leaf has ONE row
    /// landing, and it respects only a SHOWN selection — a nested connection
    /// selected and then hidden by collapsing its parent is not re-expanded
    /// by the boundary's landing, which lands on the first row unselected as
    /// Tab and UI Automation's SetFocus do; and Enter, Ctrl+Enter and the
    /// keyboard's menu act on the row that holds the keys, never on the
    /// hidden selection.
    /// </summary>
    [Fact]
    public void ALandingRespectsOnlyAShownSelectionAndTheKeysActOnTheFocusedRow()
    {
        RunSta(() =>
        {
            using var host = new Host("focused-row");
            host.ActivateLeaf();
            host.OpenNote(Hub);
            host.Leaf.SetDepth(2);
            host.Settle();
            // Pinned on the hub, so an open keeps the hub's tree in view.
            Assert.True(host.Workspace.ReRootConnectionsOn(Hub));
            host.Settle();
            var view = new ConnectionsLeafView { Model = host.Leaf };
            var outside = new Button { Content = "Outside" };
            var window = new Window
            {
                Width = 400,
                Height = 700,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.None,
                Content = new DockPanel { Children = { outside, view } },
            };
            DockPanel.SetDock(outside, Dock.Top);
            window.Show();
            view.UpdateLayout();
            try
            {
                WorkspaceGroupViewModel group = host.Workspace.ActiveGroup;
                ConnectionsRowViewModel parent = view.RootsForTests[1].Children.First(r => r.Children.Count > 0);
                ConnectionsRowViewModel hidden = parent.Children.First(r => r.Row is { Kind: GraphNodeKind.Note });
                // The nested row realized, its parent collapsed, and THEN the
                // selection moved onto it — the leaf's selection sync seats a
                // row wherever the selection is (collapsing over a selected row
                // would have moved the selection up to the collapsed one).
                Assert.NotNull(view.RealizeContainer(hidden));
                parent.IsExpanded = false;
                view.UpdateLayout();
                hidden.IsSelected = true;
                Assert.Same(hidden, view.TreeForTests.SelectedItem);
                Assert.False(parent.IsExpanded, "premise: the parent did not stay collapsed");

                // The boundary's landing: the first row, unselected; the
                // collapsed parent stays collapsed, the hidden selection stays.
                Assert.True(outside.Focus());
                Assert.True(view.FocusAnchor());
                Assert.Same(view.RootsForTests[0], Assert.IsType<ConnectionsTreeItem>(Keyboard.FocusedElement).DataContext);
                Assert.False(parent.IsExpanded, "the landing re-expanded the row above the hidden selection");
                Assert.Same(hidden, view.TreeForTests.SelectedItem);

                // Tab's and UI Automation's landing is the same one.
                Assert.True(outside.Focus());
                Assert.True(SelectorFocus.LandOnStop(view.TreeForTests));
                Assert.Same(view.RootsForTests[0], Assert.IsType<ConnectionsTreeItem>(Keyboard.FocusedElement).DataContext);
                Assert.False(parent.IsExpanded);

                // A shown note row holds the keys, unselected: Ctrl+Enter
                // opens IT in a new tab...
                ConnectionsRowViewModel shown = view.RootsForTests[0].Children
                    .First(r => r.Row is { Kind: GraphNodeKind.Note } row && row.Path != hidden.Row!.Path && row.Path != Two);
                FocusUnselected(view, shown);
                int tabs = group.Tabs.Count;
                Assert.True(view.TryHandleTreeKey(Key.Return, ModifierKeys.Control));
                Assert.Equal(tabs + 1, group.Tabs.Count);
                Assert.Equal(shown.Row!.Path, group.ActiveTab!.Path);
                host.Settle();
                view.UpdateLayout();

                // ...and Enter opens IT in the current tab (from another
                // note, so the open is observable).
                host.OpenNote(Two);
                host.Settle();
                view.UpdateLayout();
                Assert.Equal(Two, group.ActiveTab!.Path);
                FocusUnselected(view, shown);
                Assert.True(view.TryHandleTreeKey(Key.Return, ModifierKeys.None));
                Assert.Equal(shown.Row!.Path, group.ActiveTab!.Path);
                Assert.Equal(tabs + 1, group.Tabs.Count);
                host.Settle();
                view.UpdateLayout();

                // Shift+F10's menu is the focused row's: its Open opens IT
                // (from another note, so the open is observable).
                host.OpenNote(Two);
                host.Settle();
                view.UpdateLayout();
                Assert.Equal(Two, group.ActiveTab!.Path);
                FocusUnselected(view, shown);
                var request = (ContextMenuEventArgs)Activator.CreateInstance(
                    typeof(ContextMenuEventArgs),
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic,
                    null,
                    [Keyboard.FocusedElement, true],
                    null)!;
                request.RoutedEvent = FrameworkElement.ContextMenuOpeningEvent;
                ((UIElement)Keyboard.FocusedElement).RaiseEvent(request);
                Assert.False(request.Handled, "the keyboard's menu request over a focused note row was refused");
                string open = host.Leaf.ActionSpecs(GraphNodeKind.Note).First(spec => spec.Action == GraphRowAction.Open).Title;
                MenuItem openItem = view.RowMenuForTests.Items.OfType<MenuItem>().Single(item => (string)item.Header == open);
                openItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Assert.Equal(shown.Row!.Path, group.ActiveTab!.Path);
                Assert.Same(hidden, view.TreeForTests.SelectedItem);
            }
            finally
            {
                window.Close();
            }
        });

        static void FocusUnselected(ConnectionsLeafView view, ConnectionsRowViewModel row)
        {
            ConnectionsTreeItem container = view.RealizeContainer(row)
                ?? throw new Xunit.Sdk.XunitException($"{row.Id} has no container");
            Assert.True(LandingTreeViewItem.FocusUnselected(container));
            Assert.NotSame(row, view.TreeForTests.SelectedItem);
        }
    }

    /// <summary>
    /// Codex PR 4's final check: a double-click on the tree's empty area
    /// opens nothing — the selection (maybe hidden under a collapsed row) and
    /// the row a press on the empty area landed on are not the pointer's row
    /// — and a double-click on a row opens that row.
    /// </summary>
    [Fact]
    public void ADoubleClickOpensOnlyTheRowItHit()
    {
        RunSta(() =>
        {
            using var host = new Host("double-click");
            host.ActivateLeaf();
            host.OpenNote(Hub);
            host.Settle();
            Assert.True(host.Workspace.ReRootConnectionsOn(Hub));
            host.Settle();
            (Window window, ConnectionsLeafView view) = Show(host.Leaf);
            try
            {
                WorkspaceGroupViewModel group = host.Workspace.ActiveGroup;
                ConnectionsRowViewModel selected = view.RootsForTests[1].Children.First(r => r.Row is { Kind: GraphNodeKind.Note });
                Assert.NotNull(view.RealizeContainer(selected));
                selected.IsSelected = true;

                view.TreeForTests.RaiseEvent(DoubleClick(view.TreeForTests));

                Assert.Equal(Hub, group.ActiveTab!.Path);

                ConnectionsRowViewModel other = view.RootsForTests[0].Children
                    .First(r => r.Row is { Kind: GraphNodeKind.Note } row && row.Path != selected.Row!.Path);
                ConnectionsTreeItem container = view.RealizeContainer(other)!;
                view.TreeForTests.RaiseEvent(DoubleClick(System.Windows.Media.VisualTreeHelper.GetChild(container, 0)));

                Assert.Equal(other.Row!.Path, group.ActiveTab!.Path);
            }
            finally
            {
                window.Close();
            }
        });

        static MouseButtonEventArgs DoubleClick(object hit) =>
            new(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
            {
                RoutedEvent = Control.MouseDoubleClickEvent,
                Source = hit,
            };
    }

    /// <summary>W6-2 PR C (C-9): a verbosity change re-names the leaf's
    /// RETAINED rows at the new level — the copy to the bare label — with
    /// no load, no new publication and nothing spoken.</summary>
    [Fact]
    public void ALeafRowsNameChangesWithNoLoad()
    {
        RunSta(() =>
        {
            using var host = new Host("relabel");
            host.ActivateLeaf();
            host.OpenNote(Hub);
            host.Settle();
            (Window window, ConnectionsLeafView view) = Show(host.Leaf);
            try
            {
                GraphConnectionRow core = host.Leaf.Publication.Tree!.Outgoing.First(r => r.Level == 1);
                ConnectionsRowViewModel before = view.RootsForTests[1].Children.First(r => r.Id == core.Id);
                Assert.Equal(host.Leaf.RowName(core), before.Name);
                Assert.NotEqual(core.Label, before.Name);
                int loads = host.Leaf.LoadsIssuedForTests;
                ulong seq = host.Leaf.SeqForTests;
                int lines = host.RelayLines.Count;

                // IPG-13: the row's VISIBLE text binds to Display, which
                // derives from Name — WPF cannot infer that, so a re-label
                // that raises Name alone moves the automation peer and
                // leaves the text on screen at the old level.
                var raised = new List<string>();
                before.PropertyChanged += (_, e) => raised.Add(e.PropertyName!);

                host.Workspace.GraphPreferences.SetVerbosityCommand.Execute("terse");
                PumpedDispatcher.Drain();

                ConnectionsRowViewModel after = view.RootsForTests[1].Children.First(r => r.Id == core.Id);
                Assert.Same(before, after);
                Assert.Contains(nameof(ConnectionsRowViewModel.Name), raised);
                Assert.Contains(nameof(ConnectionsRowViewModel.Display), raised);
                Assert.Equal(after.Name, after.Display);
                Assert.Equal(core.Label, after.Name);
                Assert.Equal(host.Leaf.RowName(core), after.Name);
                Assert.Equal(loads, host.Leaf.LoadsIssuedForTests);
                Assert.Equal(seq, host.Leaf.SeqForTests);
                Assert.Equal(lines, host.RelayLines.Count);
            }
            finally
            {
                window.Close();
            }
        });
    }

    /// <summary>#1955: WPF reads a row's item where its container gives no
    /// name: a row rebuilt under the keys before its container's Name is
    /// applied, and a row a refresh removed. A connections row reads its own
    /// Name there, never its type's, and follows a re-label.</summary>
    [Fact]
    public void AConnectionsRowReadsItsNameWhereWpfReadsTheItem()
    {
        ConnectionsRowViewModel empty = ConnectionsRowViewModel.ForEmpty("in:empty", "No links yet");
        ConnectionsRowViewModel group = ConnectionsRowViewModel.ForGroup("in", "Incoming", 2);

        Assert.Equal("No links yet", empty.ToString());
        Assert.Equal(group.Name, group.ToString());
        group.Name = "Incoming, renamed";
        Assert.Equal("Incoming, renamed", group.ToString());
    }

    /// <summary>A note whose one link is a Markdown link with an empty
    /// destination, <c>[link]()</c>. Core keeps the link, leaves it
    /// unresolved and labels its ghost with the empty destination, so at
    /// terse the row's Name is empty.</summary>
    private static void WriteAnEmptyDestination(Host host)
    {
        File.WriteAllText(Path.Combine(host.Root, EmptyDestination), "# Empty destination\n\nA link with no destination: [link]().\n");
        using var cancel = new CancelToken();
        host.Session.ScanInitial(cancel);
    }

    /// <summary>The empty destination's row under Links to.</summary>
    private static ConnectionsRowViewModel EmptyDestinationRow(ConnectionsLeafView view) =>
        Assert.Single(view.RootsForTests[1].Children, row => row.Row is { Kind: GraphNodeKind.Ghost, Label: "" });

    /// <summary>Notes written into the vault, which is scanned again.</summary>
    private static void WriteNotes(Host host, params (string Path, string Text)[] notes)
    {
        foreach ((string path, string text) in notes)
        {
            File.WriteAllText(Path.Combine(host.Root, path), text);
        }
        using var cancel = new CancelToken();
        host.Session.ScanInitial(cancel);
    }

    /// <summary>The row under Linked from for the note at
    /// <paramref name="path"/>.</summary>
    private static ConnectionsRowViewModel IncomingRow(ConnectionsLeafView view, string path) =>
        Assert.Single(view.RootsForTests[0].Children, row => row.Row?.Path == path);

    /// <summary>A connection row's copy at the standard level: the Name
    /// the same row has there.</summary>
    private static string StandardCopy(ConnectionsRowViewModel row) =>
        GraphAnnouncer.RenderLabel(new GraphA11yEvent.GraphRow(GraphVerbosity.Standard, ConnectionsLeafViewModel.RowCopy(row.Row!)));

    /// <summary>#1955: the name a row's container reads once its style is
    /// applied, the sibling rule's name: what a reader hears for the row
    /// once it settles. Before that, a row rebuilt under the keys, or one a
    /// refresh removed, reads the item, its <c>ToString()</c>: the early
    /// name.</summary>
    private static string SettledName(ConnectionsLeafView view, ConnectionsRowViewModel row)
    {
        ConnectionsTreeItem? container = view.RealizeContainer(row);
        Assert.NotNull(container);
        view.UpdateLayout();
        PumpedDispatcher.Drain();
        return AutomationProperties.GetName(container);
    }

    /// <summary>#1955 (46-86, Codex rounds 1 and 2): at terse an empty
    /// Markdown destination's row is named by its label, which is empty.
    /// The row has one name: what WPF reads early, from the item, is what
    /// its container reads once it is named. That name is the row's copy at
    /// the standard level, words the row already says there; never nothing,
    /// and never "Item N" once the container is named.</summary>
    [Fact]
    public void AnEmptyDestinationsRowReadsOneNameEarlyAndSettledAtTerse()
    {
        RunSta(() =>
        {
            using var host = new Host("empty-destination-terse");
            WriteAnEmptyDestination(host);
            host.Workspace.GraphPreferences.SetVerbosityCommand.Execute("terse");
            PumpedDispatcher.Drain();
            Assert.Equal(GraphVerbosity.Terse, host.Leaf.Verbosity);
            host.ActivateLeaf();
            host.OpenNote(EmptyDestination);
            host.Settle();
            (Window window, ConnectionsLeafView view) = Show(host.Leaf);
            try
            {
                ConnectionsRowViewModel row = EmptyDestinationRow(view);
                Assert.True(SpeechKey.IsSilent(row.Name), $"premise: terse names the row by its empty label; got '{row.Name}'.");
                Assert.Equal(ConnectionsPhrase.BadgeUnresolved, row.Status);
                string early = row.ToString();
                Assert.Equal(StandardCopy(row), early);
                Assert.Equal(early, SettledName(view, row));
            }
            finally
            {
                window.Close();
            }
        });
    }

    /// <summary>#1955 (46-86, Codex rounds 1 and 2): a change to terse
    /// renames the retained rows in place (C-9's re-label), so the empty
    /// destination's row, the same object, turns silent under the reader.
    /// Early and settled, the row reads the same words before the change and
    /// after it: its copy at the standard level.</summary>
    [Fact]
    public void AnEmptyDestinationsRowKeepsItsWordsEarlyAndSettledAcrossAChangeToTerse()
    {
        RunSta(() =>
        {
            using var host = new Host("empty-destination-relabel");
            WriteAnEmptyDestination(host);
            host.ActivateLeaf();
            host.OpenNote(EmptyDestination);
            host.Settle();
            (Window window, ConnectionsLeafView view) = Show(host.Leaf);
            try
            {
                ConnectionsRowViewModel before = EmptyDestinationRow(view);
                Assert.Equal(host.Leaf.RowName(before.Row!), before.Name);
                Assert.False(SpeechKey.IsSilent(before.Name), $"premise: the standard copy names the row; got '{before.Name}'.");
                string words = before.Name;
                Assert.Equal(words, before.ToString());
                Assert.Equal(words, SettledName(view, before));

                host.Workspace.GraphPreferences.SetVerbosityCommand.Execute("terse");
                PumpedDispatcher.Drain();

                ConnectionsRowViewModel after = EmptyDestinationRow(view);
                Assert.Same(before, after);
                Assert.True(SpeechKey.IsSilent(after.Name), $"premise: the change renamed the row in place by its empty label; got '{after.Name}'.");
                Assert.Equal(words, after.ToString());
                Assert.Equal(words, SettledName(view, after));
            }
            finally
            {
                window.Close();
            }
        });
    }

    /// <summary>#1955 (46-86, Codex round 1): a note's label can be silent
    /// too (a file named " .md" has the stem " "), and a plain note carries
    /// no badge. Where WPF reads the item, such a row at terse reads its copy
    /// at the standard level, the name the same row has there.</summary>
    [Fact]
    public void ANoteRowWithASilentLabelReadsItsStandardCopyWhereWpfReadsTheItemAtTerse()
    {
        RunSta(() =>
        {
            using var host = new Host("silent-note-terse");
            host.Workspace.GraphPreferences.SetVerbosityCommand.Execute("terse");
            PumpedDispatcher.Drain();
            host.ActivateLeaf();
            host.OpenNote(Hub);
            host.Settle();
            GraphConnectionRow note = host.Leaf.Publication.Tree!.Outgoing.First(r => r is { Kind: GraphNodeKind.Note, EmbedOnly: false });
            GraphConnectionRow silent = note with { Label = " " };

            ConnectionsRowViewModel row = ConnectionsRowViewModel.ForRow(host.Leaf, silent, snippet: null);

            Assert.True(SpeechKey.IsSilent(row.Name), $"premise: terse names the row by its silent label; got '{row.Name}'.");
            Assert.True(SpeechKey.IsSilent(row.Status), $"premise: a plain note carries no badge; got '{row.Status}'.");
            string standard = GraphAnnouncer.RenderLabel(new GraphA11yEvent.GraphRow(GraphVerbosity.Standard, ConnectionsLeafViewModel.RowCopy(silent)));
            Assert.False(SpeechKey.IsSilent(standard), $"premise: the standard copy says something; got '{standard}'.");
            Assert.Equal(standard, row.ToString());
        });
    }

    /// <summary>#1955 (46-86, Codex round 2): a note in a file named
    /// " .md" has the stem " ", so at terse its row under Linked from is
    /// named by a silent label, and a plain note carries no badge. Early and
    /// settled, the row reads one name: its copy at the standard
    /// level.</summary>
    [Fact]
    public void ABlankStemNotesRowReadsOneNameEarlyAndSettledAtTerse()
    {
        RunSta(() =>
        {
            using var host = new Host("blank-stem-terse");
            WriteNotes(host, (Quiet, "# Quiet\n"), (" .md", "Links to [[quiet]].\n"));
            host.Workspace.GraphPreferences.SetVerbosityCommand.Execute("terse");
            PumpedDispatcher.Drain();
            host.ActivateLeaf();
            host.OpenNote(Quiet);
            host.Settle();
            (Window window, ConnectionsLeafView view) = Show(host.Leaf);
            try
            {
                ConnectionsRowViewModel row = IncomingRow(view, " .md");
                Assert.True(SpeechKey.IsSilent(row.Name), $"premise: terse names the row by its blank stem; got '{row.Name}'.");
                Assert.True(SpeechKey.IsSilent(row.Status), $"premise: a plain note carries no badge; got '{row.Status}'.");
                string early = row.ToString();
                Assert.Equal(StandardCopy(row), early);
                Assert.Equal(early, SettledName(view, row));
            }
            finally
            {
                window.Close();
            }
        });
    }

    /// <summary>#1955 (46-86, Codex round 2): silent siblings are still told
    /// apart. Three blank-stem notes link to one note. Two of them read
    /// alike at the standard level (one link out each), the third reads its
    /// own words (two links out). Each row's settled name is the words it
    /// reads early: the third's exactly, and each of the two namesakes' with
    /// the ordinal the sibling rule gives every pair of namesakes in this
    /// tree. No two of the three settled names read alike.</summary>
    [Fact]
    public void SilentSiblingsReadTheirOwnWordsEarlyAndSettledAndStayApartAtTerse()
    {
        RunSta(() =>
        {
            using var host = new Host("silent-siblings-terse");
            WriteNotes(
                host,
                (Quiet, "# Quiet\n"),
                (" .md", "Links to [[quiet]].\n"),
                ("  .md", "Links to [[quiet]].\n"),
                ("   .md", "Links to [[quiet]] and [[hub]].\n"));
            host.Workspace.GraphPreferences.SetVerbosityCommand.Execute("terse");
            PumpedDispatcher.Drain();
            host.ActivateLeaf();
            host.OpenNote(Quiet);
            host.Settle();
            (Window window, ConnectionsLeafView view) = Show(host.Leaf);
            try
            {
                ConnectionsRowViewModel one = IncomingRow(view, " .md");
                ConnectionsRowViewModel two = IncomingRow(view, "  .md");
                ConnectionsRowViewModel three = IncomingRow(view, "   .md");
                foreach (ConnectionsRowViewModel row in new[] { one, two, three })
                {
                    Assert.True(SpeechKey.IsSilent(row.Name), $"premise: terse names the row by its blank stem; got '{row.Name}'.");
                    Assert.True(SpeechKey.IsSilent(row.Status), $"premise: a plain note carries no badge; got '{row.Status}'.");
                }
                Assert.Equal(SpeechKey.Of(StandardCopy(one)), SpeechKey.Of(StandardCopy(two)));
                Assert.NotEqual(SpeechKey.Of(StandardCopy(one)), SpeechKey.Of(StandardCopy(three)));

                Assert.Equal(three.ToString(), SettledName(view, three));
                foreach (ConnectionsRowViewModel namesake in new[] { one, two })
                {
                    string early = namesake.ToString();
                    int place = view.RootsForTests[0].Children.IndexOf(namesake) + 1;
                    Assert.Equal($"{early}, item {place}", SettledName(view, namesake));
                }
                string[] settled = [SettledName(view, one), SettledName(view, two), SettledName(view, three)];
                Assert.Equal(3, settled.Select(SpeechKey.Of).Distinct().Count());
            }
            finally
            {
                window.Close();
            }
        });
    }

}
