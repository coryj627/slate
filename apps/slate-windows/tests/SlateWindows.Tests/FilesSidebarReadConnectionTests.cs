// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.Concurrent;
using System.Diagnostics;
using SlateWindows.Canvas;
using SlateWindows.FileManagement;
using uniffi.slate_uniffi;

namespace SlateWindows.Tests;

/// <summary>
/// Plan 47 CB-45c (#1718): the Files tree, the tag tree, the dual pane, Move
/// to and the Canvas pickers read on the session's read connection, so a
/// gesture during a rescan answers from the index as it stood before the
/// scan instead of waiting for the scan's end. Each fact holds a real rescan
/// inside its first <c>FileIndexed</c> callback (CB-45b's fact 13 shape:
/// core calls it on the scan's thread with the session's connection held
/// and the scan's transaction open) and asks a surface to answer within
/// <see cref="Deadline"/>, with the scan still holding. The hold lets go by
/// itself after <see cref="HoldLimit"/>, four times the deadline, so on a
/// build where the surface waits for the scan the fact fails on its
/// deadline instead of hanging, and a loaded machine does not fail a
/// surface that did not wait.
/// </summary>
public sealed class FilesSidebarReadConnectionTests
{
    private static readonly TimeSpan Deadline = TimeSpan.FromMilliseconds(2_500);
    private static readonly TimeSpan HoldLimit = TimeSpan.FromSeconds(10);

    /// <summary>W1 (<c>tag_tree_page</c>): turning the tag tree on during a
    /// rescan returns at once with the tags as they stood before the scan;
    /// the rescan's own refresh then shows the scan's.</summary>
    [Fact]
    public void TurningTheTagTreeOnDuringARescanDoesNotWaitForTheScan()
    {
        using var rig = new Rig();
        rig.ChangeOutside();
        using (var held = new HeldScan(rig.Session))
        {
            var clock = Stopwatch.StartNew();
            rig.Sidebar.ShowTags = true;
            clock.Stop();

            held.AssertAnsweredWhileHeld(clock.Elapsed, "turning the tag tree on");
            Assert.Contains("gonetag", TagNames(rig.Sidebar.Tags));
            Assert.DoesNotContain("fresh", TagNames(rig.Sidebar.Tags));
            held.Release();
        }

        rig.RescanRefresh();
        Assert.DoesNotContain("gonetag", TagNames(rig.Sidebar.Tags));
        Assert.Contains("fresh", TagNames(rig.Sidebar.Tags));
    }

    /// <summary>W2 (<c>list_dir_files_page</c>): the dual pane turned on during
    /// a rescan, and then, with it on, the keys moved onto a second folder
    /// (the selection's <c>LoadDualPane</c>, the red team's m4): each returns
    /// at once with the folder's files as they stood before the scan.</summary>
    [Fact]
    public void TheDualPaneOpenedDuringARescanDoesNotWaitForTheScan()
    {
        using var rig = new Rig();
        rig.Sidebar.SelectedNode = rig.Top("f1");
        rig.ChangeOutside();
        using var held = new HeldScan(rig.Session);

        var clock = Stopwatch.StartNew();
        rig.Sidebar.IsDualPaneEnabled = true;
        clock.Stop();
        held.AssertAnsweredWhileHeld(clock.Elapsed, "turning the dual pane on");
        Assert.Contains("f1/a.md", Paths(rig.Sidebar.DualPaneFiles));

        clock.Restart();
        rig.Sidebar.SelectedNode = rig.Top("gone");
        clock.Stop();
        held.AssertAnsweredWhileHeld(clock.Elapsed, "moving the keys onto a second folder");
        Assert.Contains("gone/g0.md", Paths(rig.Sidebar.DualPaneFiles));
    }

    /// <summary>W3 (<c>list_dir_children_page</c>): a folder expanded during a
    /// rescan lists its rows, as they stood before the scan, before the scan
    /// ends.</summary>
    [Fact]
    public void AFolderExpandedDuringARescanListsBeforeTheScanEnds()
    {
        using var rig = new Rig();
        FileTreeNodeViewModel gone = rig.Top("gone");
        rig.ChangeOutside();
        using var held = new HeldScan(rig.Session);

        var clock = Stopwatch.StartNew();
        gone.IsExpanded = true;
        _ = rig.DrainUntil(
            () => rig.Sidebar.ChildExpansionCompletion.IsCompleted && gone.ChildLoadState == FileTreeChildLoadState.Loaded,
            Deadline);

        held.AssertAnsweredWhileHeld(clock.Elapsed, "the folder's rows");
        Assert.Contains("gone/g0.md", Paths(gone.Children));
    }

    /// <summary>W4 (<c>list_dir_children_page</c>, <c>get_file_summary</c>):
    /// Files: Refresh during a rescan publishes the tree, as it stood before
    /// the scan, before the scan ends.</summary>
    [Fact]
    public void AFilesRefreshDuringARescanPublishesBeforeTheScanEnds()
    {
        using var rig = new Rig();
        rig.ChangeOutside();
        using var held = new HeldScan(rig.Session);

        var clock = Stopwatch.StartNew();
        rig.Sidebar.Refresh();
        _ = rig.DrainUntil(() => rig.Sidebar.TreeRefreshCompletion.IsCompleted, Deadline);

        held.AssertAnsweredWhileHeld(clock.Elapsed, "the refreshed tree");
        Assert.Contains("gone", Paths(rig.Sidebar.RootNodes));
        Assert.DoesNotContain("new", Paths(rig.Sidebar.RootNodes));
    }

    /// <summary>W5 (<c>list_dir_children_page</c>'s walk): the Move to sheet
    /// opened during a rescan lists its destinations, as they stood before
    /// the scan, before the scan ends.</summary>
    [Fact]
    public void TheMoveToSheetListsDuringARescan()
    {
        using var rig = new Rig();
        rig.Sidebar.SelectedNode = rig.Top("note0.md");
        rig.ChangeOutside();
        using var held = new HeldScan(rig.Session);

        var clock = Stopwatch.StartNew();
        rig.Sidebar.OpenMoveTo();
        _ = rig.DrainUntil(() => rig.Sidebar.MoveToSheet is { State: not MoveToLoadState.Loading }, Deadline);

        held.AssertAnsweredWhileHeld(clock.Elapsed, "the Move to sheet's destinations");
        MoveToPickerViewModel sheet = Assert.IsType<MoveToPickerViewModel>(rig.Sidebar.MoveToSheet);
        Assert.Equal(MoveToLoadState.Ready, sheet.State);
        Assert.Contains(sheet.Rows, row => row.Destination == "gone");
    }

    /// <summary>W6 (<c>list_files</c>): each Canvas picker opened during a
    /// rescan lists the vault's files, as they stood before the scan, before
    /// the scan ends (the shell's interaction work started, under the pumped
    /// context).</summary>
    [Theory]
    [InlineData("add-note")]
    [InlineData("add-media")]
    [InlineData("locate-file")]
    public void TheCanvasPickersListDuringARescan(string picker)
    {
        using var rig = new Rig();
        var heard = new ConcurrentQueue<string>();
        SynchronizationContext? previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(rig.Context);
        try
        {
            using WorkspaceViewModel workspace = new WorkspaceViewModel(
                rig.Session,
                rig.Root,
                () => [],
                e => heard.Enqueue(e.GetType().Name),
                startInteractionBackgroundWork: true,
                announceRendered: a => heard.Enqueue(a.Text)).WithShellLandings();
            workspace.OpenPath("board.canvas");
            var tab = Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab);
            Assert.True(
                rig.DrainUntil(() => tab.Canvas?.AppliedPublication?.Loaded is not null, TimeSpan.FromSeconds(20)),
                "premise: the canvas never loaded");
            CanvasDocumentViewModel document = Assert.IsType<CanvasDocumentViewModel>(tab.Canvas);
            if (picker == "locate-file")
            {
                document.SeatSelectionSilently("note");
            }

            rig.ChangeOutside();
            using var held = new HeldScan(rig.Session);
            System.Windows.Input.ICommand command = picker switch
            {
                "add-note" => workspace.CanvasAddNoteCommand,
                "add-media" => workspace.CanvasAddMediaCommand,
                _ => workspace.CanvasLocateFileCommand,
            };

            var clock = Stopwatch.StartNew();
            command.Execute(null);
            _ = rig.DrainUntil(() => workspace.CanvasCardPickerSheet is not null, Deadline);

            held.AssertAnsweredWhileHeld(clock.Elapsed, $"the {picker} picker's rows");
            var rows = Assert.IsType<CanvasVaultFilePickerViewModel>(workspace.CanvasCardPickerSheet).Rows
                .Select(row => row.Value)
                .ToList();
            Assert.Contains(rows, value => value.StartsWith("gone/", StringComparison.Ordinal));
            Assert.DoesNotContain(rows, value => value.StartsWith("new/", StringComparison.Ordinal));
            workspace.CloseCanvasCardPicker();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    /// <summary>W10, under Call B (c): Move to reads each parent's folders
    /// from its first page that reaches files, and never asks for the
    /// files-only pages after it. A parent of 1,001 notes and two folders is
    /// read in one page, and both folders are destinations.</summary>
    [Fact]
    public void MoveToListsEachParentsFoldersFromItsFirstPageWithFiles()
    {
        using FixtureVault fixture = FixtureVault.Create(1, "cb45c-move-to-pages");
        string big = Path.Combine(fixture.Root, "big");
        Directory.CreateDirectory(Path.Combine(big, "sub1"));
        Directory.CreateDirectory(Path.Combine(big, "sub2"));
        for (int index = 0; index < 1_001; index++)
        {
            File.WriteAllText(Path.Combine(big, $"n{index:D4}.md"), "# Note\n");
        }

        using VaultSession session = VaultSession.OpenFilesystem(fixture.Root);
        using (var cancel = new CancelToken())
        {
            session.ScanInitial(cancel);
        }

        var context = new PumpSynchronizationContext();
        var sidebar = new FilesSidebarViewModel(
            session,
            _ => { },
            localAppDataRoot: DeviceStateForTests.FreshFileRecentsRoot(),
            treeUiContext: context,
            treeWorker: (work, token) => Task.Run(work, token),
            moveToWorker: (work, token) => Task.Run(work, token));
        try
        {
            Assert.True(DrainUntil(context, () => sidebar.TreeRefreshCompletion.IsCompleted, TimeSpan.FromSeconds(20)));
            sidebar.SelectedNode = sidebar.RootNodes.Single(node => node.Path == "note0.md");
            var bigPages = new ConcurrentQueue<string?>();
            sidebar.BeforeMoveToPageForTesting = (parent, cursor) =>
            {
                if (parent == "big")
                {
                    bigPages.Enqueue(cursor);
                }
            };

            sidebar.OpenMoveTo();
            Assert.True(DrainUntil(context, () => sidebar.MoveToSheet is { State: not MoveToLoadState.Loading }, TimeSpan.FromSeconds(20)));

            MoveToPickerViewModel sheet = Assert.IsType<MoveToPickerViewModel>(sidebar.MoveToSheet);
            Assert.Equal(MoveToLoadState.Ready, sheet.State);
            Assert.Contains(sheet.Rows, row => row.Destination == "big/sub1");
            Assert.Contains(sheet.Rows, row => row.Destination == "big/sub2");
            Assert.Equal(new string?[] { null }, bigPages.ToArray());
        }
        finally
        {
            sidebar.BeginSessionShutdownAndCaptureWork().SessionWork.GetAwaiter().GetResult();
        }
    }

    private static List<string> TagNames(IEnumerable<SidebarTagViewModel> tags) =>
        [.. tags.SelectMany(tag => TagNames(tag.Children).Prepend(tag.Full))];

    private static List<string> Paths(IEnumerable<FileTreeNodeViewModel> rows) =>
        [.. rows.Where(row => !row.IsPlaceholder).Select(row => row.Path)];

    private static bool DrainUntil(PumpSynchronizationContext context, Func<bool> done, TimeSpan bound)
    {
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < bound)
        {
            context.Drain();
            if (done())
            {
                context.Drain();
                return true;
            }

            Thread.Sleep(1);
        }

        return false;
    }

    /// <summary>A vault of 50 notes, the folders <c>f1</c> (two notes) and
    /// <c>gone</c> (five notes tagged <c>#gonetag</c> and a picture), a
    /// picture in <c>media</c> and a canvas with a note card, scanned; and a
    /// sidebar whose tree work runs on the pool and publishes through a
    /// pumped context, as the shell's dispatcher would.</summary>
    private sealed class Rig : IDisposable
    {
        private readonly FixtureVault _fixture = FixtureVault.Create(50, "cb45c-read-connection");

        public Rig()
        {
            Write("f1/a.md", "# A\n");
            Write("f1/b.md", "# B\n");
            for (int index = 0; index < 5; index++)
            {
                Write($"gone/g{index}.md", $"# Gone {index}\n\n#gonetag\n");
            }

            File.WriteAllBytes(Path.Combine(Root, "gone", "gonepic.png"), Png);
            Directory.CreateDirectory(Path.Combine(Root, "media"));
            File.WriteAllBytes(Path.Combine(Root, "media", "pic.png"), Png);
            Write(
                "board.canvas",
                """
                {
                  "nodes": [
                    {"id":"text","type":"text","text":"A card","x":0,"y":0,"width":240,"height":140},
                    {"id":"note","type":"file","file":"note0.md","x":0,"y":180,"width":240,"height":140}
                  ],
                  "edges": []
                }
                """);
            Session = VaultSession.OpenFilesystem(Root);
            using (var cancel = new CancelToken())
            {
                Session.ScanInitial(cancel);
            }

            Sidebar = new FilesSidebarViewModel(
                Session,
                _ => { },
                vaultRoot: Root,
                localAppDataRoot: DeviceStateForTests.FreshFileRecentsRoot(),
                treeUiContext: Context,
                treeWorker: (work, token) => Task.Run(work, token),
                moveToWorker: (work, token) => Task.Run(work, token));
            Assert.True(
                DrainUntil(() => Sidebar.TreeRefreshCompletion.IsCompleted, TimeSpan.FromSeconds(20)),
                "premise: the first tree never landed");
        }

        private static byte[] Png => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

        public string Root => _fixture.Root;

        public VaultSession Session { get; }

        public PumpSynchronizationContext Context { get; } = new();

        public FilesSidebarViewModel Sidebar { get; }

        public FileTreeNodeViewModel Top(string path) => Sidebar.RootNodes.Single(node => node.Path == path);

        /// <summary>What the held rescan picks up: <c>gone</c> removed, ten
        /// notes tagged <c>#fresh</c> and a picture added in <c>new</c>.</summary>
        public void ChangeOutside()
        {
            Directory.Delete(Path.Combine(Root, "gone"), recursive: true);
            for (int index = 0; index < 10; index++)
            {
                Write($"new/x{index}.md", $"# New {index}\n\n#fresh\n");
            }

            File.WriteAllBytes(Path.Combine(Root, "new", "newpic.png"), Png);
        }

        public bool DrainUntil(Func<bool> done, TimeSpan bound) =>
            FilesSidebarReadConnectionTests.DrainUntil(Context, done, bound);

        /// <summary>The rescan's own tree refresh (R-9's re-sync), pumped to
        /// its publication.</summary>
        public void RescanRefresh()
        {
            Task<ulong> refresh = Sidebar.RefreshForRescanAsync(reportCount: false, CancellationToken.None);
            Assert.True(DrainUntil(() => refresh.IsCompleted, TimeSpan.FromSeconds(20)), "the rescan's refresh never ended");
            Assert.Equal(0UL, refresh.Result);
        }

        private void Write(string relative, string text)
        {
            string path = Path.Combine(Root, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
        }

        public void Dispose()
        {
            try
            {
                Sidebar.BeginSessionShutdownAndCaptureWork().SessionWork.GetAwaiter().GetResult();
            }
            finally
            {
                Session.Dispose();
                _fixture.Dispose();
            }
        }
    }

    /// <summary>A rescan held inside its first <c>FileIndexed</c> callback
    /// until <see cref="Release"/>, or until <see cref="HoldLimit"/> has
    /// passed. The shown shell's facts hold one too.</summary>
    internal sealed class HeldScan : IDisposable
    {
        private readonly HoldingListener _hold = new();
        private readonly CancelToken _cancel = new();
        private readonly Task _scan;

        public HeldScan(VaultSession session)
        {
            _scan = Task.Run(() => session.RescanWithProgress(_cancel, _hold));
            Assert.True(_hold.Held.Wait(TimeSpan.FromSeconds(30)), "premise: the rescan never reached its first file");
            _ = Task.Delay(HoldLimit).ContinueWith(_ => _hold.Release.Set(), TaskScheduler.Default);
        }

        /// <summary>Whether the scan still holds the session's connection.</summary>
        public bool IsHeld => !_hold.Release.IsSet;

        /// <summary>The surface answered within the deadline, while the scan
        /// still held the session's connection: held now, or
        /// <paramref name="heldThen"/>, <see cref="IsHeld"/> as read at the
        /// moment the surface answered.</summary>
        public void AssertAnsweredWhileHeld(TimeSpan took, string what, bool? heldThen = null)
        {
            bool held = heldThen ?? IsHeld;
            TestContext.Current.TestOutputHelper?.WriteLine(
                $"{what}: answered after {took.TotalMilliseconds:F0} ms (deadline {Deadline.TotalMilliseconds:F0} ms), the scan {(held ? "still holding" : "let go")}");
            Assert.True(held, $"{what} answered only after the scan was let go ({took.TotalMilliseconds:F0} ms)");
            Assert.True(took < Deadline, $"{what} took {took.TotalMilliseconds:F0} ms while the scan held the session's connection");
        }

        /// <summary>Let the scan go without waiting for it to finish: safe on
        /// the thread whose work waits behind the scan.</summary>
        public void LetGo() => _hold.Release.Set();

        public void Release()
        {
            _hold.Release.Set();
            Assert.True(_scan.Wait(TimeSpan.FromSeconds(60)), "the rescan never finished");
        }

        public void Dispose()
        {
            _hold.Release.Set();
            try
            {
                _ = _scan.Wait(TimeSpan.FromSeconds(60));
            }
            finally
            {
                _cancel.Dispose();
            }
        }
    }

    /// <summary>Holds a scan inside its first <c>FileIndexed</c> callback.</summary>
    private sealed class HoldingListener : ScanProgressListener
    {
        private int _first;

        public ManualResetEventSlim Held { get; } = new();

        public ManualResetEventSlim Release { get; } = new();

        public void OnProgress(ScanProgress @event)
        {
            if (@event is ScanProgress.FileIndexed && Interlocked.Exchange(ref _first, 1) == 0)
            {
                Held.Set();
                _ = Release.Wait(TimeSpan.FromSeconds(60));
            }
        }
    }

    private sealed class PumpSynchronizationContext : SynchronizationContext
    {
        private readonly ConcurrentQueue<(SendOrPostCallback Callback, object? State)> _queue = [];

        public override void Post(SendOrPostCallback callback, object? state) => _queue.Enqueue((callback, state));

        public override void Send(SendOrPostCallback callback, object? state) => callback(state);

        public void Drain()
        {
            while (_queue.TryDequeue(out var work))
            {
                work.Callback(work.State);
            }
        }
    }
}
