// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using uniffi.slate_uniffi;

namespace SlateWindows.Tests;

/// <summary>
/// W7-7 PR 2 (#1245, contract R-2, owner decision OD-2): keyboard
/// selection in the Files tree keeps opening the note but never takes
/// focus out of the tree; Enter and Ctrl+Enter are the explicit opens
/// that move it, and Space toggles the row's batch check box. The open
/// facts run the REAL wiring — sidebar event → vault lifecycle →
/// workspace open → the one editor-focus funnel — over a real session,
/// because the defect was a flag that one joint of that chain never
/// carried. The key fact runs the shipped tree and its handler.
/// </summary>
public sealed class SidebarTreeKeysTests : IDisposable
{
    /// <summary>Plan 47 CB-46, 46-51b (#2190): what a structural chord says
    /// while the chords say wait.</summary>
    private const string BusySentence = "Wait for the current file operation to finish.";

    /// <summary>The members the hold facts read by name.</summary>
    private const BindingFlags ByName = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    private readonly List<string> _roots = [];
    private readonly object _announceGate = new();
    private readonly List<A11yEvent> _announced = [];

    public void Dispose()
    {
        foreach (string root in _roots)
        {
            DeleteQuietly(root);
        }
    }

    /// <summary>
    /// R-2: a selection-driven open shows the note and asks for no focus
    /// on every arm of the workspace open — a fresh tab in an empty pane,
    /// the in-place replacement of the current tab, an existing tab
    /// re-activated, and a folder's note — while the selection is still
    /// spoken.
    /// </summary>
    [Fact]
    public async Task SelectedNode_OpensWithoutRequestingEditorFocus()
    {
        string root = NewVault("select-no-focus");
        using VaultLifecycleViewModel lifecycle = NewLifecycle(root);
        await lifecycle.OpenVaultAsync(root);
        WorkspaceViewModel workspace = Assert.IsType<WorkspaceViewModel>(lifecycle.Workspace);
        FilesSidebarViewModel sidebar = Assert.IsType<FilesSidebarViewModel>(lifecycle.FileSidebar);
        await SettleSidebarAsync(lifecycle);
        var focusRequests = new List<string>();
        workspace.EditorPaneFocusRequested += (_, group) => focusRequests.Add(group.ActiveTab?.Path ?? "<no tab>");

        // An empty pane takes its first tab.
        Assert.Null(workspace.ActiveGroup.ActiveTab);
        sidebar.SelectedNode = Node(sidebar, "alpha.md");
        Assert.Equal("alpha.md", workspace.ActiveGroup.ActiveTab?.Path);

        // The current tab is replaced in place.
        sidebar.SelectedNode = Node(sidebar, "beta.md");
        Assert.Equal("beta.md", workspace.ActiveGroup.ActiveTab?.Path);
        Assert.Single(workspace.ActiveGroup.Tabs);

        // A folder with a note shows the note.
        sidebar.SelectedNode = Node(sidebar, "Folder");
        Assert.Equal("Folder/Folder.md", workspace.ActiveGroup.ActiveTab?.Path);
        Assert.Empty(focusRequests);

        // An existing tab is re-activated. Alpha gets a second tab and the
        // first tab is re-activated through explicit opens, which do ask;
        // the selection then re-activates alpha's tab without asking.
        workspace.OpenPath("alpha.md", WorkspaceOpenTarget.NewTab);
        workspace.OpenPath("Folder/Folder.md");
        Assert.Equal(new[] { "alpha.md", "Folder/Folder.md" }, focusRequests);
        focusRequests.Clear();
        sidebar.SelectedNode = Node(sidebar, "alpha.md");
        Assert.Equal("alpha.md", workspace.ActiveGroup.ActiveTab?.Path);
        Assert.Equal(2, workspace.ActiveGroup.Tabs.Count);
        Assert.Empty(focusRequests);

        // The selection announcement stays.
        Assert.Contains(new A11yEvent.RowSelected("alpha.md"), Announced());
        Assert.Contains(new A11yEvent.RowSelected("beta.md"), Announced());
    }

    /// <summary>
    /// R-2 (codex PR 2 round 2): a selection-driven open is heard as the
    /// row's selection, then the Outline panel's once-per-file count of the
    /// note it now shows (mac's announcedFilePath rule — true whatever has
    /// focus). Focus stayed on the row, so no tab took it: neither the first
    /// tab of an empty pane nor an open, inactive tab the selection
    /// re-activates speaks a tab-focus line.
    /// </summary>
    [Fact]
    public async Task SelectionOpens_SpeakNoTabFocus()
    {
        string root = NewVault("select-speech");
        using VaultLifecycleViewModel lifecycle = NewLifecycle(root);
        await lifecycle.OpenVaultAsync(root);
        WorkspaceViewModel workspace = Assert.IsType<WorkspaceViewModel>(lifecycle.Workspace);
        FilesSidebarViewModel sidebar = Assert.IsType<FilesSidebarViewModel>(lifecycle.FileSidebar);
        await SettleSidebarAsync(lifecycle);

        Assert.Null(workspace.ActiveGroup.ActiveTab);
        int before = Announced().Count;
        sidebar.SelectedNode = Node(sidebar, "alpha.md");
        Assert.Equal("alpha.md", workspace.ActiveGroup.ActiveTab?.Path);
        Assert.Equal(
            [new A11yEvent.RowSelected("alpha.md"), new A11yEvent.OutlineCount(1)],
            Announced().Skip(before));

        // beta opens explicitly in a second tab; a folder without a note
        // moves the selection off alpha and opens nothing.
        workspace.OpenPath("beta.md", WorkspaceOpenTarget.NewTab);
        sidebar.SelectedNode = Node(sidebar, "Docs");
        Assert.Equal("beta.md", workspace.ActiveGroup.ActiveTab?.Path);
        before = Announced().Count;
        sidebar.SelectedNode = Node(sidebar, "alpha.md");
        Assert.Equal("alpha.md", workspace.ActiveGroup.ActiveTab?.Path);
        Assert.Equal(2, workspace.ActiveGroup.Tabs.Count);
        Assert.Equal(
            [new A11yEvent.RowSelected("alpha.md"), new A11yEvent.OutlineCount(1)],
            Announced().Skip(before));
    }

    /// <summary>
    /// R-2 (codex PR 2 round 2): a selection never raises the modal
    /// dirty-navigation gate. With the current note dirty, an arrow in
    /// Files shows the destination in another tab of the group — no
    /// dialog, no editor focus, the edits untouched — and the next arrow
    /// replaces that clean tab in place. An explicit open still asks.
    /// </summary>
    [Fact]
    public async Task SelectionBesideADirtyNote_OpensAnotherTabWithoutTheGate()
    {
        string root = NewVault("select-dirty");
        var gate = new List<string>();
        using VaultLifecycleViewModel lifecycle = NewLifecycle(
            root,
            confirmDirtyNavigation: (tab, _) =>
            {
                gate.Add(tab.Path);
                return WorkspaceDirtyNavigationDecision.Cancel;
            });
        await lifecycle.OpenVaultAsync(root);
        WorkspaceViewModel workspace = Assert.IsType<WorkspaceViewModel>(lifecycle.Workspace);
        FilesSidebarViewModel sidebar = Assert.IsType<FilesSidebarViewModel>(lifecycle.FileSidebar);
        await SettleSidebarAsync(lifecycle);
        workspace.OpenPath("alpha.md");
        WorkspaceTabViewModel dirty = Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab);
        const string edited = "# Alpha\n\nEdited, unsaved.\n";
        dirty.Text = edited;
        Assert.True(dirty.IsDirty);
        var focusRequests = new List<string>();
        workspace.EditorPaneFocusRequested += (_, group) => focusRequests.Add(group.ActiveTab?.Path ?? "<no tab>");
        int before = Announced().Count;

        sidebar.SelectedNode = Node(sidebar, "beta.md");

        Assert.Empty(gate);
        Assert.Empty(focusRequests);
        Assert.Equal("beta.md", workspace.ActiveGroup.ActiveTab?.Path);
        Assert.Equal(new[] { "alpha.md", "beta.md" }, workspace.ActiveGroup.Tabs.Select(tab => tab.Path));
        Assert.True(dirty.IsDirty);
        Assert.Equal(edited, dirty.Text);
        Assert.Equal(
            [new A11yEvent.RowSelected("beta.md"), new A11yEvent.OutlineCount(1)],
            Announced().Skip(before));

        sidebar.SelectedNode = Node(sidebar, "Folder");
        Assert.Equal(new[] { "alpha.md", "Folder/Folder.md" }, workspace.ActiveGroup.Tabs.Select(tab => tab.Path));
        Assert.Empty(gate);
        Assert.Equal(edited, dirty.Text);

        // An explicit open from the dirty note still asks (and Cancel keeps it).
        workspace.ActiveGroup.ActiveTab = dirty;
        Assert.True(sidebar.OpenNode(Node(sidebar, "beta.md"), WorkspaceOpenTarget.CurrentTab));
        Assert.Equal(new[] { "alpha.md" }, gate);
        Assert.Same(dirty, workspace.ActiveGroup.ActiveTab);
        Assert.Equal(edited, dirty.Text);
    }

    /// <summary>
    /// R-2 transient tab (codex PR 2 round 4), the whole sequence: arrow onto
    /// A, Ctrl+Enter, back to Files, arrow onto B. Ctrl+Enter gives A a tab
    /// of its own — the transient tab that showed it, kept — so B lands in a
    /// new transient tab: A intact and permanent, the tab count one higher.
    /// </summary>
    [Fact]
    public async Task ArrowCtrlEnterArrow_KeepsTheNoteInItsOwnTab()
    {
        (VaultLifecycleViewModel lifecycle, WorkspaceViewModel workspace, FilesSidebarViewModel sidebar) =
            await OpenAsync("transient-ctrl-enter");
        using VaultLifecycleViewModel owned = lifecycle;

        sidebar.SelectedNode = Node(sidebar, "alpha.md");
        WorkspaceTabViewModel alpha = Assert.Single(workspace.ActiveGroup.Tabs);
        Assert.True(alpha.IsTransient);
        int before = workspace.ActiveGroup.Tabs.Count;

        Assert.True(sidebar.OpenNode(Node(sidebar, "alpha.md"), WorkspaceOpenTarget.NewTab));
        Assert.Same(alpha, Assert.Single(workspace.ActiveGroup.Tabs));

        sidebar.SelectedNode = Node(sidebar, "beta.md");

        Assert.Equal(before + 1, workspace.ActiveGroup.Tabs.Count);
        Assert.Equal(new[] { "alpha.md", "beta.md" }, workspace.ActiveGroup.Tabs.Select(tab => tab.Path));
        Assert.Same(alpha, workspace.ActiveGroup.Tabs[0]);
        Assert.Equal("alpha.md", alpha.Path);
        Assert.False(alpha.IsTransient);
        Assert.True(workspace.ActiveGroup.Tabs[1].IsTransient);
        Assert.Equal("beta.md", workspace.ActiveGroup.ActiveTab?.Path);
    }

    /// <summary>
    /// R-2 transient tab: arrow onto A, Enter (focus into the note — the tab
    /// stays transient), back to Files, arrow onto B. A was transient and
    /// clean, so B takes its tab in place: one tab, showing B.
    /// </summary>
    [Fact]
    public async Task ArrowEnterArrow_ReplacesTheCleanTransientTab()
    {
        (VaultLifecycleViewModel lifecycle, WorkspaceViewModel workspace, FilesSidebarViewModel sidebar) =
            await OpenAsync("transient-enter");
        using VaultLifecycleViewModel owned = lifecycle;
        var focusRequests = new List<string>();
        workspace.EditorPaneFocusRequested += (_, group) => focusRequests.Add(group.ActiveTab?.Path ?? "<no tab>");

        sidebar.SelectedNode = Node(sidebar, "alpha.md");
        WorkspaceTabViewModel transient = Assert.Single(workspace.ActiveGroup.Tabs);
        Assert.True(sidebar.OpenNode(Node(sidebar, "alpha.md"), WorkspaceOpenTarget.CurrentTab));
        Assert.Equal(new[] { "alpha.md" }, focusRequests);
        Assert.True(transient.IsTransient);

        sidebar.SelectedNode = Node(sidebar, "beta.md");

        Assert.Same(transient, Assert.Single(workspace.ActiveGroup.Tabs));
        Assert.Equal("beta.md", transient.Path);
        Assert.True(transient.IsTransient);
    }

    /// <summary>
    /// R-2 transient tab: arrow onto A, type in A, back to Files, arrow onto
    /// B. An edited note is never replaced: A keeps its tab and its edits,
    /// no longer transient, and B shows in a new transient tab.
    /// </summary>
    [Fact]
    public async Task ArrowEditArrow_KeepsTheEditedNote()
    {
        (VaultLifecycleViewModel lifecycle, WorkspaceViewModel workspace, FilesSidebarViewModel sidebar) =
            await OpenAsync("transient-edit");
        using VaultLifecycleViewModel owned = lifecycle;

        sidebar.SelectedNode = Node(sidebar, "alpha.md");
        WorkspaceTabViewModel alpha = Assert.Single(workspace.ActiveGroup.Tabs);
        const string edited = "# Alpha\n\nTyped into the transient tab.\n";
        alpha.Text = edited;
        Assert.True(alpha.IsDirty);

        sidebar.SelectedNode = Node(sidebar, "beta.md");

        Assert.Equal(new[] { "alpha.md", "beta.md" }, workspace.ActiveGroup.Tabs.Select(tab => tab.Path));
        Assert.Same(alpha, workspace.ActiveGroup.Tabs[0]);
        Assert.True(alpha.IsDirty);
        Assert.Equal(edited, alpha.Text);
        Assert.False(alpha.IsTransient);
        Assert.True(workspace.ActiveGroup.Tabs[1].IsTransient);
    }

    /// <summary>
    /// R-2 transient tab: a tab opened explicitly survives arrowing — the
    /// selection shows its notes beside it, in the transient tab, and the
    /// next arrow replaces only that.
    /// </summary>
    [Fact]
    public async Task AnExplicitlyOpenedTabSurvivesArrowing()
    {
        (VaultLifecycleViewModel lifecycle, WorkspaceViewModel workspace, FilesSidebarViewModel sidebar) =
            await OpenAsync("transient-explicit");
        using VaultLifecycleViewModel owned = lifecycle;
        workspace.OpenPath("Docs/readme.md");
        WorkspaceTabViewModel explicitTab = Assert.Single(workspace.ActiveGroup.Tabs);
        Assert.False(explicitTab.IsTransient);
        Assert.False(explicitTab.IsDirty);

        sidebar.SelectedNode = Node(sidebar, "alpha.md");
        Assert.Equal(new[] { "Docs/readme.md", "alpha.md" }, workspace.ActiveGroup.Tabs.Select(tab => tab.Path));
        Assert.True(workspace.ActiveGroup.Tabs[1].IsTransient);

        sidebar.SelectedNode = Node(sidebar, "beta.md");
        Assert.Equal(new[] { "Docs/readme.md", "beta.md" }, workspace.ActiveGroup.Tabs.Select(tab => tab.Path));
        Assert.Same(explicitTab, workspace.ActiveGroup.Tabs[0]);
    }

    /// <summary>
    /// R-2 transient tab (spec review rounds 21–22): the flag clears for good
    /// on the tab's FIRST dirty transition. Arrow onto A, edit it, save it —
    /// clean again — then arrow onto B: A is kept, permanent, and B shows in
    /// a new transient tab. Driven through the workspace's own selection
    /// route (<c>OpenPath(fromSelection: true)</c>, what a Files selection
    /// calls), where a save runs without the vault lifecycle's refresh.
    /// </summary>
    [Fact]
    public void ArrowEditSaveArrow_KeepsTheSavedNote()
    {
        (VaultSession session, WorkspaceViewModel workspace) = NewWorkspace("transient-save");
        using VaultSession ownedSession = session;
        using WorkspaceViewModel ownedWorkspace = workspace;

        workspace.OpenPath("alpha.md", fromSelection: true);
        WorkspaceTabViewModel alpha = Assert.Single(workspace.ActiveGroup.Tabs);
        Assert.True(alpha.IsTransient);
        alpha.EditorDocument!.Insert(alpha.EditorDocument.TextLength, "Edited, then saved.\n");
        Assert.True(alpha.IsDirty);
        Assert.True(alpha.Save());
        Assert.False(alpha.IsDirty);

        workspace.OpenPath("beta.md", fromSelection: true);

        Assert.Equal(new[] { "alpha.md", "beta.md" }, workspace.ActiveGroup.Tabs.Select(tab => tab.Path));
        Assert.Same(alpha, workspace.ActiveGroup.Tabs[0]);
        Assert.False(alpha.IsTransient);
        Assert.True(workspace.ActiveGroup.Tabs[1].IsTransient);
    }

    /// <summary>
    /// R-2 transient tab (spec review round 22): promotion happens at the
    /// first dirty transition, period. Arrow onto A, type into it, undo back
    /// to clean, arrow onto B: A is kept, permanent — the undo does not
    /// make it transient again — and B shows in a new transient tab.
    /// </summary>
    [Fact]
    public void ArrowEditUndoArrow_KeepsTheNote()
    {
        (VaultSession session, WorkspaceViewModel workspace) = NewWorkspace("transient-undo");
        using VaultSession ownedSession = session;
        using WorkspaceViewModel ownedWorkspace = workspace;

        workspace.OpenPath("alpha.md", fromSelection: true);
        WorkspaceTabViewModel alpha = Assert.Single(workspace.ActiveGroup.Tabs);
        Assert.True(alpha.IsTransient);
        alpha.EditorDocument!.Insert(alpha.EditorDocument.TextLength, "typed");
        Assert.True(alpha.IsDirty);
        Assert.True(alpha.EditorDocument.UndoStack.CanUndo);
        alpha.EditorDocument.UndoStack.Undo();
        Assert.False(alpha.IsDirty);

        workspace.OpenPath("beta.md", fromSelection: true);

        Assert.Equal(new[] { "alpha.md", "beta.md" }, workspace.ActiveGroup.Tabs.Select(tab => tab.Path));
        Assert.Same(alpha, workspace.ActiveGroup.Tabs[0]);
        Assert.False(alpha.IsTransient);
        Assert.True(workspace.ActiveGroup.Tabs[1].IsTransient);
    }

    /// <summary>
    /// R-2 transient tab: an explicit open into the current tab makes it
    /// the note's own tab. Arrow onto A — the transient tab shows it — then
    /// open C explicitly in the current tab, which takes C in place, then
    /// arrow onto B: C's tab is kept, permanent, and B shows in a new
    /// transient tab.
    /// </summary>
    [Fact]
    public void AnExplicitOpenIntoTheTransientTab_KeepsIt()
    {
        (VaultSession session, WorkspaceViewModel workspace) = NewWorkspace("transient-replace");
        using VaultSession ownedSession = session;
        using WorkspaceViewModel ownedWorkspace = workspace;

        workspace.OpenPath("alpha.md", fromSelection: true);
        WorkspaceTabViewModel tab = Assert.Single(workspace.ActiveGroup.Tabs);
        Assert.True(tab.IsTransient);

        workspace.OpenPath("Docs/readme.md");
        Assert.Same(tab, Assert.Single(workspace.ActiveGroup.Tabs));
        Assert.Equal("Docs/readme.md", tab.Path);
        Assert.False(tab.IsTransient);

        workspace.OpenPath("beta.md", fromSelection: true);

        Assert.Equal(new[] { "Docs/readme.md", "beta.md" }, workspace.ActiveGroup.Tabs.Select(open => open.Path));
        Assert.Same(tab, workspace.ActiveGroup.Tabs[0]);
        Assert.True(workspace.ActiveGroup.Tabs[1].IsTransient);
    }

    /// <summary>
    /// R-2 transient tab: a tab born dirty is never transient. With beta
    /// open in the left pane and alpha edited, unsaved, in a split, arrow
    /// onto alpha with the left pane active: its new tab takes on the other
    /// pane's unsaved state and is kept — the next arrow shows the readme in
    /// a new transient tab beside it, never in its place.
    /// </summary>
    [Fact]
    public void ASelectionOntoAnotherPanesUnsavedNote_IsNeverTransient()
    {
        (VaultSession session, WorkspaceViewModel workspace) = NewWorkspace("transient-born-dirty");
        using VaultSession ownedSession = session;
        using WorkspaceViewModel ownedWorkspace = workspace;
        workspace.OpenPath("beta.md");
        WorkspaceGroupViewModel left = workspace.ActiveGroup;
        workspace.OpenPath("alpha.md", WorkspaceOpenTarget.SplitRight);
        Assert.NotSame(left, workspace.ActiveGroup);
        WorkspaceTabViewModel edited = Assert.Single(workspace.ActiveGroup.Tabs);
        edited.EditorDocument!.Insert(edited.EditorDocument.TextLength, "Unsaved in the right pane.\n");
        Assert.True(edited.IsDirty);
        workspace.SelectGroupFromKeyboardFocus(left);
        Assert.Same(left, workspace.ActiveGroup);

        workspace.OpenPath("alpha.md", fromSelection: true);
        WorkspaceTabViewModel mirror = Assert.IsType<WorkspaceTabViewModel>(left.ActiveTab);
        Assert.Equal("alpha.md", mirror.Path);
        Assert.NotSame(edited, mirror);
        Assert.True(mirror.IsDirty);
        Assert.False(mirror.IsTransient);

        workspace.OpenPath("Docs/readme.md", fromSelection: true);

        Assert.Equal(new[] { "beta.md", "alpha.md", "Docs/readme.md" }, left.Tabs.Select(open => open.Path));
        Assert.Same(mirror, left.Tabs[1]);
        Assert.True(left.Tabs[2].IsTransient);
    }

    private (VaultSession Session, WorkspaceViewModel Workspace) NewWorkspace(string label)
    {
        string root = NewVault(label);
        VaultSession session = VaultSession.OpenFilesystem(root);
        using (var cancel = new CancelToken())
        {
            session.ScanInitial(cancel);
        }

        return (session, new WorkspaceViewModel(
            session,
            root,
            () => [],
            Record,
            startInteractionBackgroundWork: false));
    }

    /// <summary>
    /// R-2 transient tab (spec review round 21): with A in a tab of its own
    /// and B in the transient tab, selecting A activates A's tab — B stays
    /// where it is, still transient, and A still has exactly one tab.
    /// </summary>
    [Fact]
    public async Task SelectingAPermanentNote_ActivatesItsTab()
    {
        (VaultLifecycleViewModel lifecycle, WorkspaceViewModel workspace, FilesSidebarViewModel sidebar) =
            await OpenAsync("transient-reselect");
        using VaultLifecycleViewModel owned = lifecycle;
        sidebar.SelectedNode = Node(sidebar, "alpha.md");
        Assert.True(sidebar.OpenNode(Node(sidebar, "alpha.md"), WorkspaceOpenTarget.NewTab));
        sidebar.SelectedNode = Node(sidebar, "beta.md");
        WorkspaceTabViewModel alpha = workspace.ActiveGroup.Tabs[0];
        WorkspaceTabViewModel beta = workspace.ActiveGroup.Tabs[1];
        Assert.True(beta.IsTransient);

        sidebar.SelectedNode = Node(sidebar, "alpha.md");

        Assert.Same(alpha, workspace.ActiveGroup.ActiveTab);
        Assert.Equal(new[] { "alpha.md", "beta.md" }, workspace.ActiveGroup.Tabs.Select(tab => tab.Path));
        Assert.Same(beta, workspace.ActiveGroup.Tabs[1]);
        Assert.True(beta.IsTransient);
        Assert.Single(workspace.ActiveGroup.Tabs, tab => tab.Path == "alpha.md");
    }

    /// <summary>
    /// R-2 transient tab (spec §3.2 item 2, codex PR 2 round 6): a
    /// selection prefers a PERMANENT tab showing its note. Arrow onto A —
    /// the transient tab — then Duplicate Tab, a permanent A beside it,
    /// then select A again from Files: the permanent duplicate is the
    /// active tab, the transient A is still there and still transient, and
    /// no tab was added. With the transient tab made active by hand,
    /// selecting A again moves to the permanent tab just the same.
    /// </summary>
    [Fact]
    public async Task SelectingANoteWithAPermanentDuplicate_ActivatesThePermanentTab()
    {
        (VaultLifecycleViewModel lifecycle, WorkspaceViewModel workspace, FilesSidebarViewModel sidebar) =
            await OpenAsync("transient-duplicate");
        using VaultLifecycleViewModel owned = lifecycle;
        sidebar.SelectedNode = Node(sidebar, "alpha.md");
        WorkspaceTabViewModel transient = Assert.Single(workspace.ActiveGroup.Tabs);
        Assert.True(transient.IsTransient);

        workspace.DuplicateTabCommand.Execute(null);
        Assert.Equal(2, workspace.ActiveGroup.Tabs.Count);
        WorkspaceTabViewModel permanent = workspace.ActiveGroup.Tabs[1];
        Assert.NotSame(transient, permanent);
        Assert.Equal("alpha.md", permanent.Path);
        Assert.False(permanent.IsTransient);

        // Docs, a folder without a note, moves the selection off alpha and
        // opens nothing, so the next selection of alpha is a new one.
        sidebar.SelectedNode = Node(sidebar, "Docs");
        sidebar.SelectedNode = Node(sidebar, "alpha.md");
        AssertThePermanentTabIsActive();

        workspace.ActiveGroup.ActiveTab = transient;
        sidebar.SelectedNode = Node(sidebar, "Docs");
        sidebar.SelectedNode = Node(sidebar, "alpha.md");
        AssertThePermanentTabIsActive();

        void AssertThePermanentTabIsActive()
        {
            Assert.Same(permanent, workspace.ActiveGroup.ActiveTab);
            Assert.Equal(new[] { transient, permanent }, workspace.ActiveGroup.Tabs);
            Assert.True(transient.IsTransient);
            Assert.Equal("alpha.md", transient.Path);
        }
    }

    /// <summary>
    /// R-2 transient tab (spec §3.2; codex PR 2 round 7), the whole
    /// sequence: arrow onto A — the transient tab — then Duplicate Tab,
    /// [transient A, permanent A], then Ctrl+Enter on A in Files. The
    /// permanent A is the tab shown and focused; the transient still shows
    /// A and is still transient, and no tab was added (Ctrl+Enter used to
    /// find the transient twin first and promote it, losing the preview
    /// slot, so the next arrow added a third tab). The duplicate was
    /// already active, so nothing is said; with the transient twin made
    /// active by hand, Ctrl+Enter — and Enter — each move to the permanent
    /// A with exactly one tab-focus line. The next arrow, onto B, shows B
    /// in the transient tab: still two tabs.
    /// </summary>
    [Fact]
    public async Task CtrlEnterBesideAPermanentTwin_KeepsThePreviewSlot()
    {
        (VaultLifecycleViewModel lifecycle, WorkspaceViewModel workspace, FilesSidebarViewModel sidebar) =
            await OpenAsync("transient-twin-ctrl-enter");
        using VaultLifecycleViewModel owned = lifecycle;
        var focusRequests = new List<string>();
        workspace.EditorPaneFocusRequested += (_, group) => focusRequests.Add(group.ActiveTab?.Path ?? "<no tab>");
        sidebar.SelectedNode = Node(sidebar, "alpha.md");
        WorkspaceTabViewModel transient = Assert.Single(workspace.ActiveGroup.Tabs);
        Assert.True(transient.IsTransient);
        workspace.DuplicateTabCommand.Execute(null);
        WorkspaceTabViewModel permanent = workspace.ActiveGroup.Tabs[1];
        Assert.False(permanent.IsTransient);
        Assert.Same(permanent, workspace.ActiveGroup.ActiveTab);

        // Ctrl+Enter on A, the duplicate active.
        int before = Announced().Count;
        focusRequests.Clear();
        Assert.True(sidebar.OpenNode(Node(sidebar, "alpha.md"), WorkspaceOpenTarget.NewTab));
        AssertTheTwinsAreIntact();
        Assert.Empty(Announced().Skip(before));
        Assert.Equal(new[] { "alpha.md" }, focusRequests);

        // Ctrl+Enter, then Enter, with the transient twin active.
        foreach (WorkspaceOpenTarget target in new[] { WorkspaceOpenTarget.NewTab, WorkspaceOpenTarget.CurrentTab })
        {
            workspace.ActiveGroup.ActiveTab = transient;
            before = Announced().Count;
            focusRequests.Clear();
            Assert.True(sidebar.OpenNode(Node(sidebar, "alpha.md"), target));
            AssertTheTwinsAreIntact();
            // The twin named as the tab strip names it among two tabs of one
            // file (codex PR 3 round 8, OD-9): "alpha, alpha.md, tab 2".
            Assert.Equal("alpha, alpha.md, tab 2", workspace.ActiveGroup.SpokenNameOf(permanent));
            Assert.Equal(
                new A11yEvent.TabFocused(string.Empty, workspace.ActiveGroup.SpokenNameOf(permanent), 2u, 2u),
                Assert.Single(Announced().Skip(before)));
            Assert.Equal(new[] { "alpha.md" }, focusRequests);
        }

        // The next arrow shows B in the transient tab: still two tabs.
        sidebar.SelectedNode = Node(sidebar, "beta.md");
        Assert.Equal(new[] { transient, permanent }, workspace.ActiveGroup.Tabs);
        Assert.Same(transient, workspace.ActiveGroup.ActiveTab);
        Assert.Equal("beta.md", transient.Path);
        Assert.True(transient.IsTransient);
        Assert.Equal("alpha.md", permanent.Path);

        void AssertTheTwinsAreIntact()
        {
            Assert.Same(permanent, workspace.ActiveGroup.ActiveTab);
            Assert.Equal(new[] { transient, permanent }, workspace.ActiveGroup.Tabs);
            Assert.True(transient.IsTransient);
            Assert.Equal("alpha.md", transient.Path);
            Assert.False(permanent.IsTransient);
        }
    }

    private async Task<(VaultLifecycleViewModel Lifecycle, WorkspaceViewModel Workspace, FilesSidebarViewModel Sidebar)>
        OpenAsync(string label)
    {
        string root = NewVault(label);
        VaultLifecycleViewModel lifecycle = NewLifecycle(root);
        await lifecycle.OpenVaultAsync(root);
        await SettleSidebarAsync(lifecycle);
        return (lifecycle,
            Assert.IsType<WorkspaceViewModel>(lifecycle.Workspace),
            Assert.IsType<FilesSidebarViewModel>(lifecycle.FileSidebar));
    }

    /// <summary>
    /// R-2: the explicit opens move focus — Enter's verb on the row the
    /// reader is on (the Open button's command), Ctrl+Enter's new tab, a
    /// folder's note — and a row with nothing to open asks for nothing,
    /// so its key falls through.
    /// </summary>
    [Fact]
    public async Task OpenSelected_RequestsEditorFocus()
    {
        string root = NewVault("open-focus");
        using VaultLifecycleViewModel lifecycle = NewLifecycle(root);
        await lifecycle.OpenVaultAsync(root);
        WorkspaceViewModel workspace = Assert.IsType<WorkspaceViewModel>(lifecycle.Workspace);
        FilesSidebarViewModel sidebar = Assert.IsType<FilesSidebarViewModel>(lifecycle.FileSidebar);
        await SettleSidebarAsync(lifecycle);
        var focusRequests = new List<string>();
        workspace.EditorPaneFocusRequested += (_, group) => focusRequests.Add(group.ActiveTab?.Path ?? "<no tab>");

        sidebar.SelectedNode = Node(sidebar, "alpha.md");
        Assert.Empty(focusRequests);
        sidebar.OpenCurrentCommand.Execute(null);
        Assert.Equal(new[] { "alpha.md" }, focusRequests);

        Assert.True(sidebar.OpenNode(Node(sidebar, "beta.md"), WorkspaceOpenTarget.NewTab));
        Assert.Equal(2, workspace.ActiveGroup.Tabs.Count);
        Assert.Equal(new[] { "alpha.md", "beta.md" }, focusRequests);

        Assert.True(sidebar.OpenNode(Node(sidebar, "Folder"), WorkspaceOpenTarget.CurrentTab));
        Assert.Equal("Folder/Folder.md", workspace.ActiveGroup.ActiveTab?.Path);
        Assert.Equal(new[] { "alpha.md", "beta.md", "Folder/Folder.md" }, focusRequests);

        Assert.False(sidebar.OpenNode(Node(sidebar, "Docs"), WorkspaceOpenTarget.CurrentTab));
        Assert.False(sidebar.OpenNode(FileTreeNodeViewModel.Loading(), WorkspaceOpenTarget.CurrentTab));
        Assert.False(sidebar.OpenNode(null, WorkspaceOpenTarget.NewTab));
        Assert.Equal(3, focusRequests.Count);
    }

    /// <summary>
    /// R-2/OD-2 through the shipped tree: its batch check box is out of
    /// the arrow order; Space on the focused row toggles the row's batch
    /// state, which the row reports as its ItemStatus, and focus stays on
    /// the row; Enter on the same row is the explicit open. Focusing the
    /// row (the arrow keys' selection) sent an open that withholds focus.
    /// </summary>
    [Fact]
    public void Space_TogglesBatchSelectionOnTheFocusedRow() => RunSta(() =>
    {
        using var host = new TreeHost(NewVault("space-toggle"));
        host.Initialize();
        FileTreeNodeViewModel alpha = Node(host.Sidebar, "alpha.md");
        TreeViewItem row = host.FocusRow(alpha);
        Assert.Equal(("alpha.md", WorkspaceOpenTarget.CurrentTab, false), Assert.Single(host.Requests));

        CheckBox box = Assert.Single(Descendants<CheckBox>(row));
        Assert.False(box.Focusable);
        Assert.False(box.IsTabStop);
        Assert.Equal(string.Empty, AutomationProperties.GetItemStatus(row));

        Assert.True(host.Press(row, Key.Space));
        Assert.True(alpha.IsBatchSelected);
        Assert.True(box.IsChecked);
        Assert.Equal("Checked for batch actions", AutomationProperties.GetItemStatus(row));
        Assert.Equal(new A11yEvent.ItemsSelected(1), host.LastAnnouncement);
        Assert.Same(row, Keyboard.FocusedElement);

        Assert.True(host.Press(row, Key.Space));
        Assert.False(alpha.IsBatchSelected);
        Assert.Equal(string.Empty, AutomationProperties.GetItemStatus(row));
        Assert.IsType<A11yEvent.NoItemsSelected>(host.LastAnnouncement);
        Assert.Same(row, Keyboard.FocusedElement);

        Assert.True(host.Press(row, Key.Enter));
        Assert.Equal(("alpha.md", WorkspaceOpenTarget.CurrentTab, true), host.Requests[^1]);
        Assert.Equal(2, host.Requests.Count);
        Assert.Equal(NavigationHelpText(), AutomationProperties.GetHelpText(host.Tree));
    });

    /// <summary>
    /// R-2 (spec 3.2 item 2, codex PR 2 round 3): Space on a focused tree
    /// row that has no check box — a group header of the date-grouped
    /// tree, the "Loading…" placeholder a level shows while it loads — is
    /// a consumed no-op, through the shipped key route: the key is handled
    /// and nothing moves — the row's batch state and ItemStatus, the
    /// selection, the expansion, the scroll offset — and nothing is said.
    /// </summary>
    [Fact]
    public void Space_IsAConsumedNoOpOnARowWithoutACheckBox() => RunSta(() =>
    {
        using var host = new TreeHost(NewVault("space-no-box"));
        host.Initialize();
        host.Sidebar.GroupByDate = true;
        PumpedDispatcher.PumpUntilDrained(host.Sidebar.TreeRefreshCompletion);
        FileTreeNodeViewModel group = Assert.IsType<FileTreeNodeViewModel>(
            host.Sidebar.RootNodes.FirstOrDefault(node => node.IsGroupHeader));
        FileTreeNodeViewModel placeholder = FileTreeNodeViewModel.Loading();
        host.Sidebar.RootNodes.Add(placeholder);

        foreach (FileTreeNodeViewModel node in new[] { group, placeholder })
        {
            TreeViewItem row = host.FocusRow(node);
            var before = RowState(host, node, row);
            int announced = host.AnnouncementCount;
            int requests = host.Requests.Count;

            Assert.True(host.Press(row, Key.Space), $"Space on '{node.DisplayName}' went unhandled.");

            Assert.Equal(before, RowState(host, node, row));
            Assert.Equal(announced, host.AnnouncementCount);
            Assert.Equal(requests, host.Requests.Count);
            Assert.Same(row, Keyboard.FocusedElement);
        }
    });

    private static (bool Batch, string ItemStatus, bool Selected, bool Expanded, FileTreeNodeViewModel? SelectedNode, int Checked, double Offset)
        RowState(TreeHost host, FileTreeNodeViewModel node, TreeViewItem row) =>
        (node.IsBatchSelected,
            AutomationProperties.GetItemStatus(row),
            row.IsSelected,
            row.IsExpanded,
            host.Sidebar.SelectedNode,
            host.Sidebar.BatchSelectionCount,
            host.ScrollOffset);

    /// <summary>
    /// R-2 on every Files surface: Enter on a focused row of the tree, the
    /// dual pane and the filter results is the explicit open, asking for
    /// focus, and Space is a tree gesture only — a list row does not take
    /// it. (Ctrl+Enter's real modifier state is driven by the FlaUI
    /// journey on the same three surfaces.)
    /// </summary>
    [Fact]
    public void Enter_OpensTheFocusedRowOnEveryFilesSurface() => RunSta(() =>
    {
        using var host = new TreeHost(NewVault("every-surface"));
        host.Initialize();

        TreeViewItem treeRow = host.FocusRow(Node(host.Sidebar, "alpha.md"));
        host.Requests.Clear();
        Assert.True(host.Press(treeRow, Key.Enter));
        Assert.Equal(("alpha.md", WorkspaceOpenTarget.CurrentTab, true), Assert.Single(host.Requests));

        host.Sidebar.IsDualPaneEnabled = true;
        ListBoxItem paneRow = host.FocusListRow(host.DualPane, "beta.md");
        host.Requests.Clear();
        Assert.False(host.Press(paneRow, Key.Space));
        Assert.True(host.Press(paneRow, Key.Enter));
        Assert.Equal(("beta.md", WorkspaceOpenTarget.CurrentTab, true), Assert.Single(host.Requests));

        host.Sidebar.FilterText = "alpha";
        ListBoxItem resultRow = host.FocusListRow(host.FilterResults, "alpha.md");
        host.Requests.Clear();
        Assert.False(host.Press(resultRow, Key.Space));
        Assert.True(host.Press(resultRow, Key.Enter));
        Assert.Equal(("alpha.md", WorkspaceOpenTarget.CurrentTab, true), Assert.Single(host.Requests));
    });

    /// <summary>
    /// R-2 on the lists (codex PR 2 round 5): an arrow in the dual pane and
    /// in the filter results — the key through the list's own route, not
    /// an assignment — moves the list's selection, and the shipped
    /// SelectionChanged handlers turn that into the selection-driven open:
    /// the note the arrow reached is shown without asking for focus, its
    /// selection is spoken, and after settling focus is still on the row
    /// the arrow reached. Focusing the starting row moves no selection, so
    /// nothing opens before the arrow.
    /// </summary>
    [Fact]
    public void ArrowInTheLists_ShowsTheNoteAndKeepsFocusOnTheRow() => RunSta(() =>
    {
        using var host = new TreeHost(NewVault("list-arrows"));
        host.Initialize();

        // The dual pane with no folder selected lists the vault root's
        // files: alpha.md and beta.md.
        host.Sidebar.IsDualPaneEnabled = true;
        AssertArrowShowsTheNote(host, host.DualPane, "beta.md");

        // Every note in the vault is a result.
        host.Sidebar.FilterText = "ext:md";
        AssertArrowShowsTheNote(host, host.FilterResults, "Folder/Folder.md");
    });

    /// <summary>Focus the row next to <paramref name="target"/>'s in
    /// <paramref name="list"/>, then arrow onto <paramref name="target"/>
    /// (Down from the row above it, or Up from the row below).</summary>
    private static void AssertArrowShowsTheNote(TreeHost host, ListBox list, string target)
    {
        List<FileTreeNodeViewModel> rows = [];
        Assert.True(PumpedDispatcher.PumpUntil(() =>
        {
            rows = list.Items.OfType<FileTreeNodeViewModel>().ToList();
            return rows.Count >= 2 && rows.Exists(node => node.Path == target);
        }));
        int targetIndex = rows.FindIndex(node => node.Path == target);
        int startIndex = targetIndex == 0 ? 1 : targetIndex - 1;
        FileTreeNodeViewModel reached = rows[targetIndex];
        ListBoxItem start = host.FocusListRow(list, rows[startIndex].Path);
        Assert.Null(list.SelectedItem);
        host.Requests.Clear();
        int announced = host.AnnouncementCount;

        Assert.True(
            host.PressThrough(start, startIndex < targetIndex ? Key.Down : Key.Up),
            $"The arrow in {AutomationProperties.GetAutomationId(list)} went unhandled.");
        // Settle: whatever the open queued has run before focus is read.
        _ = PumpedDispatcher.PumpUntil(() => false, TimeSpan.FromMilliseconds(300));

        Assert.Same(reached, list.SelectedItem);
        Assert.Equal((target, WorkspaceOpenTarget.CurrentTab, false), Assert.Single(host.Requests));
        Assert.Equal(new A11yEvent.RowSelected(reached.DisplayName), host.LastAnnouncement);
        Assert.Equal(announced + 1, host.AnnouncementCount);
        Assert.Same(list.ItemContainerGenerator.ContainerFromItem(reached), Keyboard.FocusedElement);
    }

    /// <summary>
    /// R-2 (design review): the row arm acts on a focused ROW container,
    /// never on a text field: a text box inside a row keeps its Enter and
    /// Space.
    /// </summary>
    [Fact]
    public void TextFieldsKeepTheirKeysWithTheRowArmInstalled() => RunSta(() =>
    {
        using var host = new TreeHost(NewVault("text-fields"));
        host.Initialize();
        FileTreeNodeViewModel alpha = Node(host.Sidebar, "alpha.md");
        TreeViewItem row = host.FocusRow(alpha);
        host.Requests.Clear();

        var inRow = new TextBox();
        // The row template's own grid: the one holding the check box.
        Grid template = Assert.IsType<Grid>(Assert.Single(Descendants<CheckBox>(row)).Parent);
        template.Children.Add(inRow);
        host.Tree.UpdateLayout();
        Assert.True(inRow.Focus());
        Assert.False(host.Press(inRow, Key.Enter));
        Assert.False(host.Press(inRow, Key.Space));
        Assert.Empty(host.Requests);
        Assert.False(alpha.IsBatchSelected);
        template.Children.Remove(inRow);
    });

    /// <summary>
    /// R-2 (spec §3.2 item 2): with the row arm installed, the shipped
    /// inline rename field still cancels on Escape — the name reverts and
    /// nothing is renamed — and commits on Enter; neither asks for the
    /// editor's focus.
    /// </summary>
    [Fact]
    public void InlineRename_EnterCommitsAndEscapeCancelsWithTheArmInstalled() => RunSta(() =>
    {
        string root = NewVault("inline-rename");
        using var host = new TreeHost(root);
        host.Initialize();
        _ = host.FocusRow(Node(host.Sidebar, "alpha.md"));
        host.Requests.Clear();

        TextBox rename = host.RenameField;
        Assert.True(rename.Focus());
        rename.Text = "discarded.md";
        Assert.True(host.Press(rename, Key.Escape));
        Assert.Equal("alpha.md", host.Sidebar.MutationName);

        Assert.True(rename.Focus());
        rename.Text = "gamma.md";
        Assert.True(host.Press(rename, Key.Enter));
        Assert.True(PumpedDispatcher.PumpUntil(() => File.Exists(Path.Combine(root, "gamma.md"))));
        Assert.False(File.Exists(Path.Combine(root, "alpha.md")));
        Assert.False(File.Exists(Path.Combine(root, "discarded.md")));
        Assert.DoesNotContain(host.Requests, request => request.FocusEditor);
    });

    /// <summary>
    /// R-3 (codex PR 2 round 2): the Tags tree applies a tag when its
    /// selection CHANGES, so every filter clear releases that selection —
    /// Clear Sidebar Filter and an emptied field alike — and selecting the
    /// same tag again applies it again. A one-tag vault has no other row
    /// to move to first.
    /// </summary>
    [Fact]
    public void TagTree_ReappliesTheSameTagAfterAClear() => RunSta(() =>
    {
        string root = NewVault("tag-again");
        File.WriteAllText(Path.Combine(root, "tagged.md"), "---\ntags: [solo]\n---\n\n# Tagged\n");
        using var host = new TreeHost(root);
        host.Initialize();
        host.Sidebar.ShowTags = true;
        TreeViewItem row = host.TagRow("solo");

        row.IsSelected = true;
        Assert.Equal("#solo", host.Sidebar.FilterText);

        host.Sidebar.ClearFilterCommand.Execute(null);
        Assert.False(host.Sidebar.IsFilterActive);
        row.IsSelected = true;
        Assert.Equal("#solo", host.Sidebar.FilterText);
        Assert.True(host.Sidebar.IsFilterActive);

        host.Sidebar.FilterText = string.Empty;
        row.IsSelected = true;
        Assert.Equal("#solo", host.Sidebar.FilterText);
    });

    /// <summary>
    /// R-3 (codex PR 2 round 4; spec review round 21): Escape in the focused
    /// filter field is a promised clear route. With a whitespace tag's scope
    /// active (the field empty, the scope otherwise invisible) and with a
    /// typed filter alike: the scope and text go, the results go, the status
    /// line says "Filter cleared.", and the one thing posted is core's typed
    /// SidebarFilterCleared — no host-composed copy at all.
    /// </summary>
    [Fact]
    public void Escape_ClearsAnActiveFilter() => RunSta(() =>
    {
        using var host = new TreeHost(NewVaultWithSpacedTag("clear-escape"));
        host.Initialize();
        foreach (Action<FilesSidebarViewModel> activate in Activations())
        {
            int before = ActivateFilter(host, activate);

            Assert.True(host.FilterField.Focus());
            Assert.True(host.Press(host.FilterField, Key.Escape), "Escape in the filter field went unhandled.");
            PumpedDispatcher.PumpUntilDrained(host.Sidebar.FilterCompletion);

            AssertClearedOnce(host, before);
            Assert.Same(host.FilterField, Keyboard.FocusedElement);
        }
    });

    /// <summary>
    /// R-3 (codex PR 2 round 4; spec review round 21): the Clear filter
    /// button, invoked the way UI Automation does, clears exactly as Escape
    /// does — and, having disabled itself, hands the keys to the filter
    /// field instead of keeping them on a disabled control. It is the
    /// keys-first witness of the button's command site (#1866, CD11): the
    /// keys leave it before it goes off.
    /// </summary>
    [Fact]
    public void ClearButton_ClearsAnActiveFilterAndKeepsTheKeysInTheField() => RunSta(() =>
    {
        using var host = new TreeHost(NewVaultWithSpacedTag("clear-button"));
        host.Initialize();
        Assert.Equal("SidebarFilterClear", AutomationProperties.GetAutomationId(host.ClearButton));
        foreach (Action<FilesSidebarViewModel> activate in Activations())
        {
            int before = ActivateFilter(host, activate);
            Assert.True(host.ClearButton.IsEnabled);
            Assert.True(host.ClearButton.Focus());

            KeysFirstRecorder.AssertTheKeysLeaveFirst("Clear filter", host.ClearButton, () =>
            {
                var invoke = (System.Windows.Automation.Provider.IInvokeProvider)
                    new System.Windows.Automation.Peers.ButtonAutomationPeer(host.ClearButton)
                        .GetPattern(System.Windows.Automation.Peers.PatternInterface.Invoke);
                invoke.Invoke();
                PumpedDispatcher.Drain();
                PumpedDispatcher.PumpUntilDrained(host.Sidebar.FilterCompletion);
            });

            AssertClearedOnce(host, before);
            Assert.Same(host.FilterField, Keyboard.FocusedElement);
        }
    });

    /// <summary>
    /// R-3 (spec review round 22): the field emptied by the user — select-all
    /// (Ctrl+A's command) and Delete through the focused field's own key
    /// route — is the third clear route, witnessed like Escape and the
    /// button: with a typed query narrowing a whitespace tag's scope, and
    /// with a typed filter alone, the text and the scope reset together in
    /// one change, the results go, the status says "Filter cleared.", and
    /// the one thing posted is core's typed SidebarFilterCleared.
    /// </summary>
    [Fact]
    public void EmptyingTheField_ClearsLikeEscape() => RunSta(() =>
    {
        using var host = new TreeHost(NewVaultWithSpacedTag("clear-emptied"));
        host.Initialize();
        foreach (Action<FilesSidebarViewModel> activate in new Action<FilesSidebarViewModel>[]
        {
            sidebar =>
            {
                sidebar.ActivateTag("two words");
                sidebar.FilterText = "spaced";
            },
            sidebar => sidebar.FilterText = "alpha",
        })
        {
            int before = ActivateFilter(host, activate);
            Assert.True(host.FilterField.Focus());
            ApplicationCommands.SelectAll.Execute(null, host.FilterField);
            Assert.Equal(host.FilterField.Text.Length, host.FilterField.SelectionLength);

            Assert.True(host.PressThrough(host.FilterField, Key.Delete), "Delete in the filter field went unhandled.");
            PumpedDispatcher.PumpUntilDrained(host.Sidebar.FilterCompletion);

            AssertClearedOnce(host, before);
            Assert.Equal(string.Empty, host.FilterField.Text);
        }
    });

    private string NewVaultWithSpacedTag(string label)
    {
        string root = NewVault(label);
        File.WriteAllText(Path.Combine(root, "spaced.md"), "---\ntags: [\"two words\"]\n---\n\n# Spaced\n");
        return root;
    }

    /// <summary>A whitespace tag's out-of-band scope, then a typed filter.</summary>
    private static Action<FilesSidebarViewModel>[] Activations() =>
    [
        sidebar => sidebar.ActivateTag("two words"),
        sidebar => sidebar.FilterText = "alpha",
    ];

    private static int ActivateFilter(TreeHost host, Action<FilesSidebarViewModel> activate)
    {
        activate(host.Sidebar);
        PumpedDispatcher.PumpUntilDrained(host.Sidebar.FilterCompletion);
        Assert.True(host.Sidebar.IsFilterActive);
        Assert.NotEmpty(host.Sidebar.FilterResults);
        return host.AnnouncementCount;
    }

    private static void AssertClearedOnce(TreeHost host, int before)
    {
        Assert.False(host.Sidebar.IsFilterActive);
        Assert.Null(host.Sidebar.ScopeTag);
        Assert.Equal(string.Empty, host.Sidebar.FilterText);
        Assert.Empty(host.Sidebar.FilterResults);
        Assert.Equal("Filter cleared.", host.Sidebar.Status);
        A11yEvent[] spoken = [.. host.Announcements.Skip(before)];
        Assert.DoesNotContain(spoken, announcement => announcement is A11yEvent.HostComposed);
        Assert.IsType<A11yEvent.SidebarFilterCleared>(Assert.Single(spoken));
        Assert.False(host.ClearButton.IsEnabled);
    }

    /// <summary>
    /// R-3 (codex PR 2 round 4): with nothing filtering there is nothing to
    /// clear — the Clear filter button is disabled, Escape in the field is
    /// left unhandled for the window's own Escape, and nothing is said.
    /// </summary>
    [Fact]
    public void EscapeAndTheClearButton_LeaveAnInactiveFilterAlone() => RunSta(() =>
    {
        using var host = new TreeHost(NewVault("clear-inactive"));
        host.Initialize();
        Assert.False(host.Sidebar.IsFilterActive);
        int before = host.AnnouncementCount;

        Assert.False(host.ClearButton.IsEnabled);
        Assert.True(host.FilterField.Focus());
        Assert.False(host.Press(host.FilterField, Key.Escape));

        Assert.Equal(before, host.AnnouncementCount);
        Assert.Equal(string.Empty, host.Sidebar.FilterText);
    });

    /// <summary>
    /// #1272 (R-3's Escape route; codex PR 2 round 5): an import in
    /// progress must not steal the filter field's Escape — whether the
    /// filter is typed text or, with the field empty, a whitespace tag's
    /// out-of-band scope (complete filter state under R-3; the #1272
    /// follow-up's codex round 1). With the filter active, focus in the
    /// field and an import running, Escape — through the shipped window's
    /// tunnelling handler first, as in the shell — clears text and scope
    /// together with one typed SidebarFilterCleared and nothing
    /// host-composed, and the import keeps running: the source it is
    /// handed afterwards is imported.
    /// </summary>
    [Theory]
    [InlineData("typed text")]
    [InlineData("whitespace-tag scope, empty field")]
    public void EscapeInTheFilterFieldDuringAnImport_ClearsTheFilterNotTheImport(string filter) => RunSta(() =>
    {
        using var import = new PendingImport();
        using var host = new TreeHost(NewVaultWithSpacedTag("import-escape-field"), import.PickSources, import.Run);
        host.Initialize();
        host.RouteKeysThroughTheShell();
        int before;
        if (filter == "typed text")
        {
            before = ActivateFilter(host, sidebar => sidebar.FilterText = "alpha");
            Assert.Equal("alpha", host.FilterField.Text);
            Assert.Null(host.Sidebar.ScopeTag);
        }
        else
        {
            before = ActivateFilter(host, sidebar => sidebar.ActivateTag("two words"));
            Assert.Equal(string.Empty, host.FilterField.Text);
            Assert.Equal("two words", host.Sidebar.ScopeTag);
        }

        host.Sidebar.ImportCommand.Execute(null);
        Assert.True(host.Sidebar.IsImporting);
        Assert.True(host.FilterField.Focus());

        Assert.True(host.PressThrough(host.FilterField, Key.Escape), "Escape in the filter field went unhandled.");
        PumpedDispatcher.PumpUntilDrained(host.Sidebar.FilterCompletion);

        AssertClearedOnce(host, before);
        Assert.True(host.Sidebar.IsImporting);
        import.HandOverTheSource();
        PumpedDispatcher.PumpUntilDrained(host.Sidebar.ImportCompletion);
        Assert.False(host.Sidebar.IsImporting);
        Assert.Equal(1, import.WorkerRuns);
    });

    /// <summary>
    /// #1272: Escape anywhere else during an import keeps its meaning — on
    /// a filter result row with the filter active, and in the filter field
    /// with nothing filtering, the window's handler takes the key and
    /// cancels the import (the sources it is handed afterwards are never
    /// imported), and the filter is untouched: the same text and state,
    /// no clear spoken.
    /// </summary>
    [Theory]
    [InlineData("result row, filter active")]
    [InlineData("field, nothing filtering")]
    public void EscapeElsewhereDuringAnImport_CancelsTheImportAndLeavesTheFilter(string focus) => RunSta(() =>
    {
        using var import = new PendingImport();
        using var host = new TreeHost(NewVault("import-escape-elsewhere"), import.PickSources, import.Run);
        host.Initialize();
        host.RouteKeysThroughTheShell();
        UIElement target;
        if (focus == "result row, filter active")
        {
            _ = ActivateFilter(host, sidebar => sidebar.FilterText = "alpha");
            target = host.FocusListRow(host.FilterResults, "alpha.md");
        }
        else
        {
            Assert.False(host.Sidebar.IsFilterActive);
            Assert.True(host.FilterField.Focus());
            target = host.FilterField;
        }

        (string Text, bool Active) filter = (host.Sidebar.FilterText, host.Sidebar.IsFilterActive);
        host.Sidebar.ImportCommand.Execute(null);
        Assert.True(host.Sidebar.IsImporting);
        int before = host.AnnouncementCount;

        Assert.True(host.PressThrough(target, Key.Escape), "Escape during the import went unhandled.");

        Assert.Equal(filter, (host.Sidebar.FilterText, host.Sidebar.IsFilterActive));
        Assert.DoesNotContain(
            host.Announcements.Skip(before),
            announcement => announcement is A11yEvent.SidebarFilterCleared);
        import.HandOverTheSource();
        PumpedDispatcher.PumpUntilDrained(host.Sidebar.ImportCompletion);
        Assert.False(host.Sidebar.IsImporting);
        Assert.Equal(0, import.WorkerRuns);
        Assert.Equal(filter, (host.Sidebar.FilterText, host.Sidebar.IsFilterActive));
    });

    /// <summary>
    /// #1272 (R-2's rename route): an import in progress must not steal the
    /// inline rename box's Escape either. With an import running, F2 on a
    /// row — through the shipped window route — arms the rename (focus in
    /// the name box, the stem selected) and a new name is typed; Escape
    /// then cancels the rename as R-2 has it — the name reverts, nothing is
    /// renamed, focus is back in the tree — with nothing host-composed
    /// said, and the import keeps running: the source it is handed
    /// afterwards is imported.
    /// </summary>
    [Fact]
    public void EscapeInTheRenameBoxDuringAnImport_CancelsTheRenameNotTheImport() => RunSta(() =>
    {
        string root = NewVault("import-escape-rename");
        using var import = new PendingImport();
        using var host = new TreeHost(root, import.PickSources, import.Run);
        host.Initialize();
        host.RouteKeysThroughTheShell();
        host.Sidebar.ImportCommand.Execute(null);
        Assert.True(host.Sidebar.IsImporting);
        TreeViewItem row = host.FocusRow(Node(host.Sidebar, "alpha.md"));
        Assert.True(host.PressThrough(row, Key.F2), "F2 on the row went unhandled.");
        Assert.Same(host.RenameField, Keyboard.FocusedElement);
        Assert.Equal("alpha", host.RenameField.SelectedText);
        host.RenameField.Text = "renamed.md";
        Assert.Equal("renamed.md", host.Sidebar.MutationName);
        int before = host.AnnouncementCount;

        Assert.True(host.PressThrough(host.RenameField, Key.Escape), "Escape in the rename box went unhandled.");

        Assert.Equal("alpha.md", host.Sidebar.MutationName);
        Assert.Equal("alpha.md", host.RenameField.Text);
        Assert.True(File.Exists(Path.Combine(root, "alpha.md")));
        Assert.False(File.Exists(Path.Combine(root, "renamed.md")));
        Assert.False(host.RenameField.IsKeyboardFocusWithin);
        Assert.True(host.Tree.IsKeyboardFocusWithin);
        Assert.DoesNotContain(
            host.Announcements.Skip(before),
            announcement => announcement is A11yEvent.HostComposed);
        Assert.True(host.Sidebar.IsImporting);
        import.HandOverTheSource();
        PumpedDispatcher.PumpUntilDrained(host.Sidebar.ImportCompletion);
        Assert.False(host.Sidebar.IsImporting);
        Assert.Equal(1, import.WorkerRuns);
    });

    /// <summary>
    /// #1272: the rename box owns Escape only while a row is being renamed
    /// in it. Once the rename has ended — its own Escape put focus back in
    /// the tree, the row still selected — and while the box has focus with
    /// no row selected (nothing to rename: the box only names a new item),
    /// Escape during an import is the window's: the import is cancelled and
    /// the box's name is left as it was.
    /// </summary>
    [Theory]
    [InlineData("tree, after the rename ended")]
    [InlineData("name box, no row selected")]
    public void EscapeOutsideARenameDuringAnImport_CancelsTheImport(string focus) => RunSta(() =>
    {
        using var import = new PendingImport();
        using var host = new TreeHost(NewVault("import-escape-no-rename"), import.PickSources, import.Run);
        host.Initialize();
        host.RouteKeysThroughTheShell();
        UIElement target;
        if (focus == "tree, after the rename ended")
        {
            TreeViewItem row = host.FocusRow(Node(host.Sidebar, "alpha.md"));
            Assert.True(host.PressThrough(row, Key.F2), "F2 on the row went unhandled.");
            Assert.Same(host.RenameField, Keyboard.FocusedElement);
            Assert.True(host.PressThrough(host.RenameField, Key.Escape), "Escape in the rename box went unhandled.");
            Assert.False(host.RenameField.IsKeyboardFocusWithin);
            Assert.True(host.Tree.IsKeyboardFocusWithin);
            Assert.NotNull(host.Sidebar.SelectedNode);
            target = Assert.IsAssignableFrom<UIElement>(Keyboard.FocusedElement);
        }
        else
        {
            Assert.Null(host.Sidebar.SelectedNode);
            Assert.True(host.RenameField.Focus());
            target = host.RenameField;
        }

        string name = host.Sidebar.MutationName;
        host.Sidebar.ImportCommand.Execute(null);
        Assert.True(host.Sidebar.IsImporting);

        Assert.True(host.PressThrough(target, Key.Escape), "Escape during the import went unhandled.");

        Assert.Equal(name, host.Sidebar.MutationName);
        import.HandOverTheSource();
        PumpedDispatcher.PumpUntilDrained(host.Sidebar.ImportCompletion);
        Assert.False(host.Sidebar.IsImporting);
        Assert.Equal(0, import.WorkerRuns);
    });

    /// <summary>
    /// Plan 47 CB-46 (#2178): under a sheet, or while the palette's seal
    /// holds, F2 on an unselected Files row seats nothing. The row keeps the
    /// keys, the selection stays where it was, and no name field opens: a
    /// sheet owns the moment (ArmSidebarRename), and the seal takes every key
    /// but Escape (#1275). Under the sheet the press chooses the row, as F2
    /// pressed on a Files row does whether or not it acts (46-65), so the
    /// name box names it; under the seal nothing reaches the choosers, and
    /// the box keeps what it names. The keys sit on the row here, which the
    /// shell's sheets do not allow, so this guards the arm's own fence:
    /// without it F2 seated the row behind the sheet, and the sheet's own arm
    /// then opened nothing.
    /// </summary>
    [Theory]
    [InlineData("Move To")]
    [InlineData("the seal")]
    public void F2UnderASheetOrTheSealTakesNoRow(string fence) => RunSta(() =>
    {
        using var host = new TreeHost(NewVault("f2-fenced"));
        host.Initialize();
        host.RouteKeysThroughTheShell();
        FileTreeNodeViewModel alpha = Node(host.Sidebar, "alpha.md");
        FileTreeNodeViewModel beta = Node(host.Sidebar, "beta.md");
        _ = host.FocusRow(alpha);
        CommandPaletteViewModel palette = host.Lifecycle.Palette;
        SlateWindows.FileManagement.MoveToPickerViewModel? sheet = null;
        try
        {
            if (fence == "Move To")
            {
                host.Sidebar.MoveToCommand.Execute(null);
                PumpedDispatcher.PumpUntilDrained(host.Sidebar.MoveToCompletion);
                sheet = Assert.IsType<SlateWindows.FileManagement.MoveToPickerViewModel>(host.Sidebar.MoveToSheet);
            }
            else
            {
                palette.SetModalLoop(true);
                Assert.True(palette.IsSealed, "premise: the palette is not sealed.");
            }

            TreeViewItem row = host.FocusRowUnselected(beta);
            int before = host.AnnouncementCount;
            string named = sheet is not null ? beta.Name : host.Sidebar.MutationName;

            bool handled = host.PressThrough(row, Key.F2);

            Assert.Same(row, Keyboard.FocusedElement);
            Assert.Same(alpha, host.Sidebar.SelectedNode);
            Assert.False(beta.IsSelected, "F2 selected the row under the fence.");
            Assert.Equal(named, host.Sidebar.MutationName);
            AssertNoSelectionSaid(host, before);
            if (sheet is not null)
            {
                Assert.Same(sheet, host.Sidebar.MoveToSheet);
            }
            else
            {
                Assert.True(handled, "the seal left F2 unhandled.");
            }
        }
        finally
        {
            palette.SetModalLoop(false);
            sheet?.CancelCommand.Execute(null);
        }
    });

    /// <summary>
    /// Plan 47 CB-46 (#2178): F2 on an
    /// unselected folder makes it the selection, and the dual pane follows
    /// the selection: it lists that folder's files, as a reader's pick of the
    /// folder does, while the name field is open and after Escape closes it.
    /// Nothing opens (the folder has no folder note) and no selection line is
    /// said. Every File action's seat of a folder lists it so (46-65's
    /// SeatTheKeysRow); this holds it for
    /// F2, whose folder stays the selection the reader renames.
    /// </summary>
    [Fact]
    public void F2OnAnUnselectedFolderListsItsFilesInTheDualPane() => RunSta(() =>
    {
        using var host = new TreeHost(NewVault("f2-dual-pane"));
        host.Initialize();
        host.RouteKeysThroughTheShell();
        FileTreeNodeViewModel alpha = Node(host.Sidebar, "alpha.md");
        FileTreeNodeViewModel docs = Node(host.Sidebar, "Docs");
        _ = host.FocusRow(alpha);
        host.Sidebar.IsDualPaneEnabled = true;
        PumpedDispatcher.Drain();
        Assert.Contains(host.Sidebar.DualPaneFiles, file => file.Name == "alpha.md");
        TreeViewItem row = host.FocusRowUnselected(docs);
        host.Requests.Clear();
        int before = host.AnnouncementCount;

        _ = host.PressThrough(row, Key.F2);

        Assert.Same(host.RenameField, Keyboard.FocusedElement);
        Assert.Same(docs, host.Sidebar.SelectedNode);
        Assert.True(host.PressThrough(host.RenameField, Key.Escape), "Escape in the name field went unhandled.");

        FileTreeNodeViewModel listed = Assert.Single(host.Sidebar.DualPaneFiles);
        Assert.Equal("readme.md", listed.Name);
        Assert.Same(docs, host.Sidebar.SelectedNode);
        Assert.Empty(host.Requests);
        AssertNoSelectionSaid(host, before);
    });

    /// <summary>
    /// Plan 47 CB-46 (#2178): what F2 then Escape leaves on an unselected
    /// file. F2 made the row the selection; Escape closes the name field and
    /// leaves the keys and the selection on that row. Nothing opened and
    /// nothing was said, so the editor still shows the note it showed. A
    /// change to that outcome has to be deliberate.
    /// </summary>
    [Fact]
    public void EscapeAfterF2LeavesTheKeysAndTheSelectionOnTheUnselectedRow() => RunSta(() =>
    {
        using var host = new TreeHost(NewVault("f2-escape"));
        host.Initialize();
        host.RouteKeysThroughTheShell();
        FileTreeNodeViewModel alpha = Node(host.Sidebar, "alpha.md");
        FileTreeNodeViewModel beta = Node(host.Sidebar, "beta.md");
        _ = host.FocusRow(alpha);
        TreeViewItem row = host.FocusRowUnselected(beta);
        host.Requests.Clear();
        int before = host.AnnouncementCount;

        _ = host.PressThrough(row, Key.F2);

        Assert.Same(host.RenameField, Keyboard.FocusedElement);
        Assert.True(host.PressThrough(host.RenameField, Key.Escape), "Escape in the name field went unhandled.");

        TreeViewItem keys = Assert.IsAssignableFrom<TreeViewItem>(Keyboard.FocusedElement);
        Assert.Same(beta, keys.DataContext);
        Assert.Same(beta, host.Sidebar.SelectedNode);
        Assert.True(beta.IsSelected, "the row F2 renamed is not the tree's selected row.");
        Assert.False(alpha.IsSelected, "the earlier selection is still a selected row.");
        Assert.Equal("beta.md", host.Sidebar.MutationName);
        Assert.Empty(host.Requests);
        Assert.Equal(before, host.AnnouncementCount);
    });

    /// <summary>
    /// Plan 47 CB-46 (#2178): only a plain F2 takes an unselected row.
    /// Shift+F2 and Ctrl+F2 on it open no name field and move no selection,
    /// as on main, where no unselected row took F2 at all. They choose only
    /// where they act (46-65), so the name box keeps what it names.
    /// </summary>
    [Theory]
    [InlineData(ModifierKeys.Shift)]
    [InlineData(ModifierKeys.Control)]
    public void AModifiedF2OnAnUnselectedRowMovesNothing(ModifierKeys modifiers) => RunSta(() =>
    {
        using var host = new TreeHost(NewVault("f2-modified-unselected"));
        host.Initialize();
        host.RouteKeysThroughTheShell();
        FileTreeNodeViewModel alpha = Node(host.Sidebar, "alpha.md");
        FileTreeNodeViewModel beta = Node(host.Sidebar, "beta.md");
        _ = host.FocusRow(alpha);
        TreeViewItem row = host.FocusRowUnselected(beta);
        int before = host.AnnouncementCount;
        string named = host.Sidebar.MutationName;

        _ = host.PressThroughHolding(modifiers, row, Key.F2);

        Assert.Same(row, Keyboard.FocusedElement);
        Assert.Same(alpha, host.Sidebar.SelectedNode);
        Assert.False(beta.IsSelected, $"{modifiers}+F2 selected the unselected row.");
        Assert.Equal(named, host.Sidebar.MutationName);
        AssertNoSelectionSaid(host, before);
    });

    /// <summary>
    /// Plan 47 CB-46 (#2178): on the selected row,
    /// Shift+F2 and Ctrl+F2 still open the name field, as on main. Taking
    /// them away is the owner's decision, not this change's.
    /// </summary>
    [Theory]
    [InlineData(ModifierKeys.Shift)]
    [InlineData(ModifierKeys.Control)]
    public void AModifiedF2OnTheSelectedRowStillOpensTheNameField(ModifierKeys modifiers) => RunSta(() =>
    {
        using var host = new TreeHost(NewVault("f2-modified-selected"));
        host.Initialize();
        host.RouteKeysThroughTheShell();
        FileTreeNodeViewModel alpha = Node(host.Sidebar, "alpha.md");
        TreeViewItem row = host.FocusRow(alpha);

        bool handled = host.PressThroughHolding(modifiers, row, Key.F2);

        Assert.True(handled, $"{modifiers}+F2 on the selected row went unhandled.");
        Assert.Same(host.RenameField, Keyboard.FocusedElement);
        Assert.Equal("alpha", host.RenameField.SelectedText);
        Assert.Same(alpha, host.Sidebar.SelectedNode);
    });

    /// <summary>
    /// Plan 47 CB-46 (#2178): a held F2 opens the name field once. Its first
    /// press arms the rename, on the selected row and on an unselected one;
    /// with the keys back on alpha's row while F2 is still held, its repeats
    /// open nothing and move no selection (HeldKey, the keyboard's own
    /// account). Each repeat is still F2 pressed on that row, which chooses
    /// the row whether or not it acts (46-65), so the name box names alpha.
    /// The keys come from the keyboard's own messages (HeldKeys), so the
    /// repeats carry the previous-key-state bit.
    /// </summary>
    [Theory]
    [InlineData("the selection")]
    [InlineData("an unselected row")]
    public void AHeldF2ArmsOnceAndItsRepeatsArmNothing(string shape) => RunSta(() =>
    {
        using var host = new TreeHost(NewVault("f2-held"));
        host.Initialize();
        host.RouteKeysThroughTheShell();
        FileTreeNodeViewModel alpha = Node(host.Sidebar, "alpha.md");
        FileTreeNodeViewModel beta = Node(host.Sidebar, "beta.md");
        _ = host.FocusRow(alpha);
        FileTreeNodeViewModel renamed = alpha;
        if (shape == "an unselected row")
        {
            _ = host.FocusRowUnselected(beta);
            renamed = beta;
        }

        try
        {
            host.KeyDown(Key.F2, held: false);

            Assert.Same(host.RenameField, Keyboard.FocusedElement);
            Assert.Same(renamed, host.Sidebar.SelectedNode);
            TreeViewItem back = shape == "an unselected row" ? host.FocusRowUnselected(alpha) : host.FocusRow(alpha);
            int before = host.AnnouncementCount;

            host.KeyDown(Key.F2, held: true);
            host.KeyDown(Key.F2, held: true);

            Assert.Same(back, Keyboard.FocusedElement);
            Assert.Same(renamed, host.Sidebar.SelectedNode);
            Assert.Equal(alpha.Name, host.Sidebar.MutationName);
            AssertNoSelectionSaid(host, before);
        }
        finally
        {
            host.KeyUp(Key.F2);
        }
    });

    /// <summary>F2's speech is the name field's own: no selection line.</summary>
    private static void AssertNoSelectionSaid(TreeHost host, int before) =>
        Assert.DoesNotContain(
            host.Announcements.Skip(before),
            announcement => announcement is A11yEvent.RowSelected or A11yEvent.TreeFolderSelected);

    /// <summary>
    /// Plan 47 CB-46 (#2178; #1955 comment 6936382810 item 3; the owner's
    /// call of 2026-12-15): F2 renames the Files row that holds the keys,
    /// selected or not. A landing with nothing selected leaves the keys on
    /// the tree's first row unselected (the owner's focus-without-select),
    /// and F2 there returned without acting or saying anything, so NVDA said
    /// only "f2". Through the shipped window route, F2 on that row opens the
    /// name field for it: the field holds the row's name with its stem
    /// selected, and the row is the selection. Nothing opens and no
    /// selection line is said, as for a selected row's F2. Enter then
    /// renames that file.
    /// </summary>
    [Fact]
    public void F2OnTheUnselectedFirstRowRenamesThatRow() => RunSta(() =>
    {
        string root = NewVault("f2-first-row");
        using var host = new TreeHost(root);
        host.Initialize();
        host.RouteKeysThroughTheShell();
        Assert.Null(host.Sidebar.SelectedNode);
        Assert.True(host.FilterField.Focus(), "premise: the filter field refused the keys.");
        Assert.True(host.Shell.LandOnFilesTree(), "premise: the Files landing took no row.");
        PumpedDispatcher.Drain();
        FileTreeNodeViewModel first = host.Sidebar.RootNodes[0];
        Assert.False(first.IsDirectory, "premise: the vault's first row is a note.");
        TreeViewItem row = Assert.IsAssignableFrom<TreeViewItem>(Keyboard.FocusedElement);
        Assert.Same(first, row.DataContext);
        Assert.Null(host.Sidebar.SelectedNode);
        string name = first.Name;
        host.Requests.Clear();
        int before = host.AnnouncementCount;

        bool handled = host.PressThrough(row, Key.F2);

        Assert.Same(host.RenameField, Keyboard.FocusedElement);
        Assert.Equal(name, host.Sidebar.MutationName);
        Assert.Equal(Path.GetFileNameWithoutExtension(name), host.RenameField.SelectedText);
        Assert.Same(first, host.Sidebar.SelectedNode);
        Assert.True(first.IsSelected, "the renamed row is not the tree's selected row.");
        Assert.True(handled, "F2 on the unselected first row went unhandled.");
        Assert.Empty(host.Requests);
        AssertNoSelectionSaid(host, before);

        host.RenameField.Text = "renamed.md";
        Assert.True(host.PressThrough(host.RenameField, Key.Enter), "Enter in the name field went unhandled.");

        Assert.True(File.Exists(Path.Combine(root, "renamed.md")), "the unselected first row was not renamed.");
        Assert.False(File.Exists(Path.Combine(root, name)));
    });

    /// <summary>
    /// Plan 47 CB-46 (#2178): a row with nothing to rename takes nothing. With
    /// a note selected and the keys on a folder's "Loading…" row, its listing
    /// held, F2 opens no name field, leaves the keys on the row and the
    /// selection on the note.
    /// </summary>
    [Fact]
    public void F2OnALoadingRowRenamesNothing() => RunSta(() =>
    {
        using var host = new TreeHost(NewVault("f2-loading-row"));
        host.Initialize();
        host.RouteKeysThroughTheShell();
        FileTreeNodeViewModel alpha = Node(host.Sidebar, "alpha.md");
        _ = host.FocusRow(alpha);
        FileTreeNodeViewModel docs = Node(host.Sidebar, "Docs");
        host.HoldTreeWork();
        try
        {
            docs.IsExpanded = true;
            FileTreeNodeViewModel loading = Assert.Single(docs.Children);
            Assert.True(loading.IsPlaceholder, "premise: the folder listed before the hold.");
            TreeViewItem row = host.FocusRowUnselected(docs, loading);
            int before = host.AnnouncementCount;

            _ = host.PressThrough(row, Key.F2);

            Assert.Same(row, Keyboard.FocusedElement);
            Assert.Same(alpha, host.Sidebar.SelectedNode);
            Assert.False(loading.IsSelected, "F2 selected the Loading row.");
            Assert.Equal("alpha.md", host.Sidebar.MutationName);
            AssertNoSelectionSaid(host, before);
        }
        finally
        {
            host.ReleaseTreeWork();
        }
    });

    /// <summary>
    /// Plan 47 CB-46 (#2178): a date
    /// group's header holds no file to rename. With a note selected, Group by
    /// date on, and the keys on a header, F2 opens no name field, leaves the
    /// keys on the header, the selection on the note and the name box as it
    /// was. Were F2's arm to take a header, the field would open on the last
    /// file the box named, and Enter would rename that file.
    /// </summary>
    [Fact]
    public void F2OnADateGroupsHeaderRenamesNothing() => RunSta(() =>
    {
        using var host = new TreeHost(NewVault("f2-group-header"));
        host.Initialize();
        host.RouteKeysThroughTheShell();
        _ = host.FocusRow(Node(host.Sidebar, "alpha.md"));
        host.Sidebar.GroupByDate = true;
        PumpedDispatcher.PumpUntilDrained(host.Sidebar.TreeRefreshCompletion);
        PumpedDispatcher.Drain();
        FileTreeNodeViewModel header = host.Sidebar.RootNodes.First(node => node.IsGroupHeader);
        TreeViewItem row = host.FocusRowUnselected(header);
        string named = host.Sidebar.MutationName;
        int before = host.AnnouncementCount;

        _ = host.PressThrough(row, Key.F2);

        Assert.Same(row, Keyboard.FocusedElement);
        Assert.Equal("alpha.md", host.Sidebar.SelectedNode?.Path);
        Assert.False(header.IsSelected, "F2 selected the date group's header.");
        Assert.Equal(named, host.Sidebar.MutationName);
        AssertNoSelectionSaid(host, before);
    });

    /// <summary>
    /// Plan 47 CB-46, 46-51b (#2190): while the chords say wait, a held
    /// Ctrl+Z on a Files row says the busy sentence once, at its first press;
    /// its repeats are taken and say nothing. The facts after this one end
    /// the hold three ways, and a fresh press after each says it again. The
    /// change flag is set by name, and the window's own key-down and key-up
    /// handlers run on the host window.
    /// </summary>
    [Fact]
    public void AHeldCtrlZWhileTheChordsSayWaitSaysItOnce() => RunSta(() =>
    {
        using var host = new TreeHost(NewVault("wait-held"));
        TreeViewItem row = OpenWithTheKeyUpRoute(host);
        try
        {
            SetTheChangeFlag(host.Sidebar);
            int before = host.AnnouncementCount;

            PressCtrlZ(host, row);
            PressCtrlZ(host, row);
            PressCtrlZ(host, row);

            Assert.Equal(1, WaitsSaid(host, before));
        }
        finally
        {
            ClearTheChangeFlag(host.Sidebar);
        }
    });

    /// <summary>
    /// Plan 47 CB-46, 46-51b (#2190): Z let go, through the window's own
    /// key-up route, ends the hold, so a fresh Ctrl+Z says the busy sentence
    /// again.
    /// </summary>
    [Fact]
    public void AReleaseThenAFreshCtrlZSaysWaitAgain() => RunSta(() =>
    {
        using var host = new TreeHost(NewVault("wait-released"));
        TreeViewItem row = OpenWithTheKeyUpRoute(host);
        try
        {
            int before = HoldCtrlZSayingWaitOnce(host, row);

            Assert.False(LetZGo(host, row), "premise: Z's release was taken before it reached the keys' row.");
            PressCtrlZ(host, row);

            Assert.Equal(2, WaitsSaid(host, before));
        }
        finally
        {
            ClearTheChangeFlag(host.Sidebar);
        }
    });

    /// <summary>
    /// Plan 47 CB-46, 46-51b (#2190): a key let go while the window is away
    /// sends the window no release. The window's deactivation ends the hold,
    /// so a fresh Ctrl+Z after it says the busy sentence again, with no
    /// release seen between the two.
    /// </summary>
    [Fact]
    public void ADeactivationWithNoReleaseThenAFreshCtrlZSaysWaitAgain() => RunSta(() =>
    {
        using var host = new TreeHost(NewVault("wait-deactivated"));
        TreeViewItem row = OpenWithTheKeyUpRoute(host);
        try
        {
            int before = HoldCtrlZSayingWaitOnce(host, row);

            RaiseDeactivated(host.Shell);
            Assert.True(ReferenceEquals(row, Keyboard.FocusedElement), "premise: the deactivation moved the keys off the row.");
            PressCtrlZ(host, row);

            Assert.Equal(2, WaitsSaid(host, before));
        }
        finally
        {
            ClearTheChangeFlag(host.Sidebar);
        }
    });

    /// <summary>
    /// Plan 47 CB-46, 46-51b (#2190): under the seal the window's key-up
    /// admission takes Z's release on the way down, so the window's own
    /// key-up handler never sees it. The release still ends the hold, so the
    /// first Ctrl+Z after the seal lifts says the busy sentence again.
    /// </summary>
    [Fact]
    public void AReleaseTheSealTakesThenAFreshCtrlZSaysWaitAgain() => RunSta(() =>
    {
        using var host = new TreeHost(NewVault("wait-sealed"));
        TreeViewItem row = OpenWithTheKeyUpRoute(host);
        CommandPaletteViewModel palette = host.Lifecycle.Palette;
        try
        {
            int before = HoldCtrlZSayingWaitOnce(host, row);

            palette.SetModalLoop(true);
            Assert.True(palette.IsSealed, "premise: the palette is not sealed.");
            Assert.True(LetZGo(host, row), "premise: the seal did not take Z's release.");
            palette.SetModalLoop(false);
            Assert.False(palette.IsSealed, "premise: the seal did not lift.");
            Assert.True(ReferenceEquals(row, Keyboard.FocusedElement), "premise: the seal moved the keys off the row.");
            PressCtrlZ(host, row);

            Assert.Equal(2, WaitsSaid(host, before));
        }
        finally
        {
            palette.SetModalLoop(false);
            ClearTheChangeFlag(host.Sidebar);
        }
    });

    /// <summary>
    /// Plan 47 CB-46, 46-51b (#2190): a key let go after the keys went to another source
    /// sends the window no release. A context menu takes the keys into its popup, and its
    /// key events stop there (ContextMenu.IgnoreModelParentBuildRoute, which the popup's
    /// root defers to), so the window's own key-up route never hears Z go up. The keys
    /// leaving the window end the hold, so a fresh Ctrl+Z after Z was let go there says
    /// the busy sentence again, and going there and back says nothing. Where the desktop
    /// gives a popup the keys, they go by a context menu opened as Sort and group opens its
    /// own; where it refuses them (#1680), by a second source, a child window of the host
    /// window, and only where the menu took no keys off the row as it opened, so the move to
    /// the second source is what ends the hold. The log line names the path, and the fact
    /// never skips.
    /// </summary>
    [Fact]
    public void AReleaseWhereTheKeysWentAwayThenAFreshCtrlZSaysWaitAgain() => RunSta(() =>
    {
        using var host = new TreeHost(NewVault("wait-away"));
        TreeViewItem row = OpenWithTheKeyUpRoute(host);
        host.RouteTheKeysLeavingThroughTheShell();
        var item = new CheckMenuItem { Header = "Name (A to Z)", IsCheckable = true };
        var menu = new ContextMenu
        {
            PlacementTarget = row,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
        };
        _ = menu.Items.Add(item);
        menu.Opened += (_, _) => item.Focus();
        System.Windows.Interop.HwndSource? second = null;
        int leftTheRow = 0;
        KeyboardFocusChangedEventHandler rowProbe = (_, e) =>
        {
            if (ReferenceEquals(e.OldFocus, row))
            {
                leftTheRow++;
            }
        };
        try
        {
            int before = HoldCtrlZSayingWaitOnce(host, row);

            row.AddHandler(Keyboard.LostKeyboardFocusEvent, rowProbe, handledEventsToo: true);
            menu.IsOpen = true;
            PumpedDispatcher.Drain();
            row.RemoveHandler(Keyboard.LostKeyboardFocusEvent, rowProbe);
            bool menuHasTheKeys = menu.IsKeyboardFocusWithin;
            string path = menuHasTheKeys ? "a context menu" : "a second source";
            TestContext.Current.TestOutputHelper?.WriteLine($"keys moved by: {path}");
            if (!menuHasTheKeys)
            {
                Assert.True(
                    leftTheRow == 0,
                    $"premise: keys moved by: a second source: the context menu took the keys off the row as it opened ({leftTheRow} moves), so the menu, not the second source, ended the hold.");
                menu.IsOpen = false;
                PumpedDispatcher.Drain();
                Assert.True(
                    ReferenceEquals(row, Keyboard.FocusedElement),
                    "premise: keys moved by: a second source: the context menu took no keys, yet they left the row.");
                second = ASecondSource(row);
                UIElement keys = Assert.IsAssignableFrom<UIElement>(second.RootVisual);
                _ = Keyboard.Focus(keys);
                PumpedDispatcher.Drain();
                Assert.True(
                    ReferenceEquals(keys, Keyboard.FocusedElement),
                    "premise: keys moved by: a second source: the desktop refused the second source the keys, so a release there was not measured.");
            }

            LetZGoAway(row, path);
            menu.IsOpen = false;
            PumpedDispatcher.Drain();
            if (!ReferenceEquals(row, Keyboard.FocusedElement))
            {
                _ = row.Focus();
                PumpedDispatcher.Drain();
            }

            Assert.True(ReferenceEquals(row, Keyboard.FocusedElement), $"premise: keys moved by: {path}: the keys did not come back to the row.");
            Assert.True(WaitsSaid(host, before) == 1, $"keys moved by: {path}: the keys going there and back said wait.");
            PressCtrlZ(host, row);

            int said = WaitsSaid(host, before);
            Assert.True(said == 2, $"keys moved by: {path}: a fresh Ctrl+Z after Z was let go there said wait {said - 1} times, not once.");
        }
        finally
        {
            row.RemoveHandler(Keyboard.LostKeyboardFocusEvent, rowProbe);
            menu.IsOpen = false;
            if (!ReferenceEquals(row, Keyboard.FocusedElement))
            {
                _ = row.Focus();
            }

            second?.Dispose();
            ClearTheChangeFlag(host.Sidebar);
        }
    });

    /// <summary>
    /// Plan 47 CB-46, 46-51b (#2190): the window's hold rule on its own. A
    /// hold says wait at its first press, and its repeats say nothing.
    /// </summary>
    [Fact]
    public void TheHoldRuleSaysWaitAtAHoldsFirstPressOnly()
    {
        var rule = new HoldRule();

        Assert.True(rule.SayOnPress(Key.Z), "a hold's first press said nothing.");
        Assert.False(rule.SayOnPress(Key.Z), "a hold's repeat said wait again.");
        Assert.False(rule.SayOnPress(Key.Z), "a hold's repeat said wait again.");
    }

    /// <summary>
    /// Plan 47 CB-46, 46-51b (#2190): the key's release ends its hold, and so
    /// does the window deactivating, after which no release may come. The
    /// next press is a new hold.
    /// </summary>
    [Theory]
    [InlineData("its release")]
    [InlineData("a deactivation")]
    public void TheHoldRuleEndsAHoldAtItsReleaseOrADeactivation(string end)
    {
        var rule = new HoldRule();
        Assert.True(rule.SayOnPress(Key.Z), "premise: a hold's first press said nothing.");

        if (end == "its release")
        {
            rule.Released(Key.Z);
        }
        else
        {
            rule.Forget();
        }

        Assert.True(rule.SayOnPress(Key.Z), $"a fresh press after {end} said nothing.");
    }

    /// <summary>
    /// Plan 47 CB-46, 46-51b (#2190): another key's release leaves the hold,
    /// so Z's next repeat still says nothing.
    /// </summary>
    [Fact]
    public void TheHoldRuleKeepsAHoldThroughAnotherKeysRelease()
    {
        var rule = new HoldRule();
        Assert.True(rule.SayOnPress(Key.Z), "premise: a hold's first press said nothing.");

        rule.Released(Key.Y);

        Assert.False(rule.SayOnPress(Key.Z), "another key's release ended Z's hold.");
    }

    /// <summary>
    /// Plan 47 CB-46, 46-51b (#2190): the rule keeps one key, as the window
    /// kept one before the rule was a type. A second key pressed during a
    /// hold says wait and takes the mark, so the first key's next repeat says
    /// it again.
    /// </summary>
    [Fact]
    public void TheHoldRuleKeepsOneKeySoASecondKeyTakesTheMark()
    {
        var rule = new HoldRule();
        Assert.True(rule.SayOnPress(Key.Z), "premise: a hold's first press said nothing.");

        Assert.True(rule.SayOnPress(Key.Delete), "a second key's first press said nothing.");
        Assert.True(rule.SayOnPress(Key.Z), "the first key kept its mark beside the second key's.");
    }

    /// <summary>The shipped tree with the window's key-down and key-up
    /// routes, and the keys on alpha's row.</summary>
    private static TreeViewItem OpenWithTheKeyUpRoute(TreeHost host)
    {
        host.Initialize();
        host.RouteKeysThroughTheShell();
        host.RouteKeyUpsThroughTheShell();
        return host.FocusRow(Node(host.Sidebar, "alpha.md"));
    }

    /// <summary>Sets the change flag and holds Ctrl+Z on
    /// <paramref name="row"/>: a press and a repeat, which say the busy
    /// sentence once. Returns the announcement count before the hold.</summary>
    private static int HoldCtrlZSayingWaitOnce(TreeHost host, TreeViewItem row)
    {
        SetTheChangeFlag(host.Sidebar);
        int before = host.AnnouncementCount;
        PressCtrlZ(host, row);
        PressCtrlZ(host, row);
        Assert.True(WaitsSaid(host, before) == 1, "premise: the held Ctrl+Z did not say wait once.");
        return before;
    }

    /// <summary>One Ctrl+Z on <paramref name="row"/> through the window's
    /// route. The tree's undo arm takes every press, said or not.</summary>
    private static void PressCtrlZ(TreeHost host, TreeViewItem row) =>
        Assert.True(
            host.PressThroughHolding(ModifierKeys.Control, row, Key.Z),
            "the window left Ctrl+Z on a Files row unhandled.");

    /// <summary>Lets Z go as the keyboard does, and answers whether its
    /// release came to <paramref name="row"/>, the element with the keys,
    /// already taken on its way down.</summary>
    private static bool LetZGo(TreeHost host, TreeViewItem row)
    {
        var seen = new List<bool>();
        KeyEventHandler probe = (_, e) =>
        {
            if (e.Key == Key.Z)
            {
                seen.Add(e.Handled);
            }
        };
        row.AddHandler(Keyboard.PreviewKeyUpEvent, probe, handledEventsToo: true);
        try
        {
            host.KeyUp(Key.Z);
        }
        finally
        {
            row.RemoveHandler(Keyboard.PreviewKeyUpEvent, probe);
        }

        Assert.True(seen.Count == 1, $"premise: Z's release reached the keys' row {seen.Count} times.");
        return seen[0];
    }

    /// <summary>Lets Z go where the keys are now, in a source other than
    /// <paramref name="row"/>'s window: a key-up raised on the element with the keys, as
    /// the keyboard raises it there, and checks that it came there once and never reached
    /// the window, whose own key-up route would end the hold. A key's tunnelling release
    /// runs the same route the other way, so the bubbling one answers for both.</summary>
    private static void LetZGoAway(TreeViewItem row, string path)
    {
        UIElement keys = Assert.IsAssignableFrom<UIElement>(Keyboard.FocusedElement);
        Window? window = Window.GetWindow(row);
        Assert.True(window is not null, "premise: the keys' row is in no window.");
        PresentationSource? away = PresentationSource.FromVisual(keys);
        Assert.True(
            away is not null && !ReferenceEquals(away, PresentationSource.FromVisual(window)),
            $"premise: keys moved by: {path}: the keys are not in a source of their own.");
        int atTheKeys = 0;
        int atTheWindow = 0;
        KeyEventHandler keysProbe = (_, e) =>
        {
            if (e.Key == Key.Z)
            {
                atTheKeys++;
            }
        };
        KeyEventHandler windowProbe = (_, e) =>
        {
            if (e.Key == Key.Z)
            {
                atTheWindow++;
            }
        };
        keys.AddHandler(Keyboard.KeyUpEvent, keysProbe, handledEventsToo: true);
        window.AddHandler(Keyboard.KeyUpEvent, windowProbe, handledEventsToo: true);
        try
        {
            var release = new KeyEventArgs(Keyboard.PrimaryDevice, away, Environment.TickCount, Key.Z)
            {
                RoutedEvent = Keyboard.KeyUpEvent,
            };
            keys.RaiseEvent(release);
            PumpedDispatcher.Drain();
        }
        finally
        {
            keys.RemoveHandler(Keyboard.KeyUpEvent, keysProbe);
            window.RemoveHandler(Keyboard.KeyUpEvent, windowProbe);
        }

        Assert.True(atTheKeys == 1, $"premise: keys moved by: {path}: Z's release reached the element with the keys {atTheKeys} times.");
        Assert.True(
            atTheWindow == 0,
            $"premise: keys moved by: {path}: Z's release reached the row's window {atTheWindow} times, where its own key-up route ends the hold.");
    }

    /// <summary>A second source for the keys: a child window of <paramref name="row"/>'s
    /// window with a button of its own as its root, so the keys going to it leave the
    /// row's window as they leave it for a popup.</summary>
    private static System.Windows.Interop.HwndSource ASecondSource(TreeViewItem row)
    {
        const int wsChild = 0x40000000;
        const int wsVisible = 0x10000000;
        Window? window = Window.GetWindow(row);
        Assert.True(window is not null, "premise: the keys' row is in no window.");
        var parameters = new System.Windows.Interop.HwndSourceParameters("a second source", 120, 40)
        {
            ParentWindow = new System.Windows.Interop.WindowInteropHelper(window).Handle,
            WindowStyle = wsChild | wsVisible,
        };
        var source = new System.Windows.Interop.HwndSource(parameters)
        {
            RootVisual = new Button { Content = "a second source" },
        };
        PumpedDispatcher.Drain();
        return source;
    }

    /// <summary>How many times the busy sentence was said since
    /// <paramref name="before"/>.</summary>
    private static int WaitsSaid(TreeHost host, int before) =>
        host.Announcements.Skip(before).Count(announcement => SlateUniffiMethods.A11yRender(announcement).Text == BusySentence);

    /// <summary>The window deactivating, as WPF raises it (ReadingFocusTests'
    /// shape): <c>OnDeactivated</c>, which raises <c>Deactivated</c>.</summary>
    private static void RaiseDeactivated(Window window) =>
        _ = typeof(Window).GetMethod("OnDeactivated", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(window, [EventArgs.Empty]);

    /// <summary>Sets the sidebar's change flag, read by name so these facts
    /// build on the code before the flag exists and fail there on a premise.
    /// While it stands the chords say wait.</summary>
    private static void SetTheChangeFlag(FilesSidebarViewModel sidebar)
    {
        MethodInfo? set = ChangeFlag()?.GetSetMethod(nonPublic: true);
        Assert.True(set is not null, "premise: the sidebar has no change flag to set.");
        _ = set.Invoke(sidebar, [true]);
        Assert.True(
            typeof(FilesSidebarViewModel).GetProperty("TheChordsSayWait", ByName)?.GetValue(sidebar) is true,
            "premise: the chords do not say wait while the change flag stands.");
    }

    /// <summary>Clears the change flag in a fact's finally; does nothing
    /// where the sidebar has none.</summary>
    private static void ClearTheChangeFlag(FilesSidebarViewModel sidebar) =>
        _ = ChangeFlag()?.GetSetMethod(nonPublic: true)?.Invoke(sidebar, [false]);

    private static PropertyInfo? ChangeFlag() =>
        typeof(FilesSidebarViewModel).GetProperty("IsStructuralChangeRunning", ByName);

    /// <summary>The window's hold rule, <c>WaitSaidThisHold</c>, reached by
    /// name so these facts build on the code before the type exists and fail
    /// there on a premise.</summary>
    private sealed class HoldRule
    {
        private readonly object _rule;
        private readonly MethodInfo _sayOnPress;
        private readonly MethodInfo _released;
        private readonly MethodInfo _forget;

        public HoldRule()
        {
            Type? type = typeof(MainWindow).Assembly.GetType("SlateWindows.WaitSaidThisHold");
            Assert.True(type is not null, "premise: the window has no type for what a hold has said.");
            _rule = Activator.CreateInstance(type)!;
            _sayOnPress = Method(type, "SayOnPress");
            _released = Method(type, "Released");
            _forget = Method(type, "Forget");
        }

        public bool SayOnPress(Key key) => (bool)_sayOnPress.Invoke(_rule, [key])!;

        public void Released(Key key) => _ = _released.Invoke(_rule, [key]);

        public void Forget() => _ = _forget.Invoke(_rule, []);

        private static MethodInfo Method(Type type, string name)
        {
            MethodInfo? method = type.GetMethod(name, ByName);
            Assert.True(method is not null, $"premise: the hold rule has no {name}.");
            return method;
        }
    }

    private static string NavigationHelpText() => Commands.NavigationHelp.FilesTree;

    // ---- Helpers --------------------------------------------------------

    private VaultLifecycleViewModel NewLifecycle(
        string root,
        Func<WorkspaceTabViewModel, WorkspaceItemState, WorkspaceDirtyNavigationDecision>? confirmDirtyNavigation = null) =>
        new(
            pickVault: () => Task.FromResult<string?>(root),
            enqueueUi: action => action(),
            recentVaultsStore: new RecentVaultsStore(
                Path.Combine(root, "device-state", "recent-vaults.json")),
            announce: Record,
            confirmDirtyNavigation: confirmDirtyNavigation,
            sessionLoadWorker: work => Task.FromResult(work()));

    private void Record(A11yEvent announcement)
    {
        lock (_announceGate)
        {
            _announced.Add(announcement);
        }
    }

    private List<A11yEvent> Announced()
    {
        lock (_announceGate)
        {
            return [.. _announced];
        }
    }

    private static FileTreeNodeViewModel Node(FilesSidebarViewModel sidebar, string path) =>
        Assert.Single(sidebar.RootNodes, node => node.Path == path);

    /// <summary>The W1 close barrier settle: background tree work
    /// publishes the rows the facts select.</summary>
    private static async Task SettleSidebarAsync(VaultLifecycleViewModel lifecycle)
    {
        if (lifecycle.FileSidebar is FilesSidebarViewModel sidebar)
        {
            await sidebar.TreeRefreshCompletion.WaitAsync(TimeSpan.FromSeconds(20));
        }
    }

    /// <summary>Two notes, a folder with its folder note, and a folder
    /// without one.</summary>
    private string NewVault(string label)
    {
        string root = Path.Combine(
            Path.GetTempPath(),
            $"slate-windows-test-tree-keys-{label}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(root, "Folder"));
        Directory.CreateDirectory(Path.Combine(root, "Docs"));
        File.WriteAllText(Path.Combine(root, "alpha.md"), "# Alpha\n\nBody.\n");
        File.WriteAllText(Path.Combine(root, "beta.md"), "# Beta\n\nBody.\n");
        File.WriteAllText(Path.Combine(root, "Folder", "Folder.md"), "# Folder\n");
        File.WriteAllText(Path.Combine(root, "Docs", "readme.md"), "# Readme\n");
        _roots.Add(root);
        return root;
    }

    private static void DeleteQuietly(string root)
    {
        try
        {
            Directory.Delete(root, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root)
        where T : DependencyObject
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            if (child is T match)
            {
                yield return match;
            }

            // A row's own descendants only: a nested row's check box is
            // that row's.
            if (child is not TreeViewItem)
            {
                foreach (T descendant in Descendants<T>(child))
                {
                    yield return descendant;
                }
            }
        }
    }

    /// <summary>The shipped Files surfaces — MainWindow's own tree, filter
    /// results, dual pane and inline rename field, with their templates,
    /// container styles and key handlers — rehosted in a shown window over
    /// a real sidebar (the MoveToFocusTests shape: no Application and no
    /// shown MainWindow, so no app-wide state, Jump Lists or window
    /// placement are touched).</summary>
    private sealed class TreeHost(
        string root,
        Func<Task<IReadOnlyList<string>>>? pickImportSources = null,
        Func<Action, CancellationToken, Task>? importWorker = null) : IDisposable
    {
        private readonly List<A11yEvent> _announced = [];
        private VaultSession? _session;
        private Window? _window;

        public FilesSidebarViewModel Sidebar { get; private set; } = null!;
        public MainWindow Shell { get; private set; } = null!;
        public VaultLifecycleViewModel Lifecycle { get; private set; } = null!;
        public TreeView Tree { get; private set; } = null!;
        public ListBox FilterResults { get; private set; } = null!;
        public ListBox DualPane { get; private set; } = null!;
        public TextBox RenameField { get; private set; } = null!;
        public TreeView TagsTree { get; private set; } = null!;
        public TextBox FilterField { get; private set; } = null!;
        public Button ClearButton { get; private set; } = null!;
        public List<A11yEvent> Announcements => _announced;
        public List<(string Path, WorkspaceOpenTarget Target, bool FocusEditor)> Requests { get; } = [];
        public A11yEvent LastAnnouncement => _announced[^1];
        public int AnnouncementCount => _announced.Count;

        /// <summary>The Files tree's own scroll position.</summary>
        public double ScrollOffset => Descendants<ScrollViewer>(Tree).First().VerticalOffset;

        public void Initialize()
        {
            Assert.Null(Application.Current);
            _session = VaultSession.OpenFilesystem(root);
            using (var cancel = new CancelToken())
            {
                _session.ScanInitial(cancel);
            }

            Sidebar = new FilesSidebarViewModel(
                _session,
                _announced.Add,
                vaultRoot: root,
                pickImportSources: pickImportSources,
                localAppDataRoot: Path.Combine(root, "device-state"),
                treeWorker: RunTreeWork,
                importWorker: importWorker);
            PumpedDispatcher.PumpUntilDrained(Sidebar.TreeRefreshCompletion);
            Sidebar.OpenTargetRequested += (_, request) => Requests.Add(request);

            Shell = new MainWindow();
            Lifecycle = Assert.IsType<VaultLifecycleViewModel>(Shell.DataContext);
            SetPrivateProperty(Lifecycle, nameof(VaultLifecycleViewModel.FileSidebar), Sidebar);
            Tree = Detach<TreeView>(Assert.IsType<LandingTreeView>(Shell.FindName("FilesTree")));
            FilterResults = Detach<ListBox>(Assert.IsType<ListBox>(Shell.FindName("FilterResultsList")));
            RenameField = Detach<TextBox>(Assert.IsType<TextBox>(Shell.FindName("SidebarMutationNameTextBox")));
            DualPane = Detach<ListBox>(Assert.Single(
                LogicalDescendants(Shell).OfType<ListBox>(),
                list => AutomationProperties.GetAutomationId(list) == "SidebarDualPane"));

            var rows = new Grid();
            rows.Children.Add(Tree);
            rows.Children.Add(FilterResults);
            var layout = new DockPanel();
            DockPanel.SetDock(RenameField, Dock.Top);
            TagsTree = Detach<TreeView>(Assert.Single(
                LogicalDescendants(Shell).OfType<TreeView>(),
                tree => AutomationProperties.GetAutomationId(tree) == "SidebarTagTree"));
            DockPanel.SetDock(TagsTree, Dock.Top);
            layout.Children.Add(TagsTree);
            FilterField = Detach<TextBox>(Assert.IsType<TextBox>(Shell.FindName("SidebarFilterTextBox")));
            ClearButton = Detach<Button>(Assert.Single(
                LogicalDescendants(Shell).OfType<Button>(),
                button => AutomationProperties.GetAutomationId(button) == "SidebarFilterClear"));
            DockPanel.SetDock(FilterField, Dock.Top);
            DockPanel.SetDock(ClearButton, Dock.Top);
            layout.Children.Add(FilterField);
            layout.Children.Add(ClearButton);
            DockPanel.SetDock(DualPane, Dock.Bottom);
            layout.Children.Add(RenameField);
            layout.Children.Add(DualPane);
            layout.Children.Add(rows);
            _window = new Window
            {
                Content = layout,
                DataContext = Sidebar,
                Width = 320,
                Height = 480,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.None,
            };
            _window.Show();
            _window.Activate();
            _window.UpdateLayout();
            PumpedDispatcher.Drain();
        }

        /// <summary>#1272: the shipped window's tunnelling key handler
        /// (<c>MainWindow.Window_PreviewKeyDown</c>) at the root of this
        /// host window's key route — where it runs in the shell, ahead of
        /// every focused control's own handlers.</summary>
        public void RouteKeysThroughTheShell()
        {
            MethodInfo handler = typeof(MainWindow).GetMethod(
                "Window_PreviewKeyDown",
                BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("MainWindow.Window_PreviewKeyDown is gone.");
            _window!.PreviewKeyDown += handler.CreateDelegate<KeyEventHandler>(Shell);
        }

        /// <summary>Plan 47 CB-46, 46-51b (#2190): the shipped window's key-up
        /// handlers on this host window's key-up route, where they run in the
        /// shell: the seal's admission on the way down
        /// (<c>MainWindow.Window_PreviewKeyUp</c>) and the window's own
        /// handler on the way up (<c>MainWindow.Window_KeyUp</c>).</summary>
        public void RouteKeyUpsThroughTheShell()
        {
            _window!.PreviewKeyUp += ShellKeyHandler("Window_PreviewKeyUp");
            _window!.KeyUp += ShellKeyHandler("Window_KeyUp");
        }

        private KeyEventHandler ShellKeyHandler(string name) =>
            (typeof(MainWindow).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException($"MainWindow.{name} is gone."))
            .CreateDelegate<KeyEventHandler>(Shell);

        /// <summary>Plan 47 CB-46, 46-51b (#2190): the shipped window's handler for the keys
        /// leaving it (<c>MainWindow.Window_KeysWentToAnotherSource</c>) on this host window,
        /// past handled as the window registers it, where the window has one. On code without
        /// it nothing is wired, so a fact that needs it fails on what is said.</summary>
        public void RouteTheKeysLeavingThroughTheShell()
        {
            MethodInfo? handler = typeof(MainWindow).GetMethod(
                "Window_KeysWentToAnotherSource",
                BindingFlags.Instance | BindingFlags.NonPublic);
            if (handler is not null)
            {
                _window!.AddHandler(
                    Keyboard.LostKeyboardFocusEvent,
                    handler.CreateDelegate<KeyboardFocusChangedEventHandler>(Shell),
                    handledEventsToo: true);
            }
        }

        public TreeViewItem FocusRow(FileTreeNodeViewModel node)
        {
            TreeViewItem? row = null;
            Assert.True(PumpedDispatcher.PumpUntil(() =>
                (row = Tree.ItemContainerGenerator.ContainerFromItem(node) as TreeViewItem) is not null));
            Assert.True(row!.Focus());
            PumpedDispatcher.Drain();
            Assert.Same(row, Keyboard.FocusedElement);
            return row;
        }

        /// <summary>Plan 47 CB-46: land the keys on the row at the end of
        /// <paramref name="path"/> (its items, root first) without selecting
        /// it, as a landing does, once the tree shows it.</summary>
        public TreeViewItem FocusRowUnselected(params FileTreeNodeViewModel[] path)
        {
            Assert.True(
                PumpedDispatcher.PumpUntil(() =>
                {
                    Tree.UpdateLayout();
                    return SelectorFocus.FocusRowUnselected(Tree, path);
                }),
                "premise: the row never took the keys unselected.");
            PumpedDispatcher.Drain();
            TreeViewItem row = Assert.IsAssignableFrom<TreeViewItem>(Keyboard.FocusedElement);
            Assert.Same(path[^1], row.DataContext);
            return row;
        }

        /// <summary>Plan 47 CB-46: the sidebar's tree work (every refresh and
        /// folder load) waits from here until <see cref="ReleaseTreeWork"/>,
        /// so a folder's "Loading…" row stays (FilesRegionLandingTests' hold).</summary>
        public void HoldTreeWork() =>
            Volatile.Write(ref _treeGate, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));

        /// <summary>Plan 47 CB-46: the held tree work runs.</summary>
        public void ReleaseTreeWork() => Interlocked.Exchange(ref _treeGate, null)?.TrySetResult();

        private TaskCompletionSource? _treeGate;

        private Task RunTreeWork(Action work, CancellationToken token)
        {
            return Volatile.Read(ref _treeGate) is { } gate ? RunAfter(gate.Task, work, token) : Task.Run(work, token);

            static async Task RunAfter(Task gate, Action work, CancellationToken token)
            {
                await gate.WaitAsync(Parks.Bound, token).ConfigureAwait(false);
                await Task.Run(work, token).ConfigureAwait(false);
            }
        }

        /// <summary>Focus a list's row for <paramref name="path"/> once the
        /// list shows it — the dual pane loads on its toggle, the filter
        /// results after the filter's debounce.</summary>
        public ListBoxItem FocusListRow(ListBox list, string path)
        {
            ListBoxItem? row = null;
            Assert.True(PumpedDispatcher.PumpUntil(() =>
            {
                list.UpdateLayout();
                row = list.Items.OfType<FileTreeNodeViewModel>()
                    .Where(node => node.Path == path)
                    .Select(node => list.ItemContainerGenerator.ContainerFromItem(node) as ListBoxItem)
                    .FirstOrDefault(container => container is { IsVisible: true });
                return row is not null;
            }));
            Assert.True(row!.Focus());
            PumpedDispatcher.Drain();
            Assert.Same(row, Keyboard.FocusedElement);
            return row;
        }

        /// <summary>The shipped Tags tree's row for <paramref name="full"/>,
        /// once the tree shows it.</summary>
        public TreeViewItem TagRow(string full)
        {
            TreeViewItem? row = null;
            Assert.True(PumpedDispatcher.PumpUntil(() =>
            {
                TagsTree.UpdateLayout();
                row = Sidebar.Tags
                    .Where(tag => tag.Full == full)
                    .Select(tag => TagsTree.ItemContainerGenerator.ContainerFromItem(tag) as TreeViewItem)
                    .FirstOrDefault(container => container is not null);
                return row is not null;
            }));
            return row!;
        }

        /// <summary>The key's tunnelling route through the real surface:
        /// the event is raised on the focused element, so the list's own
        /// preview handler sees it as that element's key.</summary>
        public bool Press(UIElement target, Key key)
        {
            AwaitNoHeldModifier();
            var args = new KeyEventArgs(
                Keyboard.PrimaryDevice,
                PresentationSource.FromVisual(target)!,
                Environment.TickCount,
                key)
            {
                RoutedEvent = Keyboard.PreviewKeyDownEvent,
            };
            target.RaiseEvent(args);
            PumpedDispatcher.Drain();
            return args.Handled;
        }

        /// <summary>The key through its whole route, as the input manager
        /// delivers it: the tunnelling preview and — unless that was
        /// handled — the bubbling KeyDown, which runs the focused control's
        /// own key bindings (a text box's Delete).</summary>
        public bool PressThrough(UIElement target, Key key)
        {
            AwaitNoHeldModifier();
            bool handled = RaiseThrough(target, key);
            PumpedDispatcher.Drain();
            return handled;
        }

        /// <summary>Plan 47 CB-46: <see cref="PressThrough"/> with exactly
        /// <paramref name="modifiers"/> held in the thread's key state, what
        /// <c>Keyboard.Modifiers</c> reads, for the press alone
        /// (<c>CommandPaletteTests.ThreadModifiers</c>).</summary>
        public bool PressThroughHolding(ModifierKeys modifiers, UIElement target, Key key)
        {
            AwaitNoHeldModifier();
            bool handled = false;
            CommandPaletteTests.ThreadModifiers.Hold(modifiers, () => handled = RaiseThrough(target, key));
            PumpedDispatcher.Drain();
            return handled;
        }

        /// <summary>Plan 47 CB-46: one key-down as the keyboard sends it,
        /// posted to this host's window and dispatched (<see cref="HeldKeys"/>):
        /// a new press, or the key held down repeating.</summary>
        public void KeyDown(Key key, bool held)
        {
            AwaitNoHeldModifier();
            HeldKeys.Down(_window!, key, held);
        }

        /// <summary>Plan 47 CB-46: the key let go, as the keyboard sends it.</summary>
        public void KeyUp(Key key) => HeldKeys.Up(_window!, key);

        private static bool RaiseThrough(UIElement target, Key key)
        {
            PresentationSource source = PresentationSource.FromVisual(target)!;
            var preview = new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, key)
            {
                RoutedEvent = Keyboard.PreviewKeyDownEvent,
            };
            target.RaiseEvent(preview);
            bool handled = preview.Handled;
            if (!handled)
            {
                var down = new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, key)
                {
                    RoutedEvent = Keyboard.KeyDownEvent,
                };
                target.RaiseEvent(down);
                handled = down.Handled;
            }

            return handled;
        }

        /// <summary>These facts press unmodified keys, and WPF reads the
        /// modifiers off the real keyboard (<c>Keyboard.Modifiers</c>, the
        /// thread's key state): a modifier held on a shared desktop — someone
        /// typing, another run's input landing in this activated window —
        /// turns the key into a chord no route claims. A brief press is
        /// waited out; one still held fails here, by name, instead of as an
        /// unhandled key.</summary>
        private static void AwaitNoHeldModifier() =>
            Assert.True(
                PumpedDispatcher.PumpUntil(
                    () => Keyboard.Modifiers == ModifierKeys.None,
                    TimeSpan.FromSeconds(5)),
                $"A real modifier key is held on this desktop ({Keyboard.Modifiers}); the key facts press unmodified keys.");

        public void Dispose()
        {
            var failures = new List<Exception>();
            void CleanUp(Action action)
            {
                try { action(); }
                catch (Exception exception) { failures.Add(exception); }
            }

            ReleaseTreeWork();
            if (Lifecycle is not null)
            {
                CleanUp(() => SetPrivateProperty(Lifecycle, nameof(VaultLifecycleViewModel.FileSidebar), null));
            }

            if (Sidebar is not null)
            {
                CleanUp(() => PumpedDispatcher.PumpUntilDrained(Sidebar.BeginSessionShutdownAndCaptureWork().SessionWork));
            }

            CleanUp(() => _window?.Close());
            CleanUp(() => Shell?.Close());
            CleanUp(() => _session?.Dispose());
            if (failures.Count > 0)
            {
                throw new AggregateException("Files surfaces fixture cleanup failed.", failures);
            }
        }

        private static T Detach<T>(T element)
            where T : FrameworkElement
        {
            Assert.IsAssignableFrom<Panel>(element.Parent).Children.Remove(element);
            return element;
        }

        private static IEnumerable<DependencyObject> LogicalDescendants(DependencyObject root)
        {
            foreach (object child in LogicalTreeHelper.GetChildren(root))
            {
                if (child is DependencyObject node)
                {
                    yield return node;
                    foreach (DependencyObject descendant in LogicalDescendants(node))
                    {
                        yield return descendant;
                    }
                }
            }
        }

        private static void SetPrivateProperty(object target, string name, object? value) =>
            (target.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance)
                ?? throw new InvalidOperationException($"Missing state property: {name}"))
            .SetValue(target, value);
    }

    private static void RunSta(Action body) =>
        StaThread.RunPumped(body, TimeSpan.FromSeconds(120), "The Files tree fixture timed out.");
}
