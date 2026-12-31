// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using SlateWindows.Panels;
using uniffi.slate_uniffi;

namespace SlateWindows.Tests;

/// <summary>
/// W4-7 (#739) facts: the history document and coordinator over a
/// REAL session — contracts H1 (core strings verbatim), H3/H4 (paged
/// list, markers, day groups), H6 (compare model + diffs), H7/HD-1
/// (restore, dirty refusal), H8 (the since-open funnel order), H9
/// (Restore As… exclusive-create), H10 (deleted recovery), H12
/// (.base coverage rides the same seam).
/// </summary>
public sealed class HistoryPanelTests : IDisposable
{
    private readonly string _root;
    private readonly VaultSession _session;
    private readonly List<A11yEvent> _announced = [];

    public HistoryPanelTests()
    {
        _root = Path.Combine(
            Path.GetTempPath(), $"slate-windows-test-history-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);
        File.WriteAllText(
            Path.Combine(_root, "note0.md"),
            "---\nstatus: draft\n---\n\n# Note 0\n\nOriginal body.\n");
        File.WriteAllText(
            Path.Combine(_root, "note1.md"),
            "# Note 1\n\nBody.\n");
        _session = VaultSession.OpenFilesystem(_root);
        using var cancel = new CancelToken();
        _session.ScanInitial(cancel);
    }

    public void Dispose()
    {
        _session.Dispose();
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private readonly List<string> _alerts = [];

    /// <summary>Both dialog seams injected — a REAL MessageBox in a
    /// headless test host blocks forever (measured: the first run of
    /// this file hung on an invisible modal).</summary>
    private WorkspaceViewModel NewWorkspace()
    {
        var workspace = new WorkspaceViewModel(
            _session, _root, () => [], _announced.Add,
            startInteractionBackgroundWork: false);
        workspace.HistoryAlert =
            (title, message) => _alerts.Add($"{title}: {message}");
        workspace.HistoryRestoreConfirmation = _ => true;
        return workspace;
    }

    private HistoryViewModel NewHistory() =>
        new(_session, synchronousForTests: true);

    /// <summary>Save through core so version rows exist (files bind to
    /// an op-log on their first Slate save).</summary>
    private string SaveVersion(string path, string content)
    {
        SaveReport report = _session.SaveText(path, content, expectedContentHash: null);
        return report.NewContentHash;
    }

    /// <summary>DeleteFile routes through the system trash, whose COM
    /// init requires an STA thread (the app's UI thread is STA; the
    /// xunit thread is not — measured RPC_E_CHANGED_MODE panic).</summary>
    private static void DeleteOnSta(VaultSession session, string path) =>
        StaThread.Run(() => session.DeleteFile(path));

    /// <summary>Core builds the remnant set at RECONCILE (scan) — a
    /// same-session deletion enters the Deleted list at the next
    /// vault open, identically on mac (H10 delivery note). The
    /// deleted-file facts therefore run the honest two-session
    /// shape: delete in session one, list and recover in session
    /// two.</summary>
    private sealed class DeletedVaultScenario : IDisposable
    {
        public string Root { get; }

        public VaultSession Session { get; }

        /// <param name="prepare">Runs on the vault's folder before the
        /// first session opens (a folder a deleted note lived in).</param>
        public DeletedVaultScenario(Action<VaultSession> firstSession, Action<string>? prepare = null)
        {
            Root = Path.Combine(
                Path.GetTempPath(),
                $"slate-windows-test-history-del-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Root);
            File.WriteAllText(
                Path.Combine(Root, "keeper.md"), "# Keeper\n\nStays.\n");
            prepare?.Invoke(Root);
            using (VaultSession first = VaultSession.OpenFilesystem(Root))
            {
                using var cancel = new CancelToken();
                first.ScanInitial(cancel);
                firstSession(first);
            }
            Session = VaultSession.OpenFilesystem(Root);
            using var rescan = new CancelToken();
            Session.ScanInitial(rescan);
        }

        public void Dispose()
        {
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

    [Fact]
    public void LoadPublishesCoreVersionRowsNewestFirst()
    {
        _ = SaveVersion("note0.md", "# Note 0\n\nFirst saved body.\n");
        _ = SaveVersion("note0.md", "# Note 0\n\nSecond saved body.\n");
        HistoryViewModel history = NewHistory();

        history.NoteChanged("note0.md");

        Assert.Null(history.LoadError);
        Assert.False(history.ShowEmptyState);
        var rows = history.DayGroups.SelectMany(group => group.Rows).ToList();
        Assert.True(rows.Count >= 2, $"expected at least 2 rows, got {rows.Count}");
        // Newest first: positions ascend down the list (0 = newest).
        Assert.Equal(
            rows.Select(row => row.PositionFromTail).OrderBy(p => p).ToList(),
            rows.Select(row => row.PositionFromTail).ToList());
        // Core strings verbatim (H1): every row carries a non-empty
        // core audio fragment, and the accessible name embeds it.
        Assert.All(rows, row =>
        {
            Assert.NotEmpty(row.AudioFragment);
            Assert.Contains(row.AudioFragment, row.AccessibleName, StringComparison.Ordinal);
        });
        // The header count is core's TotalFiltered.
        Assert.Contains("version", history.HeaderText, StringComparison.Ordinal);
        history.Shutdown();
    }

    [Fact]
    public void MarkersHiddenByDefaultAndToggleRefiltersWithoutRequery()
    {
        _ = SaveVersion("note0.md", "# Note 0\n\nSaved body.\n");
        // A rename mints a PathChanged MARKER row (hash unchanged) —
        // the deterministic marker source. The report carries the
        // authoritative new path.
        StructuralReport renamed = _session.RenameFile("note0.md", "note0-moved");
        string movedPath = renamed.Moved.Single().NewPath;
        HistoryViewModel history = NewHistory();
        history.NoteChanged(movedPath);
        var visibleDefault = history.DayGroups
            .SelectMany(group => group.Rows).ToList();
        Assert.DoesNotContain(visibleDefault, row => row.IsMarker);

        string headerBefore = history.HeaderText;

        history.ShowMarkers = true;

        var visibleWithMarkers = history.DayGroups
            .SelectMany(group => group.Rows).ToList();
        Assert.True(
            visibleWithMarkers.Count >= visibleDefault.Count,
            "showing markers must never hide rows");
        // The toggle is a pure re-filter over the cached page — the
        // marker rows (the op-log anchor at minimum) appear.
        Assert.Contains(visibleWithMarkers, row => row.IsMarker);
        // The header count is core's marker-INCLUSIVE TotalFiltered
        // (H3): identical across the toggle, and equal to the full
        // row count on a single-page history.
        Assert.Equal(headerBefore, history.HeaderText);
        Assert.Equal(
            $"Version history, {visibleWithMarkers.Count} versions",
            history.HeaderText);
        history.ShowMarkers = false;
        Assert.DoesNotContain(
            history.DayGroups.SelectMany(group => group.Rows),
            row => row.IsMarker);
        history.Shutdown();
    }

    [Fact]
    public void DayGroupingIsConsecutiveRunsWithStableIds()
    {
        _ = SaveVersion("note0.md", "# Note 0\n\nA.\n");
        _ = SaveVersion("note0.md", "# Note 0\n\nB.\n");
        HistoryViewModel history = NewHistory();
        history.NoteChanged("note0.md");

        Assert.All(history.DayGroups, group =>
        {
            Assert.Equal("Today", group.Title);
            Assert.Contains("#", group.Id, StringComparison.Ordinal);
            Assert.Contains("version", group.AccessibleName, StringComparison.Ordinal);
            Assert.Contains("expanded", group.AccessibleName, StringComparison.Ordinal);
        });
        // Collapse state round-trips through the accessible name.
        HistoryDayGroup first = history.DayGroups[0];
        first.IsCollapsed = true;
        Assert.Contains("collapsed", first.AccessibleName, StringComparison.Ordinal);
        history.Shutdown();
    }

    [Fact]
    public void DayTitleAndRelativePhraseAreTheRecordedLabels()
    {
        Assert.Equal("Today", HistoryViewModel.DayTitle(DateTime.Today));
        Assert.Equal(
            "Yesterday", HistoryViewModel.DayTitle(DateTime.Today.AddDays(-1)));
        DateTime now = new(2026, 8, 9, 12, 0, 0);
        Assert.Equal(
            "just now", HistoryViewModel.RelativePhrase(now.AddSeconds(-30), now));
        Assert.Equal(
            "5 minutes ago", HistoryViewModel.RelativePhrase(now.AddMinutes(-5), now));
        Assert.Equal(
            "1 hour ago", HistoryViewModel.RelativePhrase(now.AddHours(-1), now));
        Assert.Equal(
            "3 days ago", HistoryViewModel.RelativePhrase(now.AddDays(-3), now));
        Assert.Equal(
            "2 weeks ago", HistoryViewModel.RelativePhrase(now.AddDays(-15), now));
    }

    [Fact]
    public void CompareSelectionKeepsTwoAndDropsTheOlder()
    {
        _ = SaveVersion("note0.md", "# Note 0\n\nA.\n");
        _ = SaveVersion("note0.md", "# Note 0\n\nB.\n");
        _ = SaveVersion("note0.md", "# Note 0\n\nC.\n");
        HistoryViewModel history = NewHistory();
        history.NoteChanged("note0.md");
        var rows = history.DayGroups.SelectMany(group => group.Rows).ToList();
        Assert.True(rows.Count >= 3);

        // Select the two OLDEST, then the newest: the older of the
        // first two (the highest position) drops.
        uint oldest = rows[^1].PositionFromTail;
        uint middle = rows[^2].PositionFromTail;
        uint newest = rows[0].PositionFromTail;
        history.ToggleCompareSelection(oldest);
        history.ToggleCompareSelection(middle);
        Assert.True(history.CanCompareSelected);
        history.ToggleCompareSelection(newest);

        Assert.True(history.CanCompareSelected);
        Assert.DoesNotContain(oldest, history.CompareSelectionForTests);
        Assert.Contains(middle, history.CompareSelectionForTests);
        Assert.Contains(newest, history.CompareSelectionForTests);
        history.Shutdown();
    }

    [Fact]
    public void CompareSelectedPublishesTheCoreDiffOlderToNewer()
    {
        _ = SaveVersion("note0.md", "# Note 0\n\nOld paragraph.\n");
        _ = SaveVersion("note0.md", "# Note 0\n\nNew paragraph.\n");
        HistoryViewModel history = NewHistory();
        history.NoteChanged("note0.md");
        var rows = history.DayGroups.SelectMany(group => group.Rows).ToList();
        history.ToggleCompareSelection(rows[0].PositionFromTail);
        history.ToggleCompareSelection(rows[1].PositionFromTail);

        history.CompareSelected();

        HistoryInlineDiff inline = Assert.IsType<HistoryInlineDiff>(history.InlineDiff);
        Assert.Null(inline.AnchorPosition);
        Assert.Null(inline.Error);
        StructuredDiff diff = Assert.IsType<StructuredDiff>(inline.Diff);
        // Endpoints oriented older = from, newer = to (H6).
        Assert.Equal(rows[1].ContentHashAfter, diff.FromHash);
        Assert.Equal(rows[0].ContentHashAfter, diff.ToHash);
        Assert.NotEmpty(diff.AudioSummary);
        Assert.All(
            diff.Operations,
            operation => Assert.NotEmpty(operation.SemanticDescription));
        history.Shutdown();
    }

    [Fact]
    public void CompareAgainstCurrentAnchorsUnderTheRow()
    {
        string current = SaveVersion("note0.md", "# Note 0\n\nCurrent body.\n");
        HistoryViewModel history = NewHistory();
        history.CurrentContentHashProvider = () => current;
        history.NoteChanged("note0.md");
        var rows = history.DayGroups.SelectMany(group => group.Rows).ToList();
        HistoryVersionRow row = rows[^1];

        history.CompareAgainstCurrent(row);

        HistoryInlineDiff inline = Assert.IsType<HistoryInlineDiff>(history.InlineDiff);
        Assert.Equal(row.PositionFromTail, inline.AnchorPosition);
        Assert.NotNull(inline.Diff);
        history.Shutdown();
    }

    [Fact]
    public void SinceOpenFunnelVerdictsBeforeMarking()
    {
        _ = SaveVersion("note0.md", "# Note 0\n\nFirst.\n");
        HistoryViewModel history = NewHistory();
        history.ShowChangesSinceOpen = true;

        // First activation: no baseline exists yet — nothing renders,
        // and the mark lands only AFTER that verdict (HINV-8).
        history.NoteChanged("note0.md");
        Assert.Equal(HistorySinceOpenKind.None, history.SinceOpen.Kind);

        // A change lands, then the note re-activates: the verdict now
        // diffs against the FIRST activation's mark — proof the mark
        // followed the verdict, not preceded it.
        _ = SaveVersion("note0.md", "# Note 0\n\nSecond, changed.\n");
        history.NoteChanged(null);
        history.NoteChanged("note0.md");

        Assert.Equal(HistorySinceOpenKind.Diff, history.SinceOpen.Kind);
        StructuredDiff diff = Assert.IsType<StructuredDiff>(history.SinceOpen.Diff);
        Assert.NotEqual("No changes.", diff.AudioSummary);
        history.Shutdown();
    }

    [Fact]
    public void SinceOpenPrefOffMakesNoCallsAndClears()
    {
        _ = SaveVersion("note0.md", "# Note 0\n\nFirst.\n");
        HistoryViewModel history = NewHistory();
        history.ShowChangesSinceOpen = true;
        history.NoteChanged("note0.md");
        _ = SaveVersion("note0.md", "# Note 0\n\nSecond.\n");
        history.NoteChanged(null);
        history.NoteChanged("note0.md");
        Assert.Equal(HistorySinceOpenKind.Diff, history.SinceOpen.Kind);

        // Turning the pref OFF clears the section (contract H8).
        history.ShowChangesSinceOpen = false;
        Assert.Equal(HistorySinceOpenKind.None, history.SinceOpen.Kind);
        history.Shutdown();
    }

    /// <summary>Plan 47 CB-46 (#1989): a re-seat moves the active note to
    /// its stored spelling in place, and history follows it. Core binds a
    /// file's version ledger by its exact path, and nothing on the host
    /// proves that the ledger at the new spelling is the one the reader's
    /// state was taken from, so the follow drops what is keyed to the old
    /// ledger (the compare picks, the since-open section, a restore-as row)
    /// and keeps the rows until the reload replaces them. It marks nothing
    /// opened, and the sync after it is the same-path no-op: a re-seat is
    /// not an activation (H8). Core renames move the file out and back, so
    /// the list loads under the new spelling. Volume-probed: the two
    /// spellings are one file only where the volume folds case.</summary>
    [Fact]
    public void AReseatDropsTheLedgerStateKeepsTheRowsAndMarksNothingOpened()
    {
        File.WriteAllText(Path.Combine(_root, "Probe-Case.tmp"), "p");
        bool aliasing = File.Exists(Path.Combine(_root, "probe-case.tmp"));
        File.Delete(Path.Combine(_root, "Probe-Case.tmp"));
        if (!aliasing)
        {
            return;
        }

        _ = SaveVersion("note0.md", "# Note 0\n\nFirst.\n");
        using WorkspaceViewModel workspace = NewWorkspace();
        HistoryViewModel history = workspace.History;
        history.ShowChangesSinceOpen = true;
        workspace.OpenPath("note0.md");
        WorkspaceTabViewModel tab = workspace.ActiveGroup.ActiveTab!;
        _ = SaveVersion("note0.md", "# Note 0\n\nSecond, changed.\n");
        history.NoteChanged(null);
        history.NoteChanged("note0.md");
        Assert.Equal(HistorySinceOpenKind.Diff, history.SinceOpen.Kind);
        HistoryVersionRow[] rows = [.. history.DayGroups.SelectMany(group => group.Rows)];
        history.ToggleCompareSelection(rows[0].PositionFromTail);
        history.ToggleCompareSelection(rows[1].PositionFromTail);
        Assert.True(history.CanCompareSelected);
        history.OpenRestoreAsStaging(rows[1], "restored.md");
        Assert.NotNull(history.DestinationStaging);
        int marks = 0;
        history.MarkInterleaveForTests = () => marks++;
        int rowsWhileLoading = -1;
        history.LoadInterleaveForTests = () => rowsWhileLoading = history.DayGroups.Sum(group => group.Rows.Count);
        _ = _session.RenameFile("note0.md", "parked.md");
        workspace.InvalidatePath("note0.md");
        _ = _session.RenameFile("parked.md", "Note0.md");

        workspace.ReseatMissingTabs();
        workspace.SyncPanels();

        Assert.Equal(rows.Length, rowsWhileLoading);
        Assert.Equal(0, marks);
        Assert.Equal("Note0.md", tab.Path);
        Assert.Equal("Note0.md", history.Path);
        Assert.Null(history.LoadError);
        Assert.NotEmpty(history.DayGroups.SelectMany(group => group.Rows));
        Assert.Empty(history.CompareSelectionForTests);
        Assert.False(history.CanCompareSelected);
        Assert.Null(history.DestinationStaging);
        Assert.Equal(HistorySinceOpenKind.None, history.SinceOpen.Kind);
    }

    /// <summary>Plan 47 CB-46 (#1989): a note that leaves the disk keeps
    /// its version list until a re-seat follows it, with a save's reload
    /// still out. The reload is held before its query; the note is deleted
    /// and its tab marked missing; then the reload goes on and meets no
    /// note, and nothing of it is published: the rows stay, the reader's
    /// row is the same row, and the list is not left loading.</summary>
    [Fact]
    public void AHistoryLoadOutWhenTheNoteLeavesTheDiskKeepsTheRows()
    {
        _ = SaveVersion("note0.md", "# Note 0\n\nFirst.\n");
        _ = SaveVersion("note0.md", "# Note 0\n\nSecond.\n");
        StaThread.RunPumped(() =>
        {
            using var workspace = new WorkspaceViewModel(
                _session, _root, () => [], _announced.Add,
                startInteractionBackgroundWork: true);
            HistoryViewModel history = workspace.History;
            workspace.OpenPath("note0.md");
            WorkspaceTabViewModel tab = workspace.ActiveGroup.ActiveTab!;
            Assert.True(
                PumpedDispatcher.PumpUntil(() => !history.IsLoading && history.DayGroups.Count > 0),
                "premise: the note's history never loaded");
            int rows = history.DayGroups.Sum(group => group.Rows.Count);
            HistoryVersionRow reader = history.DayGroups.SelectMany(group => group.Rows).First();
            using var held = new HeldWork(
                hook =>
                {
                    if (hook is null)
                    {
                        history.LoadFaultForTests = null;
                        return;
                    }
                    Action hold = hook;
                    history.LoadFaultForTests = () =>
                    {
                        hold();
                        return null;
                    };
                },
                Parks.Bound);
            try
            {
                tab.Text += "\nMore.\n";
                workspace.SaveActiveCommand.Execute(null);
                Assert.True(
                    PumpedDispatcher.PumpUntil(() => held.Entered),
                    "the save's history reload never reached its hold");
                Assert.True(history.IsLoading);
                _session.DeleteFile("note0.md");
                workspace.InvalidatePath("note0.md");
                Assert.True(tab.IsMissingFromDisk);
            }
            finally
            {
                held.Release();
            }
            PumpedDispatcher.PumpUntilDrained(history.WhenPublishedAsync());
            held.AssertHeldUntilReleased();

            Assert.Equal(rows, history.DayGroups.Sum(group => group.Rows.Count));
            Assert.Same(reader, history.DayGroups.SelectMany(group => group.Rows).First());
            Assert.False(history.IsLoading);
            Assert.False(history.ShowLoading);
            Assert.Null(history.LoadError);
        }, TimeSpan.FromSeconds(60), "The history reload fixture timed out.");
    }

    /// <summary>Plan 47 CB-46 (#1989): a note that leaves the disk keeps
    /// its version list with a Show older read still out. That read sets
    /// no loading flag. It is held before its query; the note is deleted
    /// and its tab marked missing, and Show older can no longer ask for
    /// it; then the read goes on, and nothing of it is published: the
    /// groups, the rows and the total stay as they were.</summary>
    [Fact]
    public void AnOlderPageReadOutWhenTheNoteLeavesTheDiskKeepsTheRows()
    {
        for (int i = 1; i <= 56; i++)
        {
            _ = SaveVersion("pager.md", $"# Pager\n\nBody {i}.\n");
        }
        StaThread.RunPumped(() =>
        {
            using var workspace = new WorkspaceViewModel(
                _session, _root, () => [], _announced.Add,
                startInteractionBackgroundWork: true);
            HistoryViewModel history = workspace.History;
            workspace.OpenPath("pager.md");
            WorkspaceTabViewModel tab = workspace.ActiveGroup.ActiveTab!;
            Assert.True(
                PumpedDispatcher.PumpUntil(() => !history.IsLoading && history.CanLoadOlder),
                "premise: the note's first page never loaded");
            IReadOnlyList<HistoryDayGroup> groups = history.DayGroups;
            string header = history.HeaderText;
            int published = 0;
            history.Published += (_, _) => published++;
            using var held = new HeldWork(hook => history.OlderPageReadHookForTests = hook, Parks.Bound);
            try
            {
                history.LoadOlder();
                Assert.True(
                    PumpedDispatcher.PumpUntil(() => held.Entered),
                    "the older page's read never reached its hold");
                Assert.False(history.IsLoading);
                _session.DeleteFile("pager.md");
                workspace.InvalidatePath("pager.md");
                Assert.True(tab.IsMissingFromDisk);
                Assert.False(history.CanLoadOlder);
            }
            finally
            {
                held.Release();
            }
            PumpedDispatcher.PumpUntilDrained(history.WhenPublishedAsync());
            held.AssertHeldUntilReleased();

            Assert.Equal(0, published);
            Assert.Same(groups, history.DayGroups);
            Assert.Equal(header, history.HeaderText);
            Assert.Null(history.LoadError);
            Assert.False(history.IsLoading);
            Assert.False(history.CanLoadOlder);
        }, TimeSpan.FromSeconds(60), "The older page fixture timed out.");
    }

    /// <summary>Plan 47 CB-46 (#1989): Show older goes when no read can
    /// follow it. The list shows a first page and the Show older button,
    /// with the keys on the button; the note leaves the disk, which drops
    /// the paging cursor and publishes nothing; the button goes, the rows
    /// stay, and the keys land on the This note segment, where a rebuild
    /// puts them when the stop they were on is gone.</summary>
    [Fact]
    public void ShowOlderGoesWhenTheNoteLeavesTheDisk() => StaThread.RunPumped(() =>
    {
        using ShownHistory host = HistoryWithAnOlderPage();
        int rows = RestoreAsStops(host);
        Assert.True(rows > 0, "premise: no version row was shown.");
        host.TakeTheKeysTo(host.ElementWithId<Button>("HistoryLoadOlder"));

        _session.DeleteFile("pager.md");
        host.History.NoteLeftDisk("pager.md");
        PumpedDispatcher.Drain();

        Assert.False(host.History.CanLoadOlder);
        Assert.DoesNotContain(
            ShownShell.Descendants(host.View).OfType<Button>(),
            button => AutomationProperties.GetAutomationId(button) == "HistoryLoadOlder");
        Assert.Equal(rows, RestoreAsStops(host));
        IInputElement focused = Keyboard.FocusedElement;
        Assert.True(
            focused is RadioButton { } segment && AutomationProperties.GetAutomationId(segment) == "HistorySegmentThisNote",
            $"the button went, but {Describe(focused)} holds the keys, not the This note segment");
    });

    /// <summary>Plan 47 CB-46 (#1989): the rebuild that takes Show older
    /// away when the note leaves the disk leaves the keys on the reader's
    /// row.</summary>
    [Fact]
    public void ShowOlderGoingLeavesTheKeysOnTheReadersRow() => StaThread.RunPumped(() =>
    {
        using ShownHistory host = HistoryWithAnOlderPage();
        Button reader = host.FirstRestoreAsButton();
        string id = AutomationProperties.GetAutomationId(reader);
        host.TakeTheKeysTo(reader);

        _session.DeleteFile("pager.md");
        host.History.NoteLeftDisk("pager.md");
        PumpedDispatcher.Drain();

        IInputElement focused = Keyboard.FocusedElement;
        Assert.True(
            focused is Button { } kept && AutomationProperties.GetAutomationId(kept) == id,
            $"the keys left the reader's row for {Describe(focused)}");
    });

    /// <summary>pager.md with more versions than one page, its first page
    /// shown with the Show older button.</summary>
    private ShownHistory HistoryWithAnOlderPage()
    {
        for (int i = 1; i <= 56; i++)
        {
            _ = SaveVersion("pager.md", $"# Pager\n\nBody {i}.\n");
        }
        HistoryViewModel history = NewHistory();
        history.NoteChanged("pager.md");
        var host = new ShownHistory(history);
        Assert.True(
            PumpedDispatcher.PumpUntil(() => !history.IsLoading && history.CanLoadOlder),
            "premise: pager.md's first page never loaded.");
        PumpedDispatcher.Drain();
        Assert.Contains(
            ShownShell.Descendants(host.View).OfType<Button>(),
            button => AutomationProperties.GetAutomationId(button) == "HistoryLoadOlder");
        return host;
    }

    private static int RestoreAsStops(ShownHistory host) =>
        ShownShell.Descendants(host.View).OfType<Button>()
            .Count(button => AutomationProperties.GetAutomationId(button)
                .StartsWith("HistoryRowRestoreAs", StringComparison.Ordinal));

    [Fact]
    public void RestoreRoundTripsThroughCoreAndReloadsTheTab()
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        _ = SaveVersion("note0.md", "# Note 0\n\nVersion one body.\n");
        _ = SaveVersion("note0.md", "# Note 0\n\nVersion two body.\n");
        // Opened AFTER the saves: the tab's saved hash is the log
        // tail, so the restore CAS admits (a tab holding an OLDER
        // state correctly conflicts — that protection is the point of
        // the expected-hash capture).
        workspace.OpenPath("note0.md");
        workspace.History.Reload();
        var rows = workspace.History.DayGroups
            .SelectMany(group => group.Rows).ToList();
        // Deterministic target: the OLDEST non-marker row is version one.
        HistoryVersionRow versionOne = rows.Where(row => !row.IsMarker).Last();
        string? confirmationMessage = null;
        workspace.HistoryRestoreConfirmation = message =>
        {
            confirmationMessage = message;
            return true;
        };
        bool headFocusRequested = false;
        workspace.History.FocusHeadRequested += () => headFocusRequested = true;
        _announced.Clear();

        workspace.RequestRestoreVersion(versionOne);

        Assert.True(
            _alerts.Count == 0,
            $"restore raised an alert: {string.Join("; ", _alerts)}");
        // The confirmation is the recorded sentence, carrying the
        // STAGED host-formatted date (H7).
        Assert.Contains(
            $"Restore the version from {versionOne.AbsoluteDate}?",
            confirmationMessage,
            StringComparison.Ordinal);
        // The announcement payload is the staged date too (H1).
        var restored = Assert.IsType<A11yEvent.RestoredVersionFrom>(
            Assert.Single(_announced, e => e is A11yEvent.RestoredVersionFrom));
        Assert.Equal(versionOne.AbsoluteDate, restored.FormattedDate);
        Assert.Contains(
            "Version one body",
            File.ReadAllText(Path.Combine(_root, "note0.md")),
            StringComparison.Ordinal);
        // The open CLEAN tab reloaded from disk (H7).
        WorkspaceTabViewModel tab =
            Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab);
        Assert.Contains("Version one body", tab.Text, StringComparison.Ordinal);
        Assert.True(headFocusRequested);
        // History never rewrites: the restore appended EXACTLY ONE new
        // head row, whose content hash is the restored version's (a
        // ">= count" gate would also pass an in-place rewrite — red
        // team round 1).
        var reloaded = workspace.History.DayGroups
            .SelectMany(group => group.Rows).ToList();
        Assert.Equal(rows.Count + 1, reloaded.Count);
        HistoryVersionRow head = reloaded.First();
        Assert.Equal(0u, head.PositionFromTail);
        Assert.Equal(versionOne.ContentHashAfter, head.ContentHashAfter);
    }

    [Fact]
    public void DirtyTabRestoreRefusesWithTheSharedSentence()
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        _ = SaveVersion("note0.md", "# Note 0\n\nVersion one.\n");
        workspace.OpenPath("note0.md");
        WorkspaceTabViewModel tab =
            Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab);
        tab.Text += "\nunsaved\n";
        Assert.True(tab.IsDirty);
        workspace.History.NoteChanged("note0.md");
        var rows = workspace.History.DayGroups
            .SelectMany(group => group.Rows).ToList();
        workspace.HistoryRestoreConfirmation = _ =>
            throw new InvalidOperationException(
                "the dirty refusal must precede the confirmation");
        string diskBefore = File.ReadAllText(Path.Combine(_root, "note0.md"));
        _announced.Clear();

        workspace.RequestRestoreVersion(rows[^1]);

        var refusal = Assert.IsType<A11yEvent.HostComposed>(Assert.Single(_announced));
        Assert.StartsWith(
            "Save the note before restoring a version.",
            refusal.Text,
            StringComparison.Ordinal);
        // Nothing was written — neither the buffer NOR the disk (the
        // refusal precedes ANY disk touch, HD-1).
        Assert.Contains(
            "unsaved",
            tab.Text,
            StringComparison.Ordinal);
        Assert.Equal(
            diskBefore, File.ReadAllText(Path.Combine(_root, "note0.md")));
    }

    [Fact]
    public void RestoreAsCreatesExclusivelyAndRefusesCollisions()
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        _ = SaveVersion("note0.md", "# Note 0\n\nRestorable body.\n");
        _ = SaveVersion("note0.md", "# Note 0\n\nNewer body.\n");
        workspace.OpenPath("note0.md");
        workspace.History.Reload();
        var rows = workspace.History.DayGroups
            .SelectMany(group => group.Rows).ToList();
        HistoryVersionRow oldest = rows.Where(row => !row.IsMarker).Last();
        _announced.Clear();

        (bool ok, string? refusal) = (false, null);
        workspace.CommitRestoreAsVersion(
            oldest.ContentHashAfter, oldest.AbsoluteDate,
            "note0 (restored).md", (result, message) =>
                (ok, refusal) = (result, message));

        Assert.True(ok, $"restore-as failed: {refusal}");
        Assert.Contains(_announced, e => e is A11yEvent.RestoredFileAs);
        Assert.Contains(
            "Restorable body",
            File.ReadAllText(Path.Combine(_root, "note0 (restored).md")),
            StringComparison.Ordinal);

        // The same destination now collides: exclusive-create refuses
        // and the completion carries the recorded sentence.
        workspace.CommitRestoreAsVersion(
            oldest.ContentHashAfter, oldest.AbsoluteDate,
            "note0 (restored).md", (result, message) =>
                (ok, refusal) = (result, message));
        Assert.False(ok);
        Assert.StartsWith(
            "A file already exists at",
            refusal,
            StringComparison.Ordinal);
    }

    [Fact]
    public void SuggestedRestoreCopyPathIsTheRecordedShape()
    {
        Assert.Equal(
            "note0 (restored).md",
            WorkspaceViewModel.SuggestedRestoreCopyPath("note0.md"));
        Assert.Equal(
            "sub/board (restored).canvas",
            WorkspaceViewModel.SuggestedRestoreCopyPath("sub/board.canvas"));
        Assert.Equal(
            "bare (restored).md",
            WorkspaceViewModel.SuggestedRestoreCopyPath("bare"));
    }

    [Fact]
    public void DeletedFilesListAndRecoverToOriginalPath()
    {
        using var scenario = new DeletedVaultScenario(first =>
        {
            _ = first.SaveText(
                "gone.md", "# Gone\n\nSaved before deletion.\n",
                expectedContentHash: null);
            DeleteOnSta(first, "gone.md");
        });
        using var workspace = new WorkspaceViewModel(
            scenario.Session, scenario.Root, () => [], _announced.Add,
            startInteractionBackgroundWork: false)
        {
            HistoryAlert = (title, message) => _alerts.Add($"{title}: {message}"),
        };
        workspace.History.LoadDeletedFiles();
        Assert.Null(workspace.History.DeletedError);
        HistoryDeletedRow deleted = Assert.Single(
            workspace.History.DeletedRows,
            row => string.Equals(row.Path, "gone.md", StringComparison.Ordinal));
        Assert.True(deleted.Recoverable);
        Assert.Contains("Deleted", deleted.DeletedText, StringComparison.Ordinal);
        Assert.Contains("restorable", deleted.AccessibleName, StringComparison.Ordinal);
        _announced.Clear();

        (bool ok, bool collision) = (false, false);
        workspace.RecoverDeletedFile(deleted, (result, destinationExists) =>
            (ok, collision) = (result, destinationExists));

        Assert.True(
            ok, $"recover failed: {string.Join("; ", _alerts)}");
        Assert.False(collision);
        Assert.Contains(_announced, e => e is A11yEvent.RestoredFile);
        Assert.Contains(
            "Saved before deletion",
            File.ReadAllText(Path.Combine(scenario.Root, "gone.md")),
            StringComparison.Ordinal);
        // The recovered file left the deleted list.
        Assert.DoesNotContain(
            workspace.History.DeletedRows,
            row => string.Equals(row.Path, "gone.md", StringComparison.Ordinal));
        // Recovery does NOT navigate (the mac shape): announce and
        // refresh only, so recovering several files in a row keeps the
        // user in the Deleted list.
        Assert.Null(workspace.ActiveGroup.ActiveTab);
    }

    [Fact]
    public void RecoverCollisionRoutesToRestoreAsForDeletedFiles()
    {
        using var scenario = new DeletedVaultScenario(first =>
        {
            _ = first.SaveText(
                "gone.md", "# Gone\n\nDeleted content.\n",
                expectedContentHash: null);
            DeleteOnSta(first, "gone.md");
        });
        // Occupy the path in the SECOND session (outside the remnant's
        // own log) so the remnant survives reconcile.
        File.WriteAllText(
            Path.Combine(scenario.Root, "gone.md"),
            "# Gone\n\nOccupying content.\n");
        using var workspace = new WorkspaceViewModel(
            scenario.Session, scenario.Root, () => [], _announced.Add,
            startInteractionBackgroundWork: false)
        {
            HistoryAlert = (title, message) => _alerts.Add($"{title}: {message}"),
        };
        workspace.History.LoadDeletedFiles();
        HistoryDeletedRow? deleted = workspace.History.DeletedRows
            .FirstOrDefault(row =>
                string.Equals(row.Path, "gone.md", StringComparison.Ordinal));
        if (deleted is null || !deleted.Recoverable)
        {
            // The remnant may have re-bound or quarantined against the
            // occupying file — core semantics; nothing to route then.
            return;
        }
        (bool ok, bool collision) = (false, false);
        workspace.RecoverDeletedFile(deleted, (result, destinationExists) =>
            (ok, collision) = (result, destinationExists));
        Assert.False(ok);
        Assert.True(collision);

        _announced.Clear();
        (bool asOk, string? refusal) = (false, null);
        workspace.CommitRestoreAsDeleted(
            "gone.md", "gone-recovered.md", (result, message) =>
                (asOk, refusal) = (result, message));
        Assert.True(asOk, $"restore-as-deleted failed: {refusal}");
        Assert.Contains(_announced, e => e is A11yEvent.RestoredFileAs);
        Assert.Contains(
            "Deleted content",
            File.ReadAllText(Path.Combine(scenario.Root, "gone-recovered.md")),
            StringComparison.Ordinal);
    }

    [Fact]
    public void BaseFileHistoryRidesTheSameSeam()
    {
        // H12: no extension filtering — a .base file saved through
        // core lists, diffs, and restores like any note.
        _ = SaveVersion(
            "Query.base",
            "views:\n  - type: table\n    name: Main\n");
        _ = SaveVersion(
            "Query.base",
            "views:\n  - type: table\n    name: Renamed\n");
        HistoryViewModel history = NewHistory();
        history.NoteChanged("Query.base");

        Assert.Null(history.LoadError);
        var rows = history.DayGroups.SelectMany(group => group.Rows).ToList();
        Assert.True(rows.Count >= 2);
        history.ToggleCompareSelection(rows[0].PositionFromTail);
        history.ToggleCompareSelection(rows[1].PositionFromTail);
        history.CompareSelected();
        Assert.NotNull(history.InlineDiff?.Diff);
        history.Shutdown();
    }

    [Fact]
    public void CompactionRelayAnnouncesOncePerPath()
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        _announced.Clear();

        workspace.AnnounceHistoryCompactionFailure("note0.md", "core message");
        workspace.AnnounceHistoryCompactionFailure("note0.md", "core message");
        workspace.AnnounceHistoryCompactionFailure("note1.md", "other message");

        Assert.Equal(2, _announced.Count);
        var first = Assert.IsType<A11yEvent.HostComposed>(_announced[0]);
        Assert.Equal("core message", first.Text);
        Assert.Equal(A11yPriority.Medium, first.Priority);
    }

    [Fact]
    public void RestoreConflictAlertsWithTheRecordedTitleAndReloads()
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        _ = SaveVersion("note0.md", "# Note 0\n\nOld body.\n");
        // The tab opens NOW; a later direct session save makes its
        // saved hash stale, so the restore CAS must refuse (H7).
        workspace.OpenPath("note0.md");
        _ = SaveVersion("note0.md", "# Note 0\n\nExternal newer body.\n");
        workspace.History.Reload();
        var rows = workspace.History.DayGroups
            .SelectMany(group => group.Rows).ToList();
        HistoryVersionRow oldest = rows.Where(row => !row.IsMarker).Last();
        _announced.Clear();
        _alerts.Clear();

        workspace.RequestRestoreVersion(oldest);

        string alert = Assert.Single(_alerts);
        Assert.StartsWith("Restore failed: ", alert, StringComparison.Ordinal);
        Assert.Contains(
            "The file changed after history was loaded",
            alert,
            StringComparison.Ordinal);
        // No success announcement, and the disk kept the newer body.
        Assert.DoesNotContain(_announced, e => e is A11yEvent.RestoredVersionFrom);
        Assert.Contains(
            "External newer body",
            File.ReadAllText(Path.Combine(_root, "note0.md")),
            StringComparison.Ordinal);
    }

    [Fact]
    public void BaseFileRestoreIsCasGuardedWithoutAnEditorBuffer()
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        _ = SaveVersion("Guard.base", "views:\n  - type: table\n    name: One\n");
        _ = SaveVersion("Guard.base", "views:\n  - type: table\n    name: Two\n");
        workspace.History.NoteChanged("Guard.base");
        var rows = workspace.History.DayGroups
            .SelectMany(group => group.Rows).ToList();
        HistoryVersionRow oldest = rows.Where(row => !row.IsMarker).Last();
        // The loaded list is now STALE: an external write lands after
        // the head hash was captured. H12 + H7: the restore must stay
        // CAS-guarded even with no markdown buffer — a null expected
        // hash is an unconditional core save (the clobber this guard
        // exists to stop).
        _ = SaveVersion("Guard.base", "views:\n  - type: table\n    name: Three\n");
        _announced.Clear();
        _alerts.Clear();

        workspace.RequestRestoreVersion(oldest);

        string alert = Assert.Single(_alerts);
        Assert.StartsWith("Restore failed: ", alert, StringComparison.Ordinal);
        Assert.DoesNotContain(_announced, e => e is A11yEvent.RestoredVersionFrom);
        Assert.Contains(
            "name: Three",
            File.ReadAllText(Path.Combine(_root, "Guard.base")),
            StringComparison.Ordinal);
    }

    /// <summary>WB-2: the admitted restore's start-time CAS basis is a live
    /// MARKDOWN tab's saved hash — a <c>.base</c> tab has none (its saved
    /// hash is null), so its restore keeps the head hash staged for the
    /// path, and a stale one still alerts instead of reaching core as an
    /// unconditional save.</summary>
    [Fact]
    public void BaseFileRestoreWithItsTabOpenKeepsTheStagedHeadHash()
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        _ = SaveVersion("Guard.base", "views:\n  - type: table\n    name: One\n");
        _ = SaveVersion("Guard.base", "views:\n  - type: table\n    name: Two\n");
        workspace.OpenPath("Guard.base");
        WorkspaceTabViewModel tab = Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab);
        Assert.Equal("Guard.base", tab.Path);
        Assert.False(tab.IsMarkdown);
        Assert.Null(tab.SavedContentHash);
        workspace.History.NoteChanged("Guard.base");
        HistoryVersionRow oldest = workspace.History.DayGroups
            .SelectMany(group => group.Rows).Where(row => !row.IsMarker).Last();
        _ = SaveVersion("Guard.base", "views:\n  - type: table\n    name: Three\n");
        _announced.Clear();
        _alerts.Clear();

        workspace.RequestRestoreVersion(oldest);

        string alert = Assert.Single(_alerts);
        Assert.StartsWith("Restore failed: ", alert, StringComparison.Ordinal);
        Assert.DoesNotContain(_announced, e => e is A11yEvent.RestoredVersionFrom);
        Assert.Contains(
            "name: Three",
            File.ReadAllText(Path.Combine(_root, "Guard.base")),
            StringComparison.Ordinal);
    }

    /// <summary>Plan 47 CB-46 (46-22, #1955): Show History Panel says "History panel."
    /// once on an actual switch, and nothing with History already shown (contract H11).
    /// The leaf setter's own line renders the same sentence, so it stays silent under the
    /// command.</summary>
    [Fact]
    public void ShowHistoryPanelSaysHistoryPanelOnceOnAnActualSwitch()
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        _announced.Clear();

        workspace.ShowHistoryPanel();

        Assert.Equal([new A11yEvent.HistoryPanelShown()], PanelLines());
        Assert.True(workspace.IsRightPaneVisible);
        Assert.Equal("history", workspace.ActiveLeaf.Id);

        _announced.Clear();
        workspace.ShowHistoryPanel();

        Assert.Empty(PanelLines());
    }

    /// <summary>The panel lines announced: the command's own and the leaf setter's.</summary>
    private List<A11yEvent> PanelLines() =>
        [.. _announced.Where(line => line is A11yEvent.HistoryPanelShown or A11yEvent.LeafPanelShown)];

    [Fact]
    public void RevealRefreshesAStaleListIdempotently()
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        _ = SaveVersion("note0.md", "# Note 0\n\nFirst.\n");
        workspace.OpenPath("note0.md");
        workspace.History.Reload();
        int before = workspace.History.DayGroups
            .SelectMany(group => group.Rows).Count();
        // A version lands OUTSIDE the tab save funnel (a session-level
        // write): the visible list is now stale.
        _ = SaveVersion("note0.md", "# Note 0\n\nSecond.\n");

        // Contract H11: revealing the leaf refreshes idempotently.
        workspace.ShowHistoryPanel();

        int after = workspace.History.DayGroups
            .SelectMany(group => group.Rows).Count();
        Assert.Equal(before + 1, after);
    }

    /// <summary>Plan 47 CB-46 (#1989): a note that leaves the disk keeps
    /// its version list when the History leaf is shown again. The note is
    /// deleted and its tab marked missing; another leaf is shown, then
    /// History, and Show history runs on the shown leaf. Core keeps no
    /// version list for a path that left the index, so a reveal's reload
    /// would publish the list empty: the rows and the reader's row stay
    /// and no load runs. Once the note is saved back and its tab
    /// re-seated, the next reveal loads the list.</summary>
    [Fact]
    public void RevealingTheLeafKeepsTheRowsOfANoteGoneFromDisk()
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        HistoryViewModel history = workspace.History;
        _ = SaveVersion("note0.md", "# Note 0\n\nFirst.\n");
        _ = SaveVersion("note0.md", "# Note 0\n\nSecond.\n");
        workspace.OpenPath("note0.md");
        WorkspaceTabViewModel tab = workspace.ActiveGroup.ActiveTab!;
        workspace.ShowHistoryPanel();
        int rows = history.DayGroups.Sum(group => group.Rows.Count);
        Assert.True(rows > 0, "premise: the note's history never loaded");
        HistoryVersionRow reader = history.DayGroups.SelectMany(group => group.Rows).First();
        int loads = 0;
        history.LoadInterleaveForTests = () => Interlocked.Increment(ref loads);

        DeleteOnSta(_session, "note0.md");
        workspace.InvalidatePath("note0.md");
        Assert.True(tab.IsMissingFromDisk);
        workspace.ActiveLeaf = WorkspaceViewModel.Leaves.First(leaf => leaf.Id == "outline");
        workspace.ActiveLeaf = WorkspaceViewModel.Leaves.First(leaf => leaf.Id == "history");
        workspace.ShowHistoryPanel();

        Assert.Equal(rows, history.DayGroups.Sum(group => group.Rows.Count));
        Assert.Same(reader, history.DayGroups.SelectMany(group => group.Rows).First());
        Assert.Equal(0, Volatile.Read(ref loads));
        Assert.False(history.IsLoading);
        Assert.Null(history.LoadError);

        _ = SaveVersion("note0.md", "# Note 0\n\nBack.\n");
        workspace.ReseatMissingTabs();
        Assert.False(tab.IsMissingFromDisk);
        _ = Interlocked.Exchange(ref loads, 0);
        workspace.ActiveLeaf = WorkspaceViewModel.Leaves.First(leaf => leaf.Id == "outline");
        workspace.ActiveLeaf = WorkspaceViewModel.Leaves.First(leaf => leaf.Id == "history");

        Assert.True(Volatile.Read(ref loads) > 0, "the list was not reloaded once the note was back");
        Assert.Null(history.LoadError);
        Assert.NotEmpty(history.DayGroups);
    }

    /// <summary>Plan 47 CB-46 (#1989): the reveal holds only a list that
    /// shows rows. The list's first load fails, or
    /// (<paramref name="loadedBefore"/>) it loads and a later load fails, so
    /// it shows an error in place of the note's versions; the note is deleted
    /// and its tab marked missing while another leaf is shown. Revealing
    /// History loads the list: core
    /// gives an empty page for a path that left the index, and the panel
    /// shows its own empty state, with no error and nothing
    /// loading.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RevealingTheLeafLoadsANoteGoneFromDiskWhoseListShowsAnError(bool loadedBefore)
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        HistoryViewModel history = workspace.History;
        _ = SaveVersion("note0.md", "# Note 0\n\nFirst.\n");
        workspace.ActiveLeaf = WorkspaceViewModel.Leaves.First(leaf => leaf.Id == "outline");
        static VaultException Fault() => new VaultException.Io("injected history failure");
        history.LoadFaultForTests = loadedBefore ? null : Fault;
        workspace.OpenPath("note0.md");
        if (loadedBefore)
        {
            Assert.Null(history.LoadError);
            history.LoadFaultForTests = Fault;
            history.NoteSaved("note0.md");
        }

        history.LoadFaultForTests = null;
        WorkspaceTabViewModel tab = workspace.ActiveGroup.ActiveTab!;
        Assert.NotNull(history.LoadError);
        Assert.Equal(loadedBefore, history.DayGroups.Count > 0);
        int loads = 0;
        history.LoadInterleaveForTests = () => Interlocked.Increment(ref loads);

        DeleteOnSta(_session, "note0.md");
        workspace.InvalidatePath("note0.md");
        Assert.True(tab.IsMissingFromDisk);
        workspace.ShowHistoryPanel();

        Assert.True(Volatile.Read(ref loads) > 0, "the reveal did not load a list that shows an error");
        Assert.Equal("note0.md", history.Path);
        Assert.Null(history.LoadError);
        Assert.False(history.IsLoading);
        Assert.Empty(history.DayGroups);
        Assert.True(history.ShowEmptyState);
        Assert.Equal("Version history, 0 versions", history.HeaderText);
    }

    [Fact]
    public void VaultFileEventsRefreshTheActiveListOnly()
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        _ = SaveVersion("note0.md", "# Note 0\n\nFirst.\n");
        workspace.History.NoteChanged("note0.md");
        int before = workspace.History.DayGroups
            .SelectMany(group => group.Rows).Count();
        _ = SaveVersion("note0.md", "# Note 0\n\nSecond.\n");
        _ = SaveVersion("note1.md", "# Note 1\n\nUnrelated.\n");

        // HR-2's vault-event arm: a Modified for the ACTIVE path
        // refreshes; other paths are same-path no-ops.
        workspace.NotifyHistoryOfVaultChange("note1.md");
        Assert.Equal(
            before,
            workspace.History.DayGroups.SelectMany(group => group.Rows).Count());
        workspace.NotifyHistoryOfVaultChange("note0.md");

        Assert.Equal(
            before + 1,
            workspace.History.DayGroups.SelectMany(group => group.Rows).Count());
    }

    [Fact]
    public void CollapsePersistsAcrossReloadAndResetsOnSwitch()
    {
        _ = SaveVersion("note0.md", "# Note 0\n\nA.\n");
        HistoryViewModel history = NewHistory();
        history.NoteChanged("note0.md");
        history.DayGroups[0].IsCollapsed = true;

        // A save reload keeps the head group's stable id — collapse
        // survives (H4).
        history.NoteSaved("note0.md");
        Assert.True(history.DayGroups[0].IsCollapsed);

        // A note switch resets collapse (per-session, per-note).
        history.NoteChanged(null);
        history.NoteChanged("note0.md");
        Assert.False(history.DayGroups[0].IsCollapsed);
        history.Shutdown();
    }

    [Fact]
    public void SinceOpenUnchangedVerdictRendersNothing()
    {
        _ = SaveVersion("note0.md", "# Note 0\n\nStable.\n");
        HistoryViewModel history = NewHistory();
        history.ShowChangesSinceOpen = true;
        history.NoteChanged("note0.md");
        // Baseline marked; nothing changes; re-activate.
        history.NoteChanged(null);
        history.NoteChanged("note0.md");

        // Unchanged → None: the section stays absent (H8).
        Assert.Equal(HistorySinceOpenKind.None, history.SinceOpen.Kind);
        history.Shutdown();
    }

    [Fact]
    public void NotRecoverableDeletedRowsCarryTheRecordedLabels()
    {
        HistoryDeletedRow row = HistoryViewModel.MakeDeletedRow(
            new DeletedFileEntry("lost.md", null, false, 900));

        Assert.Equal("Deletion time unknown", row.DeletedText);
        // Size renders only for recoverable rows.
        Assert.Null(row.SizeText);
        Assert.EndsWith(
            "not restorable", row.AccessibleName, StringComparison.Ordinal);

        // The coordinator refuses without touching core (H10).
        using WorkspaceViewModel workspace = NewWorkspace();
        (bool ok, bool collision) = (true, true);
        workspace.RecoverDeletedFile(row, (result, destinationExists) =>
            (ok, collision) = (result, destinationExists));
        Assert.False(ok);
        Assert.False(collision);
    }

    [Fact]
    public void ShowOlderVersionsAppendsTheNextPageWithTheSameTotal()
    {
        for (int i = 1; i <= 56; i++)
        {
            _ = SaveVersion("pager.md", $"# Pager\n\nBody {i}.\n");
        }
        HistoryViewModel history = NewHistory();
        history.NoteChanged("pager.md");
        history.ShowMarkers = true;
        var firstPage = history.DayGroups.SelectMany(group => group.Rows).ToList();
        Assert.Equal(50, firstPage.Count);
        Assert.True(history.CanLoadOlder);
        string headerBefore = history.HeaderText;

        history.LoadOlder();

        Assert.Null(history.LoadError);
        var all = history.DayGroups.SelectMany(group => group.Rows).ToList();
        Assert.True(all.Count > firstPage.Count, "no older rows appended");
        // The append extends the SAME list: positions stay unique and
        // the header total (core's TotalFiltered) never moves (H3).
        Assert.Equal(
            all.Count, all.Select(row => row.PositionFromTail).Distinct().Count());
        Assert.Equal(headerBefore, history.HeaderText);
        Assert.False(history.CanLoadOlder);
        history.Shutdown();
    }

    [Fact]
    public void CompareAgainstCurrentWithoutAProviderIsSilent()
    {
        _ = SaveVersion("note0.md", "# Note 0\n\nBody.\n");
        HistoryViewModel history = NewHistory();
        history.NoteChanged("note0.md");
        var rows = history.DayGroups.SelectMany(group => group.Rows).ToList();

        // No comparable current state: a silent no-op (the mac guard),
        // never a host-composed error (HINV-1).
        history.CompareAgainstCurrent(rows[0]);

        Assert.Null(history.InlineDiff);
        history.Shutdown();
    }

    [Fact]
    public void FormatBytesMirrorsTheMacFileFormatter()
    {
        Assert.Equal("Zero KB", HistoryViewModel.FormatBytes(0));
        Assert.Equal("1 byte", HistoryViewModel.FormatBytes(1));
        Assert.Equal("512 bytes", HistoryViewModel.FormatBytes(512));
        Assert.Equal("2 KB", HistoryViewModel.FormatBytes(1_500));
        Assert.Equal("1.5 MB", HistoryViewModel.FormatBytes(1_500_000));
        Assert.Equal("1.25 GB", HistoryViewModel.FormatBytes(1_250_000_000));
    }

    [Fact]
    public void DestinationNoticesAreTheRecordedSentences()
    {
        Assert.Equal(
            "Save a copy of the version from July 19, 2026 at 9:41 AM "
            + "to a new file.",
            HistoryViewModel.RestoreAsNotice("July 19, 2026 at 9:41 AM"));
        // The pinned H10 collision sentence — the only thing telling
        // the user why the destination row appeared.
        Assert.Equal(
            "A file already exists at gone.md. Restore the deleted file "
            + "to a different location.",
            HistoryViewModel.DeletedCollisionNotice("gone.md"));
    }

    [Fact]
    public void DestinationStagingCapturesIdentityAtOpenAndDropsOnSwitch()
    {
        _ = SaveVersion("note0.md", "# Note 0\n\nA.\n");
        _ = SaveVersion("note0.md", "# Note 0\n\nB.\n");
        HistoryViewModel history = NewHistory();
        history.NoteChanged("note0.md");
        var rows = history.DayGroups.SelectMany(group => group.Rows).ToList();
        HistoryVersionRow oldest = rows.Where(row => !row.IsMarker).Last();

        history.OpenRestoreAsStaging(oldest, "note0 (restored).md");
        HistoryDestinationStaging staging =
            Assert.IsType<HistoryDestinationStaging>(history.DestinationStaging);
        Assert.Equal(oldest.ContentHashAfter, staging.VersionHash);
        Assert.Equal(oldest.AbsoluteDate, staging.FormattedDate);
        Assert.Equal(oldest.PositionFromTail, staging.AnchorPosition);

        // The draft survives a reload that shifts every position — the
        // staged identity is what commits, never "the row at that
        // position now" (capture-at-staging).
        history.UpdateDestinationDraft("elsewhere/copy.md");
        _ = SaveVersion("note0.md", "# Note 0\n\nC.\n");
        history.NoteSaved("note0.md");
        staging =
            Assert.IsType<HistoryDestinationStaging>(history.DestinationStaging);
        Assert.Equal(oldest.ContentHashAfter, staging.VersionHash);
        Assert.Equal("elsewhere/copy.md", staging.Draft);

        // A refusal stages for the render; same-row toggle closes; a
        // note switch drops the note-scoped staging.
        history.SetDestinationRefusal("A file already exists at x.");
        Assert.Equal(
            "A file already exists at x.", history.DestinationStaging?.Refusal);
        history.NoteChanged(null);
        Assert.Null(history.DestinationStaging);
        history.Shutdown();
    }

    [Fact]
    public void StagingTogglesByRowPositionNeverByHash()
    {
        // Duplicate content hashes are a GUARANTEED state (restoring
        // reproduces a hash; so does saving identical content) —
        // HINV-2: row identity is position, never hash (round 2).
        _ = SaveVersion("note0.md", "# Note 0\n\nAlpha.\n");
        _ = SaveVersion("note0.md", "# Note 0\n\nBeta.\n");
        _ = SaveVersion("note0.md", "# Note 0\n\nAlpha.\n");
        HistoryViewModel history = NewHistory();
        history.NoteChanged("note0.md");
        var rows = history.DayGroups
            .SelectMany(group => group.Rows)
            .Where(row => !row.IsMarker)
            .ToList();
        HistoryVersionRow head = rows.First();
        HistoryVersionRow twin = rows.Last();
        Assert.Equal(head.ContentHashAfter, twin.ContentHashAfter);
        Assert.NotEqual(head.PositionFromTail, twin.PositionFromTail);

        // Opening on the TWIN, then clicking the HEAD, must stage the
        // head — a hash-keyed toggle would CLOSE instead.
        history.OpenRestoreAsStaging(twin, "note0 (restored).md");
        history.OpenRestoreAsStaging(head, "note0 (restored).md");
        HistoryDestinationStaging staging =
            Assert.IsType<HistoryDestinationStaging>(history.DestinationStaging);
        Assert.Equal(head.PositionFromTail, staging.AnchorPosition);

        // The SAME row's second click is the toggle-close.
        history.OpenRestoreAsStaging(head, "note0 (restored).md");
        Assert.Null(history.DestinationStaging);
        history.Shutdown();
    }

    // ---- The surface, shown ---------------------------------------------

    /// <summary>
    /// #2050 (the Panels cut): a deleted file's Restore button is named
    /// "Restore, " and the file's path. With the string "Restore" as its
    /// content, the button's automation peer read an underscore in that name
    /// as an access-key marker and dropped it, so a deleted
    /// <c>my_notes/old_file.md</c> was "Restore, mynotes/old_file.md".
    /// The label paints its presenter's colour through
    /// <c>TakesItsPresentersColour</c>, a copy of the binding #2055 added to
    /// the embed card (<c>EditorEmbedPreview</c>), and
    /// <c>DataHeaderAccessKeyTests</c> proves that binding there under the
    /// app's Fluent layers, pressed and disabled. This bare window's theme
    /// gives the presenter and the button the same colour in every state it
    /// can reach, so the colour cannot be read here.
    /// </summary>
    [Fact]
    public void ADeletedFilesRestoreButtonKeepsThePathsUnderscores()
    {
        const string deletedPath = "my_notes/old_file.md";
        const string name = "Restore, " + deletedPath;
        using var scenario = new DeletedVaultScenario(
            first =>
            {
                _ = first.SaveText(
                    deletedPath, "# Old file\n\nSaved before deletion.\n",
                    expectedContentHash: null);
                DeleteOnSta(first, deletedPath);
            },
            prepare: root => Directory.CreateDirectory(Path.Combine(root, "my_notes")));
        StaThread.RunPumped(() =>
        {
            using var host = new ShownHistory(new HistoryViewModel(scenario.Session, synchronousForTests: true));
            host.ElementWithId<RadioButton>("HistorySegmentDeleted").IsChecked = true;
            Assert.True(
                PumpedDispatcher.PumpUntil(() => !host.History.IsDeletedLoading && host.History.DeletedRows.Count > 0),
                "premise: the Deleted segment never listed its rows.");
            PumpedDispatcher.Drain();
            HistoryDeletedRow deleted = Assert.Single(
                host.History.DeletedRows,
                row => string.Equals(row.Path, deletedPath, StringComparison.Ordinal));
            Assert.True(deleted.Recoverable, $"premise: {deletedPath} is listed but not restorable.");
            Button restore = ShownShell.Descendants(host.View).OfType<Button>()
                .Single(button => AutomationProperties.GetName(button) == name);

            string? spoken = UIElementAutomationPeer.CreatePeerForElement(restore)?.GetName();
            Assert.True(spoken == name, $"the Restore button's peer is named \"{spoken}\", not \"{name}\"");
        });
    }

    /// <summary>
    /// 1955/7062231830.1: Restore As on a version row opens the "Destination
    /// path" box and puts the keys in it, its text selected. The box's Loaded
    /// handler focused it, and the render's own focus restore, queued at Input
    /// before the rebuild, ran after Loaded and put the keys back on the
    /// rebuilt "Restore As…" button.
    /// </summary>
    [Fact]
    public void RestoreAsPutsTheKeysInTheDestinationBox() => StaThread.RunPumped(() =>
    {
        using ShownHistory host = HistoryWithTwoVersions();
        Button restoreAs = host.FirstRestoreAsButton();
        Assert.True(restoreAs.Focus(), "premise: the Restore As button refused the keys.");

        restoreAs.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        PumpedDispatcher.Drain();

        Assert.True(host.History.DestinationStaging is not null, "premise: Restore As opened no destination row.");
        IInputElement focused = Keyboard.FocusedElement;
        Assert.True(
            focused is TextBox { } held && AutomationProperties.GetAutomationId(held) == "HistoryRestoreAsRow",
            $"Restore As opened its destination row, but {Describe(focused)} holds the keys, not the Destination path box");
        var box = (TextBox)focused;
        Assert.True(
            box.Text.Length > 0 && box.SelectionLength == box.Text.Length,
            $"the box holds the keys with \"{box.SelectedText}\" of \"{box.Text}\" selected, not its whole text");
    });

    /// <summary>1955/7062231830.1's other half: the box takes the keys once,
    /// when its row opens. With the row open, the reader moves the keys
    /// elsewhere in the surface and a save republishes the list: the keys
    /// stay where the reader put them.</summary>
    [Fact]
    public void ARepublishUnderAnOpenDestinationRowLeavesTheKeysWhereTheReaderPutThem() => StaThread.RunPumped(() =>
    {
        using ShownHistory host = HistoryWithTwoVersions();
        Button restoreAs = host.FirstRestoreAsButton();
        Assert.True(restoreAs.Focus(), "premise: the Restore As button refused the keys.");
        restoreAs.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        PumpedDispatcher.Drain();
        Assert.True(host.History.DestinationStaging is not null, "premise: Restore As opened no destination row.");
        CheckBox markers = host.ElementWithId<CheckBox>("HistoryShowMarkers");
        Assert.True(markers.Focus(), "premise: the Show markers box refused the keys.");
        int publications = 0;
        host.History.Published += (_, _) => publications++;

        _ = SaveVersion("note0.md", "# Note 0\n\nC.\n");
        host.History.NoteSaved("note0.md");
        Assert.True(
            PumpedDispatcher.PumpUntil(() => publications > 0 && !host.History.IsLoading),
            "premise: the save's reload never republished the list.");
        PumpedDispatcher.Drain();

        Assert.True(host.History.DestinationStaging is not null, "premise: the republish closed the destination row.");
        IInputElement focused = Keyboard.FocusedElement;
        Assert.True(
            focused is CheckBox { } kept && AutomationProperties.GetAutomationId(kept) == "HistoryShowMarkers",
            $"the republish moved the keys from Show markers to {Describe(focused)}");
    });

    /// <summary>A guard for 1955/7062231830.1's fix: a refusal staged on an
    /// open destination row still takes the keys first, on its own named
    /// block (<c>TryFocusFreshRefusal</c>), never the box.</summary>
    [Fact]
    public void ARefusalOnAnOpenDestinationRowStillTakesTheKeys() => StaThread.RunPumped(() =>
    {
        using ShownHistory host = HistoryWithTwoVersions();
        Button restoreAs = host.FirstRestoreAsButton();
        Assert.True(restoreAs.Focus(), "premise: the Restore As button refused the keys.");
        restoreAs.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        PumpedDispatcher.Drain();
        Assert.True(host.History.DestinationStaging is not null, "premise: Restore As opened no destination row.");

        host.History.SetDestinationRefusal("A file already exists at note0 (restored).md.");
        PumpedDispatcher.Drain();

        IInputElement focused = Keyboard.FocusedElement;
        Assert.True(
            focused is TextBlock { } refusal && AutomationProperties.GetAutomationId(refusal) == "HistoryRestoreAsRowRefusal",
            $"the refusal was staged, but {Describe(focused)} holds the keys, not the refusal");
    });

    /// <summary>
    /// Plan 47 CB-46 red team F1: Restore on a deleted file whose Recover As
    /// row is already open stages an equal row, so nothing renders, and the
    /// box's focus request stayed armed. The next republish of the Deleted
    /// segment took the keys into the box from wherever the reader had put
    /// them. Now a request whose open renders nothing is dropped: the
    /// republish never hands the box the keys.
    /// </summary>
    [Fact]
    public void ASecondRestoreOnAnOpenRecoverAsRowArmsNoLaterLanding()
    {
        using DeletedVaultScenario scenario = DeletedFileScenario("gone.md");
        StaThread.RunPumped(() =>
        {
            using ShownHistory host = ShownDeleted(scenario, "gone.md");
            host.History.RecoverFromSurface = (_, done) => done(false, true);
            Button restore = host.RestoreButtonFor("gone.md");
            Assert.True(restore.Focus(), "premise: the Restore button refused the keys.");
            restore.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            PumpedDispatcher.Drain();
            Assert.True(
                host.History.DestinationStaging is { ForDeletedFile: true },
                "premise: the collision opened no Recover As row.");
            RadioButton segment = host.ElementWithId<RadioButton>("HistorySegmentDeleted");
            Assert.True(segment.Focus(), "premise: the Deleted segment refused the keys.");
            host.RestoreButtonFor("gone.md").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            PumpedDispatcher.Drain();
            var trail = new List<string>();
            Keyboard.AddGotKeyboardFocusHandler(host.Window, (_, e) => trail.Add(Describe(e.NewFocus)));

            host.History.LoadDeletedFiles();
            Assert.True(
                PumpedDispatcher.PumpUntil(() => !host.History.IsDeletedLoading),
                "premise: the Deleted segment never republished.");
            PumpedDispatcher.Drain();

            Assert.True(
                !trail.Any(entry => entry.Contains("'HistoryRecoverAsRow'", StringComparison.Ordinal)),
                $"the republish took the keys into the Recover As box; trail: {string.Join(" → ", trail)}");
            Assert.True(
                ReferenceEquals(segment, Keyboard.FocusedElement),
                $"the republish moved the keys from the Deleted segment to {Describe(Keyboard.FocusedElement)}");
        });
    }

    /// <summary>
    /// Plan 47 CB-46 red team F5: a republish renders, and its focus step is
    /// queued; before it runs, the reader presses Restore As. The older step
    /// spent the box's request on the box, and the newer one then restored
    /// its own focus key, the Restore As button. Now only the newest render's
    /// step acts, so the keys end in the box.
    /// </summary>
    [Fact]
    public void ARepublishQueuedJustBeforeRestoreAsLeavesTheKeysInTheBox() => StaThread.RunPumped(() =>
    {
        using ShownHistory host = HistoryWithTwoVersions();
        Button before = host.FirstRestoreAsButton();
        Assert.True(before.Focus(), "premise: the Restore As button refused the keys.");
        _ = SaveVersion("note0.md", "# Note 0\n\nC.\n");

        // Synchronous: the reload publishes inline and its renders queue
        // their focus steps; none has run yet.
        host.History.NoteSaved("note0.md");
        Assert.False(host.History.IsLoading, "premise: the synchronous reload did not publish inline.");

        // The rebuilt rows sit in the day groups' Expanders, whose content
        // enters the visual tree when a layout pass applies their
        // templates. The layout pass realizes them and runs no queued
        // dispatcher work, so the focus steps still have not run.
        host.Window.UpdateLayout();
        Button restoreAs = host.FirstRestoreAsButton();
        Assert.False(ReferenceEquals(before, restoreAs), "premise: the republish did not rebuild the rows.");
        Assert.True(restoreAs.Focus(), "premise: the rebuilt Restore As button refused the keys.");
        restoreAs.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        PumpedDispatcher.Drain();

        Assert.True(host.History.DestinationStaging is not null, "premise: Restore As opened no destination row.");
        IInputElement focused = Keyboard.FocusedElement;
        Assert.True(
            focused is TextBox { } held && AutomationProperties.GetAutomationId(held) == "HistoryRestoreAsRow",
            $"a republish queued before Restore As left the keys on {Describe(focused)}, not the Destination path box");
    });

    /// <summary>
    /// Plan 47 CB-46 red team F3: Restore on a deleted file runs the recover,
    /// and a destination that exists opens the Recover As row when the
    /// recover answers, later. By then the reader may have moved on; the
    /// row's box took the keys back from wherever they were. Now the box
    /// takes them only while they are still in the History surface.
    /// </summary>
    [Fact]
    public void ARecoverAsRowThatOpensAfterTheKeysLeftTheSurfaceLeavesThemThere()
    {
        using DeletedVaultScenario scenario = DeletedFileScenario("gone.md");
        StaThread.RunPumped(() =>
        {
            using ShownHistory host = ShownDeleted(scenario, "gone.md");
            Action<bool, bool>? answer = null;
            host.History.RecoverFromSurface = (_, done) => answer = done;
            Button restore = host.RestoreButtonFor("gone.md");
            Assert.True(restore.Focus(), "premise: the Restore button refused the keys.");
            restore.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            PumpedDispatcher.Drain();
            Assert.True(answer is not null, "premise: Restore started no recover.");
            Assert.True(host.Outside.Focus(), "premise: the stop outside the surface refused the keys.");

            answer!(false, true);
            PumpedDispatcher.Drain();

            Assert.True(
                host.History.DestinationStaging is { ForDeletedFile: true },
                "premise: the collision opened no Recover As row.");
            Assert.True(
                ReferenceEquals(host.Outside, Keyboard.FocusedElement),
                $"the Recover As row took the keys from outside the surface to {Describe(Keyboard.FocusedElement)}");
        });
    }

    /// <summary>#2233: an Enter pressed on Restore As… and held. The press opens the destination
    /// row with the keys in its box, and the rest of the hold commits nothing, so the suggested
    /// path is not written before the reader has heard it. Each repeat committed it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnEnterHeldOnRestoreAsCommitsNothing(bool underNvda) => StaThread.RunPumped(() =>
    {
        using ShownHistory host = HistoryWithTwoVersions();
        var commits = new List<string>();
        host.History.RestoreAsFromSurface = (_, _, destination, _) => commits.Add(destination);
        host.TakeTheKeysTo(host.FirstRestoreAsButton());
        using var keys = new TimedKeys(host.Window);

        keys.Down(0);
        TextBox box = host.TheDestinationBox("HistoryRestoreAsRow");
        string suggested = box.Text;
        HoldOn(keys, underNvda);

        Assert.True(commits.Count == 0, $"an Enter held on Restore As… committed {commits.Count} times, to {string.Join(", ", commits)}");
        Assert.Equal(suggested, box.Text);
    });

    /// <summary>The same for Restore on a deleted file whose path is taken: the press opens the
    /// Recover As row, and the rest of the hold commits nothing.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnEnterHeldOnADeletedFilesRestoreCommitsNoRecoverAs(bool underNvda)
    {
        using DeletedVaultScenario scenario = DeletedFileScenario("gone.md");
        StaThread.RunPumped(() =>
        {
            using ShownHistory host = ShownDeleted(scenario, "gone.md");
            host.History.RecoverFromSurface = (_, done) => done(false, true);
            var commits = new List<string>();
            host.History.RecoverAsFromSurface = (_, destination, _) => commits.Add(destination);
            host.TakeTheKeysTo(host.RestoreButtonFor("gone.md"));
            using var keys = new TimedKeys(host.Window);

            keys.Down(0);
            TextBox box = host.TheDestinationBox("HistoryRecoverAsRow");
            string suggested = box.Text;
            HoldOn(keys, underNvda);

            Assert.True(commits.Count == 0, $"an Enter held on Restore committed Recover As {commits.Count} times, to {string.Join(", ", commits)}");
            Assert.Equal(suggested, box.Text);
        });
    }

    /// <summary>A new Enter in the destination box commits its path once, as it did (green on
    /// both).</summary>
    [Fact]
    public void ANewEnterInTheDestinationBoxCommitsOnce() => StaThread.RunPumped(() =>
    {
        using ShownHistory host = HistoryWithTwoVersions();
        var commits = new List<string>();
        host.History.RestoreAsFromSurface = (_, _, destination, _) => commits.Add(destination);
        host.TakeTheKeysTo(host.FirstRestoreAsButton());
        host.FirstRestoreAsButton().RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        TextBox box = host.TheDestinationBox("HistoryRestoreAsRow");

        HeldKeys.Down(host.Window, Key.Enter, held: false);
        HeldKeys.Up(host.Window, Key.Enter);

        Assert.Equal(box.Text, Assert.Single(commits));
    });

    /// <summary>An Enter in the box that may be the first repeat of the one that pressed Restore
    /// As… is held back. With no other Enter after it, it commits, once (green on both: unfenced,
    /// it committed at once).</summary>
    [Fact]
    public void AnEnterHeldBackInTheDestinationBoxCommitsOnce() => StaThread.RunPumped(() =>
    {
        using ShownHistory host = HistoryWithTwoVersions();
        var commits = new List<string>();
        host.History.RestoreAsFromSurface = (_, _, destination, _) => commits.Add(destination);
        host.TakeTheKeysTo(host.FirstRestoreAsButton());
        using var keys = new TimedKeys(host.Window);
        keys.Pair(0);
        TextBox box = host.TheDestinationBox("HistoryRestoreAsRow");

        keys.Pair(400);
        if (keys.HeldOneBack)
        {
            keys.NoOtherEnterCame();
        }

        Assert.Equal(box.Text, Assert.Single(commits));
    });

    /// <summary>A screen reader or dictation sets the box's path while such an Enter is held back:
    /// nothing is committed, and the box keeps the new path for the next Enter.</summary>
    [Fact]
    public void AnEnterHeldBackCommitsNothingOnceThePathChanges() => StaThread.RunPumped(() =>
    {
        using ShownHistory host = HistoryWithTwoVersions();
        var commits = new List<string>();
        host.History.RestoreAsFromSurface = (_, _, destination, _) => commits.Add(destination);
        host.TakeTheKeysTo(host.FirstRestoreAsButton());
        using var keys = new TimedKeys(host.Window);
        keys.Pair(0);
        TextBox box = host.TheDestinationBox("HistoryRestoreAsRow");
        keys.Pair(400);

        Assert.IsAssignableFrom<IValueProvider>(
            UIElementAutomationPeer.CreatePeerForElement(box).GetPattern(PatternInterface.Value)).SetValue("set later.md");
        Assert.True(box.Text == "set later.md", "premise: UI Automation did not set the box's path");
        if (keys.HeldOneBack)
        {
            keys.NoOtherEnterCame();
        }

        Assert.True(commits.Count == 0, $"the Enter committed {string.Join(", ", commits)} after the path changed");
        Assert.Equal("set later.md", box.Text);
    });

    /// <summary>A save republishes the history while such an Enter is held back, and the
    /// republish rebuilds the row and its box. The row is still staged with the same path, so
    /// the press still commits it, once. Held by the box, the press went with it, and nothing
    /// was committed or said. At base the Enter committed at once, before the republish, so the
    /// premise that it was held back fails there.</summary>
    [Fact]
    public void AnEnterHeldBackStillCommitsOnceARepublishRebuildsTheBox() => StaThread.RunPumped(() =>
    {
        using ShownHistory host = HistoryWithTwoVersions();
        var commits = new List<string>();
        host.History.RestoreAsFromSurface = (_, _, destination, _) => commits.Add(destination);
        host.TakeTheKeysTo(host.FirstRestoreAsButton());
        using var keys = new TimedKeys(host.Window);
        keys.Pair(0);
        TextBox box = host.TheDestinationBox("HistoryRestoreAsRow");
        string suggested = box.Text;
        keys.Pair(400);
        Assert.True(keys.HeldOneBack, "premise: the Enter in the box was not held back");

        _ = SaveVersion("note0.md", "# Note 0\n\nC.\n");
        host.History.NoteSaved("note0.md");
        Assert.True(
            PumpedDispatcher.PumpUntil(() => !host.History.IsLoading),
            "premise: the save's republish never ended.");
        host.Window.UpdateLayout();
        Assert.True(host.History.DestinationStaging is not null, "premise: the republish closed the destination row.");
        TextBox rebuilt = host.ElementWithId<TextBox>("HistoryRestoreAsRow");
        Assert.False(ReferenceEquals(box, rebuilt), "premise: the republish did not rebuild the box.");
        keys.NoOtherEnterCame();

        Assert.Equal(suggested, Assert.Single(commits));
    });

    /// <summary>A screen reader moves the keys by UI Automation, with no key, from the box to
    /// another row's button while such an Enter is held back. The keys stay in the surface,
    /// which holds the press, so the press was not dropped, and it committed the path after the
    /// reader had moved on. Nothing is committed, and the keys stay where the reader put
    /// them.</summary>
    [Fact]
    public void AnEnterHeldBackCommitsNothingOnceTheKeysMoveToAnotherButton() => StaThread.RunPumped(() =>
    {
        using ShownHistory host = HistoryWithTwoVersions();
        var commits = new List<string>();
        host.History.RestoreAsFromSurface = (_, _, destination, _) => commits.Add(destination);
        host.TakeTheKeysTo(host.FirstRestoreAsButton());
        using var keys = new TimedKeys(host.Window);
        keys.Pair(0);
        _ = host.TheDestinationBox("HistoryRestoreAsRow");
        keys.Pair(400);
        Assert.True(keys.HeldOneBack, "premise: the Enter in the box was not held back");

        Button other = ShownShell.Descendants(host.View).OfType<Button>().Last(button =>
            button.IsEnabled
            && AutomationProperties.GetAutomationId(button) is { } id
            && id.StartsWith("HistoryRow", StringComparison.Ordinal));
        Assert.False(ReferenceEquals(other, host.FirstRestoreAsButton()), "premise: the other row's button is the open row's Restore As…");
        UIElementAutomationPeer.CreatePeerForElement(other).SetFocus();
        Assert.True(ReferenceEquals(other, Keyboard.FocusedElement), $"premise: UI Automation did not move the keys to {Describe(other)} (they are on {Describe(Keyboard.FocusedElement)})");
        keys.NoOtherEnterCame();

        Assert.True(commits.Count == 0, $"the Enter held back committed {string.Join(", ", commits)} after the keys moved to {Describe(other)}");
        Assert.True(ReferenceEquals(other, Keyboard.FocusedElement), $"the keys are on {Describe(Keyboard.FocusedElement)}, not {Describe(other)}");
    });

    /// <summary>#2233: an Enter held on a version's Restore…. Its box takes the keys, and its
    /// default button, Cancel, gives them back to Restore…, so a repeat answered the box and the
    /// next pressed Restore… again: the box opened once a repeat. Here the box is the history's
    /// own seam, which answers at once, so each repeat at base reached Restore…; the fact shows
    /// the fence, and counts the box's openings.</summary>
    [Fact]
    public void AHeldEnterOnRestoreOpensItsBoxOnce() => StaThread.RunPumped(() =>
    {
        using ShownHistory host = HistoryWithTwoVersions();
        int asked = 0;
        host.History.RestoreFromSurface = _ => asked++;
        Button restore = ShownShell.Descendants(host.View).OfType<Button>().First(button =>
            AutomationProperties.GetAutomationId(button) is { } id
            && id.StartsWith("HistoryRowRestore", StringComparison.Ordinal)
            && !id.StartsWith("HistoryRowRestoreAs", StringComparison.Ordinal)
            && button.IsEnabled);
        host.TakeTheKeysTo(restore);

        HeldKeys.Hold(host.Window, Key.Enter, repeats: 6);
        PumpedDispatcher.Drain();

        Assert.True(asked == 1, $"a held Enter opened Restore…'s box {asked} times");
        Assert.True(ReferenceEquals(Keyboard.FocusedElement, restore), $"the keys are on {Describe(Keyboard.FocusedElement)}, not Restore…");
    });

    /// <summary>#2233: an Enter held on a deleted file's Restore whose recover fails. The failure
    /// opens an alert, an OK box, whose OK gives the keys back to Restore, so the rest of the
    /// hold ran the recover again and alerted once a repeat. The alert is the workspace's, which
    /// this harness does not build. Here the recover is the history's own seam, which fails at
    /// once and leaves the keys on Restore, so each repeat at base reached Restore; the fact
    /// shows the fence, and counts the recovers, one alert each.</summary>
    [Fact]
    public void AHeldEnterOnADeletedFilesRestoreThatFailsRecoversOnce()
    {
        using DeletedVaultScenario scenario = DeletedFileScenario("gone.md");
        StaThread.RunPumped(() =>
        {
            using ShownHistory host = ShownDeleted(scenario, "gone.md");
            int recovers = 0;
            host.History.RecoverFromSurface = (_, done) =>
            {
                recovers++;
                done(false, false);
            };
            Button restore = host.RestoreButtonFor("gone.md");
            host.TakeTheKeysTo(restore);

            HeldKeys.Hold(host.Window, Key.Enter, repeats: 6);
            PumpedDispatcher.Drain();

            Assert.True(recovers == 1, $"a held Enter ran the deleted file's recover {recovers} times, one alert each");
            Assert.True(ReferenceEquals(Keyboard.FocusedElement, restore), $"the keys are on {Describe(Keyboard.FocusedElement)}, not Restore");
        });
    }

    /// <summary>Escape in the wait of an Enter held back in the destination box: the row closes,
    /// and nothing is committed, then or once the wait would have ended. The held-back Enter acted
    /// ahead of every other key, Escape too, so it committed the path ahead of the box's own
    /// Escape.</summary>
    [Fact]
    public void EscapeInTheWaitCommitsNothingAndClosesTheDestinationRow() => StaThread.RunPumped(() =>
    {
        using ShownHistory host = HistoryWithTwoVersions();
        var commits = new List<string>();
        host.History.RestoreAsFromSurface = (_, _, destination, _) => commits.Add(destination);
        host.TakeTheKeysTo(host.FirstRestoreAsButton());
        using var keys = new TimedKeys(host.Window);
        keys.Pair(0);
        _ = host.TheDestinationBox("HistoryRestoreAsRow");
        keys.Pair(400);
        Assert.True(commits.Count == 0 && keys.HeldOneBack, "premise: the Enter in the box was not held back");

        keys.Down(450, Key.Escape);
        keys.Up(530, Key.Escape);
        keys.NoOtherEnterCame();

        Assert.True(commits.Count == 0, $"Escape in the wait of the Enter held back in the box committed {string.Join(", ", commits)}");
        Assert.True(host.History.DestinationStaging is null, "Escape in the wait left the destination row open");
    });

    /// <summary>The rest of a hold whose press the keyboard sent: the keyboard's own repeats, or
    /// the pairs NVDA sends once it takes the hold over.</summary>
    private static void HoldOn(TimedKeys keys, bool underNvda)
    {
        if (underNvda)
        {
            keys.PairsAfterARawPress(516, 3);
        }
        else
        {
            keys.RawRepeats(500, 3);
            keys.Up(600);
        }
    }

    /// <summary>A vault whose <paramref name="path"/> was saved through Slate
    /// and then deleted, listed in the second session.</summary>
    private static DeletedVaultScenario DeletedFileScenario(string path) =>
        new(first =>
        {
            _ = first.SaveText(path, "# Gone\n\nSaved before deletion.\n", expectedContentHash: null);
            DeleteOnSta(first, path);
        });

    /// <summary>The surface over <paramref name="scenario"/> on its Deleted
    /// segment, once its rows list <paramref name="path"/> as restorable.</summary>
    private static ShownHistory ShownDeleted(DeletedVaultScenario scenario, string path)
    {
        var host = new ShownHistory(new HistoryViewModel(scenario.Session, synchronousForTests: true));
        try
        {
            host.ElementWithId<RadioButton>("HistorySegmentDeleted").IsChecked = true;
            Assert.True(
                PumpedDispatcher.PumpUntil(() => !host.History.IsDeletedLoading
                    && host.History.DeletedRows.Any(row => row.Path == path && row.Recoverable)),
                $"premise: the Deleted segment never listed {path} as restorable.");
            PumpedDispatcher.Drain();
            return host;
        }
        catch
        {
            host.Dispose();
            throw;
        }
    }

    /// <summary>Plan 47 CB-46, 46-51b (#2190): a second refused Enter in a Restore As row
    /// puts the keys on its refusal again when the refusal reads as the first did: the wait
    /// line during a change, or the same taken path. The row keeps its path. Each press is a
    /// finger's, with its own message times: posted keys carry the clock's, and two presses
    /// posted at once put the first one's key-up and the second one's key-down in one step of
    /// it, after a key-up where no press was made, which the held-Enter rule reads as NVDA
    /// taking a hold over, so the second press did nothing. Red at the base, where an equal
    /// refusal staged nothing new, so the second press left the keys in the box and the
    /// reader heard nothing.</summary>
    [Theory]
    [InlineData("Wait for the current file operation to finish.")]
    [InlineData("A file already exists at note0 (restored).md. Choose a different name.")]
    public void ASecondRefusedEnterInAHistoryRowFocusesItsRefusalAgain(string refusal) => StaThread.RunPumped(() =>
    {
        using ShownHistory host = HistoryWithTwoVersions();
        var commits = new List<string>();
        host.History.RestoreAsFromSurface = (_, _, destination, done) =>
        {
            commits.Add(destination);
            done(false, refusal);
        };
        host.TakeTheKeysTo(host.FirstRestoreAsButton());
        host.FirstRestoreAsButton().RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        string path = host.TheDestinationBox("HistoryRestoreAsRow").Text;
        using var keys = new TimedKeys(host.Window);
        var landed = new List<string>();

        for (int press = 1; press <= 2; press++)
        {
            TextBox box = host.ElementWithId<TextBox>("HistoryRestoreAsRow");
            Assert.True(
                box.Focus() && ReferenceEquals(box, Keyboard.FocusedElement),
                $"premise: the box refused the keys before press {press} (they are on {Describe(Keyboard.FocusedElement)})");
            // A finger's press: its key-up 120 ms after its key-down, and the next press a
            // second after the last.
            int at = (press - 1) * 1000;
            keys.Down(at);
            keys.Up(at + 120);
            PumpedDispatcher.Drain();
            IInputElement focused = Keyboard.FocusedElement;
            landed.Add(focused is TextBlock block && AutomationProperties.GetAutomationId(block) == "HistoryRestoreAsRowRefusal"
                ? $"press {press}: on the refusal"
                : $"press {press}: on {Describe(focused)}");
        }

        Assert.Equal([path, path], commits);
        Assert.Equal(["press 1: on the refusal", "press 2: on the refusal"], landed);
        Assert.Equal(path, host.ElementWithId<TextBox>("HistoryRestoreAsRow").Text);
    });

    /// <summary>note0.md with two saved versions, its history loaded and
    /// shown.</summary>
    private ShownHistory HistoryWithTwoVersions()
    {
        _ = SaveVersion("note0.md", "# Note 0\n\nA.\n");
        _ = SaveVersion("note0.md", "# Note 0\n\nB.\n");
        HistoryViewModel history = NewHistory();
        history.NoteChanged("note0.md");
        var host = new ShownHistory(history);
        Assert.True(
            PumpedDispatcher.PumpUntil(() => !history.IsLoading && history.DayGroups.Count > 0),
            "premise: note0.md's history never loaded its versions.");
        PumpedDispatcher.Drain();
        return host;
    }

    private static string Describe(IInputElement? element) => element switch
    {
        null => "nothing",
        FrameworkElement framework =>
            $"{framework.GetType().Name} '{AutomationProperties.GetAutomationId(framework)}' {AutomationProperties.GetName(framework)}".TrimEnd(),
        _ => element.GetType().Name,
    };

    /// <summary>The history surface in a window of its own, shown and never
    /// activated, over <paramref name="history"/>.</summary>
    private sealed class ShownHistory : IDisposable
    {
        private readonly Window _window;

        public ShownHistory(HistoryViewModel history)
        {
            History = history;
            View = new HistorySurfaceView { Model = history };
            Outside = new Button { Content = "Outside" };
            var content = new DockPanel();
            DockPanel.SetDock(Outside, Dock.Top);
            content.Children.Add(Outside);
            content.Children.Add(View);
            _window = new Window
            {
                Content = content,
                Width = 900,
                Height = 700,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.None,
                ShowActivated = false,
            };
            // As the shell's window does: every key passes the held-key rule on its way (#2233).
            _window.PreviewKeyDown += (_, e) => HeldKey.Saw(e);
            _window.PreviewKeyUp += (_, e) => HeldKey.Saw(e);
            _window.Show();
            _window.UpdateLayout();
            PumpedDispatcher.Drain();
        }

        public HistoryViewModel History { get; }

        public HistorySurfaceView View { get; }

        /// <summary>A stop in the window outside the surface (the editor's
        /// or another leaf's place).</summary>
        public Button Outside { get; }

        public Window Window => _window;

        /// <summary>A deleted file's "Restore" button, by its path.</summary>
        public Button RestoreButtonFor(string path) =>
            ShownShell.Descendants(View).OfType<Button>()
                .Single(button => AutomationProperties.GetName(button) == $"Restore, {path}");

        public T ElementWithId<T>(string automationId)
            where T : FrameworkElement =>
            ShownShell.Descendants(View).OfType<T>()
                .First(element => AutomationProperties.GetAutomationId(element) == automationId);

        /// <summary>The window activated and the keys on <paramref name="button"/>, for keys
        /// sent to the window.</summary>
        public void TakeTheKeysTo(Button button)
        {
            _ = _window.Activate();
            PumpedDispatcher.Drain();
            Assert.True(
                button.Focus() && ReferenceEquals(button, Keyboard.FocusedElement),
                $"keyboard premise: {Describe(button)} could not take the keys (they are on {Describe(Keyboard.FocusedElement)})");
        }

        /// <summary>The destination row's box, once it holds the keys.</summary>
        public TextBox TheDestinationBox(string automationId)
        {
            Assert.True(
                PumpedDispatcher.PumpUntil(() => Keyboard.FocusedElement is TextBox box && AutomationProperties.GetAutomationId(box) == automationId),
                $"premise: the {automationId} box did not take the keys (they are on {Describe(Keyboard.FocusedElement)})");
            PumpedDispatcher.Drain();
            return (TextBox)Keyboard.FocusedElement;
        }

        /// <summary>The newest shown version row's "Restore As…" button.</summary>
        public Button FirstRestoreAsButton() =>
            ShownShell.Descendants(View).OfType<Button>()
                .First(button => AutomationProperties.GetAutomationId(button)
                    .StartsWith("HistoryRowRestoreAs", StringComparison.Ordinal));

        public void Dispose()
        {
            _window.Close();
            History.Shutdown();
        }
    }
}
