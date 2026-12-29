// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.ComponentModel;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using System.Windows.Threading;
using SlateWindows.Commands;
using SlateWindows.FileManagement;
using uniffi.slate_uniffi;

namespace SlateWindows.Tests;

/// <summary>
/// Plan 47 CB-46, 46-51b part 1 (#2190; the owner's answer of 2026-12-25,
/// "Say wait"): while a rename, a move, a batch move or an undo runs, every
/// other structural command stays on and says "Wait for the current file
/// operation to finish." at the press, and does nothing; once the change ends
/// the same press runs. In this part every change still runs on the window's
/// thread, so each fact acts from inside the change, in
/// <c>BeforeStructuralCommitForTesting</c>, as a key would if one could
/// arrive there. The seam acts and records; nothing in it waits.
/// </summary>
/// <remarks>
/// The sidebar's change flag (<c>IsStructuralChangeRunning</c>) and its busy
/// reason are read by name, so these facts build on the code before the
/// flag exists and fail there on what they find, not on a missing member.
/// </remarks>
public sealed class StructuralChangeGateTests
{
    private const string Busy = "Wait for the current file operation to finish.";

    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    private static readonly string[] Changes = ["rename", "move", "batch move", "undo"];

    private static readonly string[] Presses =
    [
        "New note", "New folder", "New canvas", "Refresh", "Import", "Add tag", "Remove tag", "Rename",
        "Move to", "Batch move", "Duplicate", "Create folder note", "Delete folder note", "Delete", "Trash checked",
    ];

    /// <summary>The rows that read a file and change none: their palette
    /// state during a change is their state before it.</summary>
    private static readonly string[] ReadingIds =
    [
        ChordTable.Ids.SidebarOpen,
        ChordTable.Ids.OpenInNewTab,
        ChordTable.Ids.OpenInSplit,
        ChordTable.Ids.CopyPath,
        ChordTable.Ids.RevealInFinder,
        ChordTable.Ids.CopyWikilink,
        ChordTable.Ids.PinNote,
        ChordTable.Ids.CollapseAll,
        ChordTable.Ids.HistoryBack,
        ChordTable.Ids.HistoryForward,
    ];

    public static TheoryData<string, string> ChangesAndPresses()
    {
        var rows = new TheoryData<string, string>();
        foreach (string which in Presses)
        {
            rows.Add("rename", which);
        }

        foreach (string change in Changes.Skip(1))
        {
            rows.Add(change, "New note");
        }

        return rows;
    }

    public static TheoryData<string, string> ChangesAndEndings()
    {
        var rows = new TheoryData<string, string>();
        foreach (string change in Changes)
        {
            foreach (string ending in new[] { "success", "core failure", "refusal" })
            {
                rows.Add(change, ending);
            }
        }

        return rows;
    }

    /// <summary>Every guarded command with a palette row, inside a rename,
    /// and New note inside each other change. Batch move has no row, and
    /// Retry settings has no row and is on only while a settings notice
    /// shows.</summary>
    public static TheoryData<string, string> ChangesAndPaletteRows()
    {
        var rows = new TheoryData<string, string>();
        foreach (string which in Presses.Where(which => PressFor(which).Id is not null))
        {
            rows.Add("rename", which);
        }

        foreach (string change in Changes.Skip(1))
        {
            rows.Add(change, "New note");
        }

        return rows;
    }

    public static TheoryData<string, bool> ChangesAndChords() => new()
    {
        { "rename", false },
        { "rename", true },
        { "move", false },
        { "batch move", false },
        { "undo", false },
    };

    /// <summary>Each command, pressed inside a change, is still on, its
    /// palette row names no reason, and it says the busy sentence once and
    /// does nothing; pressed again once the change ends, it runs and says no
    /// busy sentence. Red at the base, where the press runs inside the change:
    /// it makes, moves, tags, asks or lists what it would, and no busy
    /// sentence is heard.</summary>
    [Theory]
    [MemberData(nameof(ChangesAndPresses))]
    public async Task WhileAChangeRunsEachStructuralCommandStaysOnAndSaysWaitAtThePress(string change, string which)
    {
        using FixtureVault fixture = FixtureVault.Create(0, "gate-commands");
        Seed(fixture.Root);
        using VaultSession session = OpenScanned(fixture.Root);
        var announced = new Announcements();
        var probe = new Probe();
        FilesSidebarViewModel sidebar = await NewSidebar(session, fixture, announced, probe);
        Press press = PressFor(which);
        ICommand command = press.Command(sidebar);
        Action run = await Prepare(change, sidebar);
        var host = new SidebarHost(sidebar);
        bool? onDuring = null;
        string? reasonDuring = null;
        string[] heardDuring = [];
        string witnessBefore = string.Empty;
        string witnessDuring = string.Empty;
        sidebar.BeforeStructuralCommitForTesting = () =>
        {
            sidebar.BeforeStructuralCommitForTesting = null;
            press.Arrange(sidebar);
            onDuring = command.CanExecute(null);
            reasonDuring = press.Id is string id ? SlateCommandRegistrar.DisabledReason(host, id) : null;
            witnessBefore = Witness(sidebar, fixture.Root, probe);
            int from = announced.Count;
            command.Execute(null);
            heardDuring = announced.TextsFrom(from);
            witnessDuring = Witness(sidebar, fixture.Root, probe);
        };

        run();

        Assert.True(onDuring is not null, $"premise: the {change}'s seam was not reached");
        Assert.True(Landed(change, fixture.Root), $"premise: the {change} did not land: {sidebar.Status}");
        Assert.True(onDuring, $"{which} went off during the {change}");
        Assert.Null(reasonDuring);
        Assert.Equal(1, heardDuring.Count(text => text == Busy));
        Assert.Equal(witnessBefore, witnessDuring);

        // Once the change ends, the same press runs.
        await Settle(sidebar);
        press.Arrange(sidebar);
        string witnessAfter = Witness(sidebar, fixture.Root, probe);
        int after = announced.Count;
        command.Execute(null);
        await press.Done(sidebar);
        await Settle(sidebar);
        string[] heardAfter = announced.TextsFrom(after);
        string witnessRun = Witness(sidebar, fixture.Root, probe);
        sidebar.MoveToSheet?.CancelCommand.Execute(null);
        Assert.DoesNotContain(Busy, heardAfter);
        Assert.NotEqual(witnessAfter, witnessRun);
    }

    /// <summary>However a change ends (it lands, core refuses it, or the
    /// session's work is refused once the change has begun) the flag rose
    /// once and fell once, and reads clear, with no busy reason, after it.
    /// Red at the base, where the sidebar has no change flag to read.</summary>
    [Theory]
    [MemberData(nameof(ChangesAndEndings))]
    public async Task TheFlagIsClearAfterAChangeEndsHoweverItEnds(string change, string ending)
    {
        using FixtureVault fixture = FixtureVault.Create(0, "gate-endings");
        Seed(fixture.Root);
        using VaultSession session = OpenScanned(fixture.Root);
        var announced = new Announcements();
        var probe = new Probe();
        FilesSidebarViewModel sidebar = await NewSidebar(session, fixture, announced, probe);
        PropertyInfo flag = FlagProperty();
        Action run = await Prepare(change, sidebar);
        if (ending == "refusal")
        {
            // The session's work is refused from here on, so each change opens
            // and then returns at its session work. The Move To sheet no longer
            // takes a confirm once the shutdown starts, so the two moves are
            // run at their own entry.
            await sidebar.BeginSessionShutdownAndCaptureWork().SessionWork.WaitAsync(Parks.Bound);
            run = change switch
            {
                "move" => () => InvokePrivate(sidebar, "ExecuteMoveTo", [typeof(StructuralBatchItem[]), typeof(string)], [AOnly(), "sub"]),
                "batch move" => () => InvokePrivate(
                    sidebar, "BatchMove", [typeof(StructuralBatchItem[]), typeof(string), typeof(long?)], [AOnly(), "sub", null]),
                _ => run,
            };
        }
        else if (ending == "core failure")
        {
            sidebar.BeforeStructuralCommitForTesting = () =>
            {
                sidebar.BeforeStructuralCommitForTesting = null;
                throw new VaultException.Io("injected");
            };
        }

        var seen = new List<bool>();
        PropertyChangedEventHandler watch = (_, e) =>
        {
            if (e.PropertyName == flag.Name)
            {
                lock (seen)
                {
                    seen.Add((bool)flag.GetValue(sidebar)!);
                }
            }
        };
        sidebar.PropertyChanged += watch;
        try
        {
            run();
        }
        finally
        {
            sidebar.PropertyChanged -= watch;
        }

        bool[] rose;
        lock (seen)
        {
            rose = [.. seen];
        }

        Assert.Equal([true, false], rose);
        Assert.False((bool)flag.GetValue(sidebar)!, $"the flag still reads set after the {change} ({ending})");
        Assert.Null(BusyReason(sidebar));
        Assert.Equal(ending == "success", Landed(change, fixture.Root));
    }

    /// <summary>The flag's own change raises no command's state: no
    /// availability reads it, so nothing is asked again when it moves. Red at
    /// the base, where the sidebar has no change flag to set.</summary>
    [Fact]
    public async Task TheFlagRaisesNoCommandState()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "gate-states");
        Seed(fixture.Root);
        using VaultSession session = OpenScanned(fixture.Root);
        var announced = new Announcements();
        var probe = new Probe();
        FilesSidebarViewModel sidebar = await NewSidebar(session, fixture, announced, probe);
        PropertyInfo flag = FlagProperty();
        MethodInfo? set = flag.GetSetMethod(nonPublic: true);
        Assert.True(set is not null, "premise: the flag has no setter");
        ICommand[] commands = [.. typeof(FilesSidebarViewModel).GetProperties(Members)
            .Where(property => typeof(ICommand).IsAssignableFrom(property.PropertyType) && property.GetIndexParameters().Length == 0)
            .Select(property => property.GetValue(sidebar))
            .OfType<ICommand>()];
        Assert.True(commands.Length >= 16, $"premise: the sidebar showed only {commands.Length} commands");
        int raised = 0;
        EventHandler count = (_, _) => Interlocked.Increment(ref raised);
        var seen = new List<bool>();
        PropertyChangedEventHandler watch = (_, e) =>
        {
            if (e.PropertyName == flag.Name)
            {
                lock (seen)
                {
                    seen.Add((bool)flag.GetValue(sidebar)!);
                }
            }
        };
        foreach (ICommand command in commands)
        {
            command.CanExecuteChanged += count;
        }

        sidebar.PropertyChanged += watch;
        try
        {
            set.Invoke(sidebar, [true]);
            set.Invoke(sidebar, [false]);
        }
        finally
        {
            sidebar.PropertyChanged -= watch;
            foreach (ICommand command in commands)
            {
                command.CanExecuteChanged -= count;
            }
        }

        bool[] moved;
        lock (seen)
        {
            moved = [.. seen];
        }

        Assert.True(moved is [true, false], "premise: the flag did not rise and fall once each");
        Assert.Equal(0, Volatile.Read(ref raised));
    }

    /// <summary>The rows that change no file keep, inside a change, the
    /// state they had before it, and Copy path's row runs there through the
    /// palette's bridge. Red at the base, where the flag is not there to be
    /// set inside the change.</summary>
    [Fact]
    public async Task WhileAChangeRunsTheReadingCommandsStayOn()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "gate-reading");
        Seed(fixture.Root);
        using VaultSession session = OpenScanned(fixture.Root);
        var announced = new Announcements();
        var probe = new Probe();
        FilesSidebarViewModel sidebar = await NewSidebar(session, fixture, announced, probe);
        PropertyInfo flag = FlagProperty();
        Action run = await Prepare("rename", sidebar);
        var host = new SidebarHost(sidebar);
        var copyPath = new DispatcherCommandAction(Dispatcher.CurrentDispatcher, host, ChordTable.Ids.CopyPath);
        string?[] before = [.. ReadingIds.Select(id => SlateCommandRegistrar.DisabledReason(host, id))];
        Assert.True(
            SlateCommandRegistrar.DisabledReason(host, ChordTable.Ids.CopyPath) is null,
            "premise: Copy path was off before the change");
        bool? flagDuring = null;
        string?[] during = [];
        string? copyRefused = null;
        int copiesDuring = -1;
        sidebar.BeforeStructuralCommitForTesting = () =>
        {
            sidebar.BeforeStructuralCommitForTesting = null;
            flagDuring = (bool)flag.GetValue(sidebar)!;
            during = [.. ReadingIds.Select(id => SlateCommandRegistrar.DisabledReason(host, id))];
            int copies = Volatile.Read(ref probe.Copies);
            try
            {
                copyPath.Invoke();
            }
            catch (CommandException.ActionFailed failed)
            {
                copyRefused = failed.message;
            }

            copiesDuring = Volatile.Read(ref probe.Copies) - copies;
        };

        run();

        Assert.True(flagDuring, "premise: the flag was not set inside the rename");
        Assert.Equal(before, during);
        Assert.Null(copyRefused);
        Assert.Equal(1, copiesDuring);
    }

    /// <summary>A palette row for a structural command, pressed inside a
    /// change, stays on (no reason) and is refused by the bridge with the busy
    /// sentence, which the palette speaks as an availability rejection
    /// (Invoke@2); the command's execute is not reached, so nothing is made,
    /// moved, tagged, asked or listed, and the sidebar says nothing of its
    /// own. Red at the base, where the bridge runs the command inside the
    /// change and throws nothing.</summary>
    [Theory]
    [MemberData(nameof(ChangesAndPaletteRows))]
    public async Task APaletteRowDuringAChangeStaysOnAndItsPressSaysWait(string change, string which)
    {
        using FixtureVault fixture = FixtureVault.Create(0, "gate-palette");
        Seed(fixture.Root);
        using VaultSession session = OpenScanned(fixture.Root);
        var announced = new Announcements();
        var probe = new Probe();
        FilesSidebarViewModel sidebar = await NewSidebar(session, fixture, announced, probe);
        Press press = PressFor(which);
        string id = Assert.IsType<string>(press.Id);
        Action run = await Prepare(change, sidebar);
        var host = new SidebarHost(sidebar);
        var action = new DispatcherCommandAction(Dispatcher.CurrentDispatcher, host, id);
        bool reached = false;
        string? reasonDuring = null;
        string? refused = null;
        string[] heardDuring = [];
        string witnessBefore = string.Empty;
        string witnessDuring = string.Empty;
        sidebar.BeforeStructuralCommitForTesting = () =>
        {
            sidebar.BeforeStructuralCommitForTesting = null;
            reached = true;
            press.Arrange(sidebar);
            reasonDuring = SlateCommandRegistrar.DisabledReason(host, id);
            witnessBefore = Witness(sidebar, fixture.Root, probe);
            int from = announced.Count;
            try
            {
                action.Invoke();
            }
            catch (CommandException.ActionFailed failed)
            {
                refused = failed.message;
            }

            heardDuring = announced.TextsFrom(from);
            witnessDuring = Witness(sidebar, fixture.Root, probe);
        };

        run();

        Assert.True(reached, $"premise: the {change}'s seam was not reached");
        Assert.Null(reasonDuring);
        Assert.Equal(Busy, refused);
        Assert.Empty(heardDuring);
        Assert.Equal(witnessBefore, witnessDuring);
    }

    /// <summary>Ctrl+Z or Ctrl+Y pressed inside a change says the busy
    /// sentence once and pops nothing: the earlier rename of p.md is still
    /// where it was. Red at the base, where the chord pops that step and runs
    /// its inverse inside the change, and says the undo's or redo's
    /// sentence.</summary>
    [Theory]
    [MemberData(nameof(ChangesAndChords))]
    public async Task CtrlZDuringAChangeSaysWaitAndPopsNothing(string change, bool redo)
    {
        using FixtureVault fixture = FixtureVault.Create(0, "gate-chords");
        Seed(fixture.Root);
        using VaultSession session = OpenScanned(fixture.Root);
        var announced = new Announcements();
        var probe = new Probe();
        FilesSidebarViewModel sidebar = await NewSidebar(session, fixture, announced, probe);
        sidebar.SelectedNode = Node(sidebar, "p.md");
        sidebar.MutationName = "p2.md";
        Assert.True(sidebar.TryRenameSelected(), $"premise: the rename of p.md did not run: {sidebar.Status}");
        await Settle(sidebar);
        if (redo)
        {
            sidebar.UndoStructural();
            await Settle(sidebar);
            Assert.True(File.Exists(Path.Combine(fixture.Root, "p.md")), "premise: the undo of the rename did not run");
        }

        Action run = await Prepare(change, sidebar);
        string[] before = Entries(fixture.Root);
        bool reached = false;
        string[] heardDuring = [];
        string[] entriesDuring = [];
        sidebar.BeforeStructuralCommitForTesting = () =>
        {
            sidebar.BeforeStructuralCommitForTesting = null;
            reached = true;
            int from = announced.Count;
            if (redo)
            {
                sidebar.RedoStructural();
            }
            else
            {
                sidebar.UndoStructural();
            }

            heardDuring = announced.TextsFrom(from);
            entriesDuring = Entries(fixture.Root);
        };

        run();

        Assert.True(reached, $"premise: the {change}'s seam was not reached");
        Assert.Equal([Busy], heardDuring);
        Assert.Equal(before, entriesDuring);
    }

    /// <summary>The palette's own activate path: New note's row, invoked
    /// inside a rename, is heard once as the busy sentence, the palette stays
    /// open, and no note is made. Red at the base, where the row runs inside
    /// the change: the note is made and the palette closes.</summary>
    [Fact]
    public void APaletteRowActivatedDuringAChangeIsHeardOnceAndThePaletteStaysOpen() => RunSta(() =>
    {
        using var rig = new PaletteRig();
        FilesSidebarViewModel sidebar = Assert.IsType<FilesSidebarViewModel>(rig.Lifecycle.FileSidebar);
        CommandPaletteViewModel palette = rig.Lifecycle.Palette;
        palette.Open();
        Assert.True(
            PumpedDispatcher.PumpUntil(() => !palette.IsRankPending && palette.Rows.Count > 0, TimeSpan.FromSeconds(20)),
            "premise: the palette's rows never published");
        CommandPaletteRowViewModel row = Assert.Single(palette.Rows, candidate => candidate.Id == ChordTable.Ids.NewNote);
        PumpedDispatcher.Drain();
        rig.Announced.Clear();
        bool reached = false;
        bool openDuring = false;
        string[] entriesDuring = [];
        sidebar.BeforeStructuralCommitForTesting = () =>
        {
            sidebar.BeforeStructuralCommitForTesting = null;
            reached = true;
            palette.Invoke(row);
            openDuring = palette.IsOpen;
            entriesDuring = Entries(rig.Root);
        };

        sidebar.SelectedNode = Assert.Single(sidebar.RootNodes, node => node.Path == "a.md");
        sidebar.MutationName = "a2.md";
        Assert.True(sidebar.TryRenameSelected(), $"premise: the rename of a.md did not run: {sidebar.Status}");
        PumpedDispatcher.Drain();

        Assert.True(reached, "premise: the rename's seam was not reached");
        A11yEvent[] heard = [.. rig.Announced];
        A11yEvent.PaletteCommandUnavailable refused = Assert.Single(heard.OfType<A11yEvent.PaletteCommandUnavailable>());
        Assert.Equal(Busy, SlateUniffiMethods.A11yRender(refused).Text);
        Assert.Equal(1, heard.Count(item => SlateUniffiMethods.A11yRender(item).Text == Busy));
        Assert.True(openDuring, "the palette closed on the refused row");
        Assert.True(palette.IsOpen, "the palette closed after the refused row");
        Assert.Equal(["a.md"], entriesDuring);
    });

    // ---- The changes ----------------------------------------------------------

    /// <summary>Readies a change and hands back the gesture that runs it: a
    /// rename of a.md to a2.md; a Move To of a.md into sub, its sheet open on
    /// its folders; a batch move of a checked a.md into sub; or the undo of a
    /// rename of x.md to y.md.</summary>
    private static async Task<Action> Prepare(string change, FilesSidebarViewModel sidebar)
    {
        switch (change)
        {
            case "rename":
                sidebar.SelectedNode = Node(sidebar, "a.md");
                sidebar.MutationName = "a2.md";
                return () => sidebar.TryRenameSelected();
            case "move":
                {
                    sidebar.SelectedNode = Node(sidebar, "a.md");
                    sidebar.MoveToCommand.Execute(null);
                    await sidebar.MoveToCompletion.WaitAsync(Parks.Bound);
                    MoveToPickerViewModel picker = Assert.IsType<MoveToPickerViewModel>(sidebar.MoveToSheet);
                    Assert.True(SpinWait.SpinUntil(() => picker.IsReady, Parks.Bound), "premise: the Move To sheet did not load its folders");
                    MoveToRowViewModel destination = Assert.Single(picker.Rows, row => row.Destination == "sub");
                    return () => picker.ActivateCommand.Execute(destination);
                }

            case "batch move":
                Node(sidebar, "a.md").IsBatchSelected = true;
                sidebar.MoveDestination = "sub";
                return () => sidebar.BatchMoveCommand.Execute(null);
            case "undo":
                sidebar.SelectedNode = Node(sidebar, "x.md");
                sidebar.MutationName = "y.md";
                Assert.True(sidebar.TryRenameSelected(), $"premise: the rename of x.md did not run: {sidebar.Status}");
                await Settle(sidebar);
                return sidebar.UndoStructural;
            default:
                throw new ArgumentOutOfRangeException(nameof(change), change, null);
        }
    }

    /// <summary>Whether the change's own result is on disk.</summary>
    private static bool Landed(string change, string root) => change switch
    {
        "rename" => File.Exists(Path.Combine(root, "a2.md")),
        "move" or "batch move" => File.Exists(Path.Combine(root, "sub", "a.md")),
        _ => File.Exists(Path.Combine(root, "x.md")),
    };

    private static StructuralBatchItem[] AOnly() => [new StructuralBatchItem("a.md", false)];

    private static void InvokePrivate(FilesSidebarViewModel sidebar, string name, Type[] parameters, object?[] arguments)
    {
        MethodInfo? method = typeof(FilesSidebarViewModel).GetMethod(name, Members, binder: null, parameters, modifiers: null);
        Assert.True(method is not null, $"premise: the sidebar has no {name} to run");
        method.Invoke(sidebar, arguments);
    }

    // ---- The presses ----------------------------------------------------------

    /// <summary>One structural command: its palette id where it has one, how
    /// a reader readies its press, and what its press leaves running.</summary>
    private sealed record Press(
        string? Id,
        Func<FilesSidebarViewModel, ICommand> Command,
        Action<FilesSidebarViewModel> Arrange,
        Func<FilesSidebarViewModel, Task> Done);

    private static Press PressFor(string which) => which switch
    {
        "New note" => new(ChordTable.Ids.NewNote, sidebar => sidebar.CreateNoteCommand, Nothing, Settle),
        "New folder" => new(ChordTable.Ids.NewFolder, sidebar => sidebar.CreateFolderCommand, Nothing, Settle),
        "New canvas" => new(ChordTable.Ids.NewCanvas, sidebar => sidebar.CreateCanvasCommand, Nothing, Settle),
        "Refresh" => new(ChordTable.Ids.SidebarRefresh, sidebar => sidebar.RefreshCommand, Nothing, Settle),
        "Import" => new(
            ChordTable.Ids.ImportFilesAndFolders,
            sidebar => sidebar.ImportCommand,
            Nothing,
            sidebar => sidebar.ImportCompletion.WaitAsync(Parks.Bound)),
        "Add tag" => new(ChordTable.Ids.AddTag, sidebar => sidebar.AddTagCommand, CheckBForATag, Settle),
        "Remove tag" => new(ChordTable.Ids.RemoveTag, sidebar => sidebar.RemoveTagCommand, CheckBForATag, Settle),
        "Rename" => new(
            ChordTable.Ids.RenameEntry,
            sidebar => sidebar.RenameCommand,
            sidebar =>
            {
                sidebar.SelectedNode = Node(sidebar, "b.md");
                sidebar.MutationName = "b2.md";
            },
            Settle),
        "Move to" => new(
            ChordTable.Ids.MoveTo,
            sidebar => sidebar.MoveToCommand,
            sidebar => Node(sidebar, "b.md").IsBatchSelected = true,
            sidebar => sidebar.MoveToCompletion.WaitAsync(Parks.Bound)),
        "Batch move" => new(
            null,
            sidebar => sidebar.BatchMoveCommand,
            sidebar =>
            {
                Node(sidebar, "b.md").IsBatchSelected = true;
                sidebar.MoveDestination = "sub";
            },
            Settle),
        "Duplicate" => new(
            ChordTable.Ids.DuplicateEntry, sidebar => sidebar.DuplicateCommand, sidebar => sidebar.SelectedNode = Node(sidebar, "b.md"), Settle),
        "Create folder note" => new(
            ChordTable.Ids.CreateFolderNote,
            sidebar => sidebar.CreateFolderNoteCommand,
            sidebar => sidebar.SelectedNode = Node(sidebar, "plain"),
            Settle),
        "Delete folder note" => new(
            ChordTable.Ids.DeleteFolderNote,
            sidebar => sidebar.DeleteFolderNoteCommand,
            sidebar => sidebar.SelectedNode = Node(sidebar, "noted"),
            Settle),
        "Delete" => new(
            ChordTable.Ids.DeleteEntry,
            sidebar => sidebar.DeleteCommand,
            sidebar => sidebar.SelectedNode = Node(sidebar, "full"),
            sidebar => sidebar.TrashCompletion.WaitAsync(Parks.Bound)),
        "Trash checked" => new(
            ChordTable.Ids.SidebarTrashSelected,
            sidebar => sidebar.BatchTrashCommand,
            sidebar => Node(sidebar, "full").IsBatchSelected = true,
            sidebar => sidebar.TrashCompletion.WaitAsync(Parks.Bound)),
        _ => throw new ArgumentOutOfRangeException(nameof(which), which, null),
    };

    private static void Nothing(FilesSidebarViewModel sidebar)
    {
    }

    private static void CheckBForATag(FilesSidebarViewModel sidebar)
    {
        Node(sidebar, "b.md").IsBatchSelected = true;
        sidebar.TagInput = "t";
    }

    /// <summary>What a press could change: the vault's entries, the tag
    /// edits, recycle and folder-note confirmations, import picks and path
    /// copies asked for, whether a Move To sheet is open, and which tree
    /// refresh is current.</summary>
    private static string Witness(FilesSidebarViewModel sidebar, string root, Probe probe) =>
        string.Join("|", Entries(root))
        + $"; tags {Volatile.Read(ref probe.Tags)}; recycle {Volatile.Read(ref probe.Recycles)}"
        + $"; folder note {Volatile.Read(ref probe.Destructive)}; picks {Volatile.Read(ref probe.Picks)}"
        + $"; copies {Volatile.Read(ref probe.Copies)}; sheet {sidebar.MoveToSheet is not null}"
        + $"; refresh {RuntimeHelpers.GetHashCode(sidebar.TreeRefreshCompletion)}";

    // ---- The rig ----------------------------------------------------------------

    private static void Seed(string root)
    {
        foreach (string file in new[] { "a.md", "b.md", "p.md", "x.md" })
        {
            File.WriteAllText(Path.Combine(root, file), $"# {file}\n");
        }

        Directory.CreateDirectory(Path.Combine(root, "sub"));
        Directory.CreateDirectory(Path.Combine(root, "plain"));
        Directory.CreateDirectory(Path.Combine(root, "full"));
        File.WriteAllText(Path.Combine(root, "full", "f.md"), "F\n");
        Directory.CreateDirectory(Path.Combine(root, "noted"));
        File.WriteAllText(Path.Combine(root, "noted", "noted.md"), "N\n");
    }

    private static PropertyInfo FlagProperty()
    {
        PropertyInfo? flag = typeof(FilesSidebarViewModel).GetProperty("IsStructuralChangeRunning", Members);
        Assert.True(flag is not null, "premise: the sidebar has no IsStructuralChangeRunning to read");
        return flag;
    }

    private static string? BusyReason(FilesSidebarViewModel sidebar)
    {
        PropertyInfo? reason = typeof(FilesSidebarViewModel).GetProperty("StructuralChangeBusyReason", Members);
        Assert.True(reason is not null, "premise: the sidebar has no StructuralChangeBusyReason to read");
        return (string?)reason.GetValue(sidebar);
    }

    private static string[] Entries(string root) =>
        [.. Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'))
            .Where(path => !path.Split('/').Any(part => part.StartsWith('.'))
                && path != "device-state"
                && !path.StartsWith("device-state/", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)];

    private static FileTreeNodeViewModel Node(FilesSidebarViewModel sidebar, string path) =>
        Assert.Single(sidebar.RootNodes, node => node.Path == path);

    private static Task Settle(FilesSidebarViewModel sidebar) =>
        sidebar.TreeRefreshCompletion.WaitAsync(Parks.Bound);

    private static async Task<FilesSidebarViewModel> NewSidebar(
        VaultSession session, FixtureVault fixture, Announcements announced, Probe probe)
    {
        var sidebar = new FilesSidebarViewModel(
            session,
            announced.Add,
            copyText: path => Interlocked.Increment(ref probe.Copies),
            vaultRoot: fixture.Root,
            confirmDestructive: question =>
            {
                Interlocked.Increment(ref probe.Destructive);
                return false;
            },
            pickImportSources: () =>
            {
                Interlocked.Increment(ref probe.Picks);
                return Task.FromResult<IReadOnlyList<string>>([]);
            },
            localAppDataRoot: Path.Combine(fixture.Root, "device-state"),
            treeUiContext: new PoolContext());
        sidebar.ConfirmRecycle = request =>
        {
            Interlocked.Increment(ref probe.Recycles);
            return false;
        };
        sidebar.TagEditRequested = request => Interlocked.Increment(ref probe.Tags);
        await Settle(sidebar);
        return sidebar;
    }

    private static VaultSession OpenScanned(string root)
    {
        var session = VaultSession.OpenFilesystem(root);
        using var cancel = new CancelToken();
        session.ScanInitial(cancel);
        return session;
    }

    private static void RunSta(Action body) =>
        StaThread.RunPumped(body, TimeSpan.FromSeconds(120), "the structural change gate's palette fact timed out.");

    /// <summary>What the rig's seams counted: confirmations answered no,
    /// tag edits asked for, import picks and path copies.</summary>
    private sealed class Probe
    {
        public int Tags;
        public int Recycles;
        public int Destructive;
        public int Picks;
        public int Copies;
    }

    /// <summary>The tree's publication posts to the pool, so its lines can
    /// arrive from another thread; the sink locks and reads a copy.</summary>
    private sealed class Announcements
    {
        private readonly List<A11yEvent> _items = [];

        public int Count
        {
            get
            {
                lock (_items)
                {
                    return _items.Count;
                }
            }
        }

        public void Add(A11yEvent item)
        {
            lock (_items)
            {
                _items.Add(item);
            }
        }

        public string[] TextsFrom(int from)
        {
            A11yEvent[] copy;
            lock (_items)
            {
                copy = [.. _items.Skip(from)];
            }

            return [.. copy.Select(item => SlateUniffiMethods.A11yRender(item).Text)];
        }
    }

    private sealed class PoolContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback callback, object? state) =>
            ThreadPool.QueueUserWorkItem(_ => callback(state));
    }

    /// <summary>The palette's host for a rig with a sidebar and no
    /// workspace.</summary>
    private sealed class SidebarHost(FilesSidebarViewModel sidebar) : ISlateCommandHost
    {
        private static readonly ICommand Inert = new RelayCommand(_ => { }, _ => true);

        public WorkspaceViewModel? Workspace => null;

        public FilesSidebarViewModel? FileSidebar => sidebar;

        public QuickSwitcherViewModel? QuickSwitcher => null;

        public ICommand OpenVaultCommand => Inert;

        public ICommand CloseVaultCommand => Inert;

        public ICommand ToggleSearchCommand => Inert;

        public ICommand FindInNoteCommand => Inert;

        public ICommand OpenSettingsCommand => Inert;

        public ICommand SwitchThemeCommand => Inert;

        public bool IsVaultOpen => true;
    }

    /// <summary>A real vault lifecycle over a vault holding a.md, under the
    /// dispatcher's context, so its palette, its command table and its
    /// sidebar are the app's.</summary>
    private sealed class PaletteRig : IDisposable
    {
        private readonly SynchronizationContext? _previous;
        private readonly string _state;

        public PaletteRig()
        {
            _previous = SynchronizationContext.Current;
            Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            Root = Path.Combine(Path.GetTempPath(), $"slate-change-gate-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Root);
            File.WriteAllText(Path.Combine(Root, "a.md"), "# a\n");
            _state = Path.Combine(Path.GetTempPath(), $"slate-change-gate-state-{Guid.NewGuid():N}");
            Directory.CreateDirectory(_state);
            Lifecycle = new VaultLifecycleViewModel(
                pickVault: () => Task.FromResult<string?>(Root),
                enqueueUi: action => dispatcher.BeginInvoke(action),
                recentVaultsStore: new RecentVaultsStore(Path.Combine(_state, "recent-vaults.json")),
                announce: Announced.Add,
                paletteRecentsStore: new CommandPaletteRecentsStore(Path.Combine(_state, "command-palette-recents.json")));
            Task open = Lifecycle.OpenVaultAsync(Root);
            Assert.True(PumpedDispatcher.PumpUntil(() => open.IsCompleted, TimeSpan.FromSeconds(60)), "the vault never opened");
            open.GetAwaiter().GetResult();
            Assert.True(
                PumpedDispatcher.PumpUntil(
                    () => Lifecycle.FileSidebar is { } sidebar
                        && sidebar.TreeRefreshCompletion.IsCompleted
                        && !sidebar.IsLoadingChildren
                        && !sidebar.IsExpandingLoaded
                        && !Lifecycle.IsBusy,
                    TimeSpan.FromSeconds(30)),
                "the sidebar never settled");
            PumpedDispatcher.Drain();
            Announced.Clear();
        }

        public string Root { get; }

        public VaultLifecycleViewModel Lifecycle { get; }

        public List<A11yEvent> Announced { get; } = [];

        public void Dispose()
        {
            try
            {
                Lifecycle.Dispose();
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(_previous);
                foreach (string folder in new[] { Root, _state })
                {
                    try
                    {
                        Directory.Delete(folder, recursive: true);
                    }
                    catch (IOException)
                    {
                    }
                    catch (UnauthorizedAccessException)
                    {
                    }
                }
            }
        }
    }
}
