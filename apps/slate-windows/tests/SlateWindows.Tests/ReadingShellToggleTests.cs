// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Media;
using SlateWindows.Reading;
using uniffi.slate_uniffi;
using FlowDocument = System.Windows.Documents.FlowDocument;
using LogicalDirection = System.Windows.Documents.LogicalDirection;
using TextPointer = System.Windows.Documents.TextPointer;
using TextPointerContext = System.Windows.Documents.TextPointerContext;
using TextRange = System.Windows.Documents.TextRange;

namespace SlateWindows.Tests;

/// <summary>
/// The shell accessibility gate's two math-and-diagram reading journeys (the
/// identity contract and RangeFromChild), in process: the real MainWindow —
/// shown off-screen, never activated, no input injected — over a workspace
/// with production scheduling (the reading fetch on the pool), the note opened
/// from a Files selection, and reading mode toggled through the Editor menu's
/// item the way a UIA client invokes it (the menu expanded, the item's Invoke
/// pattern), with the client walking the window before the toggle and while
/// the content arrives. PR 8's readiness (R-10) and #1279's retirements run for
/// real: the toggle starts two refreshes — the surface's bind and the tab's
/// activation — and the first is retired at a stage boundary by the second.
/// </summary>
public sealed class ReadingShellToggleTests
{
    private const string Note =
        "# Identity note\n\nBody text.\n\n$$x^2 + 1$$\n\n```mermaid\nflowchart LR\nA --> B\n```\n";

    /// <summary>The note's first projection reaches the surface: its math and
    /// diagram elements are in the automation tree, the loading placeholder is
    /// gone, and the refresh behind it settled, not failed.</summary>
    [Fact]
    public void TheEditorMenusToggleProjectsAMathAndDiagramNote() => StaThread.RunPumped(() =>
    {
        using FixtureVault fixture = FixtureVault.Create(0, "reading-shell-toggle");
        File.WriteAllText(Path.Combine(fixture.Root, "note.md"), Note);
        using VaultSession session = VaultSession.OpenFilesystem(fixture.Root);
        using (var cancel = new CancelToken())
        {
            session.ScanInitial(cancel);
        }
        // Registers the pack: scheme and its application authority without
        // constructing an Application (TextBoxAccessibilityTests explains).
        RuntimeHelpers.RunClassConstructor(typeof(Application).TypeHandle);
        var shell = new MainWindow();
        var lifecycle = Assert.IsType<VaultLifecycleViewModel>(shell.DataContext);
        WorkspaceViewModel? workspace = null;
        try
        {
            FieldInfo placement = typeof(MainWindow).GetField("_windowPlacement", BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new Xunit.Sdk.XunitException("MainWindow no longer holds its placement in _windowPlacement; "
                    + "the fact must not show the shell against the user's placement store.");
            placement.SetValue(shell, new WindowPlacementManager(shell, new WindowStateStore(Path.Combine(fixture.Root, "window-state.json"))));
            ResourceDictionary[] layers = ThemeManager.DictionariesFor(SlateTheme.Light, highContrast: false);
            for (int index = 0; index < layers.Length; index++)
            {
                shell.Resources.MergedDictionaries.Insert(index, layers[index]);
            }
            shell.WindowStartupLocation = WindowStartupLocation.Manual;
            shell.Left = -20_000;
            shell.Top = -20_000;
            shell.ShowActivated = false;
            shell.ShowInTaskbar = false;
            workspace = new WorkspaceViewModel(
                session,
                fixture.Root,
                () => [],
                _ => { },
                startInteractionBackgroundWork: true,
                preferencesStore: new AppPreferencesStore(Path.Combine(fixture.Root, "preferences.json")));
            SetProperty(lifecycle, nameof(VaultLifecycleViewModel.Workspace), workspace);
            SetProperty(lifecycle, nameof(VaultLifecycleViewModel.IsVaultOpen), true);
            shell.Show();
            PumpedDispatcher.Drain();

            // A Files selection shows the note; the client waits for its editor.
            workspace.OpenPath("note.md", fromSelection: true);
            WorkspaceTabViewModel? tab = null;
            Assert.True(
                PumpedDispatcher.PumpUntil(() =>
                {
                    tab = workspace.ActiveGroup.ActiveTab;
                    return tab is { Path: "note.md" }
                        && Descendants<SlateTextEditor>(shell).Any(editor => ReferenceEquals(editor.DataContext, tab) && editor.IsVisible);
                }),
                "the note's editor never showed");
            WalkAutomationTree(shell);

            // The Editor menu, expanded, and its Toggle Reading Mode item invoked. It sits under
            // the logo (DS-13), so the logo opens first.
            MenuItem logo = Assert.Single(
                Descendants<MenuItem>(shell),
                item => AutomationProperties.GetAutomationId(item) == "AppMenu");
            ((IExpandCollapseProvider)UIElementAutomationPeer.CreatePeerForElement(logo)
                .GetPattern(PatternInterface.ExpandCollapse)).Expand();
            PumpedDispatcher.Drain();
            MenuItem editorMenu = Assert.Single(
                logo.Items.OfType<MenuItem>(),
                item => AutomationProperties.GetAutomationId(item) == "EditorMenu");
            ((IExpandCollapseProvider)UIElementAutomationPeer.CreatePeerForElement(editorMenu)
                .GetPattern(PatternInterface.ExpandCollapse)).Expand();
            PumpedDispatcher.Drain();
            MenuItem toggle = Assert.Single(
                editorMenu.Items.OfType<MenuItem>(),
                item => AutomationProperties.GetAutomationId(item) == "EditorToggleReadingModeMenuItem");
            ((IInvokeProvider)UIElementAutomationPeer.CreatePeerForElement(toggle)
                .GetPattern(PatternInterface.Invoke)).Invoke();

            ReadingSurface? surface = null;
            bool arrived = PumpedDispatcher.PumpUntil(
                () =>
                {
                    WalkAutomationTree(shell);
                    surface = Descendants<ReadingSurface>(shell)
                        .SingleOrDefault(candidate => ReferenceEquals(candidate.DataContext, tab) && candidate.IsVisible);
                    return surface is not null && HasPeer(surface, "math") && HasPeer(surface, "diagram");
                },
                TimeSpan.FromSeconds(60));
            Assert.True(
                arrived,
                "the note's math and diagram never reached the reading surface; it reads: "
                + (surface is null ? "<no surface shown>" : UiaText(surface)));
            Assert.DoesNotContain("Loading reading view", UiaText(surface!), StringComparison.Ordinal);
            ReadingContentViewModel model = Assert.IsType<ReadingContentViewModel>(tab!.Reading);
            Assert.False(model.RefreshInFlight);
            Assert.False(model.LastRefreshFailed);
            Assert.False(model.PublishedFailureNotice);
        }
        finally
        {
            workspace?.Panels.Shutdown();
            SetProperty(lifecycle, nameof(VaultLifecycleViewModel.IsVaultOpen), false);
            SetProperty(lifecycle, nameof(VaultLifecycleViewModel.Workspace), null);
            shell.Close();
            workspace?.Dispose();
        }
    }, TimeSpan.FromSeconds(120), "The reading shell fixture timed out.");

    /// <summary>
    /// Plan 47 CB-46 (#1999): the reader switches a long note to the editor
    /// and back to reading mode, then moves to an editor tab before the
    /// switch's projection lands. The group's one reading surface drops the
    /// note's model, the return takes the fast path with no refresh, and a
    /// later return through another reading tab rebuilds the note: none of
    /// it says the 2,000-block notice again.
    /// </summary>
    [Fact]
    public void ASwitchLeftForAnotherTabBeforeItLandsSaysNoNoticeOnTheReturns() => StaThread.RunPumped(() =>
    {
        using FixtureVault fixture = FixtureVault.Create(0, "reading-shell-notice-left");
        var longNote = new System.Text.StringBuilder();
        for (int i = 0; i < ReadingContentViewModel.MaximumRenderedBlocks + 100; i++)
        {
            longNote.Append("Block ").Append(i).Append(".\n\n");
        }
        File.WriteAllText(Path.Combine(fixture.Root, "long.md"), longNote.ToString());
        File.WriteAllText(Path.Combine(fixture.Root, "other.md"), "# Other\n\nA short note.\n");
        File.WriteAllText(Path.Combine(fixture.Root, "short.md"), "# Short\n\nAn editor tab.\n");
        using VaultSession session = VaultSession.OpenFilesystem(fixture.Root);
        using (var cancel = new CancelToken())
        {
            session.ScanInitial(cancel);
        }
        RuntimeHelpers.RunClassConstructor(typeof(Application).TypeHandle);
        var shell = new MainWindow();
        var lifecycle = Assert.IsType<VaultLifecycleViewModel>(shell.DataContext);
        WorkspaceViewModel? workspace = null;
        var announced = new List<A11yEvent>();
        using var gate = new System.Threading.ManualResetEventSlim(false);
        try
        {
            FieldInfo placement = typeof(MainWindow).GetField("_windowPlacement", BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new Xunit.Sdk.XunitException("MainWindow no longer holds its placement in _windowPlacement; "
                    + "the fact must not show the shell against the user's placement store.");
            placement.SetValue(shell, new WindowPlacementManager(shell, new WindowStateStore(Path.Combine(fixture.Root, "window-state.json"))));
            ResourceDictionary[] layers = ThemeManager.DictionariesFor(SlateTheme.Light, highContrast: false);
            for (int index = 0; index < layers.Length; index++)
            {
                shell.Resources.MergedDictionaries.Insert(index, layers[index]);
            }
            shell.WindowStartupLocation = WindowStartupLocation.Manual;
            shell.Left = -20_000;
            shell.Top = -20_000;
            shell.ShowActivated = false;
            shell.ShowInTaskbar = false;
            workspace = new WorkspaceViewModel(
                session,
                fixture.Root,
                () => [],
                item =>
                {
                    lock (announced)
                    {
                        announced.Add(item);
                    }
                },
                startInteractionBackgroundWork: true,
                preferencesStore: new AppPreferencesStore(Path.Combine(fixture.Root, "preferences.json")));
            SetProperty(lifecycle, nameof(VaultLifecycleViewModel.Workspace), workspace);
            SetProperty(lifecycle, nameof(VaultLifecycleViewModel.IsVaultOpen), true);
            shell.Show();
            PumpedDispatcher.Drain();

            // The long note in reading mode says its notice once.
            WorkspaceTabViewModel longTab = OpenTab(workspace, "long.md");
            longTab.ToggleViewMode();
            ReadingContentViewModel reading = Assert.IsType<ReadingContentViewModel>(longTab.Reading);
            int completed = 0;
            reading.ProjectionCompleted += () => completed++;
            Assert.True(
                PumpedDispatcher.PumpUntil(() => Settled(reading) && Notices(announced) == 1, TimeSpan.FromSeconds(60)),
                "the long note's first projection never said its notice");
            ReadingSurface surface = Assert.Single(
                Descendants<ReadingSurface>(shell),
                candidate => ReferenceEquals(candidate.Model, reading));

            // Another note in reading mode, and a note left in the editor.
            WorkspaceTabViewModel otherTab = OpenTab(workspace, "other.md");
            otherTab.ToggleViewMode();
            ReadingContentViewModel other = Assert.IsType<ReadingContentViewModel>(otherTab.Reading);
            Assert.True(
                PumpedDispatcher.PumpUntil(() => ReferenceEquals(surface.Model, other) && Settled(other), TimeSpan.FromSeconds(60)),
                "premise: the group's tabs share one reading surface");
            WorkspaceTabViewModel shortTab = OpenTab(workspace, "short.md");
            Assert.Null(shortTab.Reading);
            Assert.True(
                PumpedDispatcher.PumpUntil(() => surface.Model is null),
                "premise: an editor tab with no reading model leaves the surface without one");

            // Back to the long note: the tab's rebuild, which says nothing.
            int before = completed;
            workspace.ActiveGroup.ActiveTab = longTab;
            Assert.True(
                PumpedDispatcher.PumpUntil(
                    () => ReferenceEquals(surface.Model, reading) && completed > before && Settled(reading),
                    TimeSpan.FromSeconds(60)),
                "the long note's rebuild on the return never completed");
            Assert.Equal(1, Notices(announced));

            // To the editor and back to reading mode, the switch's refresh held
            // in its fetch, and a move to the editor tab before it lands.
            object? shown = reading.Document;
            int cancelled = reading.FetchesCancelledForTests;
            reading.FetchFaultForTests = () =>
            {
                _ = gate.Wait(TimeSpan.FromSeconds(30));
                return null;
            };
            longTab.ToggleViewMode();
            longTab.ToggleViewMode();
            Assert.True(reading.RefreshInFlight, "premise: the switch's refresh is in flight");
            workspace.ActiveGroup.ActiveTab = shortTab;
            Assert.True(
                PumpedDispatcher.PumpUntil(() => surface.Model is null),
                "the move to the editor tab never left the surface");
            gate.Set();
            Assert.True(
                PumpedDispatcher.PumpUntil(() => reading.FetchesCancelledForTests > cancelled),
                "premise: the move did not retire the switch's refresh");
            reading.FetchFaultForTests = null;
            PumpedDispatcher.Drain();

            // The return takes the fast path: the same complete projection, and
            // no refresh.
            workspace.ActiveGroup.ActiveTab = longTab;
            Assert.True(
                PumpedDispatcher.PumpUntil(() => ReferenceEquals(surface.Model, reading)),
                "the return never rebound the long note");
            Assert.Same(shown, reading.Document);
            Assert.False(reading.RefreshInFlight, "premise: the return took the fast path");
            Assert.Equal(1, Notices(announced));

            // A return through the other reading tab rebuilds the long note: the
            // tab's rebuild, which says nothing once the notice was heard.
            workspace.ActiveGroup.ActiveTab = otherTab;
            Assert.True(
                PumpedDispatcher.PumpUntil(() => ReferenceEquals(surface.Model, other) && Settled(other), TimeSpan.FromSeconds(60)),
                "the other note never came back");
            before = completed;
            workspace.ActiveGroup.ActiveTab = longTab;
            Assert.True(
                PumpedDispatcher.PumpUntil(
                    () => ReferenceEquals(surface.Model, reading) && completed > before && Settled(reading),
                    TimeSpan.FromSeconds(60)),
                "the long note's rebuild on the second return never completed");
            Assert.Equal(1, Notices(announced));
        }
        finally
        {
            gate.Set();
            workspace?.Panels.Shutdown();
            SetProperty(lifecycle, nameof(VaultLifecycleViewModel.IsVaultOpen), false);
            SetProperty(lifecycle, nameof(VaultLifecycleViewModel.Workspace), null);
            shell.Close();
            workspace?.Dispose();
        }
    }, TimeSpan.FromSeconds(180), "The reading shell notice fixture timed out.");

    /// <summary>
    /// Plan 47 CB-46 (#1999): a reading tab the reader comes back to through
    /// the group's fast path follows edits to its note. The note is in
    /// reading mode beside an editor pane on the same note, opened with Split
    /// Right. The reader moves to an editor tab and back, and the return
    /// shows the complete projection without a rebuild. An edit in the other
    /// pane then reaches the reading view, and so does an edit made there
    /// while the reading tab was hidden, once the reader comes back. The
    /// hidden tab neither observes its buffer nor projects, and the reader's
    /// caret stays on its paragraph through each re-projection.
    /// </summary>
    [Fact]
    public void AReadingTabBackThroughTheFastPathFollowsEditsToItsNote() => StaThread.RunPumped(() =>
    {
        using FixtureVault fixture = FixtureVault.Create(0, "reading-shell-fast-path-edits");
        File.WriteAllText(Path.Combine(fixture.Root, "note.md"), "# Note\n\nFirst paragraph.\n\nSecond paragraph.\n");
        File.WriteAllText(Path.Combine(fixture.Root, "short.md"), "# Short\n\nAn editor tab.\n");
        using VaultSession session = VaultSession.OpenFilesystem(fixture.Root);
        using (var cancel = new CancelToken())
        {
            session.ScanInitial(cancel);
        }
        RuntimeHelpers.RunClassConstructor(typeof(Application).TypeHandle);
        var shell = new MainWindow();
        var lifecycle = Assert.IsType<VaultLifecycleViewModel>(shell.DataContext);
        WorkspaceViewModel? workspace = null;
        using var gate = new System.Threading.ManualResetEventSlim(false);
        try
        {
            FieldInfo placement = typeof(MainWindow).GetField("_windowPlacement", BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new Xunit.Sdk.XunitException("MainWindow no longer holds its placement in _windowPlacement; "
                    + "the fact must not show the shell against the user's placement store.");
            placement.SetValue(shell, new WindowPlacementManager(shell, new WindowStateStore(Path.Combine(fixture.Root, "window-state.json"))));
            ResourceDictionary[] layers = ThemeManager.DictionariesFor(SlateTheme.Light, highContrast: false);
            for (int index = 0; index < layers.Length; index++)
            {
                shell.Resources.MergedDictionaries.Insert(index, layers[index]);
            }
            shell.WindowStartupLocation = WindowStartupLocation.Manual;
            shell.Left = -20_000;
            shell.Top = -20_000;
            shell.ShowActivated = false;
            shell.ShowInTaskbar = false;
            workspace = new WorkspaceViewModel(
                session,
                fixture.Root,
                () => [],
                _ => { },
                startInteractionBackgroundWork: true,
                preferencesStore: new AppPreferencesStore(Path.Combine(fixture.Root, "preferences.json")));
            SetProperty(lifecycle, nameof(VaultLifecycleViewModel.Workspace), workspace);
            SetProperty(lifecycle, nameof(VaultLifecycleViewModel.IsVaultOpen), true);
            shell.Show();
            PumpedDispatcher.Drain();

            // An editor tab, and the note in reading mode beside it in the same
            // group.
            WorkspaceTabViewModel shortTab = OpenTab(workspace, "short.md");
            WorkspaceTabViewModel noteTab = OpenTab(workspace, "note.md");
            WorkspaceGroupViewModel group = workspace.ActiveGroup;
            noteTab.ToggleViewMode();
            ReadingContentViewModel reading = Assert.IsType<ReadingContentViewModel>(noteTab.Reading);
            Assert.True(
                PumpedDispatcher.PumpUntil(() => Settled(reading), TimeSpan.FromSeconds(60)),
                "the note's first projection never completed");

            // Split Right opens the same note in an editor pane beside it.
            workspace.SplitRightCommand.Execute(null);
            WorkspaceTabViewModel? peer = null;
            Assert.True(
                PumpedDispatcher.PumpUntil(() =>
                    (peer = workspace.Groups
                        .Where(other => !ReferenceEquals(other, group))
                        .Select(other => other.ActiveTab)
                        .SingleOrDefault()) is { Path: "note.md", EditorDocument: not null }),
                "Split Right never opened the note in a second pane");
            var peerText = peer!.EditorDocument!;
            ReadingSurface? found = null;
            Assert.True(
                PumpedDispatcher.PumpUntil(
                    () => (found = SurfaceOf(shell, reading)) is not null && Settled(reading),
                    TimeSpan.FromSeconds(60)),
                "the note's reading view never showed beside the split");
            ReadingSurface surface = Assert.IsType<ReadingSurface>(found);

            // The reader moves to the editor tab and back: the group's surface
            // shows the note's complete projection again without a rebuild.
            object? shown = reading.Document;
            group.ActiveTab = shortTab;
            Assert.True(
                PumpedDispatcher.PumpUntil(() => surface.Model is null),
                "the move to the editor tab never left the surface");
            group.ActiveTab = noteTab;
            Assert.True(
                PumpedDispatcher.PumpUntil(() => ReferenceEquals(surface.Model, reading)),
                "the return never rebound the note");
            Assert.Same(shown, reading.Document);
            Assert.False(reading.RefreshInFlight, "premise: the return took the fast path");

            // An edit in the other pane reaches the reading view, and the
            // reader's caret stays on its paragraph.
            surface.CaretPosition = At(surface.Document, "Second paragraph");
            peerText.Insert(peerText.TextLength, "\nAn edit after the return.\n");
            Assert.True(
                PumpedDispatcher.PumpUntil(
                    () => UiaText(surface).Contains("An edit after the return", StringComparison.Ordinal) && Settled(reading),
                    TimeSpan.FromSeconds(30)),
                "the reading view never showed the other pane's edit after the fast-path return; it reads: "
                + UiaText(surface));
            Assert.True(CaretIn(surface, "Second paragraph"), "the re-projection moved the reader's caret off its paragraph");

            // An edit made there while the reading tab is hidden: the hidden tab
            // neither observes its buffer nor projects, and the return through
            // the fast path shows the edit, the refresh held in its fetch until
            // the return is seen keeping the shown projection.
            shown = reading.Document;
            group.ActiveTab = shortTab;
            Assert.True(
                PumpedDispatcher.PumpUntil(() => surface.Model is null),
                "the second move to the editor tab never left the surface");
            peerText.Insert(peerText.TextLength, "\nAn edit while the tab was hidden.\n");
            PumpedDispatcher.Drain();
            Assert.False(reading.ObservesEditorForTests, "the hidden reading tab observes its buffer");
            Assert.False(reading.RefreshInFlight, "the hidden reading tab projected in the background");
            reading.FetchFaultForTests = () =>
            {
                _ = gate.Wait(TimeSpan.FromSeconds(30));
                return null;
            };
            group.ActiveTab = noteTab;
            Assert.True(
                PumpedDispatcher.PumpUntil(() => ReferenceEquals(surface.Model, reading)),
                "the second return never rebound the note");
            Assert.Same(shown, reading.Document);
            gate.Set();
            reading.FetchFaultForTests = null;
            Assert.True(
                PumpedDispatcher.PumpUntil(
                    () => UiaText(surface).Contains("An edit while the tab was hidden", StringComparison.Ordinal) && Settled(reading),
                    TimeSpan.FromSeconds(30)),
                "the reading view never showed the edit made while the tab was hidden; it reads: "
                + UiaText(surface));
            Assert.True(CaretIn(surface, "Second paragraph"), "the return's re-projection moved the reader's caret off its paragraph");
            Assert.True(reading.ObservesEditorForTests, "the return left the reading tab without its buffer observer");
        }
        finally
        {
            gate.Set();
            workspace?.Panels.Shutdown();
            SetProperty(lifecycle, nameof(VaultLifecycleViewModel.IsVaultOpen), false);
            SetProperty(lifecycle, nameof(VaultLifecycleViewModel.Workspace), null);
            shell.Close();
            workspace?.Dispose();
        }
    }, TimeSpan.FromSeconds(180), "The reading shell fast-path edit fixture timed out.");

    /// <summary>
    /// Plan 47 CB-46 (#1999, Codex round 2): Split Right mounts the group's
    /// view again with the same tab shown, and the reader has not left the
    /// tab. The reader takes a long note to the editor and back to reading
    /// mode, and the split runs while the switch's fetch is held. The
    /// old reading view lets go of the note and a new one rebuilds it, and
    /// that rebuild answers the reader's switch: the notice is said again.
    /// </summary>
    [Fact]
    public void ASplitBeforeTheSwitchLandsStillSaysTheNotice() => StaThread.RunPumped(() =>
    {
        using FixtureVault fixture = FixtureVault.Create(0, "reading-shell-notice-split");
        File.WriteAllText(Path.Combine(fixture.Root, "long.md"), LongNote());
        using VaultSession session = VaultSession.OpenFilesystem(fixture.Root);
        using (var cancel = new CancelToken())
        {
            session.ScanInitial(cancel);
        }
        var announced = new List<A11yEvent>();
        using var gate = new System.Threading.ManualResetEventSlim(false);
        (MainWindow shell, VaultLifecycleViewModel lifecycle, WorkspaceViewModel workspace) =
            ShowShell(fixture.Root, session, announced);
        try
        {
            WorkspaceTabViewModel longTab = OpenTab(workspace, "long.md");
            ReadingContentViewModel reading = ToReadingModeHeardOnce(longTab, announced);
            int completed = 0;
            reading.ProjectionCompleted += () => completed++;
            ReadingSurface? before = null;
            Assert.True(
                PumpedDispatcher.PumpUntil(() => (before = SurfaceOf(shell, reading)) is not null),
                "the long note's reading view never showed");

            SwitchBackToReadingWithTheFetchHeld(longTab, reading, gate, edit: false);

            // Split Right while the switch's fetch is held: the long note stays
            // its group's shown tab, and the group's view is mounted again.
            int built = completed;
            workspace.SplitRightCommand.Execute(null);
            ReadingSurface? after = null;
            Assert.True(
                PumpedDispatcher.PumpUntil(
                    () => (after = SurfaceOf(shell, reading)) is not null && !ReferenceEquals(after, before),
                    TimeSpan.FromSeconds(30)),
                "premise: the split did not mount the long note's reading view again");
            // Premise: the old reading view let go of the note.
            Assert.NotSame(reading, before!.Model);
            Assert.Same(longTab, workspace.Groups.Single(group => group.Tabs.Contains(longTab)).ActiveTab);

            // The fetch goes on, and the new view's rebuild completes.
            reading.FetchFaultForTests = null;
            gate.Set();
            Assert.True(
                PumpedDispatcher.PumpUntil(() => completed > built && Settled(reading), TimeSpan.FromSeconds(60)),
                "the long note's rebuild in the new reading view never completed");
            Assert.Equal(2, Notices(announced));
        }
        finally
        {
            gate.Set();
            CloseShell(shell, lifecycle, workspace);
        }
    }, TimeSpan.FromSeconds(180), "The reading shell split notice fixture timed out.");

    /// <summary>
    /// Plan 47 CB-46 (#1999, Codex round 2): closing the other pane collapses
    /// the split and mounts the long note's group again with its tab still
    /// shown, which is no leave either. The note is in reading mode beside an
    /// editor pane on it. The reader goes to the editor and back to reading
    /// mode, and the other pane closes while the switch's fetch is held. The
    /// rebuild in the view mounted again answers the switch: the notice is
    /// said again.
    /// </summary>
    [Fact]
    public void ACollapseBeforeTheSwitchLandsStillSaysTheNotice() => StaThread.RunPumped(() =>
    {
        using FixtureVault fixture = FixtureVault.Create(0, "reading-shell-notice-collapse");
        File.WriteAllText(Path.Combine(fixture.Root, "long.md"), LongNote());
        using VaultSession session = VaultSession.OpenFilesystem(fixture.Root);
        using (var cancel = new CancelToken())
        {
            session.ScanInitial(cancel);
        }
        var announced = new List<A11yEvent>();
        using var gate = new System.Threading.ManualResetEventSlim(false);
        (MainWindow shell, VaultLifecycleViewModel lifecycle, WorkspaceViewModel workspace) =
            ShowShell(fixture.Root, session, announced);
        try
        {
            WorkspaceTabViewModel longTab = OpenTab(workspace, "long.md");
            ReadingContentViewModel reading = ToReadingModeHeardOnce(longTab, announced);
            int completed = 0;
            reading.ProjectionCompleted += () => completed++;

            // Split Right: the long note in reading mode beside an editor pane on it.
            workspace.SplitRightCommand.Execute(null);
            WorkspaceGroupViewModel? other = null;
            Assert.True(
                PumpedDispatcher.PumpUntil(() =>
                    (other = workspace.Groups.SingleOrDefault(group => !group.Tabs.Contains(longTab)))
                        is { ActiveTab: { Path: "long.md" } }),
                "Split Right never opened the note in a second pane");
            ReadingSurface? before = null;
            Assert.True(
                PumpedDispatcher.PumpUntil(
                    () => (before = SurfaceOf(shell, reading)) is not null && Settled(reading),
                    TimeSpan.FromSeconds(60)),
                "the long note's reading view never showed beside the split");
            Assert.Equal(1, Notices(announced));

            SwitchBackToReadingWithTheFetchHeld(longTab, reading, gate, edit: false);

            // The other pane closes while the switch's fetch is held: the split
            // collapses, and the long note's group is mounted again with the
            // note still its shown tab.
            workspace.SelectGroupFromKeyboardFocus(other!);
            Assert.Same(other, workspace.ActiveGroup);
            int built = completed;
            workspace.ClosePaneCommand.Execute(null);
            ReadingSurface? after = null;
            Assert.True(
                PumpedDispatcher.PumpUntil(
                    () => workspace.Groups.Count == 1
                        && (after = SurfaceOf(shell, reading)) is not null
                        && !ReferenceEquals(after, before),
                    TimeSpan.FromSeconds(30)),
                "premise: the collapse did not mount the long note's reading view again");
            // Premise: the old reading view let go of the note.
            Assert.NotSame(reading, before!.Model);
            Assert.Same(longTab, workspace.ActiveGroup.ActiveTab);

            // The fetch goes on, and the rebuild in the view mounted again completes.
            reading.FetchFaultForTests = null;
            gate.Set();
            Assert.True(
                PumpedDispatcher.PumpUntil(() => completed > built && Settled(reading), TimeSpan.FromSeconds(60)),
                "the long note's rebuild after the collapse never completed");
            Assert.Equal(2, Notices(announced));
        }
        finally
        {
            gate.Set();
            CloseShell(shell, lifecycle, workspace);
        }
    }, TimeSpan.FromSeconds(180), "The reading shell collapse notice fixture timed out.");

    /// <summary>
    /// Plan 47 CB-46 (#1999, Codex round 2): the reader switches a long note
    /// back to reading mode and goes back to the editor before the switch's
    /// projection lands. The projection still completes, in the editor, and
    /// says nothing: the reader left reading mode, so the ask went. A later
    /// switch over the note as that projection built it builds nothing and
    /// says nothing, as before.
    /// </summary>
    [Fact]
    public void ABackToTheEditorBeforeTheSwitchLandsSaysNoNotice() => StaThread.RunPumped(() =>
    {
        using FixtureVault fixture = FixtureVault.Create(0, "reading-shell-notice-editor");
        File.WriteAllText(Path.Combine(fixture.Root, "long.md"), LongNote());
        using VaultSession session = VaultSession.OpenFilesystem(fixture.Root);
        using (var cancel = new CancelToken())
        {
            session.ScanInitial(cancel);
        }
        var announced = new List<A11yEvent>();
        using var gate = new System.Threading.ManualResetEventSlim(false);
        (MainWindow shell, VaultLifecycleViewModel lifecycle, WorkspaceViewModel workspace) =
            ShowShell(fixture.Root, session, announced);
        try
        {
            WorkspaceTabViewModel longTab = OpenTab(workspace, "long.md");
            ReadingContentViewModel reading = ToReadingModeHeardOnce(longTab, announced);
            int completed = 0;
            reading.ProjectionCompleted += () => completed++;

            // An edit of the reader's own while in the editor, so the switch
            // builds the projection again rather than finding it unchanged.
            SwitchBackToReadingWithTheFetchHeld(longTab, reading, gate, edit: true);

            // Back to the editor before the switch's projection lands; the
            // switch's refresh is still in flight there.
            int built = completed;
            longTab.ToggleViewMode();
            Assert.False(longTab.IsReadingMode);
            Assert.True(reading.RefreshInFlight, "premise: going back to the editor retired the switch's refresh");
            reading.FetchFaultForTests = null;
            gate.Set();
            Assert.True(
                PumpedDispatcher.PumpUntil(() => completed > built && Settled(reading), TimeSpan.FromSeconds(60)),
                "the switch's projection never completed in the editor");
            Assert.Equal(1, Notices(announced));

            // Back to reading mode over the note as that projection built it.
            longTab.ToggleViewMode();
            Assert.True(
                PumpedDispatcher.PumpUntil(() => Settled(reading), TimeSpan.FromSeconds(60)),
                "the switch back to reading mode never settled");
            Assert.Equal(1, Notices(announced));
        }
        finally
        {
            gate.Set();
            CloseShell(shell, lifecycle, workspace);
        }
    }, TimeSpan.FromSeconds(180), "The reading shell editor notice fixture timed out.");

    /// <summary>Opens a note in a new tab of the active group and returns
    /// the tab once it is the active one.</summary>
    private static WorkspaceTabViewModel OpenTab(WorkspaceViewModel workspace, string path)
    {
        workspace.OpenPath(path, WorkspaceOpenTarget.NewTab);
        WorkspaceTabViewModel? tab = null;
        Assert.True(
            PumpedDispatcher.PumpUntil(() => (tab = workspace.ActiveGroup.ActiveTab) is { } active
                && string.Equals(active.Path, path, StringComparison.Ordinal)),
            $"{path} never opened");
        return tab!;
    }

    /// <summary>The model shows a complete projection and no refresh is
    /// live.</summary>
    private static bool Settled(ReadingContentViewModel model) =>
        model.ProjectionComplete && !model.RefreshInFlight;

    /// <summary>How many times the 2,000-block notice was said.</summary>
    private static int Notices(List<A11yEvent> announced)
    {
        lock (announced)
        {
            return announced.Count(item => SlateUniffiMethods.A11yRender(item).Text.Contains(
                "first 2,000 blocks", StringComparison.Ordinal));
        }
    }

    /// <summary>The one shown reading surface bound to <paramref name="model"/>,
    /// or null while there is none or more than one.</summary>
    private static ReadingSurface? SurfaceOf(DependencyObject root, ReadingContentViewModel model) =>
        Descendants<ReadingSurface>(root).Where(candidate => ReferenceEquals(candidate.Model, model)).ToList()
            is [ReadingSurface only] ? only : null;

    /// <summary>A position inside the first run of the reading view that holds
    /// <paramref name="text"/>.</summary>
    private static TextPointer At(FlowDocument document, string text)
    {
        for (TextPointer? at = document.ContentStart; at is not null; at = at.GetNextContextPosition(LogicalDirection.Forward))
        {
            if (at.GetPointerContext(LogicalDirection.Forward) == TextPointerContext.Text)
            {
                int index = at.GetTextInRun(LogicalDirection.Forward).IndexOf(text, StringComparison.Ordinal);
                if (index >= 0)
                {
                    return at.GetPositionAtOffset(index + 1)
                        ?? throw new Xunit.Sdk.XunitException($"the reading view's run of {text} has no inner position");
                }
            }
        }
        throw new Xunit.Sdk.XunitException($"the reading view does not show {text}");
    }

    /// <summary>The reader's caret sits in the paragraph that holds
    /// <paramref name="text"/>.</summary>
    private static bool CaretIn(ReadingSurface surface, string text) =>
        surface.CaretPosition.Paragraph is { } paragraph
        && new TextRange(paragraph.ContentStart, paragraph.ContentEnd).Text.Contains(text, StringComparison.Ordinal);

    /// <summary>Plan 47 CB-46: a note past the 2,000-block ceiling, one
    /// paragraph a block.</summary>
    private static string LongNote()
    {
        var text = new System.Text.StringBuilder();
        for (int i = 0; i < ReadingContentViewModel.MaximumRenderedBlocks + 100; i++)
        {
            text.Append("Block ").Append(i).Append(".\n\n");
        }
        return text.ToString();
    }

    /// <summary>The real MainWindow over a workspace with production
    /// scheduling, shown off screen and never activated, as the facts above
    /// show it; every announcement lands in <paramref name="announced"/>.</summary>
    private static (MainWindow Shell, VaultLifecycleViewModel Lifecycle, WorkspaceViewModel Workspace) ShowShell(
        string root,
        VaultSession session,
        List<A11yEvent> announced)
    {
        RuntimeHelpers.RunClassConstructor(typeof(Application).TypeHandle);
        var shell = new MainWindow();
        var lifecycle = Assert.IsType<VaultLifecycleViewModel>(shell.DataContext);
        FieldInfo placement = typeof(MainWindow).GetField("_windowPlacement", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new Xunit.Sdk.XunitException("MainWindow no longer holds its placement in _windowPlacement; "
                + "the fact must not show the shell against the user's placement store.");
        placement.SetValue(shell, new WindowPlacementManager(shell, new WindowStateStore(Path.Combine(root, "window-state.json"))));
        ResourceDictionary[] layers = ThemeManager.DictionariesFor(SlateTheme.Light, highContrast: false);
        for (int index = 0; index < layers.Length; index++)
        {
            shell.Resources.MergedDictionaries.Insert(index, layers[index]);
        }
        shell.WindowStartupLocation = WindowStartupLocation.Manual;
        shell.Left = -20_000;
        shell.Top = -20_000;
        shell.ShowActivated = false;
        shell.ShowInTaskbar = false;
        var workspace = new WorkspaceViewModel(
            session,
            root,
            () => [],
            item =>
            {
                lock (announced)
                {
                    announced.Add(item);
                }
            },
            startInteractionBackgroundWork: true,
            preferencesStore: new AppPreferencesStore(Path.Combine(root, "preferences.json")));
        SetProperty(lifecycle, nameof(VaultLifecycleViewModel.Workspace), workspace);
        SetProperty(lifecycle, nameof(VaultLifecycleViewModel.IsVaultOpen), true);
        shell.Show();
        PumpedDispatcher.Drain();
        return (shell, lifecycle, workspace);
    }

    /// <summary>The teardown the facts above run.</summary>
    private static void CloseShell(MainWindow shell, VaultLifecycleViewModel lifecycle, WorkspaceViewModel workspace)
    {
        workspace.Panels.Shutdown();
        SetProperty(lifecycle, nameof(VaultLifecycleViewModel.IsVaultOpen), false);
        SetProperty(lifecycle, nameof(VaultLifecycleViewModel.Workspace), null);
        shell.Close();
        workspace.Dispose();
    }

    /// <summary>Plan 47 CB-46: switches a long note's tab to reading mode and
    /// waits for its first projection, which says the notice once.</summary>
    private static ReadingContentViewModel ToReadingModeHeardOnce(WorkspaceTabViewModel tab, List<A11yEvent> announced)
    {
        tab.ToggleViewMode();
        ReadingContentViewModel reading = Assert.IsType<ReadingContentViewModel>(tab.Reading);
        Assert.True(
            PumpedDispatcher.PumpUntil(() => Settled(reading) && Notices(announced) == 1, TimeSpan.FromSeconds(60)),
            "the long note's first projection never said its notice");
        return reading;
    }

    /// <summary>Plan 47 CB-46: the reader takes a reading tab to the editor,
    /// adds a paragraph of their own at the top when <paramref name="edit"/>
    /// says so, and switches back to reading mode; the switch's refresh is
    /// held in its fetch until the gate opens.</summary>
    private static void SwitchBackToReadingWithTheFetchHeld(
        WorkspaceTabViewModel tab,
        ReadingContentViewModel reading,
        System.Threading.ManualResetEventSlim gate,
        bool edit)
    {
        tab.ToggleViewMode();
        if (edit)
        {
            tab.EditorDocument!.Insert(0, "The reader's own paragraph.\n\n");
        }
        reading.FetchFaultForTests = () =>
        {
            _ = gate.Wait(TimeSpan.FromSeconds(30));
            return null;
        };
        tab.ToggleViewMode();
        Assert.True(tab.IsReadingMode, "premise: the switch back to reading mode did not run");
        Assert.True(reading.RefreshInFlight, "premise: the switch's refresh is in flight");
    }

    /// <summary>A UIA client's walk of the window: every peer's name and
    /// children, as a client's descendant search asks for them.</summary>
    private static void WalkAutomationTree(UIElement root) =>
        Walk(UIElementAutomationPeer.CreatePeerForElement(root), 0);

    private static void Walk(AutomationPeer node, int depth)
    {
        if (depth > 40)
        {
            return;
        }
        _ = node.GetName();
        foreach (AutomationPeer child in node.GetChildren() ?? [])
        {
            Walk(child, depth + 1);
        }
    }

    private static bool HasPeer(ReadingSurface surface, string localizedControlType)
    {
        return Find(UIElementAutomationPeer.CreatePeerForElement(surface), 0);

        bool Find(AutomationPeer node, int depth)
        {
            if (depth > 12)
            {
                return false;
            }
            if (string.Equals(node.GetLocalizedControlType(), localizedControlType, StringComparison.Ordinal))
            {
                return true;
            }
            foreach (AutomationPeer child in node.GetChildren() ?? [])
            {
                if (Find(child, depth + 1))
                {
                    return true;
                }
            }
            return false;
        }
    }

    /// <summary>What a screen reader reads: the surface peer's Text pattern.</summary>
    private static string UiaText(ReadingSurface surface)
    {
        AutomationPeer peer = UIElementAutomationPeer.CreatePeerForElement(surface);
        var text = Assert.IsAssignableFrom<ITextProvider>(peer.GetPattern(PatternInterface.Text));
        return text.DocumentRange.GetText(-1);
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
            foreach (T descendant in Descendants<T>(child))
            {
                yield return descendant;
            }
        }
    }

    private static void SetProperty(object target, string name, object? value) =>
        (target.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance)
            ?? throw new InvalidOperationException($"Missing property: {name}"))
        .SetValue(target, value);
}
