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
        CancellationToken fact = StaThread.Current;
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
                _ = Parks.Hold(gate, fact);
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
        CancellationToken fact = StaThread.Current;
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
                _ = Parks.Hold(gate, fact);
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

    /// <summary>
    /// Plan 47 CB-46 PR 46-90 (#2248): Split Right mounts the long note's group
    /// again, and a new reading view rebuilds the note. The reader was on block
    /// 400, past the first chunk of 250 blocks. The rebuild puts the caret back
    /// on block 400 with its line in view, and when the reader comes back to
    /// the pane by Focus Pane Left, the keys land in the reading view and the
    /// line a screen reader reads at the caret is block 400's. The caret and
    /// the view went to the top of the note.
    /// </summary>
    [Fact]
    public void ASplitKeepsTheReadersPlace() => StaThread.RunPumped(() =>
    {
        using FixtureVault fixture = FixtureVault.Create(0, "reading-shell-place-split");
        File.WriteAllText(Path.Combine(fixture.Root, "long.md"), LongNote());
        using VaultSession session = OpenScanned(fixture.Root);
        var announced = new List<A11yEvent>();
        (MainWindow shell, VaultLifecycleViewModel lifecycle, WorkspaceViewModel workspace) =
            ShowShell(fixture.Root, session, announced);
        try
        {
            WorkspaceTabViewModel longTab = OpenTab(workspace, "long.md");
            ReadingContentViewModel reading = ToReadingModeHeardOnce(longTab, announced);
            int completed = 0;
            reading.ProjectionCompleted += () => completed++;
            ReadingSurface before = ShownSurface(shell, reading);
            PutCaretOn(before, "Block 400.");
            WorkspaceGroupViewModel first = workspace.ActiveGroup;

            int built = completed;
            using var letGo = new LetGoWatch(shell, before, reading);
            workspace.SplitRightCommand.Execute(null);
            ReadingSurface after = RebuiltSurface(shell, reading, before, letGo, () => completed > built);
            AssertPlaceKept(after, "Block 400.", "the split");

            // The reader comes back to the pane by its chord: the keys land in
            // the reading view, on the line they left.
            Assert.NotSame(first, workspace.ActiveGroup);
            workspace.FocusPaneLeftCommand.Execute(null);
            AssertKeysIn(after, "Focus Pane Left");
            Assert.Same(first, workspace.ActiveGroup);
            Assert.True(CaretIn(after, "Block 400."), $"the landing moved the caret to \"{CaretLine(after)}\"");
            Assert.Contains("Block 400.", LineAtCaret(after), StringComparison.Ordinal);
        }
        finally
        {
            CloseShell(shell, lifecycle, workspace);
        }
    }, TimeSpan.FromSeconds(180), "The reading shell split place fixture timed out.");

    /// <summary>
    /// Plan 47 CB-46 PR 46-90 (#2248): the long note in reading mode beside an
    /// editor pane on it, the reader on block 400. The other pane goes, by
    /// Close Pane or by closing its last tab: the split collapses, and a new
    /// reading view rebuilds the long note. The caret is back on block 400
    /// with its line in view. Close Pane lands the keys in the reading view,
    /// where a screen reader reads block 400's line. Where the keys go after a
    /// last tab's close is WPF's, not a landing, so that route checks the
    /// place alone.
    /// </summary>
    [Theory]
    [InlineData("Close Pane")]
    [InlineData("Close Tab")]
    public void ACollapseKeepsTheReadersPlace(string route) => StaThread.RunPumped(() =>
    {
        using FixtureVault fixture = FixtureVault.Create(0, $"reading-shell-place-{route.Replace(' ', '-')}");
        File.WriteAllText(Path.Combine(fixture.Root, "long.md"), LongNote());
        using VaultSession session = OpenScanned(fixture.Root);
        var announced = new List<A11yEvent>();
        (MainWindow shell, VaultLifecycleViewModel lifecycle, WorkspaceViewModel workspace) =
            ShowShell(fixture.Root, session, announced);
        try
        {
            WorkspaceTabViewModel longTab = OpenTab(workspace, "long.md");
            ReadingContentViewModel reading = ToReadingModeHeardOnce(longTab, announced);
            int completed = 0;
            reading.ProjectionCompleted += () => completed++;
            ReadingSurface original = ShownSurface(shell, reading);

            // Split Right: the long note in reading mode beside an editor pane
            // on it. The split mounts the reading view again.
            int split = completed;
            using var splitLetGo = new LetGoWatch(shell, original, reading);
            workspace.SplitRightCommand.Execute(null);
            ReadingSurface before = RebuiltSurface(shell, reading, original, splitLetGo, () => completed > split);
            WorkspaceGroupViewModel other = Assert.Single(workspace.Groups, group => !group.Tabs.Contains(longTab));
            PutCaretOn(before, "Block 400.");

            // The other pane goes: the split collapses and the long note's
            // group is mounted again.
            workspace.SelectGroupFromKeyboardFocus(other);
            Assert.Same(other, workspace.ActiveGroup);
            int built = completed;
            using var collapseLetGo = new LetGoWatch(shell, before, reading);
            if (route == "Close Pane")
            {
                workspace.ClosePaneCommand.Execute(null);
            }
            else
            {
                Assert.Single(other.Tabs);
                workspace.CloseActiveTabCommand.Execute(null);
            }
            ReadingSurface after = RebuiltSurface(shell, reading, before, collapseLetGo, () => completed > built);
            Assert.Single(workspace.Groups);
            AssertPlaceKept(after, "Block 400.", route);
            if (route == "Close Pane")
            {
                AssertKeysIn(after, "Close Pane");
                Assert.True(CaretIn(after, "Block 400."), $"the landing moved the caret to \"{CaretLine(after)}\"");
                Assert.Contains("Block 400.", LineAtCaret(after), StringComparison.Ordinal);
            }
        }
        finally
        {
            CloseShell(shell, lifecycle, workspace);
        }
    }, TimeSpan.FromSeconds(180), "The reading shell collapse place fixture timed out.");

    /// <summary>
    /// Plan 47 CB-46 PR 46-90 (#2248), the owner's call: a return to a reading
    /// tab through another reading tab rebuilds its note in the group's
    /// reading view, and the reader's place comes back with it: inside the
    /// first chunk (block 100), past it (block 400), and on the ceiling's
    /// notice after the last block shown. It went to the top of the note.
    /// </summary>
    [Theory]
    [InlineData("Block 100.", "first-chunk")]
    [InlineData("Block 400.", "past-first-chunk")]
    [InlineData("first 2,000 blocks", "ceiling-notice")]
    public void AReturnThroughAnotherReadingTabKeepsTheReadersPlace(string place, string label) => StaThread.RunPumped(() =>
    {
        using FixtureVault fixture = FixtureVault.Create(0, $"reading-shell-place-return-{label}");
        File.WriteAllText(Path.Combine(fixture.Root, "long.md"), LongNote());
        File.WriteAllText(Path.Combine(fixture.Root, "other.md"), "# Other note\n\nAnother paragraph.\n");
        using VaultSession session = OpenScanned(fixture.Root);
        var announced = new List<A11yEvent>();
        (MainWindow shell, VaultLifecycleViewModel lifecycle, WorkspaceViewModel workspace) =
            ShowShell(fixture.Root, session, announced);
        try
        {
            WorkspaceTabViewModel longTab = OpenTab(workspace, "long.md");
            ReadingContentViewModel reading = ToReadingModeHeardOnce(longTab, announced);
            int completed = 0;
            reading.ProjectionCompleted += () => completed++;
            PutCaretOn(ShownSurface(shell, reading), place);

            _ = ToAnotherReadingTab(workspace, shell, "other.md");

            int built = completed;
            workspace.ActiveGroup.ActiveTab = longTab;
            AssertPlaceKept(ReturnedSurface(shell, reading, () => completed > built), place, "the return");
        }
        finally
        {
            CloseShell(shell, lifecycle, workspace);
        }
    }, TimeSpan.FromSeconds(180), "The reading shell return place fixture timed out.");

    /// <summary>
    /// Plan 47 CB-46 PR 46-90 (#2248): a same-item reload of a hidden reading
    /// tab (the route a rescan's reload of a note changed outside Slate and a
    /// History restore's reload take) makes a new reading model for the tab,
    /// which keeps the reader's place as the tab keeps its folds. The return
    /// puts the caret back on block 400 with its line in view.
    /// </summary>
    [Fact]
    public void AReloadOfAHiddenReadingTabKeepsTheReadersPlace() => StaThread.RunPumped(() =>
    {
        using FixtureVault fixture = FixtureVault.Create(0, "reading-shell-place-reload");
        File.WriteAllText(Path.Combine(fixture.Root, "long.md"), LongNote());
        File.WriteAllText(Path.Combine(fixture.Root, "other.md"), "# Other note\n\nAnother paragraph.\n");
        using VaultSession session = OpenScanned(fixture.Root);
        var announced = new List<A11yEvent>();
        (MainWindow shell, VaultLifecycleViewModel lifecycle, WorkspaceViewModel workspace) =
            ShowShell(fixture.Root, session, announced);
        try
        {
            WorkspaceTabViewModel longTab = OpenTab(workspace, "long.md");
            ReadingContentViewModel reading = ToReadingModeHeardOnce(longTab, announced);
            PutCaretOn(ShownSurface(shell, reading), "Block 400.");
            _ = ToAnotherReadingTab(workspace, shell, "other.md");

            longTab.ReloadKeepingQueuedSave();
            ReadingContentViewModel reloaded = Assert.IsType<ReadingContentViewModel>(longTab.Reading);
            Assert.NotSame(reading, reloaded);
            int completed = 0;
            reloaded.ProjectionCompleted += () => completed++;

            int built = completed;
            workspace.ActiveGroup.ActiveTab = longTab;
            AssertPlaceKept(ReturnedSurface(shell, reloaded, () => completed > built), "Block 400.", "the return after the reload");
        }
        finally
        {
            CloseShell(shell, lifecycle, workspace);
        }
    }, TimeSpan.FromSeconds(180), "The reading shell reload place fixture timed out.");

    /// <summary>
    /// Plan 47 CB-46 PR 46-90 (#2248, the red team's finding 4): a same-item
    /// reload of the shown long note while the loading placeholder shows (a
    /// second reload before the first one's projection arrives) has no merged
    /// note to take CB-26's anchor from. The place the view leaves, the first
    /// reload's anchor still waiting, goes to the tab's next model, and the
    /// caret comes back on block 400. It went to the top of the note.
    /// </summary>
    [Fact]
    public void AReloadWhileTheLoadingPlaceholderShowsKeepsTheReadersPlace() => StaThread.RunPumped(() =>
    {
        using FixtureVault fixture = FixtureVault.Create(0, "reading-shell-place-placeholder");
        File.WriteAllText(Path.Combine(fixture.Root, "long.md"), LongNote());
        using VaultSession session = OpenScanned(fixture.Root);
        var announced = new List<A11yEvent>();
        (MainWindow shell, VaultLifecycleViewModel lifecycle, WorkspaceViewModel workspace) =
            ShowShell(fixture.Root, session, announced);
        try
        {
            WorkspaceTabViewModel longTab = OpenTab(workspace, "long.md");
            ReadingContentViewModel reading = ToReadingModeHeardOnce(longTab, announced);
            ReadingSurface surface = ShownSurface(shell, reading);
            PutCaretOn(surface, "Block 400.");

            longTab.ReloadKeepingQueuedSave();
            Assert.False(surface.ShowsSearchableContent, "premise: the first reload left no loading placeholder");
            longTab.ReloadKeepingQueuedSave();
            ReadingContentViewModel reloaded = Assert.IsType<ReadingContentViewModel>(longTab.Reading);
            Assert.NotSame(reading, reloaded);
            Assert.Same(surface, ShownSurface(shell, reloaded));
            AssertPlaceKept(surface, "Block 400.", "the second reload");
        }
        finally
        {
            CloseShell(shell, lifecycle, workspace);
        }
    }, TimeSpan.FromSeconds(180), "The reading shell placeholder place fixture timed out.");

    /// <summary>
    /// Plan 47 CB-46 PR 46-90 (#2248): a hidden reading tab's note shrinks to
    /// 100 blocks, below the reader's place on block 400, and is reloaded. The
    /// place's block is gone, so the return puts the caret at the note's end,
    /// as CB-26 decided for a reload whose anchor's block never arrived (the
    /// merge judge's M3), never at the top and never past the note.
    /// </summary>
    [Fact]
    public void AReturnToANoteThatShrankBelowThePlaceGoesToItsEnd() => StaThread.RunPumped(() =>
    {
        using FixtureVault fixture = FixtureVault.Create(0, "reading-shell-place-shrink");
        File.WriteAllText(Path.Combine(fixture.Root, "long.md"), LongNote());
        File.WriteAllText(Path.Combine(fixture.Root, "other.md"), "# Other note\n\nAnother paragraph.\n");
        using VaultSession session = OpenScanned(fixture.Root);
        var announced = new List<A11yEvent>();
        (MainWindow shell, VaultLifecycleViewModel lifecycle, WorkspaceViewModel workspace) =
            ShowShell(fixture.Root, session, announced);
        try
        {
            WorkspaceTabViewModel longTab = OpenTab(workspace, "long.md");
            ReadingContentViewModel reading = ToReadingModeHeardOnce(longTab, announced);
            PutCaretOn(ShownSurface(shell, reading), "Block 400.");
            _ = ToAnotherReadingTab(workspace, shell, "other.md");

            File.WriteAllText(Path.Combine(fixture.Root, "long.md"), NoteOf(100, "Block"));
            longTab.ReloadKeepingQueuedSave();
            ReadingContentViewModel reloaded = Assert.IsType<ReadingContentViewModel>(longTab.Reading);
            Assert.DoesNotContain("Block 100.", longTab.Text, StringComparison.Ordinal);
            int completed = 0;
            reloaded.ProjectionCompleted += () => completed++;
            // A note of 100 blocks streams nothing, so its projection may
            // complete while the tab is hidden: the return's rebuild is the
            // completion after the count taken here.
            int built = completed;
            workspace.ActiveGroup.ActiveTab = longTab;
            AssertPlaceKept(ReturnedSurface(shell, reloaded, () => completed > built), "Block 99.", "the return to the shrunk note");
        }
        finally
        {
            CloseShell(shell, lifecycle, workspace);
        }
    }, TimeSpan.FromSeconds(180), "The reading shell shrink place fixture timed out.");

    /// <summary>
    /// Plan 47 CB-46 PR 46-90 (#2248): a rename while the tab is hidden keeps
    /// the tab's reading model and its note, so the return puts the caret back
    /// on block 400 under the note's new name.
    /// </summary>
    [Fact]
    public void ARenameWhileHiddenKeepsTheReadersPlace() => StaThread.RunPumped(() =>
    {
        using FixtureVault fixture = FixtureVault.Create(0, "reading-shell-place-rename");
        File.WriteAllText(Path.Combine(fixture.Root, "long.md"), LongNote());
        File.WriteAllText(Path.Combine(fixture.Root, "other.md"), "# Other note\n\nAnother paragraph.\n");
        using VaultSession session = OpenScanned(fixture.Root);
        var announced = new List<A11yEvent>();
        (MainWindow shell, VaultLifecycleViewModel lifecycle, WorkspaceViewModel workspace) =
            ShowShell(fixture.Root, session, announced);
        try
        {
            WorkspaceTabViewModel longTab = OpenTab(workspace, "long.md");
            ReadingContentViewModel reading = ToReadingModeHeardOnce(longTab, announced);
            int completed = 0;
            reading.ProjectionCompleted += () => completed++;
            PutCaretOn(ShownSurface(shell, reading), "Block 400.");
            _ = ToAnotherReadingTab(workspace, shell, "other.md");

            File.Move(Path.Combine(fixture.Root, "long.md"), Path.Combine(fixture.Root, "renamed.md"));
            workspace.RetargetPath("long.md", "renamed.md");
            Assert.Equal("renamed.md", longTab.Path);
            Assert.Same(reading, longTab.Reading);

            int built = completed;
            workspace.ActiveGroup.ActiveTab = longTab;
            AssertPlaceKept(ReturnedSurface(shell, reading, () => completed > built), "Block 400.", "the return after the rename");
        }
        finally
        {
            CloseShell(shell, lifecycle, workspace);
        }
    }, TimeSpan.FromSeconds(180), "The reading shell rename place fixture timed out.");

    /// <summary>
    /// Plan 47 CB-46 PR 46-90 (#2248, the red team's finding 9): the reader's
    /// caret in a foldable callout's body past the first chunk; the reader
    /// folds the callout, and the caret goes to its title (CB-26's R12). Split
    /// Right rebuilds the note in a new reading view: the callout is still
    /// folded (the tab keeps the fold) and the caret is back on its title.
    /// It went to the top of the note.
    /// </summary>
    [Fact]
    public void AFoldRoundTheCaretKeepsTheReadersPlaceAcrossASplit() => StaThread.RunPumped(() =>
    {
        using FixtureVault fixture = FixtureVault.Create(0, "reading-shell-place-fold");
        File.WriteAllText(
            Path.Combine(fixture.Root, "fold.md"),
            NoteOf(300, "Block") + "> [!note]+ Far fold\n> Far body.\n\nAfter the fold.\n");
        using VaultSession session = OpenScanned(fixture.Root);
        var announced = new List<A11yEvent>();
        (MainWindow shell, VaultLifecycleViewModel lifecycle, WorkspaceViewModel workspace) =
            ShowShell(fixture.Root, session, announced);
        try
        {
            WorkspaceTabViewModel foldTab = OpenTab(workspace, "fold.md");
            foldTab.ToggleViewMode();
            ReadingContentViewModel reading = Assert.IsType<ReadingContentViewModel>(foldTab.Reading);
            int completed = 0;
            reading.ProjectionCompleted += () => completed++;
            ReadingSurface before = ShownSurface(shell, reading);
            PutCaretOn(before, "Far body.");

            // The reader folds the callout round the caret.
            System.Windows.Documents.Paragraph title = Assert.IsType<System.Windows.Documents.Paragraph>(
                At(before.Document, "Far fold").Paragraph);
            ReadingCallout callout = Assert.IsType<ReadingCallout>(ReadingSemantics.CalloutOf(title));
            before.ToggleCallout(callout, title);
            Assert.True(
                PumpedDispatcher.PumpUntil(
                    () => Settled(reading) && CaretIn(before, "Far fold") && !TextOf(before).Contains("Far body.", StringComparison.Ordinal),
                    TimeSpan.FromSeconds(60)),
                $"premise: the fold did not land; the caret is on \"{CaretLine(before)}\"");

            int built = completed;
            using var letGo = new LetGoWatch(shell, before, reading);
            workspace.SplitRightCommand.Execute(null);
            ReadingSurface after = RebuiltSurface(shell, reading, before, letGo, () => completed > built);
            AssertPlaceKept(after, "Far fold", "the split");
            Assert.DoesNotContain("Far body.", TextOf(after), StringComparison.Ordinal);
        }
        finally
        {
            CloseShell(shell, lifecycle, workspace);
        }
    }, TimeSpan.FromSeconds(180), "The reading shell fold place fixture timed out.");

    /// <summary>
    /// Plan 47 CB-46 PR 46-90 (#2248): a place belongs to the note it was
    /// taken in. The reader on block 400 of a long note opens another long
    /// note in the same tab; the tab's new reading model starts at the top of
    /// that note, not on its block 400. A guard: it holds before the fix too.
    /// </summary>
    [Fact]
    public void ANoteOpenedInPlaceStartsAtItsTop() => StaThread.RunPumped(() =>
    {
        using FixtureVault fixture = FixtureVault.Create(0, "reading-shell-place-navigation");
        File.WriteAllText(Path.Combine(fixture.Root, "long.md"), LongNote());
        File.WriteAllText(Path.Combine(fixture.Root, "second.md"), NoteOf(ReadingContentViewModel.MaximumRenderedBlocks + 100, "Line"));
        using VaultSession session = OpenScanned(fixture.Root);
        var announced = new List<A11yEvent>();
        (MainWindow shell, VaultLifecycleViewModel lifecycle, WorkspaceViewModel workspace) =
            ShowShell(fixture.Root, session, announced);
        try
        {
            WorkspaceTabViewModel longTab = OpenTab(workspace, "long.md");
            ReadingContentViewModel reading = ToReadingModeHeardOnce(longTab, announced);
            PutCaretOn(ShownSurface(shell, reading), "Block 400.");

            workspace.OpenPath("second.md", WorkspaceOpenTarget.CurrentTab);
            ReadingContentViewModel? next = null;
            ReadingSurface? shown = null;
            Assert.True(
                PumpedDispatcher.PumpUntil(
                    () => longTab.Path == "second.md"
                        && (next = longTab.Reading) is not null
                        && !ReferenceEquals(next, reading)
                        && Settled(next)
                        && (shown = SurfaceOf(shell, next)) is not null,
                    TimeSpan.FromSeconds(60)),
                "second.md never showed in the long note's tab");
            Assert.True(CaretIn(shown!, "Line 0."), $"the note opened in place starts on \"{CaretLine(shown!)}\", not at its top");
        }
        finally
        {
            CloseShell(shell, lifecycle, workspace);
        }
    }, TimeSpan.FromSeconds(180), "The reading shell navigation place fixture timed out.");

    /// <summary>
    /// Plan 47 CB-46 PR 46-90 (#2248, the red team's finding 1): a re-seat of a
    /// missing tab loads whatever note now has the path. The reader on block
    /// 400 of a hidden reading tab; the note is deleted outside Slate and the
    /// rescan drops it, then Slate creates another note at its path, whose
    /// funnel re-seats the tab in place. The return starts at the top of the
    /// new note, not on its block 400. A guard: it holds before the fix too.
    /// </summary>
    [Fact]
    public void ANoteCreatedAtAMissingTabsPathStartsAtItsTop() => StaThread.RunPumped(() =>
    {
        using FixtureVault fixture = FixtureVault.Create(0, "reading-shell-place-reseat");
        File.WriteAllText(Path.Combine(fixture.Root, "long.md"), LongNote());
        File.WriteAllText(Path.Combine(fixture.Root, "other.md"), "# Other note\n\nAnother paragraph.\n");
        using VaultSession session = OpenScanned(fixture.Root);
        var announced = new List<A11yEvent>();
        (MainWindow shell, VaultLifecycleViewModel lifecycle, WorkspaceViewModel workspace) =
            ShowShell(fixture.Root, session, announced);
        try
        {
            WorkspaceTabViewModel longTab = OpenTab(workspace, "long.md");
            ReadingContentViewModel reading = ToReadingModeHeardOnce(longTab, announced);
            PutCaretOn(ShownSurface(shell, reading), "Block 400.");
            _ = ToAnotherReadingTab(workspace, shell, "other.md");

            // The note goes outside Slate, and the rescan that follows drops
            // its row (the lifecycle's Deleted arm marks the tab missing). Then
            // Slate creates another note at its path: the Slate-owned create's
            // funnel re-seats the missing tab in place.
            File.Delete(Path.Combine(fixture.Root, "long.md"));
            using (var cancel = new CancelToken())
            {
                _ = session.Rescan(cancel);
            }
            workspace.InvalidatePath("long.md");
            Assert.True(longTab.IsMissingFromDisk, "premise: the tab is not missing");
            session.CreateExclusive("long.md", NoteOf(ReadingContentViewModel.MaximumRenderedBlocks + 100, "Line"));
            workspace.ReseatMissingTabs();
            Assert.False(longTab.IsMissingFromDisk, "premise: the tab was not re-seated");
            ReadingContentViewModel reseated = Assert.IsType<ReadingContentViewModel>(longTab.Reading);
            Assert.NotSame(reading, reseated);
            Assert.StartsWith("Line 0.", longTab.Text, StringComparison.Ordinal);

            workspace.ActiveGroup.ActiveTab = longTab;
            ReadingSurface shown = ShownSurface(shell, reseated);
            Assert.True(CaretIn(shown, "Line 0."), $"the new note at the path starts on \"{CaretLine(shown)}\", not at its top");
        }
        finally
        {
            CloseShell(shell, lifecycle, workspace);
        }
    }, TimeSpan.FromSeconds(180), "The reading shell re-seat place fixture timed out.");

    /// <summary>
    /// Plan 47 CB-46 PR 46-90 (#2248), found on the way: a find result the
    /// reader moves to while their place waits for its chunk keeps the caret.
    /// A same-item reload of the shown long note carries the reader's caret on
    /// block 400 by its anchor, which waits for the chunk past the first 250
    /// blocks, and the reader moves to the find match on block 10 as the first
    /// chunk shows. When block 400's chunk arrived, the waiting anchor took the
    /// caret off the match. A rebuilt view's kept place waits the same way.
    /// </summary>
    [Fact]
    public void AFindResultWhileThePlaceWaitsKeepsTheCaretOnTheMatch() => StaThread.RunPumped(() =>
    {
        using FixtureVault fixture = FixtureVault.Create(0, "reading-shell-place-find");
        File.WriteAllText(Path.Combine(fixture.Root, "long.md"), LongNote());
        using VaultSession session = OpenScanned(fixture.Root);
        var announced = new List<A11yEvent>();
        (MainWindow shell, VaultLifecycleViewModel lifecycle, WorkspaceViewModel workspace) =
            ShowShell(fixture.Root, session, announced);
        try
        {
            WorkspaceTabViewModel longTab = OpenTab(workspace, "long.md");
            ReadingContentViewModel reading = ToReadingModeHeardOnce(longTab, announced);
            ReadingSurface surface = ShownSurface(shell, reading);
            PutCaretOn(surface, "Block 400.");
            var find = new ReadingFindSurface(surface);
            bool revealed = false;
            bool streaming = false;
            void RevealAsTheFirstChunkShows(ReadingContentChange change)
            {
                if (revealed || change != ReadingContentChange.Replaced || !surface.ShowsSearchableContent)
                {
                    return;
                }
                revealed = true;
                // The reader's Find Next, after the merge that shows the first
                // chunk and before the next chunk's append.
                surface.Dispatcher.BeginInvoke(
                    System.Windows.Threading.DispatcherPriority.Normal,
                    new Action(() =>
                    {
                        streaming = longTab.Reading is { ProjectionComplete: false };
                        int offset = find.Text.Text.IndexOf("Block 10.", StringComparison.Ordinal);
                        Assert.True(offset >= 0, "premise: the first chunk has no block 10");
                        find.Reveal(offset, "Block 10.".Length);
                    }));
            }
            surface.ContentChanged += RevealAsTheFirstChunkShows;
            ReadingContentViewModel? reloaded = null;
            try
            {
                longTab.ReloadKeepingQueuedSave();
                reloaded = Assert.IsType<ReadingContentViewModel>(longTab.Reading);
                Assert.NotSame(reading, reloaded);
                Assert.True(
                    PumpedDispatcher.PumpUntil(() => revealed && Settled(reloaded), TimeSpan.FromSeconds(60)),
                    "the reload's projection never completed");
                PumpedDispatcher.Drain();
            }
            finally
            {
                surface.ContentChanged -= RevealAsTheFirstChunkShows;
                find.Detach();
            }
            Assert.True(streaming, "premise: the find result came while the projection streamed");
            Assert.Same(surface, SurfaceOf(shell, reloaded));
            Assert.True(CaretIn(surface, "Block 10."), $"the caret left the find match for \"{CaretLine(surface)}\"");
            Assert.False(surface.Selection.IsEmpty, "the find match is no longer selected");
        }
        finally
        {
            CloseShell(shell, lifecycle, workspace);
        }
    }, TimeSpan.FromSeconds(180), "The reading shell find place fixture timed out.");

    /// <summary>
    /// Plan 47 CB-46 PR 46-90 (#2248, the red team's finding 2): Ctrl+F from
    /// the long note's tab after a split rebuilt its reading view, while the
    /// reader's place on block 400 still waits for its chunk. The bar's keys
    /// never reach the reading view, so nothing settled the place first: the
    /// bar took its restore point on the first chunk's caret and searched from
    /// there. Row "escape": a query with no match, then Escape once the note
    /// had loaded, gave the caret back to block 0. Row "first-hit": the first
    /// hit was the one above the place (block 41), not the first at or after
    /// it (block 410). Row "escape-after-reload", found on the way: the same
    /// wait follows a same-item reload of the shown note (a rescan's reload of
    /// a note changed outside Slate), whose CB-26 anchor waits for its chunk;
    /// Ctrl+F from the note's tab item while it waits recorded the top on the
    /// current branch too. The bar now settles the place first, as a key in
    /// the view does. Row "escape-after-refresh" (Codex round 1's reach): a
    /// refresh replaces the stream the place waits on (a peer pane's edit, a
    /// moved dependency) just before Ctrl+F. The settle found no stream that
    /// could deliver the place and dropped it, so the refresh's build kept the
    /// first chunk's caret and Escape left the reader at block 0. The place
    /// now waits for the refresh's build, as it does without the bar. Row
    /// "first-hit-after-refresh" (Codex round 2): the same refresh, then the
    /// "Block 41" query, inside the operation that started the refresh, so
    /// the refresh's fetch cannot publish first. The bar searched from the
    /// first chunk's caret and made block 41 current, and that reveal ended
    /// the waiting place, so the refresh's build kept the caret on block 41.
    /// The bar now waits for the place, as the loading placeholder makes it
    /// wait, and answers from the place once the refresh's build lands it.
    /// Row "first-hit" also checks its hit at the query: a stream that can
    /// deliver the place answers at once.
    /// </summary>
    [Theory]
    [InlineData("no such words", "Block 400.", "escape", "split")]
    [InlineData("Block 41", "Block 410.", "first-hit", "split")]
    [InlineData("no such words", "Block 400.", "escape-after-reload", "reload")]
    [InlineData("no such words", "Block 400.", "escape-after-refresh", "split-refresh")]
    [InlineData("Block 41", "Block 410.", "first-hit-after-refresh", "split-refresh")]
    public void AFindOpenedWhileTheKeptPlaceWaitsStartsFromThePlace(string query, string expected, string label, string route) => StaThread.RunPumped(() =>
    {
        using FixtureVault fixture = FixtureVault.Create(0, $"reading-shell-place-find-{label}");
        File.WriteAllText(Path.Combine(fixture.Root, "long.md"), LongNote());
        using VaultSession session = OpenScanned(fixture.Root);
        var announced = new List<A11yEvent>();
        (MainWindow shell, VaultLifecycleViewModel lifecycle, WorkspaceViewModel workspace) =
            ShowShell(fixture.Root, session, announced);
        try
        {
            WorkspaceTabViewModel longTab = OpenTab(workspace, "long.md");
            ReadingContentViewModel reading = ToReadingModeHeardOnce(longTab, announced);
            ReadingSurface before = ShownSurface(shell, reading);
            PutCaretOn(before, "Block 400.");
            WorkspaceGroupViewModel first = workspace.ActiveGroup;
            FindInNoteViewModel find = longTab.FindInNote;

            // The reader's Ctrl+F from the long note's tab, after the merge
            // that shows the view's first chunk and before the chunk that
            // holds block 400: the stream's later steps run at Background
            // priority, after this Normal one.
            ReadingSurface? after = null;
            bool armed = false;
            bool queued = false;
            bool ran = false;
            bool waited = false;
            Exception? failure = null;
            void OpenFindNow()
            {
                queued = true;
                _ = shell.Dispatcher.BeginInvoke(
                    System.Windows.Threading.DispatcherPriority.Normal,
                    new Action(() =>
                    {
                        try
                        {
                            ReadingContentViewModel? current = longTab.Reading;
                            after = current is null ? null : SurfaceOf(shell, current);
                            waited = after is not null
                                && (route.StartsWith("split", StringComparison.Ordinal)
                                    ? !ReferenceEquals(after, before)
                                    : ReferenceEquals(after, before) && !ReferenceEquals(current, reading))
                                && after.ShowsSearchableContent
                                && current is { ProjectionComplete: false }
                                && !CaretIn(after, "Block 400.");
                            if (route == "split-refresh")
                            {
                                // A refresh replaces the stream the place waits on.
                                current?.Refresh();
                            }
                            workspace.SelectGroupFromKeyboardFocus(first);
                            Assert.True(workspace.OpenFindInNote(), "premise: Ctrl+F did not open the long note's find bar");
                            shell.UpdateLayout();
                            ReadingFindSurface attached = Assert.IsType<ReadingFindSurface>(find.Surface);
                            Assert.Same(after, attached.Surface);
                            find.Query = query;
                            find.FlushPendingForTests();
                            if (label == "first-hit")
                            {
                                // The rebuilt view's stream can deliver the place,
                                // so the bar answers at once, from the place.
                                Assert.True(find.CurrentIndex > 0, "at the query the find bar made no hit current, though the view's stream could deliver the place");
                            }
                            else if (label == "first-hit-after-refresh")
                            {
                                // The refresh's fetch cannot publish inside this
                                // operation: the place waits, and the bar waits
                                // with it rather than search from the first
                                // chunk's caret.
                                Assert.True(
                                    !CaretIn(after!, "Block 41."),
                                    $"at the query the caret is on \"{CaretLine(after!)}\": the find searched from the first chunk's caret while the place waited");
                                Assert.Equal(0, find.CurrentIndex);
                            }
                        }
                        catch (Exception exception)
                        {
                            failure = exception;
                        }
                        finally
                        {
                            ran = true;
                        }
                    }));
            }
            // The split rebuilds the note in a new view: its first chunk is
            // the model's Document change. The reload keeps the view: its
            // first chunk is the view's first searchable replacement.
            void OpenFindAsTheRebuiltViewsFirstChunkShows(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
            {
                if (route.StartsWith("split", StringComparison.Ordinal) && armed && !queued
                    && e.PropertyName == nameof(ReadingContentViewModel.Document) && reading.Document is not null)
                {
                    OpenFindNow();
                }
            }
            void OpenFindAsTheReloadsFirstChunkShows(ReadingContentChange change)
            {
                if (route == "reload" && armed && !queued
                    && change == ReadingContentChange.Replaced && before.ShowsSearchableContent)
                {
                    OpenFindNow();
                }
            }
            reading.PropertyChanged += OpenFindAsTheRebuiltViewsFirstChunkShows;
            before.ContentChanged += OpenFindAsTheReloadsFirstChunkShows;
            try
            {
                armed = true;
                if (route.StartsWith("split", StringComparison.Ordinal))
                {
                    workspace.SplitRightCommand.Execute(null);
                }
                else
                {
                    longTab.ReloadKeepingQueuedSave();
                    Assert.NotSame(reading, longTab.Reading);
                }
                Assert.True(
                    PumpedDispatcher.PumpUntil(
                        () => ran && (failure is not null || longTab.Reading is { } model && Settled(model)),
                        TimeSpan.FromSeconds(60)),
                    "the view's projection never completed");
                PumpedDispatcher.Drain();
            }
            finally
            {
                reading.PropertyChanged -= OpenFindAsTheRebuiltViewsFirstChunkShows;
                before.ContentChanged -= OpenFindAsTheReloadsFirstChunkShows;
            }
            Assert.True(failure is null, $"the reader's Ctrl+F failed: {failure}");
            Assert.True(waited, $"premise: after the {route} the find bar did not open while the place waited");
            Assert.True(find.IsOpen, "premise: the find bar closed");
            if (route == "split-refresh")
            {
                // A query the bar held for the refresh is answered by the
                // recount that the build's text change starts: run it now.
                find.FlushPendingForTests();
                PumpedDispatcher.Drain();
            }
            if (label.StartsWith("escape", StringComparison.Ordinal))
            {
                Assert.Equal(0, find.TotalCount);
                find.Close();
                PumpedDispatcher.Drain();
            }
            else
            {
                Assert.True(find.CurrentIndex > 0, "premise: the find bar made no hit current");
            }
            Assert.True(CaretIn(after!, expected), $"the caret is on \"{CaretLine(after!)}\", not on \"{expected}\"");
        }
        finally
        {
            CloseShell(shell, lifecycle, workspace);
        }
    }, TimeSpan.FromSeconds(180), "The reading shell find wait fixture timed out.");

    /// <summary>
    /// Plan 47 CB-46 PR 46-90 (#2248, Codex round 2's follow-up): the find
    /// bar waits for a caret put-back only while no stream can deliver it.
    /// Here the shown note is projected again while the bar is open and the
    /// caret is on block 400 (a re-projection with the memo dropped, as a
    /// rebind makes; a peer pane's edit re-projects the same way). The first
    /// chunk holds 250 blocks, so the place waits for a later chunk of the
    /// refresh's own stream. A query asked then is answered at once, from the
    /// place: the settle completes the live stream, and the first hit at or
    /// after block 400 is block 410. A rule that waited on every refresh in
    /// flight would answer "Waiting for the reading view." instead and make
    /// no hit current.
    /// </summary>
    [Fact]
    public void AFindAskedWhileAReprojectionStreamsTowardThePlaceAnswersAtOnce() => StaThread.RunPumped(() =>
    {
        using FixtureVault fixture = FixtureVault.Create(0, "reading-shell-place-find-reprojection");
        File.WriteAllText(Path.Combine(fixture.Root, "long.md"), LongNote());
        using VaultSession session = OpenScanned(fixture.Root);
        var announced = new List<A11yEvent>();
        (MainWindow shell, VaultLifecycleViewModel lifecycle, WorkspaceViewModel workspace) =
            ShowShell(fixture.Root, session, announced);
        try
        {
            WorkspaceTabViewModel longTab = OpenTab(workspace, "long.md");
            ReadingContentViewModel reading = ToReadingModeHeardOnce(longTab, announced);
            ReadingSurface surface = ShownSurface(shell, reading);
            PutCaretOn(surface, "Block 400.");
            FindInNoteViewModel find = longTab.FindInNote;
            Assert.True(workspace.OpenFindInNote(), "premise: Ctrl+F did not open the long note's find bar");
            shell.UpdateLayout();
            ReadingFindSurface attached = Assert.IsType<ReadingFindSurface>(find.Surface);
            Assert.Same(surface, attached.Surface);

            // The query runs in the operation after the one that merges the
            // re-projection's first chunk, at Normal priority, before the
            // stream's next step at Background priority.
            bool armed = false;
            bool queued = false;
            bool ran = false;
            bool waited = false;
            Exception? failure = null;
            void AskAsTheFirstChunkShows(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
            {
                if (!armed || queued || e.PropertyName != nameof(ReadingContentViewModel.Document) || reading.Document is null)
                {
                    return;
                }
                queued = true;
                _ = shell.Dispatcher.BeginInvoke(
                    System.Windows.Threading.DispatcherPriority.Normal,
                    new Action(() =>
                    {
                        try
                        {
                            waited = reading.RefreshInFlight
                                && reading.StreamsCurrentGeneration
                                && !reading.ProjectionComplete
                                && surface.ShowsSearchableContent
                                && !CaretIn(surface, "Block 400.");
                            find.Query = "Block 41";
                            find.FlushPendingForTests();
                            Assert.True(
                                find.CurrentIndex > 0,
                                $"at the query the find bar made no hit current (its count reads \"{find.CountText}\"), though the re-projection's stream could deliver the place");
                            Assert.True(CaretIn(surface, "Block 410."), $"at the query the caret is on \"{CaretLine(surface)}\", not on \"Block 410.\"");
                        }
                        catch (Exception exception)
                        {
                            failure = exception;
                        }
                        finally
                        {
                            ran = true;
                        }
                    }));
            }
            reading.PropertyChanged += AskAsTheFirstChunkShows;
            try
            {
                armed = true;
                reading.EnsureProjected();
                Assert.True(
                    PumpedDispatcher.PumpUntil(() => ran && (failure is not null || Settled(reading)), TimeSpan.FromSeconds(60)),
                    "the re-projection never completed");
                PumpedDispatcher.Drain();
            }
            finally
            {
                reading.PropertyChanged -= AskAsTheFirstChunkShows;
            }
            Assert.True(failure is null, $"the reader's query failed: {failure}");
            Assert.True(waited, "premise: the query did not come while the place waited on the re-projection's live stream");
        }
        finally
        {
            CloseShell(shell, lifecycle, workspace);
        }
    }, TimeSpan.FromSeconds(180), "The reading shell re-projection find fixture timed out.");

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
        CancellationToken fact = StaThread.Current;
        tab.ToggleViewMode();
        if (edit)
        {
            tab.EditorDocument!.Insert(0, "The reader's own paragraph.\n\n");
        }
        reading.FetchFaultForTests = () =>
        {
            _ = Parks.Hold(gate, fact);
            return null;
        };
        tab.ToggleViewMode();
        Assert.True(tab.IsReadingMode, "premise: the switch back to reading mode did not run");
        Assert.True(reading.RefreshInFlight, "premise: the switch's refresh is in flight");
    }

    /// <summary>Plan 47 CB-46 PR 46-90: a session over <paramref name="root"/>
    /// after its first scan.</summary>
    private static VaultSession OpenScanned(string root)
    {
        VaultSession session = VaultSession.OpenFilesystem(root);
        using var cancel = new CancelToken();
        session.ScanInitial(cancel);
        return session;
    }

    /// <summary>Plan 47 CB-46 PR 46-90: a note of <paramref name="blocks"/>
    /// paragraphs, one a block, each <paramref name="word"/> and its index.</summary>
    private static string NoteOf(int blocks, string word)
    {
        var text = new System.Text.StringBuilder();
        for (int i = 0; i < blocks; i++)
        {
            text.Append(word).Append(' ').Append(i).Append(".\n\n");
        }
        return text.ToString();
    }

    /// <summary>Plan 47 CB-46 PR 46-90: the one reading view showing
    /// <paramref name="model"/>, once it shows the whole projection.</summary>
    private static ReadingSurface ShownSurface(DependencyObject root, ReadingContentViewModel model)
    {
        ReadingSurface? surface = null;
        Assert.True(
            PumpedDispatcher.PumpUntil(
                () => Settled(model) && (surface = SurfaceOf(root, model)) is not null,
                TimeSpan.FromSeconds(60)),
            "the reading view never showed the whole note");
        return surface!;
    }

    /// <summary>Plan 47 CB-46 PR 46-90: the new reading view a layout change
    /// mounted for <paramref name="model"/> in place of <paramref name="before"/>,
    /// once its rebuild completes (<paramref name="rebuilt"/>).</summary>
    private static ReadingSurface RebuiltSurface(
        DependencyObject root, ReadingContentViewModel model, ReadingSurface before, LetGoWatch letGo, Func<bool> rebuilt)
    {
        ReadingSurface? after = null;
        Assert.True(
            PumpedDispatcher.PumpUntil(
                () => (after = SurfaceOf(root, model)) is not null && !ReferenceEquals(after, before),
                TimeSpan.FromSeconds(30)),
            "premise: the layout change did not mount the note's reading view again");
        // Premise (the red team's finding 8): the old reading view let go of
        // the note before the new one bound it, so the new view's rebuild
        // read the place the old one left.
        Assert.NotSame(model, before.Model);
        Assert.True(
            letGo.BoundWhenLetGo == 0,
            $"premise: the old reading view let go of the note with {letGo.BoundWhenLetGo} reading views bound to it");
        Assert.True(
            PumpedDispatcher.PumpUntil(() => rebuilt() && Settled(model), TimeSpan.FromSeconds(60)),
            "the note's rebuild in the new reading view never completed");
        return after!;
    }

    /// <summary>Plan 47 CB-46 PR 46-90 (the red team's finding 8): watches a
    /// reading view let go of a model and counts, at that moment, the reading
    /// views already bound to it. None means the old view let go first, so
    /// the place it left on the model is the one the new view's rebuild
    /// reads.</summary>
    private sealed class LetGoWatch : IDisposable
    {
        private readonly DependencyObject _root;
        private readonly ReadingSurface _before;
        private readonly ReadingContentViewModel _model;

        public LetGoWatch(DependencyObject root, ReadingSurface before, ReadingContentViewModel model)
        {
            Assert.Same(model, before.Model);
            _root = root;
            _before = before;
            _model = model;
            _before.ModelChanged += OnModelChanged;
        }

        /// <summary>The reading views bound to the model when the old view
        /// let go of it; -1 until it does.</summary>
        public int BoundWhenLetGo { get; private set; } = -1;

        public void Dispose() => _before.ModelChanged -= OnModelChanged;

        private void OnModelChanged(object? sender, EventArgs e)
        {
            if (BoundWhenLetGo < 0 && !ReferenceEquals(_before.Model, _model))
            {
                BoundWhenLetGo = Descendants<ReadingSurface>(_root).Count(surface => ReferenceEquals(surface.Model, _model));
            }
        }
    }

    /// <summary>Plan 47 CB-46 PR 46-90: the reading view showing
    /// <paramref name="model"/> on a return, once its rebuild completes
    /// (<paramref name="rebuilt"/>).</summary>
    private static ReadingSurface ReturnedSurface(DependencyObject root, ReadingContentViewModel model, Func<bool> rebuilt)
    {
        ReadingSurface? surface = null;
        Assert.True(
            PumpedDispatcher.PumpUntil(
                () => rebuilt() && Settled(model) && (surface = SurfaceOf(root, model)) is not null,
                TimeSpan.FromSeconds(60)),
            "the note's rebuild on the return never completed");
        return surface!;
    }

    /// <summary>Plan 47 CB-46 PR 46-90: opens <paramref name="path"/> in a new
    /// tab of the active group, switches it to reading mode and waits until
    /// the group's reading view shows its whole projection.</summary>
    private static WorkspaceTabViewModel ToAnotherReadingTab(WorkspaceViewModel workspace, DependencyObject root, string path)
    {
        WorkspaceTabViewModel tab = OpenTab(workspace, path);
        tab.ToggleViewMode();
        ReadingContentViewModel reading = Assert.IsType<ReadingContentViewModel>(tab.Reading);
        Assert.NotNull(ShownSurface(root, reading));
        return tab;
    }

    /// <summary>Plan 47 CB-46 PR 46-90: the reader's caret on the paragraph
    /// that holds <paramref name="place"/>.</summary>
    private static void PutCaretOn(ReadingSurface surface, string place)
    {
        surface.CaretPosition = At(surface.Document, place);
        Assert.True(CaretIn(surface, place), $"premise: the caret is not on \"{place}\"");
    }

    /// <summary>Plan 47 CB-46 PR 46-90: after <paramref name="route"/> the
    /// caret is back on the paragraph that holds <paramref name="place"/>, and
    /// its line is in view.</summary>
    private static void AssertPlaceKept(ReadingSurface surface, string place, string route)
    {
        Assert.True(
            PumpedDispatcher.PumpUntil(() => CaretIn(surface, place), TimeSpan.FromSeconds(10)),
            $"after {route} the caret is on \"{CaretLine(surface)}\", not on \"{place}\"");
        Assert.True(
            PumpedDispatcher.PumpUntil(() => InView(surface), TimeSpan.FromSeconds(10)),
            $"after {route} the caret's line is out of view");
    }

    /// <summary>Plan 47 CB-46 PR 46-90 (the red team's finding 6): after
    /// <paramref name="route"/> the keyboard device's focused element is
    /// <paramref name="surface"/>. The window is shown off screen and never
    /// activated, and the device's focused element is what
    /// ReadingLinkCloseLandingTests reads there: IsKeyboardFocusWithin
    /// follows it a step later, and the focus scope's logical focus moves
    /// without the keys.</summary>
    private static void AssertKeysIn(ReadingSurface surface, string route)
    {
        PumpedDispatcher.Drain();
        Assert.True(
            PumpedDispatcher.PumpUntil(() => ReferenceEquals(System.Windows.Input.Keyboard.FocusedElement, surface)),
            $"{route} did not land the keys in the reading view; they are on "
                + (System.Windows.Input.Keyboard.FocusedElement?.GetType().Name ?? "nothing"));
    }

    /// <summary>The text of the paragraph the caret is in, for a failure's
    /// message.</summary>
    private static string CaretLine(ReadingSurface surface) =>
        surface.CaretPosition.Paragraph is { } paragraph
            ? new TextRange(paragraph.ContentStart, paragraph.ContentEnd).Text
            : "-";

    /// <summary>The whole text of the reading view's document.</summary>
    private static string TextOf(ReadingSurface surface) =>
        new TextRange(surface.Document.ContentStart, surface.Document.ContentEnd).Text;

    /// <summary>Whether the caret is inside one of the Text pattern's visible
    /// ranges (CB-21's): the reader's line is on screen.</summary>
    private static bool InView(ReadingSurface surface)
    {
        surface.UpdateLayout();
        var text = Assert.IsAssignableFrom<ITextProvider>(
            UIElementAutomationPeer.CreatePeerForElement(surface).GetPattern(PatternInterface.Text));
        ITextRangeProvider caret = text.GetSelection()[0];
        return text.GetVisibleRanges().Any(range =>
            range.CompareEndpoints(
                System.Windows.Automation.Text.TextPatternRangeEndpoint.Start,
                caret,
                System.Windows.Automation.Text.TextPatternRangeEndpoint.Start) <= 0
            && range.CompareEndpoints(
                System.Windows.Automation.Text.TextPatternRangeEndpoint.End,
                caret,
                System.Windows.Automation.Text.TextPatternRangeEndpoint.End) >= 0);
    }

    /// <summary>The line a screen reader reads at the caret: the Text
    /// pattern's selection, expanded to its line.</summary>
    private static string LineAtCaret(ReadingSurface surface)
    {
        var text = Assert.IsAssignableFrom<ITextProvider>(
            UIElementAutomationPeer.CreatePeerForElement(surface).GetPattern(PatternInterface.Text));
        ITextRangeProvider line = text.GetSelection()[0].Clone();
        line.ExpandToEnclosingUnit(System.Windows.Automation.Text.TextUnit.Line);
        return line.GetText(-1);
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
